namespace LibreSolvE.Core.IO;

/// <summary>The background colours of the columns and rows of a table and the lines under its rows, as EES has them. The colour of a row goes before that of a column.</summary>
public sealed class TableLook
{
    /// <summary>The colours by their numbers in the file; 0 is the usual background.</summary>
    public static readonly IReadOnlyList<(string Name, string Colour)> Colours = new[]
    {
        ("White", "#FFFFFF"), ("Aqua", "#00FFFF"), ("Gray", "#C0C0C0"), ("Yellow", "#FFFF00"), ("Teal", "#008080"), ("Fuchsia", "#FF00FF"), ("Lime", "#00FF00"), ("Buff", "#FFFFCE")
    };

    private readonly Dictionary<string, int> _columns = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, (int Colour, bool Line)> _rows = new();

    public bool HasRows => _rows.Count > 0;
    public int ColumnColour(string column) => _columns.GetValueOrDefault(column);
    /// <summary>-1 for a row without a colour of its own, which shows those of the columns.</summary>
    public int RowColour(int row) => _rows.TryGetValue(row, out var look) ? look.Colour : -1;
    public bool HasLine(int row) => _rows.TryGetValue(row, out var look) && look.Line;
    /// <summary>The colour that a cell shows; 0 for none.</summary>
    public int At(int row, string column) => RowColour(row) is >= 0 and var own ? own : ColumnColour(column);

    public void SetColumn(string column, int colour)
    {
        if (colour > 0 && colour < Colours.Count) _columns[column] = colour; else _columns.Remove(column);
    }

    public void SetRow(int row, int colour, bool line)
    {
        if (colour < 0 || colour >= Colours.Count) colour = -1;
        if (colour < 0 && !line) _rows.Remove(row); else _rows[row] = (colour, line);
    }

    /// <summary>Moves what belongs to the rows; <paramref name="to"/> gives the new number of a row, from 0, or -1 for one that is gone.</summary>
    internal void MoveRows(Func<int, int> to)
    {
        if (_rows.Count > 0) _rows = _rows.Select(r => (Row: to(r.Key), r.Value)).Where(r => r.Row >= 0).ToDictionary(r => r.Row, r => r.Value);
    }

    internal void InsertRows(int at, int count) { if (count > 0) MoveRows(r => r >= at ? r + count : r); }
    internal void DeleteRows(int first, int count) { if (count > 0) MoveRows(r => r < first ? r : r < first + count ? -1 : r - count); }
}
