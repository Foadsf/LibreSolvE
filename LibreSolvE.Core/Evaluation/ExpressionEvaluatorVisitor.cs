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
    public Dictionary<string, (ProcedureDefNode Proc, int OutputIndex)> SyntheticProcCalls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (ProcedureDefNode Proc, string OutBaseName, int ArrayIndex)> SyntheticArrayProcCalls { get; } = new(StringComparer.OrdinalIgnoreCase);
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
                Cancellation.ThrowIfCancellationRequested();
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
            var outs = ExecuteUserProcedure(synth.Proc, funcCall.Arguments);
            return outs[synth.OutputIndex];
        }
        if (SyntheticArrayProcCalls.TryGetValue(funcCall.FunctionName, out var arrSynth))
        {
            var localStore = ExecuteUserProcedureToStore(arrSynth.Proc, funcCall.Arguments);
            string elem = $"{arrSynth.OutBaseName}[{arrSynth.ArrayIndex}]";
            return localStore.HasVariable(elem) ? localStore.GetVariable(elem) : 0.0;
        }

        // 8a. EES fluid metadata predicate: IsIdealGas(Fluid$) -> 1 if ideal gas, 0 otherwise
        if (fnUpper == "ISIDEALGAS" && funcCall.Arguments.Count == 1)
            return ThermophysicalProperties.IsIdealGasFluid(ExtractIdentifierOrString(funcCall.Arguments[0])) ? 1.0 : 0.0;

        // 8b. User-defined FUNCTION (takes precedence over built-ins, matching EES shadowing rules e.g. ChemEq.EES)
        if (UserFunctions.TryGetValue(funcCall.FunctionName, out var userFn))
            return ExecuteUserFunction(userFn, funcCall.Arguments);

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
            return EesHandbookLibraries.FoulingFactor(ExtractIdentifierOrString(funcCall.Arguments[0]));
        if (fnUpper == "EMISSIVITY" && funcCall.Arguments.Count >= 1)
            return EesHandbookLibraries.Emissivity(ExtractIdentifierOrString(funcCall.Arguments[0]), funcCall.Arguments.Count >= 2 ? Evaluate(funcCall.Arguments[1]) : 300.0);
        if (fnUpper == "FULLER_DIFFUSION" && funcCall.Arguments.Count == 4)
            return EesHandbookLibraries.FullerDiffusion(ExtractIdentifierOrString(funcCall.Arguments[0]), ExtractIdentifierOrString(funcCall.Arguments[1]), Evaluate(funcCall.Arguments[2]), Evaluate(funcCall.Arguments[3]), _functionRegistry.UnitSystem);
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
            int steps = Math.Clamp((int)Math.Ceiling(Math.Abs((xEnd - x0) / hStep)), 1, 200_000);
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

        // 10. Lookup / Interpolate / Interpolate2D / Interpolate2DM / Differentiate / NTableRuns / NLookupRows / NLookupCols / TableValue / NRows / LookupCellEmpty / SumLookup
        if (fnUpper is "LOOKUP" or "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "INTERPOLATE2D" or "INTERPOLATE2DM"
            or "DIFFERENTIATE" or "NTABLERUNS" or "NLOOKUPROWS" or "NLOOKUPCOLS" or "LOOKUPROW" or "LOOKUPCOL"
            or "TABLEVALUE" or "NROWS" or "LOOKUPCELLEMPTY"
            or "SUMLOOKUP" or "MINLOOKUP" or "MAXLOOKUP" or "AVGLOOKUP")
            return EvaluateLookupCall(fnUpper, funcCall);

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
        if (fnUpper is "NTABLERUNS" or "NROWS" or "NLOOKUPROWS")
        {
            string tbl = funcCall.Arguments.Count > 0 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup";
            return LookupTables.GetRowCount(tbl);
        }
        if (fnUpper == "NLOOKUPCOLS")
        {
            string tbl = funcCall.Arguments.Count > 0 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup";
            return LookupTables.GetColCount(tbl);
        }
        if (fnUpper == "INTERPOLATE2DM" && funcCall.Arguments.Count >= 3)
        {
            string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
            double colKeyVal = Evaluate(funcCall.Arguments[1]);
            double rowKeyVal = Evaluate(funcCall.Arguments[2]);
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
                double v1 = Evaluate(na1.Value);
                double v2 = Evaluate(na2.Value);
                double xVal = string.Equals(na1.Name, c1, StringComparison.OrdinalIgnoreCase) ? v1 : v2;
                double yVal = string.Equals(na1.Name, c1, StringComparison.OrdinalIgnoreCase) ? v2 : v1;
                return LookupTables.Interpolate2D(tbl, zCol, c1, c2, xVal, yVal, funcCall.Arguments.Count > 6 ? (int)Evaluate(funcCall.Arguments[6]) : 16);
            }
            return LookupTables.Interpolate2D(tbl, zCol, c1, c2, Evaluate(funcCall.Arguments[4]), Evaluate(funcCall.Arguments[5]));
        }
        if (fnUpper == "LOOKUPCELLEMPTY")
        {
            if (funcCall.Arguments.Count != 3) throw new ArgumentException("LookupCellEmpty needs a table, a row and a column.");
            // Despite its name, EES defines it as 0 for an empty cell and 1 for a cell with a value.
            return LookupTables.CellHasValue(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), ExtractColumnRef(funcCall.Arguments[2])) ? 1 : 0;
        }
        if (fnUpper is "SUMLOOKUP" or "MINLOOKUP" or "MAXLOOKUP" or "AVGLOOKUP")
        {
            string op = fnUpper[..3];
            string tbl = funcCall.Arguments.Count >= 2 ? ExtractIdentifierOrString(funcCall.Arguments[0]) : "Lookup 1";
            string col = funcCall.Arguments.Count >= 2 ? ExtractColumnRef(funcCall.Arguments[1]) : ExtractColumnRef(funcCall.Arguments[0]);
            return LookupTables.AggregateColumn(tbl, col, op);
        }
        if (fnUpper == "LOOKUPROW" && funcCall.Arguments.Count >= 3)
        {
            string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
            string col = ExtractColumnRef(funcCall.Arguments[1]);
            double val = Evaluate(funcCall.Arguments[2]);
            return LookupTables.FindRowByValue(tbl, col, val);
        }
        if (fnUpper == "TABLEVALUE")
        {
            if (funcCall.Arguments.Count == 2)
                return LookupTables.Lookup("Table 1", Evaluate(funcCall.Arguments[0]), ExtractColumnRef(funcCall.Arguments[1]));
            if (funcCall.Arguments.Count == 3)
                return LookupTables.Lookup(ExtractIdentifierOrString(funcCall.Arguments[0]), Evaluate(funcCall.Arguments[1]), ExtractColumnRef(funcCall.Arguments[2]));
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
            if (funcCall.Arguments.Count >= 4 && funcCall.Arguments[3] is NamedArgNode na4)
            {
                string tbl = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string colA = ExtractIdentifierOrString(funcCall.Arguments[1]);
                string colB = ExtractIdentifierOrString(funcCall.Arguments[2]);
                double xVal = Evaluate(na4.Value);
                // Canonical EES: Interpolate('Tbl', 'Col1', 'Col2', Col1=val [, StartRow, EndRow])
                // The named argument specifies the independent X column; the OTHER column is the dependent Y column!
                string xCol = string.Equals(na4.Name, colA, StringComparison.OrdinalIgnoreCase) ? colA : colB;
                string yCol = string.Equals(xCol, colA, StringComparison.OrdinalIgnoreCase) ? colB : colA;
                int? rStart = funcCall.Arguments.Count >= 5 ? (int)Math.Round(Evaluate(funcCall.Arguments[4])) : null;
                int? rEnd = funcCall.Arguments.Count >= 6 ? (int)Math.Round(Evaluate(funcCall.Arguments[5])) : null;
                return deriv
                    ? LookupTables.Differentiate(tbl, yCol, xCol, xVal, rStart, rEnd)
                    : LookupTables.Interpolate(tbl, yCol, xCol, xVal, order, rStart, rEnd);
            }
            if (funcCall.Arguments.Count >= 3 && funcCall.Arguments[2] is NamedArgNode na3)
            {
                string colA = ExtractIdentifierOrString(funcCall.Arguments[0]);
                string colB = ExtractIdentifierOrString(funcCall.Arguments[1]);
                double xVal = Evaluate(na3.Value);
                string xCol = string.Equals(na3.Name, colA, StringComparison.OrdinalIgnoreCase) ? colA : colB;
                string yCol = string.Equals(xCol, colA, StringComparison.OrdinalIgnoreCase) ? colB : colA;
                return deriv
                    ? LookupTables.Differentiate("Lookup 1", yCol, xCol, xVal)
                    : LookupTables.Interpolate("Lookup 1", yCol, xCol, xVal, order);
            }
        }
        throw new ArgumentException($"Invalid arguments to '{funcCall.FunctionName}'.");
    }

    private string ExtractColumnRef(ExpressionNode arg)
        => IsStringExpr(arg) ? EvaluateString(arg) : ((int)Math.Round(Evaluate(arg))).ToString(CultureInfo.InvariantCulture);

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
        "RHO_" or "DENSITY_" or "CP_" or "SPECHEAT_" or "K_" or "CONDUCTIVITY_" or
        "MU_" or "VISCOSITY_" or "ALPHA_" or "THERMALDIFFUSIVITY_" or "BETA_" or
        "PR_" or "PRANDTL_" or "V_" or "VOLUME_" or "H_" or "ENTHALPY_" or
        "S_" or "ENTROPY_" or "E_" or "INTENERGY_";

    private double EvaluateSolidLiquidCall(string fnUpper, FunctionCallNode funcCall)
    {
        string mat = ExtractIdentifierOrString(funcCall.Arguments[0]);
        double T = Evaluate(funcCall.Arguments[1]);
        string propName = fnUpper switch
        {
            "RHO_" or "DENSITY_" => "Density",
            "CP_" or "SPECHEAT_" => "Cp",
            "K_" or "CONDUCTIVITY_" => "Conductivity",
            "MU_" or "VISCOSITY_" => "Viscosity",
            "ALPHA_" or "THERMALDIFFUSIVITY_" => "ThermalDiffusivity",
            "BETA_" => "VolExpCoef",
            "PR_" or "PRANDTL_" => "Prandtl",
            "V_" or "VOLUME_" => "Volume",
            "H_" or "ENTHALPY_" => "Enthalpy",
            "S_" or "ENTROPY_" => "Entropy",
            "E_" or "INTENERGY_" => "IntEnergy",
            _ => "Density"
        };
        var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["T"] = T };
        return ThermophysicalProperties.Evaluate(propName, mat, named, _functionRegistry.UnitSystem);
    }

    // --- Procedural execution for user FUNCTION and PROCEDURE bodies ---

    private void ImportCommonVariables(List<StatementNode> body, VariableStore localStore, List<string> commonNames)
    {
        foreach (var st in body)
        {
            if (st is DirectiveNode dn && dn.Text.TrimStart().StartsWith("$Common", StringComparison.OrdinalIgnoreCase))
            {
                string rest = dn.Text.TrimStart()[7..].Trim();
                foreach (var raw in rest.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string v = raw.Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    commonNames.Add(v);
                    if (v.EndsWith('$'))
                    {
                        if (_variableStore.HasStringVariable(v))
                            localStore.SetStringVariable(v, _variableStore.GetStringVariable(v));
                    }
                    else if (_variableStore.TryGetVariable(v, out double val))
                    {
                        localStore.SetVariable(v, val);
                    }
                }
            }
        }
    }

    private void BindFormalArgument(VariableStore localStore, string paramName, ExpressionNode argExpr)
    {
        if (argExpr is ArrayRangeNode range)
        {
            int s = (int)Math.Round(Evaluate(range.Start));
            int e = (int)Math.Round(Evaluate(range.End));
            for (int idx = s; idx <= e; idx++)
            {
                string srcName = $"{range.BaseName}[{idx}]";
                string dstName = $"{paramName}[{idx}]";
                if (_variableStore.TryGetVariable(srcName, out double v))
                    localStore.SetVariable(dstName, v);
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
            localStore.SetVariable(paramName, Evaluate(argExpr));
        }
    }

    public double ExecuteUserFunction(FunctionDefNode fn, IReadOnlyList<ExpressionNode> argExprs)
    {
        if (argExprs.Count != fn.Parameters.Count)
            throw new ArgumentException($"Function '{fn.Name}' expects {fn.Parameters.Count} argument(s), got {argExprs.Count}.");

        var localStore = _variableStore.NewScope();
        var commonNames = new List<string>();
        ImportCommonVariables(fn.Body, localStore, commonNames);

        for (int i = 0; i < fn.Parameters.Count; i++)
            BindFormalArgument(localStore, fn.Parameters[i], argExprs[i]);

        var localEval = CreateChildEvaluator(localStore);
        localEval.ExecuteProceduralBlock(fn.Body);

        if (!localStore.HasVariable(fn.Name))
            throw new InvalidOperationException($"Function '{fn.Name}' completed without assigning a return value to '{fn.Name}'.");
        return localStore.GetVariable(fn.Name);
    }

    private VariableStore ExecuteUserProcedureToStore(ProcedureDefNode proc, IReadOnlyList<ExpressionNode> inputExprs)
    {
        if (inputExprs.Count != proc.Inputs.Count)
            throw new ArgumentException($"Procedure '{proc.Name}' expects {proc.Inputs.Count} input(s), got {inputExprs.Count}.");

        // $MaxCalls=N: after N evaluations the results are frozen. The outputs of one call are read one by one, so equal
        // arguments count once; this also makes them come from the same draw of Random().
        int maxCalls = 0;
        foreach (var st in proc.Body)
        {
            if (st is DirectiveNode dn)
            {
                var m = System.Text.RegularExpressions.Regex.Match(dn.Text, @"^\$maxCalls\s*=?\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int mc) && mc > 0)
                    maxCalls = mc;
            }
        }
        string callKey = "";
        if (maxCalls > 0)
        {
            callKey = string.Join("|", inputExprs.Select((e, i) => proc.Inputs[i].EndsWith('$') ? EvaluateString(e) : Evaluate(e).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
            if (_procMaxCallsCache.TryGetValue(proc.Name, out var entry) && (entry.Calls >= maxCalls || entry.Arguments == callKey))
                return entry.CachedStore;
        }

        var localStore = _variableStore.NewScope();
        var commonNames = new List<string>();
        ImportCommonVariables(proc.Body, localStore, commonNames);

        for (int i = 0; i < proc.Inputs.Count; i++)
            BindFormalArgument(localStore, proc.Inputs[i], inputExprs[i]);

        var localEval = CreateChildEvaluator(localStore);
        localEval.ExecuteProceduralBlock(proc.Body);

        if (maxCalls > 0)
        {
            int prev = _procMaxCallsCache.TryGetValue(proc.Name, out var e) ? e.Calls : 0;
            _procMaxCallsCache[proc.Name] = (prev + 1, callKey, localStore);
        }
        return localStore;
    }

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

        var localStore = _variableStore.NewScope();
        var commonNames = new List<string>();
        ImportCommonVariables(proc.Body, localStore, commonNames);

        for (int i = 0; i < proc.Inputs.Count; i++)
            localStore.SetVariable(proc.Inputs[i], inputVals[i]);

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

    internal ExpressionEvaluatorVisitor CreateChildEvaluator(VariableStore localStore)
    {
        var child = new ExpressionEvaluatorVisitor(localStore, _functionRegistry, _statementExecutor, _warningsAsErrors)
        {
            Cancellation = Cancellation,
            LookupTables = LookupTables,
            BaseDirectory = BaseDirectory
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
                        int startIdx = (int)Math.Round(Evaluate(range.Start));
                        var prefVals = range.PrefixIndices.Select(p => (int)Math.Round(Evaluate(p))).ToList();
                        var suffVals = range.SuffixIndices.Select(sf => (int)Math.Round(Evaluate(sf))).ToList();
                        for (int idx = 0; idx < lit.Elements.Count; idx++)
                            _variableStore.SetVariable(range.FormatElementName(prefVals, startIdx + idx, suffVals), Evaluate(lit.Elements[idx]));
                    }
                    else if (assign.Target is VariableNode v && (v.Name.EndsWith('$') || v.Name.Contains("$[")))
                        _variableStore.SetStringVariable(v.Name, EvaluateString(assign.RightHandSide));
                    else if (assign.Target is ArrayAccessNode arr)
                    {
                        string an = ResolveArrayName(arr);
                        if (an.Contains("$[")) _variableStore.SetStringVariable(an, EvaluateString(assign.RightHandSide));
                        else _variableStore.SetVariable(an, Evaluate(assign.RightHandSide));
                    }
                    else
                        _variableStore.SetVariable(assign.Variable.Name, Evaluate(assign.RightHandSide));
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
                            _variableStore.SetVariable(pv.Name, Evaluate(procEq.RightHandSide));
                    }
                    else if (procEq.LeftHandSide is ArrayAccessNode pa)
                    {
                        string an = ResolveArrayName(pa);
                        if (an.Contains("$[")) _variableStore.SetStringVariable(an, EvaluateString(procEq.RightHandSide));
                        else _variableStore.SetVariable(an, Evaluate(procEq.RightHandSide));
                    }
                    pc++;
                    break;
                }

                case CaseStatementNode caseStmt:
                {
                    bool isStr = caseStmt.Selector is StringLiteralNode ||
                                 (caseStmt.Selector is VariableNode cv && cv.Name.EndsWith('$'));
                    string selStr = isStr ? EvaluateString(caseStmt.Selector) : string.Empty;
                    double selNum = isStr ? 0.0 : Evaluate(caseStmt.Selector);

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
                            : Math.Abs(selNum - Evaluate(br.MatchValue)) <= 1e-12 * Math.Max(1.0, Math.Abs(selNum));
                        if (hit)
                        {
                            matchedBody = br.Body;
                            break;
                        }
                    }
                    if (matchedBody != null && matchedBody.Count > 0)
                        ExecuteProceduralBlock(matchedBody);
                    pc++;
                    break;
                }

                case LookupAssignNode la:
                {
                    if (la.TargetCall.Arguments.Count >= 3)
                    {
                        string tbl = ExtractIdentifierOrString(la.TargetCall.Arguments[0]);
                        double row = Evaluate(la.TargetCall.Arguments[1]);
                        string col = ExtractColumnRef(la.TargetCall.Arguments[2]);
                        LookupTables.SetCell(tbl, row, col, Evaluate(la.Value));
                    }
                    else if (la.TargetCall.Arguments.Count == 2)
                    {
                        double row = Evaluate(la.TargetCall.Arguments[0]);
                        string col = ExtractColumnRef(la.TargetCall.Arguments[1]);
                        LookupTables.SetCell("Lookup 1", row, col, Evaluate(la.Value));
                    }
                    pc++;
                    break;
                }
                case PrintStatementNode:
                    pc++;
                    break;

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
                        Cancellation.ThrowIfCancellationRequested();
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

        if (string.Equals(call.TargetName, "NASA", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 2)
        {
            string sp = ExtractIdentifierOrString(call.Inputs[0]);
            double tVal = Evaluate(call.Inputs[1]);
            var (cp, h, s) = EesEngineeringLibrary.EvaluateNasa(sp, tVal, _functionRegistry.UnitSystem);
            double[] outs = { cp, h, s };
            for (int i = 0; i < Math.Min(outs.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, outs[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), outs[i]);
            }
            return;
        }

        if (string.Equals(call.TargetName, "NH3H2O", StringComparison.OrdinalIgnoreCase) && call.Inputs.Count >= 4)
        {
            int code = (int)Math.Round(Evaluate(call.Inputs[0]));
            double[] outs = AmmoniaWater.CallProcedure(
                code, Evaluate(call.Inputs[1]), Evaluate(call.Inputs[2]), Evaluate(call.Inputs[3]));
            for (int i = 0; i < Math.Min(outs.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, outs[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), outs[i]);
            }
            return;
        }

        if (TryEvaluateBuiltinProcedure(call.TargetName, call.Inputs, out double[] builtinOuts))
        {
            for (int i = 0; i < Math.Min(builtinOuts.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, builtinOuts[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), builtinOuts[i]);
            }
            return;
        }

        if (UserProcedures.TryGetValue(call.TargetName, out var proc))
        {
            double[] outVals = ExecuteUserProcedure(proc, call.Inputs);
            for (int i = 0; i < Math.Min(outVals.Length, call.Outputs.Count); i++)
            {
                if (call.Outputs[i] is VariableNode v) _variableStore.SetVariable(v.Name, outVals[i]);
                else if (call.Outputs[i] is ArrayAccessNode a) _variableStore.SetVariable(ResolveArrayName(a), outVals[i]);
            }
            return;
        }

        throw new KeyNotFoundException($"Procedure '{call.TargetName}' is not defined.");
    }

    internal static readonly Dictionary<string, (int MinInputs, int MaxOutputs, string[] ParamNames)> BuiltinProcedureSpecs =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["LiBrSSCflash"]           = (3, 5, new[] { "h", "P", "X" }),
            ["AB_PR"]                  = (4, 3, new[] { "T", "Tc", "Pc", "omega" }),
            ["AB_MIX_PR"]              = (6, 2, new[] { "y1", "a1", "a2", "b1", "b2", "k12" }),
            ["PipeFlow"]               = (7, 6, new[] { "Fluid$", "T", "P", "m_dot", "D", "L", "RelRough" }),
            ["External_Flow_Plate"]    = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "L" }),
            ["External_Flow_Cylinder"] = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "D" }),
            ["External_Flow_Sphere"]   = (6, 5, new[] { "Fluid$", "T_inf", "T_s", "P", "u_inf", "D" }),
            ["FC_Plate_Vertical"]      = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "L" }),
            ["FC_Plate_Horizontal"]    = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "L" }),
            ["FC_Cylinder"]            = (5, 3, new[] { "Fluid$", "T_s", "T_inf", "P", "D" }),
            ["Tube_Bank_Flow"]         = (10, 4, new[] { "Fluid$", "T_i", "T_s", "P", "V_max", "D", "S_T", "S_L", "N_L", "Aligned$" }),
            ["PipeDimensions"]         = (2, 3, new[] { "NPS$", "Schedule$" }),
            ["Inertia_Rect"]           = (2, 4, new[] { "b", "h" }),
            ["Inertia_Circle"]         = (1, 4, new[] { "D" }),
            ["Inertia_HollowCircle"]   = (2, 4, new[] { "D_o", "D_i" }),
            ["Inertia_IBeam"]          = (4, 4, new[] { "b", "h", "t_f", "t_w" }),
            ["CHX_geom_finned_tube"]   = (1, 7, new[] { "HX$" }),
            ["CHX_h_finned_tube"]      = (6, 1, new[] { "HX$", "m_dot", "A_fr", "Fluid$", "T", "P" }),
            ["CHX_DELTAp_finned_tube"] = (8, 1, new[] { "HX$", "m_dot", "A_fr", "L", "Fluid$", "T_in", "T_out", "P" }),
            ["PYTHON"]                 = (1, 16, new[] { "Script$" })
        };

    internal bool TryEvaluateBuiltinProcedure(string name, IReadOnlyList<ExpressionNode> inputs, out double[] outputs)
    {
        string key = (name ?? "").Trim().ToUpperInvariant();
        var u = _functionRegistry.UnitSystem;
        switch (key)
        {
            case "CHX_GEOM_FINNED_TUBE" when inputs.Count >= 1:
                outputs = EesHandbookLibraries.ChxGeomFinnedTube(ExtractIdentifierOrString(inputs[0]));
                return true;
            case "CHX_H_FINNED_TUBE" when inputs.Count >= 6:
                outputs = EesHandbookLibraries.ChxHFinnedTube(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    ExtractIdentifierOrString(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]), u);
                return true;
            case "CHX_DELTAP_FINNED_TUBE" when inputs.Count >= 8:
                outputs = EesHandbookLibraries.ChxDeltaPFinnedTube(
                    ExtractIdentifierOrString(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), ExtractIdentifierOrString(inputs[4]),
                    Evaluate(inputs[5]), Evaluate(inputs[6]), Evaluate(inputs[7]), u);
                return true;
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
            case "LIBRSSCFLASH" when inputs.Count >= 3:
                outputs = EesScientificDllParity.LiBrFlash(Evaluate(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]), u);
                return true;
            case "AB_PR" when inputs.Count >= 4:
            {
                var (a, b, dadt) = EesScientificDllParity.PengRobinsonAB(Evaluate(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]), Evaluate(inputs[3]));
                outputs = new[] { a, b, dadt };
                return true;
            }
            case "AB_MIX_PR" when inputs.Count >= 6:
            {
                var (am, bm) = EesScientificDllParity.PengRobinsonMixBinary(
                    Evaluate(inputs[0]), Evaluate(inputs[1]), Evaluate(inputs[2]),
                    Evaluate(inputs[3]), Evaluate(inputs[4]), Evaluate(inputs[5]));
                outputs = new[] { am, bm };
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
                outputs = EesHandbookLibraries.PipeDimensions(
                    ExtractIdentifierOrString(inputs[0]), ExtractIdentifierOrString(inputs[1]), u);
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
