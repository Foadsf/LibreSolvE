// LibreSolvE.Core/Evaluation/StatementExecutor.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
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
public class StatementExecutor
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
    private readonly Dictionary<string, SubprogramDefNode> _subprograms = new(StringComparer.OrdinalIgnoreCase);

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
    public IReadOnlyList<PlotData> CreatedPlots => _createdPlots;
    public LookupTableStore LookupTables
    {
        get => _evaluator.LookupTables;
        set => _evaluator.LookupTables = value;
    }

    public StatementExecutor(VariableStore variableStore, FunctionRegistry functionRegistry, SolverSettings solverSettings)
    {
        _variableStore = variableStore ?? throw new ArgumentNullException(nameof(variableStore));
        _functionRegistry = functionRegistry ?? throw new ArgumentNullException(nameof(functionRegistry));
        _solverSettings = solverSettings ?? new SolverSettings();
        _evaluator = new ExpressionEvaluatorVisitor(_variableStore, _functionRegistry, this, false);
        _plottingService.PlotCreated += (_, pd) => _createdPlots.Add(pd);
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
        _integralSpecs.Clear();
        _integralTable.Clear();
        _createdPlots.Clear();
        _executionErrors.Clear();

        if (commentPlotCommands != null)
            foreach (var cmd in commentPlotCommands)
                _plotCommands.Add(new PlotCommandNode(cmd));

        // 1. Register user functions, procedures, and subprograms/modules
        foreach (var fn in fileNode.Functions) _evaluator.UserFunctions[fn.Name] = fn;
        foreach (var pr in fileNode.Procedures) _evaluator.UserProcedures[pr.Name] = pr;
        foreach (var sp in fileNode.Subprograms) _subprograms[sp.Name] = sp;

        // 2. Pre-process directives first so $UnitSystem / $Constant / $VarInfo / $IntegralAutoStep are active
        foreach (var stmt in fileNode.Statements)
        {
            if (stmt is DirectiveNode d) _directives.Add(d);
            else if (stmt is PlotCommandNode p) _plotCommands.Add(p);
        }
        ProcessDirectives();
        SeedBuiltInEesConstants(fileNode);

        // 3. Seed simple constant assignments BEFORE expanding DUPLICATE bounds (e.g., `M = 21; duplicate j = 1, M`)
        SeedConstantScalars(fileNode.Statements);

        // 4. Expand DUPLICATE loops & flatten array accesses into concrete equations
        var flatStatements = new List<StatementNode>();
        ExpandStatements(fileNode.Statements, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), flatStatements);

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

        // 6. Categorize flattened statements into string assigns, CALLs, Integral ODEs, and algebraic equations
        foreach (var stmt in flatStatements)
        {
            switch (stmt)
            {
                case CallStatementNode call:
                    _callStatements.Add(call);
                    break;

                case EquationNode eq:
                    // String variable assignment: A$ = 'hello' or P$ = Phase$(Water, T=T_2, P=P_2)
                    if (eq.LeftHandSide is VariableNode sv && sv.Name.EndsWith('$'))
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
                        catch
                        {
                            // May depend on solved numeric variables (e.g. Phase$(Water, T=T_2, P=P_2)); defer until post-solve
                            _deferredStringAssignments.Add(eq);
                        }
                        break;
                    }

                    _allExpandedEquations.Add(eq);

                    if (TryExtractIntegralSpec(eq, out var spec))
                    {
                        _integralSpecs.Add(spec);
                    }
                    else
                    {
                        _algebraicEquations.Add(eq);
                    }
                    break;
            }
        }

        // 7. Static bidirectional dimensional-homogeneity & scale check
        LastUnitReport = UnitChecker.Check(_allExpandedEquations, _variableStore.GetAllUnits(), _functionRegistry.UnitSystem);
        // Propagate inferred canonical units onto previously unannotated variables
        foreach (var kvp in LastUnitReport.InferredUnits)
        {
            if (string.IsNullOrWhiteSpace(_variableStore.GetUnit(kvp.Key)) && !string.IsNullOrWhiteSpace(kvp.Value))
                _variableStore.SetUnit(kvp.Key, kvp.Value);
        }

        // 8. Expand SUBPROGRAM / MODULE calls into equations, and evaluate direct PROCEDURE calls where inputs are known
        ExpandSubprogramAndProcedureCalls();

        // 9. Run explicit sequential pass for constant / direct equations (before ODEs & simultaneous solve)
        RunDirectEvaluationPass(_algebraicEquations);

        // 10. If ODE Integral() definitions exist, separate ODE helper equations from pure algebraic equations & integrate
        if (_integralSpecs.Count > 0)
        {
            ExecuteCoupledOdeIntegration();
            // Re-run direct evaluation pass for post-ODE derived quantities (e.g., theta_small_angle_deg)
            RunDirectEvaluationPass(_algebraicEquations);
        }

        // 11. Build plots from $IntegralTable (with expression evaluation support!)
        ProcessPlotCommands();
    }

    public bool SolveRemainingAlgebraicEquations()
    {
        if (HasErrors) return false;

        // Collect remaining unsolved equations & unknowns
        var unknowns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in _algebraicEquations)
        {
            foreach (var v in CollectVars(eq.LeftHandSide).Concat(CollectVars(eq.RightHandSide)))
            {
                if (!_variableStore.IsExplicitlySet(v) && !_variableStore.IsSolvedSet(v))
                    unknowns.Add(v);
            }
        }

        // Also re-check if any equations remain (for consistency verification)
        if (_algebraicEquations.Count == 0 && unknowns.Count == 0)
        {
            LastSolveReport = new SolveReport { Converged = true, TotalEquations = 0, TotalUnknowns = 0 };
            return true;
        }

        var solver = new TarjanBlockSolver(_variableStore, _evaluator, _solverSettings);
        LastSolveReport = solver.Solve(_algebraicEquations, unknowns.OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList(), CollectVars);

        if (!LastSolveReport.Converged && !string.IsNullOrEmpty(LastSolveReport.DiagnosticsMessage))
            _executionErrors.Add(LastSolveReport.DiagnosticsMessage);

        // Evaluate any deferred string assignments (e.g. Phase$(Water, T=T_2, P=P_2)) now that all variables are solved
        foreach (var seq in _deferredStringAssignments)
        {
            if (seq.LeftHandSide is VariableNode sv)
            {
                try { _variableStore.SetStringVariable(sv.Name, _evaluator.EvaluateString(seq.RightHandSide)); }
                catch (Exception ex) { _executionErrors.Add($"Line {seq.Line}: {ex.Message}"); }
            }
        }

        return LastSolveReport.Converged && !HasErrors;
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
        for (int pass = 0; pass < 4; pass++)
        {
            bool progress = false;
            foreach (var stmt in statements)
            {
                if (stmt is not EquationNode eq) continue;
                if (eq.LeftHandSide is not VariableNode lv || lv.Name.EndsWith('$')) continue;
                if (lhsCount.GetValueOrDefault(lv.Name) > 1) continue;
                if (_variableStore.IsUserExplicitlySet(lv.Name)) continue;
                if (ContainsIntegral(eq.RightHandSide)) continue;

                var rhsVars = CollectVars(eq.RightHandSide);
                if (rhsVars.Contains(lv.Name)) continue;
                if (rhsVars.All(v => _variableStore.IsExplicitlySet(v)))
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
                    catch { /* Defer real error reporting to the main evaluation pass */ }
                }
            }
            if (!progress) break;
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
                    int s = (int)Math.Round(_evaluator.Evaluate(startNode));
                    int e = (int)Math.Round(_evaluator.Evaluate(endNode));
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
                bool canFlatten = subIndices.All(idx => CollectVars(idx).All(v => _variableStore.IsExplicitlySet(v)));
                if (!canFlatten)
                    return new ArrayAccessNode(arr.BaseName, subIndices) { Line = arr.Line };

                var idxVals = new List<string>(subIndices.Count);
                foreach (var subIdx in subIndices)
                {
                    int iv = (int)Math.Round(_evaluator.Evaluate(subIdx));
                    idxVals.Add(iv.ToString(CultureInfo.InvariantCulture));
                }
                return new VariableNode($"{arr.BaseName}[{string.Join(",", idxVals)}]") { Line = arr.Line };
            }
            case ArrayRangeNode range:
                return new ArrayRangeNode(
                    range.BaseName,
                    SubstituteExpression(range.Start, loopEnv),
                    SubstituteExpression(range.End, loopEnv))
                { Line = range.Line };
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
                return new FunctionCallNode(
                    fn.FunctionName,
                    fn.Arguments.Select(a => SubstituteExpression(a, loopEnv)).ToList())
                { Line = fn.Line };
            default:
                return expr;
        }
    }

    private void ExpandSubprogramAndProcedureCalls()
    {
        int callSeq = 0;
        foreach (var call in _callStatements)
        {
            callSeq++;
            if (_subprograms.TryGetValue(call.TargetName, out var sub))
            {
                // Inline SUBPROGRAM / MODULE equations with mangled local variable names
                string prefix = $"__sub{callSeq}_{sub.Name}_";
                var rename = new Dictionary<string, ExpressionNode>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Math.Min(sub.Inputs.Count, call.Inputs.Count); i++)
                    rename[sub.Inputs[i]] = call.Inputs[i];
                for (int i = 0; i < Math.Min(sub.Outputs.Count, call.Outputs.Count); i++)
                    rename[sub.Outputs[i]] = call.Outputs[i];

                foreach (var stmt in sub.Body)
                {
                    if (stmt is EquationNode subEq)
                    {
                        var l = RenameForSubprogram(subEq.LeftHandSide, rename, prefix);
                        var r = RenameForSubprogram(subEq.RightHandSide, rename, prefix);
                        var eq = new EquationNode(l, r) { Line = call.Line };
                        _algebraicEquations.Add(eq);
                        _allExpandedEquations.Add(eq);
                    }
                }
            }
            else if (_evaluator.UserProcedures.TryGetValue(call.TargetName, out var proc))
            {
                // Separate string parameters (e.g. `S$` in `CALL h&g('CO2', T : h_CO2, g|o_CO2)`) from numeric inputs
                var boundStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var numericInputExprs = new List<ExpressionNode>();
                for (int i = 0; i < Math.Min(proc.Inputs.Count, call.Inputs.Count); i++)
                {
                    if (proc.Inputs[i].EndsWith('$'))
                        boundStrings[proc.Inputs[i]] = _evaluator.EvaluateString(call.Inputs[i]);
                    else
                        numericInputExprs.Add(call.Inputs[i]);
                }

                for (int k = 0; k < Math.Min(proc.Outputs.Count, call.Outputs.Count); k++)
                {
                    int outputIndex = k;
                    string synthFn = $"__proc_{proc.Name}_{callSeq}_{k}";
                    _functionRegistry.RegisterFunction(synthFn, numericInputExprs.Count, numericInputExprs.Count, args =>
                    {
                        var outs = _evaluator.ExecuteUserProcedure(proc, args, boundStrings);
                        return outs[outputIndex];
                    });
                    var rhsCall = new FunctionCallNode(synthFn, numericInputExprs) { Line = call.Line };
                    var eq = new EquationNode(call.Outputs[k], rhsCall) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "NASA", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 2)
            {
                string species = _evaluator.EvaluateString(call.Inputs[0]);
                var numInputs = new List<ExpressionNode> { call.Inputs[1] };
                for (int k = 0; k < Math.Min(3, call.Outputs.Count); k++)
                {
                    int outIdx = k;
                    string synthFn = $"__nasa_{callSeq}_{k}";
                    _functionRegistry.RegisterFunction(synthFn, 1, 1, args =>
                    {
                        var (cp, h, s) = ThermophysicalProperties.EvaluateNasaTuple(species, args[0], _functionRegistry.UnitSystem);
                        return outIdx == 0 ? cp : (outIdx == 1 ? h : s);
                    });
                    var eq = new EquationNode(call.Outputs[k], new FunctionCallNode(synthFn, numInputs) { Line = call.Line }) { Line = call.Line };
                    _algebraicEquations.Add(eq);
                    _allExpandedEquations.Add(eq);
                }
            }
            else if (string.Equals(call.TargetName, "NH3H2O", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 4)
            {
                for (int k = 0; k < Math.Min(8, call.Outputs.Count); k++)
                {
                    int outIdx = k;
                    string synthFn = $"__nh3h2o_{callSeq}_{k}";
                    _functionRegistry.RegisterFunction(synthFn, 4, 4, args =>
                    {
                        var outs = BinaryMixtures.CallNh3H2OProcedure((int)Math.Round(args[0]), args[1], args[2], args[3], _functionRegistry.UnitSystem);
                        return outs[outIdx];
                    });
                    var eq = new EquationNode(call.Outputs[k], new FunctionCallNode(synthFn, call.Inputs.Take(4).ToList()) { Line = call.Line }) { Line = call.Line };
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
                _executionErrors.Add($"Line {call.Line}: Unknown procedure or subprogram '{call.TargetName}'.");
            }
        }
    }

    private ExpressionNode RenameForSubprogram(ExpressionNode node, Dictionary<string, ExpressionNode> map, string prefix)
    {
        return node switch
        {
            VariableNode v when map.TryGetValue(v.Name, out var mapped) => mapped,
            VariableNode v when VariableStore.IsBuiltInConstant(v.Name) => v,
            VariableNode v => new VariableNode(prefix + v.Name) { Line = v.Line },
            UnaryOperationNode u => new UnaryOperationNode(u.Operator, RenameForSubprogram(u.Operand, map, prefix)) { Line = u.Line },
            BinaryOperationNode b => new BinaryOperationNode(RenameForSubprogram(b.Left, map, prefix), b.Operator, RenameForSubprogram(b.Right, map, prefix)) { Line = b.Line },
            NamedArgNode na => new NamedArgNode(na.Name, RenameForSubprogram(na.Value, map, prefix)) { Line = na.Line },
            FunctionCallNode fn => new FunctionCallNode(fn.FunctionName, fn.Arguments.Select(a => RenameForSubprogram(a, map, prefix)).ToList()) { Line = fn.Line },
            _ => node
        };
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
            progress = false;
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
                    catch (Exception ex)
                    {
                        _executionErrors.Add($"Line {eq.Line} ({eq}): {ex.Message}");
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
            if (call.Arguments.Count < 4)
            {
                _executionErrors.Add($"Line {line}: Integral() requires at least 4 arguments (integrand, var, lower, upper [, step]).");
                return;
            }
            var integrand = call.Arguments[0];
            string indVar = call.Arguments[1] is VariableNode vn ? vn.Name
                : throw new InvalidOperationException($"Line {line}: 2nd argument to Integral() must be an integration variable name.");
            double lower = _evaluator.Evaluate(call.Arguments[2]);
            double upper = _evaluator.Evaluate(call.Arguments[3]);
            double step = call.Arguments.Count >= 5 ? _evaluator.Evaluate(call.Arguments[4]) : 0.0;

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
                var eqVars = CollectVars(eq.LeftHandSide);
                eqVars.UnionWith(CollectVars(eq.RightHandSide));
                // Include equation if its LHS variable is needed OR it mentions the independent var or a state var
                bool touches = (eq.LeftHandSide is VariableNode lv && needed.Contains(lv.Name))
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

        var odeSolver = new CoupledOdeSolver(_variableStore, _evaluator, _solverSettings, stateSpecs, helperEqs, CollectVars)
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

        odeSolver.Solve(tracked.ToList());

        string mainIndVar = string.IsNullOrEmpty(_integralTableIndVar) ? stateSpecs[0].IndependentVar : _integralTableIndVar;
        double outStep = _integralTableOutputStep;
        if (outStep <= 0 && !string.IsNullOrEmpty(_integralTableOutputStepVar) && _variableStore.TryGetVariable(_integralTableOutputStepVar, out double varStep))
            outStep = varStep;
        _integralTable = odeSolver.BuildIntegralTable(mainIndVar, outStep, expandedCols);
    }

    private List<string> ExpandIntegralTableColumns(List<string> rawCols)
    {
        var expanded = new List<string>();
        var rangeRx = new Regex(@"^([A-Za-z][A-Za-z0-9_]*)\[([^\]]+)\]$", RegexOptions.Compiled);
        foreach (var col in rawCols)
        {
            var m = rangeRx.Match(col);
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

    private bool TryExtractIntegralSpec(
        EquationNode eq,
        out (string DepVar, FunctionCallNode IntegralCall, ExpressionNode? InitOffset, int Line) spec)
    {
        spec = default;
        if (eq.LeftHandSide is not VariableNode lv) return false;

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

    private static bool ContainsIntegral(ExpressionNode expr)
    {
        return expr switch
        {
            FunctionCallNode fn when string.Equals(fn.FunctionName, "INTEGRAL", StringComparison.OrdinalIgnoreCase) => true,
            FunctionCallNode fn => fn.Arguments.Any(ContainsIntegral),
            BinaryOperationNode b => ContainsIntegral(b.Left) || ContainsIntegral(b.Right),
            UnaryOperationNode u => ContainsIntegral(u.Operand),
            NamedArgNode na => ContainsIntegral(na.Value),
            _ => false
        };
    }

    private void ProcessDirectives()
    {
        foreach (var dir in _directives)
        {
            string text = dir.Text.Trim();
            if (text.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))
            {
                _functionRegistry.UnitSystem.ApplyDirective(text);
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
                ParseVarInfo(text);
            }
            else if (text.StartsWith("$Constant", StringComparison.OrdinalIgnoreCase))
            {
                ParseConstantDirective(text);
            }
            else if (text.StartsWith("$Load", StringComparison.OrdinalIgnoreCase))
            {
                if (text.Contains("NASA", StringComparison.OrdinalIgnoreCase))
                    _functionRegistry.UnitSystem.NasaMode = true;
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

    private void SeedBuiltInEesConstants(EesFileNode fileNode)
    {
        // Only seed # constants actually referenced in the model so unused constants do not clutter solutions
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectHashSymbolsFromAst(fileNode, referenced);
        if (referenced.Count == 0) return;

        var us = _functionRegistry.UnitSystem;
        // Standard EES physical constants (# suffix) honoring active $UnitSystem (SI vs Eng)
        void SetIfMissing(string name, double value, string unit)
        {
            if (referenced.Contains(name) && !_variableStore.HasVariable(name))
            {
                _variableStore.SetVariable(name, value);
                if (!string.IsNullOrEmpty(unit)) _variableStore.SetUnit(name, unit);
            }
        }

        if (us.IsSI)
        {
            double pAtm = us.PressureUnit switch
            {
                "Pa" => 101325.0,
                "bar" => 1.01325,
                "MPa" => 0.101325,
                "atm" => 1.0,
                _ => 101.325 // kPa default
            };
            SetIfMissing("Po#", pAtm, us.PressureUnit);
            SetIfMissing("P_o#", pAtm, us.PressureUnit);
            SetIfMissing("g#", 9.80665, "m/s^2");
            SetIfMissing("R#", us.EnergyUnit == "J" ? 8314.462618 : 8.314462618, us.EnergyUnit == "J" ? "J/kmol-K" : "kJ/kmol-K");
            SetIfMissing("sigma#", 5.670374419e-8, "W/m^2-K^4");
            SetIfMissing("T_o#", us.TemperatureUnit == "C" ? 25.0 : 298.15, us.TemperatureUnit);
            SetIfMissing("To#", us.TemperatureUnit == "C" ? 25.0 : 298.15, us.TemperatureUnit);
            SetIfMissing("c#", 2.99792458e8, "m/s");
            SetIfMissing("h#", 6.62607015e-34, "J-s");
            SetIfMissing("k#", 1.380649e-23, "J/K");
            SetIfMissing("VM#", 22.41396954, "m^3/kmol");
        }
        else
        {
            double pAtm = us.PressureUnit == "atm" ? 1.0 : 14.695948775;
            SetIfMissing("Po#", pAtm, us.PressureUnit);
            SetIfMissing("P_o#", pAtm, us.PressureUnit);
            SetIfMissing("g#", 32.174048556, "ft/s^2");
            SetIfMissing("R#", 1.9858775, "Btu/lbmol-R");
            SetIfMissing("sigma#", 1.714e-9, "Btu/hr-ft^2-R^4");
            SetIfMissing("T_o#", us.TemperatureUnit == "F" ? 77.0 : 536.67, us.TemperatureUnit);
            SetIfMissing("To#", us.TemperatureUnit == "F" ? 77.0 : 536.67, us.TemperatureUnit);
            SetIfMissing("c#", 9.83571056e8, "ft/s");
            SetIfMissing("h#", 6.62607015e-34, "J-s");
            SetIfMissing("k#", 1.380649e-23, "J/K");
            SetIfMissing("VM#", 359.037, "ft^3/lbmol");
        }
        SetIfMissing("N_A#", 6.02214076e23, "-");
        SetIfMissing("e#", Math.E, "-");
        SetIfMissing("F#", 96485.33212, "C/mol");
    }

    private static void CollectHashSymbolsFromAst(EesFileNode fileNode, HashSet<string> target)
    {
        void ScanExpr(ExpressionNode? e)
        {
            if (e == null) return;
            switch (e)
            {
                case VariableNode v when v.Name.EndsWith('#'): target.Add(v.Name); break;
                case BinaryOperationNode b: ScanExpr(b.Left); ScanExpr(b.Right); break;
                case UnaryOperationNode u: ScanExpr(u.Operand); break;
                case FunctionCallNode fn:
                    foreach (var a in fn.Arguments) ScanExpr(a);
                    break;
                case NamedArgNode na: ScanExpr(na.Value); break;
                case ArrayAccessNode arr:
                    foreach (var ix in arr.Indices) ScanExpr(ix);
                    break;
                case ComparisonNode c: ScanExpr(c.Left); ScanExpr(c.Right); break;
                case LogicalBinaryNode lb: ScanExpr(lb.Left); ScanExpr(lb.Right); break;
                case LogicalNotNode ln: ScanExpr(ln.Operand); break;
            }
        }
        void ScanStmts(IEnumerable<StatementNode> stmts)
        {
            foreach (var s in stmts)
            {
                switch (s)
                {
                    case EquationNode eq: ScanExpr(eq.LeftHandSide); ScanExpr(eq.RightHandSide); break;
                    case DuplicateNode dup: ScanExpr(dup.Start); ScanExpr(dup.End); ScanStmts(dup.Body); break;
                    case CallStatementNode call:
                        foreach (var i in call.Inputs) ScanExpr(i);
                        foreach (var o in call.Outputs) ScanExpr(o);
                        break;
                    case IfStatementNode ifs:
                        ScanExpr(ifs.Condition); ScanStmts(ifs.ThenBody);
                        if (ifs.ElseBody != null) ScanStmts(ifs.ElseBody);
                        break;
                    case RepeatUntilNode rep: ScanStmts(rep.Body); ScanExpr(rep.Condition); break;
                }
            }
        }
        ScanStmts(fileNode.Statements);
        foreach (var f in fileNode.Functions) ScanStmts(f.Body);
        foreach (var p in fileNode.Procedures) ScanStmts(p.Body);
        foreach (var sp in fileNode.Subprograms) ScanStmts(sp.Body);
    }

    private void ParseVarInfo(string text)
    {
        // $VarInfo VarName (or VarName[1..N]) guess=1.0 lower=0 upper=100 units='kPa'
        var parts = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return;
        string rawVar = parts[1];
        var targets = new List<string>();
        var rangeM = Regex.Match(rawVar, @"^([A-Za-z][A-Za-z0-9_\\@%?!]*)\[(\d+)\.\.(\d+)\]$");
        if (rangeM.Success && int.TryParse(rangeM.Groups[2].Value, out int rStart) && int.TryParse(rangeM.Groups[3].Value, out int rEnd))
        {
            for (int k = rStart; k <= rEnd && k - rStart < 2000; k++)
                targets.Add($"{rangeM.Groups[1].Value}[{k}]");
        }
        else
        {
            targets.Add(rawVar);
        }

        var gM = Regex.Match(text, @"guess\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        var lM = Regex.Match(text, @"lower\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        var uM = Regex.Match(text, @"upper\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        var unM = Regex.Match(text, @"units\s*=\s*'([^']+)'", RegexOptions.IgnoreCase);
        double? g = gM.Success && double.TryParse(gM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double gv) ? gv : null;
        double? lo = lM.Success && double.TryParse(lM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double lv) ? lv : null;
        double? hi = uM.Success && double.TryParse(uM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double uv) ? uv : null;

        foreach (var varName in targets)
        {
            if (g.HasValue) _solverSettings.SetGuessValue(varName, g.Value);
            if (lo.HasValue || hi.HasValue) _solverSettings.SetBounds(varName, lo, hi);
            if (unM.Success) _variableStore.SetUnit(varName, unM.Groups[1].Value);
        }
    }

    private void ParseConstantDirective(string text)
    {
        var m = Regex.Match(text, @"\$Constant\s+([A-Za-z][A-Za-z0-9_#]*)\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
        if (m.Success && double.TryParse(m.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
            _variableStore.SetVariable(m.Groups[1].Value, v);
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
            catch
            {
                // Non-fatal: plot directives never fail numeric solving
            }
        }
    }

    private HashSet<string> CollectVars(ExpressionNode node)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectVarsInto(node, set);
        return set;
    }

    private void CollectVarsInto(AstNode node, HashSet<string> set)
    {
        switch (node)
        {
            case VariableNode v:
                if (!v.Name.EndsWith('$') && !VariableStore.IsBuiltInConstant(v.Name))
                    set.Add(v.Name);
                break;
            case ArrayAccessNode a:
                foreach (var idx in a.Indices) CollectVarsInto(idx, set);
                break;
            case ArrayRangeNode r:
                CollectVarsInto(r.Start, set);
                CollectVarsInto(r.End, set);
                try
                {
                    if (CollectVars(r.Start).All(v => _variableStore.IsExplicitlySet(v)) &&
                        CollectVars(r.End).All(v => _variableStore.IsExplicitlySet(v)))
                    {
                        int s = (int)Math.Round(_evaluator.Evaluate(r.Start));
                        int e = (int)Math.Round(_evaluator.Evaluate(r.End));
                        for (int k = s; k <= e; k++) set.Add($"{r.BaseName}[{k}]");
                    }
                }
                catch { }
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
                string up = fn.FunctionName.ToUpperInvariant();
                if (up is "CONVERT" or "UNITSYSTEM") break;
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
