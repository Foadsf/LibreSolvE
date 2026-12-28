// LibreSolvE.Core/Evaluation/ExpressionEvaluatorVisitor.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;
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
public partial class ExpressionEvaluatorVisitor
{
    private readonly VariableStore _variableStore;
    private readonly FunctionRegistry _functionRegistry;
    private readonly StatementExecutor? _statementExecutor;
    private bool _warningsAsErrors;
    private bool _evaluationUsedNonExplicitVariable;

    internal Dictionary<string, External.ExternalRoutine> Externals { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FunctionDefNode> UserFunctions { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ProcedureDefNode> UserProcedures { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, SubprogramDefNode> Subprograms { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<CallStatementNode, Tuple<int, UnitCheckReport>> _subprogramUnitChecks = new(ReferenceEqualityComparer.Instance);
    private int _depth;
    public Dictionary<string, (ProcedureDefNode Proc, int OutputIndex)> SyntheticProcCalls { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (ProcedureDefNode Proc, string OutBaseName, int ArrayIndex)> SyntheticArrayProcCalls { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Calls, string Arguments, VariableStore CachedStore)> _procMaxCallsCache = new(StringComparer.OrdinalIgnoreCase);
    public LookupTableStore LookupTables { get; set; } = new();
    public string? BaseDirectory { get; set; }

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

    public System.Threading.CancellationToken Cancellation { get; set; }

    private double ReadVariable(string name)
    {
        if (!_variableStore.IsExplicitlySet(name) && !_variableStore.IsSolvedSet(name)) _evaluationUsedNonExplicitVariable = true;
        return _variableStore.GetVariable(name);
    }

    private readonly Dictionary<ArrayAccessNode, Dictionary<(int, int), VariableSlot>> _elements = new(ReferenceEqualityComparer.Instance);

    /// <summary>Where the array element is kept that the indices point at now.</summary>
    private VariableSlot SlotOf(ArrayAccessNode node)
    {
        if (!_forBody || node.Indices.Count > 2) return _variableStore.Slot(ResolveArrayName(node));
        var at = ((int)Math.Round(ValueOf(node.Indices[0])), node.Indices.Count == 2 ? (int)Math.Round(ValueOf(node.Indices[1])) : int.MinValue);
        if (!_elements.TryGetValue(node, out var known)) _elements[node] = known = new();
        if (!known.TryGetValue(at, out var slot)) known[at] = slot = _variableStore.Slot(ResolveArrayName(node));
        return slot;
    }

    private static DivideByZeroException DivisionByZero(BinaryOperationNode node) => new($"Division by zero evaluating {node.Left} / {node.Right}.");

    public double Evaluate(ExpressionNode node)
    {
        switch (node)
        {
            case NumberNode num:
                return num.Value;

            case VariableNode varNode:
                return ReadVariable(varNode.Name);

            case ArrayAccessNode arrNode:
            {
                var element = SlotOf(arrNode);
                return element.IsKnown ? element.Value : ReadVariable(element.Name);
            }

            case UnaryOperationNode unOp:
            {
                double v = Evaluate(unOp.Operand);
                return unOp.Operator == UnaryOperator.Minus ? -v : v;
            }

            case BinaryOperationNode binOp:
                return EvaluateBinaryOperation(binOp);

            case FunctionCallNode funcCall:
                Cancellation.ThrowIfCancellationRequested();
                return EvaluateFunctionCall(funcCall);

            case ComparisonNode cmp:
                return EvaluateCondition(cmp) ? 1.0 : 0.0;

            case LogicalBinaryNode logBin:
                return EvaluateCondition(logBin) ? 1.0 : 0.0;

            case LogicalNotNode logNot:
                return EvaluateCondition(logNot) ? 1.0 : 0.0;

            case StringLiteralNode text:
                throw new ArgumentException($"The text '{text.Value}' stands where a number is needed.");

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
                if (v.Name.EndsWith('$')) return TextConstant(v.Name) ?? throw new KeyNotFoundException($"The text variable {v.Name} has no value.");
                return v.Name;
            case ArrayAccessNode array when array.ToString().Contains("$["):
                string element = ResolveArrayName(array);
                return _variableStore.HasStringVariable(element) ? _variableStore.GetStringVariable(element) : throw new KeyNotFoundException($"The text variable {element} has no value.");
            case BinaryOperationNode b when b.Operator == BinaryOperator.Concat:
                return EvaluateString(b.Left) + EvaluateString(b.Right);
            case FunctionCallNode fn:
            {
                string n = fn.FunctionName.ToUpperInvariant();
                if (n.EndsWith('$') && UserFunctions.TryGetValue(fn.FunctionName, out var textFunction))
                    return ExecuteUserFunctionToStore(textFunction, fn.Arguments).GetStringVariable(textFunction.Name);
                if (SyntheticProcCalls.TryGetValue(fn.FunctionName, out var output))
                    return ExecuteUserProcedureToStore(output.Proc, fn.Arguments) is var results && results.HasStringVariable(output.Proc.Outputs[output.OutputIndex])
                        ? results.GetStringVariable(output.Proc.Outputs[output.OutputIndex])
                        : throw new InvalidOperationException($"{output.Proc.Name} does not set {output.Proc.Outputs[output.OutputIndex]}.");
                if (n is "LOOKUP$" or "TABLEVALUE$")
                {
                    if (fn.Arguments.Count is not (2 or 3)) throw new ArgumentException($"{fn.FunctionName} needs a table, a row and a column.");
                    int first = fn.Arguments.Count - 2;
                    return LookupTables.LookupText(first == 0 ? "Lookup 1" : ExtractIdentifierOrString(fn.Arguments[0]), Evaluate(fn.Arguments[first]), ExtractColumnRef(fn.Arguments[first + 1]));
                }
                if (n is "LOOKUPCOLNAME$" && fn.Arguments.Count == 2)
                    return LookupTables.ColumnName(ExtractIdentifierOrString(fn.Arguments[0]), (int)Math.Round(Evaluate(fn.Arguments[1])));
                if (n == "CONCAT$" && fn.Arguments.Count >= 2)
                    return string.Concat(fn.Arguments.Select(EvaluateString));
                if (n is "LOWER$" or "LOWERCASE$" && fn.Arguments.Count == 1)
                    return EvaluateString(fn.Arguments[0]).ToLowerInvariant();
                if (n is "UPPER$" or "UPPERCASE$" && fn.Arguments.Count == 1)
                    return EvaluateString(fn.Arguments[0]).ToUpperInvariant();
                if (n is "COPY$" or "SUBSTRING$" && fn.Arguments.Count is 2 or 3)
                {
                    string src = EvaluateString(fn.Arguments[0]);
                    int start1 = Math.Max(1, (int)Math.Round(Evaluate(fn.Arguments[1])));
                    int count = fn.Arguments.Count == 3 ? Math.Max(0, (int)Math.Round(Evaluate(fn.Arguments[2]))) : src.Length;
                    if (start1 - 1 >= src.Length) return string.Empty;
                    return src.Substring(start1 - 1, Math.Min(count, src.Length - (start1 - 1)));
                }
                if (n == "STRING$" && fn.Arguments.Count >= 1)
                    return Evaluate(fn.Arguments[0]).ToString("G6", CultureInfo.InvariantCulture);
                if (n == "UNITSYSTEM$" && fn.Arguments.Count >= 1)
                {
                    string q = ExtractIdentifierOrString(fn.Arguments[0]).Trim().ToLowerInvariant();
                    var us = _functionRegistry.UnitSystem;
                    if (q.StartsWith("temp")) return us.TemperatureUnit;
                    if (q.StartsWith("pres")) return us.PressureUnit;
                    if (q.StartsWith("ener")) return us.EnergyUnit;
                    if (q.StartsWith("mass") || q.StartsWith("mol")) return us.MassBasis;
                    if (q.StartsWith("trig") || q.StartsWith("ang")) return us.TrigInDegrees ? "Deg" : "Rad";
                    return us.IsSI ? "SI" : "Eng";
                }
                if (n == "FLUIDTYPE$" && fn.Arguments.Count >= 1)
                {
                    string fluid = ExtractIdentifierOrString(fn.Arguments[0]);
                    return ThermophysicalProperties.GetFluidTypeString(fluid);
                }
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
                if (TextFunction(n, fn.Arguments) is { } made) return made;
                if (n.EndsWith('$')) throw new KeyNotFoundException($"The text function {fn.FunctionName} is not defined. If it is part of an EES library, {UserlibLoader.Hint}");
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
                double l = ValueOf(cmp.Left);
                double r = ValueOf(cmp.Right);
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
        || (n is FunctionCallNode f && f.FunctionName.EndsWith('$') && !f.FunctionName.StartsWith("__", StringComparison.Ordinal))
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
                ? throw DivisionByZero(binOp)
                : leftVal / rightVal,
            BinaryOperator.Power => Math.Pow(leftVal, rightVal),
            _ => throw new NotImplementedException($"Operator '{binOp.Operator}' not implemented for numeric evaluation.")
        };
    }

    private double EvaluateFunctionCall(FunctionCallNode funcCall)
    {
        if (funcCall is ComplexPartNode part) return part.Value(part.Arguments.Select(Evaluate).ToArray(), _functionRegistry.UnitSystem);
        string fnUpper = funcCall.FunctionName.ToUpperInvariant();
        if (fnUpper == StatementExecutor.InnerIntegralFunction && _statementExecutor != null)
            return _statementExecutor.EvaluateInnerIntegral(funcCall.Arguments.Select(Evaluate).ToList());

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

        // 3. CONVERT('from', 'to') OR CONVERT(ft^2/s^2, Btu/lbm) OR CONVERT(U1$, U2$)
        if (fnUpper == "CONVERT")
        {
            if (funcCall.Arguments.Count != 2)
                throw new ArgumentException("CONVERT requires exactly 2 unit arguments.");
            string fromStr = ResolveUnitArg(funcCall.Arguments[0])
                ?? throw new ArgumentException("Invalid source unit in CONVERT.");
            string toStr = ResolveUnitArg(funcCall.Arguments[1])
                ?? throw new ArgumentException("Invalid target unit in CONVERT.");
            return DimensionalUnits.ConvertFactor(fromStr, toStr);
        }

        // 4. CONVERTTEMP('from', 'to', value) OR CONVERTTEMP(C, F, value) OR CONVERTTEMP(TU$, TCU$, val)
        if (fnUpper == "CONVERTTEMP")
        {
            if (funcCall.Arguments.Count != 3)
                throw new ArgumentException("CONVERTTEMP requires 3 arguments: (fromUnit, toUnit, value).");
            string fromStr = ResolveUnitArg(funcCall.Arguments[0])
                ?? throw new ArgumentException("Invalid source unit in CONVERTTEMP.");
            string toStr = ResolveUnitArg(funcCall.Arguments[1])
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

        // 7. String utility functions returning numbers (canonical EES StringLen, StringPos, StringVal)
        if (fnUpper is "STRLEN" or "STRINGLEN" && funcCall.Arguments.Count == 1)
            return EvaluateString(funcCall.Arguments[0]).Length;
        if (fnUpper == "STRINGPOS" && funcCall.Arguments.Count == 2)
        {
            string sub = EvaluateString(funcCall.Arguments[0]);
            string main = EvaluateString(funcCall.Arguments[1]);
            int idx = main.IndexOf(sub, StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? idx + 1 : 0; // EES 1-based index (0 if not found)
        }
        if (fnUpper is "STRINGVAL" or "STRTONUM" && funcCall.Arguments.Count == 1)
        {
            string s = EvaluateString(funcCall.Arguments[0]).Trim();
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        }

        // 8. Synthetic CALL procedure output dispatch (supports string & array-range inputs/outputs!)
        if (SyntheticProcCalls.TryGetValue(funcCall.FunctionName, out var synth))
        {
            return CallOnce(synth.Proc, funcCall.Arguments)[synth.OutputIndex];
        }
        if (SyntheticArrayProcCalls.TryGetValue(funcCall.FunctionName, out var arrSynth))
        {
            var localStore = ExecuteUserProcedureToStore(arrSynth.Proc, funcCall.Arguments);
            string elem = $"{arrSynth.OutBaseName}[{arrSynth.ArrayIndex}]";
            return localStore.HasVariable(elem) ? localStore.GetVariable(elem) : 0.0;
        }

        // 8a. EES fluid metadata predicate: IsIdealGas(Fluid$) -> 1 if ideal gas, 0 otherwise
        if (fnUpper == "ISIDEALGAS" && funcCall.Arguments.Count == 1)
            return ThermophysicalProperties.IdealGasCode(ExtractIdentifierOrString(funcCall.Arguments[0]));

        // 8b. User-defined FUNCTION (takes precedence over built-ins, matching EES shadowing rules e.g. ChemEq.EES)
        if (UserFunctions.TryGetValue(funcCall.FunctionName, out var userFn))
            return ExecuteUserFunction(userFn, funcCall.Arguments);

        // 8c. A function in a Windows DLL that was compiled for EES
        if (Externals.TryGetValue(funcCall.FunctionName, out var external)) return CallExternal(external, funcCall.Arguments, 1)[0];

        // 9. Thermophysical properties: Enthalpy(Water, T=100, P=101.325)
        if (ThermophysicalProperties.IsPropertyFunction(funcCall.FunctionName))
            return EvaluateThermophysicalCall(funcCall);

        // 9b. EES Solid-Liquid incompressible property functions: rho_('Iron', 25 [C]), cp_(mat$, T), k_(...), beta_(...), etc.
        if (IsSolidLiquidFunc(fnUpper) && funcCall.Arguments.Count >= 2)
            return EvaluateSolidLiquidCall(fnUpper, funcCall);

        // 9c. Built-in EES Heat Exchanger effectiveness-NTU library: HX(Type$, val, C1, C2, Mode$)
        if (fnUpper == "HX" && funcCall.Arguments.Count >= 4)
        {
            string hxType = ExtractIdentifierOrString(funcCall.Arguments[0]);
            double val = Evaluate(funcCall.Arguments[1]);
            double c1 = Evaluate(funcCall.Arguments[2]);
            double c2 = Evaluate(funcCall.Arguments[3]);
            string mode = funcCall.Arguments.Count >= 5 ? ExtractIdentifierOrString(funcCall.Arguments[4]) : "epsilon";
            return EesEngineeringLibrary.EvaluateHX(hxType, val, c1, c2, mode);
        }

        // 9c-2. String-taking Handbook functions (ITS-90 Thermocouples, Boiling/Condensation, Fouling, Emissivity, Diffusion)
        if (fnUpper == "VOLTTC" && funcCall.Arguments.Count == 2)
            return EesHandbookLibraries.VoltTC(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), _functionRegistry.UnitSystem);
        if (fnUpper == "TEMPTC" && funcCall.Arguments.Count == 2)
            return EesHandbookLibraries.TempTC(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), _functionRegistry.UnitSystem);
        if (fnUpper == "FOULINGFACTOR" && funcCall.Arguments.Count >= 1)
            return EesHandbookLibraries.FoulingFactor(ExtractIdentifierOrString(funcCall.Arguments[0]), _functionRegistry.UnitSystem);
        if (fnUpper == "EMISSIVITY" && funcCall.Arguments.Count >= 1)
{
            string surface = ExtractIdentifierOrString(funcCall.Arguments[0]);
            double? t = funcCall.Arguments.Count >= 2 ? Evaluate(funcCall.Arguments[1] is NamedArgNode named ? named.Value : funcCall.Arguments[1]) : null;
            if (t != null && IncompressibleTables.Find(surface, LookupTables) is { } table
                && IncompressibleTables.Evaluate("EMISSIVITY", table, ThermophysicalProperties.ToKelvin(t.Value, _functionRegistry.UnitSystem), null) is { } tabulated) return tabulated;
            return EesHandbookLibraries.Emissivity(surface);
        }
        if (fnUpper == "FULLER_DIFFUSION" && funcCall.Arguments.Count == 4)
            return EesHandbookLibraries.FullerDiffusion(ExtractIdentifierOrString(funcCall.Arguments[0]), ExtractIdentifierOrString(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), _functionRegistry.UnitSystem);
        if (fnUpper == "NUCLEATE_BOILING" && funcCall.Arguments.Count == 4)
            return EesHandbookLibraries.NucleateBoiling(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), _functionRegistry.UnitSystem);
        if (fnUpper == "NUCLEATE_BOILING" && funcCall.Arguments.Count == 5)
            return EesHandbookLibraries.NucleateBoilingFlux(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), Evaluate(funcCall.Arguments[4]), _functionRegistry.UnitSystem);
        if (fnUpper == "BOILING_CHF" && funcCall.Arguments.Count == 2)
            return EesHandbookLibraries.BoilingChf(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), _functionRegistry.UnitSystem);
        if (fnUpper == "CONDENSATION_VERTICAL_PLATE" && funcCall.Arguments.Count == 4)
            return EesHandbookLibraries.CondensationVerticalPlate(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), _functionRegistry.UnitSystem);
        if (fnUpper == "CONDENSATION_HORIZONTAL_TUBE" && funcCall.Arguments.Count == 4)
            return EesHandbookLibraries.CondensationHorizontalTube(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), _functionRegistry.UnitSystem);
        if (fnUpper == "K_SHARP_EDGED_PIPE_EXIT" && funcCall.Arguments.Count >= 1)
        {
            string reg = ExtractIdentifierOrString(funcCall.Arguments[0]).Trim().ToLowerInvariant();
            return reg.StartsWith("lam") ? 2.0 : 1.0;
        }

        // 9d. Built-in EES Userlib RK4(LowX, HighX, StepX, Y0) calling user-defined fRK4(x, y)
        if (fnUpper == "RK4" && funcCall.Arguments.Count == 4 && UserFunctions.TryGetValue("fRK4", out var frk4))
        {
            double x0 = Evaluate(funcCall.Arguments[0]);
            double xEnd = Evaluate(funcCall.Arguments[1]);
            double hStep = Evaluate(funcCall.Arguments[2]);
            double yVal = Evaluate(funcCall.Arguments[3]);
            if (Math.Abs(hStep) < 1e-12) hStep = (xEnd - x0) / 100.0;
            if ((xEnd - x0) * hStep < 0) hStep = -hStep;
            double EvalDeriv(double xv, double yv)
                => ExecuteUserFunction(frk4, new ExpressionNode[] { new NumberNode(xv), new NumberNode(yv) });
            double xCur = x0;
            double needed = Math.Ceiling(Math.Abs((xEnd - x0) / hStep));
            if (needed > 5_000_000) throw new InvalidOperationException($"RK4 with a step of {Math.Abs(hStep):G4} needs {needed:G3} steps, more than the 5,000,000 allowed. Use a larger step.");
            int steps = Math.Max(1, (int)needed);
            for (int s = 0; s < steps; s++)
            {
                double h = s == steps - 1 ? (xEnd - xCur) : hStep;
                if (Math.Abs(h) < 1e-15) break;
                double k1 = EvalDeriv(xCur, yVal);
                double k2 = EvalDeriv(xCur + 0.5 * h, yVal + 0.5 * h * k1);
                double k3 = EvalDeriv(xCur + 0.5 * h, yVal + 0.5 * h * k2);
                double k4 = EvalDeriv(xCur + h, yVal + h * k3);
                yVal += (h / 6.0) * (k1 + 2.0 * k2 + 2.0 * k3 + k4);
                xCur += h;
            }
            return yVal;
        }

        if (TableAndFileFunctions.Contains(fnUpper)) return EvaluateTableOrFileFunction(fnUpper, funcCall.Arguments);

        // 10. Lookup / Interpolate / Interpolate2D / Interpolate2DM / Differentiate / NTableRuns / NLookupRows / NLookupCols / TableValue / NRows / LookupCellEmpty / SumLookup
        if (fnUpper is "LOOKUP" or "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "INTERPOLATE2D" or "INTERPOLATE2DM"
            or "DIFFERENTIATE" or "NTABLERUNS" or "NLOOKUPROWS" or "NLOOKUPCOLS" or "LOOKUPROW"
            or "TABLEVALUE" or "NROWS" or "LOOKUPCELLEMPTY" or "LOOKUP$ROW" or "NLOOKUPCOLUMNS"
)
            return EvaluateLookupCall(fnUpper, funcCall);

        if (fnUpper.EndsWith("_LIBR") && OwnFunctions.Contains(fnUpper))
        {
            if (funcCall.Arguments.Count != 3) throw new ArgumentException($"{funcCall.FunctionName} needs the units, 'SI' or 'Eng', and two values.");
            return LithiumBromide.Function(fnUpper, EvaluateString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]));
        }

        // 11. Built-in functions (expanding any ArrayRangeNode like MAX(err[1..M]) or SUM(X[1..N]))
        var expandedArgs = new List<double>();
        foreach (var arg in funcCall.Arguments)
        {
            if (arg is ArrayRangeNode range)
            {
                foreach (string elemName in range.ElementNames(Evaluate))
                {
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

    /// <summary>Functions that this class evaluates itself and that are not in the function registry.</summary>
    private static readonly HashSet<string> OwnFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "alpha_", "beta_", "c_", "cp_", "E_", "h_", "k_", "mu_", "Pr_", "rho_", "s_", "u_", "v_", "AvgLookup", "P_LiBr", "T_LiBr", "X_LiBr", "H_LiBr", "V_LiBr", "Visc_LiBr", "Cond_LiBr", "Differentiate", "Interpolate", "Interpolate1", "Interpolate2", "Interpolate2D", "Interpolate2DM", "IsIdealGas",
        "Lookup", "Lookup$Row", "LookupCellEmpty", "LookupRow", "MaxLookup", "MinLookup", "NLookupCols", "NLookupColumns", "NLookupRows", "NRows", "NTableRuns", "RK4",
        "StringLen", "StringPos", "StringVal", "StrLen", "StrToNum", "SumLookup", "TableValue"
    };

    /// <summary>False for a call of a function that is defined nowhere.</summary>
    internal bool Knows(string function) => function.StartsWith("__", StringComparison.Ordinal) || function.EndsWith('$') || OwnFunctions.Contains(function) || TableAndFileFunctions.Contains(function)
        || _functionRegistry.HasFunction(function) || ThermophysicalProperties.IsPropertyFunction(function) || UserFunctions.ContainsKey(function) || Externals.ContainsKey(function);

    private static readonly Lazy<ExpressionEvaluatorVisitor> Bare = new(() => new ExpressionEvaluatorVisitor(new VariableStore(), new FunctionRegistry(), null));

    /// <summary>Whether LSE has this function or procedure without any library.</summary>
    internal static bool IsBuiltIn(string name)
    {
        lock (Bare) return Bare.Value.Knows(name) || BuiltinProcedureSpecs.ContainsKey(name) || name.ToUpperInvariant() is "NASA" or "NH3H2O" or "ERROR" or "WARNING" or "CURVEFIT1D";
    }

    /// <summary>The first argument may be a text; X[1..5] stands for five numbers.</summary>
    internal double[] CallExternal(External.ExternalRoutine routine, IReadOnlyList<ExpressionNode> arguments, int outputs)
    {
        string text = "";
        int first = 0;
        if (arguments.Count > 0 && IsTextArgument(arguments[0])) (text, first) = (EvaluateString(arguments[0]), 1);
        return routine.Call(text, Elements(arguments).Skip(first).Select(Evaluate).ToArray(), outputs, PropertyNotes.Add);
    }

    /// <summary>The arguments with every array range written out as its elements.</summary>
    private IReadOnlyList<ExpressionNode> Elements(IReadOnlyList<ExpressionNode> arguments) => !arguments.Any(a => a is ArrayRangeNode) ? arguments
        : arguments.SelectMany(a => a is ArrayRangeNode range ? range.ElementNames(Evaluate).Select(n => (ExpressionNode)new VariableNode(n) { Line = a.Line }) : new[] { a }).ToList();

    private void SetOutputs(IReadOnlyList<ExpressionNode> outputs, double[] values)
    {
        outputs = Elements(outputs);
        for (int i = 0; i < Math.Min(values.Length, outputs.Count); i++)
            if (outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, values[i]);
            else if (outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), values[i]);
    }

    /// <summary>The units that a routine tells for a call: one for each argument (none for the text), or for each output.</summary>
    internal string?[] UnitsOf(External.ExternalRoutine routine, IReadOnlyList<ExpressionNode> arguments, int outputs, bool ofOutputs)
    {
        int first = arguments.Count > 0 && IsTextArgument(arguments[0]) ? 1 : 0;
        string text = "";
        if (first == 1) try { text = EvaluateString(arguments[0]); } catch (InvalidOperationException) { }
        // Before the solution some are unknown. Those that choose the units, such as a code or a count, are given in the call.
        var inputs = arguments.Skip(first).Select(a => { try { return Evaluate(a); } catch (Exception unknown) when (unknown is not OperationCanceledException) { return 1.0; } }).ToArray();
        string?[] units = routine.Units(text, inputs, outputs, ofOutputs);
        return ofOutputs ? units : new string?[first].Concat(units).ToArray();
    }

    internal static bool IsTextArgument(ExpressionNode argument) => argument is StringLiteralNode || argument is VariableNode v && v.Name.EndsWith('$') || argument is FunctionCallNode f && f.FunctionName.EndsWith('$') || argument is BinaryOperationNode { Operator: BinaryOperator.Concat };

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
        return ThermophysicalProperties.Evaluate(funcCall.FunctionName, fluid, named, _functionRegistry.UnitSystem, LookupTables);
    }

    private double EvaluateLookupCall(string fnUpper, FunctionCallNode funcCall)
    {
        if (fnUpper is "NTABLERUNS" or "NROWS" or "NLOOKUPROWS")
        {
            string tbl = funcCall.Arguments.Count > 0 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup";
            return LookupTables.GetRowCount(tbl);
        }
        if (fnUpper == "LOOKUP$ROW")
        {
            if (funcCall.Arguments.Count != 3) throw new ArgumentException("Lookup$Row needs a table, a column and a text.");
            return LookupTables.FindRowByText(ExtractIdentifierOrString(funcCall.Arguments[0]), ExtractColumnRef(funcCall.Arguments[1]), ExtractIdentifierOrString(funcCall.Arguments[2]));
        }
        if (fnUpper is "NLOOKUPCOLS" or "NLOOKUPCOLUMNS")
        {
            string tbl = funcCall.Arguments.Count > 0 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup";
            return LookupTables.GetColCount(tbl);
        }
        if (fnUpper == "INTERPOLATE2DM" && funcCall.Arguments.Count >= 3)
        {
            string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
            double colKeyVal = ValueOf(funcCall.Arguments[1]);
            double rowKeyVal = ValueOf(funcCall.Arguments[2]);
            return LookupTables.Interpolate2DM(tbl, colKeyVal, rowKeyVal);
        }
        if (fnUpper == "INTERPOLATE2D" && funcCall.Arguments.Count >= 6)
        {
            // Canonical EES: Interpolate2D('Tbl', zCol, xCol, yCol, xCol=xVal, yCol=yVal)
            string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
            string zCol = ExtractIdentifierOrString(funcCall.Arguments[1]);
            string c1 = ExtractIdentifierOrString(funcCall.Arguments[2]);
            string c2 = ExtractIdentifierOrString(funcCall.Arguments[3]);
            if (funcCall.Arguments[4] is NamedArgNode na1 && funcCall.Arguments[5] is NamedArgNode na2)
            {
                double v1 = ValueOf(na1.Value);
                double v2 = ValueOf(na2.Value);
                bool inOrder = NamedColumn(na1.Name, c1, c2) == c1;
                double xVal = inOrder ? v1 : v2;
                double yVal = inOrder ? v2 : v1;
                return LookupTables.Interpolate2D(tbl, zCol, c1, c2, xVal, yVal, funcCall.Arguments.Count > 6 ? (int)ValueOf(funcCall.Arguments[6]) : 16);
            }
            return LookupTables.Interpolate2D(tbl, zCol, c1, c2, ValueOf(funcCall.Arguments[4]), ValueOf(funcCall.Arguments[5]));
        }
        if (fnUpper == "LOOKUPCELLEMPTY")
        {
            if (funcCall.Arguments.Count != 3) throw new ArgumentException("LookupCellEmpty needs a table, a row and a column.");
            // Despite its name, EES defines it as 0 for an empty cell and 1 for a cell with a value.
            return LookupTables.CellHasValue(ExtractIdentifierOrString(funcCall.Arguments[0]), ValueOf(funcCall.Arguments[1]), ExtractColumnRef(funcCall.Arguments[2])) ? 1 : 0;
        }
        if (fnUpper == "LOOKUPROW" && funcCall.Arguments.Count >= 3)
        {
            string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
            string col = ExtractColumnRef(funcCall.Arguments[1]);
            double val = ValueOf(funcCall.Arguments[2]);
            return LookupTables.FindRowByValue(tbl, col, val);
        }
        if (fnUpper == "TABLEVALUE")
        {
            if (funcCall.Arguments.Count == 2)
                return LookupTables.Lookup("Table 1", ValueOf(funcCall.Arguments[0]), ExtractColumnRef(funcCall.Arguments[1]));
            if (funcCall.Arguments.Count == 3)
                return LookupTables.Lookup(ExtractIdentifierOrString(funcCall.Arguments[0]), ValueOf(funcCall.Arguments[1]), ExtractColumnRef(funcCall.Arguments[2]));
        }
        if (fnUpper == "LOOKUP")
        {
            if (funcCall.Arguments.Count is not (2 or 3)) throw new ArgumentException("Lookup needs a table, a row and a column.");
            string tbl = funcCall.Arguments.Count == 3 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup 1";
            double row = ValueOf(funcCall.Arguments[^2]);
            return IsStringExpr(funcCall.Arguments[^1]) ? LookupTables.Lookup(tbl, row, ExtractColumnRef(funcCall.Arguments[^1])) : LookupTables.Lookup(tbl, row, ValueOf(funcCall.Arguments[^1]));
        }
        if (fnUpper is "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "DIFFERENTIATE")
        {
            int order = fnUpper == "INTERPOLATE1" ? 1 : fnUpper == "INTERPOLATE2" ? 2 : 3;
            bool deriv = fnUpper == "DIFFERENTIATE";
            if (funcCall.Arguments.Count >= 4 && funcCall.Arguments[3] is NamedArgNode na4)
            {
                string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string colA = ExtractIdentifierOrString(funcCall.Arguments[1]);
                string colB = ExtractIdentifierOrString(funcCall.Arguments[2]);
                double xVal = ValueOf(na4.Value);
                // Canonical EES: Interpolate('Tbl', 'Col1', 'Col2', Col1=val [, StartRow, EndRow])
                // The named argument specifies the independent X column; the OTHER column is the dependent Y column!
                string xCol = NamedColumn(na4.Name, colA, colB);
                string yCol = string.Equals(xCol, colA, StringComparison.OrdinalIgnoreCase) ? colB : colA;
                int? rStart = funcCall.Arguments.Count >= 5 ? (int)Math.Round(ValueOf(funcCall.Arguments[4])) : null;
                int? rEnd = funcCall.Arguments.Count >= 6 ? (int)Math.Round(ValueOf(funcCall.Arguments[5])) : null;
                return deriv
                    ? LookupTables.Differentiate(tbl, yCol, xCol, xVal, rStart, rEnd)
                    : LookupTables.Interpolate(tbl, yCol, xCol, xVal, order, rStart, rEnd);
            }
            if (funcCall.Arguments.Count >= 3 && funcCall.Arguments[2] is NamedArgNode na3)
            {
                string colA = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string colB = ExtractIdentifierOrString(funcCall.Arguments[1]);
                double xVal = ValueOf(na3.Value);
                string xCol = NamedColumn(na3.Name, colA, colB);
                string yCol = string.Equals(xCol, colA, StringComparison.OrdinalIgnoreCase) ? colB : colA;
                return deriv
                    ? LookupTables.Differentiate("Lookup 1", yCol, xCol, xVal)
                    : LookupTables.Interpolate("Lookup 1", yCol, xCol, xVal, order);
            }
        }
        throw new ArgumentException($"Invalid arguments to '{funcCall.FunctionName}'.");
    }

    /// <summary>Which of two columns the independent value of Interpolate names, as in T=300, or X$=300 where X$ holds the name.</summary>
    private string NamedColumn(string name, string first, string second)
    {
        if (_variableStore.HasStringVariable(name)) name = _variableStore.GetStringVariable(name);
        return name.Equals(first, StringComparison.OrdinalIgnoreCase) ? first : name.Equals(second, StringComparison.OrdinalIgnoreCase) ? second
            : throw new ArgumentException($"Interpolate has a value for '{name}', which is neither '{first}' nor '{second}'.");
    }

    private string ExtractColumnRef(ExpressionNode arg)
        => IsStringExpr(arg) ? EvaluateString(arg) : ((int)Math.Round(ValueOf(arg))).ToString(CultureInfo.InvariantCulture);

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

    private static bool IsSolidLiquidFunc(string fnUpper) => fnUpper is
        "RHO_" or "DENSITY_" or "C_" or "CP_" or "SPECHEAT_" or "K_" or "CONDUCTIVITY_" or
        "MU_" or "VISCOSITY_" or "ALPHA_" or "THERMALDIFFUSIVITY_" or "BETA_" or
        "PR_" or "PRANDTL_" or "V_" or "VOLUME_" or "H_" or "ENTHALPY_" or
        "S_" or "ENTROPY_" or "E_" or "U_" or "INTENERGY_";

    private double EvaluateSolidLiquidCall(string fnUpper, FunctionCallNode funcCall)
    {
        string mat = ExtractIdentifierOrString(funcCall.Arguments[0]);
        double T = Evaluate(funcCall.Arguments[1]);
        string propName = fnUpper switch
        {
            "RHO_" or "DENSITY_" => "Density",
            "C_" or "CP_" or "SPECHEAT_" => "Cp",
            "K_" or "CONDUCTIVITY_" => "Conductivity",
            "MU_" or "VISCOSITY_" => "Viscosity",
            "THERMALDIFFUSIVITY_" => "ThermalDiffusivity",
            "ALPHA_" or "BETA_" => "VolExpCoef",
            "E_" => "YoungsModulus",
            "PR_" or "PRANDTL_" => "Prandtl",
            "V_" or "VOLUME_" => "Volume",
            "H_" or "ENTHALPY_" => "Enthalpy",
            "S_" or "ENTROPY_" => "Entropy",
            "U_" or "INTENERGY_" => "IntEnergy",
            _ => "Density"
        };
        if (fnUpper is "U_" or "H_" or "S_" && !ThermophysicalProperties.HasAbsoluteEnergy(mat) && IncompressibleTables.Find(mat, LookupTables) == null) PropertyNotes.Add($"{funcCall.FunctionName}: the energy and entropy of solids and liquids count from 0 C; only differences can be compared with EES.");
        var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["T"] = T };
        double value = ThermophysicalProperties.Evaluate(propName, mat, named, _functionRegistry.UnitSystem, LookupTables);
        return fnUpper == "ALPHA_" ? value / 3 : value;     // EES's alpha_ is the linear expansion coefficient
    }

    // --- Procedural execution for user FUNCTION and PROCEDURE bodies ---

    private void ImportCommonVariables(IReadOnlyList<string> names, VariableStore localStore)
    {
        foreach (string v in names)
            if (v.EndsWith('$'))
            {
                if (Shared(v).HasStringVariable(v)) localStore.SetStringVariable(v, Shared(v).GetStringVariable(v));
            }
            else if (Shared(v).TryGetVariable(v, out double value)) localStore.SetVariable(v, value);
    }

    /// <summary>The variables of the main program while a body runs; null in the main program itself.</summary>
    private VariableStore? _main;

    /// <summary>Where a $Common variable has its value: in the main program, however deep the call.</summary>
    private VariableStore Shared(string name) => _main != null && (name.EndsWith('$') ? _main.HasStringVariable(name) : _main.TryGetVariable(name, out _)) ? _main : _variableStore;

    private Dictionary<string, IReadOnlyCollection<string>> _commonOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The $Common variables that a FUNCTION or PROCEDURE reads, itself or through what it calls.</summary>
    internal IReadOnlyCollection<string> CommonOf(string routine)
    {
        if (_commonOf.TryGetValue(routine, out var known)) return known;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Enter(string name)
        {
            if (!seen.Add(name)) return;
            foreach (var body in new[] { UserFunctions.GetValueOrDefault(name)?.Body, UserProcedures.GetValueOrDefault(name)?.Body, Subprograms.GetValueOrDefault(name)?.Body })
                if (body != null)
                {
                    names.UnionWith(AboutBody(body).CommonNames);
                    foreach (var s in body) In(s);
                }
        }
        void In(AstNode? node)
        {
            switch (node)
            {
                case FunctionCallNode f: Enter(f.FunctionName); foreach (var a in f.Arguments) In(a); break;
                case CallStatementNode c: Enter(c.TargetName); foreach (var a in c.Inputs) In(a); break;
                case BinaryOperationNode b: In(b.Left); In(b.Right); break;
                case UnaryOperationNode u: In(u.Operand); break;
                case NamedArgNode n: In(n.Value); break;
                case ComparisonNode c: In(c.Left); In(c.Right); break;
                case LogicalBinaryNode l: In(l.Left); In(l.Right); break;
                case LogicalNotNode n: In(n.Operand); break;
                case EquationNode e: In(e.LeftHandSide); In(e.RightHandSide); break;
                case AssignmentNode a: In(a.RightHandSide); break;
                case LookupAssignNode l: In(l.TargetCall); In(l.Value); break;
                case LabeledStatementNode l: In(l.Statement); break;
                case IfStatementNode i: In(i.Condition); foreach (var s in i.ThenBody.Concat(i.ElseBody)) In(s); break;
                case RepeatUntilNode r: In(r.Condition); foreach (var s in r.Body) In(s); break;
                case DuplicateNode d: foreach (var s in d.Body) In(s); break;
                case CaseStatementNode c: In(c.Selector); foreach (var s in c.Branches.SelectMany(b => b.Body)) In(s); break;
            }
        }
        Enter(routine);
        return _commonOf[routine] = names;
    }

    private void BindFormalArgument(VariableStore localStore, string paramName, ExpressionNode argExpr)
    {
        if (argExpr is ArrayRangeNode range)
        {
            // A row or column of a table is a list for the procedure: A[2,1..3] is x[1], x[2] and x[3] in it.
            if (range.SuffixIndices.All(x => x is not IndexRangeNode))
            {
                int idx = (int)Math.Round(Evaluate(range.Start));
                foreach (string srcName in range.ElementNames(Evaluate))
                {
                    if (_variableStore.TryGetVariable(srcName, out double v)) localStore.SetVariable($"{paramName}[{idx}]", v);
                    idx++;
                }
                if (range.PrefixIndices.Count + range.SuffixIndices.Count > 0) return;
            }
            // Also copy 2D elements matching prefix `baseName[` if present
            string prefix = range.BaseName + "[";
            foreach (var k in _variableStore.GetAllVariableNames())
            {
                if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.Contains(','))
                {
                    string dst = paramName + k[range.BaseName.Length..];
                    localStore.SetVariable(dst, _variableStore.GetVariable(k));
                }
            }
        }
        else if (paramName.EndsWith('$') || argExpr is StringLiteralNode)
        {
            localStore.SetStringVariable(paramName, EvaluateString(argExpr));
        }
        else
        {
            localStore.SetVariable(paramName, argExpr is NumberNode number ? number.Value : ValueOf(argExpr));
        }
    }

    public double ExecuteUserFunction(FunctionDefNode fn, IReadOnlyList<ExpressionNode> argExprs)
    {
        var store = ExecuteUserFunctionToStore(fn, argExprs);
        if (!store.HasVariable(fn.Name))
            throw new InvalidOperationException($"Function '{fn.Name}' completed without assigning a return value to '{fn.Name}'.");
        return store.GetVariable(fn.Name);
    }

    private VariableStore ExecuteUserFunctionToStore(FunctionDefNode fn, IReadOnlyList<ExpressionNode> argExprs)
    {
        if (argExprs.Count != fn.Parameters.Count)
            throw new ArgumentException($"Function '{fn.Name}' expects {fn.Parameters.Count} argument(s), got {argExprs.Count}.");

        return RunLimited("FUNCTION", fn.Name, fn.Body, fn.Parameters, argExprs);
    }

    private VariableStore ExecuteUserProcedureToStore(ProcedureDefNode proc, IReadOnlyList<ExpressionNode> inputExprs)
    {
        if (inputExprs.Count != proc.Inputs.Count)
            throw new ArgumentException($"Procedure '{proc.Name}' expects {proc.Inputs.Count} input(s), got {inputExprs.Count}.");

        return RunLimited("PROCEDURE", proc.Name, proc.Body, proc.Inputs, inputExprs);
    }

    private VariableStore RunLimited(string kind, string routine, List<StatementNode> body, IReadOnlyList<string> parameters, IReadOnlyList<ExpressionNode> inputExprs)
    {
        // $MaxCalls=N: after N evaluations the results are frozen. The outputs of one call are read one by one, so equal
        // arguments count once; this also makes them come from the same draw of Random().
        int maxCalls = AboutBody(body).MaxCalls;
        string callKey = "";
        if (maxCalls > 0)
        {
            callKey = string.Join("|", inputExprs.Select((e, i) => parameters[i].EndsWith('$') ? EvaluateString(e) : Evaluate(e).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
            if (_procMaxCallsCache.TryGetValue(routine, out var entry) && (entry.Calls >= maxCalls || entry.Arguments == callKey))
                return entry.CachedStore;
        }

        var localStore = RunBody(kind, routine, body, parameters, inputExprs, reuse: maxCalls == 0);
        if (maxCalls > 0)
        {
            int prev = _procMaxCallsCache.TryGetValue(routine, out var e) ? e.Calls : 0;
            _procMaxCallsCache[routine] = (prev + 1, callKey, localStore);
        }
        return localStore;
    }

    private readonly Dictionary<(ProcedureDefNode, string), double[]> _callResults = new();
    private HashSet<string>? _writers;
    private string[] _common = Array.Empty<string>();

    /// <summary>
    /// The outputs of a CALL are separate equations. This keeps the outputs of recent calls, so that reading six of them, or changing a
    /// variable the CALL does not depend on, does not run the procedure again.
    /// </summary>
    private double[] CallOnce(ProcedureDefNode proc, IReadOnlyList<ExpressionNode> inputs)
    {
        if (_writers == null) LearnWhatBodiesUse();
        if (PropertyNotes.Collecting || _writers!.Contains(proc.Name) || inputs.Any(a => a is ArrayRangeNode)) return ExecuteUserProcedure(proc, inputs);
        string key = string.Join("|", inputs.Select((a, i) => i < proc.Inputs.Count && proc.Inputs[i].EndsWith('$') ? EvaluateString(a) : BitConverter.DoubleToInt64Bits(ValueOf(a)).ToString("X")));
        // What a body can read besides its inputs: $Common variables, and the cells of tables.
        key += $"|{LookupTables.Changes}";
        foreach (string name in _common)
            key += name.EndsWith('$') ? "|" + (Shared(name).HasStringVariable(name) ? Shared(name).GetStringVariable(name) : "") : Shared(name).TryGetVariable(name, out double shared) ? "|" + BitConverter.DoubleToInt64Bits(shared).ToString("X") : "|";
        if (_callResults.TryGetValue((proc, key), out var known)) return known;
        if (_callResults.Count >= 256) _callResults.Clear();
        return _callResults[(proc, key)] = ExecuteUserProcedure(proc, inputs);
    }

    /// <summary>Finds the procedures that write to a table, themselves or through another one, and all $Common variables.</summary>
    private void LearnWhatBodiesUse()
    {
        var bodies = UserProcedures.Values.Select(p => (p.Name, p.Body)).Concat(Subprograms.Values.Select(s => (s.Name, s.Body))).ToList();
        _common = bodies.Select(b => b.Body).Concat(UserFunctions.Values.Select(f => f.Body)).SelectMany(b => AboutBody(b).CommonNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var writers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int before = -1; before != writers.Count;)
        {
            before = writers.Count;
            foreach (var (name, body) in bodies)
                if (Writes(body, writers)) writers.Add(name);
        }
        // A function can be called from any expression, so when one writes, every procedure may.
        if (UserFunctions.Values.Any(f => Writes(f.Body, writers))) writers.UnionWith(bodies.Select(b => b.Name));
        _writers = writers;
    }

    private static bool Writes(List<StatementNode> body, HashSet<string> writers) => body.Any(s => s switch
    {
        LookupAssignNode => true,
        CallStatementNode c => writers.Contains(c.TargetName),
        IfStatementNode i => Writes(i.ThenBody, writers) || Writes(i.ElseBody, writers),
        RepeatUntilNode r => Writes(r.Body, writers),
        DuplicateNode d => Writes(d.Body, writers),
        CaseStatementNode c => c.Branches.Any(b => Writes(b.Body, writers)),
        LabeledStatementNode l => Writes(new List<StatementNode> { l.Statement }, writers),
        _ => false
    });

    public double[] ExecuteUserProcedure(ProcedureDefNode proc, IReadOnlyList<ExpressionNode> inputExprs)
    {
        var localStore = ExecuteUserProcedureToStore(proc, inputExprs);

        var outputs = new double[proc.Outputs.Count];
        for (int i = 0; i < proc.Outputs.Count; i++)
        {
            string outName = proc.Outputs[i];
            if (outName.EndsWith('$'))
            {
                outputs[i] = 0.0;
                continue;
            }
            if (!localStore.HasVariable(outName))
                throw new InvalidOperationException($"Procedure '{proc.Name}' did not assign output '{outName}'.");
            outputs[i] = localStore.GetVariable(outName);
        }
        return outputs;
    }

    public double[] ExecuteUserProcedure(ProcedureDefNode proc, double[] inputVals)
    {
        if (inputVals.Length != proc.Inputs.Count)
            throw new ArgumentException($"Procedure '{proc.Name}' expects {proc.Inputs.Count} input(s), got {inputVals.Length}.");

        var localStore = RunBody("PROCEDURE", proc.Name, proc.Body, proc.Inputs, inputVals.Select(v => (ExpressionNode)new NumberNode(v)).ToList(), reuse: true);

        var outputs = new double[proc.Outputs.Count];
        for (int i = 0; i < proc.Outputs.Count; i++)
        {
            if (!localStore.HasVariable(proc.Outputs[i]))
                throw new InvalidOperationException($"Procedure '{proc.Name}' did not assign output '{proc.Outputs[i]}'.");
            outputs[i] = localStore.GetVariable(proc.Outputs[i]);
        }
        return outputs;
    }

    internal ExpressionEvaluatorVisitor CreateChildEvaluator(VariableStore localStore)
    {
        var child = new ExpressionEvaluatorVisitor(localStore, _functionRegistry, _statementExecutor, _warningsAsErrors)
        {
            Cancellation = Cancellation,
            LookupTables = LookupTables,
            BaseDirectory = BaseDirectory,
            UserFunctions = UserFunctions,
            Externals = Externals,
            UserProcedures = UserProcedures,
            SyntheticProcCalls = SyntheticProcCalls,
            SyntheticArrayProcCalls = SyntheticArrayProcCalls,
            Subprograms = Subprograms,
            _subprogramUnitChecks = _subprogramUnitChecks,
            _depth = _depth,
            _frames = _frames,
            _bodies = _bodies,
            _commonOf = _commonOf
        };
        return child;
    }

    /// <summary>An evaluator for equations that are solved inside a procedure body.</summary>
    internal ExpressionEvaluatorVisitor CreateSolvingEvaluator(VariableStore store, StatementExecutor executor)
        => new(store, _functionRegistry, executor, _warningsAsErrors)
        {
            Cancellation = Cancellation, LookupTables = LookupTables, BaseDirectory = BaseDirectory, UserFunctions = UserFunctions, Externals = Externals,
            UserProcedures = UserProcedures, Subprograms = Subprograms, _subprogramUnitChecks = _subprogramUnitChecks, _depth = _depth + 1, _main = _main ?? _variableStore, _bodies = _bodies, _commonOf = _commonOf
        };

    /// <summary>What the directives in a body say; read once.</summary>
    private sealed record BodyInfo(List<string> UnitDirectives, List<string> CommonNames, int MaxCalls);

    /// <summary>The variables of a FUNCTION or PROCEDURE and the evaluator for its body, kept for the next call.</summary>
    private sealed record Frame(VariableStore Store, ExpressionEvaluatorVisitor Evaluator);

    private Dictionary<List<StatementNode>, BodyInfo> _bodies = new(ReferenceEqualityComparer.Instance);
    private Dictionary<List<StatementNode>, Stack<Frame>> _frames = new(ReferenceEqualityComparer.Instance);
    private bool _forBody;

    private BodyInfo AboutBody(List<StatementNode> body)
    {
        if (_bodies.TryGetValue(body, out var info)) return info;
        var directives = body.OfType<DirectiveNode>().Select(d => d.Text.Trim()).ToList();
        int maxCalls = 0;
        foreach (string text in directives)
            if (System.Text.RegularExpressions.Regex.Match(text, @"^\$maxCalls\s*=?\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
                && int.TryParse(m.Groups[1].Value, out int limit) && limit > 0) maxCalls = limit;
        return _bodies[body] = new BodyInfo(directives.Where(d => d.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase)).ToList(),
            directives.Where(d => d.StartsWith("$Common", StringComparison.OrdinalIgnoreCase))
                .SelectMany(d => CommonName().Matches(d[7..])).SelectMany(CommonNamesOf).ToList(), maxCalls);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"([A-Za-z_][^\s,\[\]{}""]*)(?:\[([^\]]*)\])?")]
    private static partial System.Text.RegularExpressions.Regex CommonName();

    /// <summary>X, X[2], or every element of X[1..5] and M[1..2,1..3].</summary>
    private static IEnumerable<string> CommonNamesOf(System.Text.RegularExpressions.Match name)
    {
        if (!name.Groups[2].Success) return new[] { name.Value };
        IEnumerable<string> elements = new[] { "" };
        foreach (string index in name.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries))
        {
            var ends = index.Split("..", StringSplitOptions.TrimEntries);
            var here = ends.Length == 2 && int.TryParse(ends[0], out int from) && int.TryParse(ends[1], out int to) && to >= from ? Enumerable.Range(from, to - from + 1).Select(i => i.ToString()).ToArray() : new[] { index };
            elements = elements.SelectMany(e => here.Select(i => e.Length == 0 ? i : e + "," + i)).ToList();
        }
        return elements.Select(e => $"{name.Groups[1].Value}[{e}]");
    }

    /// <summary>
    /// Runs a FUNCTION or PROCEDURE body and returns its variables, which are valid until the next call. A $UnitSystem in the body applies
    /// to that body only; without one the caller's units apply.
    /// </summary>
    private VariableStore RunBody(string kind, string routine, List<StatementNode> body, IReadOnlyList<string> parameters, IReadOnlyList<ExpressionNode> arguments, bool reuse)
    {
        var info = AboutBody(body);
        if (!_frames.TryGetValue(body, out var idle)) _frames[body] = idle = new Stack<Frame>();
        if (!reuse || !idle.TryPop(out var frame))
        {
            var store = _variableStore.NewScope();
            frame = new Frame(store, CreateChildEvaluator(store));
            frame.Evaluator._forBody = true;
        }
        frame.Evaluator._at = null;
        try
        {
            frame.Store.Clear();
            frame.Store.UnitSystem = _variableStore.UnitSystem;
            frame.Evaluator.Cancellation = Cancellation;
            frame.Evaluator.LookupTables = LookupTables;
            frame.Evaluator._main = _main ?? _variableStore;
            frame.Evaluator._procMaxCallsCache.Clear();
            frame.Evaluator._callResults.Clear();

            ImportCommonVariables(info.CommonNames, frame.Store);
            // The run of the Parametric Table is the same in every body.
            foreach (string counter in new[] { "TableRun#", "Loop#" })
                if (_variableStore.TryGetVariable(counter, out double number)) frame.Store.SetVariable(counter, number);
            if (_variableStore.HasStringVariable("TableName$")) frame.Store.SetStringVariable("TableName$", _variableStore.GetStringVariable("TableName$"));
            for (int i = 0; i < parameters.Count; i++) BindFormalArgument(frame.Store, parameters[i], arguments[i]);

            if (info.UnitDirectives.Count == 0) { frame.Evaluator.ExecuteProceduralBlock(body); return frame.Store; }
            var callers = _functionRegistry.UnitSystem;
            var own = callers.Copy();
            foreach (string directive in info.UnitDirectives) own.ApplyDirective(directive);
            _functionRegistry.UnitSystem = frame.Store.UnitSystem = own;
            try { frame.Evaluator.ExecuteProceduralBlock(body); }
            finally { _functionRegistry.UnitSystem = callers; }
            return frame.Store;
        }
        catch (Exception ex) when (CallTrace.Note(ex, kind, routine, frame.Evaluator._at)) { throw; }
        finally { if (reuse) idle.Push(frame); }
    }

    /// <summary>The value of an expression; compiled when it is in a body, where it will be asked for again.</summary>
    private double ValueOf(ExpressionNode node)
        => _forBody ? Compile(node).Value() : _compiled.TryGetValue(node, out var compiled) ? compiled.Value() : Evaluate(node);

    private readonly Dictionary<List<StatementNode>, (StatementNode[] Statements, Dictionary<int, int> Labels)> _blocks = new(ReferenceEqualityComparer.Instance);

    /// <summary>The statements of a block without their labels, and where each label points.</summary>
    private (StatementNode[] Statements, Dictionary<int, int> Labels) BlockOf(List<StatementNode> statements)
    {
        if (_blocks.TryGetValue(statements, out var block)) return block;
        var labels = new Dictionary<int, int>();
        for (int i = 0; i < statements.Count; i++)
            if (statements[i] is LabeledStatementNode label) labels[label.Label] = i;
        return _blocks[statements] = (statements.Select(s => s is LabeledStatementNode label ? label.Statement : s).ToArray(), labels);
    }

    private void ExecuteProceduralBlock(List<StatementNode> statements)
    {
        int? unresolved = ExecuteBlock(statements);
        if (unresolved is { } label && label != ReturnFromBody) throw new InvalidOperationException($"GOTO target label {label} not found.");
    }

    private const int ReturnFromBody = int.MinValue;
    /// <summary>The statement of a body that is running, for the message of an error.</summary>
    private StatementNode? _at;

    /// <summary>
    /// Runs a block of a FUNCTION or PROCEDURE body. The result is null when it ran to its end, <see cref="ReturnFromBody"/> after a RETURN,
    /// or the label of a GOTO that points outside the block; the enclosing block deals with it.
    /// </summary>
    private int? ExecuteBlock(List<StatementNode> statements)
    {
        var (flat, labels) = BlockOf(statements);
        int pc = 0;
        int guard = 0;
        int? leave = null;

        // Runs an inner block and moves on: to the next statement, or to the label of its GOTO. False when this block must be left as well.
        bool Continue(List<StatementNode>? inner)
        {
            leave = inner == null ? null : ExecuteBlock(inner);
            if (leave == null) { pc++; return true; }
            if (leave == ReturnFromBody || !labels.TryGetValue(leave.Value, out int target)) return false;
            pc = target;
            return true;
        }
        const int MaxSteps = 100_000;

        while (pc < flat.Length)
        {
            _at = flat[pc];
            Cancellation.ThrowIfCancellationRequested();
            if (++guard > MaxSteps)
                throw new InvalidOperationException("Infinite loop detected in FUNCTION/PROCEDURE (exceeded 100,000 steps).");

            var s = flat[pc];
            switch (s)
            {
                case AssignmentNode assign:
                {
                    if (assign.Target is ArrayRangeNode range && assign.RightHandSide is ArrayLiteralNode lit)
                    {
                        int startIdx = (int)Math.Round(ValueOf(range.Start));
                        var prefVals = range.PrefixIndices.Select(p => (int)Math.Round(ValueOf(p))).ToList();
                        var suffVals = range.SuffixIndices.Select(sf => (int)Math.Round(ValueOf(sf))).ToList();
                        for (int idx = 0; idx < lit.Elements.Count; idx++)
                            _variableStore.SetVariable(range.FormatElementName(prefVals, startIdx + idx, suffVals), ValueOf(lit.Elements[idx]));
                    }
                    else if (assign.Target is VariableNode v && (v.Name.EndsWith('$') || v.Name.Contains("$[")))
                        _variableStore.SetStringVariable(v.Name, EvaluateString(assign.RightHandSide));
                    else if (assign.Target is ArrayAccessNode arr)
                    {
                        if (arr.BaseName.EndsWith('$')) _variableStore.SetStringVariable(ResolveArrayName(arr), EvaluateString(assign.RightHandSide));
                        else { var element = SlotOf(arr); _variableStore.SetGiven(element, ValueOf(assign.RightHandSide)); }
                    }
                    else
                        _variableStore.SetVariable(assign.Variable.Name, ValueOf(assign.RightHandSide));
                    pc++;
                    break;
                }

                case EquationNode procEq:
                {
                    // Inside FUNCTION/PROCEDURE bodies, EES permits '=' interchangeably with ':=' (e.g. Property_Calculator.EES, Diagram_window_sliders.EES)
                    if (procEq.LeftHandSide is VariableNode pv)
                    {
                        if (pv.Name.EndsWith('$') || pv.Name.Contains("$["))
                            _variableStore.SetStringVariable(pv.Name, EvaluateString(procEq.RightHandSide));
                        else
                            _variableStore.SetVariable(pv.Name, ValueOf(procEq.RightHandSide));
                    }
                    else if (procEq.LeftHandSide is ArrayAccessNode pa)
                    {
                        if (pa.BaseName.EndsWith('$')) _variableStore.SetStringVariable(ResolveArrayName(pa), EvaluateString(procEq.RightHandSide));
                        else { var element = SlotOf(pa); _variableStore.SetGiven(element, ValueOf(procEq.RightHandSide)); }
                    }
                    pc++;
                    break;
                }

                case CaseStatementNode caseStmt:
                {
                    bool isStr = caseStmt.Selector is StringLiteralNode ||
                                 (caseStmt.Selector is VariableNode cv && cv.Name.EndsWith('$'));
                    string selStr = isStr ? EvaluateString(caseStmt.Selector) : string.Empty;
                    double selNum = isStr ? 0.0 : ValueOf(caseStmt.Selector);

                    List<StatementNode>? matchedBody = null;
                    foreach (var br in caseStmt.Branches)
                    {
                        if (br.MatchValue == null)
                        {
                            matchedBody ??= br.Body;
                            continue;
                        }
                        bool hit = isStr
                            ? string.Equals(selStr, EvaluateString(br.MatchValue), StringComparison.OrdinalIgnoreCase)
                            : Math.Abs(selNum - ValueOf(br.MatchValue)) <= 1e-12 * Math.Max(1.0, Math.Abs(selNum));
                        if (hit)
                        {
                            matchedBody = br.Body;
                            break;
                        }
                    }
                    if (!Continue(matchedBody)) return leave;
                    break;
                }

                case LookupAssignNode la:
                {
                    if (la.TargetCall.Arguments.Count >= 3)
                    {
                        string tbl = ExtractIdentifierOrString(la.TargetCall.Arguments[0]);
                        double row = ValueOf(la.TargetCall.Arguments[1]);
                        string col = ExtractColumnRef(la.TargetCall.Arguments[2]);
                        LookupTables.SetCell(tbl, row, col, ValueOf(la.Value));
                    }
                    else if (la.TargetCall.Arguments.Count == 2)
                    {
                        double row = ValueOf(la.TargetCall.Arguments[0]);
                        string col = ExtractColumnRef(la.TargetCall.Arguments[1]);
                        LookupTables.SetCell("Lookup 1", row, col, ValueOf(la.Value));
                    }
                    pc++;
                    break;
                }
                case PrintStatementNode:
                    pc++;
                    break;

                case IfStatementNode ifStmt:
                {
                    if (!Continue(EvaluateCondition(ifStmt.Condition) ? ifStmt.ThenBody : ifStmt.ElseBody)) return leave;
                    break;
                }

                case RepeatUntilNode rep:
                {
                    int repGuard = 0, here = pc;
                    do
                    {
                        if (++repGuard > MaxSteps)
                            throw new InvalidOperationException("Infinite REPEAT..UNTIL loop detected.");
                        if (!Continue(rep.Body)) return leave;
                        if (pc != here + 1) break;       // a GOTO left the loop
                        pc = here;
                        Cancellation.ThrowIfCancellationRequested();
                    } while (!EvaluateCondition(rep.Condition));
                    if (pc == here) pc++;
                    break;
                }

                case DuplicateNode dup:
                {
                    int start = (int)Math.Round(ValueOf(dup.Start));
                    int end = (int)Math.Round(ValueOf(dup.End)), here = pc;
                    for (int i = start; i <= end; i++)
                    {
                        _variableStore.SetVariable(dup.IndexVar, i);
                        if (!Continue(dup.Body)) return leave;
                        if (pc != here + 1) break;
                        pc = here;
                    }
                    if (pc == here) pc++;
                    break;
                }

                case GotoStatementNode go:
                {
                    if (!labels.TryGetValue(go.TargetLabel, out int targetPc)) return go.TargetLabel;
                    pc = targetPc;
                    break;
                }

                case ReturnStatementNode:
                    return ReturnFromBody;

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
        return null;
    }

    /// <summary>
    /// The text of CALL ERROR and CALL WARNING. A format such as XXXF3 (fixed), XXXE4 (exponential) or XXXA3 (automatic) in the text stands
    /// for the value of the second argument.
    /// </summary>
    private string UserMessage(IReadOnlyList<ExpressionNode> args, string fallback)
    {
        if (args.Count == 0) return fallback;
        if (!IsStringExpr(args[0])) return $"{fallback} Value: {Evaluate(args[0]).ToString("G6", CultureInfo.InvariantCulture)}";
        string text = EvaluateString(args[0]).Replace("||", "\n");
        if (args.Count == 1) return text;
        return System.Text.RegularExpressions.Regex.Replace(text, @"XXX(?:([AEF])(\d+)|\$)?", m =>
        {
            if (IsStringExpr(args[1])) return EvaluateString(args[1]);
            double value = Evaluate(args[1]);
            string format = m.Groups[1].Value.ToUpperInvariant() switch { "F" => "F" + m.Groups[2].Value, "E" => "E" + m.Groups[2].Value, _ => "G6" };
            return value.ToString(format, CultureInfo.InvariantCulture);
        }, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private void ExecuteProceduralCall(CallStatementNode call)
    {
        if (string.Equals(call.TargetName, "ERROR", StringComparison.OrdinalIgnoreCase))
            throw new EesUserAbortException(UserMessage(call.Inputs, "Calculations halted by CALL ERROR."));
        if (string.Equals(call.TargetName, "WARNING", StringComparison.OrdinalIgnoreCase))
        {
            PropertyNotes.Add("Warning from the model: " + UserMessage(call.Inputs, "A parameter is out of range."));     // shown when it still holds at the solution
            return;
        }

        if (UserProcedures.TryGetValue(call.TargetName, out var proc))
        {
            var results = ExecuteUserProcedureToStore(proc, call.Inputs);
            for (int i = 0; i < Math.Min(proc.Outputs.Count, call.Outputs.Count); i++)
            {
                string formal = proc.Outputs[i];
                if (call.Outputs[i] is EmptyArgNode) continue;
                if (formal.EndsWith('$'))
                {
                    if (call.Outputs[i] is VariableNode text && results.HasStringVariable(formal)) _variableStore.SetStringVariable(text.Name, results.GetStringVariable(formal));
                    continue;
                }
                if (!results.HasVariable(formal)) throw new InvalidOperationException($"Procedure '{proc.Name}' did not assign output '{formal}'.");
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, results.GetVariable(formal));
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), results.GetVariable(formal));
            }
            return;
        }

        if (Subprograms.TryGetValue(call.TargetName, out var subprogram)) { SolveSubprogram(subprogram, call); return; }

        if (Externals.TryGetValue(call.TargetName, out var external))
        {
            SetOutputs(call.Outputs, CallExternal(external, call.Inputs, Elements(call.Outputs).Count));
            return;
        }

        if (PropertyProcedures.Expand(call) is { } properties)
        {
            var values = properties.Select(p => (p.Output, Value: Evaluate(p.Property))).ToList();
            foreach (var (output, value) in values)
                _variableStore.SetVariable(output is ArrayAccessNode a ? ResolveArrayName(a) : ((VariableNode)output).Name, value);
            return;
        }

        if (string.Equals(call.TargetName, "NASA", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 2)
        {
            string sp = ExtractIdentifierOrString(call.Inputs[0]);
            double tVal = Evaluate(call.Inputs[1]);
            var (cp, h, s) = EesEngineeringLibrary.EvaluateNasa(sp, tVal);
            SetOutputs(call.Outputs, new[] { cp, h, s });
            return;
        }

        if (string.Equals(call.TargetName, "NH3H2O", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 4)
        {
            int code = (int)Math.Round(Evaluate(call.Inputs[0]));
            double[] outs = AmmoniaWater.CallProcedure(
                code, Evaluate(call.Inputs[1]), Evaluate(call.Inputs[2]), Evaluate(call.Inputs[3]));
            SetOutputs(call.Outputs, outs);
            return;
        }

        if (TryEvaluateBuiltinProcedure(call.TargetName, Elements(call.Inputs), out double[] builtinOuts))
        {
            SetOutputs(call.Outputs, builtinOuts);
            return;
        }

        throw new KeyNotFoundException($"Procedure '{call.TargetName}' is not defined. If it is part of an EES library, {UserlibLoader.Hint}");
    }

    /// <summary>
    /// A CALL of a SUBPROGRAM or MODULE inside a FUNCTION or PROCEDURE. The equations of the main program do not contain it, so it is
    /// solved here as a model of its own, with the inputs known, and the outputs are assigned.
    /// </summary>
    private void SolveSubprogram(SubprogramDefNode sub, CallStatementNode call)
    {
        if (_depth >= 20) throw new InvalidOperationException($"Line {call.Line}: {sub.Name} calls itself.");
        var store = new VariableStore { UnitSystem = _functionRegistry.UnitSystem };
        ExpressionNode Given(ExpressionNode argument, int i)
        {
            if (argument is ArrayRangeNode range)
            {
                var names = range.ElementNames(Evaluate).ToList();
                for (int k = 0; k < names.Count; k++) store.SetVariable($"in{i}[{k + 1}]", _variableStore.GetVariable(names[k]));
                return new ArrayRangeNode($"in{i}", new NumberNode(1), new NumberNode(names.Count)) { Line = call.Line };
            }
            string name = IsTextArgument(argument) ? $"in{i}$" : $"in{i}";
            if (name.EndsWith('$')) store.SetStringVariable(name, EvaluateString(argument));
            else store.SetVariable(name, ValueOf(argument));
            return new VariableNode(name) { Line = call.Line };
        }
        var results = new List<(string To, string From)>();
        ExpressionNode Wanted(ExpressionNode argument, int i)
        {
            if (argument is EmptyArgNode) return argument;
            if (argument is ArrayRangeNode range)
            {
                int count = 0;
                foreach (string element in range.ElementNames(Evaluate)) results.Add((element, $"out{i}[{++count}]"));
                return new ArrayRangeNode($"out{i}", new NumberNode(1), new NumberNode(count)) { Line = call.Line };
            }
            string to = argument is ArrayAccessNode a ? ResolveArrayName(a) : argument is VariableNode v ? v.Name : throw new InvalidOperationException($"Line {call.Line}: an output of {sub.Name} has to be a variable.");
            string from = to.EndsWith('$') ? $"out{i}$" : $"out{i}";
            results.Add((to, from));
            return new VariableNode(from) { Line = call.Line };
        }
        var inputs = call.Inputs.Select(Given).ToList();
        var model = new EesFileNode();
        model.Statements.Add(new CallStatementNode(sub.Name, inputs, call.Outputs.Select(Wanted).ToList()) { Line = call.Line });
        ImportCommonVariables(Subprograms.Values.SelectMany(s => AboutBody(s.Body).CommonNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), store);
        foreach (string counter in new[] { "TableRun#", "Loop#" })
            if (_variableStore.TryGetVariable(counter, out double number)) store.SetVariable(counter, number);

        var settings = new SolverSettings { Cancellation = Cancellation };
        // A value that the variable already has is a good start, as with two calls for the two states of a valve.
        foreach (var (to, from) in results)
            if (_variableStore.TryGetVariable(to, out double before) && double.IsFinite(before) && before != 0) settings.SetGuessValue(from, before);
        var executor = new StatementExecutor(store, _functionRegistry, settings, this) { EarlierUnitCheck = _subprogramUnitChecks.GetValueOrDefault(call) };
        executor.Execute(model);
        if (executor.LastUnitReport != null) _subprogramUnitChecks.TryAdd(call, Tuple.Create(executor.ExpandedEquationCount, executor.LastUnitReport));
        if (!executor.SolveRemainingAlgebraicEquations() || executor.HasErrors)
            throw new InvalidOperationException($"{sub.Name} has no solution: {(executor.HasErrors ? string.Join("; ", executor.ExecutionErrors) : executor.LastSolveReport?.DiagnosticsMessage)}");
        foreach (var (to, from) in results)
            if (from.EndsWith('$')) _variableStore.SetStringVariable(to, store.GetStringVariable(from));
            else _variableStore.SetVariable(to, store.GetVariable(from));
    }

    internal static readonly Dictionary<string, (int MinInputs, int MaxOutputs, string[] ParamNames)> BuiltinProcedureSpecs =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Q_LiBr"]                 = (4, 5, new[] { "Units$", "H", "P", "Z" }),
            ["AB_PR"]                  = (3, 2, new[] { "Tr", "Pr", "w" }),
            ["AB_MIX_PR"]              = (5, 2, new[] { "N" }),
            ["PipeFlow"]               = (7, 6, new[] { "Fluid$", "T", "P", "m_dot", "D", "L", "RelRough" }),
            ["External_Flow_Plate"]    = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "L" }),
            ["External_Flow_Cylinder"] = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "D" }),
            ["External_Flow_Sphere"]   = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "D" }),
            ["FC_Plate_Vertical"]      = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "L" }),
            ["FC_Plate_Horizontal"]    = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "L" }),
            ["FC_Cylinder"]            = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "D" }),
            ["Tube_Bank_Flow"]         = (10, 3, new[] { "Fluid$", "T_i", "T_s", "P", "V_max", "D", "S_T", "S_L", "N_L", "Aligned$" }),
            ["PipeDimensions"]         = (2, 4, new[] { "Size", "Schedule$" }),
            ["Inertia_Rect"]           = (2, 4, new[] { "b", "h" }),
            ["Inertia_Circle"]         = (1, 4, new[] { "D" }),
            ["Inertia_HollowCircle"]   = (2, 4, new[] { "D_o", "D_i" }),
            ["Inertia_IBeam"]          = (4, 4, new[] { "b", "h", "t_f", "t_w" }),
            ["PYTHON"]                 = (1, 1000, new[] { "Script$" })
        };

    internal bool TryEvaluateBuiltinProcedure(string name, IReadOnlyList<ExpressionNode> inputs, out double[] outputs)
    {
        string key = (name ?? "").Trim().ToUpperInvariant();
        var u = _functionRegistry.UnitSystem;
        switch (key)
        {
            case "PYTHON" when inputs.Count >= 1:
            {
                string script = ExtractIdentifierOrString(inputs[0]);
                string strIn = "";
                var nums = new List<double>();
                for (int i = 1; i < inputs.Count; i++)
                {
                    if (inputs[i] is StringLiteralNode sl) strIn = sl.Value;
                    else if (inputs[i] is VariableNode vn && vn.Name.EndsWith('$')) strIn = EvaluateString(vn);
                    else nums.Add(Evaluate(inputs[i]));
                }
                outputs = EesHandbookLibraries.ExecutePythonCall(script, nums.ToArray(), strIn, BaseDirectory);
                return true;
            }
            case "Q_LIBR" when inputs.Count == 4:
                outputs = LithiumBromide.Procedure(EvaluateString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]), Evaluate(inputs[3]));
                return true;
            case "AB_PR" when inputs.Count == 3:
            {
                var (a, b) = CubicEquations.PengRobinson(Evaluate(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]));
                outputs = new[] { a, b };
                return true;
            }
            case "AB_MIX_PR" when inputs.Count >= 5:
            {
                var (a, b) = CubicEquations.PengRobinsonMixture(inputs.Select(Evaluate).ToArray());
                outputs = new[] { a, b };
                return true;
            }
            case "PIPEFLOW" when inputs.Count >= 7:
                outputs = EesHandbookLibraries.PipeFlow(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]), Evaluate(inputs[6]), u);
                return true;
            case "EXTERNAL_FLOW_PLATE" when inputs.Count >= 6:
                outputs = EesHandbookLibraries.ExternalFlowPlate(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]), u);
                return true;
            case "EXTERNAL_FLOW_CYLINDER" when inputs.Count >= 6:
                outputs = EesHandbookLibraries.ExternalFlowCylinder(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]), u);
                return true;
            case "EXTERNAL_FLOW_SPHERE" when inputs.Count >= 6:
                outputs = EesHandbookLibraries.ExternalFlowSphere(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]), u);
                return true;
            case "FC_PLATE_VERTICAL" when inputs.Count >= 5:
                outputs = EesHandbookLibraries.FreeConvPlateVertical(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), u);
                return true;
            case "FC_PLATE_HORIZONTAL" when inputs.Count >= 5:
                outputs = EesHandbookLibraries.FreeConvPlateHorizontal(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), u);
                return true;
            case "FC_CYLINDER" when inputs.Count >= 5:
                outputs = EesHandbookLibraries.FreeConvCylinder(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), u);
                return true;
            case "TUBE_BANK_FLOW" when inputs.Count >= 10:
                outputs = EesHandbookLibraries.TubeBankFlow(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]),
                    Evaluate(inputs[6]), Evaluate(inputs[7]), Evaluate(inputs[8]),
                    ExtractIdentifierOrString(inputs[9]), u);
                return true;
            case "PIPEDIMENSIONS" when inputs.Count >= 2:
                bool text = inputs[0] is StringLiteralNode || inputs[0] is VariableNode size && _variableStore.HasStringVariable(size.Name);
                outputs = EesHandbookLibraries.PipeDimensions(text ? EvaluateString(inputs[0]) : null, text ? 0 : Evaluate(inputs[0]), ExtractIdentifierOrString(inputs[1]), u);
                return true;
            case "INERTIA_RECT" when inputs.Count >= 2:
                outputs = EesHandbookLibraries.InertiaRect(Evaluate(inputs[0]), Evaluate(inputs[1]));
                return true;
            case "INERTIA_CIRCLE" when inputs.Count >= 1:
                outputs = EesHandbookLibraries.InertiaCircle(Evaluate(inputs[0]));
                return true;
            case "INERTIA_HOLLOWCIRCLE" when inputs.Count >= 2:
                outputs = EesHandbookLibraries.InertiaHollowCircle(Evaluate(inputs[0]), Evaluate(inputs[1]));
                return true;
            case "INERTIA_IBEAM" when inputs.Count >= 4:
                outputs = EesHandbookLibraries.InertiaIBeam(
                    Evaluate(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]), Evaluate(inputs[3]));
                return true;
            default:
                outputs = Array.Empty<double>();
                return false;
        }
    }

    private string? ResolveUnitArg(ExpressionNode arg)
    {
        if (arg is EmptyArgNode) return "-";
        if (arg is VariableNode v && v.Name.EndsWith('$') && _variableStore.HasStringVariable(v.Name))
            return _variableStore.GetStringVariable(v.Name);
        return UnitChecker.ExtractUnitArgText(arg);
    }
}
