// LibreSolvE.Core/Evaluation/StatementExecutor.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Solver;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// Executes a parsed EES/LibreSolvE AST:
///   1. Registers user FUNCTION / PROCEDURE / SUBPROGRAM / MODULE definitions
///   2. Processes directives ($UnitSystem, $IntegralAutoStep, $IntegralTable, $VarInfo, $Constant)
///   3. Expands DUPLICATE loops & array accesses into concrete indexed variables
///   4. Evaluates explicit/direct assignments & CALL statements
///   5. Runs coupled multi-ODE/DAE integration (CoupledOdeSolver) if Integral() is present
///   6. Solves simultaneous algebraic equations via TarjanBlockSolver (SCC + Newton-LM)
///   7. Generates comment-channel {$PLOT ...} figures & UnitCheckReport
/// </summary>
public partial class StatementExecutor
{
    private readonly VariableStore _variableStore;
    private readonly FunctionRegistry _functionRegistry;
    private readonly SolverSettings _solverSettings;
    private readonly ExpressionEvaluatorVisitor _evaluator;

    private readonly List<DirectiveNode> _directives = new();
    private readonly List<PlotCommandNode> _plotCommands = new();
    private readonly List<EquationNode> _allExpandedEquations = new();
    private readonly List<EquationNode> _algebraicEquations = new();
    private readonly List<EquationNode> _odeHelperEquations = new();
    private readonly List<EquationNode> _deferredStringAssignments = new();
    private readonly List<CallStatementNode> _callStatements = new();
    private Dictionary<string, SubprogramDefNode> _subprograms => _evaluator.Subprograms;

    private readonly List<(string DepVar, FunctionCallNode IntegralCall, ExpressionNode? InitOffset, int Line)> _integralSpecs = new();

    // $IntegralAutoStep settings
    private bool _varyStepSize = true;
    private int _minSteps = 50;
    private int _maxSteps = 5000;
    private double _reduceThreshold = 1e-4;
    private double _increaseThreshold = 1e-6;

    // $IntegralTable storage
    private Dictionary<string, List<double>> _integralTable = new(StringComparer.OrdinalIgnoreCase);
    private string _integralTableIndVar = string.Empty;
    private double _integralTableOutputStep;
    private string? _integralTableOutputStepVar;
    private readonly List<string> _integralTableColumns = new();

    private readonly PlottingService _plottingService = new();
    private readonly List<PlotData> _createdPlots = new();
    private readonly List<string> _executionErrors = new();

    public event EventHandler<PlotData>? PlotCreated
    {
        add => _plottingService.PlotCreated += value;
        remove => _plottingService.PlotCreated -= value;
    }

    public bool HasErrors => _executionErrors.Count > 0;
    public IReadOnlyList<string> ExecutionErrors => _executionErrors;
    public SolveReport? LastSolveReport { get; private set; }
    public UnitCheckReport? LastUnitReport { get; private set; }

    /// <summary>The unit check of an earlier run of the same table, reused while the number of equations is the same.</summary>
    internal Tuple<int, UnitCheckReport>? EarlierUnitCheck { get; set; }
    internal int ExpandedEquationCount { get; private set; }
    public IReadOnlyList<PlotData> CreatedPlots => _createdPlots;
    public LookupTableStore LookupTables
    {
        get => _evaluator.LookupTables;
        set => _evaluator.LookupTables = value;
    }

    public string? BaseDirectory
    {
        get => _evaluator.BaseDirectory;
        set => _evaluator.BaseDirectory = value;
    }

    public IO.EesDocument? SourceEesDocument { get; set; }
    public Diagrams.DiagramInputs? DiagramInputs { get; set; }

    private readonly List<InputBinding> _boundInputs = new();
    /// <summary>Inputs taken from the .EES file rather than from the equations.</summary>
    public IReadOnlyList<InputBinding> BoundInputs => _boundInputs;

    public StatementExecutor(VariableStore variableStore, FunctionRegistry functionRegistry, SolverSettings solverSettings)
    {
        _variableStore = variableStore ?? throw new ArgumentNullException(nameof(variableStore));
        _functionRegistry = functionRegistry ?? throw new ArgumentNullException(nameof(functionRegistry));
        _solverSettings = solverSettings ?? new SolverSettings();
        _evaluator = new ExpressionEvaluatorVisitor(_variableStore, _functionRegistry, this, false) { Cancellation = _solverSettings.Cancellation };
        _plottingService.PlotCreated += (_, pd) => _createdPlots.Add(pd);
    }

    /// <summary>For a SUBPROGRAM that a procedure calls: with the routines and tables of the caller.</summary>
    internal StatementExecutor(VariableStore variableStore, FunctionRegistry functionRegistry, SolverSettings solverSettings, ExpressionEvaluatorVisitor caller)
    {
        (_variableStore, _functionRegistry, _solverSettings) = (variableStore, functionRegistry, solverSettings);
        _evaluator = caller.CreateSolvingEvaluator(variableStore, this);
    }

    /// <summary>i or j when the main program calculates with complex numbers.</summary>
    internal string? ComplexUnit { get; init; }
    private ComplexMode? _complex;

    /// <summary>
    /// A value that a table or the user gives to X belongs to its real part, and $Real X says that X has no other. Newton's method cannot leave
    /// the real axis by itself, so the imaginary parts start beside it.
    /// </summary>
    private void StartComplex()
    {
        var real = _directives.Select(d => d.Text.Trim()).Where(d => d.StartsWith("$Real", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d[5..].Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in _complex!.Names)
        {
            string re = ComplexMode.Part(name, false), im = ComplexMode.Part(name, true);
            if (GivenToComplex.TryGetValue(name, out double given)) { _variableStore.SetVariable(re, given); real.Add(name); }
            if (real.Contains(name) && !_variableStore.HasVariable(im)) _variableStore.SetVariable(im, 0);
            if (!_solverSettings.HasGuessValue(re) && _solverSettings.HasGuessValue(name)) _solverSettings.SetGuessValue(re, _solverSettings.GetGuessValue(name));
            if (!_solverSettings.HasGuessValue(im)) _solverSettings.SetGuessValue(im, 0.5);
        }
    }

    /// <summary>Values that come from outside the equations, by the names of complex variables.</summary>
    internal IReadOnlyDictionary<string, double> GivenToComplex { get; init; } = new Dictionary<string, double>();

    private static Dictionary<string, string> WithUnitsOfOne(IEnumerable<KeyValuePair<string, string>> units)
        => new(units, StringComparer.OrdinalIgnoreCase) { ["i"] = "-", ["j"] = "-" };

    /// <summary>After solving, X holds the real part and tells the imaginary part in place of its unit.</summary>
    internal void CombineComplex()
    {
        if (_complex == null) return;
        foreach (string name in _complex.Names)
        {
            if (!_variableStore.TryGetVariable(ComplexMode.Part(name, false), out double re)) continue;
            _variableStore.TryGetVariable(ComplexMode.Part(name, true), out double im);
            _variableStore.SetSolvedVariable(name, re);
            string? unit = _variableStore.GetUnit(name);
            if (Math.Abs(im) <= 1e-12 * Math.Max(1, Math.Abs(re))) continue;
            string text = FormattableString.Invariant($"{(im >= 0 ? "+" : "-")} {Math.Abs(im):G6}i  ({Math.Sqrt(re * re + im * im):G6}∠{Math.Atan2(im, re) * 180 / Math.PI:F2}°)");
            _variableStore.SetUnit(name, string.IsNullOrWhiteSpace(unit) || unit == "-" ? text : $"{text} {unit}");
        }
    }

    public Dictionary<string, List<double>> GetIntegralTableData() => _integralTable;

    public double LookupIntegralValue(double tQuery, string varName)
    {
        if (string.IsNullOrEmpty(_integralTableIndVar) ||
            !_integralTable.TryGetValue(_integralTableIndVar, out var tCol) ||
            !_integralTable.TryGetValue(varName, out var vCol) ||
            tCol.Count == 0)
        {
            throw new InvalidOperationException($"Variable '{varName}' is not available in the $IntegralTable.");
        }
        if (tQuery <= tCol[0]) return vCol[0];
        if (tQuery >= tCol[^1]) return vCol[^1];
        for (int i = 0; i < tCol.Count - 1; i++)
        {
            if ((tQuery >= tCol[i] && tQuery <= tCol[i + 1]) || (tQuery <= tCol[i] && tQuery >= tCol[i + 1]))
            {
                double frac = Math.Abs(tCol[i + 1] - tCol[i]) < 1e-15 ? 0.0 : (tQuery - tCol[i]) / (tCol[i + 1] - tCol[i]);
                return vCol[i] * (1.0 - frac) + vCol[i + 1] * frac;
            }
        }
        return vCol[^1];
    }

    public void Execute(EesFileNode fileNode, IEnumerable<string>? commentPlotCommands = null)
    {
        _directives.Clear();
        _plotCommands.Clear();
        _allExpandedEquations.Clear();
        _algebraicEquations.Clear();
        _odeHelperEquations.Clear();
        _deferredStringAssignments.Clear();
        _callStatements.Clear();
        _expandedCalls.Clear();
        _integralSpecs.Clear();
        _innerIntegrals.Clear();
        _integralTable.Clear();
        _createdPlots.Clear();
        _executionErrors.Clear();
        _varInfo.Clear();

        if (commentPlotCommands != null)
            foreach (var cmd in commentPlotCommands)
                _plotCommands.Add(new PlotCommandNode(cmd));

        // 1. Register user functions, procedures, and subprograms/modules
        foreach (var fn in fileNode.Functions) _evaluator.UserFunctions[fn.Name] = fn;
        foreach (var pr in fileNode.Procedures) _evaluator.UserProcedures[pr.Name] = pr;
        foreach (var (name, routine) in fileNode.Externals) _evaluator.Externals[name] = routine;
        foreach (var sp in fileNode.Subprograms) _subprograms[sp.Name] = sp;

        // 2. Pre-process directives first so $UnitSystem / $Constant / $VarInfo / $IntegralAutoStep are active
        foreach (var stmt in fileNode.Statements)
        {
            if (stmt is DirectiveNode d) _directives.Add(d);
            else if (stmt is PlotCommandNode p) _plotCommands.Add(p);
        }
        ProcessDirectives();
        FindCommon(null);

        // 3. Seed simple constant assignments BEFORE expanding DUPLICATE bounds (e.g., `M = 21; duplicate j = 1, M`)
        SeedConstantScalars(fileNode.Statements);

        // 4. Expand DUPLICATE loops & flatten array accesses into concrete equations
        var flatStatements = InlineSubprograms(WriteOut(fileNode.Statements));
        if (ComplexUnit != null) _complex = new ComplexMode(ComplexUnit, flatStatements);

        // 5. Attach inline NumberNode units (`T = 50 [C]`) to VariableStore
        foreach (var stmt in flatStatements)
        {
            if (stmt is EquationNode eq && eq.LeftHandSide is VariableNode lv && eq.RightHandSide is NumberNode rn && !string.IsNullOrWhiteSpace(rn.UnitAnnotation))
            {
                _variableStore.SetUnit(lv.Name, rn.UnitAnnotation);
            }
            else if (stmt is EquationNode eqNeg && eqNeg.LeftHandSide is VariableNode lv2 &&
                     eqNeg.RightHandSide is UnaryOperationNode u && u.Operand is NumberNode rn2 && !string.IsNullOrWhiteSpace(rn2.UnitAnnotation))
            {
                _variableStore.SetUnit(lv2.Name, rn2.UnitAnnotation);
            }
        }

        // The units are checked in the equations as they were written; what is solved are their real and imaginary parts.
        var written = _complex == null ? null : flatStatements.OfType<EquationNode>().Where(e => e.LeftHandSide is not VariableNode v || !IsStringVarName(v.Name)).ToList();
        if (_complex != null)
        {
            flatStatements = _complex.Split(flatStatements);
            StartComplex();
        }

        FindCommon(flatStatements);

        // 6. Categorize flattened statements into string assigns, CALLs, Integral ODEs, and algebraic equations
        foreach (var stmt in flatStatements)
        {
            switch (stmt)
            {
                case CallStatementNode call:
                    _callStatements.Add(call);
                    break;

                case EquationNode eq:
                    // String variable assignment: A$ = 'hello', Text.Text$[1] = concat$(...), or P$ = Phase$(Water, T=T_2, P=P_2)
                    if (eq.LeftHandSide is VariableNode sv && IsStringVarName(sv.Name))
                    {
                        try
                        {
                            _evaluator.ResetEvaluationDependencyFlag();
                            string sVal = _evaluator.EvaluateString(eq.RightHandSide);
                            if (_evaluator.DidEvaluationUseNonExplicitVariable())
                                _deferredStringAssignments.Add(eq);
                            else
                                _variableStore.SetStringVariable(sv.Name, sVal);
                        }
                        catch (Exception caught) when (caught is not OperationCanceledException)
                        {
                            // May depend on solved numeric variables (e.g. Phase$(Water, T=T_2, P=P_2)); defer until post-solve
                            _deferredStringAssignments.Add(eq);
                        }
                        break;
                    }

                    if (InTableRun) eq = ReplaceTableIntegrals(eq);
                    _allExpandedEquations.Add(eq);

                    if (TryExtractIntegralSpec(eq, out var spec, out var synthHelperEq))
                    {
                        _integralSpecs.Add(spec);
                        if (synthHelperEq != null)
                        {
                            _algebraicEquations.Add(synthHelperEq);
                            _allExpandedEquations.Add(synthHelperEq);
                        }
                    }
                    else if (ContainsIntegral(eq.LeftHandSide) || ContainsIntegral(eq.RightHandSide))
                    {
                        // Integral() inside a larger expression: each call becomes a state of its own.
                        var helper = new EquationNode(NameIntegrals(eq.LeftHandSide, eq.Line), NameIntegrals(eq.RightHandSide, eq.Line)) { Line = eq.Line };
                        _algebraicEquations.Add(helper);
                        _allExpandedEquations.Add(helper);
                    }
                    else
                    {
                        _algebraicEquations.Add(eq);
                    }
                    break;
            }
        }

        ApplyLaterVarInfo();
        if (_solverSettings.LetterDefaults != null)
            foreach (string name in _allExpandedEquations.SelectMany(e => new[] { e.LeftHandSide, e.RightHandSide }).Concat(_callStatements.SelectMany(c => c.Inputs.Concat(c.Outputs))).SelectMany(CollectVars).Distinct(StringComparer.OrdinalIgnoreCase))
                if (_solverSettings.DefaultFor(name) is { Units.Length: > 0 } start && string.IsNullOrWhiteSpace(_variableStore.GetUnit(name))) _variableStore.SetUnit(name, start.Units);

        // 7. Static bidirectional dimensional-homogeneity & scale check
        ExpandedEquationCount = _allExpandedEquations.Count;
        LastUnitReport = EarlierUnitCheck?.Item1 == ExpandedEquationCount ? EarlierUnitCheck.Item2 : UnitChecker.Check(WithToldUnits(written ?? _allExpandedEquations), written == null ? _variableStore.GetAllUnits() : WithUnitsOfOne(_variableStore.GetAllUnits()), _functionRegistry.UnitSystem, Session.UnitCheckLines.Unchecked(_directives), _variableStore.ConstantUnits());
        // Propagate inferred canonical units onto previously unannotated variables
        foreach (var kvp in LastUnitReport.InferredUnits)
        {
            if (string.IsNullOrWhiteSpace(_variableStore.GetUnit(kvp.Key)) && !string.IsNullOrWhiteSpace(kvp.Value))
                _variableStore.SetUnit(kvp.Key, kvp.Value);
        }

        if (_complex != null)
            foreach (string name in _complex.Names)
                if (_variableStore.GetUnit(name) is { Length: > 0 } unit)
                    foreach (bool imaginary in new[] { false, true })
                        if (string.IsNullOrWhiteSpace(_variableStore.GetUnit(ComplexMode.Part(name, imaginary)))) _variableStore.SetUnit(ComplexMode.Part(name, imaginary), unit);

        // 8. Expand PROCEDURE calls into one equation per output
        ExpandProcedureCalls();
        ApplyLaterVarInfo(); // the outputs of the calls

        var afterIntegration = SetAsideIntegralValues();

        // 9. Run explicit sequential pass for constant / direct equations (before ODEs & simultaneous solve)
        RunDirectEvaluationPass(_algebraicEquations);

        if (CheckOnly)
        {
            CloseOpenSystem(includeIntegrals: _integralSpecs.Count > 0);
            return;
        }

        // 10. If ODE Integral() definitions exist, separate ODE helper equations from pure algebraic equations & integrate
        if (_integralSpecs.Count > 0)
        {
            for (int i = 0; i < _algebraicEquations.Count; i++)
            {
                var eq = _algebraicEquations[i];
                var rhs = CancelTerms(eq.RightHandSide);
                if (!ReferenceEquals(rhs, eq.RightHandSide)) _algebraicEquations[i] = new EquationNode(eq.LeftHandSide, rhs) { Line = eq.Line };
            }
            for (int i = 0; i < _integralSpecs.Count; i++) _integralSpecs[i] = _integralSpecs[i] with { IntegralCall = NestInnerIntegrals(_integralSpecs[i].IntegralCall) };
            foreach (var inner in _innerIntegrals.ToList()) AssignInnerHelpers(inner);

            // An undefined coefficient must stop the run here: the integrator would read its guess value.
            if (!CloseOpenSystem(includeIntegrals: true)) return;
            // An integration variable the user has fixed (a table column, say) keeps that value once the integral is done.
            var fixedVariables = _integralSpecs.Select(s => s.IntegralCall.Arguments.ElementAtOrDefault(1)).OfType<VariableNode>().Select(v => v.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(_variableStore.IsUserExplicitlySet).ToDictionary(v => v, _variableStore.GetVariable);
            SolveStandaloneEquationsBeforeOde();
            MakeOpenIntegralsAlgebraic();
            if (_integralSpecs.Count == 0) { ProcessPlotCommands(); return; }
            ExecuteCoupledOdeIntegration();
            foreach (var (name, value) in fixedVariables)
            {
                _variableStore.SetVariable(name, value);
                foreach (var eq in _odeHelperEquations)
                    if (eq.LeftHandSide is VariableNode lv && CollectVars(eq.RightHandSide) is var used && used.Contains(name) && !used.Contains(lv.Name))
                        _variableStore.SetSolvedVariable(lv.Name, _evaluator.Evaluate(eq.RightHandSide));
            }
            _algebraicEquations.AddRange(afterIntegration);
            // Re-run direct evaluation pass for post-ODE derived quantities (e.g., theta_small_angle_deg)
            RunDirectEvaluationPass(_algebraicEquations);
        }

        // 11. Build plots from $IntegralTable (with expression evaluation support!)
        ProcessPlotCommands();
    }

    public bool SolveRemainingAlgebraicEquations()
    {
        if (HasErrors) return false;

        if (LastSolveReport is { Underspecified: true }) return false;
        if (!CloseOpenSystem(includeIntegrals: false)) return false;

        // Constant definitions that already hold are left out so the solver sees a square system.
        var activeEqs = new List<EquationNode>(_algebraicEquations.Count);
        var unknowns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in _algebraicEquations)
        {
            var open = OpenVariables(eq);
            if (open.Count == 0 && IsSatisfied(eq)) continue;
            unknowns.UnionWith(open);
            activeEqs.Add(eq);
        }

        // Also re-check if any equations remain (for consistency verification)
        if (activeEqs.Count == 0 && unknowns.Count == 0)
        {
            LastSolveReport = new SolveReport { Converged = true, TotalEquations = _allExpandedEquations.Count, TotalUnknowns = 0 };
            PopulateAllEquationResiduals(LastSolveReport);
            EvaluateDeferredTexts();
            return RejectUnsatisfiedEquations(LastSolveReport) && !HasErrors;
        }

        var solver = new TarjanBlockSolver(_variableStore, _evaluator, _solverSettings);
        LastSolveReport = solver.Solve(activeEqs, unknowns.OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList(), CollectVars);
        PopulateAllEquationResiduals(LastSolveReport);

        if (!LastSolveReport.Converged && !string.IsNullOrEmpty(LastSolveReport.DiagnosticsMessage))
            _executionErrors.Add(LastSolveReport.DiagnosticsMessage);

        EvaluateDeferredTexts();

        return LastSolveReport.Converged && RejectUnsatisfiedEquations(LastSolveReport) && !HasErrors;
    }

    /// <summary>Sets the texts whose inputs are known by now; other equations may need them, as a fluid name for example.</summary>
    private bool EvaluateReadyTexts()
        => _deferredStringAssignments.RemoveAll(e =>
        {
            if (e.LeftHandSide is not VariableNode target || !CollectVars(e.RightHandSide).All(v => _variableStore.IsExplicitlySet(v) || _variableStore.IsSolvedSet(v))) return false;
            try
            {
                _evaluator.ResetEvaluationDependencyFlag();
                string text = _evaluator.EvaluateString(e.RightHandSide);
                if (_evaluator.DidEvaluationUseNonExplicitVariable()) return false;
                _variableStore.SetStringVariable(target.Name, text);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
        }) > 0;

    /// <summary>Evaluates text equations that had to wait for a number or for another text, such as Phase$(Water, T=T_2, P=P_2).</summary>
    private void EvaluateDeferredTexts()
    {
        var open = _deferredStringAssignments.Where(e => e.LeftHandSide is VariableNode).ToList();
        for (int before = open.Count + 1; open.Count > 0 && open.Count < before;)
        {
            before = open.Count;
            open.RemoveAll(e =>
            {
                try { _variableStore.SetStringVariable(((VariableNode)e.LeftHandSide).Name, _evaluator.EvaluateString(e.RightHandSide)); return true; }
                catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
            });
        }
        foreach (var e in open)
            try { _evaluator.EvaluateString(e.RightHandSide); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _executionErrors.Add($"Line {e.Line} ({CallTrace.Readable(e.ToString())}): {CallTrace.Describe(ex)}"); }
    }

    /// <summary>The size of the Arrays table: the highest index, and one column per array (per second index of a matrix).</summary>
    internal (int Rows, int Columns) ArrayExtent()
    {
        var elements = _allExpandedEquations.SelectMany(e => CollectVars(e.LeftHandSide).Concat(CollectVars(e.RightHandSide))).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(v => Regex.Match(v, @"^([^\[]+)\[(\d+)(?:,(\d+))?\]$")).Where(m => m.Success).ToList();
        return elements.Count == 0 ? (0, 0) : (elements.Max(m => int.Parse(m.Groups[2].Value)), elements.Select(m => (m.Groups[1].Value.ToUpperInvariant(), m.Groups[3].Value)).Distinct().Count());
    }

    /// <summary>The file of the model, when it has one.</summary>
    public string? ModelPath { get; set; }

    /// <summary>Relative residual above which an equation counts as not satisfied, whatever the solver reported.</summary>
    private const double UnsatisfiedResidual = 1e-4;

    /// <summary>A solution that does not satisfy the user's equations is never reported as solved.</summary>
    private bool RejectUnsatisfiedEquations(SolveReport report)
    {
        var bad = report.Residuals.Where(r => !(r.RelativeResidual <= UnsatisfiedResidual)).OrderByDescending(r => r.RelativeResidual).Take(3).ToList();
        if (bad.Count == 0) return true;
        report.Converged = false;
        report.DiagnosticsMessage = "The solution does not satisfy: " + string.Join("; ", bad.Select(r => $"line {r.Line}: {r.Equation} (relative residual {r.RelativeResidual:G3})"));
        _executionErrors.Add(report.DiagnosticsMessage);
        return false;
    }

    internal IEnumerable<(EquationNode Equation, IReadOnlyCollection<string> Left, IReadOnlyCollection<string> Right)> EquationVariables => _allExpandedEquations.Select(e => (e, (IReadOnlyCollection<string>)CollectVars(e.LeftHandSide), (IReadOnlyCollection<string>)CollectVars(e.RightHandSide)));

    /// <summary>Calls that stand among <see cref="EquationVariables"/> already, with an equation for each output.</summary>
    private readonly HashSet<CallStatementNode> _expandedCalls = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variables that integrals run over; their limits determine them.</summary>
    internal IEnumerable<string> IntegrationVariables => _integralSpecs.Select(s => s.IntegralCall.Arguments.ElementAtOrDefault(1)).OfType<VariableNode>().Select(v => v.Name);

    /// <summary>The calls that could not be written as equations.</summary>
    internal IEnumerable<(CallStatementNode Call, IReadOnlyCollection<string> Inputs, IReadOnlyCollection<string> Outputs)> CallVariables
        => _callStatements.Where(c => !_expandedCalls.Contains(c)).Select(c => (c, (IReadOnlyCollection<string>)c.Inputs.SelectMany(CollectVars).ToList(), (IReadOnlyCollection<string>)c.Outputs.SelectMany(CollectVars).ToList()));

    internal IEnumerable<string> NamedVariables => _allExpandedEquations.SelectMany(e => CollectVars(e.LeftHandSide).Concat(CollectVars(e.RightHandSide)));

    /// <summary>Both sides of every equation whose variables all have a given value, leaving out integrals and equations that cannot be evaluated there.</summary>
    internal List<(EquationNode Equation, double Left, double Right)> EvaluateAt(IReadOnlyDictionary<string, double> values)
    {
        var store = _variableStore.Clone();
        foreach (var (name, value) in values) store.SetVariable(name, value);
        var evaluator = _evaluator.CreateChildEvaluator(store);
        var sides = new List<(EquationNode, double, double)>();
        foreach (var eq in _allExpandedEquations)
        {
            if (eq.LeftHandSide is VariableNode lv && IsStringVarName(lv.Name)) continue;
            if (ContainsCall(eq.LeftHandSide, "INTEGRAL", "RANDOM", "RANDG") || ContainsCall(eq.RightHandSide, "INTEGRAL", "RANDOM", "RANDG")) continue;
            var vars = CopyVars(eq.LeftHandSide);
            vars.UnionWith(CollectVars(eq.RightHandSide));
            if (vars.Any(v => !IsStringVarName(v) && !values.ContainsKey(v) && !_variableStore.Constants.ContainsKey(v) && !VariableStore.IsBuiltInConstant(v))) continue;
            try { sides.Add((eq, evaluator.Evaluate(eq.LeftHandSide), evaluator.Evaluate(eq.RightHandSide))); }
            catch (Exception caught) when (caught is not OperationCanceledException) { }
        }
        return sides;
    }

    /// <summary>True when the equation calls a function whose value is a matter of data or correlation, not of arithmetic.</summary>
    internal static bool UsesExternalFunction(EquationNode eq)
    {
        bool found = false;
        ExpressionNode? Visit(FunctionCallNode f)
        {
            if (!Elementary.Contains(f.FunctionName)) found = true;
            return null;
        }
        MapCalls(eq.LeftHandSide, Visit);
        MapCalls(eq.RightHandSide, Visit);
        return found;
    }

    private static readonly HashSet<string> Elementary = new(StringComparer.OrdinalIgnoreCase)
    {
        "SIN", "COS", "TAN", "ARCSIN", "ARCCOS", "ARCTAN", "SINH", "COSH", "TANH", "EXP", "LN", "LOG10", "SQRT", "ABS", "MIN", "MAX", "SUM", "PRODUCT",
        "CONVERT", "CONVERTTEMP", "SIGN", "STEP", "IF", "ROUND", "TRUNC", "AVERAGE"
    };

    private void PopulateAllEquationResiduals(SolveReport report)
    {
        report.Residuals.Clear();
        var lineToBlock = new Dictionary<int, int>();
        foreach (var b in report.Blocks)
            foreach (int ln in b.EquationLines)
                lineToBlock[ln] = b.BlockIndex;

        double maxRes = 0.0;
        foreach (var eq in _allExpandedEquations)
        {
            if (eq.LeftHandSide is VariableNode lv && IsStringVarName(lv.Name)) continue;
            // Integral() is held by the integrator, and Random() differs on every evaluation.
            if (ContainsCall(eq.LeftHandSide, "INTEGRAL", "RANDOM", "RANDG") || ContainsCall(eq.RightHandSide, "INTEGRAL", "RANDOM", "RANDG")) continue;
            try
            {
                double lhs = _evaluator.Evaluate(eq.LeftHandSide);
                double rhs = _evaluator.Evaluate(eq.RightHandSide);
                double absRes = double.IsFinite(lhs) && double.IsFinite(rhs) ? Math.Abs(lhs - rhs) : double.NaN;
                double scale = Math.Max(1.0, Math.Max(Math.Abs(lhs), Math.Abs(rhs)));
                double relRes = double.IsFinite(absRes) ? absRes / scale : double.NaN;
                if (double.IsFinite(absRes) && absRes > maxRes) maxRes = absRes;
                int blk = lineToBlock.TryGetValue(eq.Line, out int bi) ? bi : -1;
                report.Residuals.Add(new EquationResidual(eq, absRes, blk, relRes));
            }
            catch (Exception caught) when (caught is not OperationCanceledException)
            {
                // Skip non-numeric or string equations
            }
        }
        if (maxRes > report.MaxResidual) report.MaxResidual = maxRes;
    }

    // =========================================================================
    // Helper Phases
    // =========================================================================

    private void SeedConstantScalars(List<StatementNode> statements)
    {
        // Only seed scalar variables that appear on the LHS of a single equation (never over-constrain e.g. `HR = ...; HR = HP`)
        var lhsCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var stmt in statements)
            if (stmt is EquationNode eq && eq.LeftHandSide is VariableNode lv)
                lhsCount[lv.Name] = lhsCount.GetValueOrDefault(lv.Name) + 1;

        // Multi-pass seeding of simple scalar definitions (e.g., `M = 21`, `n = 5`, `L = 1.0`) so DUPLICATE bounds work
        List<EquationNode>? open = null;
        for (int pass = 0; pass < 4; pass++)
        {
            bool progress = false;
            var later = new List<EquationNode>();
            foreach (var eq in open ?? statements.OfType<EquationNode>())
            {
                if (eq.LeftHandSide is not VariableNode lv || lv.Name.EndsWith('$')) continue;
                if (lhsCount.GetValueOrDefault(lv.Name) > 1) continue;
                if (_variableStore.IsUserExplicitlySet(lv.Name)) continue;
                if (pass == 0 && ContainsIntegral(eq.RightHandSide)) continue;

                var rhsVars = CollectVars(eq.RightHandSide);
                if (rhsVars.Contains(lv.Name)) continue;
                later.Add(eq);
                bool known = true;
                foreach (string v in rhsVars)
                    if (!_variableStore.IsExplicitlySet(v)) { known = false; break; }
                if (known)
                {
                    try
                    {
                        _evaluator.ResetEvaluationDependencyFlag();
                        double val = _evaluator.Evaluate(eq.RightHandSide);
                        if (!_evaluator.DidEvaluationUseNonExplicitVariable() && double.IsFinite(val))
                        {
                            _variableStore.SetVariable(lv.Name, val);
                            progress = true;
                        }
                    }
                    catch (Exception caught) when (caught is not OperationCanceledException) { /* Defer real error reporting to the main evaluation pass */ }
                }
            }
            if (!progress) break;
            open = later;
        }
    }

    private void ExpandStatements(
        List<StatementNode> source,
        Dictionary<string, int> loopEnv,
        List<StatementNode> output)
    {
        foreach (var stmt in source)
        {
            switch (stmt)
            {
                case DuplicateNode dup:
                {
                    var startNode = SubstituteExpression(dup.Start, loopEnv);
                    var endNode = SubstituteExpression(dup.End, loopEnv);
                    if (CollectVars(startNode).Concat(CollectVars(endNode)).FirstOrDefault(v => !IsGiven(v) && !_variableStore.IsSolvedSet(v)) is { } open)
                        throw new InvalidOperationException($"Line {dup.Line}: the limits of DUPLICATE {dup.IndexVar} must be known before solving, and {open} is not.");
                    int s = (int)Math.Round(IndexValue(startNode));
                    int e = (int)Math.Round(IndexValue(endNode));
                    if (e - s > 50_000)
                        throw new InvalidOperationException($"DUPLICATE loop '{dup.IndexVar}={s},{e}' exceeds safety limit (50,000 iterations).");

                    for (int i = s; i <= e; i++)
                    {
                        var childEnv = new Dictionary<string, int>(loopEnv, StringComparer.OrdinalIgnoreCase)
                        {
                            [dup.IndexVar] = i
                        };
                        ExpandStatements(dup.Body, childEnv, output);
                    }
                    break;
                }

                case EquationNode eq:
                {
                    var lhs = SubstituteExpression(eq.LeftHandSide, loopEnv);
                    var rhs = SubstituteExpression(eq.RightHandSide, loopEnv);
                    // Expand EES Array-Range assignments: X[1, 1..N] = [1, 2, 3] or B[1..N] = [a, b, c]
                    if (lhs is ArrayRangeNode lRange && rhs is ArrayLiteralNode rLit)
                    {
                        int sIdx = (int)Math.Round(IndexValue(lRange.Start));
                        var prefVals = lRange.PrefixIndices.Select(p => (int)Math.Round(IndexValue(p))).ToList();
                        var suffVals = lRange.SuffixIndices.Select(sf => (int)Math.Round(IndexValue(sf))).ToList();
                        for (int k = 0; k < rLit.Elements.Count; k++)
                        {
                            string elem = lRange.FormatElementName(prefVals, sIdx + k, suffVals);
                            output.Add(new EquationNode(new VariableNode(elem) { Line = eq.Line }, rLit.Elements[k]) { Line = eq.Line });
                        }
                        break;
                    }
                    if (lhs is ArrayRangeNode lr2 && rhs is ArrayRangeNode rr2)
                    {
                        List<string> to = lr2.ElementNames(IndexValue).ToList(), from = rr2.ElementNames(IndexValue).ToList();
                        if (to.Count != from.Count) throw new InvalidOperationException($"Line {eq.Line}: {lr2} has {to.Count} elements and {rr2} has {from.Count}.");
                        for (int k = 0; k < to.Count; k++)
                            output.Add(new EquationNode(new VariableNode(to[k]) { Line = eq.Line }, new VariableNode(from[k]) { Line = eq.Line }) { Line = eq.Line });
                        break;
                    }
                    output.Add(new EquationNode(lhs, rhs) { Line = eq.Line });
                    break;
                }

                case CallStatementNode call:
                {
                    var ins = call.Inputs.Select(a => SubstituteExpression(a, loopEnv)).ToList();
                    var outs = call.Outputs.Select(a => SubstituteExpression(a, loopEnv)).ToList();
                    output.Add(new CallStatementNode(call.TargetName, ins, outs) { Line = call.Line });
                    break;
                }

                case DirectiveNode or PlotCommandNode:
                    break; // already processed
            }
        }
    }

    private ExpressionNode SubstituteExpression(ExpressionNode expr, Dictionary<string, int> loopEnv)
    {
        switch (expr)
        {
            case NumberNode n:
                return n;
            case StringLiteralNode sl:
                return sl;
            case VariableNode v:
                if (loopEnv.TryGetValue(v.Name, out int loopVal))
                    return new NumberNode(loopVal) { Line = v.Line };
                return v;
            case ArrayAccessNode arr:
            {
                var subIndices = arr.Indices.Select(idx => SubstituteExpression(idx, loopEnv)).ToList();
                bool canFlatten = subIndices.All(idx => idx is NumberNode || CollectVars(idx).All(IsGiven));
                if (!canFlatten)
                    return new ArrayAccessNode(arr.BaseName, subIndices) { Line = arr.Line };

                var idxVals = new List<string>(subIndices.Count);
                foreach (var subIdx in subIndices)
                {
                    int iv = (int)Math.Round(subIdx is NumberNode whole ? whole.Value : IndexValue(subIdx));
                    idxVals.Add(iv.ToString(CultureInfo.InvariantCulture));
                }
                return new VariableNode($"{arr.BaseName}[{string.Join(",", idxVals)}]") { Line = arr.Line };
            }
            case IndexRangeNode more:
                return new IndexRangeNode(SubstituteExpression(more.Start, loopEnv), SubstituteExpression(more.End, loopEnv)) { Line = more.Line };
            case ArrayRangeNode range:
                return new ArrayRangeNode(
                    range.BaseName,
                    SubstituteExpression(range.Start, loopEnv),
                    SubstituteExpression(range.End, loopEnv),
                    range.PrefixIndices.Select(p => SubstituteExpression(p, loopEnv)).ToList(),
                    range.SuffixIndices.Select(sf => SubstituteExpression(sf, loopEnv)).ToList())
                { Line = range.Line };
            case ArrayLiteralNode lit:
                return new ArrayLiteralNode(lit.Elements.Select(e => SubstituteExpression(e, loopEnv)).ToList())
                { Line = lit.Line };
            case NamedArgNode na:
                return new NamedArgNode(na.Name, SubstituteExpression(na.Value, loopEnv)) { Line = na.Line };
            case UnaryOperationNode u:
                return new UnaryOperationNode(u.Operator, SubstituteExpression(u.Operand, loopEnv)) { Line = u.Line };
            case BinaryOperationNode b:
                return new BinaryOperationNode(
                    SubstituteExpression(b.Left, loopEnv),
                    b.Operator,
                    SubstituteExpression(b.Right, loopEnv))
                { Line = b.Line };
            case FunctionCallNode fn:
            {
                // Unroll SUM(body, k=start, end) and PRODUCT(body, k=start, end) whenever bounds are known constants
                // so Tarjan SCC, CollectVars, and colored Jacobians see every concrete array element (e.g. Matrix2.ees).
                string fnUp = fn.FunctionName.ToUpperInvariant();
                if ((fnUp == "SUM" || fnUp == "PRODUCT") && fn.Arguments.Count == 3 && fn.Arguments[1] is NamedArgNode ser)
                {
                    var sNode = SubstituteExpression(ser.Value, loopEnv);
                    var eNode = SubstituteExpression(fn.Arguments[2], loopEnv);
                    if (CollectVars(sNode).All(IsGiven) && CollectVars(eNode).All(IsGiven))
                    {
                        try
                        {
                            int sVal = (int)Math.Round(IndexValue(sNode));
                            int eVal = (int)Math.Round(IndexValue(eNode));
                            if (eVal >= sVal && eVal - sVal <= 200)
                            {
                                var op = fnUp == "SUM" ? BinaryOperator.Add : BinaryOperator.Multiply;
                                ExpressionNode? acc = null;
                                for (int k = sVal; k <= eVal; k++)
                                {
                                    var innerEnv = new Dictionary<string, int>(loopEnv, StringComparer.OrdinalIgnoreCase)
                                    {
                                        [ser.Name] = k
                                    };
                                    var term = SubstituteExpression(fn.Arguments[0], innerEnv);
                                    acc = acc == null ? term : new BinaryOperationNode(acc, op, term) { Line = fn.Line };
                                }
                                return acc ?? new NumberNode(fnUp == "SUM" ? 0.0 : 1.0) { Line = fn.Line };
                            }
                        }
                        catch (Exception caught) when (caught is not OperationCanceledException) { }
                    }
                }
                return fn.WithArguments(fn.Arguments.Select(a => SubstituteExpression(a, loopEnv)).ToList());
            }
            default:
                return expr;
        }
    }

    /// <summary>The equations with the units that routines in DLLs tell, and an equation for every output of a CALL to one.</summary>
    private List<EquationNode> WithToldUnits(List<EquationNode> equations)
    {
        if (_evaluator.Externals.Count == 0 && !_callStatements.Any(c => c.TargetName.ToUpperInvariant() is "NASA" or "NH3H2O")) return equations;
        void Tell(ExpressionNode node)
        {
            switch (node)
            {
                case BinaryOperationNode b: Tell(b.Left); Tell(b.Right); break;
                case UnaryOperationNode u: Tell(u.Operand); break;
                case NamedArgNode n: Tell(n.Value); break;
                case FunctionCallNode f:
                    f.Arguments.ForEach(Tell);
                    if (_evaluator.Externals.TryGetValue(f.FunctionName, out var routine) && !f.Arguments.Any(a => a is ArrayRangeNode))
                        f.ToldUnits = (_evaluator.UnitsOf(routine, f.Arguments, 1, ofOutputs: true)[0], _evaluator.UnitsOf(routine, f.Arguments, 1, ofOutputs: false));
                    break;
            }
        }
        foreach (var equation in equations) { Tell(equation.LeftHandSide); Tell(equation.RightHandSide); }

        var all = new List<EquationNode>(equations);
        foreach (var call in _callStatements)
        {
            if (!_evaluator.Externals.TryGetValue(call.TargetName, out var routine))
            {
                if (BuiltInUnits(call) is not var (inUnits, outUnits)) continue;
                for (int k = 0; k < Math.Min(outUnits.Length, call.Outputs.Count); k++)
                    if (call.Outputs[k] is not EmptyArgNode) all.Add(new EquationNode(call.Outputs[k], new FunctionCallNode(call.TargetName, call.Inputs) { Line = call.Line, ToldUnits = (outUnits[k], k == 0 ? inUnits : Array.Empty<string?>()) }) { Line = call.Line });
                continue;
            }
            List<ExpressionNode> inputs = Numbered(call.Inputs), outputs = Numbered(call.Outputs);
            inputs.ForEach(Tell);
            string?[] wanted = _evaluator.UnitsOf(routine, inputs, outputs.Count, ofOutputs: false), given = _evaluator.UnitsOf(routine, inputs, outputs.Count, ofOutputs: true);
            for (int k = 0; k < outputs.Count; k++)
                if (outputs[k] is not EmptyArgNode) all.Add(new EquationNode(outputs[k], new FunctionCallNode(call.TargetName, inputs) { Line = call.Line, ToldUnits = (given[k], k == 0 ? wanted : Array.Empty<string?>()) }) { Line = call.Line });
        }
        return all;
    }

    /// <summary>The units of the procedures whose units do not follow the unit system.</summary>
    private (string?[] Inputs, string?[] Outputs)? BuiltInUnits(CallStatementNode call)
    {
        if (_evaluator.UserProcedures.ContainsKey(call.TargetName)) return null;
        if (call.TargetName.Equals("NASA", StringComparison.OrdinalIgnoreCase)) return (new[] { null, "K" }, new[] { "kJ/kmol-K", "kJ/kmol", "kJ/kmol-K" });
        if (!call.TargetName.Equals("NH3H2O", StringComparison.OrdinalIgnoreCase)) return null;
        string?[] units = { "K", "bar", "-", "kJ/kg", "kJ/kg-K", "kJ/kg", "m^3/kg", "-" };
        string code = call.Inputs.Count > 0 && call.Inputs[0] is NumberNode n ? n.Value.ToString("F0", CultureInfo.InvariantCulture) : "";
        return (new string?[] { null }.Concat(code.Where(c => c is >= '1' and <= '8').Select(c => units[c - '1'])).ToArray(), units);
    }

    /// <summary>The arguments of a CALL with X[1..3] written out as three.</summary>
    private List<ExpressionNode> Numbered(List<ExpressionNode> arguments)
    {
        if (!arguments.Any(a => a is ArrayRangeNode)) return arguments;
        RunDirectEvaluationPass(_algebraicEquations); // the bounds may be variables
        return arguments.SelectMany(a => a is ArrayRangeNode r
            ? r.ElementNames(_evaluator.Evaluate).Select(name => (ExpressionNode)new VariableNode(name) { Line = a.Line })
            : new[] { a }).ToList();
    }

    private void ExpandProcedureCalls()
    {
        int callSeq = 0;
        foreach (var call in _callStatements)
        {
            callSeq++;
            int before = _allExpandedEquations.Count;
            if (_evaluator.UserProcedures.TryGetValue(call.TargetName, out var proc))
            {
                for (int k = 0; k < Math.Min(proc.Outputs.Count, call.Outputs.Count); k++)
                {
                    if (call.Outputs[k] is EmptyArgNode) continue; // left out, as in CALL P(a: , c)
                    // A text output is no numeric equation; it is evaluated as soon as the inputs are known.
                    if (proc.Outputs[k].EndsWith('$') || (call.Outputs[k] is VariableNode outVarNode && IsStringVarName(outVarNode.Name)))
                    {
                        string textCall = $"__proc_{proc.Name}_{callSeq}_{k}$";
                        _evaluator.SyntheticProcCalls[textCall] = (proc, k);
                        if (call.Outputs[k] is VariableNode) _deferredStringAssignments.Add(new EquationNode(call.Outputs[k], new FunctionCallNode(textCall, call.Inputs) { Line = call.Line }) { Line = call.Line });
                        continue;
                    }
                    if (call.Outputs[k] is ArrayRangeNode outRange)
                    {
                        RunDirectEvaluationPass(_algebraicEquations);
                        int rStart = (int)Math.Round(_evaluator.Evaluate(outRange.Start));
                        int rEnd = (int)Math.Round(_evaluator.Evaluate(outRange.End));
                        string formalOut = proc.Outputs[k];
                        int brk = formalOut.IndexOf('[');
                        string formalBase = brk > 0 ? formalOut[..brk] : formalOut;
                        for (int idx = rStart; idx <= rEnd; idx++)
                        {
                            string synthFn = $"__proc_{proc.Name}_{callSeq}_arr_{k}_{idx}";
                            _evaluator.SyntheticArrayProcCalls[synthFn] = (proc, formalBase, idx);
                            var rhsCall = new FunctionCallNode(synthFn, call.Inputs) { Line = call.Line };
                            var eq = new EquationNode(new VariableNode($"{outRange.BaseName}[{idx}]") { Line = call.Line }, rhsCall) { Line = call.Line };
                            _algebraicEquations.Add(eq);
                            _allExpandedEquations.Add(eq);
                        }
                        continue;
                    }
                    int outputIndex = k;
                    string synthFn2 = $"__proc_{proc.Name}_{callSeq}_{k}";
                    _evaluator.SyntheticProcCalls[synthFn2] = (proc, outputIndex);
                    var rhsCall2 = new FunctionCallNode(synthFn2, call.Inputs) { Line = call.Line };
                    var eq2 = new EquationNode(call.Outputs[k], rhsCall2) { Line = call.Line };
                    _algebraicEquations.Add(eq2);
                    _allExpandedEquations.Add(eq2);
                }
            }
            else if (_evaluator.Externals.ContainsKey(call.TargetName))
            {
                var inputs = Numbered(call.Inputs);
                var outputs = Numbered(call.Outputs);
                var formalInputs = inputs.Select((e, i) => ExpressionEvaluatorVisitor.IsTextArgument(e) ? $"In{i + 1}$" : $"In{i + 1}").ToList();
                var formalOutputs = outputs.Select((_, i) => $"Out{i + 1}").ToList();
                static List<ExpressionNode> Variables(IEnumerable<string> names) => names.Select(n => (ExpressionNode)new VariableNode(n)).ToList();
                var external = new ProcedureDefNode($"__external_{call.TargetName}", formalInputs, formalOutputs,
                    new List<StatementNode> { new CallStatementNode(call.TargetName, Variables(formalInputs), Variables(formalOutputs)) });
                for (int k = 0; k < outputs.Count; k++)
                {
                    if (outputs[k] is EmptyArgNode) continue;
                    string synthFn = $"__proc_{call.TargetName}_{callSeq}_{k}";
                    _evaluator.SyntheticProcCalls[synthFn] = (external, k);
                    var eq = new EquationNode(outputs[k], new FunctionCallNode(synthFn, inputs) { Line = call.Line }) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (PropertyProcedures.Expand(call) is { } properties)
            {
                foreach (var (output, property) in properties)
                {
                    var eq = new EquationNode(output, property) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "NASA", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 2)
            {
                // Built-in EES CALL NASA(Species$, T : cp, h, s)
                var nasaProc = new ProcedureDefNode(
                    "__builtin_NASA",
                    new List<string> { "Species$", "T" },
                    new List<string> { "cp", "h", "s" },
                    new List<StatementNode>
                    {
                        new CallStatementNode("NASA",
                            new List<ExpressionNode> { new VariableNode("Species$"), new VariableNode("T") },
                            new List<ExpressionNode> { new VariableNode("cp"), new VariableNode("h"), new VariableNode("s") })
                    });
                for (int k = 0; k < Math.Min(3, call.Outputs.Count); k++)
                {
                    if (call.Outputs[k] is EmptyArgNode) continue;
                    string synthFn = $"__proc_NASA_{callSeq}_{k}";
                    _evaluator.SyntheticProcCalls[synthFn] = (nasaProc, k);
                    var eq = new EquationNode(call.Outputs[k], new FunctionCallNode(synthFn, call.Inputs) { Line = call.Line }) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "NH3H2O", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 4)
            {
                // Built-in EES CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, Qu)
                var nh3Proc = new ProcedureDefNode(
                    "__builtin_NH3H2O",
                    new List<string> { "Code", "In1", "In2", "In3" },
                    new List<string> { "T", "P", "x", "h", "s", "u", "v", "Qu" },
                    new List<StatementNode>
                    {
                        new CallStatementNode("NH3H2O",
                            new List<ExpressionNode> { new VariableNode("Code"), new VariableNode("In1"), new VariableNode("In2"), new VariableNode("In3") },
                            new List<ExpressionNode> { new VariableNode("T"), new VariableNode("P"), new VariableNode("x"), new VariableNode("h"), new VariableNode("s"), new VariableNode("u"), new VariableNode("v"), new VariableNode("Qu") })
                    });
                for (int k = 0; k < Math.Min(8, call.Outputs.Count); k++)
                {
                    if (call.Outputs[k] is EmptyArgNode) continue;
                    string synthFn = $"__proc_NH3H2O_{callSeq}_{k}";
                    _evaluator.SyntheticProcCalls[synthFn] = (nh3Proc, k);
                    var eq = new EquationNode(call.Outputs[k], new FunctionCallNode(synthFn, call.Inputs) { Line = call.Line }) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "CURVEFIT1D", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 3)
            {
                // Built-in EES CALL CURVEFIT1D(Model$, X[1..n], Y[1..n] : a[0..m], rms, bias, R2, a_err[0..m])
                // Defer evaluation until direct pass solves X[..], Y[..] arrays!
                RunDirectEvaluationPass(_algebraicEquations);
                try
                {
                    string modelSpec = _evaluator.EvaluateString(call.Inputs[0]);
                    double[] xs = ReadArrayRangeValues(call.Inputs[1]);
                    double[] ys = ReadArrayRangeValues(call.Inputs[2]);
                    var (coeffs, rms, bias, r2, errs) = EesEngineeringLibrary.EvaluateCurveFit1D(modelSpec, xs, ys);
                    if (call.Outputs.Count >= 1) WriteArrayOrScalarOutput(call.Outputs[0], coeffs);
                    if (call.Outputs.Count >= 2 && call.Outputs[1] is VariableNode vRms) _variableStore.SetVariable(vRms.Name, rms);
                    if (call.Outputs.Count >= 3 && call.Outputs[2] is VariableNode vBias) _variableStore.SetVariable(vBias.Name, bias);
                    if (call.Outputs.Count >= 4 && call.Outputs[3] is VariableNode vR2) _variableStore.SetVariable(vR2.Name, 100 * r2); // EES gives it in percent
                    if (call.Outputs.Count >= 5) WriteArrayOrScalarOutput(call.Outputs[4], errs);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _executionErrors.Add($"Line {call.Line}: CURVEFIT1D failed: {ex.Message}");
                }
            }
            else if (ExpressionEvaluatorVisitor.BuiltinProcedureSpecs.TryGetValue(call.TargetName, out var bpSpec)
                     && call.Inputs.Count >= bpSpec.MinInputs)
            {
                List<ExpressionNode> givenInputs = Numbered(call.Inputs), wantedOutputs = Numbered(call.Outputs);
                var inParamNames = bpSpec.ParamNames.Take(givenInputs.Count).ToList();
                while (inParamNames.Count < givenInputs.Count) inParamNames.Add($"In{inParamNames.Count + 1}");
                int outCount = Math.Min(bpSpec.MaxOutputs, wantedOutputs.Count);
                var outParamNames = Enumerable.Range(1, outCount).Select(i => $"Out{i}").ToList();
                var builtinProc = new ProcedureDefNode(
                    $"__builtin_{call.TargetName}",
                    inParamNames,
                    outParamNames,
                    new List<StatementNode>
                    {
                        new CallStatementNode(call.TargetName,
                            inParamNames.Select(n => (ExpressionNode)new VariableNode(n)).ToList(),
                            outParamNames.Select(n => (ExpressionNode)new VariableNode(n)).ToList())
                    });
                for (int k = 0; k < outCount; k++)
                {
                    if (wantedOutputs[k] is EmptyArgNode) continue;
                    string synthFn = $"__proc_{call.TargetName}_{callSeq}_{k}";
                    _evaluator.SyntheticProcCalls[synthFn] = (builtinProc, k);
                    var eq = new EquationNode(wantedOutputs[k], new FunctionCallNode(synthFn, givenInputs) { Line = call.Line }) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "ERROR", StringComparison.OrdinalIgnoreCase))
            {
                _executionErrors.Add($"Line {call.Line}: CALL ERROR invoked at top level.");
            }
            else
            {
                _executionErrors.Add($"Line {call.Line}: Unknown procedure or subprogram '{call.TargetName}'. If it is part of an EES library, {IO.UserlibLoader.Hint}");
            }
            if (_allExpandedEquations.Count > before || _evaluator.UserProcedures.ContainsKey(call.TargetName)) _expandedCalls.Add(call);
        }
    }

    /// <summary>
    /// Takes out the equations that read the integral table with IntegralValue, and those that build on them: they can only be solved
    /// once the integration is done. An integrand that itself needs one keeps them all in place.
    /// </summary>
    private List<EquationNode> SetAsideIntegralValues()
    {
        var waiting = new List<EquationNode>();
        if (_integralSpecs.Count == 0) return waiting;
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (bool found = true; found;)
        {
            found = false;
            foreach (var eq in _algebraicEquations.Except(waiting).ToList())
            {
                if (!ContainsCall(eq.LeftHandSide, "INTEGRALVALUE") && !ContainsCall(eq.RightHandSide, "INTEGRALVALUE") && !CollectVars(eq.LeftHandSide).Concat(CollectVars(eq.RightHandSide)).Any(results.Contains)) continue;
                waiting.Add(eq);
                if (eq.LeftHandSide is VariableNode result) results.Add(result.Name);
                found = true;
            }
        }
        if (_integralSpecs.Any(s => results.Contains(s.DepVar) || CollectVars(s.IntegralCall).Any(results.Contains))) return new();
        _algebraicEquations.RemoveAll(waiting.Contains);
        return waiting;
    }

    private void SolveStandaloneEquationsBeforeOde()
    {
        var odeVars = new HashSet<string>(_integralSpecs.Select(sp => sp.DepVar), StringComparer.OrdinalIgnoreCase);
        foreach (var sp in _integralSpecs)
            if (sp.IntegralCall.Arguments.Count >= 2 && sp.IntegralCall.Arguments[1] is VariableNode iv) odeVars.Add(iv.Name);

        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (var eq in _algebraicEquations.ToList())
            {
                var open = OpenVariables(eq);
                if (open.Count != 1 || CollectVars(eq.LeftHandSide).Concat(CollectVars(eq.RightHandSide)).Any(odeVars.Contains)) continue;
                if (!new TarjanBlockSolver(_variableStore, _evaluator, _solverSettings).Solve(new[] { eq }, open.ToList(), CollectVars).Converged) continue;
                progress = true;
                RunDirectEvaluationPass(_algebraicEquations);
            }
        }
    }

    private bool IsKnown(string v) => _variableStore.IsExplicitlySet(v) || _variableStore.IsSolvedSet(v);

    private HashSet<string> OpenVariables(EquationNode eq)
    {
        var vars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string v in CollectVars(eq.LeftHandSide)) if (!IsKnown(v)) vars.Add(v);
        foreach (string v in CollectVars(eq.RightHandSide)) if (!IsKnown(v)) vars.Add(v);
        return vars;
    }

    private bool IsSatisfied(EquationNode eq)
    {
        try
        {
            double l = _evaluator.Evaluate(eq.LeftHandSide), r = _evaluator.Evaluate(eq.RightHandSide);
            return double.IsFinite(l) && double.IsFinite(r) && Math.Abs(l - r) <= 1e-8 * Math.Max(1.0, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        catch (Exception caught) when (caught is not OperationCanceledException) { return false; }
    }

    private static readonly (string Name, double Value)[] RuntimeCounters = { ("TableRun#", 1.0), ("Loop#", 1.0), ("PixelsPerInch#", 96.0), ("DiagramWidth#", 800.0), ("DiagramHeight#", 600.0) };

    /// <summary>Set while solving a Parametric Table: the table, not the last saved run, then supplies the table inputs.</summary>
    public bool InTableRun { get; set; }
    /// <summary>Stops when the equations are counted and their units are checked, without solving them.</summary>
    public bool CheckOnly { get; init; }

    /// <summary>The run of the Parametric Table whose inputs are the ones saved with the solution; 1 when there is none.</summary>
    private int SavedTableRun()
    {
        if (InTableRun || SourceEesDocument is not { IsBinarySource: true } doc) return 1;
        var saved = doc.Variables.Where(v => v.SolveBlock == IO.EesVariableInfo.BlockTable && v.SolvedValue is { } x && double.IsFinite(x))
            .DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => v.Name, v => v.SolvedValue!.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var table in doc.ParametricTables)
            for (int r = table.Rows.Count - 1; r >= 0; r--)
            {
                var inputs = Enumerable.Range(0, table.Columns.Count).Where(c => table.IsInput[r][c] && double.IsFinite(table.Rows[r][c])).ToList();
                if (inputs.Count > 0 && inputs.All(c => saved.TryGetValue(table.Columns[c], out double x) && Math.Abs(x - table.Rows[r][c]) <= 1e-9 * Math.Max(1, Math.Abs(x))))
                    return r + 1;
            }
        return 1;
    }

    private string? ExternalInputSource(IO.EesVariableInfo v) => v.SolveBlock switch
    {
        IO.EesVariableInfo.BlockConstant => "input saved in the .EES file",
        IO.EesVariableInfo.BlockTable when !InTableRun => "Parametric Table input of the last run saved in the .EES file",
        IO.EesVariableInfo.BlockMacro or IO.EesVariableInfo.BlockImport => "set by a macro or import, saved in the .EES file",
        _ => null
    };

    /// <summary>Inputs that no equation has, because they only give other variables their guess or limits.</summary>
    private void BindSources()
    {
        if (!_solverSettings.HasSources || SourceEesDocument is not { IsBinarySource: true } document) return;
        foreach (string name in _solverSettings.AllVariableSettings.Values.SelectMany(s => s.Sources).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !IsKnown(n)).ToList())
            if (document.Variables.Find(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { IsStringVariable: false, SolvedValue: { } value } input && double.IsFinite(value)
                && (ExternalInputSource(input) ?? (input.SolveBlock == 0 && !InTableRun ? "saved in the .EES file; no equation has it" : null)) is { } source && !_algebraicEquations.Any(e => OpenVariables(e).Contains(name)))
            {
                _variableStore.SetVariable(input.Name, value);
                _boundInputs.Add(new InputBinding(input.Name, value, source));
            }
    }

    /// <summary>
    /// Supplies the inputs that live outside the Equations window and fails when variables stay undefined.
    /// In a native .EES file those are the variables EES recorded as "not solved by any block" (see
    /// <see cref="IO.EesVariableInfo.SolveBlock"/>). They are listed in <see cref="BoundInputs"/>.
    /// Guesses, bounds and saved results of computed variables are never used as inputs.
    /// </summary>
    private bool CloseOpenSystem(bool includeIntegrals)
    {
        BindSources();
        var eqs = new List<HashSet<string>>();
        foreach (var eq in _algebraicEquations)
        {
            var open = OpenVariables(eq);
            if (open.Count > 0) eqs.Add(open);
        }
        if (includeIntegrals)
        {
            // Each Integral() defines its state; the integration variable is defined by the limits.
            var indVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var spec in _integralSpecs)
            {
                var vars = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { spec.DepVar };
                if (spec.InitOffset != null) vars.UnionWith(CollectVars(spec.InitOffset));
                for (int i = 0; i < spec.IntegralCall.Arguments.Count; i++)
                {
                    if (i == 1 && spec.IntegralCall.Arguments[i] is VariableNode iv) indVars.Add(iv.Name);
                    else vars.UnionWith(CollectVars(spec.IntegralCall.Arguments[i]));
                }
                vars.RemoveWhere(v => IsKnown(v) && !string.Equals(v, spec.DepVar, StringComparison.OrdinalIgnoreCase));
                eqs.Add(vars);
            }
            foreach (var e in eqs) e.ExceptWith(indVars);
            eqs.RemoveAll(e => e.Count == 0);
        }
        var unknowns = new HashSet<string>(eqs.SelectMany(e => e), StringComparer.OrdinalIgnoreCase);
        if (unknowns.Count <= eqs.Count) return true;

        var candidates = RuntimeCounters.Where(c => unknowns.Contains(c.Name)).Select(c => new InputBinding(c.Name, c.Name == "TableRun#" ? SavedTableRun() : c.Name.StartsWith("Diagram") && SourceEesDocument?.Diagram?.Windows[0] is { Width: > 0, Height: > 0 } window ? (c.Name == "DiagramWidth#" ? window.Width : window.Height) : c.Value, "EES run counter")).ToList();
        if (DiagramInputs != null) candidates.AddRange(DiagramInputs.Numbers.Where(n => unknowns.Contains(n.Key)).Select(n => new InputBinding(n.Key, n.Value, Diagrams.DiagramInputs.Source)));
        if (SourceEesDocument is { IsBinarySource: true })
            candidates.AddRange(SourceEesDocument.Variables
                .Where(v => ExternalInputSource(v) != null && !v.IsStringVariable && unknowns.Contains(v.Name) && v.SolvedValue is { } x && double.IsFinite(x) && Math.Abs(x) < 1e50)
                .Select(v => new InputBinding(v.Name, v.SolvedValue!.Value, ExternalInputSource(v)!)));

        // EES marks computed constants like inputs, so variables with an equation of their own come last.
        var defined = new HashSet<string>(_algebraicEquations.Select(e => e.LeftHandSide).OfType<VariableNode>().Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        var bound = new List<InputBinding>();
        foreach (var c in candidates.OrderBy(c => defined.Contains(c.Name)).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (unknowns.Count <= eqs.Count) break;
            unknowns.Remove(c.Name);
            if (HasFullEquationMatching(eqs, unknowns)) bound.Add(c);
            else unknowns.Add(c.Name);
        }

        if (unknowns.Count > eqs.Count)
        {
            var free = FreeVariables(eqs, unknowns);
            var unknownFunctions = _algebraicEquations.SelectMany(e => CallsIn(e.LeftHandSide).Concat(CallsIn(e.RightHandSide))).Where(f => !_evaluator.Knows(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            LastSolveReport = new SolveReport
            {
                Converged = false,
                Underspecified = true,
                TotalEquations = eqs.Count,
                TotalUnknowns = unknowns.Count,
                DiagnosticsMessage = (unknownFunctions.Count == 0 ? "" : $"Unknown function {string.Join(", ", unknownFunctions)}. If it is part of an EES library, {UserlibLoader.Hint} ")
                    + $"Underspecified: {eqs.Count} equations for {unknowns.Count} variables. Define {unknowns.Count - eqs.Count} more of: {string.Join(", ", free.Take(12))}{(free.Count > 12 ? ", ..." : "")}."
            };
            LastSolveReport.FreeVariables.AddRange(free);
            return false;
        }

        foreach (var b in bound) _variableStore.SetVariable(b.Name, b.Value);
        _boundInputs.AddRange(bound);
        if (bound.Count > 0) RunDirectEvaluationPass(_algebraicEquations);
        return true;
    }

    /// <summary>The variables of the under-determined part: everything reachable from an unmatched variable by alternating paths.</summary>
    private static List<string> FreeVariables(List<HashSet<string>> eqs, HashSet<string> unknowns)
    {
        var varToEq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Augment(int e, HashSet<string> seen)
        {
            foreach (var v in eqs[e])
            {
                if (!unknowns.Contains(v) || !seen.Add(v)) continue;
                if (!varToEq.TryGetValue(v, out int other) || Augment(other, seen)) { varToEq[v] = e; return true; }
            }
            return false;
        }
        for (int e = 0; e < eqs.Count; e++) Augment(e, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var eqToVar = varToEq.ToDictionary(kv => kv.Value, kv => kv.Key);

        var free = new HashSet<string>(unknowns.Where(v => !varToEq.ContainsKey(v)), StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(free);
        while (queue.Count > 0)
        {
            string v = queue.Dequeue();
            for (int e = 0; e < eqs.Count; e++)
                if (eqs[e].Contains(v) && eqToVar.TryGetValue(e, out var w) && free.Add(w)) queue.Enqueue(w);
        }
        return free.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
    }


    private static bool HasFullEquationMatching(List<HashSet<string>> eqVarSets, HashSet<string> availableVars)
    {
        int m = eqVarSets.Count;
        if (availableVars.Count < m) return false;
        var varList = availableVars.ToList();
        var varIdx = new Dictionary<string, int>(varList.Count, StringComparer.OrdinalIgnoreCase);
        for (int j = 0; j < varList.Count; j++) varIdx[varList[j]] = j;

        var adj = new List<int>[m];
        for (int i = 0; i < m; i++)
        {
            var row = new List<int>();
            foreach (var v in eqVarSets[i])
                if (varIdx.TryGetValue(v, out int j)) row.Add(j);
            if (row.Count == 0) return false;
            adj[i] = row;
        }

        var matchVar = new int[varList.Count];
        Array.Fill(matchVar, -1);

        bool TryAugment(int eq, bool[] visited)
        {
            foreach (int v in adj[eq])
            {
                if (visited[v]) continue;
                visited[v] = true;
                if (matchVar[v] == -1 || TryAugment(matchVar[v], visited))
                {
                    matchVar[v] = eq;
                    return true;
                }
            }
            return false;
        }

        int matched = 0;
        for (int i = 0; i < m; i++)
        {
            var visited = new bool[varList.Count];
            if (TryAugment(i, visited)) matched++;
            else return false;
        }
        return matched == m;
    }

    private void RunDirectEvaluationPass(List<EquationNode> equations)
    {
        // Identify variables that appear on LHS of MORE than one equation (over-constrained / coupled -> leave to solver)
        var lhsCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in equations)
            if (eq.LeftHandSide is VariableNode lv)
                lhsCount[lv.Name] = lhsCount.GetValueOrDefault(lv.Name) + 1;

        // Also skip equations that depend on ODE integration variables until ODE finishes
        var odeVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sp in _integralSpecs)
        {
            odeVars.Add(sp.DepVar);
            if (sp.IntegralCall.Arguments.Count >= 2 && sp.IntegralCall.Arguments[1] is VariableNode iv)
                odeVars.Add(iv.Name);
        }

        // Iterative explicit topological evaluation (removes solved explicit equations from algebraic list)
        bool progress = true;
        while (progress)
        {
            progress = EvaluateReadyTexts();
            for (int i = equations.Count - 1; i >= 0; i--)
            {
                var eq = equations[i];
                if (eq.LeftHandSide is not VariableNode lv) continue;
                if (lhsCount.GetValueOrDefault(lv.Name) > 1) continue;
                if (odeVars.Contains(lv.Name) && !_variableStore.IsSolvedSet(lv.Name)) continue;

                var rhsVars = CollectVars(eq.RightHandSide);
                if (rhsVars.Contains(lv.Name)) continue;
                if (rhsVars.Any(v => odeVars.Contains(v) && !_variableStore.IsSolvedSet(v))) continue;

                // All RHS variables must already be known (explicitly or solved)
                if (rhsVars.All(v => _variableStore.IsExplicitlySet(v) || _variableStore.IsSolvedSet(v)))
                {
                    try
                    {
                        _evaluator.ResetEvaluationDependencyFlag();
                        double val = _evaluator.Evaluate(eq.RightHandSide);
                        if (!_evaluator.DidEvaluationUseNonExplicitVariable())
                        {
                            if (!double.IsFinite(val))
                                throw new InvalidOperationException($"Expression evaluated to non-finite value ({val}).");
                            if (_variableStore.IsSolvedSet(lv.Name))
                                _variableStore.SetSolvedVariable(lv.Name, val);
                            else
                                _variableStore.SetVariable(lv.Name, val);
                            equations.RemoveAt(i);
                            progress = true;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _executionErrors.Add($"Line {eq.Line} ({CallTrace.Readable(eq.ToString())}): {CallTrace.Describe(ex)}");
                        equations.RemoveAt(i);
                    }
                }
            }
        }
    }

    private void ExecuteCoupledOdeIntegration()
    {
        // Build IntegralStateSpecs
        var stateSpecs = new List<IntegralStateSpec>();
        var indVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var depVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (depVar, call, initOffset, line) in _integralSpecs)
        {
            if (call.Arguments.Count < 2)
            {
                _executionErrors.Add($"Line {line}: Integral() requires at least 2 arguments (integrand, var [, lower, upper [, step]]).");
                return;
            }
            if (call.Arguments.Count < 4)
            {
                _executionErrors.Add($"Line {line}: Integral({call.Arguments[0]}, {call.Arguments[1]}) without limits integrates over a Parametric Table that has {call.Arguments[1]} as input. Solve the table, or give lower and upper limits.");
                return;
            }
            var integrand = call.Arguments[0];
            string indVar = call.Arguments[1] is VariableNode vn ? vn.Name
                : throw new InvalidOperationException($"Line {line}: 2nd argument to Integral() must be an integration variable name.");
            double lower = _evaluator.Evaluate(call.Arguments[2]);
            double upper = _evaluator.Evaluate(call.Arguments[3]);
            double step = 0.0;
            if (call.Arguments.Count >= 5)
            {
                try
                {
                    step = _evaluator.Evaluate(call.Arguments[4]);
                }
                catch (Exception caught) when (caught is not OperationCanceledException)
                {
                    // Variable step expression referencing indVar (e.g. Beer.EES: Step = 0.001*(2*Time+1))
                    _variableStore.SetVariable(indVar, lower);
                    RunDirectEvaluationPass(_algebraicEquations);
                    try { step = _evaluator.Evaluate(call.Arguments[4]); } catch (Exception inner) when (inner is not OperationCanceledException) { step = 0.0; }
                }
                if (!double.IsFinite(step) || step <= 0.0)
                {
                    // Evaluate initial step at indVar = lower if step variable depends on indVar
                    if (call.Arguments[4] is VariableNode sv && !_variableStore.IsExplicitlySet(sv.Name))
                    {
                        var stepEq = _algebraicEquations.FirstOrDefault(e => e.LeftHandSide is VariableNode lv && string.Equals(lv.Name, sv.Name, StringComparison.OrdinalIgnoreCase));
                        if (stepEq != null)
                        {
                            _variableStore.SetVariable(indVar, lower);
                            try { step = _evaluator.Evaluate(stepEq.RightHandSide); } catch (Exception caught) when (caught is not OperationCanceledException) { step = 0.0; }
                        }
                    }
                }
            }
            if (!double.IsFinite(step) || step < 0.0) step = 0.0;

            indVars.Add(indVar);
            depVars.Add(depVar);
            stateSpecs.Add(new IntegralStateSpec(depVar, integrand, indVar, lower, upper, step, initOffset));
        }

        // Expand any array range columns in $IntegralTable (e.g., `T[1..N]` or `u[1..10,1..5]`)
        var expandedCols = ExpandIntegralTableColumns(_integralTableColumns);

        // Partition _algebraicEquations: any equation referencing t, a state var, or transitively used by an integrand is an ODE helper!
        var needed = new HashSet<string>(depVars, StringComparer.OrdinalIgnoreCase);
        needed.UnionWith(indVars);
        foreach (var st in stateSpecs) needed.UnionWith(CollectVars(st.Integrand));
        foreach (var col in expandedCols) needed.Add(col);

        bool grew = true;
        var helperIdx = new HashSet<int>();
        while (grew)
        {
            grew = false;
            for (int i = 0; i < _algebraicEquations.Count; i++)
            {
                if (helperIdx.Contains(i)) continue;
                var eq = _algebraicEquations[i];
                var eqVars = CopyVars(eq.LeftHandSide);
                eqVars.UnionWith(CollectVars(eq.RightHandSide));
                // Include equation if its LHS variable is needed, OR it is an implicit DAE equation (non-VariableNode LHS)
                // referencing any needed ODE variable (e.g. gas spring.EES: P*V/T = P_o*V_o/T_o, -R*ln(V/V_o) = c_v*ln(T/T_o)),
                // OR it mentions the independent var, a state var, or an integrand variable!
                bool touches = (eq.LeftHandSide is VariableNode lv && needed.Contains(lv.Name))
                            || (eq.LeftHandSide is not VariableNode && eqVars.Any(v => needed.Contains(v)))
                            || eqVars.Any(v => indVars.Contains(v) || depVars.Contains(v))
                            || eqVars.Any(v => stateSpecs.Any(s => CollectVars(s.Integrand).Contains(v)));
                if (touches)
                {
                    helperIdx.Add(i);
                    foreach (var v in eqVars)
                        if (!_variableStore.IsExplicitlySet(v) && needed.Add(v))
                            grew = true;
                }
            }
        }

        // Variables settled before the integration do not vary along it; neither do the equations between them.
        var constants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Settled(string v) => !indVars.Contains(v) && !depVars.Contains(v) && (_variableStore.IsExplicitlySet(v) || constants.Contains(v) || IsStringVarName(v));
        for (bool more = true; more;)
        {
            more = false;
            foreach (var eq in _algebraicEquations)
            {
                var open = CollectVars(eq.LeftHandSide).Concat(CollectVars(eq.RightHandSide)).Where(v => !Settled(v)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
                if (open.Count == 1 && !indVars.Contains(open[0]) && !depVars.Contains(open[0]) && _variableStore.IsSolvedSet(open[0]))
                    more |= constants.Add(open[0]);
            }
        }
        helperIdx.RemoveWhere(i => CollectVars(_algebraicEquations[i].LeftHandSide).Concat(CollectVars(_algebraicEquations[i].RightHandSide)).All(Settled));

        var helperEqs = new List<EquationNode>();
        for (int i = _algebraicEquations.Count - 1; i >= 0; i--)
        {
            if (helperIdx.Contains(i))
            {
                helperEqs.Insert(0, _algebraicEquations[i]);
                _algebraicEquations.RemoveAt(i);
            }
        }
        _odeHelperEquations.AddRange(helperEqs);

        var odeSolver = new CoupledOdeSolver(_variableStore, _evaluator, _solverSettings, stateSpecs, helperEqs, CollectVars, constants)
        {
            VaryStepSize = _varyStepSize,
            MinSteps = _minSteps,
            MaxSteps = _maxSteps,
            ReduceThreshold = _reduceThreshold,
            IncreaseThreshold = _increaseThreshold
        };

        var tracked = new HashSet<string>(expandedCols, StringComparer.OrdinalIgnoreCase);
        foreach (var st in stateSpecs) tracked.Add(st.DependentVar);
        foreach (var eq in helperEqs)
            if (eq.LeftHandSide is VariableNode lv) tracked.Add(lv.Name);

        try { odeSolver.Solve(tracked.ToList()); }
        catch (InvalidOperationException ex) when (odeSolver.AlgebraicFailure != null)
        {
            throw new InvalidOperationException($"{ex.Message.TrimEnd('.')}; {odeSolver.AlgebraicFailure}.", ex);
        }
        if (stateSpecs.Any(st => !double.IsFinite(_variableStore.GetVariable(st.DependentVar))))
            throw new InvalidOperationException($"The integration over {stateSpecs[0].IndependentVar} broke down{(odeSolver.AlgebraicFailure is { } why ? $"; {why}" : "")}.");

        string mainIndVar = string.IsNullOrEmpty(_integralTableIndVar) ? stateSpecs[0].IndependentVar : _integralTableIndVar;
        double outStep = _integralTableOutputStep;
        if (outStep <= 0 && !string.IsNullOrEmpty(_integralTableOutputStepVar) && _variableStore.TryGetVariable(_integralTableOutputStepVar, out double varStep))
            outStep = varStep;
        _integralTable = odeSolver.BuildIntegralTable(mainIndVar, outStep, expandedCols);
    }

    private static readonly Regex ElementRange = new(@"^([A-Za-z][A-Za-z0-9_]*)\[([^\]]+)\]$", RegexOptions.Compiled);

    private List<string> ExpandIntegralTableColumns(List<string> rawCols)
    {
        var expanded = new List<string>();
        foreach (var col in rawCols)
        {
            var m = ElementRange.Match(col);
            if (!m.Success || !m.Groups[2].Value.Contains(".."))
            {
                expanded.Add(col);
                continue;
            }
            string baseName = m.Groups[1].Value;
            var dimSpecs = m.Groups[2].Value.Split(',');
            var dimRanges = new List<List<int>>();
            bool ok = true;
            foreach (var ds in dimSpecs)
            {
                var trimmed = ds.Trim();
                if (trimmed.Contains(".."))
                {
                    var ab = trimmed.Split("..", 2);
                    if (TryResolveIntToken(ab[0].Trim(), out int s) && TryResolveIntToken(ab[1].Trim(), out int e) && e >= s && e - s <= 2000)
                        dimRanges.Add(Enumerable.Range(s, e - s + 1).ToList());
                    else { ok = false; break; }
                }
                else if (TryResolveIntToken(trimmed, out int single))
                {
                    dimRanges.Add(new List<int> { single });
                }
                else { ok = false; break; }
            }

            if (!ok) { expanded.Add(col); continue; }

            if (dimRanges.Count == 1)
            {
                foreach (int i in dimRanges[0]) expanded.Add($"{baseName}[{i}]");
            }
            else if (dimRanges.Count == 2)
            {
                foreach (int i in dimRanges[0])
                    foreach (int j in dimRanges[1])
                        expanded.Add($"{baseName}[{i},{j}]");
            }
            else
            {
                expanded.Add(col);
            }
        }
        return expanded;
    }

    private bool TryResolveIntToken(string token, out int value)
    {
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        if (_variableStore.TryGetVariable(token, out double d) && double.IsFinite(d))
        {
            value = (int)Math.Round(d);
            return true;
        }
        value = 0;
        return false;
    }

    private int _synthIntegralCounter;

    private static ExpressionNode MapCalls(ExpressionNode node, Func<FunctionCallNode, ExpressionNode?> map)
    {
        ExpressionNode Go(ExpressionNode n) => n switch
        {
            FunctionCallNode f => map(f) ?? f.WithArguments(f.Arguments.Select(Go).ToList()),
            BinaryOperationNode b => new BinaryOperationNode(Go(b.Left), b.Operator, Go(b.Right)) { Line = b.Line },
            UnaryOperationNode u => new UnaryOperationNode(u.Operator, Go(u.Operand)) { Line = u.Line },
            NamedArgNode na => new NamedArgNode(na.Name, Go(na.Value)) { Line = na.Line },
            _ => n
        };
        return Go(node);
    }

    private static bool IsIntegralCall(FunctionCallNode f) => string.Equals(f.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase);

    private ExpressionNode NameIntegrals(ExpressionNode node, int line) => MapCalls(node, f =>
    {
        if (!IsIntegralCall(f)) return null;
        string state = $"__int_state_{++_synthIntegralCounter}";
        _integralSpecs.Add((state, f, null, line));
        return new VariableNode(state) { Line = line };
    });

    /// <summary>One table-based Integral(f, x): its integrand and variable, and their values with the running integral after a run.</summary>
    public sealed record TableIntegral(ExpressionNode Integrand, ExpressionNode Variable, double F, double X, double Value);

    /// <summary>Table-based integrals after the previous run; empty for the first run.</summary>
    public IReadOnlyList<TableIntegral> PreviousTableIntegrals { get; set; } = Array.Empty<TableIntegral>();
    private readonly List<(ExpressionNode F, ExpressionNode X, ExpressionNode Value)> _tableIntegrals = new();

    /// <summary>
    /// Integral(f, x) without limits integrates over the rows of the Parametric Table (EES's table-based method):
    /// trapezoids from row to row, implicit in the current row, starting from zero in the first.
    /// </summary>
    private EquationNode ReplaceTableIntegrals(EquationNode eq)
    {
        if (!ContainsIntegral(eq.LeftHandSide) && !ContainsIntegral(eq.RightHandSide)) return eq;
        ExpressionNode Replace(ExpressionNode node) => MapCalls(node, f =>
        {
            if (!IsIntegralCall(f) || f.Arguments.Count != 2) return null;
            ExpressionNode value = new NumberNode(0.0);
            if (_tableIntegrals.Count < PreviousTableIntegrals.Count)
            {
                var prev = PreviousTableIntegrals[_tableIntegrals.Count];
                var mean = new BinaryOperationNode(new NumberNode(0.5), BinaryOperator.Multiply, new BinaryOperationNode(f.Arguments[0], BinaryOperator.Add, new NumberNode(prev.F)));
                var dx = new BinaryOperationNode(f.Arguments[1], BinaryOperator.Subtract, new NumberNode(prev.X));
                value = new BinaryOperationNode(new NumberNode(prev.Value), BinaryOperator.Add, new BinaryOperationNode(mean, BinaryOperator.Multiply, dx));
            }
            _tableIntegrals.Add((f.Arguments[0], f.Arguments[1], value));
            return value;
        });
        return new EquationNode(Replace(eq.LeftHandSide), Replace(eq.RightHandSide)) { Line = eq.Line };
    }

    public IReadOnlyList<TableIntegral> CompletedTableIntegrals()
        => _tableIntegrals.Select(t => new TableIntegral(t.F, t.X, _evaluator.Evaluate(t.F), _evaluator.Evaluate(t.X), _evaluator.Evaluate(t.Value))).ToList();

    /// <summary>An Integral() inside the integrand of another one, with the equations that vary along its own variable.</summary>
    private sealed record InnerIntegral(ExpressionNode Integrand, string Variable, List<EquationNode> Helpers);

    private readonly List<InnerIntegral> _innerIntegrals = new();
    internal const string InnerIntegralFunction = "__INNER_INTEGRAL";

    /// <summary>Replaces integrals inside the integrand of <paramref name="outer"/> by calls that are evaluated anew at each point of the outer one.</summary>
    private FunctionCallNode NestInnerIntegrals(FunctionCallNode outer)
    {
        if (outer.Arguments.Count == 0 || !ContainsIntegral(outer.Arguments[0])) return outer;
        var integrand = MapCalls(outer.Arguments[0], f =>
        {
            if (!IsIntegralCall(f)) return null;
            if (f.Arguments.Count < 4 || f.Arguments[1] is not VariableNode v)
                throw new InvalidOperationException($"Line {outer.Line}: an Integral() inside another one needs its variable and both limits.");
            var inner = NestInnerIntegrals(f);
            _innerIntegrals.Add(new InnerIntegral(inner.Arguments[0], v.Name, new List<EquationNode>()));
            var args = new List<ExpressionNode> { new NumberNode(_innerIntegrals.Count - 1) };
            args.AddRange(inner.Arguments.Skip(2));
            return new FunctionCallNode(InnerIntegralFunction, args) { Line = f.Line };
        });
        return new FunctionCallNode(outer.FunctionName, outer.Arguments.Skip(1).Prepend(integrand).ToList()) { Line = outer.Line };
    }

    /// <summary>
    /// An integral whose limits, start value or result are not known beforehand (find a with L = Integral(x^2, x, 0, a)) becomes a
    /// function in the algebraic system, which then finds the unknowns. This works for plain quadratures; where the integrand depends
    /// on the integral itself, the unknowns are reported instead of guessed.
    /// </summary>
    private void MakeOpenIntegralsAlgebraic()
    {
        var states = new HashSet<string>(_integralSpecs.Select(s => s.DepVar), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _integralSpecs.Count; i++)
        {
            var (depVar, call, offset, line) = _integralSpecs[i];
            if (call.Arguments.Count < 4 || call.Arguments[1] is not VariableNode variable) continue;
            var open = CopyVars(call.Arguments[2]);
            open.UnionWith(CollectVars(call.Arguments[3]));
            if (offset != null) open.UnionWith(CollectVars(offset));
            open.RemoveWhere(v => IsKnown(v) || IsStringVarName(v));
            bool resultKnown = _variableStore.IsUserExplicitlySet(depVar);
            if (open.Count == 0 && !resultKnown) continue;

            var reached = CopyVars(call.Arguments[0]);
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var eq in _algebraicEquations)
                    if (eq.LeftHandSide is VariableNode lv && reached.Contains(lv.Name))
                        foreach (var v in CollectVars(eq.RightHandSide)) grew |= reached.Add(v);
            }
            if (reached.Overlaps(states))
                throw new InvalidOperationException(open.Count > 0
                    ? $"Line {line}: the integral over {variable.Name} needs {string.Join(", ", open)}, which cannot be determined before the integration."
                    : $"Line {line}: {depVar} is fixed by another equation and also by the integral over {variable.Name}.");

            _innerIntegrals.Add(new InnerIntegral(call.Arguments[0], variable.Name, new List<EquationNode>()));
            AssignInnerHelpers(_innerIntegrals[^1]);
            var args = new List<ExpressionNode> { new NumberNode(_innerIntegrals.Count - 1) };
            args.AddRange(call.Arguments.Skip(2));
            ExpressionNode value = new FunctionCallNode(InnerIntegralFunction, args) { Line = line };
            if (offset != null) value = new BinaryOperationNode(offset, BinaryOperator.Add, value) { Line = line };
            var equation = new EquationNode(new VariableNode(depVar) { Line = line }, value) { Line = line };
            _algebraicEquations.Add(equation);
            _allExpandedEquations.Add(equation);
            _integralSpecs.RemoveAt(i--);
        }
    }

    /// <summary>
    /// Drops terms of a sum that cancel exactly, as in L = Loop# + Re - Re. Models use this to force the order of evaluation; here it
    /// would make every constant that depends on L vary along the integration.
    /// </summary>
    private static ExpressionNode CancelTerms(ExpressionNode sum)
    {
        var terms = new List<(ExpressionNode Node, bool Positive)>();
        void Split(ExpressionNode node, bool positive)
        {
            if (node is BinaryOperationNode { Operator: BinaryOperator.Add or BinaryOperator.Subtract } b)
            {
                Split(b.Left, positive);
                Split(b.Right, b.Operator == BinaryOperator.Add ? positive : !positive);
            }
            else terms.Add((node, positive));
        }
        Split(sum, true);
        if (terms.Count < 2 || terms.All(t => t.Positive)) return sum;
        int before = terms.Count;
        for (int i = 0; i < terms.Count; i++)
        {
            if (terms[i].Node is NumberNode) continue;
            string text = terms[i].Node.ToString()!;
            int j = terms.FindIndex(i + 1, t => t.Positive != terms[i].Positive && t.Node.ToString() == text);
            if (j < 0) continue;
            terms.RemoveAt(j);
            terms.RemoveAt(i--);
        }
        if (terms.Count == before) return sum;
        if (terms.Count == 0) return new NumberNode(0);
        ExpressionNode result = terms[0].Positive ? terms[0].Node : new UnaryOperationNode(UnaryOperator.Minus, terms[0].Node);
        foreach (var (node, positive) in terms.Skip(1))
            result = new BinaryOperationNode(result, positive ? BinaryOperator.Add : BinaryOperator.Subtract, node) { Line = sum.Line };
        return result;
    }

    /// <summary>Gives each inner integral the equations that depend on its variable; the outer system does not contain them.</summary>
    private void AssignInnerHelpers(InnerIntegral inner)
    {
        var varying = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { inner.Variable };
        for (bool grew = true; grew;)
        {
            grew = false;
            for (int i = 0; i < _algebraicEquations.Count; i++)
            {
                var eq = _algebraicEquations[i];
                if (!CollectVars(eq.LeftHandSide).Concat(CollectVars(eq.RightHandSide)).Any(varying.Contains)) continue;
                if (eq.LeftHandSide is not VariableNode defined || CollectVars(eq.RightHandSide).Contains(defined.Name))
                    throw new InvalidOperationException($"Line {eq.Line}: equations that depend on {inner.Variable}, the variable of an inner Integral(), must define their variable explicitly.");
                inner.Helpers.Add(eq);
                varying.Add(defined.Name);
                _algebraicEquations.RemoveAt(i--);
                grew = true;
            }
        }
        // Order them so that each one follows those it uses.
        var ordered = new List<EquationNode>();
        var open = new HashSet<string>(inner.Helpers.Select(h => ((VariableNode)h.LeftHandSide).Name), StringComparer.OrdinalIgnoreCase);
        while (inner.Helpers.Count > 0)
        {
            int k = inner.Helpers.FindIndex(h => !CollectVars(h.RightHandSide).Any(open.Contains));
            if (k < 0) throw new InvalidOperationException($"The equations inside the integral over {inner.Variable} depend on each other in a circle.");
            open.Remove(((VariableNode)inner.Helpers[k].LeftHandSide).Name);
            ordered.Add(inner.Helpers[k]);
            inner.Helpers.RemoveAt(k);
        }
        inner.Helpers.AddRange(ordered);
    }

    /// <summary>Gauss-Legendre quadrature with five points per panel; a step given in the model sets the panel width.</summary>
    internal double EvaluateInnerIntegral(IReadOnlyList<double> args)
    {
        var inner = _innerIntegrals[(int)args[0]];
        double lower = args[1], upper = args[2], step = args.Count > 3 ? Math.Abs(args[3]) : 0;
        int panels = step > 0 ? (int)Math.Clamp(Math.Ceiling(Math.Abs(upper - lower) / step - 1e-9), 1, 2000) : 20;
        double At(double x)
        {
            _variableStore.SetSolvedVariable(inner.Variable, x);
            foreach (var h in inner.Helpers) _variableStore.SetSolvedVariable(((VariableNode)h.LeftHandSide).Name, _evaluator.Evaluate(h.RightHandSide));
            return _evaluator.Evaluate(inner.Integrand);
        }
        double width = (upper - lower) / panels, sum = 0;
        for (int p = 0; p < panels; p++)
            for (int g = 0; g < 5; g++)
                sum += GaussWeights[g] * At(lower + width * (p + 0.5 + 0.5 * GaussNodes[g]));
        At(upper);      // the variables keep their values at the upper limit, as after any integral
        return 0.5 * width * sum;
    }

    private static readonly double[] GaussNodes = { -0.9061798459386640, -0.5384693101056831, 0, 0.5384693101056831, 0.9061798459386640 };
    private static readonly double[] GaussWeights = { 0.2369268850561891, 0.4786286704993665, 0.5688888888888889, 0.4786286704993665, 0.2369268850561891 };

    private bool TryExtractIntegralSpec(
        EquationNode eq,
        out (string DepVar, FunctionCallNode IntegralCall, ExpressionNode? InitOffset, int Line) spec,
        out EquationNode? synthHelperEq)
    {
        spec = default;
        synthHelperEq = null;

        if (eq.LeftHandSide is VariableNode lv)
        {
            // Form 1: y = Integral(...)
            if (eq.RightHandSide is FunctionCallNode fc && string.Equals(fc.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase))
            {
                spec = (lv.Name, fc, null, eq.Line);
                return true;
            }

            // Form 2 (canonical EES Appendix G Eq. G-23): y = y_ini + Integral(...)  OR  y = Integral(...) + y_ini
            if (eq.RightHandSide is BinaryOperationNode bin && bin.Operator == BinaryOperator.Add)
            {
                if (bin.Right is FunctionCallNode fcR && string.Equals(fcR.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase))
                {
                    spec = (lv.Name, fcR, bin.Left, eq.Line);
                    return true;
                }
                if (bin.Left is FunctionCallNode fcL && string.Equals(fcL.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase))
                {
                    spec = (lv.Name, fcL, bin.Right, eq.Line);
                    return true;
                }
            }
            return false;
        }

        // Form 3 (general EES implicit integral balance, e.g. spring.EES: n*c_v*(T-T_1) = integral(-P*A*vel+k_fric*vel^2, time, 0, time_final))
        if (eq.RightHandSide is FunctionCallNode fcGen && string.Equals(fcGen.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase))
        {
            string synthVar = $"__int_state_{++_synthIntegralCounter}";
            spec = (synthVar, fcGen, null, eq.Line);
            synthHelperEq = new EquationNode(eq.LeftHandSide, new VariableNode(synthVar) { Line = eq.Line }) { Line = eq.Line };
            return true;
        }
        return false;
    }

    private static bool ContainsIntegral(ExpressionNode expr) => ContainsCall(expr, "INTEGRAL");

    private static bool ContainsCall(ExpressionNode expr, params string[] names) => expr switch
    {
        FunctionCallNode fn => names.Contains(fn.FunctionName, StringComparer.OrdinalIgnoreCase) || fn.Arguments.Any(a => ContainsCall(a, names)),
        BinaryOperationNode b => ContainsCall(b.Left, names) || ContainsCall(b.Right, names),
        UnaryOperationNode u => ContainsCall(u.Operand, names),
        NamedArgNode na => ContainsCall(na.Value, names),
        _ => false
    };

    private static IEnumerable<string> CallsIn(ExpressionNode expr) => expr switch
    {
        FunctionCallNode fn => fn.Arguments.SelectMany(CallsIn).Prepend(fn.FunctionName),
        BinaryOperationNode b => CallsIn(b.Left).Concat(CallsIn(b.Right)),
        UnaryOperationNode u => CallsIn(u.Operand),
        NamedArgNode na => CallsIn(na.Value),
        _ => Enumerable.Empty<string>()
    };

    private void ProcessDirectives()
    {
        foreach (var dir in _directives)
        {
            string text = dir.Text.Trim();
            if (text.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))
            {
                _functionRegistry.UnitSystem.ApplyDirective(text);
                _variableStore.UnitSystem = _functionRegistry.UnitSystem;
            }
            else if (text.StartsWith("$IntegralAutoStep", StringComparison.OrdinalIgnoreCase))
            {
                ParseIntegralAutoStep(text);
            }
            else if (text.StartsWith("$IntegralTable", StringComparison.OrdinalIgnoreCase))
            {
                ParseIntegralTable(text);
            }
            else if (text.StartsWith("$VarInfo", StringComparison.OrdinalIgnoreCase))
            {
                ApplyVarInfo(dir);
            }
            else if (text.StartsWith("$Constant", StringComparison.OrdinalIgnoreCase))
            {
                ParseConstantDirective(text);
            }
            else if (text.StartsWith("$Reference", StringComparison.OrdinalIgnoreCase))
            {
                var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length >= 3)
                    _functionRegistry.UnitSystem.ReferenceStates[Properties.ThermophysicalProperties.KeyOf(words[1])] = words[2];
            }
        }
    }

    private void ParseIntegralAutoStep(string text)
    {
        var varyM = Regex.Match(text, @"Vary\s*=\s*(\d+)", RegexOptions.IgnoreCase);
        if (varyM.Success) _varyStepSize = int.Parse(varyM.Groups[1].Value) != 0;
        var minM = Regex.Match(text, @"Min\s*=\s*(\d+)", RegexOptions.IgnoreCase);
        if (minM.Success) _minSteps = int.Parse(minM.Groups[1].Value);
        var maxM = Regex.Match(text, @"Max\s*=\s*(\d+)", RegexOptions.IgnoreCase);
        if (maxM.Success) _maxSteps = int.Parse(maxM.Groups[1].Value);
        var redM = Regex.Match(text, @"Reduce\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        if (redM.Success) _reduceThreshold = double.Parse(redM.Groups[1].Value, CultureInfo.InvariantCulture);
        var incM = Regex.Match(text, @"Increase\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        if (incM.Success) _increaseThreshold = double.Parse(incM.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private void ParseIntegralTable(string text)
    {
        string rest = text["$IntegralTable".Length..].Trim();
        _integralTableColumns.Clear();
        _integralTableOutputStep = 0.0;
        _integralTableOutputStepVar = null;

        // Split only on commas/semicolons/whitespace OUTSIDE [...] so `T[1..Nx, 1..Ny]` stays intact!
        var parts = SplitOutsideBrackets(rest);
        if (parts.Length == 0) return;

        string first = parts[0];
        if (first.Contains(':'))
        {
            var kv = first.Split(':', 2);
            _integralTableIndVar = kv[0].Trim();
            string stepToken = kv[1].Trim();
            if (double.TryParse(stepToken, NumberStyles.Any, CultureInfo.InvariantCulture, out double step))
                _integralTableOutputStep = step;
            else if (!string.IsNullOrEmpty(stepToken))
                _integralTableOutputStepVar = stepToken;
        }
        else
        {
            _integralTableIndVar = first;
            if (_integralTableIndVar.EndsWith(':'))
            {
                _integralTableIndVar = _integralTableIndVar.TrimEnd(':');
                if (parts.Length > 1)
                {
                    if (double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double step))
                        _integralTableOutputStep = step;
                    else
                        _integralTableOutputStepVar = parts[1].Trim();
                    parts = parts.Skip(1).ToArray();
                }
            }
        }

        _integralTableColumns.Add(_integralTableIndVar);
        foreach (var p in parts.Skip(1))
        {
            string clean = p.Trim().TrimEnd(',');
            if (!string.IsNullOrEmpty(clean) && !double.TryParse(clean, out _))
                _integralTableColumns.Add(clean);
        }
    }

    private static string[] SplitOutsideBrackets(string input)
    {
        var list = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '[') depth++;
            else if (c == ']') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && (c == ',' || c == ';' || c == ' ' || c == '\t'))
            {
                if (i > start) list.Add(input[start..i]);
                start = i + 1;
            }
        }
        if (start < input.Length) list.Add(input[start..]);
        return list.ToArray();
    }

    // Directives are re-applied on every run of a table, sweep or optimization, so each is parsed once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DirectiveNode, VariableDirective[]> ParsedVarInfo = new();

    private void ApplyVarInfo(DirectiveNode directive)
    {
        foreach (var info in ParsedVarInfo.GetValue(directive, d => VariableDirective.Parse(d.Text) is { } parsed ? new[] { parsed } : Array.Empty<VariableDirective>()))
        {
            _varInfo.Add(info);
            try
            {
                foreach (string name in info.IsWholeArray ? Enumerable.Empty<string>() : info.Targets())
                {
                    info.ApplyTo(_solverSettings, name);
                    if (!info.UnitsAreText) _variableStore.SetUnit(name, info.Units);
                }
            }
            catch (FormatException wrong) { _executionErrors.Add($"Line {directive.Line}: {wrong.Message}"); }
        }
    }

    private readonly List<VariableDirective> _varInfo = new();

    /// <summary>
    /// Directives about all elements of an array or with the units in a text variable need the equations. Then all are applied again
    /// in their order, for the last one that names a variable counts.
    /// </summary>
    private void ApplyLaterVarInfo()
    {
        if (!_varInfo.Any(i => i.IsWholeArray || i.UnitsAreText)) return;
        var told = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var elements = _varInfo.Any(i => i.IsWholeArray) ? NamedVariables.Concat(_variableStore.GetAllVariableNames()).Where(n => n.EndsWith(']')).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : new();
        foreach (var info in _varInfo)
        {
            string? units = !info.UnitsAreText ? info.Units : _variableStore.HasStringVariable(info.Units!) ? _variableStore.GetStringVariable(info.Units!) : null;
            foreach (string name in info.IsWholeArray ? elements.Where(info.Names) : info.Targets())
            {
                try { info.ApplyTo(_solverSettings, name); }
                catch (FormatException wrong) { if (!_executionErrors.Any(e => e.EndsWith(wrong.Message, StringComparison.Ordinal))) _executionErrors.Add(wrong.Message); return; }
                // Units in an equation count more than those for a whole array.
                if (string.IsNullOrEmpty(units) || (info.IsWholeArray || info.UnitsAreText) && _variableStore.HasUnit(name) && !told.Contains(name)) continue;
                _variableStore.SetUnit(name, units);
                told.Add(name);
            }
        }
    }

    /// <summary>$Constant Name# = ValueSI [UnitsSI] ValueEng [UnitsEng], or $Constant Name#$ = 'text'. A value may be a simple expression with other constants.</summary>
    private void ParseConstantDirective(string text)
    {
        var m = Regex.Match(text, @"^\$Constant\s+([A-Za-z][A-Za-z0-9_\\]*#?\$?)\s*=\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) { Wrong(); return; }
        string name = m.Groups[1].Value, rest = m.Groups[2].Value.Trim();
        if (name.EndsWith('$'))
        {
            if (Regex.Match(rest, "^'((?:[^']|'')*)'") is { Success: true } given) _variableStore.Constants[name] = new ConstantInfo(name, "", double.NaN, "", double.NaN, "", given.Groups[1].Value.Replace("''", "'"));
            else Wrong();
            return;
        }
        rest = Regex.Replace(rest, @"\s*(?://.*|;\s*)$", "", RegexOptions.Singleline);
        const string part = @"([^\s\[\{""]+)\s*(?:\[([^\]]*)\])?";
        var v = Regex.Match(rest, $@"^{part}\s*(?:{part})?");
        if (!v.Success || SimpleValue(v.Groups[1].Value) is not { } si) { Wrong(); return; }
        string unit = v.Groups[2].Value.Trim();
        // Words after the value are a remark, not a value for English units.
        if (!v.Groups[3].Success || SimpleValue(v.Groups[3].Value) is not { } english) { _variableStore.Constants[name] = new ConstantInfo(name, "", si, unit, si, unit); return; }
        _variableStore.Constants[name] = new ConstantInfo(name, "", si, unit, english, v.Groups[4].Value.Trim());

        void Wrong() => _executionErrors.Add($"'{text.Trim()}' needs a name and a value, as in $Constant k#=1.2 [W/m-K] or $Constant fluid#$='Water'.");
    }

    /// <summary>Numbers and constants with + - * / between them, without spaces; null when it is anything else.</summary>
    private double? SimpleValue(string text)
    {
        var parts = Regex.Match(text, @"^(?<sign>[-+]?)(?:(?<v>(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?|[A-Za-z][A-Za-z0-9_\\]*#?)(?<op>[-+*/](?=.)|$))+$");
        if (!parts.Success) return null;
        double sum = 0, term = 0;
        string before = parts.Groups["sign"].Value == "-" ? "-" : "+";
        for (int i = 0; i < parts.Groups["v"].Captures.Count; i++)
        {
            string word = parts.Groups["v"].Captures[i].Value;
            if (!double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && !(IsConstant(word) && _variableStore.TryGetVariable(word, out value))) return null;
            switch (before)
            {
                case "*": term *= value; break;
                case "/": term /= value; break;
                default: sum += term; term = before == "-" ? -value : value; break;
            }
            before = parts.Groups["op"].Captures[i].Value;
        }
        return double.IsFinite(sum + term) ? sum + term : null;
        bool IsConstant(string name) => _variableStore.Constants.ContainsKey(name) || VariableStore.IsBuiltInConstant(name);
    }

    private void ProcessPlotCommands()
    {
        if (_plotCommands.Count == 0 || _integralTable.Count == 0) return;

        foreach (var cmd in _plotCommands)
        {
            try
            {
                _plottingService.CreatePlot(cmd.CommandText, _integralTable);
            }
            catch (Exception caught) when (caught is not OperationCanceledException)
            {
                // Non-fatal: plot directives never fail numeric solving
            }
        }
    }

    private static bool IsStringVarName(string name)
        => name.EndsWith('$') || name.Contains("$[");

    private double[] ReadArrayRangeValues(ExpressionNode arg)
    {
        if (arg is ArrayRangeNode r)
        {
            return r.ElementNames(_evaluator.Evaluate).Select(_variableStore.GetVariable).ToArray();
        }
        return new[] { _evaluator.Evaluate(arg) };
    }

    private void WriteArrayOrScalarOutput(ExpressionNode target, double[] values)
    {
        if (target is ArrayRangeNode r)
        {
            int s = (int)Math.Round(_evaluator.Evaluate(r.Start));
            var pref = r.PrefixIndices.Select(p => (int)Math.Round(_evaluator.Evaluate(p))).ToList();
            var suff = r.SuffixIndices.Select(sf => (int)Math.Round(_evaluator.Evaluate(sf))).ToList();
            for (int k = 0; k < values.Length; k++)
                _variableStore.SetVariable(r.FormatElementName(pref, s + k, suff), values[k]);
        }
        else if (target is VariableNode v && values.Length > 0)
        {
            _variableStore.SetVariable(v.Name, values[0]);
        }
    }

    private readonly Dictionary<ExpressionNode, HashSet<string>> _varsIn = new(ReferenceEqualityComparer.Instance);

    /// <summary>The numeric variables in an expression. The set is shared: copy it before changing it.</summary>
    private IReadOnlySet<string> CollectVars(ExpressionNode node)
    {
        if (_varsIn.TryGetValue(node, out var known) || _sharedVariables != null && _sharedVariables.TryGetValue(node, out known)) return known;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _collectedRange = false;
        CollectVarsInto(node, set);
        // The elements of a range can only be listed once its limits are known.
        if (!_collectedRange) _varsIn[node] = set;
        return set;
    }

    private bool _collectedRange;

    /// <summary>For each routine, the variables of the main program that reach it through $Common: a call has to wait for them.</summary>
    private readonly Dictionary<string, IReadOnlyCollection<string>> _common = new(StringComparer.OrdinalIgnoreCase);

    private void FindCommon(List<StatementNode>? statements)
    {
        if (statements != null && _common.Count == 0) return;
        _common.Clear();
        _varsIn.Clear();
        var routines = _evaluator.UserFunctions.Keys.Concat(_evaluator.UserProcedures.Keys).Select(n => (Name: n, Common: _evaluator.CommonOf(n))).Where(r => r.Common.Count > 0).ToList();
        if (statements == null)
        {
            // The loops are not expanded yet: all names may exist.
            foreach (var (name, common) in routines) _common[name] = common.Where(n => !n.EndsWith('$')).ToList();
            return;
        }
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in statements)
            foreach (var part in s switch { EquationNode e => new[] { e.LeftHandSide, e.RightHandSide }, CallStatementNode c => c.Inputs.Concat(c.Outputs), _ => Enumerable.Empty<ExpressionNode>() }) CollectVarsInto(part, known);
        // $Common can name a variable that the main program does not have.
        foreach (var (name, common) in routines)
            if (common.Where(known.Contains).ToList() is { Count: > 0 } used) _common[name] = used;
    }

    private HashSet<string> CopyVars(ExpressionNode node) => new(CollectVars(node), StringComparer.OrdinalIgnoreCase);

    private void CollectVarsInto(AstNode node, HashSet<string> set)
    {
        switch (node)
        {
            case VariableNode v:
                if (!IsStringVarName(v.Name) && !VariableStore.IsBuiltInConstant(v.Name))
                    set.Add(v.Name);
                break;
            case ArrayAccessNode a:
                foreach (var idx in a.Indices) CollectVarsInto(idx, set);
                break;
            case IndexRangeNode i:
                CollectVarsInto(i.Start, set);
                CollectVarsInto(i.End, set);
                break;
            case ArrayRangeNode r:
                _collectedRange = true;
                CollectVarsInto(r.Start, set);
                CollectVarsInto(r.End, set);
                foreach (var p in r.PrefixIndices) CollectVarsInto(p, set);
                foreach (var sf in r.SuffixIndices) CollectVarsInto(sf, set);
                try
                {
                    if (r.PrefixIndices.Append(r.Start).Append(r.End).Concat(r.SuffixIndices).SelectMany(CollectVars).All(v => _variableStore.IsExplicitlySet(v)))
                    {
                        foreach (string name in r.ElementNames(_evaluator.Evaluate)) set.Add(name);
                    }
                }
                catch (Exception caught) when (caught is not OperationCanceledException) { }
                _collectedRange = true;
                break;
            case UnaryOperationNode u:
                CollectVarsInto(u.Operand, set);
                break;
            case BinaryOperationNode b:
                CollectVarsInto(b.Left, set);
                CollectVarsInto(b.Right, set);
                break;
            case NamedArgNode na:
                CollectVarsInto(na.Value, set);
                break;
            case FunctionCallNode fn:
                if (_common.Count > 0 && _common.TryGetValue(_evaluator.SyntheticProcCalls.TryGetValue(fn.FunctionName, out var one) ? one.Proc.Name : _evaluator.SyntheticArrayProcCalls.TryGetValue(fn.FunctionName, out var many) ? many.Proc.Name : fn.FunctionName, out var shared))
                    set.UnionWith(shared);
                string up = fn.FunctionName.ToUpperInvariant();
                if (up is "CONVERT" or "UNITSYSTEM" or "ISIDEALGAS") break;
                if (up == "INTEGRALVALUE" && fn.Arguments.Count == 2) { CollectVarsInto(fn.Arguments[0], set); break; }
                if (up == "INTERPOLATE2D")
                {
                    // Interpolate2D('Tbl', zCol, xCol, yCol, xCol=xVal, yCol=yVal): args 0..3 are table/column names
                    for (int i = 4; i < fn.Arguments.Count; i++) CollectVarsInto(fn.Arguments[i], set);
                    break;
                }
                if (up == "INTERPOLATE2DM")
                {
                    for (int i = 1; i < fn.Arguments.Count; i++) CollectVarsInto(fn.Arguments[i], set);
                    break;
                }
                if (up is "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "INTERPOLATE3" or "DIFFERENTIATE" or "DIFFERENTIATE1" or "DIFFERENTIATE2")
                {
                    foreach (var a in fn.Arguments)
                        if (a is NamedArgNode na) CollectVarsInto(na.Value, set);
                    break;
                }
                if (up == "CONVERTTEMP")
                {
                    if (fn.Arguments.Count >= 3) CollectVarsInto(fn.Arguments[2], set);
                    break;
                }
                if (ThermophysicalProperties.IsPropertyFunction(fn.FunctionName))
                {
                    // Skip argument 0 (fluid name), collect variables from named args
                    for (int i = 1; i < fn.Arguments.Count; i++) CollectVarsInto(fn.Arguments[i], set);
                    break;
                }
                if ((up == "SUM" || up == "PRODUCT") && fn.Arguments.Count == 3 && fn.Arguments[1] is NamedArgNode seriesStart)
                {
                    var inner = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    CollectVarsInto(fn.Arguments[0], inner);
                    inner.Remove(seriesStart.Name);
                    set.UnionWith(inner);
                    CollectVarsInto(seriesStart.Value, set);
                    CollectVarsInto(fn.Arguments[2], set);
                    break;
                }
                foreach (var a in fn.Arguments) CollectVarsInto(a, set);
                break;
        }
    }
}
