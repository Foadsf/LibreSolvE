// LibreSolvE.Core/Analysis/OptimizationEngine.cs
// Full EES Minmaxu optimization suite + modern extensions:
//   1D: GoldenSection, Quadratic (Brent parabolic interpolation)
//   N-D: Direct (DIviding RECTangles global optimizer, EES fn_8b535c),
//        NelderMead (bounded simplex), VariableMetricBfgs (BFGS quasi-Newton),
//        Genetic (elitist tournament + BLX-alpha crossover + Gaussian mutation)

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Evaluation;
using MathNet.Numerics.LinearAlgebra;

namespace LibreSolvE.Core.Analysis;

public enum OptimizationAlgorithm
{
    Auto,
    GoldenSection,
    Quadratic,
    Direct,
    NelderMead,
    VariableMetricBfgs,
    Genetic
}

/// <param name="MaxCalls">After so many solutions of the model the search ends with the best one; 0 for no limit.</param>
public sealed record OptimizationSpec(
    string ObjectiveVariable,
    IReadOnlyList<(string Variable, double Lower, double Upper)> Bounds,
    bool Maximize,
    OptimizationAlgorithm Algorithm = OptimizationAlgorithm.Auto,
    double Tolerance = 1e-6,
    int MaxEvaluations = 400,
    int GeneticPopulation = 24,
    int GeneticGenerations = 20,
    double GeneticMutationRate = 0.15,
    double SensitivityPercent = 0,
    int MaxCalls = 0);

public static class OptimizationEngine
{
    public static OptimizationResult Optimize(
        string sourceText,
        OptimizationSpec spec,
        LseRunOptions? baseOptions = null)
    {
        if (spec.Bounds.Count == 0)
            throw new ArgumentException("At least one decision variable bound is required.");

        int d = spec.Bounds.Count;
        int evals = 0;
        double bestRawObj = double.PositiveInfinity;
        foreach (var (name, lower, upper) in spec.Bounds)
            if (!(lower < upper)) throw new InvalidOperationException($"The lower limit of {name} must be below its upper limit.");

        var prepared = LseEngine.PrepareFreeing(sourceText, spec.Bounds.Select(b => b.Variable).ToList(), baseOptions, c => c.InMinMax = true);
        // As in EES, the search starts at the guess values of the varied variables.
        double[] start = spec.Bounds.Select(b => prepared.BaseSettings.GetGuessValue(b.Variable, double.NaN) is var g && g >= b.Lower && g <= b.Upper ? g : 0.5 * (b.Lower + b.Upper)).ToArray();
        double[] bestPoint = (double[])start.Clone();
        string? lastFailure = null;

        double EvalNormalizedOrReal(double[] point, bool trackBest = true)
        {
            if (spec.MaxCalls > 0 && evals >= spec.MaxCalls) return 1e30;
            evals++;
            var ov = new Dictionary<string, double>(baseOptions?.Overrides ?? new(), StringComparer.OrdinalIgnoreCase);
            double penalty = 0.0;
            double[] clamped = new double[d];
            for (int i = 0; i < d; i++)
            {
                double val = point[i];
                if (val < spec.Bounds[i].Lower) { penalty += 1e8 * Math.Pow(spec.Bounds[i].Lower - val, 2); val = spec.Bounds[i].Lower; }
                if (val > spec.Bounds[i].Upper) { penalty += 1e8 * Math.Pow(val - spec.Bounds[i].Upper, 2); val = spec.Bounds[i].Upper; }
                clamped[i] = val;
                ov[spec.Bounds[i].Variable] = val;
            }

            var r = LseEngine.RunPrepared(prepared, ov);

            if (!r.Succeeded || r.Store == null) { lastFailure = r.FailureMessage; return 1e30 + penalty; }
            if (!r.Store.HasVariable(spec.ObjectiveVariable)) throw new InvalidOperationException($"The equations have no variable {spec.ObjectiveVariable}.");
            double raw = r.Store.GetVariable(spec.ObjectiveVariable);
            if (!double.IsFinite(raw)) return 1e30 + penalty;
            double minVal = (spec.Maximize ? -raw : raw) + penalty;

            if (trackBest && penalty == 0.0 && minVal < bestRawObj)
            {
                bestRawObj = minVal;
                Array.Copy(clamped, bestPoint, d);
            }
            return minVal;
        }

        var algo = spec.Algorithm;
        if (algo == OptimizationAlgorithm.Auto)
            algo = d == 1 ? OptimizationAlgorithm.Quadratic : OptimizationAlgorithm.NelderMead;

        if (d == 1 && algo is OptimizationAlgorithm.GoldenSection or OptimizationAlgorithm.Quadratic)
        {
            if (algo == OptimizationAlgorithm.GoldenSection)
                RunGoldenSection1D(spec.Bounds[0].Lower, spec.Bounds[0].Upper, spec.Tolerance, Math.Max(40, spec.MaxEvaluations), x => EvalNormalizedOrReal(new[] { x }));
            else
                RunQuadraticBrent1D(spec.Bounds[0].Lower, spec.Bounds[0].Upper, spec.Tolerance, Math.Max(40, spec.MaxEvaluations), x => EvalNormalizedOrReal(new[] { x }));
        }
        else
        {
            if (algo is OptimizationAlgorithm.NelderMead or OptimizationAlgorithm.VariableMetricBfgs && EvalNormalizedOrReal(start) >= 1e20)
                start = FirstSolvable(start);
            // These two search in the unit box, so that variables of very different size count alike.
            var unit = spec.Bounds.Select(b => (b.Variable, 0.0, 1.0)).ToList();
            double OfUnit(double[] u) => EvalNormalizedOrReal(u.Select((t, i) => spec.Bounds[i].Lower + t * (spec.Bounds[i].Upper - spec.Bounds[i].Lower)).ToArray());
            double[] ToUnit(double[] p) => p.Select((v, i) => (v - spec.Bounds[i].Lower) / (spec.Bounds[i].Upper - spec.Bounds[i].Lower)).ToArray();
            switch (algo)
            {
                case OptimizationAlgorithm.Direct:
                    RunDirect(spec.Bounds, Math.Max(60, spec.MaxEvaluations), p => EvalNormalizedOrReal(p));
                    break;
                case OptimizationAlgorithm.VariableMetricBfgs:
                    RunVariableMetricBfgs(unit, ToUnit(start), spec.Tolerance, Math.Max(200 * d, spec.MaxEvaluations), OfUnit);
                    break;
                case OptimizationAlgorithm.Genetic:
                    RunGenetic(spec.Bounds, spec.GeneticPopulation, spec.GeneticGenerations, spec.GeneticMutationRate, p => EvalNormalizedOrReal(p));
                    break;
                case OptimizationAlgorithm.NelderMead:
                default:
                    Simplex(0.1);
                    break;
            }
            // The global searches find the region of the optimum, and a gradient search can stop at a kink; a simplex then finds the point.
            if (algo != OptimizationAlgorithm.NelderMead && bestRawObj < 1e20) Simplex(0.02);

            // A simplex can collapse before the optimum, so it is started again from its best point until that no longer helps.
            void Simplex(double size)
            {
                for (int round = 0; round < 6; round++, size *= 0.5)
                {
                    double before = bestRawObj;
                    RunNelderMead(ToUnit(bestRawObj < 1e20 ? bestPoint : start), size, spec.Tolerance * 1e-3, 200 * d, OfUnit);
                    if (round > 0 && before - bestRawObj <= spec.Tolerance * 1e-2 * Math.Max(1e-12, Math.Abs(bestRawObj))) break;
                }
            }
        }

        // The first solvable point of a sequence that fills the box evenly (Halton).
        double[] FirstSolvable(double[] fallback)
        {
            int[] primes = { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29 };
            for (int n = 1; n <= 200; n++)
            {
                var p = new double[d];
                for (int i = 0; i < d; i++)
                {
                    double u = 0, step = 1;
                    for (int k = n; k > 0; k /= primes[i % primes.Length]) { step /= primes[i % primes.Length]; u += step * (k % primes[i % primes.Length]); }
                    p[i] = spec.Bounds[i].Lower + u * (spec.Bounds[i].Upper - spec.Bounds[i].Lower);
                }
                if (EvalNormalizedOrReal(p) < 1e20) return p;
            }
            return fallback;
        }

        // Final verification at best feasible point
        if (!double.IsFinite(bestRawObj) || bestRawObj >= 1e20)
            bestRawObj = EvalNormalizedOrReal(bestPoint, trackBest: true);

        var res = new OptimizationResult
        {
            Converged = double.IsFinite(bestRawObj) && bestRawObj < 1e20,
            IsMaximize = spec.Maximize,
            ObjectiveVariable = spec.ObjectiveVariable,
            OptimalObjective = spec.Maximize ? -bestRawObj : bestRawObj,
            Evaluations = evals,
            AlgorithmUsed = algo.ToString()
        };
        if (!res.Converged) res.FailureMessage = $"The model solves nowhere in the range. {lastFailure}";
        for (int i = 0; i < d; i++)
            res.OptimalDecisionVariables[spec.Bounds[i].Variable] = bestPoint[i];
        if (res.Converged)
        {
            var best = new Dictionary<string, double>(baseOptions?.Overrides ?? new(), StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in res.OptimalDecisionVariables) best[name] = value;
            res.Solution = LseEngine.RunPrepared(prepared, best);
            // EES's sensitivity analysis: each variable by itself to both sides, by a part of its range.
            if (spec.SensitivityPercent > 0)
                foreach (var (name, lower, upper) in spec.Bounds)
                {
                    double at = res.OptimalDecisionVariables[name], step = (upper - lower) * spec.SensitivityPercent / 100;
                    (double, double?) Beside(double x)
                    {
                        x = Math.Clamp(x, lower, upper);
                        var solved = LseEngine.RunPrepared(prepared, new Dictionary<string, double>(best, StringComparer.OrdinalIgnoreCase) { [name] = x });
                        return (x, solved is { Succeeded: true, Store: { } store } && double.IsFinite(store.GetVariable(spec.ObjectiveVariable)) ? store.GetVariable(spec.ObjectiveVariable) : null);
                    }
                    var (low, atLow) = Beside(at - step);
                    var (high, atHigh) = Beside(at + step);
                    res.Sensitivity.Add(new(name, low, atLow, at, high, atHigh));
                }
        }
        return res;
    }

    private static void RunGoldenSection1D(double a, double b, double tol, int maxEval, Func<double, double> f)
    {
        double phi = (Math.Sqrt(5.0) - 1.0) / 2.0;
        double c = b - phi * (b - a);
        double d = a + phi * (b - a);
        double fc = f(c);
        double fd = f(d);
        int iter = 2;
        while (iter < maxEval && Math.Abs(b - a) > tol * Math.Max(1.0, Math.Abs(a) + Math.Abs(b)))
        {
            if (fc < fd)
            {
                b = d; d = c; fd = fc;
                c = b - phi * (b - a);
                fc = f(c);
            }
            else
            {
                a = c; c = d; fc = fd;
                d = a + phi * (b - a);
                fd = f(d);
            }
            iter++;
        }
        f(0.5 * (a + b));
    }

    /// <summary>
    /// Brent's Quadratic / Parabolic Approximation 1D optimizer (EES Quadratic Approximations parity).
    /// </summary>
    private static void RunQuadraticBrent1D(double a, double b, double tol, int maxEval, Func<double, double> f)
    {
        const double cg = 0.3819660112501051; // (3 - sqrt(5))/2
        double x = a + cg * (b - a);
        double w = x, v = x;
        double fx = f(x), fw = fx, fv = fx;
        double d = 0.0, e = 0.0;

        for (int iter = 0; iter < maxEval; iter++)
        {
            double xm = 0.5 * (a + b);
            double tol1 = tol * Math.Abs(x) + 1e-10;
            double tol2 = 2.0 * tol1;
            if (Math.Abs(x - xm) <= tol2 - 0.5 * (b - a)) break;

            bool useGolden = true;
            if (Math.Abs(e) > tol1)
            {
                double r = (x - w) * (fx - fv);
                double q = (x - v) * (fx - fw);
                double p = (x - v) * q - (x - w) * r;
                q = 2.0 * (q - r);
                if (q > 0.0) p = -p;
                q = Math.Abs(q);
                double etemp = e;
                e = d;
                if (Math.Abs(p) < Math.Abs(0.5 * q * etemp) && p > q * (a - x) && p < q * (b - x))
                {
                    d = p / q;
                    double uCand = x + d;
                    if (uCand - a < tol2 || b - uCand < tol2)
                        d = xm >= x ? tol1 : -tol1;
                    useGolden = false;
                }
            }

            if (useGolden)
            {
                e = x >= xm ? a - x : b - x;
                d = cg * e;
            }

            double u = Math.Abs(d) >= tol1 ? x + d : x + (d >= 0 ? tol1 : -tol1);
            double fu = f(u);

            if (fu <= fx)
            {
                if (u >= x) a = x; else b = x;
                v = w; fv = fw;
                w = x; fw = fx;
                x = u; fx = fu;
            }
            else
            {
                if (u < x) a = u; else b = u;
                if (fu <= fw || w == x)
                {
                    v = w; fv = fw;
                    w = u; fw = fu;
                }
                else if (fu <= fv || v == x || v == w)
                {
                    v = u; fv = fu;
                }
            }
        }
    }

    /// <summary>
    /// Jones-Perttunen-Stuckman DIRECT (DIviding RECTangles) global derivative-free optimizer (EES fn_8b535c).
    /// Operates in the unit hypercube [0,1]^d and maps linearly to box bounds.
    /// </summary>
    private sealed class DirectRect
    {
        public double[] Center;
        public double[] HalfLengths;
        public double Value;
        public double MaxHalfLength => HalfLengths.Max();
        public DirectRect(double[] c, double[] h, double v) { Center = c; HalfLengths = h; Value = v; }
    }

    private static void RunDirect(
        IReadOnlyList<(string Variable, double Lower, double Upper)> bounds,
        int maxEvals,
        Func<double[], double> f)
    {
        int d = bounds.Count;
        double[] ToReal(double[] u)
        {
            var r = new double[d];
            for (int i = 0; i < d; i++) r[i] = bounds[i].Lower + u[i] * (bounds[i].Upper - bounds[i].Lower);
            return r;
        }

        var c0 = Enumerable.Repeat(0.5, d).ToArray();
        var h0 = Enumerable.Repeat(0.5, d).ToArray();
        var rects = new List<DirectRect> { new(c0, h0, f(ToReal(c0))) };
        int used = 1;
        const double eps = 1e-4;

        while (used + 2 <= maxEvals)
        {
            int usedBefore = used;
            double fMin = rects.Min(r => r.Value);

            // Identify potentially optimal rectangles (lower convex envelope of (size, f))
            var bySize = rects
                .GroupBy(r => Math.Round(r.MaxHalfLength, 10))
                .Select(g => g.OrderBy(r => r.Value).First())
                .OrderBy(r => r.MaxHalfLength)
                .ToList();

            var potOpt = new List<DirectRect>();
            for (int i = 0; i < bySize.Count; i++)
            {
                var ri = bySize[i];
                double d_i = ri.MaxHalfLength;
                double maxLowerSlope = double.NegativeInfinity;
                double minUpperSlope = double.PositiveInfinity;
                for (int j = 0; j < bySize.Count; j++)
                {
                    if (j == i) continue;
                    var rj = bySize[j];
                    double d_j = rj.MaxHalfLength;
                    double slope = (rj.Value - ri.Value) / (d_j - d_i);
                    if (d_j < d_i && slope > maxLowerSlope) maxLowerSlope = slope;
                    if (d_j > d_i && slope < minUpperSlope) minUpperSlope = slope;
                }
                if (maxLowerSlope <= minUpperSlope)
                {
                    double k = double.IsFinite(minUpperSlope) ? Math.Max(0.0, minUpperSlope) : 0.0;
                    if (ri.Value - k * d_i <= fMin - eps * Math.Max(1.0, Math.Abs(fMin)) || bySize.Count == 1)
                        potOpt.Add(ri);
                }
            }
            if (potOpt.Count == 0) potOpt.Add(bySize[^1]);

            foreach (var rect in potOpt)
            {
                if (used >= maxEvals) break;
                double maxH = rect.MaxHalfLength;
                var longDims = Enumerable.Range(0, d).Where(k => Math.Abs(rect.HalfLengths[k] - maxH) <= 1e-10).ToList();
                double delta = (2.0 / 3.0) * maxH;

                var dimScores = new List<(int Dim, double BestVal, double[] PlusC, double PlusF, double[] MinusC, double MinusF)>();
                foreach (int dim in longDims)
                {
                    if (used + 2 > maxEvals) break;
                    var cp = (double[])rect.Center.Clone(); cp[dim] += delta;
                    var cm = (double[])rect.Center.Clone(); cm[dim] -= delta;
                    double fp = f(ToReal(cp));
                    double fm = f(ToReal(cm));
                    used += 2;
                    dimScores.Add((dim, Math.Min(fp, fm), cp, fp, cm, fm));
                }

                // Trisect along longest dimensions in ascending order of best child value
                foreach (var ds in dimScores.OrderBy(s => s.BestVal))
                {
                    rect.HalfLengths[ds.Dim] /= 3.0;
                    rects.Add(new DirectRect(ds.PlusC, (double[])rect.HalfLengths.Clone(), ds.PlusF));
                    rects.Add(new DirectRect(ds.MinusC, (double[])rect.HalfLengths.Clone(), ds.MinusF));
                }
            }
            if (used == usedBefore) break;
        }
    }

    /// <summary>
    /// Bounded BFGS Quasi-Newton / Variable Metric optimizer (EES Variable Metric parity).
    /// </summary>
    private static void RunVariableMetricBfgs(
        IReadOnlyList<(string Variable, double Lower, double Upper)> bounds,
        double[] start,
        double tol,
        int maxEvals,
        Func<double[], double> f)
    {
        int d = bounds.Count;
        var x = Vector<double>.Build.Dense(d, i => start[i]);
        var H = Matrix<double>.Build.DenseIdentity(d);
        int used = 0;

        double EvalVec(Vector<double> v)
        {
            used++;
            var arr = new double[d];
            for (int i = 0; i < d; i++) arr[i] = Math.Clamp(v[i], bounds[i].Lower, bounds[i].Upper);
            return f(arr);
        }

        Vector<double> Grad(Vector<double> v, double fv)
        {
            var g = Vector<double>.Build.Dense(d);
            for (int i = 0; i < d; i++)
            {
                double span = Math.Max(1e-8, bounds[i].Upper - bounds[i].Lower);
                double h = Math.Min(span * 1e-3, Math.Max(1e-6, 1e-5 * Math.Abs(v[i])));
                var vp = v.Clone(); vp[i] = Math.Clamp(v[i] + h, bounds[i].Lower, bounds[i].Upper);
                var vm = v.Clone(); vm[i] = Math.Clamp(v[i] - h, bounds[i].Lower, bounds[i].Upper);
                double denom = vp[i] - vm[i];
                if (denom <= 0) { g[i] = 0; continue; }
                double fp = EvalVec(vp);
                double fm = EvalVec(vm);
                // Beside a point that cannot be solved, the difference is taken on the other side.
                g[i] = fp < 1e20 && fm < 1e20 ? (fp - fm) / denom
                    : fp < 1e20 && vp[i] > v[i] ? (fp - fv) / (vp[i] - v[i])
                    : fm < 1e20 && v[i] > vm[i] ? (fv - fm) / (v[i] - vm[i]) : 0.0;
            }
            return g;
        }

        double fx = EvalVec(x);
        var g = Grad(x, fx);

        for (int iter = 0; iter < 80 && used < maxEvals; iter++)
        {
            if (g.L2Norm() < tol) break;
            var dir = -(H * g);
            if (dir.DotProduct(g) >= 0) { H = Matrix<double>.Build.DenseIdentity(d); dir = -g; }

            // Normalize overly large initial step to stay within box scale
            double maxRatio = 0.0;
            for (int i = 0; i < d; i++)
            {
                double span = Math.Max(1e-8, bounds[i].Upper - bounds[i].Lower);
                maxRatio = Math.Max(maxRatio, Math.Abs(dir[i]) / (0.5 * span));
            }
            if (maxRatio > 1.0) dir /= maxRatio;

            // Backtracking line search
            double alpha = 1.0;
            Vector<double>? xNext = null;
            double fNext = fx;
            for (int ls = 0; ls < 12 && used < maxEvals; ls++)
            {
                var cand = x + alpha * dir;
                for (int i = 0; i < d; i++) cand[i] = Math.Clamp(cand[i], bounds[i].Lower, bounds[i].Upper);
                double fc = EvalVec(cand);
                if (fc < fx)
                {
                    xNext = cand;
                    fNext = fc;
                    break;
                }
                alpha *= 0.5;
            }
            if (xNext == null) break;

            var s = xNext - x;
            if (s.L2Norm() < tol * Math.Max(1.0, x.L2Norm())) break;
            var gNext = Grad(xNext, fNext);
            var y = gNext - g;
            double ys = y.DotProduct(s);
            if (ys > 1e-14)
            {
                double rho = 1.0 / ys;
                var I = Matrix<double>.Build.DenseIdentity(d);
                var v1 = I - rho * s.OuterProduct(y);
                var v2 = I - rho * y.OuterProduct(s);
                H = v1 * H * v2 + rho * s.OuterProduct(s);
            }
            x = xNext; fx = fNext; g = gNext;
        }
    }

    private static void RunNelderMead(double[] start, double size, double tol, int maxEvals, Func<double[], double> f)
    {
        var obj = MathNet.Numerics.Optimization.ObjectiveFunction.Value(p => f(p.ToArray()));
        var step = Vector<double>.Build.Dense(start.Length, i => start[i] + size <= 1 ? size : -size);     // stay in the box
        try { MathNet.Numerics.Optimization.NelderMeadSimplex.Minimum(obj, Vector<double>.Build.DenseOfArray(start), step, tol, maxEvals); }
        catch (MathNet.Numerics.Optimization.MaximumIterationsException) { }     // the best point so far is kept
    }

    /// <summary>
    /// Real-coded elitist Genetic Algorithm (EES Pikaia/Genetic optimization parity).
    /// </summary>
    private static void RunGenetic(
        IReadOnlyList<(string Variable, double Lower, double Upper)> bounds,
        int popSize,
        int generations,
        double mutationRate,
        Func<double[], double> f)
    {
        int d = bounds.Count;
        popSize = Math.Clamp(popSize, 8, 128);
        generations = Math.Clamp(generations, 5, 200);
        var rng = new Random(1337);

        double[] RandomIndividual()
        {
            var ind = new double[d];
            for (int i = 0; i < d; i++)
                ind[i] = bounds[i].Lower + rng.NextDouble() * (bounds[i].Upper - bounds[i].Lower);
            return ind;
        }

        var pop = new List<(double[] Genes, double Fit)>(popSize);
        // Seed midpoint + Latin-style random population
        var mid = bounds.Select(b => 0.5 * (b.Lower + b.Upper)).ToArray();
        pop.Add((mid, f(mid)));
        for (int p = 1; p < popSize; p++)
        {
            var g = RandomIndividual();
            pop.Add((g, f(g)));
        }

        for (int gen = 0; gen < generations; gen++)
        {
            pop.Sort((a, b) => a.Fit.CompareTo(b.Fit));
            var nextPop = new List<(double[] Genes, double Fit)>(popSize) { pop[0], pop[1] }; // Elitism (top 2)

            while (nextPop.Count < popSize)
            {
                // Tournament selection (size 3)
                var p1 = Enumerable.Range(0, 3).Select(_ => pop[rng.Next(popSize)]).OrderBy(x => x.Fit).First().Genes;
                var p2 = Enumerable.Range(0, 3).Select(_ => pop[rng.Next(popSize)]).OrderBy(x => x.Fit).First().Genes;

                // BLX-alpha crossover + Gaussian mutation
                var child = new double[d];
                for (int i = 0; i < d; i++)
                {
                    double lo = Math.Min(p1[i], p2[i]);
                    double hi = Math.Max(p1[i], p2[i]);
                    double span = hi - lo;
                    double val = (lo - 0.25 * span) + rng.NextDouble() * (1.5 * span);
                    if (rng.NextDouble() < mutationRate)
                    {
                        double u1 = Math.Max(1e-12, rng.NextDouble());
                        double u2 = rng.NextDouble();
                        double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
                        val += z * 0.1 * (bounds[i].Upper - bounds[i].Lower);
                    }
                    child[i] = Math.Clamp(val, bounds[i].Lower, bounds[i].Upper);
                }
                nextPop.Add((child, f(child)));
            }
            pop = nextPop;
        }
    }
}
