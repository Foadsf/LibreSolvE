using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Solver;

namespace LibreSolvE.Core.Analysis;

/// <summary>What EES's Debug window tells about a model that cannot be solved: what is counted, what is missing, what is too many.</summary>
/// <param name="Open">Variables that the equations do not determine.</param>
/// <param name="Surplus">Equations of which some are too many.</param>
/// <param name="Once">Variables that stand in a single equation, with a name that differs by a letter when there is one: often a typing error.</param>
public sealed record ModelCheck(int Equations, int Variables, IReadOnlyList<string> Open, IReadOnlyList<(int Line, string Equation)> Surplus, IReadOnlyList<(string Name, int Line, string? Similar)> Once)
{
    public static ModelCheck? Of(LseExecutionResult result)
    {
        if (result.Executor is not { } executor) return null;
        var equations = executor.EquationVariables.ToList();
        var calls = executor.CallVariables.ToList();
        var given = result.BoundInputs.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var number = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var rows = new List<List<int>>();
        var where = new List<(int Line, string Text)>();
        void Row(IEnumerable<string> variables, int line, string text)
        {
            var row = new List<int>();
            foreach (string name in variables.Where(v => !v.EndsWith('$') && !given.Contains(v)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!number.TryGetValue(name, out int at)) { number[name] = at = names.Count; names.Add(name); }
                row.Add(at);
            }
            rows.Add(row);
            where.Add((line, text));
        }
        foreach (var (equation, left, right) in equations) Row(left.Concat(right), equation.Line, Evaluation.CallTrace.Readable(equation.ToString()));
        foreach (var (call, inputs, outputs) in calls) foreach (string output in outputs) Row(inputs.Append(output), call.Line, call.ToString());

        var structure = new EquationStructure(rows, names.Count);
        var uses = new int[names.Count];
        var line = new int[names.Count];
        for (int e = 0; e < rows.Count; e++) foreach (int v in rows[e]) { uses[v]++; line[v] = where[e].Line; }
        var once = Enumerable.Range(0, names.Count).Where(v => uses[v] == 1 && structure.EquationOf[v] < 0 || uses[v] == 1 && Near(names[v], names, uses) != null)
            .Select(v => (names[v], line[v], Near(names[v], names, uses))).OrderBy(o => o.Item2).ToList();
        return new ModelCheck(rows.Count, names.Count, structure.Undetermined().Select(v => names[v]).OrderBy(v => v, Evaluation.VariableNameOrder.Instance).ToList(),
            structure.Surplus().Select(e => where[e]).OrderBy(e => e.Line).ToList(), once);
    }

    /// <summary>A longer name used elsewhere that differs in one letter, or has two neighbours the other way round.</summary>
    private static string? Near(string name, List<string> names, int[] uses)
    {
        if (name.Length < 3) return null;
        for (int i = 0; i < names.Count; i++)
            if (names[i] != name && Math.Abs(names[i].Length - name.Length) <= 1 && Differs(name.ToUpperInvariant(), names[i].ToUpperInvariant())) return names[i];
        return null;
    }

    private static bool Differs(string a, string b)
    {
        int first = 0;
        while (first < a.Length && first < b.Length && a[first] == b[first]) first++;
        int last = 0;
        while (last < a.Length - first && last < b.Length - first && a[^(last + 1)] == b[^(last + 1)]) last++;
        string x = a[first..(a.Length - last)], y = b[first..(b.Length - last)];
        // T_1 and T_2 are different states, and so are T_a and T_b: another digit or a letter that stands alone is meant.
        if (x.Any(char.IsAsciiDigit) || y.Any(char.IsAsciiDigit) || x.Contains('_') || y.Contains('_')) return false;
        bool alone = (first == 0 || !char.IsLetter(a[first - 1])) && (last == 0 || !char.IsLetter(a[a.Length - last]));
        return !alone && (x.Length <= 1 && y.Length <= 1 || x.Length == 2 && y.Length == 2 && x[0] == y[1] && x[1] == y[0]);
    }
}
