// LibreSolvE.Core/Evaluation/ExpressionEvaluatorVisitor.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Evaluation;

public class VariableNotConstantException : InvalidOperationException
{
    public VariableNotConstantException(string message) : base(message) { }
}

public sealed class EesUserAbortException : InvalidOperationException
{
    public EesUserAbortException(string message) : base(message) { }
}

/// <summary>
/// Evaluates canonical EES expressions, array accesses/ranges, SUM/PRODUCT series,
/// user-defined FUNCTION bodies, thermophysical properties, unit conversions,
/// lookup table interpolation, and boolean conditions.
/// </summary>
public class ExpressionEvaluatorVisitor
{
    private readonly VariableStore _variableStore;
    private readonly FunctionRegistry _functionRegistry;
    private readonly StatementExecutor? _statementExecutor;
    private bool _warningsAsErrors;
    private bool _evaluationUsedNonExplicitVariable;

    public Dictionary<string, FunctionDefNode> UserFunctions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ProcedureDefNode> UserProcedures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public LookupTableStore LookupTables { get; set; } = new();

    public ExpressionEvaluatorVisitor(
        VariableStore variableStore,
        FunctionRegistry functionRegistry,
        StatementExecutor? statementExecutor,
        bool warningsAsErrors = false)
    {
        _variableStore = variableStore ?? throw new ArgumentNullException(nameof(variableStore));
        _functionRegistry = functionRegistry ?? throw new ArgumentNullException(nameof(functionRegistry));
        _statementExecutor = statementExecutor;
        _warningsAsErrors = warningsAsErrors;
    }

    public bool GetWarningsAsErrors() => _warningsAsErrors;
    public void SetWarningsAsErrors(bool value) => _warningsAsErrors = value;
    public void ResetEvaluationDependencyFlag() => _evaluationUsedNonExplicitVariable = false;
    public bool DidEvaluationUseNonExplicitVariable() => _evaluationUsedNonExplicitVariable;

    public string ResolveArrayName(ArrayAccessNode arr)
    {
        var idxParts = new List<string>(arr.Indices.Count);
        foreach (var idxExpr in arr.Indices)
        {
            double v = Evaluate(idxExpr);
            idxParts.Add(((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture));
        }
        return $"{arr.BaseName}[{string.Join(",", idxParts)}]";
    }

    public double Evaluate(ExpressionNode node)
    {
        switch (node)
        {
            case NumberNode num:
                return num.Value;

            case VariableNode varNode:
                if (!_variableStore.IsExplicitlySet(varNode.Name) && !_variableStore.IsSolvedSet(varNode.Name))
                    _evaluationUsedNonExplicitVariable = true;
                return _variableStore.GetVariable(varNode.Name);

            case ArrayAccessNode arrNode:
            {
                string elemName = ResolveArrayName(arrNode);
                if (!_variableStore.IsExplicitlySet(elemName) && !_variableStore.IsSolvedSet(elemName))
                    _evaluationUsedNonExplicitVariable = true;
                return _variableStore.GetVariable(elemName);
            }

            case UnaryOperationNode unOp:
            {
                double v = Evaluate(unOp.Operand);
                return unOp.Operator == UnaryOperator.Minus ? -v : v;
            }

            case BinaryOperationNode binOp:
                return EvaluateBinaryOperation(binOp);

            case FunctionCallNode funcCall:
                return EvaluateFunctionCall(funcCall);

            case ComparisonNode cmp:
                return EvaluateCondition(cmp) ? 1.0 : 0.0;

            case LogicalBinaryNode logBin:
                return EvaluateCondition(logBin) ? 1.0 : 0.0;

            case LogicalNotNode logNot:
                return EvaluateCondition(logNot) ? 1.0 : 0.0;

            default:
                throw new NotImplementedException($"Evaluation not implemented for AST node type: {node?.GetType().Name}");
        }
    }

    public string EvaluateString(ExpressionNode node)
    {
        switch (node)
        {
            case StringLiteralNode sl:
                return sl.Value;
            case VariableNode v:
                if (_variableStore.HasStringVariable(v.Name))
                    return _variableStore.GetStringVariable(v.Name);
                return v.Name;
            case BinaryOperationNode b when b.Operator == BinaryOperator.Concat:
                return EvaluateString(b.Left) + EvaluateString(b.Right);
            case FunctionCallNode fn:
            {
                string n = fn.FunctionName.ToUpperInvariant();
                if (n == "CONCAT$" && fn.Arguments.Count >= 2)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var arg in fn.Arguments) sb.Append(EvaluateString(arg));
                    return sb.ToString();
                }
                if ((n == "LOWER$" || n == "LOWERCASE$") && fn.Arguments.Count == 1)
                    return EvaluateString(fn.Arguments[0]).ToLowerInvariant();
                if ((n == "UPPER$" || n == "UPPERCASE$") && fn.Arguments.Count == 1)
                    return EvaluateString(fn.Arguments[0]).ToUpperInvariant();
                if (n == "SUBSTRING$" && fn.Arguments.Count >= 2)
                {
                    string s = EvaluateString(fn.Arguments[0]);
                    int start1 = Math.Max(1, (int)Math.Round(Evaluate(fn.Arguments[1])));
                    int start0 = start1 - 1;
                    if (start0 >= s.Length) return "";
                    int len = fn.Arguments.Count >= 3
                        ? Math.Max(0, (int)Math.Round(Evaluate(fn.Arguments[2])))
                        : s.Length - start0;
                    return s.Substring(start0, Math.Min(len, s.Length - start0));
                }
                if (n == "STRING$" && fn.Arguments.Count >= 1)
                    return Evaluate(fn.Arguments[0]).ToString("G6", CultureInfo.InvariantCulture);
                if (n == "UNITSYSTEM$")
                    return _functionRegistry.UnitSystem.ToString();
                if (n == "PHASE$" && fn.Arguments.Count >= 1)
                {
                    string fluid = ExtractIdentifierOrString(fn.Arguments[0]);
                    var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < fn.Arguments.Count; i++)
                    {
                        if (fn.Arguments[i] is NamedArgNode na)
                            named[na.Name] = Evaluate(na.Value);
                    }
                    return ThermophysicalProperties.EvaluatePhaseString(fluid, named, _functionRegistry.UnitSystem);
                }
                break;
            }
        }
        return Evaluate(node).ToString("G10", CultureInfo.InvariantCulture);
    }

    public bool EvaluateCondition(ExpressionNode cond)
    {
        switch (cond)
        {
            case ComparisonNode cmp:
            {
                // String comparison if either operand is a string literal or string variable
                bool isStr = IsStringExpr(cmp.Left) || IsStringExpr(cmp.Right);
                if (isStr)
                {
                    int c = string.Compare(EvaluateString(cmp.Left), EvaluateString(cmp.Right), StringComparison.OrdinalIgnoreCase);
                    return cmp.Operator switch
                    {
                        ComparisonOperator.Equal => c == 0,
                        ComparisonOperator.NotEqual => c != 0,
                        ComparisonOperator.Less => c < 0,
                        ComparisonOperator.Greater => c > 0,
                        ComparisonOperator.LessOrEqual => c <= 0,
                        ComparisonOperator.GreaterOrEqual => c >= 0,
                        _ => false
                    };
                }
                double l = Evaluate(cmp.Left);
                double r = Evaluate(cmp.Right);
                double tol = 1e-12 * Math.Max(1.0, Math.Max(Math.Abs(l), Math.Abs(r)));
                return cmp.Operator switch
                {
                    ComparisonOperator.Equal => Math.Abs(l - r) <= tol,
                    ComparisonOperator.NotEqual => Math.Abs(l - r) > tol,
                    ComparisonOperator.Less => l < r,
                    ComparisonOperator.Greater => l > r,
                    ComparisonOperator.LessOrEqual => l <= r + tol,
                    ComparisonOperator.GreaterOrEqual => l >= r - tol,
                    _ => false
                };
            }
            case LogicalBinaryNode lb:
                return lb.Operator == LogicalOperator.And
                    ? EvaluateCondition(lb.Left) && EvaluateCondition(lb.Right)
                    : EvaluateCondition(lb.Left) || EvaluateCondition(lb.Right);

            case LogicalNotNode ln:
                return !EvaluateCondition(ln.Operand);

            default:
                return Math.Abs(Evaluate(cond)) > 1e-15;
        }
    }

    private bool IsStringExpr(ExpressionNode n)
        => n is StringLiteralNode
        || (n is VariableNode v && (v.Name.EndsWith('$') || _variableStore.HasStringVariable(v.Name)))
        || (n is BinaryOperationNode b && b.Operator == BinaryOperator.Concat);

    private double EvaluateBinaryOperation(BinaryOperationNode binOp)
    {
        double leftVal = Evaluate(binOp.Left);
        double rightVal = Evaluate(binOp.Right);

        return binOp.Operator switch
        {
            BinaryOperator.Add => leftVal + rightVal,
            BinaryOperator.Subtract => leftVal - rightVal,
            BinaryOperator.Multiply => leftVal * rightVal,
            BinaryOperator.Divide => rightVal == 0.0
                ? throw new DivideByZeroException($"Division by zero evaluating {binOp.Left} / {binOp.Right}.")
                : leftVal / rightVal,
            BinaryOperator.Power => Math.Pow(leftVal, rightVal),
            _ => throw new NotImplementedException($"Operator '{binOp.Operator}' not implemented for numeric evaluation.")
        };
    }

    private double EvaluateFunctionCall(FunctionCallNode funcCall)
    {
        string fnUpper = funcCall.FunctionName.ToUpperInvariant();

        // 1. INTEGRAL (handled by ODE orchestrator)
        if (fnUpper == "INTEGRAL")
        {
            _evaluationUsedNonExplicitVariable = true;
            if (!_warningsAsErrors && _statementExecutor == null)
                throw new InvalidOperationException("INTEGRAL called outside ODE solver context.");
            return 0.0;
        }

        // 2. INTEGRALVALUE(t, 'X')
        if (fnUpper == "INTEGRALVALUE" && funcCall.Arguments.Count == 2)
        {
            double tQuery = Evaluate(funcCall.Arguments[0]);
            string varName = ExtractIdentifierOrString(funcCall.Arguments[1]);
            if (_statementExecutor != null)
                return _statementExecutor.LookupIntegralValue(tQuery, varName);
            throw new InvalidOperationException("INTEGRALVALUE requires an active $IntegralTable.");
        }

        // 3. CONVERT('from', 'to') OR CONVERT(ft^2/s^2, Btu/lbm)
        if (fnUpper == "CONVERT")
        {
            if (funcCall.Arguments.Count != 2)
                throw new ArgumentException("CONVERT requires exactly 2 unit arguments.");
            string fromStr = UnitChecker.ExtractUnitArgText(funcCall.Arguments[0])
                ?? throw new ArgumentException("Invalid source unit in CONVERT.");
            string toStr = UnitChecker.ExtractUnitArgText(funcCall.Arguments[1])
                ?? throw new ArgumentException("Invalid target unit in CONVERT.");
            return DimensionalUnits.ConvertFactor(fromStr, toStr);
        }

        // 4. CONVERTTEMP('from', 'to', value) OR CONVERTTEMP(C, F, value)
        if (fnUpper == "CONVERTTEMP")
        {
            if (funcCall.Arguments.Count != 3)
                throw new ArgumentException("CONVERTTEMP requires 3 arguments: (fromUnit, toUnit, value).");
            string fromStr = UnitChecker.ExtractUnitArgText(funcCall.Arguments[0])
                ?? throw new ArgumentException("Invalid source unit in CONVERTTEMP.");
            string toStr = UnitChecker.ExtractUnitArgText(funcCall.Arguments[1])
                ?? throw new ArgumentException("Invalid target unit in CONVERTTEMP.");
            double val = Evaluate(funcCall.Arguments[2]);
            return DimensionalUnits.ConvertTemperature(fromStr, toStr, val);
        }

        // 5. UNITSYSTEM('SI')
        if (fnUpper == "UNITSYSTEM" && funcCall.Arguments.Count == 1)
        {
            string query = ExtractIdentifierOrString(funcCall.Arguments[0]);
            return _functionRegistry.UnitSystem.MatchesQuery(query) ? 1.0 : 0.0;
        }

        // 6. SUM / PRODUCT with series form: SUM(expr, i=start, end)
        if ((fnUpper == "SUM" || fnUpper == "PRODUCT") &&
            funcCall.Arguments.Count == 3 &&
            funcCall.Arguments[1] is NamedArgNode seriesStart)
        {
            return EvaluateSeries(fnUpper == "SUM", funcCall.Arguments[0], seriesStart.Name, seriesStart.Value, funcCall.Arguments[2]);
        }

        // 7. String utilities returning number (EES Ch. 4)
        if ((fnUpper is "STRLEN" or "STRINGLEN") && funcCall.Arguments.Count == 1)
            return EvaluateString(funcCall.Arguments[0]).Length;
        if (fnUpper == "STRINGPOS" && funcCall.Arguments.Count == 2)
        {
            string needle = EvaluateString(funcCall.Arguments[0]);
            string hay = EvaluateString(funcCall.Arguments[1]);
            int idx = hay.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? idx + 1 : 0; // EES 1-based position
        }
        if (fnUpper == "STRINGVAL" && funcCall.Arguments.Count == 1)
            return double.TryParse(EvaluateString(funcCall.Arguments[0]).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double sv) ? sv : 0.0;

        // 8. Thermophysical properties: Enthalpy(Water, T=100, P=101.325)
        if (ThermophysicalProperties.IsPropertyFunction(funcCall.FunctionName))
            return EvaluateThermophysicalCall(funcCall);

        // 9. Lookup / Interpolate / Differentiate / NTableRuns
        if (fnUpper is "LOOKUP" or "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "DIFFERENTIATE" or "NTABLERUNS" or "LOOKUPROW" or "LOOKUPCOL")
            return EvaluateLookupCall(fnUpper, funcCall);

        // 10. User-defined FUNCTION
        if (UserFunctions.TryGetValue(funcCall.FunctionName, out var userFn))
            return ExecuteUserFunction(userFn, funcCall.Arguments);

        // 11. Built-in functions (expanding any ArrayRangeNode like MAX(err[1..M]) or SUM(X[1..N]))
        var expandedArgs = new List<double>();
        foreach (var arg in funcCall.Arguments)
        {
            if (arg is ArrayRangeNode range)
            {
                int s = (int)Math.Round(Evaluate(range.Start));
                int e = (int)Math.Round(Evaluate(range.End));
                for (int idx = s; idx <= e; idx++)
                {
                    string elemName = $"{range.BaseName}[{idx}]";
                    if (!_variableStore.IsExplicitlySet(elemName) && !_variableStore.IsSolvedSet(elemName))
                        _evaluationUsedNonExplicitVariable = true;
                    expandedArgs.Add(_variableStore.GetVariable(elemName));
                }
            }
            else
            {
                expandedArgs.Add(Evaluate(arg));
            }
        }
        return _functionRegistry.EvaluateFunction(funcCall.FunctionName, expandedArgs.ToArray());
    }

    private double EvaluateSeries(bool isSum, ExpressionNode body, string idxVar, ExpressionNode startExpr, ExpressionNode endExpr)
    {
        int start = (int)Math.Round(Evaluate(startExpr));
        int end = (int)Math.Round(Evaluate(endExpr));

        bool hadOld = _variableStore.HasVariable(idxVar);
        double oldVal = hadOld ? _variableStore.GetVariable(idxVar) : 0.0;
        bool oldExplicit = _variableStore.IsUserExplicitlySet(idxVar);

        double acc = isSum ? 0.0 : 1.0;
        try
        {
            for (int i = start; i <= end; i++)
            {
                _variableStore.SetVariable(idxVar, i);
                double term = Evaluate(body);
                acc = isSum ? acc + term : acc * term;
            }
            return acc;
        }
        finally
        {
            if (hadOld)
            {
                if (oldExplicit) _variableStore.SetVariable(idxVar, oldVal);
                else _variableStore.SetSolvedVariable(idxVar, oldVal);
            }
            else
            {
                _variableStore.RemoveVariable(idxVar);
            }
        }
    }

    private double EvaluateThermophysicalCall(FunctionCallNode funcCall)
    {
        if (funcCall.Arguments.Count < 1)
            throw new ArgumentException($"Thermophysical function '{funcCall.FunctionName}' requires a fluid name as first argument.");

        string fluid = ExtractIdentifierOrString(funcCall.Arguments[0]);
        var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < funcCall.Arguments.Count; i++)
        {
            if (funcCall.Arguments[i] is NamedArgNode na)
            {
                named[na.Name] = Evaluate(na.Value);
            }
            else
            {
                throw new ArgumentException(
                    $"Thermophysical function '{funcCall.FunctionName}' expects named arguments like T=100, P=101.325 (got '{funcCall.Arguments[i]}').");
            }
        }
        return ThermophysicalProperties.Evaluate(funcCall.FunctionName, fluid, named, _functionRegistry.UnitSystem);
    }

    private double EvaluateLookupCall(string fnUpper, FunctionCallNode funcCall)
    {
        if (fnUpper == "NTABLERUNS")
        {
            string tbl = funcCall.Arguments.Count > 0 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup";
            return LookupTables.GetRowCount(tbl);
        }
        if (fnUpper == "LOOKUP")
        {
            if (funcCall.Arguments.Count == 2)
                return LookupTables.Lookup("Lookup", Evaluate(funcCall.Arguments[0]), ExtractColumnRef(funcCall.Arguments[1]));
            if (funcCall.Arguments.Count == 3)
                return LookupTables.Lookup(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), ExtractColumnRef(funcCall.Arguments[2]));
        }
        if (fnUpper is "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "DIFFERENTIATE")
        {
            int order = fnUpper == "INTERPOLATE1" ? 1 : fnUpper == "INTERPOLATE2" ? 2 : 3;
            bool deriv = fnUpper == "DIFFERENTIATE";
            if (funcCall.Arguments.Count == 4 && funcCall.Arguments[3] is NamedArgNode na4)
            {
                string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string yCol = ExtractIdentifierOrString(funcCall.Arguments[1]);
                string xCol = ExtractIdentifierOrString(funcCall.Arguments[2]);
                double xVal = Evaluate(na4.Value);
                return deriv
                    ? LookupTables.Differentiate(tbl, yCol, xCol, xVal)
                    : LookupTables.Interpolate(tbl, yCol, xCol, xVal, order);
            }
            if (funcCall.Arguments.Count == 3 && funcCall.Arguments[2] is NamedArgNode na3)
            {
                string yCol = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string xCol = ExtractIdentifierOrString(funcCall.Arguments[1]);
                double xVal = Evaluate(na3.Value);
                return deriv
                    ? LookupTables.Differentiate("Lookup", yCol, xCol, xVal)
                    : LookupTables.Interpolate("Lookup", yCol, xCol, xVal, order);
            }
        }
        throw new ArgumentException($"Invalid arguments to '{funcCall.FunctionName}'.");
    }

    private string ExtractColumnRef(ExpressionNode arg)
        => arg is StringLiteralNode sl ? sl.Value : ((int)Math.Round(Evaluate(arg))).ToString(CultureInfo.InvariantCulture);

    private string ExtractIdentifierOrString(ExpressionNode arg)
    {
        return arg switch
        {
            StringLiteralNode sl => sl.Value,
            VariableNode v when _variableStore.HasStringVariable(v.Name) => _variableStore.GetStringVariable(v.Name),
            VariableNode v => v.Name,
            _ => EvaluateString(arg)
        };
    }

    // --- Procedural execution for user FUNCTION and PROCEDURE bodies ---

    private void CopyCommonAndConstantsToLocal(List<StatementNode> body, VariableStore localStore)
    {
        // Built-in physical constants (#) are always visible in FUNCTION/PROCEDURE
        foreach (var k in _variableStore.GetAllVariableNames())
        {
            if (k.EndsWith('#'))
                localStore.SetVariable(k, _variableStore.GetVariable(k));
        }
        // Real EES $Common directive shares named variables from main scope into FUNCTION/PROCEDURE
        foreach (var dir in body.OfType<DirectiveNode>())
        {
            string t = dir.Text.Trim();
            if (!t.StartsWith("$Common", StringComparison.OrdinalIgnoreCase)) continue;
            string rest = t["$Common".Length..].Trim();
            foreach (var rawName in rest.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string vn = rawName.Trim();
                if (vn.EndsWith('$') && _variableStore.HasStringVariable(vn))
                    localStore.SetStringVariable(vn, _variableStore.GetStringVariable(vn));
                else if (_variableStore.HasVariable(vn))
                    localStore.SetVariable(vn, _variableStore.GetVariable(vn));
            }
        }
    }

    public double ExecuteUserFunction(FunctionDefNode fn, IReadOnlyList<ExpressionNode> argExprs)
    {
        if (argExprs.Count != fn.Parameters.Count)
            throw new ArgumentException($"Function '{fn.Name}' expects {fn.Parameters.Count} argument(s), got {argExprs.Count}.");

        var localStore = new VariableStore();
        CopyCommonAndConstantsToLocal(fn.Body, localStore);
        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (fn.Parameters[i].EndsWith('$'))
                localStore.SetStringVariable(fn.Parameters[i], EvaluateString(argExprs[i]));
            else
                localStore.SetVariable(fn.Parameters[i], Evaluate(argExprs[i]));
        }

        var localEval = CreateChildEvaluator(localStore);
        localEval.ExecuteProceduralBlock(fn.Body);

        if (!localStore.HasVariable(fn.Name))
            throw new InvalidOperationException($"Function '{fn.Name}' completed without assigning a return value to '{fn.Name}'.");
        return localStore.GetVariable(fn.Name);
    }

    public double[] ExecuteUserProcedure(ProcedureDefNode proc, double[] inputVals, IReadOnlyDictionary<string, string>? stringInputs = null)
    {
        var localStore = new VariableStore();
        CopyCommonAndConstantsToLocal(proc.Body, localStore);
        int numIdx = 0;
        for (int i = 0; i < proc.Inputs.Count; i++)
        {
            string pName = proc.Inputs[i];
            if (pName.EndsWith('$') && stringInputs != null && stringInputs.TryGetValue(pName, out string? sVal))
                localStore.SetStringVariable(pName, sVal);
            else if (numIdx < inputVals.Length)
                localStore.SetVariable(pName, inputVals[numIdx++]);
            else
                throw new ArgumentException($"Procedure '{proc.Name}' missing input '{pName}'.");
        }

        var localEval = CreateChildEvaluator(localStore);
        localEval.ExecuteProceduralBlock(proc.Body);

        var outputs = new double[proc.Outputs.Count];
        for (int i = 0; i < proc.Outputs.Count; i++)
        {
            if (!localStore.HasVariable(proc.Outputs[i]))
                throw new InvalidOperationException($"Procedure '{proc.Name}' did not assign output '{proc.Outputs[i]}'.");
            outputs[i] = localStore.GetVariable(proc.Outputs[i]);
        }
        return outputs;
    }

    private ExpressionEvaluatorVisitor CreateChildEvaluator(VariableStore localStore)
    {
        var child = new ExpressionEvaluatorVisitor(localStore, _functionRegistry, _statementExecutor, _warningsAsErrors)
        {
            LookupTables = LookupTables
        };
        foreach (var kvp in UserFunctions) child.UserFunctions[kvp.Key] = kvp.Value;
        foreach (var kvp in UserProcedures) child.UserProcedures[kvp.Key] = kvp.Value;
        return child;
    }

    private void ExecuteProceduralBlock(List<StatementNode> statements)
    {
        // Flatten labeled statements and build label jump table
        var flat = new List<StatementNode>();
        var labels = new Dictionary<int, int>();
        foreach (var stmt in statements)
        {
            if (stmt is LabeledStatementNode lbl)
            {
                labels[lbl.Label] = flat.Count;
                flat.Add(lbl.Statement);
            }
            else
            {
                flat.Add(stmt);
            }
        }

        int pc = 0;
        int guard = 0;
        const int MaxSteps = 100_000;

        while (pc < flat.Count)
        {
            if (++guard > MaxSteps)
                throw new InvalidOperationException("Infinite loop detected in FUNCTION/PROCEDURE (exceeded 100,000 steps).");

            var s = flat[pc];
            switch (s)
            {
                case AssignmentNode assign:
                {
                    if (assign.Target is VariableNode v && v.Name.EndsWith('$'))
                        _variableStore.SetStringVariable(v.Name, EvaluateString(assign.RightHandSide));
                    else if (assign.Target is ArrayAccessNode arr)
                        _variableStore.SetVariable(ResolveArrayName(arr), Evaluate(assign.RightHandSide));
                    else
                        _variableStore.SetVariable(assign.Variable.Name, Evaluate(assign.RightHandSide));
                    pc++;
                    break;
                }

                case IfStatementNode ifStmt:
                {
                    var branch = EvaluateCondition(ifStmt.Condition) ? ifStmt.ThenBody : ifStmt.ElseBody;
                    if (branch.Count == 1 && branch[0] is GotoStatementNode g && labels.TryGetValue(g.TargetLabel, out int tgt))
                    {
                        pc = tgt;
                    }
                    else if (branch.Count == 1 && branch[0] is ReturnStatementNode)
                    {
                        return;
                    }
                    else
                    {
                        ExecuteProceduralBlock(branch);
                        pc++;
                    }
                    break;
                }

                case RepeatUntilNode rep:
                {
                    int repGuard = 0;
                    do
                    {
                        if (++repGuard > MaxSteps)
                            throw new InvalidOperationException("Infinite REPEAT..UNTIL loop detected.");
                        ExecuteProceduralBlock(rep.Body);
                    } while (!EvaluateCondition(rep.Condition));
                    pc++;
                    break;
                }

                case DuplicateNode dup:
                {
                    int start = (int)Math.Round(Evaluate(dup.Start));
                    int end = (int)Math.Round(Evaluate(dup.End));
                    for (int i = start; i <= end; i++)
                    {
                        _variableStore.SetVariable(dup.IndexVar, i);
                        ExecuteProceduralBlock(dup.Body);
                    }
                    pc++;
                    break;
                }

                case GotoStatementNode go:
                {
                    if (!labels.TryGetValue(go.TargetLabel, out int targetPc))
                        throw new InvalidOperationException($"GOTO target label {go.TargetLabel} not found.");
                    pc = targetPc;
                    break;
                }

                case ReturnStatementNode:
                    return;

                case CallStatementNode call:
                {
                    ExecuteProceduralCall(call);
                    pc++;
                    break;
                }

                default:
                    pc++;
                    break;
            }
        }
    }

    private void ExecuteProceduralCall(CallStatementNode call)
    {
        if (string.Equals(call.TargetName, "ERROR", StringComparison.OrdinalIgnoreCase))
        {
            string msg = "Calculations halted by CALL ERROR.";
            if (call.Inputs.Count == 1)
            {
                double val = Evaluate(call.Inputs[0]);
                msg = $"Calculations halted: parameter out of range ({val:G6}).";
            }
            else if (call.Inputs.Count >= 2)
            {
                string tpl = EvaluateString(call.Inputs[0]);
                double val = Evaluate(call.Inputs[1]);
                msg = tpl.Replace("XXX", val.ToString("G6", CultureInfo.InvariantCulture));
            }
            throw new EesUserAbortException(msg);
        }

        if (string.Equals(call.TargetName, "NASA", StringComparison.OrdinalIgnoreCase))
        {
            if (call.Inputs.Count < 2)
                throw new ArgumentException("CALL NASA(S$, T : cp, h, s) requires species and temperature inputs.");
            string species = EvaluateString(call.Inputs[0]);
            double tVal = Evaluate(call.Inputs[1]);
            var (cp, h, s) = ThermophysicalProperties.EvaluateNasaTuple(species, tVal, _functionRegistry.UnitSystem);
            double[] nasaOuts = { cp, h, s };
            for (int i = 0; i < Math.Min(nasaOuts.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, nasaOuts[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), nasaOuts[i]);
            }
            return;
        }

        if (string.Equals(call.TargetName, "NH3H2O", StringComparison.OrdinalIgnoreCase))
        {
            if (call.Inputs.Count < 4)
                throw new ArgumentException("CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, qu) requires 4 inputs.");
            int code = (int)Math.Round(Evaluate(call.Inputs[0]));
            double[] nhOuts = BinaryMixtures.CallNh3H2OProcedure(
                code, Evaluate(call.Inputs[1]), Evaluate(call.Inputs[2]), Evaluate(call.Inputs[3]), _functionRegistry.UnitSystem);
            for (int i = 0; i < Math.Min(nhOuts.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, nhOuts[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), nhOuts[i]);
            }
            return;
        }

        if (UserProcedures.TryGetValue(call.TargetName, out var proc))
        {
            var numVals = new List<double>();
            var strVals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Math.Min(proc.Inputs.Count, call.Inputs.Count); i++)
            {
                if (proc.Inputs[i].EndsWith('$'))
                    strVals[proc.Inputs[i]] = EvaluateString(call.Inputs[i]);
                else
                    numVals.Add(Evaluate(call.Inputs[i]));
            }
            double[] outVals = ExecuteUserProcedure(proc, numVals.ToArray(), strVals);
            for (int i = 0; i < Math.Min(outVals.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, outVals[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), outVals[i]);
            }
            return;
        }

        throw new KeyNotFoundException($"Procedure '{call.TargetName}' is not defined.");
    }
}
