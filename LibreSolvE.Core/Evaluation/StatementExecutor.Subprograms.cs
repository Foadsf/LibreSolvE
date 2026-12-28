using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Evaluation;

public partial class StatementExecutor
{
    private readonly Dictionary<string, int> _subprogramCalls = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Replaces each CALL of a SUBPROGRAM or MODULE by the equations in its body, with the parameters replaced by what the call gives
    /// and the other variables renamed. The result is treated like equations of the main program: loops, arrays, integrals, texts,
    /// unit checks and further calls all work in it.
    /// </summary>
    private List<StatementNode> InlineSubprograms(List<StatementNode> statements, int depth = 0)
    {
        if (!statements.Any(s => s is CallStatementNode c && _subprograms.ContainsKey(c.TargetName))) return statements;
        var result = new List<StatementNode>(statements.Count);
        foreach (var statement in statements)
        {
            if (statement is not CallStatementNode call || !_subprograms.TryGetValue(call.TargetName, out var sub)) { result.Add(statement); continue; }
            if (depth >= 50) throw new InvalidOperationException($"Line {call.Line}: {sub.Name} calls itself. A SUBPROGRAM or MODULE is a set of equations and cannot be recursive.");
            result.AddRange(InlineSubprograms(BodyFor(sub, call), depth + 1));
        }
        return result;
    }

    private List<StatementNode> BodyFor(SubprogramDefNode sub, CallStatementNode call)
    {
        var formals = sub.Inputs.Concat(sub.Outputs).ToList();
        var actuals = call.Inputs.Concat(call.Outputs).ToList();
        // Outputs may be left out, at the end or with nothing between two commas. They are then variables of the subprogram only.
        if (call.Outputs.Count > 0 && call.Inputs.Count == sub.Inputs.Count) while (actuals.Count < formals.Count) actuals.Add(EmptyArgNode.Instance);
        if (formals.Count != actuals.Count)
            throw new InvalidOperationException($"Line {call.Line}: {sub.Name} has {formals.Count} parameters, and the call gives {actuals.Count}.");
        RequireSameUnits(sub, call);

        // Loop limits and array sizes have to be numbers before the body can be written out.
        var sizes = SizesIn(sub, formals, actuals);
        // T of the second call of Turbine is Turbine\\2.T, as EES calls it. No name in the equations can have such a point.
        int number = _subprogramCalls[sub.Name] = _subprogramCalls.GetValueOrDefault(sub.Name) + 1;
        var names = new Renaming($@"{sub.Name}\{number}.");
        for (int i = 0; i < formals.Count; i++) if (actuals[i] is not EmptyArgNode) names.Add(formals[i].Replace(" ", ""), actuals[i], text => IndexValue(text, sizes, sub, call), Whole);

        // $Common names are variables of the main program.
        foreach (string name in sub.Body.OfType<DirectiveNode>().Select(d => d.Text.Trim()).Where(d => d.StartsWith("$Common", StringComparison.OrdinalIgnoreCase))
                     .SelectMany(d => d[7..].Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)))
            names.Scalars.TryAdd(name, new VariableNode(name) { Line = call.Line });

        var definitions = sub.Body.Where(s => s is EquationNode { LeftHandSide: VariableNode v } && sizes.ContainsKey(v.Name)).ToHashSet();
        var body = new List<StatementNode>();
        foreach (var statement in sub.Body)
            ExpandStatements(new List<StatementNode> { statement }, definitions.Contains(statement) ? new(StringComparer.OrdinalIgnoreCase) : sizes, body);

        // A subprogram can calculate with complex numbers in a real program; its parameters are then the parts X_r and X_i.
        if (ComplexUnit == null && sub.Body.OfType<DirectiveNode>().Select(d => EesPreprocessor.ComplexUnitOf(d.Text)).LastOrDefault(u => u != null) is { Length: > 0 } unit)
        {
            body = new ComplexMode(unit, body).Split(body);
            foreach (string formal in formals)
                if (names.Scalars.TryGetValue(formal, out var actual))
                {
                    names.Scalars.TryAdd(ComplexMode.Part(formal, false), actual);
                    names.Scalars.TryAdd(ComplexMode.Part(formal, true), new NumberNode(0) { Line = call.Line });
                }
        }
        var inlined = new List<StatementNode>(body.Count);
        foreach (var statement in body)
        {
            if (statement is EquationNode eq)
            {
                inlined.Add(new EquationNode(Rename(eq.LeftHandSide, names), Rename(eq.RightHandSide, names)) { Line = eq.Line });
            }
            else if (statement is CallStatementNode inner)
                inlined.Add(new CallStatementNode(inner.TargetName, inner.Inputs.Select(a => Rename(a, names)).ToList(), inner.Outputs.Select(a => Rename(a, names)).ToList()) { Line = inner.Line });
        }
        return inlined;
    }

    private int Whole(ExpressionNode e) => (int)Math.Round(_evaluator.Evaluate(e));

    private int IndexValue(string text, Dictionary<string, int> sizes, SubprogramDefNode sub, CallStatementNode call)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || sizes.TryGetValue(text, out n) ? n
            : throw new InvalidOperationException($"Line {call.Line}: the array size {text} of {sub.Name} is not a known whole number.");

    /// <summary>The whole-number values of the names that the body uses in loop limits and array indices.</summary>
    private Dictionary<string, int> SizesIn(SubprogramDefNode sub, List<string> formals, List<ExpressionNode> actuals)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Take(ExpressionNode e) => used.UnionWith(NamesIn(e));
        void Look(ExpressionNode e)
        {
            switch (e)
            {
                case ArrayAccessNode a: a.Indices.ForEach(Take); break;
                case ArrayRangeNode r: Take(r.Start); Take(r.End); r.PrefixIndices.ForEach(Take); r.SuffixIndices.ForEach(Take); break;
                case IndexRangeNode i: Take(i.Start); Take(i.End); break;
                case BinaryOperationNode b: Look(b.Left); Look(b.Right); break;
                case UnaryOperationNode u: Look(u.Operand); break;
                case NamedArgNode n: Look(n.Value); break;
                case FunctionCallNode f:
                    f.Arguments.ForEach(Look);
                    if (f.Arguments.Count == 3 && f.FunctionName.ToUpperInvariant() is "SUM" or "PRODUCT") { if (f.Arguments[1] is NamedArgNode from) Take(from.Value); Take(f.Arguments[2]); }
                    break;
            }
        }
        void Scan(IEnumerable<StatementNode> body)
        {
            foreach (var s in body)
                switch (s)
                {
                    case DuplicateNode d: Take(d.Start); Take(d.End); Scan(d.Body); break;
                    case EquationNode eq: Look(eq.LeftHandSide); Look(eq.RightHandSide); break;
                    case CallStatementNode c: c.Inputs.ForEach(Look); c.Outputs.ForEach(Look); break;
                }
        }
        Scan(sub.Body);
        foreach (string f in formals)
            foreach (Match m in Regex.Matches(f.Contains('[') ? f[f.IndexOf('[')..] : "", @"[A-Za-z][A-Za-z0-9_#]*")) used.Add(m.Value);

        var sizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Known(string name, ExpressionNode value)
        {
            if (!used.Contains(name) || sizes.ContainsKey(name) || !NamesIn(value).All(_variableStore.IsExplicitlySet)) return;
            double v = _evaluator.Evaluate(value);
            if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < int.MaxValue) sizes[name] = (int)Math.Round(v);
        }
        for (int i = 0; i < Math.Min(sub.Inputs.Count, actuals.Count); i++) Known(formals[i], actuals[i]);
        // Sizes set or computed in the body, such as N = 5 or M = N + 1.
        for (int before = -1; before != sizes.Count;)
        {
            before = sizes.Count;
            foreach (var eq in sub.Body.OfType<EquationNode>())
                if (eq.LeftHandSide is VariableNode v && used.Contains(v.Name) && !sizes.ContainsKey(v.Name) && !formals.Contains(v.Name, StringComparer.OrdinalIgnoreCase)
                    && NamesIn(eq.RightHandSide).All(sizes.ContainsKey)) Known(v.Name, SubstituteExpression(eq.RightHandSide, sizes));
        }
        return sizes;
    }

    private IReadOnlySet<string> NamesIn(ExpressionNode e) => CollectVars(e);

    /// <summary>The body becomes part of the main equations, which have one unit system.</summary>
    private void RequireSameUnits(SubprogramDefNode sub, CallStatementNode call)
    {
        var main = _functionRegistry.UnitSystem;
        var own = main.Copy();
        foreach (var d in sub.Body.OfType<DirectiveNode>().Where(d => d.Text.TrimStart().StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))) own.ApplyDirective(d.Text.Trim());
        if (own.ToString() != main.ToString())
            throw new InvalidOperationException($"Line {call.Line}: {sub.Name} has another $UnitSystem ({own}) than the main program ({main}). LibreSolvE supports that in a FUNCTION or PROCEDURE, not in a {sub.Kind}.");
    }

    /// <summary>What the names in a subprogram's body stand for in the main program.</summary>
    private sealed class Renaming(string prefix)
    {
        public string Prefix { get; } = prefix;
        public Dictionary<string, ExpressionNode> Scalars { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Array parameters given as a range: the main program's array, and how far its indices are ahead.</summary>
        public Dictionary<string, (ArrayRangeNode Range, int Shift)> Arrays { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string formal, ExpressionNode actual, Func<string, int> index, Func<ExpressionNode, int> whole)
        {
            var range = Regex.Match(formal, @"^([^\[]+)\[(.+)\.\.(.+)\]$");
            if (!range.Success && actual is not ArrayRangeNode) { Scalars[formal] = actual; return; }
            if (actual is not ArrayRangeNode given || !range.Success || range.Groups[2].Value.Contains(',') || range.Groups[3].Value.Contains(','))
                throw new InvalidOperationException($"The parameter {formal} does not fit the argument {actual}.");
            int first = index(range.Groups[2].Value), last = index(range.Groups[3].Value), start = whole(given.Start), end = whole(given.End);
            if (last - first != end - start) throw new InvalidOperationException($"The parameter {formal} has {last - first + 1} elements, and the argument {actual} has {end - start + 1}.");
            var before = given.PrefixIndices.Select(whole).ToList();
            var after = given.SuffixIndices.Select(whole).ToList();
            for (int k = first; k <= last; k++) Scalars[$"{range.Groups[1].Value}[{k}]"] = new VariableNode(given.FormatElementName(before, start + k - first, after)) { Line = given.Line };
            Arrays[range.Groups[1].Value] = (given, start - first);
        }
    }

    /// <summary>How many arguments at the start of a call are names of fluids, units, tables or columns rather than variables.</summary>
    internal static int NamesAsArguments(string function) => function.ToUpperInvariant() switch
    {
        "CONVERT" or "UNITSYSTEM" or "INTERPOLATE" or "INTERPOLATE1" or "INTERPOLATE2" or "INTERPOLATE3" or "DIFFERENTIATE" or "DIFFERENTIATE1" or "DIFFERENTIATE2" => int.MaxValue,
        "CONVERTTEMP" => 2,
        "INTERPOLATE2D" => 4,
        "INTERPOLATE2DM" or "ISIDEALGAS" => 1,
        _ => ThermophysicalProperties.IsPropertyFunction(function) ? 1 : 0
    };

    private static ExpressionNode Rename(ExpressionNode node, Renaming names)
    {
        ExpressionNode Go(ExpressionNode e) => Rename(e, names);
        List<ExpressionNode> All(IEnumerable<ExpressionNode> list) => list.Select(Go).ToList();
        ExpressionNode Shifted(ExpressionNode e, int by) => by == 0 ? Go(e) : new BinaryOperationNode(Go(e), BinaryOperator.Add, new NumberNode(by)) { Line = e.Line };
        switch (node)
        {
            case VariableNode v:
                return names.Scalars.TryGetValue(v.Name, out var given) ? given : VariableStore.IsBuiltInConstant(v.Name) ? v : new VariableNode(names.Prefix + v.Name) { Line = v.Line };
            case ArrayAccessNode a when names.Arrays.TryGetValue(a.BaseName, out var array) && a.Indices.Count == 1:
                return new ArrayAccessNode(array.Range.BaseName, array.Range.PrefixIndices.Append(Shifted(a.Indices[0], array.Shift)).Concat(array.Range.SuffixIndices).ToList()) { Line = a.Line };
            case ArrayAccessNode a:
                return new ArrayAccessNode(names.Prefix + a.BaseName, All(a.Indices)) { Line = a.Line };
            case ArrayRangeNode r when names.Arrays.TryGetValue(r.BaseName, out var array):
                return new ArrayRangeNode(array.Range.BaseName, Shifted(r.Start, array.Shift), Shifted(r.End, array.Shift), array.Range.PrefixIndices, array.Range.SuffixIndices) { Line = r.Line };
            case IndexRangeNode i:
                return new IndexRangeNode(Go(i.Start), Go(i.End)) { Line = i.Line };
            case ArrayRangeNode r:
                return new ArrayRangeNode(names.Prefix + r.BaseName, Go(r.Start), Go(r.End), All(r.PrefixIndices), All(r.SuffixIndices)) { Line = r.Line };
            case ArrayLiteralNode l:
                return new ArrayLiteralNode(All(l.Elements)) { Line = l.Line };
            case UnaryOperationNode u:
                return new UnaryOperationNode(u.Operator, Go(u.Operand)) { Line = u.Line };
            case BinaryOperationNode b:
                return new BinaryOperationNode(Go(b.Left), b.Operator, Go(b.Right)) { Line = b.Line };
            case NamedArgNode n:
                return new NamedArgNode(n.Name, Go(n.Value)) { Line = n.Line };
            case FunctionCallNode f:
            {
                // Some arguments are names of fluids, units, tables or columns, not variables.
                string fn = f.FunctionName.ToUpperInvariant();
                int literal = NamesAsArguments(fn);
                var scope = names;
                if (fn is "SUM" or "PRODUCT" && f.Arguments.Count == 3 && f.Arguments[1] is NamedArgNode series)
                {
                    scope = new Renaming(names.Prefix);
                    foreach (var (name, to) in names.Scalars) scope.Scalars[name] = to;
                    foreach (var (name, to) in names.Arrays) scope.Arrays[name] = to;
                    scope.Scalars[series.Name] = new VariableNode(series.Name) { Line = f.Line };
                }
                return f.WithArguments(f.Arguments.Select((a, i) => i < literal && a is VariableNode name && !names.Scalars.ContainsKey(name.Name) && !IsStringVarName(name.Name) || i < literal && fn is "CONVERT" ? a : Rename(a, scope)).ToList());
            }
            default:
                return node;
        }
    }
}
