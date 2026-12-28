using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// $VarInfo Name Guess=V1 Lower=V2 Upper=V3 Units='U' AltUnits='A' Display=F1 Style=Bold Key='comment': the Variable Info of a variable,
/// written in the equations. Name[] stands for all elements of an array and Name[1..5] for some. The guess and the limits are numbers,
/// with units if wanted, or expressions of other variables.
/// </summary>
public sealed partial record VariableDirective(string Name)
{
    public string? Guess { get; private init; }
    public string? Lower { get; private init; }
    public string? Upper { get; private init; }
    /// <summary>The units, or the name of the text variable that holds them.</summary>
    public string? Units { get; private init; }
    public string? AltUnits { get; private init; }
    /// <summary>A letter for the format and a number of digits, as F1.</summary>
    public string? Display { get; private init; }
    public string? Style { get; private init; }
    /// <summary>The comment of a key variable; null for other variables.</summary>
    public string? Key { get; private init; }

    [GeneratedRegex(@"(?<![\w'$#])(guess|lower|upper|units|altunits|display|style|key)\s*=\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Keyword();
    [GeneratedRegex(@"^([-+]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][-+]?[0-9]+)?)\s*(?:\[([^\[\]]*)\])?$")]
    private static partial Regex PlainNumber();
    [GeneratedRegex(@"^([^\[\]]+)\[\s*(\d+)\s*\.\.\s*(\d+)\s*\]$")]
    private static partial Regex Range();
    [GeneratedRegex(@"'[^']*'")]
    private static partial Regex Quoted();

    /// <summary>The directive of a line, or null when the line is something else.</summary>
    public static VariableDirective? Parse(string line)
    {
        line = EesPreprocessor.WithoutLineComments(line).Trim();
        if (!line.StartsWith("$VarInfo", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = line["$VarInfo".Length..].Trim();
        int end = 0;
        for (int depth = 0; end < rest.Length && (depth > 0 || !char.IsWhiteSpace(rest[end])); end++) depth += rest[end] == '[' ? 1 : rest[end] == ']' ? -1 : 0;
        string name = rest[..end].Trim(',', ';').Replace(" ", "");
        if (name.Length == 0) return null;
        rest = rest[end..];
        // Keywords inside a quoted text are part of that text.
        var words = Keyword().Matches(Quoted().Replace(rest, m => new string('\'', m.Length)));
        var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < words.Count; i++)
        {
            int from = words[i].Index + words[i].Length, to = i + 1 < words.Count ? words[i + 1].Index : rest.Length;
            given.TryAdd(words[i].Groups[1].Value, rest[from..to].Trim().Trim(',', ';').Trim());
        }
        string? Word(string key) => given.TryGetValue(key, out string? value) && value.Trim('\'').Trim() is { Length: > 0 } text ? text : null;
        // EES takes the units from a number as well: Guess=300 [K].
        string? units = Word("Units") ?? new[] { Word("Guess"), Word("Lower"), Word("Upper") }.Select(v => v == null ? null : PlainNumber().Match(v)).FirstOrDefault(m => m is { Success: true } && m.Groups[2].Value.Trim().Length > 0)?.Groups[2].Value.Trim();
        return new(name)
        {
            Guess = Limit(Word("Guess")), Lower = Limit(Word("Lower")), Upper = Limit(Word("Upper")), Units = units, AltUnits = Word("AltUnits"),
            Display = Word("Display"), Style = Word("Style"), Key = given.TryGetValue("Key", out string? key) ? key.Trim('\'').Trim() : null
        };
    }

    private static string? Limit(string? text) => text?.TrimStart('+', '-').ToUpperInvariant() is null or "INF" or "INFINITY" ? null : text;

    public static IReadOnlyList<VariableDirective> In(EesFileNode? model) => model == null ? Array.Empty<VariableDirective>() : model.Statements.OfType<DirectiveNode>().Select(d => Parse(d.Text)).OfType<VariableDirective>().ToList();

    /// <summary>Everything that the directives say about one variable; null when none names it. The last one counts.</summary>
    public static VariableDirective? For(string variable, IEnumerable<VariableDirective> directives)
    {
        VariableDirective? all = null;
        foreach (var d in directives.Where(d => d.Names(variable)))
            all = all == null ? d with { Name = variable } : all with
            {
                Guess = d.Guess ?? all.Guess, Lower = d.Lower ?? all.Lower, Upper = d.Upper ?? all.Upper, Units = d.Units ?? all.Units, AltUnits = d.AltUnits ?? all.AltUnits,
                Display = d.Display ?? all.Display, Style = d.Style ?? all.Style, Key = d.Key ?? all.Key
            };
        return all;
    }

    /// <summary>True for a directive about all elements of an array, however many there are.</summary>
    public bool IsWholeArray => Name.EndsWith("[]", StringComparison.Ordinal);

    public bool Names(string variable)
    {
        if (IsWholeArray) return variable.EndsWith(']') && variable.StartsWith(Name[..^1], StringComparison.OrdinalIgnoreCase);
        return Targets().Contains(variable, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The variables of a directive that is not about a whole array.</summary>
    internal IEnumerable<string> Targets()
    {
        if (Range().Match(Name) is not { Success: true } range || !int.TryParse(range.Groups[2].Value, out int first) || !int.TryParse(range.Groups[3].Value, out int last)) return new[] { Name };
        return Enumerable.Range(first, Math.Clamp(last - first + 1, 0, 100_000)).Select(i => $"{range.Groups[1].Value}[{i}]");
    }

    internal bool UnitsAreText => Units is { } u && u.EndsWith('$');

    internal static double? NumberIn(string? text) => text != null && PlainNumber().Match(text) is { Success: true } m && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    /// <summary>Gives the solver the guess and the limits of a variable.</summary>
    internal void ApplyTo(SolverSettings settings, string variable)
    {
        if (NumberIn(Guess) is { } guess) settings.SetGuessValue(variable, guess);
        settings.SetBounds(variable, NumberIn(Lower), NumberIn(Upper));
        static string? Source(string? text) => text == null || NumberIn(text) != null ? null : Formula.Of(text) != null ? text : throw new FormatException($"$VarInfo: '{text}' is neither a number nor an expression.");
        settings.SetSources(variable, Source(Guess), Source(Lower), Source(Upper));
    }

    [GeneratedRegex(@"(?<![\w'])units\s*=\s*('[^']*'|[^\s,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UnitsWord();
    [GeneratedRegex(@"(?<==\s*)([-+]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][-+]?[0-9]+)?)\s*\[([^\[\]]+)\]")]
    private static partial Regex NumberWithUnits();

    /// <summary>The line for a solution in coherent SI units: numbers with units are converted, and the units are left to the display.</summary>
    internal static string InSI(string line) => UnitsWord().Replace(NumberWithUnits().Replace(line, m => DimensionalUnits.TryParse(m.Groups[2].Value, out var unit)
        ? unit.ToSI(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToString("R", CultureInfo.InvariantCulture) : m.Groups[1].Value), "");
}

/// <summary>An expression in place of a number, such as the guess a+2, with the variables it needs.</summary>
internal sealed record Formula(ExpressionNode Expression, IReadOnlyList<string> Variables)
{
    private static readonly ConcurrentDictionary<string, Formula?> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when the text is no expression.</summary>
    public static Formula? Of(string text) => Known.GetOrAdd(text, static t =>
    {
        if (VariableSettings.NameIn(t) is { } name && !name.Contains('[')) return new(new VariableNode(name), new[] { name });
        try
        {
            if (LseEngine.ParseToAst("lse_value = " + t).Statements.FirstOrDefault() is not EquationNode equation) return null;
            var names = new List<string>();
            return Collect(equation.RightHandSide, names) ? new(equation.RightHandSide, names) : null;
        }
        catch (Exception wrong) when (wrong is not OutOfMemoryException) { return null; }
    });

    private static bool Collect(ExpressionNode node, List<string> names)
    {
        switch (node)
        {
            case VariableNode v: names.Add(v.Name); return true;
            case ArrayAccessNode: names.Add(node.ToString()!.Replace(" ", "")); return true;
            case NumberNode: return true;
            case UnaryOperationNode u: return Collect(u.Operand, names);
            case BinaryOperationNode b: return Collect(b.Left, names) & Collect(b.Right, names);
            case FunctionCallNode f: return f.Arguments.All(a => Collect(a is NamedArgNode n ? n.Value : a, names));
            default: return false;
        }
    }
}
