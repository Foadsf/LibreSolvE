using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Session;

/// <summary>
/// Evaluates what directives and macros write between their words: names, texts, numbers and expressions.
/// The variables of the store that have a value must be given ones; that is how a variable without a value is noticed.
/// </summary>
public sealed partial class ModelScope
{
    public VariableStore Store { get; }
    private readonly ExpressionEvaluatorVisitor _evaluator;
    private readonly Dictionary<string, ExpressionNode> _parsed = new();

    public ModelScope(VariableStore store, LookupTableStore tables, string? folder, EesFileNode? model = null)
    {
        Store = store;
        var registry = new FunctionRegistry { UnitSystem = store.UnitSystem };
        _evaluator = new ExpressionEvaluatorVisitor(store, registry, null) { LookupTables = tables, BaseDirectory = folder };
        foreach (var f in model?.Functions ?? new()) _evaluator.UserFunctions[f.Name] = f;
        foreach (var p in model?.Procedures ?? new()) _evaluator.UserProcedures[p.Name] = p;
        foreach (var (name, routine) in model?.Externals ?? new()) _evaluator.Externals[name] = routine;
    }

    /// <summary>A scope with everything the equations set to a constant, for directives that are carried out before the solution.</summary>
    internal static ModelScope BeforeSolving(EesFileNode model, LseRunOptions options, LookupTableStore tables)
    {
        var store = new VariableStore();
        if (options.InitialUnitSystem != null) store.UnitSystem = options.InitialUnitSystem;
        foreach (var (name, value) in options.Overrides ?? new()) store.SetVariable(name, value);
        foreach (var (name, text) in options.TextOverrides ?? new()) store.SetStringVariable(name, text);
        if (options.ModelPath != null)
        {
            store.SetStringVariable("EESFileDir$", Path.GetDirectoryName(options.ModelPath) + Path.DirectorySeparatorChar);
            store.SetStringVariable("EESFileName$", options.ModelPath);
        }
        var scope = new ModelScope(store, tables, options.BaseDirectory, model);
        var open = model.Statements.OfType<EquationNode>().Where(e => e.LeftHandSide is VariableNode or ArrayAccessNode).ToList();
        for (bool progress = true; progress;)
        {
            progress = false;
            foreach (var equation in open.ToList())
            {
                try
                {
                    string name = equation.LeftHandSide is ArrayAccessNode element ? scope._evaluator.ResolveArrayName(element) : ((VariableNode)equation.LeftHandSide).Name;
                    if (IsText(name)) store.SetStringVariable(name, scope.Known(() => scope._evaluator.EvaluateString(equation.RightHandSide)));
                    else store.SetVariable(name, scope.Known(() => scope._evaluator.Evaluate(equation.RightHandSide)));
                    open.Remove(equation);
                    progress = true;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { } // it needs the solution
            }
        }
        return scope;
    }

    public void Set(string name, DataCell cell)
    {
        if (IsText(name)) Store.SetStringVariable(name, cell.Text ?? ModelFiles.Number(cell.Number));
        else Store.SetVariable(name, cell.Text == null ? cell.Number : throw new InvalidOperationException($"'{cell.Text}' is a text; the name of a variable for it must end with $."));
    }

    /// <summary>The variables that the equations of a source name, as far as that can be told without solving it.</summary>
    public static IReadOnlyList<string> NamesIn(string source, string? folder)
    {
        try
        {
            var model = LseEngine.ParseToAst(IO.EesPreprocessor.Process(source, new IO.EesPreprocessContext { BaseDirectory = folder }).ExpandedSource);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Collect(AstNode node)
            {
                switch (node)
                {
                    case VariableNode v: names.Add(v.Name); break;
                    case ArrayAccessNode a when a.Indices.All(i => i is NumberNode): names.Add($"{a.BaseName}[{string.Join(",", a.Indices.Cast<NumberNode>().Select(i => ModelFiles.Number(i.Value)))}]"); break;
                    case UnaryOperationNode u: Collect(u.Operand); break;
                    case BinaryOperationNode b: Collect(b.Left); Collect(b.Right); break;
                    case NamedArgNode n: Collect(n.Value); break;
                    // In Enthalpy(Water, T=T_1, x=0) the name without a sign of equality is a fluid.
                    case FunctionCallNode f: foreach (var argument in f.Arguments) if (argument is not VariableNode || !f.Arguments.Any(a => a is NamedArgNode)) Collect(argument); break;
                }
            }
            foreach (var equation in model.Statements.OfType<EquationNode>()) { Collect(equation.LeftHandSide); Collect(equation.RightHandSide); }
            return names.Where(n => !VariableStore.IsBuiltInConstant(n)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Array.Empty<string>(); }
    }

    public static bool IsText(string name) => name.EndsWith('$') || name.Contains("$[");

    private ExpressionNode Parse(string expression)
    {
        if (_parsed.TryGetValue(expression, out var known)) return known;
        EesFileNode read;
        try { read = LseEngine.ParseToAst("lse_value = " + expression); }
        catch (Parsing.ParsingException wrong) { throw new FormatException($"'{expression}' is not an expression.", wrong); }
        if (read.Statements.FirstOrDefault() is not EquationNode equation) throw new FormatException($"'{expression}' is not an expression.");
        return _parsed[expression] = equation.RightHandSide;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_#`]*\$?(\[.*\])?$")]
    private static partial Regex NamePattern();
    public static bool IsName(string word) => NamePattern().IsMatch(word);

    public double Number(string expression)
    {
        expression = expression.Trim();
        if (double.TryParse(expression, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return value;
        return Known(() => _evaluator.Evaluate(Parse(expression)));
    }

    /// <summary>Evaluating gives a variable without a value the guess 1. Here that is an error.</summary>
    private T Known<T>(Func<T> evaluate)
    {
        T value = evaluate();
        var unknown = Store.GetImplicitVariableNames().ToList();
        if (unknown.Count == 0) return value;
        foreach (string name in unknown) Store.RemoveVariable(name);
        throw new KeyNotFoundException($"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "has" : "have")} no value.");
    }

    /// <summary>An expression that is evaluated many times while variables in <see cref="Store"/> change.</summary>
    public Func<double> Prepared(string expression)
    {
        var parsed = Parse(expression);
        return () => Known(() => _evaluator.Evaluate(parsed));
    }

    public int Integer(string expression) => (int)Math.Round(Number(expression));

    /// <summary>A text: 'quoted', a text variable or a text expression. Anything else stands for itself, as in <c>SaveTable Table1</c>.</summary>
    public string Text(string word)
    {
        word = word.Trim();
        if (word.Length > 1 && word[0] == '\'' && word.IndexOf('\'', 1) == word.Length - 1) return word[1..^1];
        return IsTextExpression(word) ? Known(() => _evaluator.EvaluateString(Parse(word))) : word;
    }

    public static bool IsTextExpression(string word) => word.StartsWith('\'') || word.Contains("||") || Regex.IsMatch(word, @"^[A-Za-z][\w#]*\$");

    public DataCell Value(string word)
    {
        if (IsTextExpression(word)) return new DataCell(double.NaN, Text(word));
        return new DataCell(Number(word));
    }

    [GeneratedRegex(@"^\s*(.+?)\s*\.\.\s*(.+?)\s*$")]
    private static partial Regex RangePattern();

    /// <summary>"2..5", 'a text with 2..5' or a single number, which stands for itself.</summary>
    public (int First, int Last) Range(string word)
    {
        if (IsTextExpression(word)) word = Text(word);
        var m = RangePattern().Match(word);
        return m.Success ? (Integer(m.Groups[1].Value), Integer(m.Groups[2].Value)) : (Integer(word), Integer(word));
    }

    /// <summary>T[i+1] becomes T[4].</summary>
    public string Element(string name)
    {
        int open = name.IndexOf('[');
        return open < 0 ? name : name[..open] + "[" + string.Join(",", Split(name[(open + 1)..^1]).Select(i => Integer(i).ToString(CultureInfo.InvariantCulture))) + "]";
    }

    /// <summary>The variables of a word: X[1..3] stands for three.</summary>
    public IEnumerable<string> Names(string word)
    {
        int open = word.IndexOf('[');
        if (open < 0) return new[] { word };
        var ranges = Split(word[(open + 1)..word.LastIndexOf(']')]).Select(Range).ToList();
        IEnumerable<string> names = new[] { "" };
        foreach (var (first, last) in ranges)
            names = names.SelectMany(n => Enumerable.Range(first, Math.Max(0, last - first + 1)).Select(i => (n.Length == 0 ? "" : n + ",") + i.ToString(CultureInfo.InvariantCulture))).ToList();
        return names.Select(n => word[..open] + "[" + n + "]").ToList();
    }

    internal static List<string> Split(string list)
    {
        var parts = new List<string> { "" };
        int depth = 0;
        bool quoted = false;
        foreach (char c in list)
        {
            if (c == '\'') quoted = !quoted;
            if (!quoted && c is '(' or '[') depth++;
            if (!quoted && c is ')' or ']') depth--;
            if (c == ',' && depth == 0 && !quoted) parts.Add("");
            else parts[^1] += c;
        }
        return parts.Select(p => p.Trim()).ToList();
    }

    public bool Test(string condition)
    {
        if (!_parsed.TryGetValue("?" + condition, out var test))
        {
            var function = LseEngine.ParseToAst($"FUNCTION lse_test(x)\nIF ({condition}) THEN\nlse_test:=1\nENDIF\nlse_test:=0\nEND\n").Functions.FirstOrDefault();
            test = _parsed["?" + condition] = (function?.Body.OfType<IfStatementNode>().FirstOrDefault() ?? throw new FormatException($"'{condition}' is not a condition.")).Condition;
        }
        return Known(() => _evaluator.EvaluateCondition(test));
    }
}
