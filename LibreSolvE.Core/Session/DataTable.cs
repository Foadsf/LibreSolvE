using System.Globalization;
using System.Text;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>A cell is a number, a text or empty.</summary>
public readonly record struct DataCell(double Number, string? Text = null)
{
    public static readonly DataCell Empty = new(double.NaN);
    public bool IsEmpty => Text == null && double.IsNaN(Number);
}

/// <summary>What the Arrays, Integral, Parametric and Lookup tables have in common, to save, copy and plot them.</summary>
public sealed class DataTable
{
    public string Name { get; init; } = "";
    internal EesPlotSource Kind { get; init; }
    public List<(string Name, string Unit)> Columns { get; } = new();
    public List<DataCell[]> Rows { get; } = new();

    public int IndexOf(string column) => Columns.FindIndex(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase));

    public static DataTable Of(LookupTable table)
    {
        var result = new DataTable { Name = table.Name, Kind = table.IsParametric ? EesPlotSource.Parametric : EesPlotSource.Lookup };
        for (int c = 0; c < table.Columns.Count; c++) result.Columns.Add((table.Columns[c], c < table.Units.Count ? table.Units[c] : ""));
        for (int r = 0; r < table.Rows.Count; r++)
        {
            int row = r;
            result.Rows.Add(table.Columns.Select((_, c) => table.Text.TryGetValue((row, c), out string? text) ? new DataCell(double.NaN, text) : c < table.Rows[row].Length ? new DataCell(table.Rows[row][c]) : DataCell.Empty).ToArray());
        }
        return result;
    }

    public static DataTable Of(EesParametricTable table, Func<string, string> unitOf)
    {
        var result = new DataTable { Name = table.Name, Kind = EesPlotSource.Parametric };
        foreach (string column in table.Columns) result.Columns.Add((column, unitOf(column)));
        for (int r = 0; r < table.Rows.Count; r++)
            result.Rows.Add(table.Rows[r].Select((v, c) => new DataCell(v, table.Text[r][c] is { Length: > 0 } text ? text : null)).ToArray());
        return result;
    }

    public static DataTable OfIntegral(IReadOnlyDictionary<string, List<double>> integral, Func<string, string> unitOf)
    {
        var result = new DataTable { Name = "Integral", Kind = EesPlotSource.Integral };
        var columns = integral.ToList();
        foreach (var (name, _) in columns) result.Columns.Add((name, unitOf(name)));
        for (int r = 0; r < columns.Select(c => c.Value.Count).DefaultIfEmpty(0).Max(); r++)
            result.Rows.Add(columns.Select(c => r < c.Value.Count ? new DataCell(c.Value[r]) : DataCell.Empty).ToArray());
        return result;
    }

    /// <summary>The Arrays window: T[3] is in row 3 of column T[i], and T[3,2] in row 3 of T[i,2].</summary>
    public static DataTable OfArrays(VariableStore store)
    {
        var result = new DataTable { Name = "Main", Kind = EesPlotSource.Arrays };
        var cells = new Dictionary<(int Row, int Column), DataCell>();
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int rows = 0;
        void Add(string name, DataCell cell)
        {
            int open = name.IndexOf('['), end = name.IndexOfAny(new[] { ',', ']' }, open + 1);
            if (end < 0 || !int.TryParse(name.AsSpan(open + 1, end - open - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int row) || row < 1) return;
            string column = name[..(open + 1)] + "i" + name[end..];
            if (!columns.TryGetValue(column, out int c))
            {
                columns[column] = c = result.Columns.Count;
                result.Columns.Add((column, store.GetUnit(name)));
            }
            cells[(row, c)] = cell;
            rows = Math.Max(rows, row);
        }
        foreach (string name in store.GetAllVariableNames().Where(n => n.EndsWith(']')).OrderBy(n => n, VariableNameOrder.Instance)) Add(name, new DataCell(store.GetVariable(name)));
        foreach (var (name, text) in store.GetAllStringVariables().Where(t => t.Key.EndsWith(']')).OrderBy(t => t.Key, VariableNameOrder.Instance)) Add(name, new DataCell(double.NaN, text));
        for (int r = 1; r <= rows; r++)
        {
            int row = r;
            result.Rows.Add(Enumerable.Range(0, result.Columns.Count).Select(c => cells.TryGetValue((row, c), out var cell) ? cell : DataCell.Empty).ToArray());
        }
        return result;
    }

    /// <summary>A part of the table; rows and columns from 1, both ends included.</summary>
    public DataTable Part(int firstRow, int firstColumn, int lastRow, int lastColumn)
    {
        var part = new DataTable { Name = Name };
        (firstRow, firstColumn) = (Math.Max(1, firstRow), Math.Max(1, firstColumn));
        (lastRow, lastColumn) = (Math.Min(lastRow, Rows.Count), Math.Min(lastColumn, Columns.Count));
        for (int c = firstColumn; c <= lastColumn; c++) part.Columns.Add(Columns[c - 1]);
        for (int r = firstRow; r <= lastRow; r++) part.Rows.Add(Rows[r - 1][(firstColumn - 1)..Math.Max(firstColumn - 1, lastColumn)]);
        return part;
    }

    /// <summary>
    /// The table as text. <paramref name="lookupFormat"/> writes the .TXT form that EES opens as a Lookup table;
    /// with <paramref name="header"/> it holds the names and units as well.
    /// </summary>
    public string ToText(char separator, bool header = false, bool transposed = false, bool lookupFormat = false, bool quotes = true)
    {
        var text = new StringBuilder();
        string Cell(DataCell cell) => cell.Text != null ? quotes ? $"'{cell.Text}'" : cell.Text : double.IsNaN(cell.Number) ? "" : ModelFiles.Number(cell.Number);
        static string Heading((string Name, string Unit) column) => column.Unit.Length == 0 ? column.Name : $"{column.Name} [{column.Unit}]";
        void Line(IEnumerable<string> cells) => text.Append(string.Join(separator, cells)).Append("\r\n");
        if (transposed && !lookupFormat)
        {
            for (int c = 0; c < Columns.Count; c++)
                Line((header ? new[] { Heading(Columns[c]) } : Array.Empty<string>()).Concat(Rows.Select(r => Cell(r[c]))));
            return text.ToString();
        }
        if (lookupFormat)
        {
            text.Append(CultureInfo.InvariantCulture, $"{Rows.Count}{separator}{(header ? -Columns.Count : Columns.Count)}\r\n");
            if (header)
                for (int c = 0; c < Columns.Count; c++) text.Append(Rows.Any(r => r[c].Text != null) ? "S " : "A ").Append(Heading(Columns[c])).Append("\r\n");
        }
        else if (header) Line(Columns.Select(Heading));
        foreach (var row in Rows) Line(row.Select(Cell));
        return text.ToString();
    }

    public LookupTable ToLookup(string name)
    {
        var table = new LookupTable(name, Columns.Select(c => c.Name));
        table.Units.AddRange(Columns.Select(c => c.Unit));
        for (int r = 0; r < Rows.Count; r++)
        {
            table.Rows.Add(Rows[r].Select(c => c.Number).ToArray());
            for (int c = 0; c < Rows[r].Length; c++) if (Rows[r][c].Text is { } text) table.Text[(r, c)] = text;
        }
        return table;
    }
}
