// LibreSolvE.Core/Solver/TarjanBlockSolver.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.Optimization;

namespace LibreSolvE.Core.Solver;

public sealed record BlockDiagnostic(
    int BlockIndex,
    int Size,
    IReadOnlyList<string> Variables,
    IReadOnlyList<int> EquationLines,
    string Method,
    int Iterations,
    double MaxResidual,
    double ElapsedMs,
    bool Converged);

public sealed record EquationResidual(int Line, string Equation, double Residual);

public sealed class SolveReport
{
    public bool Converged { get; set; }
    public int TotalEquations { get; set; }
    public int TotalUnknowns { get; set; }
    public int BlockCount => Blocks.Count;
    public int MaxBlockSize => Blocks.Count == 0 ? 0 : Blocks.Max(b => b.Size);
    public double MaxResidual { get; set; }
    public double ElapsedMs { get; set; }
    public string? DiagnosticsMessage { get; set; }
    public List<BlockDiagnostic> Blocks { get; } = new();
    public List<EquationResidual> Residuals { get; } = new();
}

/// <summary>
/// Structural block-triangular equation solver using:
///   1. Maximum Cardinality Bipartite Matching (Hopcroft-Karp / Kuhn augmenting paths)
///   2. Tarjan's Strongly Connected Components (SCC) topological decomposition
///   3. Per-block numerical solvers:
///        - 1x1 explicit: O(1) direct evaluation
///        - 1x1 implicit: Damped Newton + Secant/Brent hybrid (tol 1e-12)
///        - kxk coupled:  Damped Newton-Raphson (central-difference Jacobian +
///                        Armijo line search + Levenberg-Marquardt damping fallback)
///                        respecting variable guess values and lower/upper bounds.
/// </summary>
public sealed class TarjanBlockSolver
{
    private readonly VariableStore _store;
    private readonly ExpressionEvaluatorVisitor _evaluator;
    private readonly SolverSettings _settings;

    public TarjanBlockSolver(
        VariableStore store,
        ExpressionEvaluatorVisitor evaluator,
        SolverSettings settings)
    {
        _store = store;
        _evaluator = evaluator;
        _settings = settings;
    }

    public SolveReport Solve(
        IReadOnlyList<EquationNode> equations,
        IReadOnlyList<string> unknowns,
        Func<ExpressionNode, HashSet<string>> collectVars)
    {
        var sw = Stopwatch.StartNew();
        var report = new SolveReport
        {
            TotalEquations = equations.Count,
            TotalUnknowns = unknowns.Count
        };

        if (unknowns.Count == 0)
        {
            report.Converged = VerifyResiduals(equations, report);
            report.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return report;
        }

        // Build incidence sets: for each equation i, which unknowns appear in it?
        var unknownIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < unknowns.Count; j++) unknownIndex[unknowns[j]] = j;

        var eqVars = new List<int>[equations.Count];
        for (int i = 0; i < equations.Count; i++)
        {
            var vars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            vars.UnionWith(collectVars(equations[i].LeftHandSide));
            vars.UnionWith(collectVars(equations[i].RightHandSide));
            eqVars[i] = vars.Where(v => unknownIndex.ContainsKey(v))
                            .Select(v => unknownIndex[v])
                            .Distinct()
                            .ToList();
        }

        // Square vs non-square check
        if (equations.Count != unknowns.Count)
        {
            // Overdetermined: try least-squares LM on the whole block; underdetermined: fail cleanly
            if (equations.Count < unknowns.Count)
            {
                report.Converged = false;
                report.DiagnosticsMessage = $"Underspecified system: {equations.Count} equations for {unknowns.Count} unknowns ({string.Join(", ", unknowns)}).";
                report.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                return report;
            }
            var lsDiag = SolveCoupledBlock(0, equations, unknowns, collectVars);
            report.Blocks.Add(lsDiag);
            report.Converged = lsDiag.Converged && VerifyResiduals(equations, report);
            report.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return report;
        }

        // 1. Maximum Cardinality Bipartite Matching (equation i -> variable matchEqToVar[i])
        int n = equations.Count;
        int[] matchVarToEq = Enumerable.Repeat(-1, n).ToArray();
        int[] matchEqToVar = Enumerable.Repeat(-1, n).ToArray();
        int matched = 0;

        for (int eq = 0; eq < n; eq++)
        {
            var visited = new bool[n];
            if (TryMatch(eq, eqVars, matchVarToEq, visited))
                matched++;
        }

        if (matched < n)
        {
            // Structurally singular subset — attempt full coupled block fallback before reporting
            var fallback = SolveCoupledBlock(0, equations, unknowns, collectVars);
            report.Blocks.Add(fallback);
            report.Converged = fallback.Converged && VerifyResiduals(equations, report);
            if (!report.Converged)
                report.DiagnosticsMessage = $"Structurally singular equation system ({matched}/{n} matched). Check redundant or missing equations.";
            report.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return report;
        }

        for (int v = 0; v < n; v++) matchEqToVar[matchVarToEq[v]] = v;

        // 2. Tarjan's Strongly Connected Components (SCC) on directed dependency graph
        // Edge u -> w means equation matched to variable u depends on variable w (u needs w solved first)
        var adj = new List<int>[n];
        for (int u = 0; u < n; u++)
        {
            int eq = matchVarToEq[u];
            adj[u] = eqVars[eq].Where(w => w != u).ToList();
        }

        var sccs = RunTarjanScc(n, adj);
        // Tarjan emits SCCs in reverse topological order of outgoing edges ->
        // Since u -> w means "u depends on w", w's SCC is emitted BEFORE u's SCC!
        // That means `sccs` is ALREADY in exact bottom-up solve order!

        bool allOk = true;
        for (int bIdx = 0; bIdx < sccs.Count; bIdx++)
        {
            var varIndices = sccs[bIdx];
            var blockVars = varIndices.Select(vi => unknowns[vi]).ToList();
            var blockEqs = varIndices.Select(vi => equations[matchVarToEq[vi]]).ToList();

            BlockDiagnostic diag;
            if (blockEqs.Count == 1)
            {
                diag = SolveScalarBlock(bIdx, blockEqs[0], blockVars[0], collectVars);
            }
            else
            {
                diag = SolveCoupledBlock(bIdx, blockEqs, blockVars, collectVars);
            }

            report.Blocks.Add(diag);
            if (!diag.Converged) allOk = false;
        }

        bool resOk = VerifyResiduals(equations, report);
        report.Converged = allOk && resOk;
        report.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        return report;
    }

    private static bool TryMatch(int eq, List<int>[] eqVars, int[] matchVarToEq, bool[] visited)
    {
        foreach (int v in eqVars[eq])
        {
            if (visited[v]) continue;
            visited[v] = true;
            if (matchVarToEq[v] == -1 || TryMatch(matchVarToEq[v], eqVars, matchVarToEq, visited))
            {
                matchVarToEq[v] = eq;
                return true;
            }
        }
        return false;
    }

    private static List<List<int>> RunTarjanScc(int n, List<int>[] adj)
    {
        int index = 0;
        int[] indices = Enumerable.Repeat(-1, n).ToArray();
        int[] lowlink = new int[n];
        bool[] onStack = new bool[n];
        var stack = new Stack<int>();
        var result = new List<List<int>>();

        void StrongConnect(int v)
        {
            indices[v] = lowlink[v] = index++;
            stack.Push(v);
            onStack[v] = true;

            foreach (int w in adj[v])
            {
                if (indices[w] == -1)
                {
                    StrongConnect(w);
                    lowlink[v] = Math.Min(lowlink[v], lowlink[w]);
                }
                else if (onStack[w])
                {
                    lowlink[v] = Math.Min(lowlink[v], indices[w]);
                }
            }

            if (lowlink[v] == indices[v])
            {
                var comp = new List<int>();
                while (true)
                {
                    int w = stack.Pop();
                    onStack[w] = false;
                    comp.Add(w);
                    if (w == v) break;
                }
                result.Add(comp);
            }
        }

        for (int v = 0; v < n; v++)
            if (indices[v] == -1) StrongConnect(v);

        return result;
    }

    private BlockDiagnostic SolveScalarBlock(
        int blockIdx,
        EquationNode eq,
        string varName,
        Func<ExpressionNode, HashSet<string>> collectVars)
    {
        var sw = Stopwatch.StartNew();

        // Fast path 1: explicit `x = rhs` where x does not appear in rhs
        if (eq.LeftHandSide is VariableNode lv &&
            string.Equals(lv.Name, varName, StringComparison.OrdinalIgnoreCase) &&
            !collectVars(eq.RightHandSide).Contains(varName))
        {
            double val = _evaluator.Evaluate(eq.RightHandSide);
            if (double.IsFinite(val))
            {
                _store.SetSolvedVariable(varName, ClampToBounds(varName, val));
                double res = Math.Abs(EvalResidual(eq));
                return new BlockDiagnostic(blockIdx, 1, new[] { varName }, new[] { eq.Line }, "Direct", 1, res, sw.Elapsed.TotalMilliseconds, res < 1e-6);
            }
        }

        // Fast path 2: explicit `lhs = x` where x does not appear in lhs
        if (eq.RightHandSide is VariableNode rv &&
            string.Equals(rv.Name, varName, StringComparison.OrdinalIgnoreCase) &&
            !collectVars(eq.LeftHandSide).Contains(varName))
        {
            double val = _evaluator.Evaluate(eq.LeftHandSide);
            if (double.IsFinite(val))
            {
                _store.SetSolvedVariable(varName, ClampToBounds(varName, val));
                double res = Math.Abs(EvalResidual(eq));
                return new BlockDiagnostic(blockIdx, 1, new[] { varName }, new[] { eq.Line }, "Direct", 1, res, sw.Elapsed.TotalMilliseconds, res < 1e-6);
            }
        }

        // Implicit 1D solve: Damped Newton + Secant with multi-start recovery
        double guess = GetInitialGuess(varName);
        double[] starts = { guess, guess == 0 ? 1.0 : guess * 2.0, 0.5, 10.0, -1.0, 100.0, 300.0 };
        double bestX = guess;
        double bestRes = double.PositiveInfinity;
        int totalIter = 0;
        double tol = Math.Min(_settings.Tolerance, 1e-10);

        foreach (double x0 in starts)
        {
            double x = ClampToBounds(varName, x0);
            for (int iter = 0; iter < 60; iter++)
            {
                totalIter++;
                double fx = EvalScalarAt(eq, varName, x);
                if (!double.IsFinite(fx)) break;
                double afx = Math.Abs(fx);
                if (afx < bestRes) { bestRes = afx; bestX = x; }
                if (afx <= tol)
                {
                    _store.SetSolvedVariable(varName, x);
                    return new BlockDiagnostic(blockIdx, 1, new[] { varName }, new[] { eq.Line }, "Newton-1D", totalIter, afx, sw.Elapsed.TotalMilliseconds, true);
                }

                double h = Math.Max(1e-7, 1e-7 * Math.Abs(x));
                double fp = EvalScalarAt(eq, varName, x + h);
                double fm = EvalScalarAt(eq, varName, x - h);
                double df = double.IsFinite(fp) && double.IsFinite(fm)
                    ? (fp - fm) / (2.0 * h)
                    : (double.IsFinite(fp) ? (fp - fx) / h : (fx - fm) / h);

                if (!double.IsFinite(df) || Math.Abs(df) < 1e-14)
                {
                    x = ClampToBounds(varName, x + (iter % 2 == 0 ? 0.5 : -0.5) * Math.Max(1.0, Math.Abs(x)));
                    continue;
                }

                double step = -fx / df;
                double maxStep = Math.Max(10.0, 5.0 * Math.Abs(x));
                if (Math.Abs(step) > maxStep) step = Math.Sign(step) * maxStep;

                // Backtracking line search
                double lambda = 1.0;
                double nextX = ClampToBounds(varName, x + step);
                double nextF = EvalScalarAt(eq, varName, nextX);
                while ((!double.IsFinite(nextF) || Math.Abs(nextF) >= afx) && lambda > 1e-4)
                {
                    lambda *= 0.5;
                    nextX = ClampToBounds(varName, x + lambda * step);
                    nextF = EvalScalarAt(eq, varName, nextX);
                }
                x = nextX;
                if (Math.Abs(lambda * step) < 1e-13 * Math.Max(1.0, Math.Abs(x)) && Math.Abs(nextF) < 1e-7)
                {
                    bestX = x; bestRes = Math.Abs(nextF);
                    break;
                }
            }
            if (bestRes <= Math.Max(tol, 1e-7)) break;
        }

        _store.SetSolvedVariable(varName, bestX);
        return new BlockDiagnostic(
            blockIdx, 1, new[] { varName }, new[] { eq.Line },
            "Newton-1D", totalIter, bestRes, sw.Elapsed.TotalMilliseconds,
            bestRes <= Math.Max(_settings.Tolerance * 10, 1e-5));
    }

    private BlockDiagnostic SolveCoupledBlock(
        int blockIdx,
        IReadOnlyList<EquationNode> blockEqs,
        IReadOnlyList<string> blockVars,
        Func<ExpressionNode, HashSet<string>> collectVars)
    {
        var sw = Stopwatch.StartNew();
        int m = blockEqs.Count;
        int n = blockVars.Count;
        double tol = Math.Min(_settings.Tolerance, 1e-10);
        int maxIter = Math.Max(120, _settings.MaxIterations);

        // Precompute exact structural sparsity map: varToEqs[j] = equation indices touching blockVars[j]
        var varIndex = new Dictionary<string, int>(n, StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < n; j++) varIndex[blockVars[j]] = j;

        var varToEqLists = new List<int>[n];
        for (int j = 0; j < n; j++) varToEqLists[j] = new List<int>();
        long nnz = 0;
        for (int i = 0; i < m; i++)
        {
            var varsInEq = collectVars(blockEqs[i].LeftHandSide);
            varsInEq.UnionWith(collectVars(blockEqs[i].RightHandSide));
            foreach (var v in varsInEq)
            {
                if (varIndex.TryGetValue(v, out int col))
                {
                    varToEqLists[col].Add(i);
                    nnz++;
                }
            }
        }
        var varToEqs = new int[n][];
        for (int j = 0; j < n; j++) varToEqs[j] = varToEqLists[j].ToArray();
        double density = m > 0 && n > 0 ? (double)nnz / ((double)m * n) : 1.0;
        bool useSparse = (m == n && n > 40 && density < 0.35);

        var x = Vector<double>.Build.Dense(n);
        for (int j = 0; j < n; j++) x[j] = ClampToBounds(blockVars[j], GetInitialGuess(blockVars[j]));

        // If user explicitly requested Nelder-Mead, honor it (for small blocks)
        if (_settings.SolverType == SolverType.NelderMead && n <= 30)
        {
            return SolveBlockNelderMead(blockIdx, blockEqs, blockVars, x, sw);
        }

        // Hybrid Sparse/Dense Damped Newton-Raphson + Levenberg-Marquardt regularization
        double lambdaLM = 1e-6;
        Vector<double> bestX = x.Clone();
        double bestInfNorm = double.PositiveInfinity;
        int iterUsed = 0;
        string methodLabel = useSparse ? "SparseNewton-RCM" : "Newton-LM";

        for (int iter = 0; iter < maxIter; iter++)
        {
            iterUsed = iter + 1;
            var f = EvalResidualVector(blockEqs, blockVars, x);
            double infNorm = MaxAbs(f);
            double l2Sq = f.DotProduct(f);

            if (infNorm < bestInfNorm)
            {
                bestInfNorm = infNorm;
                bestX = x.Clone();
            }

            if (infNorm <= tol)
            {
                CommitVariables(blockVars, x);
                return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                    methodLabel, iterUsed, infNorm, sw.Elapsed.TotalMilliseconds, true);
            }

            Vector<double>? dx = null;
            if (useSparse)
            {
                var entries = ComputeSparseJacobian(blockEqs, blockVars, x, f, varToEqs);
                var negF = new double[n];
                for (int i = 0; i < n; i++) negF[i] = -f[i];

                double? damp = lambdaLM > 1e-5 ? lambdaLM : null;
                var dxArr = SparseLinearSolver.Solve(n, entries, negF, damp);
                if (dxArr == null && !damp.HasValue)
                    dxArr = SparseLinearSolver.Solve(n, entries, negF, Math.Max(1e-4, lambdaLM));
                if (dxArr != null)
                    dx = Vector<double>.Build.DenseOfArray(dxArr);
            }
            else
            {
                // Sparsity-accelerated dense Jacobian J (m x n): only evaluates varToEqs[j] per column!
                var J = ComputeDenseJacobianSparseEval(blockEqs, blockVars, x, f, varToEqs);

                // Try pure Newton if square and well-conditioned (lambda small)
                if (m == n && lambdaLM <= 1e-5)
                {
                    try
                    {
                        var lu = J.LU();
                        if (Math.Abs(lu.Determinant) > 1e-24)
                            dx = lu.Solve(-f);
                    }
                    catch { dx = null; }
                }

                // Levenberg-Marquardt damped normal equations: (J^T J + lambda * diag) dx = -J^T f
                if (dx == null || dx.Any(v => !double.IsFinite(v)))
                {
                    var jt = J.Transpose();
                    var jtj = jt * J;
                    var rhs = -(jt * f);
                    for (int j = 0; j < n; j++)
                    {
                        double diag = Math.Max(1.0, jtj[j, j]);
                        jtj[j, j] += lambdaLM * diag;
                    }
                    try { dx = jtj.Solve(rhs); }
                    catch { dx = null; }
                }
            }

            if (dx == null || dx.Any(v => !double.IsFinite(v)))
            {
                lambdaLM = Math.Min(1e8, lambdaLM * 10.0);
                continue;
            }

            // Trust-region step cap
            double dxNorm = dx.L2Norm();
            double xNorm = Math.Max(1.0, x.L2Norm());
            double maxStep = 10.0 * xNorm;
            if (dxNorm > maxStep) dx *= maxStep / dxNorm;

            // Armijo backtracking line search
            bool accepted = false;
            double alpha = 1.0;
            for (int ls = 0; ls < 12; ls++)
            {
                var cand = x + alpha * dx;
                for (int j = 0; j < n; j++) cand[j] = ClampToBounds(blockVars[j], cand[j]);
                var fCand = EvalResidualVector(blockEqs, blockVars, cand);
                double candL2Sq = fCand.DotProduct(fCand);
                if (double.IsFinite(candL2Sq) && candL2Sq < l2Sq)
                {
                    x = cand;
                    lambdaLM = Math.Max(1e-9, lambdaLM * 0.3);
                    accepted = true;
                    break;
                }
                alpha *= 0.5;
            }

            if (!accepted)
            {
                lambdaLM = Math.Min(1e8, lambdaLM * 10.0);
                if (lambdaLM >= 1e8) break;
            }
        }

        CommitVariables(blockVars, bestX);
        if (bestInfNorm <= Math.Max(_settings.Tolerance * 10, 1e-5))
        {
            return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                methodLabel, iterUsed, bestInfNorm, sw.Elapsed.TotalMilliseconds, true);
        }

        if (n > 30)
        {
            return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                methodLabel, iterUsed, bestInfNorm, sw.Elapsed.TotalMilliseconds, false);
        }

        // Last-resort Nelder-Mead polish from bestX (small blocks only)
        return SolveBlockNelderMead(blockIdx, blockEqs, blockVars, bestX, sw);
    }

    private BlockDiagnostic SolveBlockNelderMead(
        int blockIdx,
        IReadOnlyList<EquationNode> blockEqs,
        IReadOnlyList<string> blockVars,
        Vector<double> initialGuess,
        Stopwatch sw)
    {
        var obj = ObjectiveFunction.Value(p =>
        {
            var r = EvalResidualVector(blockEqs, blockVars, p);
            double s = r.DotProduct(r);
            return double.IsFinite(s) ? s : 1e30;
        });

        try
        {
            var nm = new NelderMeadSimplex(1e-11, Math.Max(2000, _settings.MaxIterations * 4));
            var res = nm.FindMinimum(obj, initialGuess);
            var pt = res.MinimizingPoint;
            for (int j = 0; j < blockVars.Count; j++) pt[j] = ClampToBounds(blockVars[j], pt[j]);
            CommitVariables(blockVars, pt);
            var finalR = EvalResidualVector(blockEqs, blockVars, pt);
            double infNorm = MaxAbs(finalR);
            return new BlockDiagnostic(
                blockIdx, blockVars.Count, blockVars, blockEqs.Select(e => e.Line).ToList(),
                "NelderMead", res.Iterations, infNorm, sw.Elapsed.TotalMilliseconds,
                infNorm <= Math.Max(_settings.Tolerance * 10, 1e-5));
        }
        catch
        {
            CommitVariables(blockVars, initialGuess);
            return new BlockDiagnostic(
                blockIdx, blockVars.Count, blockVars, blockEqs.Select(e => e.Line).ToList(),
                "NelderMead", 0, double.PositiveInfinity, sw.Elapsed.TotalMilliseconds, false);
        }
    }

    private List<SparseLinearSolver.SparseEntry> ComputeSparseJacobian(
        IReadOnlyList<EquationNode> eqs,
        IReadOnlyList<string> vars,
        Vector<double> x,
        Vector<double> f0,
        int[][] varToEqs)
    {
        int n = vars.Count;
        bool useForwardOnly = n > 20;
        // Ensure store holds base vector x
        for (int j = 0; j < n; j++) _store.SetSolvedVariable(vars[j], x[j]);

        var entries = new List<SparseLinearSolver.SparseEntry>(n * 6);

        for (int j = 0; j < n; j++)
        {
            var touched = varToEqs[j];
            if (touched.Length == 0) continue;

            double xj = x[j];
            double h = Math.Max(1e-7, 1e-6 * Math.Abs(xj));

            _store.SetSolvedVariable(vars[j], xj + h);
            var fp = new double[touched.Length];
            bool allFpFinite = true;
            for (int k = 0; k < touched.Length; k++)
            {
                try
                {
                    fp[k] = EvalResidual(eqs[touched[k]]);
                    if (!double.IsFinite(fp[k])) allFpFinite = false;
                }
                catch { fp[k] = double.NaN; allFpFinite = false; }
            }

            if (useForwardOnly && allFpFinite)
            {
                _store.SetSolvedVariable(vars[j], xj);
                for (int k = 0; k < touched.Length; k++)
                {
                    int row = touched[k];
                    double val = (fp[k] - f0[row]) / h;
                    if (val != 0.0 && double.IsFinite(val))
                        entries.Add(new SparseLinearSolver.SparseEntry(row, j, val));
                }
                continue;
            }

            _store.SetSolvedVariable(vars[j], xj - h);
            var fm = new double[touched.Length];
            for (int k = 0; k < touched.Length; k++)
            {
                try { fm[k] = EvalResidual(eqs[touched[k]]); }
                catch { fm[k] = double.NaN; }
            }

            // Restore x[j] before moving to next column
            _store.SetSolvedVariable(vars[j], xj);

            for (int k = 0; k < touched.Length; k++)
            {
                int row = touched[k];
                double val;
                if (double.IsFinite(fp[k]) && double.IsFinite(fm[k]))
                    val = (fp[k] - fm[k]) / (2.0 * h);
                else if (double.IsFinite(fp[k]))
                    val = (fp[k] - f0[row]) / h;
                else if (double.IsFinite(fm[k]))
                    val = (f0[row] - fm[k]) / h;
                else
                    val = 0.0;

                if (val != 0.0 && double.IsFinite(val))
                    entries.Add(new SparseLinearSolver.SparseEntry(row, j, val));
            }
        }
        return entries;
    }

    private Matrix<double> ComputeDenseJacobianSparseEval(
        IReadOnlyList<EquationNode> eqs,
        IReadOnlyList<string> vars,
        Vector<double> x,
        Vector<double> f0,
        int[][] varToEqs)
    {
        int m = eqs.Count, n = vars.Count;
        var J = Matrix<double>.Build.Dense(m, n);
        var entries = ComputeSparseJacobian(eqs, vars, x, f0, varToEqs);
        foreach (var e in entries) J[e.Row, e.Col] = e.Value;
        return J;
    }

    private Vector<double> EvalResidualVector(IReadOnlyList<EquationNode> eqs, IReadOnlyList<string> vars, Vector<double> x)
    {
        for (int j = 0; j < vars.Count; j++)
            _store.SetSolvedVariable(vars[j], x[j]);

        var r = Vector<double>.Build.Dense(eqs.Count);
        for (int i = 0; i < eqs.Count; i++)
        {
            try
            {
                r[i] = EvalResidual(eqs[i]);
            }
            catch
            {
                r[i] = 1e15;
            }
        }
        return r;
    }

    private double EvalScalarAt(EquationNode eq, string varName, double val)
    {
        _store.SetSolvedVariable(varName, val);
        try { return EvalResidual(eq); }
        catch { return double.NaN; }
    }

    private double EvalResidual(EquationNode eq)
        => _evaluator.Evaluate(eq.LeftHandSide) - _evaluator.Evaluate(eq.RightHandSide);

    private bool VerifyResiduals(IReadOnlyList<EquationNode> equations, SolveReport report)
    {
        report.Residuals.Clear();
        double maxRes = 0.0;
        bool ok = true;
        double tol = Math.Max(_settings.Tolerance * 10, 1e-5);

        foreach (var eq in equations)
        {
            double lhs = _evaluator.Evaluate(eq.LeftHandSide);
            double rhs = _evaluator.Evaluate(eq.RightHandSide);
            double res = Math.Abs(lhs - rhs);
            double scale = Math.Max(1.0, Math.Max(Math.Abs(lhs), Math.Abs(rhs)));
            report.Residuals.Add(new EquationResidual(eq.Line, eq.ToString(), res));
            if (res > maxRes) maxRes = res;
            if (!double.IsFinite(res) || res > tol * scale) ok = false;
        }
        report.MaxResidual = maxRes;
        return ok;
    }

    private void CommitVariables(IReadOnlyList<string> vars, Vector<double> x)
    {
        for (int j = 0; j < vars.Count; j++)
            _store.SetSolvedVariable(vars[j], x[j]);
    }

    private double GetInitialGuess(string varName)
    {
        if (_settings.HasGuessValue(varName)) return _settings.GetGuessValue(varName);
        if (_store.HasGuessValue(varName)) return _store.GetGuessValue(varName);
        if (_store.HasVariable(varName) && double.IsFinite(_store.GetVariable(varName)))
            return _store.GetVariable(varName);
        int br = varName.IndexOf('[');
        if (br > 0)
        {
            string baseName = varName[..br];
            if (_settings.HasGuessValue(baseName)) return _settings.GetGuessValue(baseName);
            if (_store.HasGuessValue(baseName)) return _store.GetGuessValue(baseName);
        }
        return 1.0;
    }

    private double ClampToBounds(string varName, double value)
    {
        var vs = _settings.GetVariableSettings(varName);
        if (!vs.HasLowerBound && !vs.HasUpperBound)
        {
            int br = varName.IndexOf('[');
            if (br > 0) vs = _settings.GetVariableSettings(varName[..br]);
        }
        if (vs.HasLowerBound && value < vs.LowerBound) value = vs.LowerBound;
        if (vs.HasUpperBound && value > vs.UpperBound) value = vs.UpperBound;
        return value;
    }

    private static double MaxAbs(Vector<double> v)
    {
        double m = 0.0;
        for (int i = 0; i < v.Count; i++)
        {
            double a = Math.Abs(v[i]);
            if (!double.IsFinite(a)) return double.PositiveInfinity;
            if (a > m) m = a;
        }
        return m;
    }
}
