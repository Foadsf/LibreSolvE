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
///   - L-stable SDIRK method of order 4 with sparse simplified Newton iteration
///     for stiff ODEs and 1D/2D Method-of-Lines (MOL) nonlinear PDE systems
///   - Precompiled O(N) topological helper evaluation + transitive sparse dependency graph
///   - Automatic stiffness detection (RK45 -> SDIRK4 handoff) and $IntegralAutoStep support
///   - $IntegralTable output with uniform step interpolation.
/// </summary>
public sealed class CoupledOdeSolver
{
    private readonly VariableStore _store;
    private readonly ExpressionEvaluatorVisitor _evaluator;
    private readonly SolverSettings _solverSettings;
    private readonly List<IntegralStateSpec> _states;
    private readonly List<EquationNode> _helperEquations;
    private readonly Func<ExpressionNode, IReadOnlySet<string>> _collectVars;

    // Precompiled fast evaluation plan (built once per Solve)
    private List<HelperStep> _explicitPlan = new();

    /// <summary>One algebraic variable: either given by an expression, or the only unknown of an equation that is linear in it.</summary>
    private sealed record HelperStep(string Var, ExpressionNode? Rhs, EquationNode Equation, VariableSlot Slot, CompiledExpression Left, CompiledExpression Right);

    private HelperStep Step(string variable, EquationNode equation, bool given)
        => new(variable, given ? equation.RightHandSide : null, equation, _store.Slot(variable), _evaluator.Compile(equation.LeftHandSide), _evaluator.Compile(equation.RightHandSide));

    private VariableSlot _time = null!;
    private VariableSlot[] _stateSlots = Array.Empty<VariableSlot>();
    private CompiledExpression[] _integrands = Array.Empty<CompiledExpression>();
    private (VariableSlot Slot, List<double> Values)[] _record = Array.Empty<(VariableSlot, List<double>)>();

    private double ValueOf(HelperStep step)
    {
        if (step.Rhs != null) return step.Right.Value();
        double ResidualAt(double x)
        {
            _store.SetSolved(step.Slot, x);
            return step.Left.Value() - step.Right.Value();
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
    private readonly List<(double[] Y, double[] F)> _points = new();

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
        Func<ExpressionNode, IReadOnlySet<string>> collectVars,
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
        _points.Clear();
        Trajectory.Clear();
        Trajectory[indVar] = new List<double>();
        var allTracked = new HashSet<string>(trackedVariables, StringComparer.OrdinalIgnoreCase);
        foreach (var st in _states) allTracked.Add(st.DependentVar);
        foreach (var v in allTracked)
            if (!Trajectory.ContainsKey(v)) Trajectory[v] = new List<double>();
        _record = Trajectory.Where(c => !c.Key.Equals(indVar, StringComparison.OrdinalIgnoreCase)).Select(c => (_store.Slot(c.Key), c.Value)).ToArray();

        // Record initial point at t0
        RecordPoint(indVar, t0, y, EvaluateDerivatives(indVar, t0, y));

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
        else if (mode == OdeIntegrationMethod.Stiff ||
            (mode == OdeIntegrationMethod.Auto && n >= 8 && fixedDt <= 0))
        {
            ActiveMethod = "SDIRK4-Sparse";
            y = IntegrateSdirk4(indVar, t0, t1, y, fixedDt, allTracked);
        }
        else if (fixedDt > 0 && mode != OdeIntegrationMethod.Rk45)
        {
            ActiveMethod = "RK4";
            var start = (double[])y.Clone();
            y = IntegrateFixedRk4(indVar, t0, t1, y, dir * Math.Abs(fixedDt), allTracked, out bool unstable);
            if (unstable && mode == OdeIntegrationMethod.Auto)
            {
                // The step the model asks for is outside the stability limit of an explicit method. EES's implicit rule has none.
                ActiveMethod = "SDIRK4-Sparse";
                TimeHistory.Clear();
                _points.Clear();
                foreach (var column in Trajectory.Values) column.Clear();
                _implicitSettings = null;
                AlgebraicFailure = null;
                RecordPoint(indVar, t0, start, EvaluateDerivatives(indVar, t0, start));
                y = IntegrateSdirk4(indVar, t0, t1, start, fixedDt, allTracked);
            }
        }
        else
        {
            ActiveMethod = "RK45";
            var (yOut, tReached, fellBackStiff) = IntegrateDormandPrince(indVar, t0, t1, y, allTracked, allowStiffHandoff: mode == OdeIntegrationMethod.Auto);
            y = yOut;
            if (fellBackStiff && dir * (t1 - tReached) > 1e-12 * Math.Abs(span))
            {
                ActiveMethod = "RK45->SDIRK4-Sparse";
                y = IntegrateSdirk4(indVar, tReached, t1, y, 0.0, allTracked);
            }
        }

        CommitFinalState(indVar, t1, y);
    }

    private void BuildEvaluationPlan(string indVar)
    {
        int n = _states.Count;
        _time = _store.Slot(indVar);
        _stateSlots = _states.Select(s => _store.Slot(s.DependentVar)).ToArray();
        _integrands = _states.Select(s => _evaluator.Compile(s.Integrand)).ToArray();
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
                        _explicitPlan.Add(Step(lv.Name, eq, given: true));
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
                    _explicitPlan.Add(Step(open[0], eq, given: false));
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
            RecordPoint(indVar, t, y, EvaluateDerivatives(indVar, t, y));

            if (maxRelErr < IncreaseThreshold)
                h = Math.Min(maxStep, h * 5.0);
            else if (maxRelErr <= ReduceThreshold)
                h = Math.Min(maxStep, h * 2.0);
        }

        if (Math.Abs(t1 - t) > 1e-12 * Math.Max(1.0, absSpan))
            throw new InvalidOperationException($"The integration over {indVar} stopped at {t:G6}: more than {MaxSteps * 4} steps are needed.");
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

    private const int MaxFixedSteps = 2_000_000;

    private double[] IntegrateFixedRk4(string indVar, double t0, double t1, double[] y, double dt, HashSet<string> allTracked, out bool unstable)
    {
        double dir = Math.Sign(t1 - t0);
        double t = t0;
        int stiffSteps = 0;
        unstable = false;
        double needed = Math.Abs((t1 - t0) / dt);
        if (needed > MaxFixedSteps)
            throw new InvalidOperationException($"The integration over {indVar} from {t0:G6} to {t1:G6} with a step of {Math.Abs(dt):G4} needs {needed:G3} steps, more than the {MaxFixedSteps:N0} allowed. Use a larger step, or leave the step out to have it chosen.");
        var k1 = EvaluateDerivatives(indVar, t, y);
        while (dir * (t1 - t) > 1e-12 * Math.Abs(t1 - t0))
        {
            if (dir * (t + dt - t1) > 0) dt = t1 - t;
            y = StepRk4(indVar, t, y, k1, dt, out double stiffness);
            t += dt;
            stiffSteps = stiffness > 2.785 ? stiffSteps + 1 : 0;      // the real stability limit of RK4
            if (stiffSteps >= 5 || y.Any(v => !double.IsFinite(v))) { unstable = true; return y; }
            RecordPoint(indVar, t, y, k1 = EvaluateDerivatives(indVar, t, y));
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
        int totalRejects = 0, stiffSteps = 0;
        int maxAllowed = Math.Max(MaxSteps * 10, 100_000);

        var k1 = EvaluateDerivatives(indVar, t, y);

        while (dir * (t1 - t) > 1e-12 * Math.Abs(t1 - t0) && steps < maxAllowed)
        {
            double stepH = Math.Min(h, Math.Abs(t1 - t)) * dir;
            var (y5, y4, k7) = StepDormandPrince(indVar, t, y, k1, stepH);

            double errSq = 0.0;
            bool finite = true;
            var reach = Reach(size, k1, stepH);
            for (int i = 0; i < n; i++)
            {
                if (!double.IsFinite(y5[i]) || !double.IsFinite(y4[i])) { finite = false; break; }
                double d = y5[i] == y4[i] ? 0 : (y5[i] - y4[i]) / (tol * Math.Max(reach[i], Math.Abs(y5[i])));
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
                stiffSteps = _explicitStiffness > 3.25 ? stiffSteps + 1 : 0;
                RecordPoint(indVar, t, y, k7);     // evaluated last, so the store holds this point
                if (allowStiffHandoff && stiffSteps >= 15) return (y, t, true);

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

        if (dir * (t1 - t) > 1e-12 * Math.Abs(t1 - t0))
        {
            if (allowStiffHandoff) return (y, t, true);
            throw new InvalidOperationException($"The integration over {indVar} stopped at {t:G6}: more than {maxAllowed} steps are needed.");
        }
        return (y, t, false);
    }

    // Hairer & Wanner, Solving Ordinary Differential Equations II, table 6.5: L-stable, order 4 with an embedded order 3.
    private const double SdirkGamma = 0.25;
    private static readonly double[] SdirkC = { 1.0 / 4, 3.0 / 4, 11.0 / 20, 1.0 / 2, 1.0 };
    private static readonly double[][] SdirkA =
    {
        Array.Empty<double>(),
        new[] { 1.0 / 2 },
        new[] { 17.0 / 50, -1.0 / 25 },
        new[] { 371.0 / 1360, -137.0 / 2720, 15.0 / 544 },
        new[] { 25.0 / 24, -49.0 / 48, 125.0 / 16, -85.0 / 12 }
    };
    private static readonly double[] SdirkError = { 25.0 / 24 - 59.0 / 48, -49.0 / 48 + 17.0 / 96, 125.0 / 16 - 225.0 / 32, 0, 1.0 / 4 };

    /// <summary>
    /// L-stable SDIRK method of order 4 for stiff systems and PDEs by the method of lines. All stages share one Newton matrix
    /// I - gamma h J, and the Jacobian is kept for as long as the iteration converges quickly with it.
    /// </summary>
    private double[] IntegrateSdirk4(string indVar, double t0, double t1, double[] y0, double fixedDt, HashSet<string> tracked)
    {
        int n = y0.Length;
        double span = Math.Abs(t1 - t0), dir = Math.Sign(t1 - t0), end = 1e-12 * span;
        double tol = Math.Clamp(ReduceThreshold * 1e-2, 1e-10, 1e-4);
        double hMin = span * 1e-12;
        double hMax = fixedDt > 0 ? Math.Abs(fixedDt) : span / Math.Max(MinSteps / 5, 4);
        double h = fixedDt > 0 ? hMax : span / Math.Max(MinSteps * 20, 1000);
        int maxSteps = Math.Max(MaxSteps * 10, 100_000), steps = 0;

        var y = (double[])y0.Clone();
        double t = t0;
        var f = EvaluateDerivatives(indVar, t, y);
        if (f.Any(v => !double.IsFinite(v))) throw new InvalidOperationException($"The derivatives at {indVar} = {t:G6} cannot be evaluated.");
        var size = y.Select(Math.Abs).ToArray();
        double[] reach = Reach(size, f, h);
        List<SparseLinearSolver.SparseEntry>? jacobian = null;
        SparseLinearSolver.Factorization? matrix = null;
        double factoredFor = 0;
        SparseLinearSolver.Structure? structure = null;
        bool fresh = false;
        var k = new double[5][];

        while (dir * (t1 - t) > end)
        {
            if (++steps > maxSteps) throw new InvalidOperationException($"The integration over {indVar} stopped at {t:G6}: more than {maxSteps} steps are needed.");
            double step = Math.Min(h, Math.Abs(t1 - t)), dt = step * dir;
            if (jacobian == null) { jacobian = Jacobian(indVar, t, y, f, reach); fresh = true; matrix = null; }
            if (matrix == null || factoredFor != SdirkGamma * dt)
            {
                factoredFor = SdirkGamma * dt;
                matrix = SparseLinearSolver.Factor(n, NewtonMatrix(n, jacobian, factoredFor), ref structure);
            }

            bool converged = matrix != null;
            double worst = 0;
            double[] stage = y;
            for (int s = 0; s < 5 && converged; s++)
            {
                var known = (double[])y.Clone();
                for (int j = 0; j < s; j++)
                    for (int i = 0; i < n; i++) known[i] += dt * SdirkA[s][j] * k[j][i];
                var guess = s == 0 ? f : k[s - 1];
                stage = new double[n];
                for (int i = 0; i < n; i++) stage[i] = known[i] + SdirkGamma * dt * guess[i];
                (converged, double rate) = NewtonStage(indVar, t + SdirkC[s] * dt, stage, known, SdirkGamma * dt, matrix!, reach, tol);
                worst = Math.Max(worst, rate);
                if (!converged) break;
                k[s] = new double[n];
                for (int i = 0; i < n; i++) k[s][i] = (stage[i] - known[i]) / (SdirkGamma * dt);
            }

            double err = 0;
            if (converged && fixedDt <= 0 && VaryStepSize)
            {
                var e = new double[n];
                for (int s = 0; s < 5; s++)
                    for (int i = 0; i < n; i++) e[i] += dt * SdirkError[s] * k[s][i];
                e = matrix!.Solve(e) ?? e;        // keeps the estimate bounded for very stiff parts
                for (int i = 0; i < n; i++)
                {
                    double d = e[i] / (tol * Math.Max(reach[i], Math.Abs(stage[i])));
                    if (e[i] != 0) err += d * d;
                }
                err = Math.Sqrt(err / n);
            }

            if (!converged || !double.IsFinite(err))
            {
                if (!fresh) { jacobian = null; continue; }
                h = step * 0.25;
                if (h < hMin)
                    throw new InvalidOperationException($"The implicit integration over {indVar} failed to converge at {indVar} = {t:G6}, even with a step of {step:G3}.");
                continue;
            }
            double factor = err <= 0 ? 3 : Math.Clamp(0.9 * Math.Pow(err, -0.25), 0.2, 3);
            if (err > 1 && step > hMin) { h = step * Math.Min(factor, 0.9); continue; }

            t = Math.Abs(t1 - t) - step <= end ? t1 : t + dt;
            y = stage;      // stiffly accurate: the last stage is the new point
            f = EvaluateDerivatives(indVar, t, y);
            if (f.Any(v => !double.IsFinite(v))) f = k[4];
            RecordPoint(indVar, t, y, f);
            for (int i = 0; i < n; i++) size[i] = Math.Max(size[i], Math.Abs(y[i]));
            reach = Reach(size, f, step);
            fresh = false;
            if (worst > 0.1) jacobian = null;
            if (fixedDt > 0 || !VaryStepSize) h = Math.Min(hMax, step * 2);
            else if (factor < 0.95 || factor > 1.3) h = Math.Min(hMax, Math.Max(step, h * (step < h ? 1 : 0)) * factor);
        }
        return y;
    }

    /// <summary>Simplified Newton iteration for stage = known + beta f(t, stage). Returns the convergence rate.</summary>
    private (bool Converged, double Rate) NewtonStage(string indVar, double t, double[] stage, double[] known, double beta,
        SparseLinearSolver.Factorization matrix, double[] reach, double tol)
    {
        int n = stage.Length;
        double last = double.PositiveInfinity, rate = 0;
        for (int iteration = 1; iteration <= 12; iteration++)
        {
            var f = EvaluateDerivatives(indVar, t, stage);
            var g = new double[n];
            for (int i = 0; i < n; i++)
            {
                g[i] = known[i] + beta * f[i] - stage[i];
                if (!double.IsFinite(g[i])) return (false, 1);
            }
            var d = matrix.Solve(g);
            if (d == null) return (false, 1);
            double norm = 0;
            for (int i = 0; i < n; i++)
            {
                stage[i] += d[i];
                if (d[i] != 0) norm = Math.Max(norm, Math.Abs(d[i]) / (tol * reach[i]));
            }
            if (!double.IsFinite(norm)) return (false, 1);
            if (iteration > 1)
            {
                double theta = last > 0 ? norm / last : 0;
                rate = Math.Max(rate, theta);
                if (theta >= 0.95 && norm > 0.01) return (false, 1);
                if (theta / Math.Max(1 - theta, 0.05) * norm <= 0.01) return (true, rate);
            }
            if (norm <= 1e-3) return (true, rate);
            last = norm;
        }
        return (false, 1);
    }

    /// <summary>
    /// The magnitude errors are measured against: the largest value a state has had, or is about to get. Elements of one array
    /// share a floor, so that a front moving into an empty region does not demand relative accuracy of next to nothing.
    /// </summary>
    private double[] Reach(double[] size, double[] f, double h)
    {
        int n = size.Length;
        var reach = new double[n];
        for (int i = 0; i < n; i++) reach[i] = Math.Max(size[i], Math.Abs(h * f[i]));
        _arrayOf ??= _states.Select(s => s.DependentVar.Split('[')[0].ToUpperInvariant()).ToArray();
        var largest = new Dictionary<string, double>();
        for (int i = 0; i < n; i++) largest[_arrayOf[i]] = Math.Max(largest.GetValueOrDefault(_arrayOf[i]), reach[i]);
        for (int i = 0; i < n; i++)
        {
            reach[i] = Math.Max(reach[i], 1e-2 * largest[_arrayOf[i]]);
            if (reach[i] == 0) reach[i] = 1e-6;
        }
        return reach;
    }

    private string[]? _arrayOf;
    private double _explicitStiffness;     // step times the largest eigenvalue in play, from the last explicit step

    private static List<SparseLinearSolver.SparseEntry> NewtonMatrix(int n, List<SparseLinearSolver.SparseEntry> jacobian, double beta)
    {
        var entries = new List<SparseLinearSolver.SparseEntry>(jacobian.Count + n);
        for (int i = 0; i < n; i++) entries.Add(new(i, i, 1.0));
        foreach (var e in jacobian) entries.Add(new(e.Row, e.Col, -beta * e.Value));
        return entries;
    }

    /// <summary>df/dy by differences; only what depends on a state is evaluated again for its column.</summary>
    private List<SparseLinearSolver.SparseEntry> Jacobian(string indVar, double t, double[] y, double[] f0, double[] reach)
    {
        int n = y.Length;
        var entries = new List<SparseLinearSolver.SparseEntry>(n * 7);
        EvaluateDerivatives(indVar, t, y);
        double[] saved = _explicitPlan.Select(h => h.Slot.Value).ToArray();
        for (int j = 0; j < n; j++)
        {
            double eps = 1e-7 * Math.Max(Math.Abs(y[j]), reach[j]);
            eps = y[j] + eps - y[j];
            if (_hasImplicitHelpers)
            {
                var moved = (double[])y.Clone();
                moved[j] += eps;
                var fp = EvaluateDerivatives(indVar, t, moved);
                for (int i = 0; i < n; i++)
                    if (fp[i] != f0[i] && double.IsFinite(fp[i])) entries.Add(new(i, j, (fp[i] - f0[i]) / eps));
                continue;
            }
            _store.SetSolved(_stateSlots[j], y[j] + eps);
            foreach (int h in _stateToAffectedHelpers[j]) _store.SetSolved(_explicitPlan[h].Slot, ValueOf(_explicitPlan[h]));
            foreach (int i in _stateToAffectedDerivs[j])
            {
                double df = _integrands[i].Value() - f0[i];
                if (df != 0 && double.IsFinite(df)) entries.Add(new(i, j, df / eps));
            }
            _store.SetSolved(_stateSlots[j], y[j]);
            foreach (int h in _stateToAffectedHelpers[j]) _store.SetSolved(_explicitPlan[h].Slot, saved[h]);
        }
        return entries;
    }

    private double[] StepRk4(string indVar, double t, double[] y, double[] k1, double dt, out double stiffness)
    {
        int n = y.Length;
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
        double df = 0, dy = 0;
        for (int i = 0; i < n; i++)
        {
            df += (k7[i] - k6[i]) * (k7[i] - k6[i]);
            dy += (y5[i] - yt[i]) * (y5[i] - yt[i]);
        }
        _explicitStiffness = dy > 0 ? Math.Abs(h) * Math.Sqrt(df / dy) : 0;

        var y4 = new double[n];
        for (int i = 0; i < n; i++)
            y4[i] = y[i] + h * (5179.0 / 57600.0 * k1[i] + 7571.0 / 16695.0 * k3[i] + 393.0 / 640.0 * k4[i] - 92097.0 / 339200.0 * k5[i] + 187.0 / 2100.0 * k6[i] + 1.0 / 40.0 * k7[i]);

        return (y5, y4, k7);
    }

    private double[] EvaluateDerivatives(string indVar, double t, double[] y)
    {
        _evaluator.Cancellation.ThrowIfCancellationRequested();
        _store.SetSolved(_time, t);
        for (int i = 0; i < _stateSlots.Length; i++) _store.SetSolved(_stateSlots[i], y[i]);

        // Precompiled O(N) explicit topological evaluation
        for (int i = 0; i < _explicitPlan.Count; i++)
        {
            _store.SetSolved(_explicitPlan[i].Slot, ValueOf(_explicitPlan[i]));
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
            dy[i] = _integrands[i].Value();
        return dy;
    }

    private void RecordPoint(string indVar, double t, double[] y, double[] f)
    {
        TimeHistory.Add(t);
        _points.Add(((double[])y.Clone(), f));
        Trajectory[indVar].Add(t);
        foreach (var (slot, values) in _record) values.Add(slot.HasValue ? slot.Value : double.NaN);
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

        for (int rowIndex = 0; dir * (tEnd - (tStart + rowIndex * step)) >= -1e-9 * Math.Abs(step); rowIndex++)
        {
            double t = tStart + rowIndex * step;
            double tClamped = dir > 0 ? Math.Min(t, tEnd) : Math.Max(t, tEnd);
            while (idx < TimeHistory.Count - 2 && dir * (TimeHistory[idx + 1] - tClamped) < 0)
                idx++;

            int next = Math.Min(idx + 1, TimeHistory.Count - 1);
            double tA = TimeHistory[idx], length = TimeHistory[next] - tA;
            double x = Math.Abs(length) < 1e-15 ? 0.0 : (tClamped - tA) / length;

            // Cubic Hermite interpolation of the states; the algebraic variables are evaluated from them at each row.
            var (yA, fA) = _points[idx];
            var (yB, fB) = _points[next];
            double hA = (1 + 2 * x) * (1 - x) * (1 - x), hB = x * x * (3 - 2 * x), dA = x * (1 - x) * (1 - x) * length, dB = x * x * (x - 1) * length;
            var row = new double[yA.Length];
            for (int i = 0; i < row.Length; i++)
            {
                double slopes = dA * fA[i] + dB * fB[i];
                row[i] = hA * yA[i] + hB * yB[i] + (double.IsFinite(slopes) ? slopes : 0);
            }
            EvaluateDerivatives(indVar, tClamped, row);
            foreach (var c in cols)
                table[c].Add(string.Equals(c, indVar, StringComparison.OrdinalIgnoreCase) ? tClamped : _store.HasVariable(c) ? _store.GetVariable(c) : double.NaN);
        }
        CommitFinalState(indVar, tEnd, _points[^1].Y);
        return table;
    }
}
