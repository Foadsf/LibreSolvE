using System.Globalization;
using System.Text;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Analysis;

/// <summary>Tables as monospaced text, for the windows of the terminal and graphical interfaces.</summary>
public static class TextGrid
{
    public static string Number(double v) => v.ToString("G7", CultureInfo.InvariantCulture);

    public static string Format(IReadOnlyList<string> columns, int rows, Func<int, int, string> cell, Func<int, string>? label = null)
    {
        label ??= r => (r + 1).ToString();
        var sb = new StringBuilder();
        var width = columns.Select((c, i) => Math.Max(12, Math.Max(c.Length, rows == 0 ? 0 : Enumerable.Range(0, Math.Min(rows, 200)).Max(r => cell(r, i).Length)))).ToArray();
        sb.AppendLine("     " + string.Concat(columns.Select((c, i) => "  " + c.PadLeft(width[i]))));
        for (int r = 0; r < rows; r++) sb.AppendLine($"{label(r),5}" + string.Concat(columns.Select((_, i) => "  " + cell(r, i).PadLeft(width[i]))));
        return sb.ToString();
    }

    /// <summary>A Parametric Table as the file holds it.</summary>
    public static string Of(EesParametricTable t)
        => Format(t.Columns, t.Rows.Count, (r, c) => t.Text[r][c] ?? (double.IsNaN(t.Rows[r][c]) ? "" : Number(t.Rows[r][c])));

    /// <summary>A solved table, with its notes and the reasons of runs that failed.</summary>
    public static string Of(ParametricTableResult t)
    {
        var sb = new StringBuilder();
        foreach (string note in t.Notes) sb.AppendLine("! " + note);
        if (t.Notes.Count > 0) sb.AppendLine();
        bool sum = t.Runs.LastOrDefault(r => r is { Succeeded: true }) is { } solved && Session.DisplayDirectives.Of(solved).SumRow;
        string Cell(int r, int c) => t.Rows[r].TryGetValue(t.Columns[c], out double v) ? Number(v) : t.Text.GetValueOrDefault((r, t.Columns[c]), "");
        string Sum(int c) => t.Rows.Any(r => r.ContainsKey(t.Columns[c])) ? Number(t.Rows.Sum(r => r.TryGetValue(t.Columns[c], out double v) && double.IsFinite(v) ? v : 0)) : "";
        sb.Append(Format(t.Columns, t.Rows.Count + (sum ? 1 : 0), (r, c) => r < t.Rows.Count ? Cell(r, c) : Sum(c), r => r < t.Rows.Count ? (r + 1).ToString() : "Sum"));
        foreach (var (run, why) in t.Failures) sb.AppendLine($"\nRun {run + 1}: {why}");
        return sb.ToString();
    }

    public static string Of(LookupTable t)
        => Format(t.Columns, t.Rows.Count, (r, c) => t.Text.GetValueOrDefault((r, c)) ?? (double.IsNaN(t.Rows[r][c]) ? "" : Number(t.Rows[r][c])));

    public static string Of(IReadOnlyDictionary<string, List<double>> integralTable)
    {
        var columns = integralTable.Keys.ToList();
        return Format(columns, integralTable.Values.FirstOrDefault()?.Count ?? 0, (r, c) => Number(integralTable[columns[c]][r]));
    }

    /// <summary>The array variables of a solution, one row per first index, as in EES's Arrays window; empty when there are none.</summary>
    public static string Arrays(VariableStore store)
    {
        var columns = new List<string>();
        var rows = new SortedDictionary<int, Dictionary<string, string>>();
        foreach (string v in store.GetAllVariableNames().Where(n => n.EndsWith(']')).OrderBy(n => n.Split('[')[0], StringComparer.OrdinalIgnoreCase))
        {
            string name = v.Split('[')[0];
            var index = v[(name.Length + 1)..^1].Split(',');
            if (!int.TryParse(index[0], out int row)) continue;
            string unit = store.GetUnit(v) is { Length: > 0 } u && u != "-" ? $" [{u}]" : "";
            string column = (index.Length > 1 ? $"{name}[i,{string.Join(",", index.Skip(1))}]" : name + "[i]") + unit;
            if (!columns.Contains(column)) columns.Add(column);
            (rows.TryGetValue(row, out var cells) ? cells : rows[row] = new())[column] = Number(store.GetVariable(v));
        }
        var indices = rows.Keys.ToList();
        return columns.Count == 0 ? "" : Format(columns, rows.Count, (r, c) => rows[indices[r]].GetValueOrDefault(columns[c], ""), r => indices[r].ToString());
    }
}
