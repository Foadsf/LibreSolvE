using System.Diagnostics;
using LibreSolvE.Core.Ast;
using MathNet.Numerics.LinearAlgebra;

namespace LibreSolvE.Core.Solver;

/// <summary>
/// Tearing: most equations of a coupled block have the form variable = expression. Once a few variables are given, the others follow by
/// substitution, so that only these few are unknowns of Newton's method. The guesses of the others do not matter.
/// </summary>
public sealed partial class TarjanBlockSolver
{
    private const int MostTorn = 12;

    /// <summary>The variables to iterate on, the substitutions in their order, and the equations that are left to satisfy.</summary>
    private sealed record Torn(List<int> Unknowns, List<(string Variable, ExpressionNode Value)> Substitutions, List<EquationNode> Left);

    private static Torn? Tear(IReadOnlyList<EquationNode> eqs, IReadOnlyList<string> vars, Func<ExpressionNode, IReadOnlySet<string>> collectVars)
    {
        int n = vars.Count;
        var index = new Dictionary<string, int>(n, StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < n; j++) index[vars[j]] = j;
        int[] Needs(ExpressionNode e) => collectVars(e).Where(index.ContainsKey).Select(v => index[v]).Distinct().ToArray();

        var by = new (int Equation, ExpressionNode Value, int[] Needs)?[n];
        var left = new HashSet<int>(Enumerable.Range(0, eqs.Count));
        for (int i = 0; i < eqs.Count; i++)
            foreach (var (one, other) in new[] { (eqs[i].LeftHandSide, eqs[i].RightHandSide), (eqs[i].RightHandSide, eqs[i].LeftHandSide) })
                if (one is VariableNode v && index.TryGetValue(v.Name, out int j) && by[j] == null && Needs(other) is var needs && !needs.Contains(j))
                {
                    by[j] = (i, other, needs);
                    left.Remove(i);
                    break;
                }

        var unknowns = Enumerable.Range(0, n).Where(j => by[j] == null).ToList();
        var known = new HashSet<int>(unknowns);
        var order = new List<int>();
        while (known.Count < n)
        {
            var open = Enumerable.Range(0, n).Where(j => !known.Contains(j)).ToList();
            var ready = open.Where(j => by[j]!.Value.Needs.All(known.Contains)).ToList();
            if (ready.Count > 0)
            {
                order.AddRange(ready);
                known.UnionWith(ready);
                continue;
            }
            // A loop: the variable that most others wait for becomes an unknown, and its equation has to be satisfied.
            int cut = open.MaxBy(j => open.Count(k => by[k]!.Value.Needs.Contains(j)) * by[j]!.Value.Needs.Count(k => !known.Contains(k)));
            unknowns.Add(cut);
            known.Add(cut);
            left.Add(by[cut]!.Value.Equation);
            if (unknowns.Count > MostTorn) return null;
        }
        if (unknowns.Count == 0 || unknowns.Count > MostTorn || unknowns.Count >= n || unknowns.Count != left.Count) return null;
        return new Torn(unknowns, order.ConvertAll(j => (vars[j], by[j]!.Value.Value)), left.Order().Select(i => eqs[i]).ToList());
    }

    /// <summary>Newton's method on the torn block from <paramref name="start"/>; null when that does not lead to a solution.</summary>
    private BlockDiagnostic? SolveTorn(int blockIdx, IReadOnlyList<EquationNode> eqs, IReadOnlyList<string> vars, Vector<double> start, Func<ExpressionNode, IReadOnlySet<string>> collectVars, Stopwatch sw)
    {
        if (eqs.Count != vars.Count || Tear(eqs, vars, collectVars) is not { } torn) return null;
        var before = vars.Select(v => _store.HasVariable(v) ? _store.GetVariable(v) : double.NaN).ToArray();
        int k = torn.Unknowns.Count;

        // What is left of the equations, each relative to the size of its sides.
        double[]? At(double[] t)
        {
            try
            {
                for (int i = 0; i < k; i++) _store.SetSolvedVariable(vars[torn.Unknowns[i]], t[i]);
                foreach (var (variable, expression) in torn.Substitutions)
                {
                    double value = Eval(expression);
                    if (!double.IsFinite(value)) return null;
                    _store.SetSolvedVariable(variable, value);
                }
                var r = new double[k];
                for (int i = 0; i < k; i++)
                {
                    double a = Eval(torn.Left[i].LeftHandSide), b = Eval(torn.Left[i].RightHandSide);
                    r[i] = (a - b) / Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));
                    if (!double.IsFinite(r[i])) return null;
                }
                return r;
            }
            catch (Exception caught) when (caught is not OperationCanceledException) { return null; }
        }
        // A solution outside the bounds of a variable is none.
        BlockDiagnostic? Solution(double[] t, string method, int steps) =>
            At(t) != null && vars.All(v => Math.Abs(ClampToBounds(v, _store.GetVariable(v)) - _store.GetVariable(v)) <= 1e-9 * Math.Max(1, Math.Abs(_store.GetVariable(v))))
                ? new BlockDiagnostic(blockIdx, vars.Count, vars, eqs.Select(e => e.Line).ToList(), method, steps, eqs.Max(e => Math.Abs(EvalResidual(e))), sw.Elapsed.TotalMilliseconds, true, 0, false, true)
                : null;

        // One unknown can be searched for a change of sign, away from the guess in both directions.
        BlockDiagnostic? Search(double from)
        {
            string name = vars[torn.Unknowns[0]];
            double scale = Math.Max(1, Math.Abs(from));
            var points = new List<double> { from };
            for (double d = 0.02; d < 1e7; d *= 1.5) points.AddRange(new[] { from - d * scale, from + d * scale });
            var values = points.Select(p => ClampToBounds(name, p)).Distinct().Order().Select(p => (X: p, F: At(new[] { p })?[0] ?? double.NaN)).ToList();
            foreach (var (a, b) in values.Zip(values.Skip(1)).Where(p => p.First.F * p.Second.F <= 0).OrderBy(p => Math.Min(Math.Abs(p.First.X - from), Math.Abs(p.Second.X - from))))
            {
                var (low, high) = (a, b);
                for (int i = 1; i <= 200; i++)
                {
                    // Regula falsi every other step, bisection in between: fast near the end, and never slow.
                    double x = i % 2 == 0 ? (low.X + high.X) / 2 : low.X - low.F * (high.X - low.X) / (high.F - low.F);
                    if (!(x > low.X && x < high.X)) x = (low.X + high.X) / 2;
                    if (At(new[] { x })?[0] is not { } y) break;
                    if (Math.Abs(y) <= 1e-12 || high.X - low.X <= 1e-15 * Math.Max(1, Math.Abs(x)))
                    {
                        if (Math.Abs(y) <= 1e-9 && Solution(new[] { x }, "Search, 1 torn", i) is { } found) return found;
                        break; // a jump, not a root
                    }
                    if (y * low.F <= 0) high = (x, y); else low = (x, y);
                }
            }
            return null;
        }
        static double Largest(double[] v) => v.Max(Math.Abs);
        static double Squares(double[] v) => v.Sum(q => q * q);

        BlockDiagnostic? result = null;
        try
        {
            CommitVariables(vars, start);
            var t = torn.Unknowns.Select(j => start[j]).ToArray();
            var f = At(t);
            for (int iter = 1; f != null && iter <= 60; iter++)
            {
                if (Largest(f) <= 1e-12 || iter > 1 && Largest(f) <= 1e-10)
                {
                    result = Solution(t, $"Newton, {k} torn", iter);
                    break;
                }
                var jacobian = Matrix<double>.Build.Dense(k, k);
                bool usable = true;
                for (int j = 0; j < k && usable; j++)
                {
                    double keep = t[j], h = 1e-7 * Math.Max(1e-3, Math.Abs(keep));
                    t[j] = keep + h;
                    var g = At(t);
                    if (g == null) { h = -h; t[j] = keep + h; g = At(t); }
                    t[j] = keep;
                    if (g == null) usable = false;
                    else for (int i = 0; i < k; i++) jacobian[i, j] = (g[i] - f[i]) / h;
                }
                if (!usable) break;
                var step = jacobian.Solve(-Vector<double>.Build.Dense(f)).ToArray();
                if (!step.All(double.IsFinite)) break;

                double size = Squares(f);
                double[]? next = null;
                double part = 1;
                for (int half = 0; half < 20 && next == null; half++, part *= 0.5)
                {
                    var candidate = t.Select((v, j) => ClampToBounds(vars[torn.Unknowns[j]], v + part * step[j])).ToArray();
                    if (At(candidate) is { } g && Squares(g) < size) (next, f) = (candidate, g);
                }
                if (next == null) break;
                t = next;
            }
            if (result == null && k == 1) result = Search(start[torn.Unknowns[0]]);
        }
        finally
        {
            if (result == null)
                for (int j = 0; j < vars.Count; j++)
                    if (!double.IsNaN(before[j])) _store.SetSolvedVariable(vars[j], before[j]);
        }
        return result;
    }
}
