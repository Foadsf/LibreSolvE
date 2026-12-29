using System.Globalization;
using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Formatting;

/// <summary>A formula as it is written by hand: fractions, roots, indices and accents.</summary>
public abstract record MathNode;
public sealed record MathRow(IReadOnlyList<MathNode> Parts) : MathNode;
public enum MathFont { Upright, Italic, Unit, Note, Heading, Keyword }
public sealed record MathText(string Text, MathFont Font = MathFont.Upright) : MathNode;
public sealed record MathSpace(double Width) : MathNode;
public sealed record MathFraction(MathNode Above, MathNode Below) : MathNode;
public sealed record MathScript(MathNode Base, MathNode? Below, MathNode? Above) : MathNode;
public sealed record MathRoot(MathNode Inner) : MathNode;
/// <param name="Bracket">( or | or [.</param>
public sealed record MathFence(MathNode Inner, char Bracket = '(') : MathNode;
/// <summary>An integral, sum or product with its limits.</summary>
public sealed record MathOperator(string Sign, MathNode? From, MathNode? To) : MathNode;
/// <param name="Mark">dot, ddot, bar, hat or tilde.</param>
public sealed record MathAccent(MathNode Inner, string Mark) : MathNode;

/// <summary>Turns parsed equations into <see cref="MathNode"/>s, in the notation of EES's Formatted Equations window.</summary>
public static class MathNotation
{
    private static readonly Dictionary<string, string> Greek = new(StringComparer.Ordinal)
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["rho"] = "ρ", ["sigma"] = "σ", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["GAMMA"] = "Γ", ["DELTA"] = "Δ", ["THETA"] = "Θ", ["LAMBDA"] = "Λ", ["XI"] = "Ξ", ["PI"] = "Π", ["SIGMA"] = "Σ", ["PHI"] = "Φ", ["PSI"] = "Ψ", ["OMEGA"] = "Ω", ["infinity"] = "∞", ["INFINITY"] = "∞"
    };
    internal static readonly Dictionary<string, string> LatexOfGreek = Greek.GroupBy(g => g.Value).ToDictionary(g => g.Key, g => g.Key == "∞" ? "\\infty" : "\\" + (char.IsUpper(g.First().Key[0]) ? g.First().Key[0] + g.First().Key[1..].ToLowerInvariant() : g.First().Key == "epsilon" ? "varepsilon" : g.First().Key));

    private static string GreekOr(string word) => Greek.TryGetValue(word, out var g) || Greek.TryGetValue(word.ToLowerInvariant(), out g) ? g : word;

    /// <summary>m_dot_1 is an m with a dot and the index 1, DELTAT_lm a Δ before T, X|o an X with a small o above.</summary>
    public static MathNode Name(string name, IReadOnlyList<MathNode>? indices = null)
    {
        string upper = "";
        int bar = name.IndexOf('|');
        if (bar > 0)
        {
            int end = name.IndexOf('_', bar);
            string mark = end < 0 ? name[(bar + 1)..] : name[(bar + 1)..end];
            upper = mark.ToLowerInvariant() switch { "star" => "*", "plus" => "+", "minus" => "−", "o" => "o", _ => mark };
            name = name[..bar] + (end < 0 ? "" : name[end..]);
        }
        var words = name.Split('_');
        string first = words[0];
        var below = new List<MathNode>();
        var marks = new List<string>();
        foreach (string word in words.Skip(1))
        {
            string low = word.ToLowerInvariant();
            if (low is "dot" or "ddot" or "bar" or "hat" or "tilde") marks.Add(low);
            else if (low == "infinity") Below(new MathText("∞"));
            else if (word.Length > 0) Below(new MathText(GreekOr(word), word.Length == 1 && char.IsLetter(word[0]) ? MathFont.Italic : MathFont.Upright));
        }
        void Below(MathNode part)
        {
            if (below.Count > 0) below.Add(new MathText(","));
            below.Add(part);
        }
        foreach (MathNode index in indices ?? Array.Empty<MathNode>()) Below(index);

        string delta = "";
        if (first.StartsWith("DELTA", StringComparison.OrdinalIgnoreCase) && first.Length > 5) (delta, first) = ("Δ", first[5..]);
        string letters = GreekOr(first);
        MathNode node = new MathText(letters, letters.Length == 1 && (letters[0] < 0x80 || char.IsLower(letters[0])) ? MathFont.Italic : MathFont.Upright);
        foreach (string mark in marks) node = new MathAccent(node, mark);
        if (delta.Length > 0) node = new MathRow(new[] { new MathText(delta), node });
        return below.Count == 0 && upper.Length == 0 ? node
            : new MathScript(node, below.Count == 0 ? null : below.Count == 1 ? below[0] : new MathRow(below), upper.Length == 0 ? null : new MathText(upper));
    }

    /// <summary>A name as the solver keeps it, with its array index: h[2,3] is an h with the indices 2 and 3.</summary>
    public static MathNode OfName(string name)
    {
        int bracket = name.IndexOf('[');
        return bracket > 0 && name.EndsWith(']') ? Name(name[..bracket], name[(bracket + 1)..^1].Split(',').Select(i => (MathNode)new MathText(i.Trim())).ToList()) : Name(name);
    }

    private static MathRow Row(params MathNode[] parts) => new(parts);
    private static MathText Word(string text) => new(text);
    private static readonly MathText Comma = new(", ");

    private static MathNode List(IEnumerable<ExpressionNode> items)
    {
        var parts = new List<MathNode>();
        foreach (ExpressionNode item in items)
        {
            if (parts.Count > 0) parts.Add(Comma);
            parts.Add(Of(item));
        }
        return new MathRow(parts);
    }

    private static MathNode Number(double value)
    {
        string text = value.ToString("G10", CultureInfo.InvariantCulture).Replace('-', '−');
        int e = text.IndexOf('E');
        if (e < 0) return Word(text);
        string mantissa = text[..e], exponent = text[(e + 1)..].TrimStart('+');
        exponent = exponent.StartsWith('−') ? "−" + exponent[1..].TrimStart('0') : exponent.TrimStart('0');
        var power = new MathScript(Word("10"), null, Word(exponent));
        return mantissa == "1" ? power : Row(Word(mantissa + " × "), power);
    }

    private static int Precedence(ExpressionNode node) => node switch
    {
        LogicalBinaryNode => 0,
        ComparisonNode => 1,
        BinaryOperationNode { Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Concat } => 2,
        UnaryOperationNode => 2,
        BinaryOperationNode { Operator: BinaryOperator.Multiply } => 3,
        BinaryOperationNode { Operator: BinaryOperator.Divide } => 4, // a bar holds it together
        NumberNode { Value: < 0 } => 2,
        BinaryOperationNode => 5,
        _ => 6
    };

    private static MathNode Within(ExpressionNode node, int least) => Precedence(node) < least ? new MathFence(Of(node)) : Of(node);

    /// <summary>What carries an exponent: a fraction or a product needs brackets, a name does not.</summary>
    private static MathNode Raised(ExpressionNode node, MathNode exponent) => new MathScript(Within(node, 6), null, exponent);

    public static MathNode Of(ExpressionNode node)
    {
        switch (node)
        {
            case NumberNode n:
                return string.IsNullOrEmpty(n.UnitAnnotation) ? Number(n.Value) : Row(Number(n.Value), new MathSpace(0.25), new MathText($"[{n.UnitAnnotation}]", MathFont.Unit));
            case VariableNode v:
                return Name(v.Name);
            case StringLiteralNode s:
                return Word($"'{s.Value}'");
            case ArrayAccessNode a:
                return Name(a.BaseName, a.Indices.Select(Of).ToList());
            case ArrayRangeNode r:
                static MathNode Range(ExpressionNode from, ExpressionNode to) => Row(Of(from), Word(".."), Of(to));
                return Name(r.BaseName, r.PrefixIndices.Select(Of).Append(Range(r.Start, r.End)).Concat(r.SuffixIndices.Select(x => x is IndexRangeNode more ? Range(more.Start, more.End) : Of(x))).ToList());
            case NamedArgNode named:
                return Row(Name(named.Name), Word(" = "), Of(named.Value));
            case UnaryOperationNode u:
                return Row(Word(u.Operator == UnaryOperator.Minus ? "−" : "+"), Within(u.Operand, 3));
            case ComparisonNode c:
                return Row(Of(c.Left), Word(c.Operator switch { ComparisonOperator.Equal => " = ", ComparisonOperator.NotEqual => " ≠ ", ComparisonOperator.Less => " < ", ComparisonOperator.Greater => " > ", ComparisonOperator.LessOrEqual => " ≤ ", _ => " ≥ " }), Of(c.Right));
            case LogicalBinaryNode l:
                return Row(new MathFence(Of(l.Left)), new MathText(l.Operator == LogicalOperator.And ? " and " : " or ", MathFont.Keyword), new MathFence(Of(l.Right)));
            case BinaryOperationNode b:
                return b.Operator switch
                {
                    BinaryOperator.Divide => new MathFraction(Of(b.Left), Of(b.Right)),
                    BinaryOperator.Power => Raised(b.Left, Of(b.Right)),
                    BinaryOperator.Multiply => Row(b.Left is UnaryOperationNode ? Of(b.Left) : Within(b.Left, 3), Word(" · "), Within(b.Right, 3)),
                    BinaryOperator.Subtract => Row(Within(b.Left, 2), Word(" − "), Within(b.Right, 3)),
                    BinaryOperator.Concat => Row(Of(b.Left), Word(" ‖ "), Of(b.Right)),
                    _ => Row(Within(b.Left, 2), Word(" + "), b.Right is UnaryOperationNode ? new MathFence(Of(b.Right)) : Within(b.Right, 2))
                };
            case FunctionCallNode f:
                return Call(f);
            default:
                return Word(node.ToString() ?? "");
        }
    }

    private static MathNode Call(FunctionCallNode f)
    {
        var a = f.Arguments;
        MathNode Partial(string sign, MathNode? of, params MathNode[] by) => new MathFraction(of == null ? Word(sign) : Row(Word(sign), of), Row(by));
        switch (f.FunctionName.ToUpperInvariant())
        {
            case "SQRT" when a.Count == 1: return new MathRoot(Of(a[0]));
            case "ABS" when a.Count == 1: return new MathFence(Of(a[0]), '|');
            case "EXP" when a.Count == 1 && !Tall(a[0]): return new MathScript(Word("e"), null, Of(a[0]));
            case "INTEGRAL" when a.Count >= 4:
                return Row(new MathOperator("∫", Of(a[2]), Of(a[3])), Within(a[0], 3), new MathSpace(0.2), Word("d"), Of(a[1]));
            case "INTEGRAL" when a.Count >= 2:
                return Row(new MathOperator("∫", null, null), Within(a[0], 3), new MathSpace(0.2), Word("d"), Of(a[1]));
            case "SUM" or "PRODUCT" when a.Count >= 3 && a[1] is NamedArgNode from:
                return Row(new MathOperator(f.FunctionName.Equals("SUM", StringComparison.OrdinalIgnoreCase) ? "∑" : "∏", Row(Name(from.Name), Word(" = "), Of(from.Value)), Of(a[2])), Within(a[0], 3));
            case "PD" when a.Count == 2: return Partial("∂", Of(a[0]), Word("∂"), Of(a[1]));
            case "PD" when a.Count == 3 && a[2] is NumberNode order:
                MathNode power = Number(order.Value);
                return new MathFraction(Row(new MathScript(Word("∂"), null, power), Of(a[0])), Row(Word("∂"), new MathScript(Of(a[1]), null, power)));
            case "PD" when a.Count == 3: return new MathFraction(Row(new MathScript(Word("∂"), null, Word("2")), Of(a[0])), Row(Word("∂"), Of(a[1]), Word(" ∂"), Of(a[2])));
            case "LAP" when a.Count == 1: return Row(new MathScript(Word("∇"), null, Word("2")), Within(a[0], 5));
            case "DIV" when a.Count >= 3: return Row(Partial("∂", null, Word("∂"), Of(a[2])), new MathFence(Row(Within(a[0], 3), Word(" · "), Partial("∂", Of(a[1]), Word("∂"), Of(a[2])))));
            case "DIV_GRAD" when a.Count >= 2: return Row(Word("∇ · "), new MathFence(Row(Within(a[0], 3), Word(" ∇"), Within(a[1], 5))));
            default: return Row(Word(f.FunctionName), new MathFence(List(a)));
        }
    }

    private static bool Tall(ExpressionNode node) => node is BinaryOperationNode { Operator: BinaryOperator.Divide } || node is BinaryOperationNode b && (Tall(b.Left) || Tall(b.Right)) || node is UnaryOperationNode u && Tall(u.Operand);

    /// <summary>One line of the window: a formula, or a comment.</summary>
    /// <param name="Line">Of the equations it comes from, counted from 1.</param>
    public sealed record Entry(int Line, int Indent, MathNode? Formula, string? Note, bool Heading);

    /// <summary>The equations and the comments between them, in the order of the text.</summary>
    /// <param name="text">What the user wrote.</param>
    /// <param name="expanded">The text that was parsed, with included files in it.</param>
    public static List<Entry> Of(EesFileNode file, string text, string? expanded = null, bool withNotes = true, bool withUnits = true)
    {
        var source = Parsing.SourceLines.Of(expanded ?? text);
        var entries = new List<Entry>();
        void Add(AstNode at, int indent, MathNode formula) => entries.Add(new Entry(source?.Own(at.Line) ?? at.Line, indent, withUnits ? formula : WithoutUnits(formula), null, false));
        MathText Key(string word) => new(word, MathFont.Keyword);
        MathNode Names(IEnumerable<string> names)
        {
            var parts = new List<MathNode>();
            foreach (string name in names) { if (parts.Count > 0) parts.Add(Comma); parts.Add(Name(name)); }
            return new MathRow(parts);
        }
        void Body(IEnumerable<StatementNode> body, int indent) { foreach (StatementNode s in body) Statement(s, indent); }
        void Definition(AstNode at, string kind, string name, IEnumerable<string> inputs, IReadOnlyCollection<string>? outputs, IEnumerable<StatementNode> body, int indent)
        {
            var head = new List<MathNode> { Names(inputs) };
            if (outputs is { Count: > 0 }) { head.Add(Word(" : ")); head.Add(Names(outputs)); }
            Add(at, indent, Row(Key(kind + " "), Word(name), new MathFence(new MathRow(head))));
            Body(body, indent + 1);
            entries.Add(new Entry(entries[^1].Line, indent, Row(Key("end "), Word(name)), null, false));
        }
        void Statement(StatementNode s, int indent)
        {
            switch (s)
            {
                case EquationNode e: Add(e, indent, Row(Of(e.LeftHandSide), Word(" = "), Of(e.RightHandSide))); break;
                case AssignmentNode a: Add(a, indent, Row(Of(a.Target), Word(" := "), Of(a.RightHandSide))); break;
                case CallStatementNode c:
                    Add(c, indent, Row(Key("call "), Word(c.TargetName), new MathFence(c.Outputs.Count > 0 ? Row(List(c.Inputs), Word(" : "), List(c.Outputs)) : List(c.Inputs))));
                    break;
                case DuplicateNode d:
                    MathNode range = Row(new MathSpace(1.5), Word("("), Key("for "), Name(d.IndexVar), Word(" = "), Of(d.Start), Key(" to "), Of(d.End), Word(")"));
                    if (d.Body.All(b => b is EquationNode))
                        foreach (var e in d.Body.Cast<EquationNode>()) Add(e, indent, Row(Of(e.LeftHandSide), Word(" = "), Of(e.RightHandSide), range));
                    else { Add(d, indent, Row(Key("for "), Name(d.IndexVar), Word(" = "), Of(d.Start), Key(" to "), Of(d.End))); Body(d.Body, indent + 1); }
                    break;
                case IfStatementNode i:
                    Add(i, indent, Row(Key("if "), new MathFence(Of(i.Condition)), Key(" then")));
                    Body(i.ThenBody, indent + 1);
                    if (i.ElseBody.Count > 0) { entries.Add(new Entry(entries[^1].Line, indent, Key("else"), null, false)); Body(i.ElseBody, indent + 1); }
                    break;
                case RepeatUntilNode r:
                    Add(r, indent, Key("repeat"));
                    Body(r.Body, indent + 1);
                    entries.Add(new Entry(entries[^1].Line, indent, Row(Key("until "), new MathFence(Of(r.Condition))), null, false));
                    break;
                case CaseStatementNode k:
                    Add(k, indent, Row(Key("case "), Of(k.Selector)));
                    foreach (var branch in k.Branches)
                    {
                        entries.Add(new Entry(entries[^1].Line, indent + 1, branch.MatchValue == null ? Key("else") : Row(Of(branch.MatchValue), Word(" :")), null, false));
                        Body(branch.Body, indent + 2);
                    }
                    break;
                case LabeledStatementNode l: Statement(l.Statement, indent); break;
                case FunctionDefNode f: Definition(f, "function", f.Name, f.Parameters, null, f.Body, indent); break;
                case ProcedureDefNode p: Definition(p, "procedure", p.Name, p.Inputs, p.Outputs, p.Body, indent); break;
                case SubprogramDefNode p: Definition(p, p.Kind.ToLowerInvariant(), p.Name, p.Inputs, p.Outputs, p.Body, indent); break;
                case DirectiveNode: break;
                case GotoStatementNode or ReturnStatementNode: Add(s, indent, Key(s.ToString()!.ToLowerInvariant())); break;
                default: Add(s, indent, Word(s.ToString() ?? "")); break;
            }
        }
        // Text of included libraries is not part of what the user wrote.
        bool Own(AstNode n) => source == null || !source.Describe(n.Line).Contains('(');
        Body(file.Functions.Where(Own), 0);
        Body(file.Procedures.Where(Own), 0);
        Body(file.Subprograms.Where(Own), 0);
        Body(file.Statements.Where(Own), 0);

        if (withNotes)
        {
            int line = 1, at = 0;
            foreach (ColoredPiece piece in EquationColors.Of(text).Where(p => p.Part is EquationPart.Comment or EquationPart.Heading))
            {
                for (; at < piece.Start; at++) if (text[at] == '\n') line++;
                string note = text.Substring(piece.Start, piece.Length).Trim('"').TrimStart('!').TrimStart('/').Trim();
                if (note.Length > 0) entries.Add(new Entry(line, 0, null, note, piece.Part == EquationPart.Heading));
            }
        }
        return entries.Select((e, i) => (e, i)).OrderBy(x => x.e.Line).ThenBy(x => x.e.Note != null).ThenBy(x => x.i).Select(x => x.e).ToList();
    }

    private static MathNode WithoutUnits(MathNode node) => node switch
    {
        MathRow r => new MathRow(r.Parts.Where((p, i) => p is not MathText { Font: MathFont.Unit } && !(p is MathSpace && i + 1 < r.Parts.Count && r.Parts[i + 1] is MathText { Font: MathFont.Unit })).Select(WithoutUnits).ToList()),
        MathFraction f => new MathFraction(WithoutUnits(f.Above), WithoutUnits(f.Below)),
        MathScript s => new MathScript(WithoutUnits(s.Base), s.Below == null ? null : WithoutUnits(s.Below), s.Above == null ? null : WithoutUnits(s.Above)),
        MathRoot r => new MathRoot(WithoutUnits(r.Inner)),
        MathFence f => f with { Inner = WithoutUnits(f.Inner) },
        _ => node
    };

    // ------------------------------------------------------------------ LaTeX

    public static string Latex(MathNode node) => node switch
    {
        MathRow r => string.Concat(r.Parts.Select(Latex)),
        MathSpace s => s.Width > 1 ? "\\qquad " : "\\,",
        MathFraction f => $"\\frac{{{Latex(f.Above)}}}{{{Latex(f.Below)}}}",
        MathScript s => $"{{{Latex(s.Base)}}}{(s.Below == null ? "" : $"_{{{Latex(s.Below)}}}")}{(s.Above == null ? "" : $"^{{{Latex(s.Above)}}}")}",
        MathRoot r => $"\\sqrt{{{Latex(r.Inner)}}}",
        MathFence f => $"\\left{f.Bracket}{Latex(f.Inner)}\\right{(f.Bracket switch { '(' => ')', '[' => ']', var c => c })}",
        MathOperator o => (o.Sign switch { "∑" => "\\sum", "∏" => "\\prod", _ => "\\int" }) + (o.From == null ? "" : $"_{{{Latex(o.From)}}}") + (o.To == null ? "" : $"^{{{Latex(o.To)}}}") + " ",
        MathAccent a => $"\\{a.Mark}{{{Latex(a.Inner)}}}",
        MathText t => LatexText(t),
        _ => ""
    };

    /// <summary>A line of an align environment: the equals sign carries the mark that the lines are lined up by.</summary>
    public static string LatexAligned(MathNode formula, int indent = 0)
    {
        string space = string.Concat(Enumerable.Repeat("\\quad ", indent));
        if (formula is MathRow row && row.Parts.ToList().FindIndex(p => p is MathText { Text: " = " or " := " }) is >= 0 and var sign)
            return $"{space}{Latex(new MathRow(row.Parts.Take(sign).ToList()))} &{Latex(new MathRow(row.Parts.Skip(sign).ToList())).TrimStart()}";
        return "&" + space + Latex(formula);
    }

    /// <summary>Text that LaTeX takes as it stands.</summary>
    public static string LatexEscape(string text) => string.Concat(text.Select(c => c switch
    {
        '\\' => "\\textbackslash{}", '^' => "\\^{}", '~' => "\\~{}", '_' or '%' or '#' or '&' or '$' or '{' or '}' => "\\" + c,
        _ => LatexSigns.TryGetValue(c, out var sign) ? $"${sign.Trim()}$" : LatexOfGreek.TryGetValue(c.ToString(), out var greek) ? $"${greek}$" : c.ToString()
    }));

    private static readonly Dictionary<char, string> LatexSigns = new()
    {
        ['·'] = "\\cdot ", ['×'] = "\\times ", ['−'] = "-", ['≤'] = "\\le ", ['≥'] = "\\ge ", ['≠'] = "\\ne ", ['∂'] = "\\partial ", ['∇'] = "\\nabla ", ['‖'] = "\\|", ['∞'] = "\\infty ",
        ['_'] = "\\_", ['%'] = "\\%", ['#'] = "\\#", ['&'] = "\\&", ['$'] = "\\$", ['{'] = "\\{", ['}'] = "\\}"
    };

    private static string LatexText(MathText t)
    {
        if (LatexOfGreek.TryGetValue(t.Text, out var greek)) return greek + " ";
        string safe = string.Concat(t.Text.Select(c => LatexSigns.TryGetValue(c, out var sign) ? sign : LatexOfGreek.TryGetValue(c.ToString(), out var g) ? g + " " : c.ToString()));
        bool word = t.Text.Any(char.IsLetter);
        return t.Font switch
        {
            MathFont.Keyword => $"\\textbf{{{safe}}}",
            MathFont.Unit => $"\\mathrm{{{safe.Replace("^", "\\hat{}")}}}",
            MathFont.Italic => safe,
            _ => word && t.Text.Length > 1 ? $"\\mathrm{{{safe}}}" : safe
        };
    }
}
