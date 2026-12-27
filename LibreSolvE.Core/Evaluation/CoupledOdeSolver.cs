// LibreSolvE.Core/Evaluation/CoupledOdeSolver.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Solver;

namespace LibreSolvE.Core.Evaluation;

public sealed record IntegralStateSpec(
    string DependentVar,
    ExpressionNode Integrand,
    string IndependentVar,
    double LowerLimit,
    double UpperLimit,
    double FixedStepSize,
    ExpressionNode? InitialOffsetExpr);

/// <summary>
/// Simultaneous coupled multi-variable ODE/DAE integrator supporting:
///   - Classic 4th-order Runge-Kutta (RK4) for fixed step size
///   - Dormand-Prince RK45 (5th-order embedded 4th-order) for adaptive step size
///     honoring $IntegralAutoStep Vary=... Min=... Max=... Reduce=... Increase=...
///   - Full DAE index-1 algebraic equation resolution at every RK stage
///     (including implicit state equations like `dydt + 4*t*y = -2*t`)
///   - $IntegralTable output with optional step interpolation.
/// </summary>
public sealed class CoupledOdeSolver
{
    private readonly VariableStore _store;
    private readonly ExpressionEvaluatorVisitor _evaluator;
    private readonly SolverSettings _solverSettings;
    private readonly List<IntegralStateSpec> _states;
    private readonly List<EquationNode> _helperEquations;
    private readonly Func<ExpressionNode, HashSet<string>> _collectVars;

    // $IntegralAutoStep parameters
    public bool VaryStepSize { get; set; } = true;
    public int MinSteps { get; set; } = 50;
    public int MaxSteps { get; set; } = 5000;
    public double ReduceThreshold { get; set; } = 1e-4;
    public double IncreaseThreshold { get; set; } = 1e-6;

    // Raw trajectory storage: independent var + all tracked variables
    public List<double> TimeHistory { get; } = new();
    public Dictionary<string, List<double>> Trajectory { get; } = new(StringComparer.OrdinalIgnoreCase);

    public CoupledOdeSolver(
        VariableStore store,
        ExpressionEvaluatorVisitor evaluator,
        SolverSettings solverSettings,
        List<IntegralStateSpec> states,
        List<EquationNode> helperEquations,
        Func<ExpressionNode, HashSet<string>> collectVars)
    {
        _store = store;
        _evaluator = evaluator;
        _solverSettings = solverSettings;
        _states = states;
        _helperEquations = helperEquations;
        _collectVars = collectVars;
    }

    public void Solve(IReadOnlyList<string> trackedVariables)
    {
        if (_states.Count == 0) return;

        string indVar = _states[0].IndependentVar;
        double t0 = _states[0].LowerLimit;
        double t1 = _states[0].UpperLimit;
        double fixedDt = _states.Select(s => s.FixedStepSize).FirstOrDefault(dt => dt > 0);
        int n = _states.Count;

        // Resolve initial state vector y(t0)
        var y = new double[n];
        _store.SetVariable(indVar, t0);
        for (int i = 0; i < n; i++)
        {
            var st = _states[i];
            if (st.InitialOffsetExpr != null)
            {
                y[i] = _evaluator.Evaluate(st.InitialOffsetExpr);
            }
            else if (_store.HasVariable($"{st.DependentVar}_initial"))
            {
                y[i] = _store.GetVariable($"{st.DependentVar}_initial");
            }
            else if (_store.HasVariable($"{st.DependentVar}_init"))
            {
                y[i] = _store.GetVariable($"{st.DependentVar}_init");
            }
            else if (_store.HasVariable($"{st.DependentVar}0"))
            {
                y[i] = _store.GetVariable($"{st.DependentVar}0");
            }
            else if (_store.HasVariable($"{st.DependentVar}_0"))
            {
                y[i] = _store.GetVariable($"{st.DependentVar}_0");
            }
            else if (_store.IsUserExplicitlySet(st.DependentVar))
            {
                y[i] = _store.GetVariable(st.DependentVar);
            }
            else
            {
                y[i] = 0.0;
            }
        }

        // Identify all helper unknown variables (solved at every RK stage)
        var stateVarSet = new HashSet<string>(_states.Select(s => s.DependentVar), StringComparer.OrdinalIgnoreCase);
        stateVarSet.Add(indVar);

        var helperUnknowns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in _helperEquations)
        {
            foreach (var v in _collectVars(eq.LeftHandSide).Concat(_collectVars(eq.RightHandSide)))
            {
                if (!stateVarSet.Contains(v) && !_store.IsExplicitlySet(v))
                    helperUnknowns.Add(v);
            }
        }
        var helperUnknownList = helperUnknowns.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();

        // Prepare trajectory buffers
        TimeHistory.Clear();
        Trajectory.Clear();
        Trajectory[indVar] = new List<double>();
        var allTracked = new HashSet<string>(trackedVariables, StringComparer.OrdinalIgnoreCase);
        foreach (var st in _states) allTracked.Add(st.DependentVar);
        foreach (var v in allTracked)
            if (!Trajectory.ContainsKey(v)) Trajectory[v] = new List<double>();

        // Record initial point at t0
        EvaluateDerivatives(indVar, t0, y, helperUnknownList);
        RecordPoint(indVar, t0, y, allTracked);

        double span = t1 - t0;
        if (Math.Abs(span) < 1e-15)
        {
            CommitFinalState(indVar, t1, y, helperUnknownList);
            return;
        }

        double dir = Math.Sign(span);
        if (fixedDt > 0)
        {
            // Classic RK4 with exact fixed step
            double dt = dir * Math.Abs(fixedDt);
            double t = t0;
            int guard = 0;
            while (dir * (t1 - t) > 1e-12 && ++guard <= 200_000)
            {
                if (dir * (t + dt - t1) > 0) dt = t1 - t;
                y = StepRk4(indVar, t, y, dt, helperUnknownList);
                t += dt;
                EvaluateDerivatives(indVar, t, y, helperUnknownList);
                RecordPoint(indVar, t, y, allTracked);
            }
        }
        else
        {
            // Adaptive Dormand-Prince RK45
            double hMin = Math.Abs(span) / Math.Max(MaxSteps, 200);
            double hMax = Math.Abs(span) / Math.Max(MinSteps, 10);
            double h = Math.Clamp(Math.Abs(span) / Math.Max(MinSteps, 100), hMin, hMax);
            double tol = Math.Clamp(ReduceThreshold, 1e-10, 1e-2);
            double t = t0;
            int steps = 0;
            int maxAllowed = Math.Max(MaxSteps * 2, 10_000);

            var k1 = EvaluateDerivatives(indVar, t, y, helperUnknownList);

            while (dir * (t1 - t) > 1e-12 && steps < maxAllowed)
            {
                double stepH = Math.Min(h, Math.Abs(t1 - t)) * dir;
                var (y5, y4, k7) = StepDormandPrince(indVar, t, y, k1, stepH, helperUnknownList);

                // Scaled RMS error norm
                double errSq = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double sc = tol * Math.Max(1.0, Math.Max(Math.Abs(y[i]), Math.Abs(y5[i])));
                    double d = (y5[i] - y4[i]) / sc;
                    errSq += d * d;
                }
                double err = Math.Sqrt(errSq / n);

                if (err <= 1.0 || Math.Abs(stepH) <= hMin * 1.05 || !VaryStepSize)
                {
                    t += stepH;
                    y = y5;
                    k1 = k7;
                    steps++;
                    EvaluateDerivatives(indVar, t, y, helperUnknownList);
                    RecordPoint(indVar, t, y, allTracked);

                    if (VaryStepSize)
                    {
                        double factor = err < 1e-12 ? 2.0 : 0.9 * Math.Pow(err, -0.2);
                        h = Math.Clamp(Math.Abs(stepH) * Math.Clamp(factor, 0.25, 2.5), hMin, hMax);
                    }
                }
                else
                {
                    double factor = Math.Clamp(0.9 * Math.Pow(err, -0.25), 0.1, 0.5);
                    h = Math.Max(hMin, Math.Abs(stepH) * factor);
                }
            }
        }

        CommitFinalState(indVar, t1, y, helperUnknownList);
    }

    private double[] StepRk4(string indVar, double t, double[] y, double dt, List<string> helperUnknowns)
    {
        int n = y.Length;
        var k1 = EvaluateDerivatives(indVar, t, y, helperUnknowns);
        var y2 = new double[n];
        for (int i = 0; i < n; i++) y2[i] = y[i] + 0.5 * dt * k1[i];
        var k2 = EvaluateDerivatives(indVar, t + 0.5 * dt, y2, helperUnknowns);
        var y3 = new double[n];
        for (int i = 0; i < n; i++) y3[i] = y[i] + 0.5 * dt * k2[i];
        var k3 = EvaluateDerivatives(indVar, t + 0.5 * dt, y3, helperUnknowns);
        var y4 = new double[n];
        for (int i = 0; i < n; i++) y4[i] = y[i] + dt * k3[i];
        var k4 = EvaluateDerivatives(indVar, t + dt, y4, helperUnknowns);

        var yNext = new double[n];
        for (int i = 0; i < n; i++)
            yNext[i] = y[i] + dt / 6.0 * (k1[i] + 2.0 * k2[i] + 2.0 * k3[i] + k4[i]);
        return yNext;
    }

    private (double[] y5, double[] y4, double[] k7) StepDormandPrince(
        string indVar, double t, double[] y, double[] k1, double h, List<string> helperUnknowns)
    {
        int n = y.Length;
        var yt = new double[n];

        // Stage 2
        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (1.0 / 5.0 * k1[i]);
        var k2 = EvaluateDerivatives(indVar, t + h / 5.0, yt, helperUnknowns);

        // Stage 3
        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (3.0 / 40.0 * k1[i] + 9.0 / 40.0 * k2[i]);
        var k3 = EvaluateDerivatives(indVar, t + 3.0 / 10.0 * h, yt, helperUnknowns);

        // Stage 4
        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (44.0 / 45.0 * k1[i] - 56.0 / 15.0 * k2[i] + 32.0 / 9.0 * k3[i]);
        var k4 = EvaluateDerivatives(indVar, t + 4.0 / 5.0 * h, yt, helperUnknowns);

        // Stage 5
        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (19372.0 / 6561.0 * k1[i] - 25360.0 / 2187.0 * k2[i] + 64448.0 / 6561.0 * k3[i] - 212.0 / 729.0 * k4[i]);
        var k5 = EvaluateDerivatives(indVar, t + 8.0 / 9.0 * h, yt, helperUnknowns);

        // Stage 6
        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (9017.0 / 3168.0 * k1[i] - 355.0 / 33.0 * k2[i] + 46732.0 / 5247.0 * k3[i] + 49.0 / 176.0 * k4[i] - 5103.0 / 18656.0 * k5[i]);
        var k6 = EvaluateDerivatives(indVar, t + h, yt, helperUnknowns);

        // 5th-order solution
        var y5 = new double[n];
        for (int i = 0; i < n; i++)
            y5[i] = y[i] + h * (35.0 / 384.0 * k1[i] + 500.0 / 1113.0 * k3[i] + 125.0 / 192.0 * k4[i] - 2187.0 / 6784.0 * k5[i] + 11.0 / 84.0 * k6[i]);

        // Stage 7 (FSAL)
        var k7 = EvaluateDerivatives(indVar, t + h, y5, helperUnknowns);

        // 4th-order embedded estimate
        var y4 = new double[n];
        for (int i = 0; i < n; i++)
            y4[i] = y[i] + h * (5179.0 / 57600.0 * k1[i] + 7571.0 / 16695.0 * k3[i] + 393.0 / 640.0 * k4[i] - 92097.0 / 339200.0 * k5[i] + 187.0 / 2100.0 * k6[i] + 1.0 / 40.0 * k7[i]);

        return (y5, y4, k7);
    }

    private double[] EvaluateDerivatives(string indVar, double t, double[] y, List<string> helperUnknowns)
    {
        _store.SetSolvedVariable(indVar, t);
        for (int i = 0; i < _states.Count; i++)
            _store.SetSolvedVariable(_states[i].DependentVar, y[i]);

        // Solve algebraic helper equations for this stage (fast O(1) direct pass + Tarjan fallback for implicit DAE)
        if (_helperEquations.Count > 0 && helperUnknowns.Count > 0)
        {
            var remainingEqs = new List<EquationNode>(_helperEquations);
            var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Fast explicit topological sweep
            bool progress = true;
            while (progress && remainingEqs.Count > 0)
            {
                progress = false;
                for (int i = remainingEqs.Count - 1; i >= 0; i--)
                {
                    var eq = remainingEqs[i];
                    if (eq.LeftHandSide is VariableNode lv &&
                        helperUnknowns.Contains(lv.Name, StringComparer.OrdinalIgnoreCase) &&
                        !resolved.Contains(lv.Name))
                    {
                        var rhsVars = _collectVars(eq.RightHandSide);
                        if (!rhsVars.Any(v => helperUnknowns.Contains(v, StringComparer.OrdinalIgnoreCase) && !resolved.Contains(v)))
                        {
                            double val = _evaluator.Evaluate(eq.RightHandSide);
                            _store.SetSolvedVariable(lv.Name, val);
                            resolved.Add(lv.Name);
                            remainingEqs.RemoveAt(i);
                            progress = true;
                        }
                    }
                }
            }

            // Implicit helper equations (e.g., `dydt + 4*t*y = -2*t`)
            if (remainingEqs.Count > 0)
            {
                var remUnknowns = helperUnknowns.Where(u => !resolved.Contains(u)).ToList();
                if (remUnknowns.Count > 0)
                {
                    var subSolver = new TarjanBlockSolver(_store, _evaluator, _solverSettings);
                    subSolver.Solve(remainingEqs, remUnknowns, _collectVars);
                }
            }
        }

        var dy = new double[_states.Count];
        for (int i = 0; i < _states.Count; i++)
            dy[i] = _evaluator.Evaluate(_states[i].Integrand);
        return dy;
    }

    private void RecordPoint(string indVar, double t, double[] y, HashSet<string> allTracked)
    {
        TimeHistory.Add(t);
        Trajectory[indVar].Add(t);
        foreach (var v in allTracked)
        {
            if (string.Equals(v, indVar, StringComparison.OrdinalIgnoreCase)) continue;
            Trajectory[v].Add(_store.HasVariable(v) ? _store.GetVariable(v) : double.NaN);
        }
    }

    private void CommitFinalState(string indVar, double t1, double[] y, List<string> helperUnknowns)
    {
        EvaluateDerivatives(indVar, t1, y, helperUnknowns);
        _store.SetSolvedVariable(indVar, t1);
        for (int i = 0; i < _states.Count; i++)
            _store.SetSolvedVariable(_states[i].DependentVar, y[i]);
    }

    public Dictionary<string, List<double>> BuildIntegralTable(string indVar, double outputStep, List<string> columns)
    {
        var table = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        if (TimeHistory.Count == 0) return table;

        var cols = columns.Count > 0
            ? columns
            : Trajectory.Keys.ToList();

        if (!cols.Any(c => string.Equals(c, indVar, StringComparison.OrdinalIgnoreCase)))
            cols.Insert(0, indVar);

        foreach (var c in cols) table[c] = new List<double>();

        if (outputStep <= 0)
        {
            for (int i = 0; i < TimeHistory.Count; i++)
            {
                foreach (var c in cols)
                {
                    if (Trajectory.TryGetValue(c, out var series) && i < series.Count)
                        table[c].Add(series[i]);
                    else
                        table[c].Add(_store.HasVariable(c) ? _store.GetVariable(c) : double.NaN);
                }
            }
            return table;
        }

        // Interpolate onto uniform outputStep grid
        double tStart = TimeHistory[0];
        double tEnd = TimeHistory[^1];
        double dir = Math.Sign(tEnd - tStart);
        if (dir == 0) dir = 1;
        double step = dir * Math.Abs(outputStep);
        int idx = 0;

        for (double t = tStart; dir * (tEnd - t) >= -1e-9; t += step)
        {
            double tClamped = dir > 0 ? Math.Min(t, tEnd) : Math.Max(t, tEnd);
            while (idx < TimeHistory.Count - 2 && dir * (TimeHistory[idx + 1] - tClamped) < 0)
                idx++;

            double tA = TimeHistory[idx];
            double tB = TimeHistory[Math.Min(idx + 1, TimeHistory.Count - 1)];
            double alpha = Math.Abs(tB - tA) < 1e-15 ? 0.0 : (tClamped - tA) / (tB - tA);

            foreach (var c in cols)
            {
                if (string.Equals(c, indVar, StringComparison.OrdinalIgnoreCase))
                    table[c].Add(tClamped);
                else if (Trajectory.TryGetValue(c, out var series) && series.Count == TimeHistory.Count)
                    table[c].Add(series[idx] * (1.0 - alpha) + series[Math.Min(idx + 1, series.Count - 1)] * alpha);
                else
                    table[c].Add(_store.HasVariable(c) ? _store.GetVariable(c) : double.NaN);
            }
        }
        return table;
    }
}
