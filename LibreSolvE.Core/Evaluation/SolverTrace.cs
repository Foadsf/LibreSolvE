using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Session;

namespace LibreSolvE.Core.Evaluation;

/// <summary>$Trace /n X, Y: the values of variables in the main program at every iteration, kept in the Lookup table TRACE.</summary>
internal sealed class SolverTrace(IReadOnlyList<string> names, int limit)
{
    public const string TableName = "TRACE";
    private readonly List<double[]> _rows = new();

    public static SolverTrace? From(IEnumerable<string> directives, SolverSettings settings)
    {
        if (directives.LastOrDefault(d => d.StartsWith("$Trace", StringComparison.OrdinalIgnoreCase)) is not { } text) return null;
        string rest = text["$Trace".Length..].Trim();
        int limit = 1000;
        if (rest.StartsWith('/'))
        {
            string digits = new(rest.Skip(1).TakeWhile(char.IsAsciiDigit).ToArray());
            if (digits.Length > 0) limit = int.Parse(digits);
            rest = rest[(1 + digits.Length)..];
        }
        var names = System.Text.RegularExpressions.Regex.Matches(rest, @"[A-Za-z][\w#]*(?:\[[^\]]*\])?").Select(m => m.Value.Replace(" ", "")).ToList();
        return names.Count == 0 ? null : new SolverTrace(names, limit);
    }

    /// <summary>Notes the values at one iteration: those of the variables being solved, and what is known of the others.</summary>
    public void Record(IReadOnlyList<string> solving, Func<int, double> value, VariableStore store)
    {
        if (_rows.Count >= limit) return;
        var row = new double[names.Count];
        bool any = false;
        for (int k = 0; k < row.Length; k++)
        {
            int at = -1;
            for (int j = 0; j < solving.Count && at < 0; j++) if (solving[j].Equals(names[k], StringComparison.OrdinalIgnoreCase)) at = j;
            any |= at >= 0;
            row[k] = at >= 0 ? value(at) : store.TryGetVariable(names[k], out double known) ? known : double.NaN;
        }
        if (any) _rows.Add(row);
    }

    public void WriteTo(LookupTableStore tables)
    {
        var table = new LookupTable(TableName);
        foreach (string name in names) table.Columns.Add(name);
        table.Rows.AddRange(_rows);
        tables.AddTable(table);
    }
}
