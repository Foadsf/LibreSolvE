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
/// Simultaneous coupled multi-variable ODE/DAE/MOL-PDE integrator supporting:
///   - Classic 4th-order Runge-Kutta (RK4) for fixed step size
///   - Dormand-Prince RK45 (5th-order embedded 4th-order) for non-stiff adaptive ODEs
///   - L-stable Variable-Step Implicit BDF1/BDF2 with Sparse Newton-Raphson + RCM Banded LU
///     for stiff ODEs and 1D/2D Method-of-Lines (MOL) nonlinear PDE systems
///   - Precompiled O(N) topological helper evaluation + transitive sparse dependency graph
///   - Automatic stiffness detection (RK45 -> BDF2 handoff) and $IntegralAutoStep support
///   - $IntegralTable output with uniform step interpolation.
/// </summary>
public sealed class CoupledOdeSolver
{
    private readonly VariableStore _store;
    private readonly ExpressionEvaluatorVisitor _evaluator;
    private readonly SolverSettings _solverSettings;
    private readonly List<IntegralStateSpec> _states;
    private readonly List<EquationNode> _helperEquations;
    private readonly Func<ExpressionNode, HashSet<string>> _collectVars;

    // Precompiled fast evaluation plan (built once per Solve)
    private List<HelperStep> _explicitPlan = new();

    /// <summary>One algebraic variable: either given by an expression, or the only unknown of an equation that is linear in it.</summary>
    private sealed record HelperStep(string Var, ExpressionNode? Rhs, EquationNode Equation);

    private double ValueOf(HelperStep step)
    {
        if (step.Rhs != null) return _evaluator.Evaluate(step.Rhs);
        double ResidualAt(double x)
        {
            _store.SetSolvedVariable(step.Var, x);
            return _evaluator.Evaluate(step.Equation.LeftHandSide) - _evaluator.Evaluate(step.Equation.RightHandSide);
        }
        double r0 = ResidualAt(0), slope = ResidualAt(1) - r0;
        // Two more digits when the unit step is small or large against the solution.
        double x = -r0 / slope;
        if (double.IsFinite(x) && x != 0) x = -r0 * x / (ResidualAt(x) - r0);
        return x;
    }

    /// <summary>True when the expression is a sum of terms with at most one factor holding the variable, never in a denominator, power or function.</summary>
    private bool IsLinearIn(ExpressionNode node, string v)
    {
        if (!_collectVars(node).Contains(v)) return true;
        return node switch
        {
            VariableNode or ArrayAccessNode => true,
            UnaryOperationNode u => IsLinearIn(u.Operand, v),
            BinaryOperationNode { Operator: BinaryOperator.Add or BinaryOperator.Subtract } b => IsLinearIn(b.Left, v) && IsLinearIn(b.Right, v),
            BinaryOperationNode { Operator: BinaryOperator.Multiply } b => IsLinearIn(b.Left, v) && IsLinearIn(b.Right, v)
                && !(_collectVars(b.Left).Contains(v) && _collectVars(b.Right).Contains(v)),
            BinaryOperationNode { Operator: BinaryOperator.Divide } b => IsLinearIn(b.Left, v) && !_collectVars(b.Right).Contains(v),
            _ => false
        };
    }
    private List<EquationNode> _implicitEqs = new();
    private List<string> _implicitUnknowns = new();
    private int[][] _stateToAffectedHelpers = Array.Empty<int[]>();
    private int[][] _stateToAffectedDerivs = Array.Empty<int[]>();
    private bool _hasImplicitHelpers;
    private readonly IReadOnlySet<string> _constants;   // solved before the integration, not varying along it
    private SolverSettings? _implicitSettings;

    /// <summary>The last point at which the algebraic equations could not be solved, for the error message.</summary>
    public string? AlgebraicFailure { get; private set; }

    // $IntegralAutoStep parameters
    public bool VaryStepSize { get; set; } = true;
    public int MinSteps { get; set; } = 50;
    public int MaxSteps { get; set; } = 5000;
    public double ReduceThreshold { get; set; } = 1e-4;
    public double IncreaseThreshold { get; set; } = 1e-6;
    public string ActiveMethod { get; private set; } = "RK45";

    // Raw trajectory storage: independent var + all tracked variables
    public List<double> TimeHistory { get; } = new();
    public Dictionary<string, List<double>> Trajectory { get; } = new(StringComparer.OrdinalIgnoreCase);

    public CoupledOdeSolver(
        VariableStore store,
        ExpressionEvaluatorVisitor evaluator,
        SolverSettings solverSettings,
        List<IntegralStateSpec> states,
        List<EquationNode> helperEquations,
        Func<ExpressionNode, HashSet<string>> collectVars,
        IReadOnlySet<string>? constants = null)
    {
        _constants = constants ?? new HashSet<string>();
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
            else
            {
                // As in EES: Integral() starts at zero, an initial value is written as y = y_0 + Integral(...).
                y[i] = 0.0;
            }
        }

        // Precompile topological helper plan & sparse state->derivative dependency graph ONCE
        BuildEvaluationPlan(indVar);

        // Prepare trajectory buffers
        TimeHistory.Clear();
        Trajectory.Clear();
        Trajectory[indVar] = new List<double>();
        var allTracked = new HashSet<string>(trackedVariables, StringComparer.OrdinalIgnoreCase);
        foreach (var st in _states) allTracked.Add(st.DependentVar);
        foreach (var v in allTracked)
            if (!Trajectory.ContainsKey(v)) Trajectory[v] = new List<double>();

        // Record initial point at t0
        EvaluateDerivatives(indVar, t0, y);
        RecordPoint(indVar, t0, y, allTracked);

        double span = t1 - t0;
        if (Math.Abs(span) < 1e-15)
        {
            CommitFinalState(indVar, t1, y);
            return;
        }

        double dir = Math.Sign(span);
        var mode = _solverSettings.OdeMethod;

        if (mode == OdeIntegrationMethod.TrapezoidalRichardson)
        {
            ActiveMethod = "Trap-Richardson";
            y = IntegrateAdaptiveTrapezoidalRichardson(indVar, t0, t1, y, fixedDt, allTracked);
        }
        else if (mode == OdeIntegrationMethod.Bdf2 ||
            (mode == OdeIntegrationMethod.Auto && n >= 8 && fixedDt <= 0))
        {
            ActiveMethod = "BDF2-Sparse";
            y = IntegrateImplicitBdf2(indVar, t0, t1, y, fixedDt, allTracked);
        }
        else if (fixedDt > 0 && mode != OdeIntegrationMethod.Rk45)
        {
            ActiveMethod = "RK4";
            var start = (double[])y.Clone();
            y = IntegrateFixedRk4(indVar, t0, t1, y, dir * Math.Abs(fixedDt), allTracked, out bool unstable);
            if (unstable && mode == OdeIntegrationMethod.Auto)
            {
                // The step the model asks for is outside the stability limit of an explicit method. EES's implicit rule has none.
                ActiveMethod = "BDF2-Sparse";
                TimeHistory.Clear();
                foreach (var column in Trajectory.Values) column.Clear();
                _implicitSettings = null;
                AlgebraicFailure = null;
                EvaluateDerivatives(indVar, t0, start);
                RecordPoint(indVar, t0, start, allTracked);
                y = IntegrateImplicitBdf2(indVar, t0, t1, start, fixedDt, allTracked);
            }
        }
        else
        {
            ActiveMethod = "RK45";
            var (yOut, tReached, fellBackStiff) = IntegrateDormandPrince(indVar, t0, t1, y, allTracked, allowStiffHandoff: mode == OdeIntegrationMethod.Auto);
            y = yOut;
            if (fellBackStiff && dir * (t1 - tReached) > 1e-12)
            {
                ActiveMethod = "RK45->BDF2-Sparse";
                y = IntegrateImplicitBdf2(indVar, tReached, t1, y, 0.0, allTracked);
            }
        }

        CommitFinalState(indVar, t1, y);
    }

    private void BuildEvaluationPlan(string indVar)
    {
        int n = _states.Count;
        var stateVarIndex = new Dictionary<string, int>(n, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < n; i++) stateVarIndex[_states[i].DependentVar] = i;

        var stateVarSet = new HashSet<string>(stateVarIndex.Keys, StringComparer.OrdinalIgnoreCase) { indVar };
        var helperUnknowns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in _helperEquations)
        {
            foreach (var v in _collectVars(eq.LeftHandSide).Concat(_collectVars(eq.RightHandSide)))
            {
                if (!stateVarSet.Contains(v) && !_store.IsExplicitlySet(v) && !_constants.Contains(v))
                    helperUnknowns.Add(v);
            }
        }

        // Topological sort of explicit helper equations once
        _explicitPlan = new List<HelperStep>();
        var remainingEqs = new List<EquationNode>(_helperEquations);
        var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool progress = true;
        while (progress && remainingEqs.Count > 0)
        {
            progress = false;
            for (int i = remainingEqs.Count - 1; i >= 0; i--)
            {
                var eq = remainingEqs[i];
                if (eq.LeftHandSide is VariableNode lv &&
                    helperUnknowns.Contains(lv.Name) &&
                    !resolved.Contains(lv.Name))
                {
                    var rhsVars = _collectVars(eq.RightHandSide);
                    if (!rhsVars.Any(v => helperUnknowns.Contains(v) && !resolved.Contains(v)))
                    {
                        _explicitPlan.Add(new HelperStep(lv.Name, eq.RightHandSide, eq));
                        resolved.Add(lv.Name);
                        remainingEqs.RemoveAt(i);
                        progress = true;
                        continue;
                    }
                }
                var open = _collectVars(eq.LeftHandSide).Concat(_collectVars(eq.RightHandSide))
                    .Where(v => helperUnknowns.Contains(v) && !resolved.Contains(v)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
                if (open.Count == 1 && IsLinearIn(eq.LeftHandSide, open[0]) && IsLinearIn(eq.RightHandSide, open[0]))
                {
                    _explicitPlan.Add(new HelperStep(open[0], null, eq));
                    resolved.Add(open[0]);
                    remainingEqs.RemoveAt(i);
                    progress = true;
                }
            }
        }

        _implicitEqs = remainingEqs;
        _implicitUnknowns = helperUnknowns.Where(u => !resolved.Contains(u))
            .OrderBy(u => u, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _hasImplicitHelpers = _implicitEqs.Count > 0 && _implicitUnknowns.Count > 0;

        // Build transitive sparse dependency graph: which helpers and which state derivatives depend on y[j]?
        var helperDepsOnState = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        var stateHelpers = new List<int>[n];
        for (int j = 0; j < n; j++) stateHelpers[j] = new List<int>();

        for (int hIdx = 0; hIdx < _explicitPlan.Count; hIdx++)
        {
            var step = _explicitPlan[hIdx];
            string hVar = step.Var;
            var deps = new HashSet<int>();
            foreach (var v in step.Rhs != null ? _collectVars(step.Rhs) : _collectVars(step.Equation.LeftHandSide).Concat(_collectVars(step.Equation.RightHandSide)))
            {
                if (stateVarIndex.TryGetValue(v, out int sIdx)) deps.Add(sIdx);
                else if (helperDepsOnState.TryGetValue(v, out var inherited)) deps.UnionWith(inherited);
            }
            helperDepsOnState[hVar] = deps;
            foreach (int sIdx in deps) stateHelpers[sIdx].Add(hIdx);
        }

        var stateDerivs = new HashSet<int>[n];
        for (int j = 0; j < n; j++) stateDerivs[j] = new HashSet<int>();

        for (int i = 0; i < n; i++)
        {
            var integrandVars = _collectVars(_states[i].Integrand);
            if (_hasImplicitHelpers)
            {
                // Conservative: implicit DAE helpers can couple all states
                for (int j = 0; j < n; j++) stateDerivs[j].Add(i);
                continue;
            }

            foreach (var v in integrandVars)
            {
                if (stateVarIndex.TryGetValue(v, out int depIdx)) stateDerivs[depIdx].Add(i);
                else if (helperDepsOnState.TryGetValue(v, out var inherited))
                    foreach (int inhIdx in inherited) stateDerivs[inhIdx].Add(i);
            }
        }

        _stateToAffectedHelpers = new int[n][];
        _stateToAffectedDerivs = new int[n][];
        for (int j = 0; j < n; j++)
        {
            _stateToAffectedHelpers[j] = stateHelpers[j].ToArray();
            _stateToAffectedDerivs[j] = stateDerivs[j].OrderBy(x => x).ToArray();
        }
    }

    /// <summary>
    /// EES-faithful adaptive trapezoidal rule with step-doubling error control (5x / 2x / 0.5x)
    /// and 4th-order Richardson extrapolation (I_base + 4/3*I_half - 1/3*I_full), recovered from fn_c06370.
    /// </summary>
    private double[] IntegrateAdaptiveTrapezoidalRichardson(
        string indVar, double t0, double t1, double[] y0, double initialDt, HashSet<string> tracked)
    {
        int n = y0.Length;
        double span = t1 - t0;
        double dir = Math.Sign(span);
        double absSpan = Math.Abs(span);
        double minStep = absSpan / Math.Max(10, MaxSteps);
        double maxStep = absSpan / Math.Max(2, MinSteps);
        double h = initialDt > 0 ? Math.Clamp(Math.Abs(initialDt), minStep, maxStep) : Math.Clamp(absSpan / 100.0, minStep, maxStep);

        double[] y = (double[])y0.Clone();
        double t = t0;
        int steps = 0;

        while (steps < MaxSteps * 4 && Math.Abs(t1 - t) > 1e-12 * Math.Max(1.0, absSpan))
        {
            steps++;
            double rem = Math.Abs(t1 - t);
            double dt = dir * Math.Min(h, rem);

            // Predictor-corrector trapezoidal step (full step dt)
            double[] f0 = EvaluateDerivatives(indVar, t, y);
            double[] yFull = TrapStep(indVar, t, y, f0, dt);

            // Two half-steps (dt/2 + dt/2)
            double halfDt = 0.5 * dt;
            double[] yMid = TrapStep(indVar, t, y, f0, halfDt);
            double[] fMid = EvaluateDerivatives(indVar, t + halfDt, yMid);
            double[] yHalf = TrapStep(indVar, t + halfDt, yMid, fMid, halfDt);

            // Relative local error estimate guarded by 1e-12 (EES data_c068fc = 1e-12)
            double maxRelErr = 0.0;
            for (int i = 0; i < n; i++)
            {
                double deltaHalf = yHalf[i] - y[i];
                double deltaFull = yFull[i] - y[i];
                double denom = Math.Abs(deltaHalf);
                if (denom > 1e-12)
                {
                    double err = Math.Abs(deltaHalf - deltaFull) / denom;
                    if (err > maxRelErr) maxRelErr = err;
                }
            }

            if (maxRelErr > ReduceThreshold && h > minStep * 1.001)
            {
                h = Math.Max(minStep, h * 0.5);
                continue; // reject & retry with halved step
            }

            // 4th-order Richardson extrapolation: y_next = y + (4/3)*delta_half - (1/3)*delta_full
            for (int i = 0; i < n; i++)
            {
                double dHalf = yHalf[i] - y[i];
                double dFull = yFull[i] - y[i];
                y[i] = y[i] + (4.0 / 3.0) * dHalf - (1.0 / 3.0) * dFull;
            }
            t += dt;
            EvaluateDerivatives(indVar, t, y);
            RecordPoint(indVar, t, y, tracked);

            if (maxRelErr < IncreaseThreshold)
                h = Math.Min(maxStep, h * 5.0);
            else if (maxRelErr <= ReduceThreshold)
                h = Math.Min(maxStep, h * 2.0);
        }

        return y;
    }

    private double[] TrapStep(string indVar, double t, double[] y, double[] f0, double dt)
    {
        int n = y.Length;
        double[] yPred = new double[n];
        for (int i = 0; i < n; i++) yPred[i] = y[i] + dt * f0[i];
        // 2-iteration Heun/trapezoidal corrector for implicit stability
        double[] yCorr = yPred;
        for (int c = 0; c < 2; c++)
        {
            double[] f1 = EvaluateDerivatives(indVar, t + dt, yCorr);
            var next = new double[n];
            for (int i = 0; i < n; i++) next[i] = y[i] + 0.5 * dt * (f0[i] + f1[i]);
            yCorr = next;
        }
        return yCorr;
    }

    private double[] IntegrateFixedRk4(string indVar, double t0, double t1, double[] y, double dt, HashSet<string> allTracked, out bool unstable)
    {
        double dir = Math.Sign(t1 - t0);
        double t = t0;
        int guard = 0, stiffSteps = 0;
        unstable = false;
        while (dir * (t1 - t) > 1e-12 && ++guard <= 200_000)
        {
            if (dir * (t + dt - t1) > 0) dt = t1 - t;
            y = StepRk4(indVar, t, y, dt, out double stiffness);
            t += dt;
            stiffSteps = stiffness > 2.785 ? stiffSteps + 1 : 0;      // the real stability limit of RK4
            if (stiffSteps >= 5 || y.Any(v => !double.IsFinite(v))) { unstable = true; return y; }
            EvaluateDerivatives(indVar, t, y);
            RecordPoint(indVar, t, y, allTracked);
        }
        return y;
    }

    private (double[] y, double tReached, bool stiffFallback) IntegrateDormandPrince(
        string indVar, double t0, double t1, double[] y, HashSet<string> allTracked, bool allowStiffHandoff)
    {
        int n = y.Length;
        double span = t1 - t0;
        double dir = Math.Sign(span);
        double hMin = Math.Abs(span) * 1e-9;
        double hMax = Math.Abs(span) / Math.Max(MinSteps, 10);
        double h = Math.Clamp(Math.Abs(span) / Math.Max(MinSteps, 100), hMin, hMax);
        // $IntegralAutoStep's threshold refers to a second-order rule. A fifth-order one gives two more digits for little work.
        double tol = Math.Clamp(ReduceThreshold * 1e-2, 1e-12, 1e-4);
        var size = y.Select(Math.Abs).ToArray();        // the largest magnitude each state has had so far
        double t = t0;
        int steps = 0;
        int consecutiveRejects = 0;
        int totalRejects = 0;
        int maxAllowed = Math.Max(MaxSteps * 10, 100_000);

        var k1 = EvaluateDerivatives(indVar, t, y);

        while (dir * (t1 - t) > 1e-12 && steps < maxAllowed)
        {
            double stepH = Math.Min(h, Math.Abs(t1 - t)) * dir;
            var (y5, y4, k7) = StepDormandPrince(indVar, t, y, k1, stepH);

            double errSq = 0.0;
            bool finite = true;
            for (int i = 0; i < n; i++)
            {
                if (!double.IsFinite(y5[i]) || !double.IsFinite(y4[i])) { finite = false; break; }
                double reach = Math.Max(size[i], Math.Max(Math.Abs(y5[i]), Math.Abs(stepH * k1[i])));
                double d = y5[i] == y4[i] ? 0 : (y5[i] - y4[i]) / (tol * reach);
                errSq += d * d;
            }
            double err = finite ? Math.Sqrt(errSq / n) : double.PositiveInfinity;

            if (finite && (err <= 1.0 || Math.Abs(stepH) <= hMin * 1.05 || !VaryStepSize))
            {
                t += stepH;
                y = y5;
                k1 = k7;
                for (int i = 0; i < n; i++) size[i] = Math.Max(size[i], Math.Abs(y[i]));
                steps++;
                consecutiveRejects = 0;
                EvaluateDerivatives(indVar, t, y);
                RecordPoint(indVar, t, y, allTracked);

                if (VaryStepSize)
                {
                    double factor = err < 1e-12 ? 2.0 : 0.9 * Math.Pow(err, -0.2);
                    h = Math.Clamp(Math.Abs(stepH) * Math.Clamp(factor, 0.25, 2.5), hMin, hMax);
                }
            }
            else
            {
                consecutiveRejects++;
                totalRejects++;
                if (allowStiffHandoff && (consecutiveRejects >= 10 || (totalRejects >= 40 && Math.Abs(stepH) < Math.Abs(span) / 400.0)))
                {
                    return (y, t, true);
                }
                double factor = double.IsFinite(err) ? Math.Clamp(0.9 * Math.Pow(err, -0.25), 0.1, 0.5) : 0.2;
                h = Math.Max(hMin, Math.Abs(stepH) * factor);
            }
        }

        if (dir * (t1 - t) > 1e-12)
        {
            if (allowStiffHandoff) return (y, t, true);
            throw new InvalidOperationException($"The integration over {indVar} stopped at {t:G6}: more than {maxAllowed} steps are needed.");
        }
        return (y, t, false);
    }

    /// <summary>
    /// L-stable Adaptive Variable-Step Implicit BDF1/BDF2 integrator with Sparse Newton-Raphson.
    /// Completely eliminates the O(dx^2) diffusive CFL barrier on 1D/2D nonlinear PDE Method-of-Lines systems.
    /// </summary>
    private double[] IntegrateImplicitBdf2(
        string indVar, double t0, double t1, double[] y, double fixedDt, HashSet<string> allTracked)
    {
        int n = y.Length;
        double span = t1 - t0;
        double dir = Math.Sign(span);
        double absSpan = Math.Abs(span);
        double tol = Math.Clamp(ReduceThreshold, 1e-8, 1e-2);
        double hMin = absSpan / Math.Max(MaxSteps * 20, 100_000);
        double hMax = fixedDt > 0 ? Math.Abs(fixedDt) : absSpan / Math.Max(MinSteps, 20);
        double h = fixedDt > 0
            ? Math.Abs(fixedDt)
            : Math.Clamp(absSpan / Math.Max(MinSteps * 2, 100), hMin, hMax);

        double t = t0;
        double[] yCurr = (double[])y.Clone();
        double[]? yPrev = null;
        double hPrev = 0.0;
        var fCurr = EvaluateDerivatives(indVar, t, yCurr);

        int steps = 0;
        int maxStepsTotal = Math.Max(MaxSteps * 4, 20_000);

        while (dir * (t1 - t) > 1e-12 && steps < maxStepsTotal)
        {
            double stepMag = Math.Min(h, Math.Abs(t1 - t));
            double stepH = stepMag * dir;
            double tNext = t + stepH;
            bool useBdf2 = yPrev != null && hPrev > 0;

            // Variable-step BDF coefficients:
            //   BDF1: yNext - yCurr - h * f(tNext, yNext) = 0
            //   BDF2: yNext + c1*yCurr + c2*yPrev - beta*h * f(tNext, yNext) = 0
            double beta, c1, c2;
            if (!useBdf2)
            {
                beta = 1.0;
                c1 = -1.0;
                c2 = 0.0;
            }
            else
            {
                double rho = stepMag / hPrev;
                double a0 = (1.0 + 2.0 * rho) / (1.0 + rho);
                double a1 = -(1.0 + rho);
                double a2 = (rho * rho) / (1.0 + rho);
                beta = 1.0 / a0;
                c1 = a1 / a0;
                c2 = a2 / a0;
            }

            // Predictor guess (2nd-order linear extrapolation when BDF2, Euler when BDF1)
            var yPred = new double[n];
            if (useBdf2 && yPrev != null)
            {
                double r = stepMag / hPrev;
                for (int i = 0; i < n; i++)
                    yPred[i] = yCurr[i] + r * (yCurr[i] - yPrev[i]);
            }
            else
            {
                for (int i = 0; i < n; i++)
                    yPred[i] = yCurr[i] + stepH * fCurr[i];
            }

            // Solve nonlinear implicit step: G(yNext) = yNext + histTerm - beta * stepH * f(tNext, yNext) = 0
            var histTerm = new double[n];
            for (int i = 0; i < n; i++)
                histTerm[i] = c1 * yCurr[i] + (yPrev != null ? c2 * yPrev[i] : 0.0);

            var (converged, yNext, fNext, newtonIters) = SolveImplicitNewtonStep(
                indVar, tNext, yPred, histTerm, beta * stepH, tol);

            if (!converged)
            {
                if (stepMag <= hMin * 1.1)
                {
                    // Last-resort BDF1 fallback from yCurr
                    var hist1 = new double[n];
                    for (int i = 0; i < n; i++) hist1[i] = -yCurr[i];
                    (converged, yNext, fNext, newtonIters) = SolveImplicitNewtonStep(
                        indVar, tNext, yCurr, hist1, stepH, Math.Max(tol, 1e-4));
                    if (!converged)
                    {
                        throw new InvalidOperationException(
                            $"Implicit BDF2 failed to converge at {indVar}={tNext:G6} even at minimum step size {stepMag:G4}.");
                    }
                }
                else
                {
                    h = Math.Max(hMin, stepMag * 0.4);
                    continue;
                }
            }

            // Adaptive step-size error estimate (Milne / predictor-corrector LTE estimate)
            double err = 0.0;
            if (fixedDt <= 0 && VaryStepSize && useBdf2)
            {
                double rho = stepMag / hPrev;
                double lteScale = rho / (3.0 * (1.0 + rho));
                double errSq = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double sc = tol * Math.Max(1.0, Math.Max(Math.Abs(yCurr[i]), Math.Abs(yNext[i])));
                    double d = lteScale * (yNext[i] - yPred[i]) / sc;
                    errSq += d * d;
                }
                err = Math.Sqrt(errSq / n);

                if (err > 1.5 && stepMag > hMin * 1.1)
                {
                    double shrink = Math.Clamp(0.85 * Math.Pow(err, -1.0 / 3.0), 0.2, 0.6);
                    h = Math.Max(hMin, stepMag * shrink);
                    continue;
                }
            }

            // Accept step
            yPrev = yCurr;
            hPrev = stepMag;
            yCurr = yNext;
            fCurr = fNext;
            t = tNext;
            steps++;

            EvaluateDerivatives(indVar, t, yCurr);
            RecordPoint(indVar, t, yCurr, allTracked);

            if (fixedDt <= 0 && VaryStepSize)
            {
                double factor;
                if (!useBdf2)
                    factor = newtonIters <= 4 ? 1.5 : 1.0;
                else if (err < 1e-9)
                    factor = 2.0;
                else
                    factor = Math.Clamp(0.9 * Math.Pow(err, -1.0 / 3.0), 0.4, newtonIters <= 5 ? 2.0 : 1.2);
                h = Math.Clamp(stepMag * factor, hMin, hMax);
            }
        }

        return yCurr;
    }

    private (bool Converged, double[] Y, double[] F, int Iterations) SolveImplicitNewtonStep(
        string indVar,
        double tNext,
        double[] yInit,
        double[] histTerm,
        double betaH,
        double odeTol)
    {
        int n = yInit.Length;
        var y = (double[])yInit.Clone();
        var g = new double[n];
        double newtonTol = Math.Min(odeTol * 0.05, 1e-9);
        int maxNewton = 18;

        var f = EvaluateDerivatives(indVar, tNext, y);
        double maxG = 0.0;
        for (int i = 0; i < n; i++)
        {
            g[i] = y[i] + histTerm[i] - betaH * f[i];
            if (!double.IsFinite(g[i])) return (false, y, f, 0);
            double ag = Math.Abs(g[i]);
            if (ag > maxG) maxG = ag;
        }
        if (maxG <= newtonTol) return (true, y, f, 0);

        for (int iter = 1; iter <= maxNewton; iter++)
        {
            // Assemble sparse Newton matrix M = I - betaH * (df/dy)
            var entries = AssembleSparseImplicitJacobian(indVar, tNext, y, f, betaH);
            var rhs = new double[n];
            for (int i = 0; i < n; i++) rhs[i] = -g[i];

            var dy = SparseLinearSolver.Solve(n, entries, rhs);
            if (dy == null)
                dy = SparseLinearSolver.Solve(n, entries, rhs, 1e-3);
            if (dy == null)
                return (false, y, f, iter);

            // Backtracking line search to guarantee monotone residual drop
            double alpha = 1.0;
            bool accepted = false;
            var yCand = new double[n];
            double[] fCand = f;
            double candMaxG = double.PositiveInfinity;

            for (int ls = 0; ls < 8; ls++)
            {
                for (int i = 0; i < n; i++) yCand[i] = y[i] + alpha * dy[i];
                fCand = EvaluateDerivatives(indVar, tNext, yCand);
                candMaxG = 0.0;
                bool ok = true;
                for (int i = 0; i < n; i++)
                {
                    double gi = yCand[i] + histTerm[i] - betaH * fCand[i];
                    if (!double.IsFinite(gi)) { ok = false; break; }
                    g[i] = gi;
                    double ag = Math.Abs(gi);
                    if (ag > candMaxG) candMaxG = ag;
                }
                if (ok && (candMaxG < maxG * 0.999 || candMaxG <= newtonTol))
                {
                    accepted = true;
                    break;
                }
                alpha *= 0.5;
            }

            if (!accepted) return (false, y, f, iter);

            y = yCand;
            f = fCand;
            maxG = candMaxG;

            double maxDy = 0.0, maxY = 1.0;
            for (int i = 0; i < n; i++)
            {
                maxDy = Math.Max(maxDy, Math.Abs(alpha * dy[i]));
                maxY = Math.Max(maxY, Math.Abs(y[i]));
            }

            if (maxG <= newtonTol || (maxDy <= newtonTol * maxY && maxG <= Math.Max(newtonTol * 100, 1e-6)))
                return (true, y, f, iter);
        }

        return (maxG <= Math.Max(odeTol * 0.25, 1e-5), y, f, maxNewton);
    }

    private List<SparseLinearSolver.SparseEntry> AssembleSparseImplicitJacobian(
        string indVar, double t, double[] y, double[] f0, double betaH)
    {
        int n = y.Length;
        var entries = new List<SparseLinearSolver.SparseEntry>(n * 7);

        // Ensure store is synced at base state (t, y)
        EvaluateDerivatives(indVar, t, y);

        if (_hasImplicitHelpers)
        {
            // Conservative full column evaluation when implicit algebraic helpers exist
            var yPert = (double[])y.Clone();
            for (int j = 0; j < n; j++)
            {
                double yj = y[j];
                double eps = Math.Max(1e-7, 1e-6 * Math.Abs(yj));
                yPert[j] = yj + eps;
                var fp = EvaluateDerivatives(indVar, t, yPert);
                yPert[j] = yj;
                for (int i = 0; i < n; i++)
                {
                    double df = (fp[i] - f0[i]) / eps;
                    double mVal = (i == j ? 1.0 : 0.0) - betaH * df;
                    if (i == j || Math.Abs(mVal) > 1e-15)
                        entries.Add(new SparseLinearSolver.SparseEntry(i, j, mVal));
                }
            }
            return entries;
        }

        // Fast sparse perturbation: only re-evaluate helpers & derivatives downstream of y[j]!
        var savedHelperVals = new double[_explicitPlan.Count];
        for (int hIdx = 0; hIdx < _explicitPlan.Count; hIdx++)
            savedHelperVals[hIdx] = _store.GetVariable(_explicitPlan[hIdx].Var);

        for (int j = 0; j < n; j++)
        {
            double yj = y[j];
            double eps = Math.Max(1e-7, 1e-6 * Math.Abs(yj));
            var affectedHelpers = _stateToAffectedHelpers[j];
            var affectedDerivs = _stateToAffectedDerivs[j];

            _store.SetSolvedVariable(_states[j].DependentVar, yj + eps);
            for (int k = 0; k < affectedHelpers.Length; k++)
            {
                int hIdx = affectedHelpers[k];
                double hv = ValueOf(_explicitPlan[hIdx]);
                _store.SetSolvedVariable(_explicitPlan[hIdx].Var, hv);
            }

            bool diagWritten = false;
            for (int k = 0; k < affectedDerivs.Length; k++)
            {
                int row = affectedDerivs[k];
                double fp = _evaluator.Evaluate(_states[row].Integrand);
                double df = (fp - f0[row]) / eps;
                double mVal = (row == j ? 1.0 : 0.0) - betaH * df;
                if (row == j) diagWritten = true;
                if (row == j || Math.Abs(mVal) > 1e-15)
                    entries.Add(new SparseLinearSolver.SparseEntry(row, j, mVal));
            }
            if (!diagWritten)
                entries.Add(new SparseLinearSolver.SparseEntry(j, j, 1.0));

            // Restore y[j] and affected helper values
            _store.SetSolvedVariable(_states[j].DependentVar, yj);
            for (int k = 0; k < affectedHelpers.Length; k++)
            {
                int hIdx = affectedHelpers[k];
                _store.SetSolvedVariable(_explicitPlan[hIdx].Var, savedHelperVals[hIdx]);
            }
        }

        return entries;
    }

    private double[] StepRk4(string indVar, double t, double[] y, double dt, out double stiffness)
    {
        int n = y.Length;
        var k1 = EvaluateDerivatives(indVar, t, y);
        var y2 = new double[n];
        for (int i = 0; i < n; i++) y2[i] = y[i] + 0.5 * dt * k1[i];
        var k2 = EvaluateDerivatives(indVar, t + 0.5 * dt, y2);
        var y3 = new double[n];
        for (int i = 0; i < n; i++) y3[i] = y[i] + 0.5 * dt * k2[i];
        var k3 = EvaluateDerivatives(indVar, t + 0.5 * dt, y3);
        var y4 = new double[n];
        for (int i = 0; i < n; i++) y4[i] = y[i] + dt * k3[i];
        var k4 = EvaluateDerivatives(indVar, t + dt, y4);

        // |k3 - k2| / |y3 - y2| estimates the largest eigenvalue in play.
        double df = 0, dy = 0;
        for (int i = 0; i < n; i++)
        {
            df += (k3[i] - k2[i]) * (k3[i] - k2[i]);
            dy += (y3[i] - y2[i]) * (y3[i] - y2[i]);
        }
        stiffness = dy > 0 ? Math.Abs(dt) * Math.Sqrt(df / dy) : 0;

        var yNext = new double[n];
        for (int i = 0; i < n; i++)
            yNext[i] = y[i] + dt / 6.0 * (k1[i] + 2.0 * k2[i] + 2.0 * k3[i] + k4[i]);
        return yNext;
    }

    private (double[] y5, double[] y4, double[] k7) StepDormandPrince(
        string indVar, double t, double[] y, double[] k1, double h)
    {
        int n = y.Length;
        var yt = new double[n];

        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (1.0 / 5.0 * k1[i]);
        var k2 = EvaluateDerivatives(indVar, t + h / 5.0, yt);

        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (3.0 / 40.0 * k1[i] + 9.0 / 40.0 * k2[i]);
        var k3 = EvaluateDerivatives(indVar, t + 3.0 / 10.0 * h, yt);

        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (44.0 / 45.0 * k1[i] - 56.0 / 15.0 * k2[i] + 32.0 / 9.0 * k3[i]);
        var k4 = EvaluateDerivatives(indVar, t + 4.0 / 5.0 * h, yt);

        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (19372.0 / 6561.0 * k1[i] - 25360.0 / 2187.0 * k2[i] + 64448.0 / 6561.0 * k3[i] - 212.0 / 729.0 * k4[i]);
        var k5 = EvaluateDerivatives(indVar, t + 8.0 / 9.0 * h, yt);

        for (int i = 0; i < n; i++) yt[i] = y[i] + h * (9017.0 / 3168.0 * k1[i] - 355.0 / 33.0 * k2[i] + 46732.0 / 5247.0 * k3[i] + 49.0 / 176.0 * k4[i] - 5103.0 / 18656.0 * k5[i]);
        var k6 = EvaluateDerivatives(indVar, t + h, yt);

        var y5 = new double[n];
        for (int i = 0; i < n; i++)
            y5[i] = y[i] + h * (35.0 / 384.0 * k1[i] + 500.0 / 1113.0 * k3[i] + 125.0 / 192.0 * k4[i] - 2187.0 / 6784.0 * k5[i] + 11.0 / 84.0 * k6[i]);

        var k7 = EvaluateDerivatives(indVar, t + h, y5);

        var y4 = new double[n];
        for (int i = 0; i < n; i++)
            y4[i] = y[i] + h * (5179.0 / 57600.0 * k1[i] + 7571.0 / 16695.0 * k3[i] + 393.0 / 640.0 * k4[i] - 92097.0 / 339200.0 * k5[i] + 187.0 / 2100.0 * k6[i] + 1.0 / 40.0 * k7[i]);

        return (y5, y4, k7);
    }

    private double[] EvaluateDerivatives(string indVar, double t, double[] y)
    {
        _store.SetSolvedVariable(indVar, t);
        for (int i = 0; i < _states.Count; i++)
            _store.SetSolvedVariable(_states[i].DependentVar, y[i]);

        // Precompiled O(N) explicit topological evaluation
        for (int i = 0; i < _explicitPlan.Count; i++)
        {
            _store.SetSolvedVariable(_explicitPlan[i].Var, ValueOf(_explicitPlan[i]));
        }

        // Implicit DAE algebraic helpers (if any)
        if (_hasImplicitHelpers)
        {
            // Each point starts from the solution at the previous one, which keeps the solver on the same branch.
            _implicitSettings ??= _solverSettings.Clone();
            var report = new TarjanBlockSolver(_store, _evaluator, _implicitSettings).Solve(_implicitEqs, _implicitUnknowns, _collectVars);
            if (report.Converged)
                foreach (string v in _implicitUnknowns) _implicitSettings.SetGuessValue(v, _store.GetVariable(v));
            else
            {
                // A step into a region without a solution is rejected by the step control.
                AlgebraicFailure = $"at {indVar} = {t:G6} the algebraic equations do not solve: " + (report.DiagnosticsMessage
                    ?? string.Join("; ", report.Blocks.Where(b => !b.Converged).Take(2).Select(b => $"{string.Join(", ", b.Variables.Take(6))} (line {string.Join(", ", b.EquationLines.Distinct().Take(6))}), residual {b.MaxResidual:G3}")));
                return Enumerable.Repeat(double.NaN, _states.Count).ToArray();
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

    private void CommitFinalState(string indVar, double t1, double[] y)
    {
        EvaluateDerivatives(indVar, t1, y);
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
