using System.Numerics;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// $Complex On: every variable X stands for X_r + i X_i, and every equation for one of the real and one of the imaginary parts, as in EES.
/// The two are ordinary equations of the model, so that loops, arrays, calls, tables, guesses and blocks work as they do in real models.
/// </summary>
internal sealed class ComplexMode
{
    private readonly HashSet<string> _units = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The variables that have two parts.</summary>
    public IReadOnlyCollection<string> Names => _names;

    /// <param name="unit">The letter for the square root of -1. The other of i and j means the same unless an equation gives it a value.</param>
    public ComplexMode(string unit, IReadOnlyCollection<StatementNode> statements)
    {
        _units.Add(unit);
        var equations = statements.OfType<EquationNode>().ToList();
        string other = unit.Equals("j", StringComparison.OrdinalIgnoreCase) ? "i" : "j";
        if (!equations.Any(e => e.LeftHandSide is VariableNode v && v.Name.Equals(other, StringComparison.OrdinalIgnoreCase))) _units.Add(other);
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in equations) { Collect(e.LeftHandSide, all); Collect(e.RightHandSide, all); }
        foreach (var c in statements.OfType<CallStatementNode>()) foreach (var a in c.Inputs.Concat(c.Outputs)) Collect(a, all);
        foreach (string name in all)
            _names.Add(SplitName(name)?.Base ?? name);
        _names.RemoveWhere(IsUnit);
    }

    /// <summary>X_r and X_i, and for an element X_r[1] and X_i[1].</summary>
    public static string Part(string name, bool imaginary)
    {
        int bracket = name.IndexOf('[');
        string suffix = imaginary ? "_i" : "_r";
        return bracket < 0 ? name + suffix : name[..bracket] + suffix + name[bracket..];
    }

    /// <summary>The variable that a name such as omega_i is a part of.</summary>
    private static (string Base, bool Imaginary)? SplitName(string name)
    {
        int end = name.IndexOf('[') is >= 0 and var b ? b : name.Length;
        if (end < 3 || name[end - 2] != '_' || name[end - 1] is not ('r' or 'R' or 'i' or 'I')) return null;
        return (name[..(end - 2)] + name[end..], name[end - 1] is 'i' or 'I');
    }

    private static readonly HashSet<string> RealValued = new(StringComparer.OrdinalIgnoreCase) { "Real", "Imag", "Magnitude", "Abs", "Angle", "AngleDeg", "AngleRad" };

    private static readonly Dictionary<string, Func<Complex, double, Complex>> Elementary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cis"] = (a, rad) => Complex.Exp(Complex.ImaginaryOne * a * rad), ["CisDeg"] = (a, _) => Complex.Exp(Complex.ImaginaryOne * a * (Math.PI / 180)), ["CisRad"] = (a, _) => Complex.Exp(Complex.ImaginaryOne * a),
        ["Real"] = (a, _) => a.Real, ["Imag"] = (a, _) => a.Imaginary, ["Magnitude"] = (a, _) => a.Magnitude, ["Abs"] = (a, _) => a.Magnitude, ["Conj"] = (a, _) => Complex.Conjugate(a),
        ["Angle"] = (a, rad) => a.Phase / rad, ["AngleDeg"] = (a, _) => a.Phase * 180 / Math.PI, ["AngleRad"] = (a, _) => a.Phase,
        ["Sqrt"] = (a, _) => Complex.Sqrt(a), ["Exp"] = (a, _) => Complex.Exp(a), ["Ln"] = (a, _) => Complex.Log(a), ["Log"] = (a, _) => Complex.Log(a), ["Log10"] = (a, _) => Complex.Log(a) / Math.Log(10),
        ["Sin"] = (a, rad) => Complex.Sin(a * rad), ["Cos"] = (a, rad) => Complex.Cos(a * rad), ["Tan"] = (a, rad) => Complex.Tan(a * rad),
        ["ArcSin"] = (a, rad) => Complex.Asin(a) / rad, ["ArcCos"] = (a, rad) => Complex.Acos(a) / rad, ["ArcTan"] = (a, rad) => Complex.Atan(a) / rad,
        ["Sinh"] = (a, _) => Complex.Sinh(a), ["Cosh"] = (a, _) => Complex.Cosh(a), ["Tanh"] = (a, _) => Complex.Tanh(a),
        ["ArcSinh"] = (a, _) => Complex.Log(a + Complex.Sqrt(a * a + 1)), ["ArcCosh"] = (a, _) => Complex.Log(a + Complex.Sqrt(a + 1) * Complex.Sqrt(a - 1)), ["ArcTanh"] = (a, _) => (Complex.Log(1 + a) - Complex.Log(1 - a)) / 2
    };

    // ------------------------------------------------------------------ equations

    public List<StatementNode> Split(IEnumerable<StatementNode> statements)
    {
        var result = new List<StatementNode>();
        foreach (var s in statements)
        {
            if (s is CallStatementNode call)
            {
                result.Add(new CallStatementNode(call.TargetName, call.Inputs.Select(ToReal).ToList(), call.Outputs.Select(ToReal).ToList()) { Line = call.Line });
                // What a procedure returns is real, unless the call asks for the parts by name.
                foreach (var v in call.Outputs.OfType<VariableNode>())
                    if (IsComplex(v)) result.Add(new EquationNode(new VariableNode(Part(v.Name, true)) { Line = call.Line }, new NumberNode(0) { Line = call.Line }) { Line = call.Line });
            }
            else if (s is not EquationNode eq || eq.LeftHandSide is VariableNode { Name: var text } && text.EndsWith('$')) result.Add(s);
            else
            {
                ExpressionNode left = eq.LeftHandSide, right = eq.RightHandSide;
                result.Add(new EquationNode(PartOf(left, false), PartOf(right, false)) { Line = eq.Line });
                if (!IsReal(left) || !IsReal(right)) result.Add(new EquationNode(PartOf(left, true), PartOf(right, true)) { Line = eq.Line });
            }
        }
        return result;
    }

    /// <summary>Convert(kJ/kg, m^2/s^2): the arguments are units, though they look like expressions.</summary>
    private static bool TakesUnits(FunctionCallNode f) => f.FunctionName.StartsWith("Convert", StringComparison.OrdinalIgnoreCase);
    private static bool IsSum(FunctionCallNode f) => f.FunctionName.ToUpperInvariant() is "SUM" or "AVERAGE" or "AVG" && f.Arguments.Any(a => a is ArrayRangeNode r && SplitName(r.BaseName) == null);
    private bool IsUnit(string name) => _units.Contains(name);
    private bool IsComplex(ExpressionNode e) => e is VariableNode v && !IsUnit(v.Name) && !v.Name.EndsWith('$') && !VariableStore.IsBuiltInConstant(v.Name) && SplitName(v.Name) == null;

    /// <summary>True when the value has no imaginary part whatever the variables are.</summary>
    private bool IsReal(ExpressionNode e) => e switch
    {
        NumberNode => true,
        VariableNode v => !IsUnit(v.Name) && !IsComplex(v),
        UnaryOperationNode u => IsReal(u.Operand),
        BinaryOperationNode { Operator: BinaryOperator.Power } p => IsReal(p.Left) && p.Right is NumberNode n && n.Value == Math.Floor(n.Value),
        BinaryOperationNode b => IsReal(b.Left) && IsReal(b.Right),
        FunctionCallNode f when f.FunctionName.Equals("If", StringComparison.OrdinalIgnoreCase) => f.Arguments.Skip(2).All(IsReal),
        FunctionCallNode f when IsSum(f) => false,
        FunctionCallNode f => RealValued.Contains(f.FunctionName) || !Elementary.ContainsKey(f.FunctionName),
        _ => true
    };

    /// <summary>One part of an expression, as an expression of real variables.</summary>
    private ExpressionNode PartOf(ExpressionNode e, bool imaginary)
    {
        if (e is VariableNode v && IsComplex(v)) return new VariableNode(Part(v.Name, imaginary)) { Line = v.Line };
        if (IsReal(e) && imaginary) return new NumberNode(0) { Line = e.Line };
        return imaginary || HasComplexPart(e) ? new ComplexPartNode(e, imaginary, this) { Line = e.Line } : ToReal(e);
    }

    /// <summary>True when complex numbers are needed on the way to the value.</summary>
    private bool HasComplexPart(ExpressionNode e) => e switch
    {
        VariableNode v => IsUnit(v.Name) || IsComplex(v),
        UnaryOperationNode u => HasComplexPart(u.Operand),
        BinaryOperationNode b => HasComplexPart(b.Left) || HasComplexPart(b.Right) || !IsReal(b),
        FunctionCallNode f when IsSum(f) => true,
        FunctionCallNode f when Elementary.ContainsKey(f.FunctionName) || f.FunctionName.Equals("If", StringComparison.OrdinalIgnoreCase) => !RealValued.Contains(f.FunctionName) || f.Arguments.Any(HasComplexPart),
        _ => false
    };

    /// <summary>The same expression with the real parts of its variables: for arguments of functions and procedures that take real numbers.</summary>
    private ExpressionNode ToReal(ExpressionNode e)
    {
        switch (e)
        {
            case VariableNode v when IsComplex(v): return new VariableNode(Part(v.Name, false)) { Line = v.Line };
            case NumberNode or StringLiteralNode or VariableNode: return e;
            case NamedArgNode n: return new NamedArgNode(n.Name, ToReal(n.Value)) { Line = n.Line };
            case ArrayRangeNode r: return new ArrayRangeNode(r.BaseName + (SplitName(r.BaseName) == null ? "_r" : ""), ToReal(r.Start), ToReal(r.End), r.PrefixIndices.Select(ToReal).ToList(), r.SuffixIndices.Select(ToReal).ToList()) { Line = r.Line };
            case IndexRangeNode i: return new IndexRangeNode(ToReal(i.Start), ToReal(i.End)) { Line = i.Line };
            case ArrayLiteralNode l: return new ArrayLiteralNode(l.Elements.Select(ToReal).ToList()) { Line = l.Line };
            case ArrayAccessNode a: return new ArrayAccessNode(a.BaseName + (SplitName(a.BaseName) == null ? "_r" : ""), a.Indices.Select(ToReal).ToList()) { Line = a.Line };
            case FunctionCallNode f when !Elementary.ContainsKey(f.FunctionName):
                int names = StatementExecutor.NamesAsArguments(f.FunctionName);
                return f.WithArguments(f.Arguments.Select((a, i) => i < names && (a is VariableNode || TakesUnits(f)) ? a : ToReal(a)).ToList());
            case BinaryOperationNode b when !HasComplexPart(b): return new BinaryOperationNode(ToReal(b.Left), b.Operator, ToReal(b.Right)) { Line = b.Line };
            case UnaryOperationNode u when !HasComplexPart(u): return new UnaryOperationNode(u.Operator, ToReal(u.Operand)) { Line = u.Line };
            default: return HasComplexPart(e) ? new ComplexPartNode(e, false, this) { Line = e.Line } : e is FunctionCallNode g ? g.WithArguments(g.Arguments.Select(ToReal).ToList()) : e;
        }
    }

    // ------------------------------------------------------------------ values

    public delegate Complex Rule(double[] values, UnitSystemConfig units);

    /// <summary>Turns an expression into a rule of complex arithmetic, and lists the real expressions whose values the rule needs.</summary>
    public Rule Compile(ExpressionNode e, List<ExpressionNode> needs)
    {
        int Need(ExpressionNode real) { needs.Add(real); return needs.Count - 1; }
        switch (e)
        {
            case NumberNode n: { Complex value = n.Value; return (_, _) => value; }
            case VariableNode v when IsUnit(v.Name): return (_, _) => Complex.ImaginaryOne;
            case VariableNode v when IsComplex(v):
            {
                int re = Need(new VariableNode(Part(v.Name, false)) { Line = v.Line }), im = Need(new VariableNode(Part(v.Name, true)) { Line = v.Line });
                return (x, _) => new Complex(x[re], x[im]);
            }
            case ArrayAccessNode a when SplitName(a.BaseName) == null:
            {
                var indices = a.Indices.Select(ToReal).ToList();
                int re = Need(new ArrayAccessNode(a.BaseName + "_r", indices) { Line = a.Line }), im = Need(new ArrayAccessNode(a.BaseName + "_i", indices) { Line = a.Line });
                return (x, _) => new Complex(x[re], x[im]);
            }
            case UnaryOperationNode u:
            {
                var operand = Compile(u.Operand, needs);
                return u.Operator == UnaryOperator.Minus ? (x, s) => Complex.Zero - operand(x, s) : operand; // not -z: its imaginary part would be -0, and ln(-1) then -πi
            }
            case BinaryOperationNode b:
            {
                Rule l = Compile(b.Left, needs), r = Compile(b.Right, needs);
                switch (b.Operator)
                {
                    case BinaryOperator.Add: return (x, s) => l(x, s) + r(x, s);
                    case BinaryOperator.Subtract: return (x, s) => l(x, s) - r(x, s);
                    case BinaryOperator.Multiply: return (x, s) => l(x, s) * r(x, s);
                    case BinaryOperator.Divide: return (x, s) => l(x, s) / r(x, s);
                    case BinaryOperator.Power: return (x, s) => Power(l(x, s), r(x, s));
                }
                break;
            }
            case FunctionCallNode f when f.FunctionName.Equals("If", StringComparison.OrdinalIgnoreCase) && f.Arguments.Count == 5:
            {
                var rules = f.Arguments.Select(a => Compile(a, needs)).ToArray();
                return (x, s) => rules[rules[0](x, s).Real.CompareTo(rules[1](x, s).Real) switch { < 0 => 2, 0 => 3, _ => 4 }](x, s);
            }
            case FunctionCallNode f when IsSum(f):
            {
                ExpressionNode Imaginary(ExpressionNode a) => a is ArrayRangeNode r && ToReal(r) is ArrayRangeNode real ? new ArrayRangeNode(r.BaseName + "_i", real.Start, real.End, real.PrefixIndices, real.SuffixIndices) { Line = r.Line } : PartOf(a, true);
                int re = Need(f.WithArguments(f.Arguments.Select(ToReal).ToList())), im = Need(f.WithArguments(f.Arguments.Select(Imaginary).ToList()));
                return (x, _) => new Complex(x[re], x[im]);
            }
            case FunctionCallNode f when f.Arguments.Count == 1 && Elementary.TryGetValue(f.FunctionName, out var function):
            {
                var argument = Compile(f.Arguments[0], needs);
                return (x, s) => function(argument(x, s), s.TrigInDegrees ? Math.PI / 180 : 1);
            }
        }
        int k = Need(ToReal(e));
        return (x, _) => x[k];
    }

    /// <summary>Whole powers are products, which keeps them exact and smooth at zero.</summary>
    private static Complex Power(Complex x, Complex y)
    {
        if (y.Imaginary == 0 && x.Imaginary == 0 && (x.Real >= 0 || y.Real == Math.Floor(y.Real))) return Math.Pow(x.Real, y.Real);
        if (y.Imaginary != 0 || y.Real != Math.Floor(y.Real) || Math.Abs(y.Real) > 64) return Complex.Pow(x, y);
        var product = Complex.One;
        for (int n = (int)Math.Abs(y.Real); n > 0; n >>= 1, x *= x) if ((n & 1) == 1) product *= x;
        return y.Real < 0 ? 1 / product : product;
    }

    private static void Collect(ExpressionNode e, HashSet<string> names)
    {
        switch (e)
        {
            case VariableNode v when !v.Name.EndsWith('$') && !VariableStore.IsBuiltInConstant(v.Name): names.Add(v.Name); break;
            case UnaryOperationNode u: Collect(u.Operand, names); break;
            case BinaryOperationNode b: Collect(b.Left, names); Collect(b.Right, names); break;
            case NamedArgNode n: Collect(n.Value, names); break;
            case FunctionCallNode f:
                int skip = StatementExecutor.NamesAsArguments(f.FunctionName);
                for (int i = 0; i < f.Arguments.Count; i++) if (i >= skip || f.Arguments[i] is not VariableNode && !TakesUnits(f)) Collect(f.Arguments[i], names);
                break;
        }
    }
}

/// <summary>The real or the imaginary part of an expression; its arguments are the real values that it is calculated from.</summary>
internal sealed class ComplexPartNode : FunctionCallNode
{
    private readonly ComplexMode.Rule _rule;
    private readonly ExpressionNode _expression;
    public bool Imaginary { get; }

    public ComplexPartNode(ExpressionNode expression, bool imaginary, ComplexMode mode) : base(imaginary ? "Imag" : "Real", new List<ExpressionNode>())
        => (_expression, Imaginary, _rule) = (expression, imaginary, mode.Compile(expression, Arguments));

    private ComplexPartNode(ComplexPartNode from, List<ExpressionNode> arguments) : base(from.FunctionName, arguments)
        => (_expression, Imaginary, _rule) = (from._expression, from.Imaginary, from._rule);

    public override FunctionCallNode WithArguments(List<ExpressionNode> arguments) => new ComplexPartNode(this, arguments) { Line = Line };

    public double Value(double[] values, UnitSystemConfig units) => _rule(values, units) is var z && Imaginary ? z.Imaginary : z.Real;

    public override string ToString() => $"{FunctionName}({_expression})";
}
