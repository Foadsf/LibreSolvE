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
    bool Converged,
    double ConditionLog10 = 0.0,
    bool IsIllConditioned = false,
    bool RetriedWithFallback = false,
    string? Warning = null,
    IReadOnlyList<int>? DependsOnBlocks = null);

public sealed record EquationResidual(EquationNode Source, double Residual, int BlockIndex = -1, double RelativeResidual = 0.0)
{
    public int Line => Source.Line;
    public string Equation => $"{Source.LeftHandSide} = {Source.RightHandSide}";
}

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
    /// <summary>More variables than equations. <see cref="FreeVariables"/> lists the ones that could be specified.</summary>
    public bool Underspecified { get; set; }
    public List<string> FreeVariables { get; } = new();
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
public sealed partial class TarjanBlockSolver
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
        Func<ExpressionNode, IReadOnlySet<string>> collectVars)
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
        var rowOf = new int[unknowns.Count];
        for (int i = 0; i < equations.Count; i++)
        {
            var row = new List<int>();
            foreach (string v in collectVars(equations[i].LeftHandSide)) Add(v);
            foreach (string v in collectVars(equations[i].RightHandSide)) Add(v);
            eqVars[i] = row;

            void Add(string v)
            {
                // Each unknown once: rowOf[j] is the last equation that was seen to have it.
                if (!unknownIndex.TryGetValue(v, out int j) || rowOf[j] == i + 1) return;
                rowOf[j] = i + 1;
                row.Add(j);
            }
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
            // Structurally singular subset - attempt full coupled block fallback before reporting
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
        if (_settings.HasSources) SolveSourcesFirst(sccs, adj, unknowns, unknownIndex);
        // Tarjan emits SCCs in reverse topological order of outgoing edges ->
        // Since u -> w means "u depends on w", w's SCC is emitted BEFORE u's SCC!
        // That means `sccs` is ALREADY in exact bottom-up solve order!

        // Build inter-block dependency DAG for Computational Flow Tree (EES TCompFlowForm parity)
        int[] varToBlock = new int[n];
        for (int bIdx = 0; bIdx < sccs.Count; bIdx++)
            foreach (int vi in sccs[bIdx]) varToBlock[vi] = bIdx;

        bool allOk = true;
        for (int bIdx = 0; bIdx < sccs.Count; bIdx++)
        {
            var varIndices = sccs[bIdx];
            var blockVars = varIndices.Select(vi => unknowns[vi]).ToList();
            var blockEqs = varIndices.Select(vi => equations[matchVarToEq[vi]]).ToList();
            var depBlocks = varIndices
                .SelectMany(vi => adj[vi])
                .Select(wi => varToBlock[wi])
                .Where(dep => dep != bIdx)
                .Distinct()
                .OrderBy(dep => dep)
                .ToList();

            if (_settings.HasSources) TakeFromSources(blockVars, name => unknownIndex.TryGetValue(name, out int i) && varToBlock[i] >= bIdx);

            BlockDiagnostic diag;
            if (blockEqs.Count == 1)
            {
                diag = SolveScalarBlock(bIdx, blockEqs[0], blockVars[0], collectVars);
            }
            else
            {
                bool canRetry = _settings.EnableFallbackRetry;
                diag = SolveCoupledBlock(bIdx, blockEqs, blockVars, collectVars, giveUpWhenStalled: canRetry);
                bool stalled = !diag.Converged && diag.Method == StalledMethod;
                // EES fn_a81cc0 fallback retry: if block fails convergence, retry once with central-diff full Jacobian & stronger damping
                if (!diag.Converged && _settings.EnableFallbackRetry)
                {
                    var retry = SolveCoupledBlock(bIdx, blockEqs, blockVars, collectVars, forceFallbackMode: true);
                    if (retry.Converged || retry.MaxResidual < diag.MaxResidual)
                        diag = retry with { RetriedWithFallback = true };
                }
                // Neither start converged quickly: let the first one use its whole budget and the last resorts after it.
                if (!diag.Converged && stalled)
                {
                    var patient = SolveCoupledBlock(bIdx, blockEqs, blockVars, collectVars);
                    if (patient.Converged || patient.MaxResidual < diag.MaxResidual) diag = patient;
                }
            }

            diag = diag with { DependsOnBlocks = depBlocks };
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
        Func<ExpressionNode, IReadOnlySet<string>> collectVars)
    {
        // Fast path 1: explicit `x = rhs` where x does not appear in rhs
        if (eq.LeftHandSide is VariableNode lv &&
            string.Equals(lv.Name, varName, StringComparison.OrdinalIgnoreCase) &&
            !collectVars(eq.RightHandSide).Contains(varName))
        {
            double val = Eval(eq.RightHandSide);
            if (double.IsFinite(val))
            {
                double x = ClampToBounds(varName, val);
                _store.SetSolvedVariable(varName, x);
                _settings.Trace?.Record([varName], _ => x, _store);
                double res = Math.Abs(x - val);
                return new BlockDiagnostic(blockIdx, 1, new[] { varName }, new[] { eq.Line }, "Direct", 1, res, 0, res < 1e-6);
            }
        }

        // Fast path 2: explicit `lhs = x` where x does not appear in lhs
        if (eq.RightHandSide is VariableNode rv &&
            string.Equals(rv.Name, varName, StringComparison.OrdinalIgnoreCase) &&
            !collectVars(eq.LeftHandSide).Contains(varName))
        {
            double val = Eval(eq.LeftHandSide);
            if (double.IsFinite(val))
            {
                double x = ClampToBounds(varName, val);
                _store.SetSolvedVariable(varName, x);
                _settings.Trace?.Record([varName], _ => x, _store);
                double res = Math.Abs(x - val);
                return new BlockDiagnostic(blockIdx, 1, new[] { varName }, new[] { eq.Line }, "Direct", 1, res, 0, res < 1e-6);
            }
        }

        var sw = Stopwatch.StartNew();

        // Implicit 1D solve: Damped Newton + multi-start + multi-scale bracketed Brent fallback (jumps across rational poles)
        double guess = GetInitialGuess(varName);
        double[] starts = { guess, guess == 0 ? 1.0 : guess * 2.0, 0.5, 10.0, -1.0, 100.0, 300.0, 1000.0, -100.0 };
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
                _settings.Trace?.Record([varName], _ => x, _store);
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

        // Fallback: multi-scale sign-change bracket scan + Illinois/Bisection (handles rational poles like eta = (h2s-h1)/(h2-h1))
        if (bestRes > Math.Max(_settings.Tolerance * 10, 1e-5))
        {
            var grid = new List<double>();
            double[] mag = { 1e-6, 1e-4, 1e-2, 0.1, 0.5, 1, 2, 5, 10, 25, 50, 100, 200, 300, 500, 800, 1200, 2000, 3500, 6000, 1e4, 5e4, 1e5, 1e6 };
            grid.Add(ClampToBounds(varName, 0.0));
            foreach (double m in mag)
            {
                grid.Add(ClampToBounds(varName, m));
                grid.Add(ClampToBounds(varName, -m));
            }
            var sortedGrid = grid.Distinct().OrderBy(v => v).ToList();
            double? prevX = null, prevF = null;
            foreach (double gx in sortedGrid)
            {
                double gf = EvalScalarAt(eq, varName, gx);
                totalIter++;
                if (!double.IsFinite(gf)) { prevX = null; prevF = null; continue; }
                if (Math.Abs(gf) < bestRes) { bestRes = Math.Abs(gf); bestX = gx; }
                if (prevX.HasValue && prevF.HasValue && prevF.Value * gf <= 0.0)
                {
                    double a = prevX.Value, fa = prevF.Value, b = gx, fb = gf;
                    for (int bi = 0; bi < 80; bi++)
                    {
                        double mid = 0.5 * (a + b);
                        double fm = EvalScalarAt(eq, varName, mid);
                        totalIter++;
                        if (!double.IsFinite(fm)) break;
                        if (Math.Abs(fm) < bestRes) { bestRes = Math.Abs(fm); bestX = mid; }
                        if (Math.Abs(fm) <= tol || Math.Abs(b - a) <= 1e-13 * Math.Max(1.0, Math.Abs(mid))) break;
                        if (fa * fm <= 0.0) { b = mid; fb = fm; }
                        else { a = mid; fa = fm; }
                    }
                    if (bestRes <= Math.Max(tol * 100, 1e-6)) break;
                }
                prevX = gx; prevF = gf;
            }
        }

        _store.SetSolvedVariable(varName, bestX);
        return new BlockDiagnostic(
            blockIdx, 1, new[] { varName }, new[] { eq.Line },
            "Newton-1D", totalIter, bestRes, sw.Elapsed.TotalMilliseconds,
            bestRes <= Math.Max(_settings.Tolerance * 10, 1e-5));
    }

    private const string StalledMethod = "Newton-LM-Stalled";
    private const int StallWindow = 30;

    private BlockDiagnostic SolveCoupledBlock(
        int blockIdx,
        IReadOnlyList<EquationNode> blockEqs,
        IReadOnlyList<string> blockVars,
        Func<ExpressionNode, IReadOnlySet<string>> collectVars,
        bool forceFallbackMode = false,
        bool giveUpWhenStalled = false)
    {
        var sw = Stopwatch.StartNew();
        int m = blockEqs.Count;
        int n = blockVars.Count;
        double tol = Math.Min(_settings.Tolerance, 1e-10);
        double changeTol = Math.Min(_settings.ChangeTolerance, 1e-9);
        int maxIter = Math.Max(120, _settings.MaxIterations);
        double maxMs = Math.Max(5.0, _settings.MaxTimeSeconds) * 1000.0;

        // Precompute exact structural sparsity map: varToEqs[j] = equation indices touching blockVars[j]
        var varIndex = new Dictionary<string, int>(n, StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < n; j++) varIndex[blockVars[j]] = j;

        var varToEqLists = new List<int>[n];
        for (int j = 0; j < n; j++) varToEqLists[j] = new List<int>();
        long nnz = 0;
        for (int i = 0; i < m; i++)
        {
            var varsInEq = new HashSet<string>(collectVars(blockEqs[i].LeftHandSide), StringComparer.OrdinalIgnoreCase);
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

        // Graph-coloring column partition (Curtis-Powell-Reid) for sparse Jacobian compression
        int[][]? colorGroups = useSparse ? BuildColumnColorGroups(m, n, varToEqs) : null;

        var x = Vector<double>.Build.Dense(n);
        for (int j = 0; j < n; j++)
        {
            double g = GetInitialGuess(blockVars[j]);
            if (forceFallbackMode)
                g = g == 0.0 ? 0.5 : g * 1.15;
            x[j] = ClampToBounds(blockVars[j], g);
        }
        StartFromPossibleStates(blockEqs, varIndex, x);
        Vector<double> start = x.Clone(), bestX = start;
        BlockDiagnostic? TryTorn() => forceFallbackMode ? null : SolveTorn(blockIdx, blockEqs, blockVars, start, collectVars, sw) ?? SolveTorn(blockIdx, blockEqs, blockVars, bestX, collectVars, sw);

        // If user explicitly requested Nelder-Mead, honor it (for small blocks)
        if (_settings.SolverType == SolverType.NelderMead && n <= 30)
        {
            return SolveBlockNelderMead(blockIdx, blockEqs, blockVars, x, sw);
        }

        // Hybrid Sparse/Dense Damped Newton-Raphson + Broyden Rank-1 + Levenberg-Marquardt regularization
        double lambdaLM = forceFallbackMode ? 1e-3 : 1e-6;
        bestX = x.Clone();
        double bestInfNorm = double.PositiveInfinity;
        int iterUsed = 0;
        string methodLabel = useSparse ? "SparseNewton-RCM" : (forceFallbackMode ? "Newton-LM-Retry" : "Newton-LM");

        Matrix<double>? broydenJ = null;
        int broydenSteps = 0;
        double condLog10 = 0.0;
        int singularRetries = 0;
        double stallReference = double.PositiveInfinity;
        SparseLinearSolver.Structure? structure = null, dampedStructure = null;

        for (int iter = 0; iter < maxIter; iter++)
        {
            if (sw.Elapsed.TotalMilliseconds > maxMs) break;
            iterUsed = iter + 1;
            _settings.Trace?.Record(blockVars, j => x[j], _store);
            var f = EvalResidualVector(blockEqs, blockVars, x);
            double infNorm = MaxAbs(f);
            double l2Sq = f.DotProduct(f);

            if (infNorm < bestInfNorm)
            {
                bestInfNorm = infNorm;
                bestX = x.Clone();
            }

            // Newton's method that is near a solution has it by now. Far from one, a few unknowns are easier than many.
            if (iter == 10 && TryTorn() is { } quicker) return quicker;

            // Less than a tenth gained in 30 iterations: a local minimum or a kink. Another start is a better use of the time.
            if (giveUpWhenStalled && iter > 0 && iter % StallWindow == 0)
            {
                if (bestInfNorm > 0.9 * stallReference && bestInfNorm > Math.Max(_settings.Tolerance * 10, 1e-5))
                    return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                        StalledMethod, iterUsed, bestInfNorm, sw.Elapsed.TotalMilliseconds, false, condLog10, condLog10 > 12.0, false);
                stallReference = bestInfNorm;
            }

            if (infNorm <= tol)
            {
                CommitVariables(blockVars, x);
                bool illCond = condLog10 > 12.0;
                return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                    methodLabel, iterUsed, infNorm, sw.Elapsed.TotalMilliseconds, true,
                    condLog10, illCond, forceFallbackMode,
                    illCond ? $"Block #{blockIdx} appears ill-conditioned (log10 cond ~ {condLog10:F1} > 12)." : null);
            }

            Vector<double>? dx = null;
            Matrix<double>? currentJ = null;

            if (useSparse)
            {
                var entries = colorGroups != null && colorGroups.Length < n && !forceFallbackMode
                    ? ComputeColoredSparseJacobian(blockEqs, blockVars, x, f, varToEqs, colorGroups)
                    : ComputeSparseJacobian(blockEqs, blockVars, x, f, varToEqs, forceCentral: forceFallbackMode);
                var negF = new double[n];
                for (int i = 0; i < n; i++) negF[i] = -f[i];

                double? damp = lambdaLM > 1e-5 ? lambdaLM : null;
                var dxArr = damp.HasValue ? SparseLinearSolver.Solve(n, entries, negF, ref dampedStructure, damp) : SparseLinearSolver.Solve(n, entries, negF, ref structure);
                if (dxArr == null && !damp.HasValue)
                    dxArr = SparseLinearSolver.Solve(n, entries, negF, ref dampedStructure, Math.Max(1e-4, lambdaLM));
                if (dxArr != null)
                    dx = Vector<double>.Build.DenseOfArray(dxArr);
            }
            else
            {
                bool useBroydenThisStep = _settings.EnableBroydenUpdates && !forceFallbackMode &&
                                          m == n && n <= 40 && broydenJ != null && broydenSteps < 3 && lambdaLM <= 1e-5;
                currentJ = useBroydenThisStep
                    ? broydenJ!
                    : ComputeDenseJacobianSparseEval(blockEqs, blockVars, x, f, varToEqs, forceCentral: forceFallbackMode);

                // Try pure Newton if square and well-conditioned (lambda small)
                if (m == n && lambdaLM <= 1e-5)
                {
                    try
                    {
                        var lu = currentJ.LU();
                        // Estimate condition number from U diagonal pivot ratio (EES fn_a813f0 > 12 decades warning)
                        double maxDiag = 0.0, minDiag = double.PositiveInfinity;
                        var uMat = lu.U;
                        for (int k = 0; k < n; k++)
                        {
                            double d = Math.Abs(uMat[k, k]);
                            if (d > maxDiag) maxDiag = d;
                            if (d < minDiag) minDiag = d;
                        }
                        if (maxDiag > 0 && minDiag > 0)
                            condLog10 = Math.Log10(maxDiag / minDiag);

                        double pivotFloor = singularRetries == 0 ? 1e-24 : 1e-35;
                        if (Math.Abs(lu.Determinant) > pivotFloor)
                            dx = lu.Solve(-f);
                        else if (singularRetries < 2)
                            singularRetries++;
                    }
                    catch (Exception caught) when (caught is not OperationCanceledException)
                    {
                        dx = null;
                        broydenJ = null;
                    }
                }

                // Levenberg-Marquardt damped normal equations: (J^T J + lambda * diag) dx = -J^T f
                if (dx == null || dx.Any(v => !double.IsFinite(v)))
                {
                    if (useBroydenThisStep)
                    {
                        // Recompute exact Jacobian before falling back to LM
                        broydenJ = null;
                        currentJ = ComputeDenseJacobianSparseEval(blockEqs, blockVars, x, f, varToEqs, forceCentral: true);
                    }
                    var jt = currentJ.Transpose();
                    var jtj = jt * currentJ;
                    var rhs = -(jt * f);
                    for (int j = 0; j < n; j++)
                    {
                        double diag = Math.Max(1.0, jtj[j, j]);
                        jtj[j, j] += lambdaLM * diag;
                    }
                    try { dx = jtj.Solve(rhs); }
                    catch (Exception caught) when (caught is not OperationCanceledException) { dx = null; }
                }
            }

            if (dx == null || dx.Any(v => !double.IsFinite(v)))
            {
                broydenJ = null;
                lambdaLM = Math.Min(1e8, lambdaLM * 10.0);
                continue;
            }

            // Trust-region step cap
            double dxNorm = dx.L2Norm();
            double xNorm = Math.Max(1.0, x.L2Norm());
            double maxStep = 10.0 * xNorm;
            if (dxNorm > maxStep) dx *= maxStep / dxNorm;

            // Backtracking line search (EES fn_a80f48 0.5x halving)
            bool accepted = false;
            double alpha = 1.0;
            Vector<double>? acceptedCand = null;
            Vector<double>? acceptedF = null;

            for (int ls = 0; ls < 12; ls++)
            {
                var cand = x + alpha * dx;
                for (int j = 0; j < n; j++) cand[j] = ClampToBounds(blockVars[j], cand[j]);
                var fCand = EvalResidualVector(blockEqs, blockVars, cand);
                double candL2Sq = fCand.DotProduct(fCand);
                if (double.IsFinite(candL2Sq) && candL2Sq < l2Sq)
                {
                    acceptedCand = cand;
                    acceptedF = fCand;
                    accepted = true;
                    break;
                }
                alpha *= 0.5;
            }

            if (accepted && acceptedCand != null && acceptedF != null)
            {
                var stepVec = acceptedCand - x;
                double maxDelta = MaxAbs(stepVec);
                double candInf = MaxAbs(acceptedF);

                // Broyden rank-1 update when step made strong progress on square dense block
                if (!useSparse && _settings.EnableBroydenUpdates && !forceFallbackMode && m == n && n <= 40 && currentJ != null)
                {
                    double sDotS = stepVec.DotProduct(stepVec);
                    if (sDotS > 1e-28 && candInf < infNorm * 0.65)
                    {
                        var df = acceptedF - f;
                        var residDiff = df - (currentJ * stepVec);
                        broydenJ = currentJ + residDiff.OuterProduct(stepVec) / sDotS;
                        broydenSteps++;
                    }
                    else
                    {
                        broydenJ = null;
                        broydenSteps = 0;
                    }
                }

                x = acceptedCand;
                lambdaLM = Math.Max(1e-9, lambdaLM * 0.3);

                // EES fn_a813f0 dual stopping criterion: allow step-change convergence ONLY after > 8 iterations
                if (iterUsed > 8 && maxDelta <= changeTol * Math.Max(1.0, MaxAbs(x)) && candInf <= Math.Max(tol * 1e3, 1e-6))
                {
                    CommitVariables(blockVars, x);
                    bool illCond = condLog10 > 12.0;
                    return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                        methodLabel, iterUsed, candInf, sw.Elapsed.TotalMilliseconds, true,
                        condLog10, illCond, forceFallbackMode,
                        illCond ? $"Block #{blockIdx} converged via change tolerance with elevated condition estimate (log10 ~ {condLog10:F1})." : null);
                }
            }
            else
            {
                broydenJ = null;
                broydenSteps = 0;
                lambdaLM = Math.Min(1e8, lambdaLM * 10.0);
                if (lambdaLM >= 1e8) break;
            }
        }

        CommitVariables(blockVars, bestX);
        if (bestInfNorm <= Math.Max(_settings.Tolerance * 10, 1e-5))
        {
            bool illCond = condLog10 > 12.0;
            return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                methodLabel, iterUsed, bestInfNorm, sw.Elapsed.TotalMilliseconds, true, condLog10, illCond, forceFallbackMode);
        }

        if (iterUsed <= 10 && TryTorn() is { } torn) return torn;

        if (n > 30)
        {
            return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                methodLabel, iterUsed, bestInfNorm, sw.Elapsed.TotalMilliseconds, false, condLog10, condLog10 > 12.0, forceFallbackMode);
        }

        // Positive fraction-to-the-boundary Newton-LM restart (essential for unbounded chemical equilibria like ChemEq.EES
        // where sqrt(y_O2) / ln(K) become NaN or trap at y_O2=0 if an unconstrained step jumps negative!)
        if (n <= 30)
        {
            var posRes = TryPositiveInteriorNewton(blockIdx, blockEqs, blockVars, varToEqs, tol, sw);
            if (posRes != null) return posRes;
        }

        // Last-resort Nelder-Mead polish from bestX (small blocks only)
        return SolveBlockNelderMead(blockIdx, blockEqs, blockVars, bestX, sw);
    }

    private BlockDiagnostic? TryPositiveInteriorNewton(
        int blockIdx,
        IReadOnlyList<EquationNode> blockEqs,
        IReadOnlyList<string> blockVars,
        int[][] varToEqs,
        double tol,
        Stopwatch sw)
    {
        int n = blockVars.Count;
        double[] seeds = { 0.5, 0.05, 5.0 };
        foreach (double seed in seeds)
        {
            var x = Vector<double>.Build.Dense(n);
            for (int j = 0; j < n; j++)
            {
                x[j] = Math.Max(1e-8, ClampToBounds(blockVars[j], seed));
            }

            double lam = 1e-4;
            for (int it = 0; it < 60; it++)
            {
                var f = EvalResidualVector(blockEqs, blockVars, x);
                double infNorm = MaxAbs(f);
                if (!double.IsFinite(infNorm)) break;
                if (infNorm <= Math.Max(tol, 1e-8))
                {
                    CommitVariables(blockVars, x);
                    return new BlockDiagnostic(blockIdx, n, blockVars, blockEqs.Select(e => e.Line).ToList(),
                        "Newton-LM-Pos", it + 1, infNorm, sw.Elapsed.TotalMilliseconds, true, 0.0, false, true);
                }

                var J = ComputeDenseJacobianSparseEval(blockEqs, blockVars, x, f, varToEqs, forceCentral: true);
                Vector<double>? dx = null;
                if (lam <= 1e-5)
                {
                    try { var lu = J.LU(); if (Math.Abs(lu.Determinant) > 1e-30) dx = lu.Solve(-f); } catch (Exception caught) when (caught is not OperationCanceledException) { }
                }
                if (dx == null || dx.Any(v => !double.IsFinite(v)))
                {
                    var jt = J.Transpose();
                    var jtj = jt * J;
                    for (int j = 0; j < n; j++) jtj[j, j] += lam * Math.Max(1.0, jtj[j, j]);
                    try { dx = jtj.Solve(-(jt * f)); } catch (Exception caught) when (caught is not OperationCanceledException) { dx = null; }
                }
                if (dx == null || dx.Any(v => !double.IsFinite(v))) { lam = Math.Min(1e8, lam * 10.0); continue; }

                // Fraction-to-the-boundary rule: keep every variable strictly positive (x_j > 0)
                double maxAlpha = 1.0;
                for (int j = 0; j < n; j++)
                {
                    if (dx[j] < 0 && x[j] + maxAlpha * dx[j] <= 0.0)
                        maxAlpha = Math.Min(maxAlpha, 0.95 * (-x[j] / dx[j]));
                }
                double l2Sq = f.DotProduct(f);
                bool accepted = false;
                double alpha = maxAlpha;
                for (int ls = 0; ls < 14; ls++)
                {
                    var cand = x + alpha * dx;
                    for (int j = 0; j < n; j++)
                        cand[j] = Math.Max(1e-12, ClampToBounds(blockVars[j], cand[j]));
                    var fc = EvalResidualVector(blockEqs, blockVars, cand);
                    double cL2 = fc.DotProduct(fc);
                    if (double.IsFinite(cL2) && cL2 < l2Sq)
                    {
                        x = cand;
                        lam = Math.Max(1e-9, lam * 0.3);
                        accepted = true;
                        break;
                    }
                    alpha *= 0.5;
                }
                if (!accepted) { lam = Math.Min(1e8, lam * 10.0); if (lam >= 1e8) break; }
            }
        }
        return null;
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

            // If Nelder-Mead brought us near a root (e.g. ChemEq.EES at 5.9e-5), polish with a fast damped Newton-LM pass!
            if (infNorm > Math.Max(_settings.Tolerance * 10, 1e-5) && double.IsFinite(infNorm) && infNorm < 10.0)
            {
                var px = pt.Clone();
                double lam = 1e-6;
                int nVars = blockVars.Count;
                var allRows = Enumerable.Range(0, blockEqs.Count).ToArray();
                var fullVarToEqs = Enumerable.Range(0, nVars).Select(_ => allRows).ToArray();
                for (int it = 0; it < 35; it++)
                {
                    var rf = EvalResidualVector(blockEqs, blockVars, px);
                    double rn = MaxAbs(rf);
                    if (rn < infNorm) { infNorm = rn; pt = px.Clone(); }
                    if (rn <= Math.Min(_settings.Tolerance, 1e-9)) break;
                    var jac = ComputeDenseJacobianSparseEval(blockEqs, blockVars, px, rf, fullVarToEqs, forceCentral: true);
                    var jt = jac.Transpose();
                    var jtj = jt * jac;
                    for (int j = 0; j < nVars; j++) jtj[j, j] += lam * Math.Max(1.0, jtj[j, j]);
                    Vector<double>? step = null;
                    try { step = jtj.Solve(-(jt * rf)); } catch (Exception caught) when (caught is not OperationCanceledException) { }
                    if (step == null || step.Any(v => !double.IsFinite(v))) { lam *= 10.0; continue; }
                    double curL2 = rf.DotProduct(rf);
                    bool okStep = false;
                    double a = 1.0;
                    for (int ls = 0; ls < 12; ls++)
                    {
                        var cand = px + a * step;
                        for (int j = 0; j < nVars; j++) cand[j] = ClampToBounds(blockVars[j], cand[j]);
                        var rc = EvalResidualVector(blockEqs, blockVars, cand);
                        double cL2 = rc.DotProduct(rc);
                        if (double.IsFinite(cL2) && cL2 < curL2)
                        {
                            px = cand;
                            lam = Math.Max(1e-9, lam * 0.3);
                            okStep = true;
                            break;
                        }
                        a *= 0.5;
                    }
                    if (!okStep) { lam *= 10.0; if (lam > 1e8) break; }
                }
                CommitVariables(blockVars, pt);
            }

            return new BlockDiagnostic(
                blockIdx, blockVars.Count, blockVars, blockEqs.Select(e => e.Line).ToList(),
                "NelderMead", res.Iterations, infNorm, sw.Elapsed.TotalMilliseconds,
                infNorm <= Math.Max(_settings.Tolerance * 10, 1e-5));
        }
        catch (Exception caught) when (caught is not OperationCanceledException)
        {
            CommitVariables(blockVars, initialGuess);
            return new BlockDiagnostic(
                blockIdx, blockVars.Count, blockVars, blockEqs.Select(e => e.Line).ToList(),
                "NelderMead", 0, double.PositiveInfinity, sw.Elapsed.TotalMilliseconds, false);
        }
    }

    /// <summary>
    /// Greedy distance-2 column graph coloring (Curtis-Powell-Reid): columns sharing no equation row
    /// receive the same color and can be perturbed simultaneously in a single residual sweep.
    /// </summary>
    private static int[][] BuildColumnColorGroups(int m, int n, int[][] varToEqs)
    {
        var eqToVars = new List<int>[m];
        for (int i = 0; i < m; i++) eqToVars[i] = new List<int>();
        for (int j = 0; j < n; j++)
            foreach (int row in varToEqs[j]) eqToVars[row].Add(j);

        var colors = new int[n];
        Array.Fill(colors, -1);
        var used = new int[n];
        Array.Fill(used, -1);
        int maxColor = 0;

        for (int j = 0; j < n; j++)
        {
            foreach (int row in varToEqs[j])
            {
                foreach (int nb in eqToVars[row])
                {
                    if (nb != j && colors[nb] >= 0)
                        used[colors[nb]] = j;
                }
            }
            int c = 0;
            while (c < n && used[c] == j) c++;
            colors[j] = c;
            if (c + 1 > maxColor) maxColor = c + 1;
        }

        var groups = new List<int>[maxColor];
        for (int c = 0; c < maxColor; c++) groups[c] = new List<int>();
        for (int j = 0; j < n; j++) groups[colors[j]].Add(j);
        return groups.Select(g => g.ToArray()).ToArray();
    }

    private List<SparseLinearSolver.SparseEntry> ComputeColoredSparseJacobian(
        IReadOnlyList<EquationNode> eqs,
        IReadOnlyList<string> vars,
        Vector<double> x,
        Vector<double> f0,
        int[][] varToEqs,
        int[][] colorGroups)
    {
        int n = vars.Count;
        for (int j = 0; j < n; j++) _store.SetSolvedVariable(vars[j], x[j]);

        var entries = new List<SparseLinearSolver.SparseEntry>(n * 6);
        var deltas = new double[n];

        foreach (var group in colorGroups)
        {
            // Perturb all structurally orthogonal columns in this color simultaneously
            foreach (int j in group)
            {
                double xj = x[j];
                double h = Math.Abs(xj) <= 1e-12 ? 1e-5 : 1e-5 * Math.Abs(xj);
                double xp = ClampToBounds(vars[j], xj + h);
                if (xp == xj) xp = ClampToBounds(vars[j], xj - h);
                deltas[j] = xp - xj;
                _store.SetSolvedVariable(vars[j], xp);
            }

            foreach (int j in group)
            {
                double dj = deltas[j];
                if (dj == 0.0) continue;
                foreach (int row in varToEqs[j])
                {
                    double fp;
                    try { fp = EvalResidual(eqs[row]); }
                    catch (Exception caught) when (caught is not OperationCanceledException) { fp = double.NaN; }
                    double val = double.IsFinite(fp) ? (fp - f0[row]) / dj : 0.0;
                    // Zeros as well, so that the matrix has the same structure in every iteration
                    entries.Add(new SparseLinearSolver.SparseEntry(row, j, double.IsFinite(val) ? val : 0.0));
                }
            }

            // Restore perturbed columns
            foreach (int j in group)
                _store.SetSolvedVariable(vars[j], x[j]);
        }

        return entries;
    }

    private List<SparseLinearSolver.SparseEntry> ComputeSparseJacobian(
        IReadOnlyList<EquationNode> eqs,
        IReadOnlyList<string> vars,
        Vector<double> x,
        Vector<double> f0,
        int[][] varToEqs,
        bool forceCentral = false)
    {
        int n = vars.Count;
        bool useForwardOnly = !forceCentral && n > 20;
        // Ensure store holds base vector x
        for (int j = 0; j < n; j++) _store.SetSolvedVariable(vars[j], x[j]);

        var entries = new List<SparseLinearSolver.SparseEntry>(n * 6);

        for (int j = 0; j < n; j++)
        {
            var touched = varToEqs[j];
            if (touched.Length == 0) continue;

            double xj = x[j];
            // EES fn_a7dc50 perturbation: 1.00001 * x (relative 1e-5) or x + 1e-5 near zero, bounds-aware
            double h = Math.Abs(xj) <= 1e-12 ? 1e-5 : 1e-5 * Math.Abs(xj);
            double xp = ClampToBounds(vars[j], xj + h);
            double dp = xp - xj;
            if (dp == 0.0)
            {
                // Variable sitting on upper bound -> automatic backward difference (fn_a7dc50)
                xp = ClampToBounds(vars[j], xj - h);
                dp = xp - xj;
            }
            if (dp == 0.0) continue; // lower == upper (fixed variable)

            _store.SetSolvedVariable(vars[j], xp);
            var fp = new double[touched.Length];
            bool allFpFinite = true;
            for (int k = 0; k < touched.Length; k++)
            {
                try
                {
                    fp[k] = EvalResidual(eqs[touched[k]]);
                    if (!double.IsFinite(fp[k])) allFpFinite = false;
                }
                catch (Exception caught) when (caught is not OperationCanceledException) { fp[k] = double.NaN; allFpFinite = false; }
            }

            if (useForwardOnly && allFpFinite)
            {
                _store.SetSolvedVariable(vars[j], xj);
                for (int k = 0; k < touched.Length; k++)
                {
                    int row = touched[k];
                    double val = (fp[k] - f0[row]) / dp;
                    // EES fn_a7dc50 adaptive step widening (up to 8x 10-fold retries) on zero derivative with nonzero residual
                    if (val == 0.0 && Math.Abs(f0[row]) > 1e-12)
                        val = WidenZeroDerivative(eqs[row], vars[j], xj, f0[row], dp);
                    if (val != 0.0 && double.IsFinite(val))
                        entries.Add(new SparseLinearSolver.SparseEntry(row, j, val));
                }
                continue;
            }

            double xm = ClampToBounds(vars[j], xj - Math.Abs(dp));
            double dm = xj - xm;
            var fm = new double[touched.Length];
            if (dm > 0.0)
            {
                _store.SetSolvedVariable(vars[j], xm);
                for (int k = 0; k < touched.Length; k++)
                {
                    try { fm[k] = EvalResidual(eqs[touched[k]]); }
                    catch (Exception caught) when (caught is not OperationCanceledException) { fm[k] = double.NaN; }
                }
            }
            else
            {
                Array.Fill(fm, double.NaN);
            }

            // Restore x[j] before moving to next column
            _store.SetSolvedVariable(vars[j], xj);

            for (int k = 0; k < touched.Length; k++)
            {
                int row = touched[k];
                double val;
                if (double.IsFinite(fp[k]) && double.IsFinite(fm[k]) && dp > 0.0 && dm > 0.0)
                    val = (fp[k] - fm[k]) / (dp + dm);
                else if (double.IsFinite(fp[k]))
                    val = (fp[k] - f0[row]) / dp;
                else if (double.IsFinite(fm[k]) && dm > 0.0)
                    val = (f0[row] - fm[k]) / dm;
                else
                    val = 0.0;

                if (val == 0.0 && Math.Abs(f0[row]) > 1e-12)
                    val = WidenZeroDerivative(eqs[row], vars[j], xj, f0[row], dp);

                if (val != 0.0 && double.IsFinite(val))
                    entries.Add(new SparseLinearSolver.SparseEntry(row, j, val));
            }
        }
        return entries;
    }

    /// <summary>
    /// EES fn_a7dc50 zero-derivative recovery: widens perturbation by 10x up to 8 times
    /// when a finite difference evaluates to 0 on a non-zero residual (piecewise/table plateaus).
    /// </summary>
    private double WidenZeroDerivative(EquationNode eq, string varName, double xj, double f0Row, double initialStep)
    {
        double step = initialStep;
        double result = 0.0;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            step *= 10.0;
            double cand = ClampToBounds(varName, xj + step);
            double actual = cand - xj;
            if (actual == 0.0) break;
            _store.SetSolvedVariable(varName, cand);
            try
            {
                double fNew = EvalResidual(eq);
                if (double.IsFinite(fNew))
                {
                    double df = (fNew - f0Row) / actual;
                    if (df != 0.0 && double.IsFinite(df))
                    {
                        result = df;
                        break;
                    }
                }
            }
            catch (Exception caught) when (caught is not OperationCanceledException) { break; }
        }
        _store.SetSolvedVariable(varName, xj);
        return result;
    }

    private Matrix<double> ComputeDenseJacobianSparseEval(
        IReadOnlyList<EquationNode> eqs,
        IReadOnlyList<string> vars,
        Vector<double> x,
        Vector<double> f0,
        int[][] varToEqs,
        bool forceCentral = false)
    {
        int m = eqs.Count, n = vars.Count;
        var J = Matrix<double>.Build.Dense(m, n);
        var entries = ComputeSparseJacobian(eqs, vars, x, f0, varToEqs, forceCentral);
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
            catch (Exception caught) when (caught is not OperationCanceledException)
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
        catch (Exception caught) when (caught is not OperationCanceledException) { return double.NaN; }
    }

    private double Eval(ExpressionNode e) => _evaluator.Compile(e).Value();

    private double EvalResidual(EquationNode eq)
    {
        try
        {
            // EES Enhanced Convergence: clear top-level rational denominators (L = A/B -> L*B - A)
            // so equations like `eps = Q/(C*(T_h - T_L))` and `K = y_CO*sqrt(y_O2)/y_CO2` become
            // pole-free smooth/linear residuals that converge even from poor default guesses.
            // (VerifyResiduals still checks the exact original |LHS - RHS| to reject any spurious den=0 root.)
            if (eq.RightHandSide is BinaryOperationNode rDiv && rDiv.Operator == BinaryOperator.Divide)
            {
                double l = Eval(eq.LeftHandSide);
                double num = Eval(rDiv.Left);
                double den = Eval(rDiv.Right);
                if (double.IsFinite(l) && double.IsFinite(num) && double.IsFinite(den))
                    return l * den - num;
            }
            if (eq.LeftHandSide is BinaryOperationNode lDiv && lDiv.Operator == BinaryOperator.Divide)
            {
                double num = Eval(lDiv.Left);
                double den = Eval(lDiv.Right);
                double r = Eval(eq.RightHandSide);
                if (double.IsFinite(num) && double.IsFinite(den) && double.IsFinite(r))
                    return num - r * den;
            }
            return Eval(eq.LeftHandSide) - Eval(eq.RightHandSide);
        }
        catch (Exception caught) when (caught is not OperationCanceledException)
        {
            return double.NaN;
        }
    }

    private bool VerifyResiduals(IReadOnlyList<EquationNode> equations, SolveReport report)
    {
        report.Residuals.Clear();
        double maxRes = 0.0;
        bool ok = true;
        double tol = Math.Max(_settings.Tolerance * 10, 1e-5);

        foreach (var eq in equations)
        {
            double lhs = Eval(eq.LeftHandSide);
            double rhs = Eval(eq.RightHandSide);
            double res = Math.Abs(lhs - rhs);
            double scale = Math.Max(1.0, Math.Max(Math.Abs(lhs), Math.Abs(rhs)));
            report.Residuals.Add(new EquationResidual(eq, res));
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

    /// <summary>
    /// Puts the blocks of variables that give another variable its guess or limits before the block of that variable. A source that itself
    /// depends on that variable stays where it is; the number in the Variable Info then counts.
    /// </summary>
    private void SolveSourcesFirst(List<List<int>> blocks, List<int>[] adj, IReadOnlyList<string> unknowns, Dictionary<string, int> unknownIndex)
    {
        int[] blockOf = new int[adj.Length];
        for (int b = 0; b < blocks.Count; b++) foreach (int v in blocks[b]) blockOf[v] = b;
        var needs = blocks.Select((vars, b) => vars.SelectMany(v => adj[v]).Select(v => blockOf[v]).Where(o => o != b).ToHashSet()).ToArray();
        bool Reaches(int from, int to)
        {
            var seen = new HashSet<int> { from };
            var open = new Stack<int>(seen);
            while (open.TryPop(out int b))
            {
                if (b == to) return true;
                foreach (int next in needs[b]) if (seen.Add(next)) open.Push(next);
            }
            return false;
        }
        bool moved = false;
        for (int v = 0; v < unknowns.Count; v++)
            foreach (string source in _settings.AllVariableSettings.TryGetValue(unknowns[v], out var info) ? info.Sources : Enumerable.Empty<string>())
                if (unknownIndex.TryGetValue(source, out int s) && !Reaches(blockOf[s], blockOf[v])) moved |= needs[blockOf[v]].Add(blockOf[s]);
        if (!moved) return;

        var ordered = new List<List<int>>();
        var entered = new bool[blocks.Count];
        var path = new Stack<(int Block, bool Leave)>(Enumerable.Range(0, blocks.Count).Reverse().Select(b => (b, false)));
        while (path.TryPop(out var step))
        {
            if (step.Leave) { ordered.Add(blocks[step.Block]); continue; }
            if (entered[step.Block]) continue;
            entered[step.Block] = true;
            path.Push((step.Block, true));
            foreach (int need in needs[step.Block]) if (!entered[need]) path.Push((need, false));
        }
        blocks.Clear();
        blocks.AddRange(ordered);
    }

    private void TakeFromSources(IReadOnlyList<string> variables, Func<string, bool> isUnsolved)
    {
        foreach (string name in variables)
        {
            if (!_settings.AllVariableSettings.TryGetValue(name, out var info)) continue;
            double? Value(string? source)
            {
                if (source == null || VariableSettings.VariablesOf(source).Any(n => isUnsolved(n) || !_store.HasVariable(n) || !double.IsFinite(_store.GetVariable(n)))) return null;
                if (VariableSettings.NameIn(source) is { } variable) return _store.GetVariable(variable);
                try { return Formula.Of(source) is { } formula && _evaluator.Evaluate(formula.Expression) is var v && double.IsFinite(v) ? v : null; }
                catch (Exception caught) when (caught is not OperationCanceledException) { return null; } // the number counts, as for a variable without a value
            }
            if (Value(info.GuessFrom) is { } guess) (info.GuessValue, info.HasGuessValue) = (guess, true);
            if (Value(info.LowerFrom) is { } lower) (info.LowerBound, info.HasLowerBound) = (lower, true);
            if (Value(info.UpperFrom) is { } upper) (info.UpperBound, info.HasUpperBound) = (upper, true);
        }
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

    /// <summary>
    /// A fluid has no properties at the default guess of 1 K, so an equation with such a call has no value there and gives no direction
    /// to go. Where that happens, the unknown temperatures, pressures and qualities in the call start at an ordinary state instead.
    /// Guesses given by the user stay.
    /// </summary>
    private void StartFromPossibleStates(IReadOnlyList<EquationNode> eqs, Dictionary<string, int> varIndex, Vector<double> x)
    {
        if (!eqs.Any(e => HasPropertyCall(e.LeftHandSide) || HasPropertyCall(e.RightHandSide))) return;
        foreach (var (name, j) in varIndex) _store.SetSolvedVariable(name, x[j]);
        foreach (var eq in eqs)
        {
            if (!HasPropertyCall(eq.LeftHandSide) && !HasPropertyCall(eq.RightHandSide)) continue;
            double now;
            try { now = EvalResidual(eq); }
            catch (Exception caught) when (caught is not OperationCanceledException) { now = double.NaN; }
            if (double.IsFinite(now)) continue;
            foreach (var argument in PropertyArguments(eq.LeftHandSide).Concat(PropertyArguments(eq.RightHandSide)))
            {
                if (argument.Value is not (VariableNode or ArrayAccessNode)) continue;
                string name = argument.Value is ArrayAccessNode a ? _evaluator.ResolveArrayName(a) : ((VariableNode)argument.Value).Name;
                if (!varIndex.TryGetValue(name, out int j) || GetInitialGuess(name) != 1.0 || _settings.HasGuessValue(name) || _store.HasGuessValue(name)) continue;
                double? start = argument.Name.ToUpperInvariant() switch
                {
                    "T" or "B" or "D" => Properties.ThermophysicalProperties.FromKelvin(300, _store.UnitSystem),
                    "P" => Properties.ThermophysicalProperties.FromPa(101325, _store.UnitSystem),
                    "X" or "R" => 0.5,
                    "W" => 0.01,
                    _ => null
                };
                if (start is { } value) _store.SetSolvedVariable(name, x[j] = ClampToBounds(name, value));
            }
        }
    }

    private static bool HasPropertyCall(ExpressionNode node) => PropertyArguments(node).Any();

    private static IEnumerable<NamedArgNode> PropertyArguments(ExpressionNode node) => node switch
    {
        FunctionCallNode f => (Properties.ThermophysicalProperties.IsPropertyFunction(f.FunctionName) ? f.Arguments.OfType<NamedArgNode>() : Enumerable.Empty<NamedArgNode>())
            .Concat(f.Arguments.SelectMany(PropertyArguments)),
        NamedArgNode n => PropertyArguments(n.Value),
        BinaryOperationNode b => PropertyArguments(b.Left).Concat(PropertyArguments(b.Right)),
        UnaryOperationNode u => PropertyArguments(u.Operand),
        _ => Enumerable.Empty<NamedArgNode>()
    };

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
