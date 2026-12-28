using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Evaluation;

/// <summary>An expression prepared for repeated evaluation: its variables are bound to where their values are kept.</summary>
public abstract class CompiledExpression
{
    public abstract double Value();
}

public partial class ExpressionEvaluatorVisitor
{
    private readonly Dictionary<ExpressionNode, CompiledExpression> _compiled = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The expression in a form that is fast to evaluate again and again, with the same results and errors as <see cref="Evaluate"/>.
    /// Call it once all functions and procedures are known.
    /// </summary>
    public CompiledExpression Compile(ExpressionNode node)
    {
        if (!_compiled.TryGetValue(node, out var compiled)) _compiled[node] = compiled = Build(node);
        return compiled;
    }

    private CompiledExpression Build(ExpressionNode node)
    {
        switch (node)
        {
            case NumberNode n:
                return new Constant(n.Value);
            case VariableNode v:
                return new Variable(this, _variableStore.Slot(v.Name));
            case ArrayAccessNode a when a.Indices.All(i => i is NumberNode):
                return new Variable(this, _variableStore.Slot(ResolveArrayName(a)));
            case UnaryOperationNode u:
                return u.Operator == UnaryOperator.Minus ? new Negative(Build(u.Operand)) : Build(u.Operand);
            case BinaryOperationNode b:
                switch (b.Operator)
                {
                    case BinaryOperator.Add: return new Sum(Build(b.Left), Build(b.Right));
                    case BinaryOperator.Subtract: return new Difference(Build(b.Left), Build(b.Right));
                    case BinaryOperator.Multiply: return new Product(Build(b.Left), Build(b.Right));
                    case BinaryOperator.Divide: return new Quotient(Build(b.Left), Build(b.Right), b);
                    case BinaryOperator.Power:
                        var x = Build(b.Left);
                        var y = Build(b.Right);
                        return y is Constant { Number: 2 } ? new Square(x) : new Power(x, y);
                }
                break;
            case FunctionCallNode f:
                if (BuildCall(f) is { } call) return call;
                break;
        }
        return new Walk(this, node);
    }

    private CompiledExpression? BuildCall(FunctionCallNode f)
    {
        string name = f.FunctionName;
        if (f is ComplexPartNode part) return new ComplexCall(this, part, part.Arguments.Select(Build).ToArray());
        if (SyntheticProcCalls.TryGetValue(name, out var output)) 
        {
            CompileAll(f.Arguments);
            return new ProcedureOutput(this, output.Proc, f.Arguments, output.OutputIndex);
        }
        if (SyntheticArrayProcCalls.ContainsKey(name) || Externals.ContainsKey(name)) return null;
        if (UserFunctions.TryGetValue(name, out var own))
        {
            if (TakenFirst.Contains(name)) return null;
            CompileAll(f.Arguments);
            return new UserCall(this, own, f.Arguments);
        }
        if (name.Equals("CONVERT", StringComparison.OrdinalIgnoreCase))
        {
            // The factor between two fixed units does not change. A text variable may.
            if (f.Arguments.Any(a => a is VariableNode v && (v.Name.EndsWith('$') || _variableStore.HasStringVariable(v.Name)) || a is FunctionCallNode)) return null;
            try { return new Constant(EvaluateFunctionCall(f)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }      // reported when it is evaluated
        }
        if (ThermophysicalProperties.IsPropertyFunction(name))
            return f.Arguments.Count > 1 && f.Arguments.Skip(1).All(a => a is NamedArgNode)
                ? new PropertyCall(this, f, f.Arguments.Skip(1).Select(a => ((NamedArgNode)a).Name).ToArray(), f.Arguments.Skip(1).Select(a => Build(((NamedArgNode)a).Value)).ToArray())
                : null;
        if (TableLookups.Contains(name))
        {
            CompileAll(f.Arguments.Where(a => a is BinaryOperationNode or UnaryOperationNode or FunctionCallNode));
            return new LookupCall(this, name.ToUpperInvariant(), f);
        }
        if (OwnFunctions.Contains(name) || TableAndFileFunctions.Contains(name) || f.Arguments.Any(a => a is ArrayRangeNode or NamedArgNode or StringLiteralNode)) return null;
        if (!_functionRegistry.HasFunction(name)) return null;
        var info = _functionRegistry.GetFunctionInfo(name);
        bool plain = info.Category is "Trig" or "Math" && name.ToUpperInvariant() is not ("INTEGRAL" or "INTEGRALVALUE" or "CONVERTTEMP" or "UNITSYSTEM");
        return plain ? new RegistryCall(this, name, f.Arguments.Select(Build).ToArray()) : null;
    }

    private void CompileAll(IEnumerable<ExpressionNode> arguments)
    {
        foreach (var a in arguments)
            if (a is not (NumberNode or StringLiteralNode or ArrayRangeNode)) Compile(a);
    }

    /// <summary>Names that mean the built-in function even when the model defines one of that name.</summary>
    private static readonly HashSet<string> TakenFirst = new(StringComparer.OrdinalIgnoreCase)
        { "Integral", "IntegralValue", "Convert", "ConvertTemp", "UnitSystem", "Sum", "Product", "StrLen", "StringLen", "StringPos", "StringVal", "StrToNum", "IsIdealGas" };

    private static readonly HashSet<string> TableLookups = new(StringComparer.OrdinalIgnoreCase)
        { "Lookup", "Interpolate", "Interpolate1", "Interpolate2", "Interpolate2D", "Interpolate2DM", "Differentiate", "NTableRuns", "NLookupRows", "NLookupCols", "TableValue", "NRows" };

    private sealed class LookupCall(ExpressionEvaluatorVisitor owner, string name, FunctionCallNode call) : CompiledExpression
    {
        public override double Value()
        {
            owner.Cancellation.ThrowIfCancellationRequested();
            return owner.EvaluateLookupCall(name, call);
        }
    }

    private sealed class UserCall(ExpressionEvaluatorVisitor owner, FunctionDefNode function, IReadOnlyList<ExpressionNode> args) : CompiledExpression
    {
        public override double Value()
        {
            owner.Cancellation.ThrowIfCancellationRequested();
            return owner.ExecuteUserFunction(function, args);
        }
    }

    private sealed class ProcedureOutput(ExpressionEvaluatorVisitor owner, ProcedureDefNode procedure, IReadOnlyList<ExpressionNode> args, int index) : CompiledExpression
    {
        public override double Value()
        {
            owner.Cancellation.ThrowIfCancellationRequested();
            return owner.CallOnce(procedure, args)[index];
        }
    }

    private sealed class Constant(double value) : CompiledExpression
    {
        public double Number => value;
        public override double Value() => value;
    }

    private sealed class Variable(ExpressionEvaluatorVisitor owner, VariableSlot slot) : CompiledExpression
    {
        public override double Value() => slot.IsKnown ? slot.Value : owner.ReadVariable(slot.Name);
    }

    private sealed class Negative(CompiledExpression x) : CompiledExpression
    {
        public override double Value() => -x.Value();
    }

    private sealed class Sum(CompiledExpression x, CompiledExpression y) : CompiledExpression
    {
        public override double Value() => x.Value() + y.Value();
    }

    private sealed class Difference(CompiledExpression x, CompiledExpression y) : CompiledExpression
    {
        public override double Value() => x.Value() - y.Value();
    }

    private sealed class Product(CompiledExpression x, CompiledExpression y) : CompiledExpression
    {
        public override double Value() => x.Value() * y.Value();
    }

    private sealed class Quotient(CompiledExpression x, CompiledExpression y, BinaryOperationNode source) : CompiledExpression
    {
        public override double Value()
        {
            double a = x.Value(), b = y.Value();
            return b != 0.0 ? a / b : throw DivisionByZero(source);
        }
    }

    private sealed class Power(CompiledExpression x, CompiledExpression y) : CompiledExpression
    {
        public override double Value() => Math.Pow(x.Value(), y.Value());
    }

    private sealed class Square(CompiledExpression x) : CompiledExpression
    {
        public override double Value() { double v = x.Value(); return v * v; }
    }

    private sealed class RegistryCall(ExpressionEvaluatorVisitor owner, string name, CompiledExpression[] args) : CompiledExpression
    {
        public override double Value()
        {
            owner.Cancellation.ThrowIfCancellationRequested();
            var values = new double[args.Length];
            for (int i = 0; i < args.Length; i++) values[i] = args[i].Value();
            return owner._functionRegistry.EvaluateFunction(name, values);
        }
    }

    private sealed class ComplexCall(ExpressionEvaluatorVisitor owner, ComplexPartNode part, CompiledExpression[] args) : CompiledExpression
    {
        public override double Value() => part.Value(Array.ConvertAll(args, a => a.Value()), owner._functionRegistry.UnitSystem);
    }

    private sealed class PropertyCall(ExpressionEvaluatorVisitor owner, FunctionCallNode call, string[] names, CompiledExpression[] args) : CompiledExpression
    {
        public override double Value()
        {
            owner.Cancellation.ThrowIfCancellationRequested();
            string fluid = owner.ExtractIdentifierOrString(call.Arguments[0]);
            var given = new Dictionary<string, double>(names.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Length; i++) given[names[i]] = args[i].Value();
            return ThermophysicalProperties.Evaluate(call.FunctionName, fluid, given, owner._functionRegistry.UnitSystem, owner.LookupTables);
        }
    }

    /// <summary>Everything that has no faster form.</summary>
    private sealed class Walk(ExpressionEvaluatorVisitor owner, ExpressionNode node) : CompiledExpression
    {
        public override double Value() => owner.Evaluate(node);
    }
}
