using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

public enum SeriesKind { LinearToLast, Increment, Multiplier, LogarithmicToLast }

/// <summary>Whether a series of values starts again after some rows (1, 2, 3, 1, 2, 3) or stays for some rows (1, 1, 1, 2, 2, 2).</summary>
public enum SeriesPattern { None, RepeatEvery, HoldFor }

/// <param name="Deviation">The standard deviation of a sample, as STDDEV gives it.</param>
public sealed record CellStatistics(int Count, double Sum, double Average, double Deviation, double Least, double Greatest)
{
    public override string ToString()
    {
        static string N(double x) => TextGrid.Number(x);
        return $"Sum: {N(Sum)}   Average: {N(Average)}   Std. dev.: {N(Deviation)}   Min: {N(Least)}   Max: {N(Greatest)}   Count: {Count}";
    }
}

/// <summary>What the first rows of a pasted text are.</summary>
public enum PastedHeadings { None, Names, NamesAndUnits }

/// <summary>
/// A table that a user edits cell by cell: a Parametric table, a Lookup table or the values of an array. Rows and columns count from 0.
/// </summary>
public abstract class GridTable
{
    public abstract string Name { get; }
    /// <summary>What is edited; two grids on the same table have the same one.</summary>
    public virtual object Source => this;
    public abstract int RowCount { get; }
    public abstract int ColumnCount { get; }
    public abstract (string Name, string Unit) Heading(int column);
    public abstract DataCell this[int row, int column] { get; set; }
    /// <summary>True for a value that the user gave, false for one that was calculated.</summary>
    public virtual bool IsEntered(int row, int column) => !this[row, column].IsEmpty;
    public abstract void InsertRows(int at, int count);
    public abstract void DeleteRows(int first, int count);
    public abstract void InsertColumn(int at, string name, string unit = "");
    public abstract void DeleteColumn(int column);
    /// <summary>Puts a column in the place of another one; those between them move up.</summary>
    public void MoveColumn(int from, int to)
    {
        to = Math.Clamp(to, 0, ColumnCount - 1);
        if (from < 0 || from >= ColumnCount || from == to) return;
        var order = Enumerable.Range(0, ColumnCount).ToList();
        order.RemoveAt(from);
        order.Insert(to, from);
        Order(order.ToArray());
    }
    /// <param name="order">For each new place the column that comes there.</param>
    protected abstract void Order(int[] order);

    /// <summary>How the numbers of a column are shown, as <see cref="Formatting.DisplayFormat"/> says it; empty for the automatic format.</summary>
    public virtual string FormatOf(int column) => "";
    /// <summary>True where <see cref="SetFormat"/> works.</summary>
    public virtual bool TakesFormat => false;
    /// <exception cref="FormatException">There is no such format.</exception>
    public virtual void SetFormat(int column, string format) => throw new FormatException("The columns of this table have no format of their own.");

    /// <summary>The colours of the columns and rows; null where a table has none.</summary>
    public virtual TableLook? Look => null;

    public string Text(int row, int column) => this[row, column] is var cell && cell.IsEmpty ? "" : cell.Text ?? VariableLook.Format(cell.Number, FormatOf(column)) ?? TextGrid.Number(cell.Number);

    /// <summary>What an editor shows for a cell that the user is about to change: all digits.</summary>
    public string EditText(int row, int column) => this[row, column] is var cell && cell.IsEmpty ? "" : cell.Text ?? ModelFiles.Number(cell.Number);

    /// <summary>What the user typed: a number, a text, or nothing.</summary>
    /// <exception cref="FormatException">The column takes no text.</exception>
    public virtual void Enter(int row, int column, string text)
    {
        text = text.Trim();
        if (text == EditText(row, column)) return;
        this[row, column] = Read(text);
    }

    /// <summary>Whether a column takes what was typed.</summary>
    /// <exception cref="FormatException">It does not.</exception>
    protected virtual void Check(int column, string text) { }

    protected static DataCell Read(string text)
    {
        text = text.Trim();
        return text.Length == 0 ? DataCell.Empty
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? new DataCell(value)
            : new DataCell(double.NaN, text.Length > 1 && text[0] == '\'' && text[^1] == '\'' ? text[1..^1] : text);
    }

    /// <summary>Cells as text with tabs between them, as spreadsheets take it.</summary>
    /// <param name="exponents">Writes numbers with 14 digits and an exponent, as EES's Copy (E-format).</param>
    public string Copy(int row, int column, int lastRow, int lastColumn, bool headings = false, bool exponents = false)
    {
        string Cell(int r, int c) => exponents && this[r, c] is { Text: null, Number: var x } && double.IsFinite(x) ? x.ToString("0.0000000000000E+00", CultureInfo.InvariantCulture) : EditText(r, c);
        var lines = new List<string>();
        var columns = Enumerable.Range(column, Math.Max(0, Math.Min(lastColumn, ColumnCount - 1) - column + 1)).ToList();
        if (headings) lines.Add(string.Join('\t', columns.Select(c => Heading(c) is var (name, unit) && unit.Length > 0 ? $"{name} [{unit}]" : Heading(c).Name)));
        for (int r = row; r <= Math.Min(lastRow, RowCount - 1); r++) lines.Add(string.Join('\t', columns.Select(c => Cell(r, c))));
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Puts text with tabs between its cells into the table from a cell on. The table gets the rows it needs; columns beyond the last are an error.</summary>
    public void Paste(int row, int column, string text)
    {
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select(l => l.Split('\t')).ToList();
        int width = lines.Max(l => l.Length);
        if (column + width > ColumnCount) throw new FormatException($"{width} columns do not fit from column {column + 1} on; the table has {ColumnCount}.");
        // A text that is refused leaves the table as it was.
        foreach (var line in lines) for (int c = 0; c < line.Length; c++) Check(column + c, line[c]);
        if (row + lines.Count > RowCount) InsertRows(RowCount, row + lines.Count - RowCount);
        for (int r = 0; r < lines.Count; r++)
            for (int c = 0; c < lines[r].Length; c++) Enter(row + r, column + c, lines[r][c]);
    }

    /// <summary>EES's Paste Special for Lookup tables: text from another program, with the names and units of the columns in it. The table gets the rows and columns it needs.</summary>
    /// <param name="separator">What stands between the cells besides a tab; '\0' for the tab alone, ' ' for any number of spaces.</param>
    /// <param name="inNewRows">Puts new rows before <paramref name="row"/> and pastes into those.</param>
    /// <exception cref="FormatException">The text does not fit; the table stays as it was.</exception>
    public void PasteSpecial(int row, int column, string text, PastedHeadings headings, char separator = '\0', bool inNewRows = false)
    {
        if (this is not LookupGrid) throw new FormatException("Only a Lookup table takes the names of its columns with the numbers.");
        if (row < 0 || column < 0 || column > ColumnCount) throw new FormatException("The first row and column are 1 or more, and there is no gap between the columns.");
        string[] Cells(string line) => separator == ' ' ? line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            : separator == '\0' ? line.Split('\t') : line.Split('\t', separator);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n').Select(Cells).ToList();
        int above = headings switch { PastedHeadings.None => 0, PastedHeadings.Names => 1, _ => 2 }, width = lines.Max(l => l.Length);
        if (lines.Count <= above) throw new FormatException("There are no rows of numbers below the names.");
        if (width == 0) throw new FormatException("There is nothing to paste.");
        var taken = Enumerable.Range(0, ColumnCount).Where(c => c < column || c >= column + width).Select(c => Heading(c).Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new List<(string Name, string Unit)>();
        for (int c = 0; c < width; c++)
        {
            string name = above > 0 && c < lines[0].Length ? lines[0][c].Trim().Trim('"') : "", unit = above > 1 && c < lines[1].Length ? lines[1][c].Trim().Trim('"', '[', ']') : "";
            // LibreSolvE copies headings as T [C].
            if (above == 1 && System.Text.RegularExpressions.Regex.Match(name, @"^(.+?)\s*\[([^\[\]]*)\]$") is { Success: true } both && both.Groups[2].Value.Any(char.IsLetter)) (name, unit) = (both.Groups[1].Value, both.Groups[2].Value);
            if (name.Length == 0 && column + c < ColumnCount) name = Heading(column + c).Name;
            if (name.Length > 0 && !taken.Add(name)) throw new FormatException($"Two columns would have the name '{name}'.");
            names.Add((name, unit));
        }
        for (int c = 0; c < width; c++)
            for (int n = column + c + 1; names[c].Name.Length == 0; n++) if (taken.Add($"Column{n}")) names[c] = ($"Column{n}", names[c].Unit);
        // Names that change places, such as x and y, would be there twice on the way.
        int old = Math.Min(width, ColumnCount - column);
        var changed = Enumerable.Range(0, old).Where(c => names[c].Name != Heading(column + c).Name).ToList();
        foreach (int c in changed) Rename(column + c, $"~{c}~", Heading(column + c).Unit);
        for (int c = old; c < width; c++) InsertColumn(column + c, names[c].Name, names[c].Unit);
        foreach (int c in changed) Rename(column + c, names[c].Name, Heading(column + c).Unit);
        if (above > 0) for (int c = 0; c < old; c++) if (names[c].Unit.Length > 0) Rename(column + c, Heading(column + c).Name, names[c].Unit);
        if (inNewRows) InsertRows(row, lines.Count - above);
        Paste(row, column, string.Join("\n", lines.Skip(above).Select(l => string.Join('\t', l.Select(cell => cell.Trim())))));
    }

    /// <summary>Whether the user names the columns.</summary>
    public virtual bool NamesColumns => false;

    /// <summary>Gives a column another name and units. Its format and colour stay.</summary>
    /// <exception cref="FormatException">The table has a column of that name.</exception>
    public virtual void Rename(int column, string name, string unit) => throw new FormatException("The columns of this table keep their names.");

    /// <summary>What EES's Format Table window tells of a column, for any cells: how many numbers they have, their sum, average, standard deviation, least and greatest.</summary>
    /// <returns>Null when the cells have no number.</returns>
    public CellStatistics? StatisticsOf(int row, int column, int lastRow, int lastColumn)
    {
        int count = 0;
        double sum = 0, mean = 0, squares = 0, least = double.PositiveInfinity, greatest = double.NegativeInfinity;
        for (int c = Math.Max(0, column); c <= Math.Min(lastColumn, ColumnCount - 1); c++)
            for (int r = Math.Max(0, row); r <= Math.Min(lastRow, RowCount - 1); r++)
            {
                if (this[r, c] is not { Text: null, Number: var x } || !double.IsFinite(x)) continue;
                double away = x - mean;
                sum += x;
                mean += away / ++count;
                squares += away * (x - mean);
                (least, greatest) = (Math.Min(least, x), Math.Max(greatest, x));
            }
        return count == 0 ? null : new(count, sum, mean, count > 1 ? Math.Sqrt(squares / (count - 1)) : 0, least, greatest);
    }

    /// <summary>One line on the chosen cells: the statistics of several, or the value of one with all its digits.</summary>
    public string About(int row, int column, int lastRow, int lastColumn)
    {
        if (row >= RowCount || column >= ColumnCount) return "";
        if (row != lastRow || column != lastColumn) return StatisticsOf(row, column, lastRow, lastColumn)?.ToString() ?? "No numbers in the chosen cells";
        var (name, unit) = Heading(column);
        return EditText(row, column) is { Length: > 0 } value ? $"{name}, row {row + 1}: {value}{(unit.Length > 0 && this[row, column].Text == null ? $" [{unit}]" : "")}" : $"{name}, row {row + 1}";
    }

    public void Clear(int row, int column, int lastRow, int lastColumn)
    {
        for (int r = Math.Max(0, row); r <= Math.Min(lastRow, RowCount - 1); r++)
            for (int c = Math.Max(0, column); c <= Math.Min(lastColumn, ColumnCount - 1); c++) this[r, c] = DataCell.Empty;
    }

    /// <summary>EES's Alter Values. The table grows when <paramref name="last"/> is beyond its end.</summary>
    /// <param name="second">The last value, the increment or the multiplier.</param>
    public void Alter(int column, int first, int last, double value, SeriesKind kind, double second, SeriesPattern pattern = SeriesPattern.None, int every = 0)
    {
        if (first < 0 || last < first) throw new FormatException("The first row must be 1 or more and not after the last row.");
        if (pattern != SeriesPattern.None && every < 1) throw new FormatException("A pattern needs a number of rows.");
        int rows = last - first + 1, terms = pattern switch { SeriesPattern.RepeatEvery => Math.Min(every, rows), SeriesPattern.HoldFor => (rows + every - 1) / every, _ => rows };
        if (kind == SeriesKind.LogarithmicToLast && !(value * second > 0)) throw new FormatException("A logarithmic series needs a first and a last value of the same sign, neither of them 0.");
        if (last >= RowCount) InsertRows(RowCount, last + 1 - RowCount);
        for (int k = 0; k < rows; k++)
        {
            int i = pattern switch { SeriesPattern.RepeatEvery => k % every, SeriesPattern.HoldFor => k / every, _ => k };
            double part = terms > 1 ? (double)i / (terms - 1) : 0;
            this[first + k, column] = new DataCell(kind switch
            {
                SeriesKind.LinearToLast => i > 0 && i == terms - 1 ? second : value + (second - value) * part,
                SeriesKind.Increment => value + i * second,
                SeriesKind.Multiplier => value * Math.Pow(second, i),
                _ => i > 0 && i == terms - 1 ? second : value * Math.Pow(second / value, part)
            });
        }
    }

    private static readonly Regex Reference = new(@"#(\d+)(?:\[([^\[\]]+)\])?");

    /// <summary>
    /// Fills a column by an equation as in EES's Lookup tables: #2 is the value in column 2 of the same row, #2[5] the one in row 5, and #R the
    /// number of the row, so that #2[#R-1] is the value above.
    /// </summary>
    public void Fill(int column, int first, int last, string equation, Func<string, double> evaluate)
    {
        var values = new double[last - first + 1];
        for (int r = first; r <= last; r++)
        {
            string row = Regex.Replace(equation, @"#[Rr]\b", (r + 1).ToString(CultureInfo.InvariantCulture)), cells = Reference.Replace(row, m =>
            {
                int c = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1, at = m.Groups[2].Success ? (int)Math.Round(evaluate(m.Groups[2].Value)) - 1 : r;
                if (c < 0 || c >= ColumnCount) throw new FormatException($"There is no column {c + 1}.");
                if (at < 0 || at >= RowCount) return "0";
                return this[at, c].Number is var v && double.IsFinite(v) ? "(" + ModelFiles.Number(v) + ")" : throw new FormatException($"Row {at + 1} of column {c + 1} has no number.");
            });
            values[r - first] = evaluate(cells);
        }
        for (int r = first; r <= last; r++) this[r, column] = new DataCell(values[r - first]);
    }

    /// <summary>Puts the rows in the order of a column; rows without a value in it go to the end.</summary>
    /// <param name="last">The last row that takes part; the rows outside the range stay where they are.</param>
    /// <param name="onlyThis">Moves the cells of this column alone, away from the rest of their rows.</param>
    public void Sort(int column, bool descending, int first = 0, int last = int.MaxValue, bool onlyThis = false)
    {
        last = Math.Min(last, RowCount - 1);
        if (first < 0 || last < first) throw new FormatException("The first row must be 1 or more and not after the last row.");
        // A text such as 300 [K] counts as the number it begins with; numbers come before other texts.
        var keys = Enumerable.Range(first, last - first + 1).Select(r => (Row: r, Cell: this[r, column])).ToList();
        var full = keys.Where(k => !k.Cell.IsEmpty).Select(k => (k.Row, Number: k.Cell.Text == null ? k.Cell.Number : Evaluation.VariableDirective.NumberIn(k.Cell.Text.Trim()), Text: k.Cell.Text ?? ""));
        var by = Comparer<(int Row, double? Number, string Text)>.Create((a, b) => a.Number is { } x && b.Number is { } y ? x.CompareTo(y) : a.Number != null ? -1 : b.Number != null ? 1 : string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase));
        var order = (descending ? full.OrderByDescending(k => k, by) : full.OrderBy(k => k, by)).Select(k => k.Row).Concat(keys.Where(k => k.Cell.IsEmpty).Select(k => k.Row)).ToList();
        if (onlyThis)
        {
            var cells = order.Select(r => (Cell: this[r, column], Entered: IsEntered(r, column))).ToList();
            for (int i = 0; i < cells.Count; i++) Put(first + i, column, cells[i].Cell, cells[i].Entered);
            return;
        }
        Reorder(Enumerable.Range(0, first).Concat(order).Concat(Enumerable.Range(last + 1, RowCount - 1 - last)).ToList());
    }

    /// <summary>Puts the rows in the order that is given by their old numbers.</summary>
    protected virtual void Reorder(IReadOnlyList<int> order)
    {
        var rows = order.Select(r => Enumerable.Range(0, ColumnCount).Select(c => (Cell: this[r, c], Entered: IsEntered(r, c))).ToArray()).ToList();
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < ColumnCount; c++) Put(r, c, rows[r][c].Cell, rows[r][c].Entered);
        if (Look is not { HasRows: true } look) return;
        var now = new Dictionary<int, int>();
        for (int r = 0; r < order.Count; r++) now[order[r]] = r;
        look.MoveRows(r => now.GetValueOrDefault(r, -1));
    }

    protected virtual void Put(int row, int column, DataCell cell, bool entered) => this[row, column] = cell;
}

/// <summary>A run of the table solves the model with the entered values; empty cells are calculated.</summary>
public sealed class ParametricGrid : GridTable
{
    private readonly EesParametricTable _table;
    private readonly Func<string, string> _unitOf;
    private readonly Func<string, string?>? _formatOf;
    /// <param name="formatOf">The format of a variable, which its column has as well.</param>
    public ParametricGrid(EesParametricTable table, Func<string, string> unitOf, Func<string, string?>? formatOf = null) => (_table, _unitOf, _formatOf) = (table, unitOf, formatOf);
    public override string FormatOf(int column) => _formatOf?.Invoke(_table.Columns[column]) ?? "";
    public EesParametricTable Table => _table;
    public override TableLook Look => _table.Look;
    public override object Source => _table;
    public override string Name => _table.Name;
    public override int RowCount => _table.Rows.Count;
    public override int ColumnCount => _table.Columns.Count;
    public override (string Name, string Unit) Heading(int column) => (_table.Columns[column], _unitOf(_table.Columns[column]));
    public override bool IsEntered(int row, int column) => _table.IsInput[row][column];
    public override DataCell this[int row, int column]
    {
        get => new(_table.Rows[row][column], _table.Text[row][column] is { Length: > 0 } text ? text : null);
        set
        {
            Check(column, value);
            ParametricEdit.Set(_table, row + 1, column, value);
        }
    }
    protected override void Check(int column, string text) => Check(column, Read(text));
    private void Check(int column, DataCell value)
    {
        if (value.Text != null && !ModelScope.IsText(_table.Columns[column])) throw new FormatException($"'{value.Text}' is not a number.");
    }
    protected override void Put(int row, int column, DataCell cell, bool entered)
    {
        this[row, column] = cell;
        _table.IsInput[row][column] = entered;
    }
    public override void InsertRows(int at, int count) => ParametricEdit.InsertRows(_table, at, count);
    public override void DeleteRows(int first, int count) => ParametricEdit.DeleteRows(_table, first + 1, count);
    public override void InsertColumn(int at, string name, string unit = "")
    {
        name = name.Trim();
        // T[1, 2] is the variable T[1,2].
        if (name.EndsWith(']')) name = Regex.Replace(name, @"\s+(?=[\[,\]])|(?<=[\[,])\s+", "");
        if (!ModelScope.IsName(name) && VariableNameIn(name) == null) throw new FormatException($"'{name}' cannot be the name of a variable.");
        if (_table.Columns.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new FormatException($"The table has a column {name} already.");
        ParametricEdit.InsertColumn(_table, at, name);
    }
    private static string? VariableNameIn(string text) => Evaluation.VariableSettings.NameIn(text);
    public override void DeleteColumn(int column) => ParametricEdit.DeleteColumn(_table, column);
    protected override void Order(int[] order)
    {
        T[] Of<T>(IReadOnlyList<T> row) => order.Select(c => row[c]).ToArray();
        string[] names = Of(_table.Columns);
        for (int c = 0; c < names.Length; c++) _table.Columns[c] = names[c];
        for (int r = 0; r < _table.Rows.Count; r++) (_table.Rows[r], _table.IsInput[r], _table.Text[r]) = (Of(_table.Rows[r]), Of(_table.IsInput[r]), Of(_table.Text[r]));
    }

    /// <summary>A new table with empty runs.</summary>
    public static EesParametricTable New(EesDocument document, string name, IEnumerable<string> variables, int runs)
    {
        name = name.Trim();
        if (name.Length == 0) throw new FormatException("The table needs a name.");
        if (document.ParametricTables.Any(t => t.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))) throw new FormatException($"There is a Parametric table '{name}' already.");
        if (runs is < 1 or > 1_000_000) throw new FormatException("The number of runs must be 1 or more.");
        var table = new EesParametricTable { Name = name };
        ParametricEdit.InsertRows(table, 0, runs);
        var grid = new ParametricGrid(table, _ => "");
        foreach (string variable in variables) grid.InsertColumn(grid.ColumnCount, variable);
        if (table.Columns.Count == 0) throw new FormatException("The table needs at least one variable.");
        document.ParametricTables.Add(table);
        return table;
    }

    public static string FreeName(EesDocument document)
        => Enumerable.Range(1, int.MaxValue).Select(i => $"Table {i}").First(n => !document.ParametricTables.Any(t => t.Name.Trim().Equals(n, StringComparison.OrdinalIgnoreCase)));
}

public sealed class LookupGrid : GridTable
{
    private readonly LookupTable _table;
    public LookupGrid(LookupTable table) => _table = table;
    public override string FormatOf(int column) => _table.Formats.GetValueOrDefault(_table.Columns[column], "");
    public override bool TakesFormat => true;
    public override TableLook Look => _table.Look;
    public override void SetFormat(int column, string format)
    {
        if (!Formatting.DisplayFormat.TryRead(format, out var known)) throw new FormatException($"'{format}' is no display format.");
        if (Formatting.DisplayFormat.Say(known) is { Length: > 0 } said) _table.Formats[_table.Columns[column]] = said; else _table.Formats.Remove(_table.Columns[column]);
    }
    public override object Source => _table;
    public override string Name => _table.Name;
    public override int RowCount => _table.Rows.Count;
    public override int ColumnCount => _table.Columns.Count;
    public override (string Name, string Unit) Heading(int column) => (_table.Columns[column], column < _table.Units.Count ? _table.Units[column] : "");
    public override DataCell this[int row, int column]
    {
        get => _table.Text.TryGetValue((row, column), out string? text) ? new(double.NaN, text) : column < _table.Rows[row].Length ? new(_table.Rows[row][column]) : DataCell.Empty;
        set => TableEdit.Set(_table, row + 1, column, value);
    }
    public override void InsertRows(int at, int count) => TableEdit.InsertRows(_table, at, count);
    public override void DeleteRows(int first, int count) => TableEdit.DeleteRows(_table, first + 1, count);
    public override void InsertColumn(int at, string name, string unit = "") => TableEdit.InsertColumn(_table, at, name.Trim() is { Length: > 0 } n ? n : throw new FormatException("The column needs a name."), unit.Trim());
    public override void DeleteColumn(int column) => TableEdit.DeleteColumn(_table, column);
    protected override void Order(int[] order) => TableEdit.OrderColumns(_table, order);
    public override bool NamesColumns => true;
    public override void Rename(int column, string name, string unit) => TableEdit.RenameColumn(_table, column, name, unit);

    public static LookupTable New(LookupTableStore tables, string name, int columns, int rows)
    {
        name = name.Trim();
        if (name.Length == 0) throw new FormatException("The table needs a name.");
        if (tables.GetAllTables().Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new FormatException($"There is a Lookup table '{name}' already.");
        if (columns is < 1 or > 10_000 || rows is < 1 or > 1_000_000) throw new FormatException("The table needs at least one row and one column.");
        var table = new LookupTable(name, Enumerable.Range(1, columns).Select(i => $"Column{i}"));
        TableEdit.InsertRows(table, 0, rows);
        tables.AddTable(table);
        return table;
    }

    public static string FreeName(LookupTableStore tables)
        => Enumerable.Range(1, int.MaxValue).Select(i => $"Lookup {i}").First(n => !tables.GetAllTables().Any(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// EES's Array Editor: the elements of an array in the main program. The equations for them stand between the comments {Array A} and
/// {Array A end}, by which they are found again. A cell takes anything that can be on the right of an equation.
/// </summary>
public sealed class ArrayGrid : GridTable
{
    private readonly List<List<string>> _cells = new();
    /// <summary>What stands in comments behind the elements, by the row and the place in it. A row keeps its list when it moves.</summary>
    private readonly Dictionary<(List<string> Row, int Column), string> _comments = new();
    private readonly string _name;
    private bool _isMatrix;

    private ArrayGrid(string name) => _name = name;
    public override string Name => _name;
    public override int RowCount => _cells.Count;
    public override int ColumnCount => _cells.Count == 0 ? 0 : _cells[0].Count;
    public override (string Name, string Unit) Heading(int column) => (_isMatrix || ColumnCount > 1 ? $"{_name}[i,{column + 1}]" : $"{_name}[i]", "");
    public override DataCell this[int row, int column]
    {
        get => _cells[row][column] is { Length: > 0 } text ? new(double.NaN, text) : DataCell.Empty;
        set => _cells[row][column] = value.IsEmpty ? "" : value.Text ?? ModelFiles.Number(value.Number);
    }

    /// <summary>What is typed stays as it is, with its unit or as the expression it is.</summary>
    public override void Enter(int row, int column, string text)
    {
        Check(column, text);
        _cells[row][column] = text.Trim();
    }
    protected override void Check(int column, string text)
    {
        if (text.Trim().IndexOfAny(new[] { '\n', '\r', '{', '}', ';' }) >= 0) throw new FormatException("A cell takes one value or expression.");
    }
    protected override void Reorder(IReadOnlyList<int> order)
    {
        var rows = order.Select(r => _cells[r]).ToList();
        _cells.Clear();
        _cells.AddRange(rows);
    }

    public override void InsertRows(int at, int count)
    {
        for (int i = 0; i < count; i++) _cells.Insert(Math.Clamp(at, 0, _cells.Count), Enumerable.Repeat("", Math.Max(1, ColumnCount)).ToList());
    }
    public override void DeleteRows(int first, int count) => _cells.RemoveRange(first, Math.Min(count, _cells.Count - first));
    public override void InsertColumn(int at, string name, string unit = "")
    {
        at = Math.Clamp(at, 0, ColumnCount);
        foreach (var row in _cells) row.Insert(at, "");
        MoveComments(c => c < at ? c : c + 1);
        _isMatrix = true;
    }
    public override void DeleteColumn(int column)
    {
        foreach (var row in _cells) row.RemoveAt(column);
        MoveComments(c => c < column ? c : c == column ? -1 : c - 1);
    }
    protected override void Order(int[] order)
    {
        for (int r = 0; r < _cells.Count; r++) _cells[r] = order.Select(c => _cells[r][c]).ToList();
        MoveComments(c => Array.IndexOf(order, c));
    }

    private void MoveComments(Func<int, int> to)
    {
        var moved = _comments.Select(k => (k.Key.Row, Column: to(k.Key.Column), k.Value)).Where(k => k.Column >= 0).ToList();
        _comments.Clear();
        foreach (var (row, column, comment) in moved) _comments[(row, column)] = comment;
    }

    private static string Main(string source)
    {
        // Same length as the source: comments (but not the marks), routines and directive lines are blank.
        string Blank(Match m) => new(m.Value.Select(c => c is '\n' or '\r' ? c : ' ').ToArray());
        source = Regex.Replace(source, @"\{[^{}]*\}|""[^""\r\n]*""|//[^\r\n]*", Blank);
        return Regex.Replace(source, @"(?mis)^[ \t]*(FUNCTION|PROCEDURE|SUBPROGRAM|MODULE)\b.*?^[ \t]*END\b[^\r\n]*", Blank);
    }

    private static readonly Regex Element = new(@"(?m)(?<=^|;)[ \t]*([A-Za-z][^\s=\[\];:,()+\-*/^]*)\[[ \t]*(\d+)[ \t]*(?:,[ \t]*(\d+)[ \t]*)?\][ \t]*=[ \t]*([^;\r\n]*?)[ \t]*(?=;|\r?$)");

    /// <summary>The comments directly behind an element, but not the marks of the Array Editor.</summary>
    private static readonly Regex Comments = new(@"\G(?:[ \t]*(?:\{(?!\u00AD?[ \t]*Array\b)[^{}]*\}|""[^""\r\n]*""|//[^\r\n]*))+", RegexOptions.IgnoreCase);
    private static Match CommentsBehind(string source, Match element) => Comments.Match(source, element.Groups[4].Index + element.Groups[4].Length);

    /// <summary>The arrays with elements that the main program sets one by one.</summary>
    public static IReadOnlyList<string> NamesIn(string source)
        => Element.Matches(Main(source)).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The array as the equations have it, or a new one.</summary>
    public static ArrayGrid Of(string source, string name, int rows = 10, int columns = 1)
    {
        name = name.Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z][^\s=\[\];:,()+\-*/^{}""']*$")) throw new FormatException($"'{name}' cannot be the name of an array.");
        var found = Element.Matches(Main(source)).Where(m => m.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        var grid = new ArrayGrid(found.Count > 0 ? found[0].Groups[1].Value : name) { _isMatrix = found.Any(m => m.Groups[3].Success) || columns > 1 && found.Count == 0 };
        int Index(Group g) => int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i <= 100_000 ? i : throw new FormatException($"{name}[{g.Value}] is outside what the editor can show.");
        if (found.Any(m => Index(m.Groups[2]) == 0 || m.Groups[3].Success && Index(m.Groups[3]) == 0)) throw new FormatException($"{name} has an element with index 0, which the editor cannot show.");
        if (found.Count > 0) (rows, columns) = (found.Max(m => Index(m.Groups[2])), found.Max(m => m.Groups[3].Success ? Index(m.Groups[3]) : 1));
        if (rows < 1 || columns < 1 || (long)rows * columns > 1_000_000) throw new FormatException("The array needs at least one row and one column, and at most a million elements.");
        for (int r = 0; r < rows; r++) grid._cells.Add(Enumerable.Repeat("", columns).ToList());
        foreach (var m in found)
        {
            var (row, column) = (grid._cells[Index(m.Groups[2]) - 1], m.Groups[3].Success ? Index(m.Groups[3]) - 1 : 0);
            row[column] = m.Groups[4].Value;
            if (CommentsBehind(source, m) is { Success: true } comments) grid._comments[(row, column)] = comments.Value.Trim();
        }
        return grid;
    }

    /// <summary>
    /// The equations with the array as it is now. Its elements go between the comments, at the place of the comments or of the first element
    /// there was; equations for them elsewhere in the main program are removed, for they would set the same variables twice.
    /// </summary>
    public string WriteInto(string source)
    {
        string newline = source.Contains("\r\n") ? "\r\n" : "\n";
        string Index(int r, int c) => _isMatrix || ColumnCount > 1 ? $"{r + 1},{c + 1}" : $"{r + 1}";
        var lines = new List<string>();
        for (int r = 0; r < RowCount; r++)
        {
            string line = "";
            for (int c = 0; c < ColumnCount; c++)
            {
                if (_cells[r][c].Length == 0) continue;
                string comment = _comments.GetValueOrDefault((_cells[r], c), "");
                line += (line.Length == 0 || line.EndsWith('\n') ? "" : "; ") + $"{_name}[{Index(r, c)}]={_cells[r][c]}" + (comment.Length > 0 ? " " + comment : "");
                if (comment.Contains("//")) line += newline; // it goes to the end of its line
            }
            if (line.Length > 0) lines.Add(line.TrimEnd('\r', '\n'));
        }
        string block = lines.Count == 0 ? "" : $"{{Array {_name}}}{newline}{string.Join(newline, lines)}{newline}{{Array {_name} end}}";

        string escaped = Regex.Escape(_name);
        var marked = Regex.Match(source, $@"\{{\u00AD?[ \t]*Array[ \t]+{escaped}[ \t]*\}}[\s\S]*?\{{\u00AD?[ \t]*Array[ \t]+{escaped}[ \t]+end[ \t]*\}}(\r?\n)?", RegexOptions.IgnoreCase);
        int at = marked.Success ? marked.Index : -1;
        if (marked.Success) source = source.Remove(marked.Index, marked.Length);
        foreach (var m in Element.Matches(Main(source)).Where(m => m.Groups[1].Value.Equals(_name, StringComparison.OrdinalIgnoreCase)).Reverse())
        {
            int start = m.Index, end = m.Index + m.Length;
            if (CommentsBehind(source, m) is { Success: true } comments) end = Math.Max(comments.Index + comments.Length, end);
            if (end < source.Length && source[end] == ';') end++;
            // A line on which nothing else stands goes with the element.
            int from = source.LastIndexOf('\n', Math.Max(0, start - 1)) + 1, to = source.IndexOf('\n', end) is >= 0 and var next ? next + 1 : source.Length;
            if (start == 0) from = 0;
            if (source[from..start].Trim().Length == 0 && source[end..to].Trim().Length == 0) (start, end) = (from, to);
            source = source.Remove(start, end - start);
            if (!marked.Success) at = start;
            else if (start < at) at -= end - start;
        }
        if (block.Length == 0) return source;
        if (at < 0) return source.TrimEnd() is { Length: > 0 } body ? body + newline + block + newline : block + newline;
        string before = source[..at], after = source[at..];
        if (before.Length > 0 && !before.EndsWith('\n')) before += newline;
        return before + block + newline + after;
    }
}

/// <summary>
/// The .TXT form of EES's Store and Retrieve Parametric Table: a line with the names of the variables, each with its format in parentheses,
/// a line with their units, and a line for each run in which the calculated cells are empty. Tabs separate the columns.
/// </summary>
public static class ParametricTableFile
{
    private static readonly Regex Header = new(@"^\s*(\S+?)\s*(?:\(([ADEFGHNST])(\d+)\))?\s*$", RegexOptions.IgnoreCase);

    public static string Write(EesParametricTable table, EesDocument document)
    {
        var variables = document.Variables.DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        string Format(string column)
        {
            var (style, digits) = variables.TryGetValue(column, out var v) ? v.Format : ((byte)3, (byte)3);
            return ModelScope.IsText(column) ? "S0" : Formatting.DisplayFormat.Say((style, digits)) is { Length: > 0 } said ? said.Length == 1 ? said + "0" : said : "A3";
        }
        var text = new StringBuilder();
        void Line(IEnumerable<string> cells) => text.Append(string.Join('\t', cells)).Append("\r\n");
        Line(table.Columns.Select(c => $"{c} ({Format(c)})"));
        Line(table.Columns.Select(c => variables.TryGetValue(c, out var v) ? v.Units : ""));
        for (int r = 0; r < table.Rows.Count; r++)
            Line(table.Columns.Select((_, c) => !table.IsInput[r][c] ? "" : table.Text[r][c] is { Length: > 0 } s ? s : ModelFiles.Number(table.Rows[r][c])));
        return text.ToString();
    }

    /// <summary>Reads a table and gives the variables that the model does not have yet the units and formats of the file.</summary>
    public static EesParametricTable Read(string text, string name, EesDocument document)
    {
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        if (lines.Length < 2 || lines[0].Trim().Length == 0) throw new InvalidDataException("A Parametric table file has the names of the variables in its first line and their units in the second.");
        var heads = lines[0].TrimEnd('\t').Split('\t').Select(h => Header.Match(h) is { Success: true } m ? m : throw new InvalidDataException($"'{h.Trim()}' in the first line is not the name of a variable.")).ToList();
        var units = lines[1].Split('\t').Select(u => Regex.Replace(u, @"\{[^{}]*\}", "").Trim()).ToList();       // {alternate units}
        var table = new EesParametricTable { Name = name };
        ParametricEdit.InsertRows(table, 0, lines.Length - 2);
        var grid = new ParametricGrid(table, _ => "");
        foreach (var head in heads) grid.InsertColumn(grid.ColumnCount, head.Groups[1].Value);
        for (int r = 2; r < lines.Length; r++)
        {
            var cells = lines[r].Split('\t');
            for (int c = 0; c < Math.Min(cells.Length, heads.Count); c++)
                try { grid.Enter(r - 2, c, cells[c]); }
                catch (FormatException ex) { throw new InvalidDataException($"Line {r + 1}, {table.Columns[c]}: {ex.Message}"); }
        }
        for (int c = 0; c < heads.Count; c++)
        {
            string unit = c < units.Count ? units[c] : "";
            var variable = document.Variables.Find(v => v.Name.Equals(table.Columns[c], StringComparison.OrdinalIgnoreCase));
            if (variable != null) { if (variable.Units.Length == 0) variable.Units = unit; continue; }
            var added = new EesVariableInfo { Name = table.Columns[c], Units = unit, IsStringVariable = ModelScope.IsText(table.Columns[c]) };
            byte digits = byte.TryParse(heads[c].Groups[3].Value, out byte d) ? d : (byte)3;
            if (added.IsStringVariable) added.Format = (Formatting.DisplayFormat.Text, digits);
            else if (Formatting.DisplayFormat.TryRead(heads[c].Groups[2].Value + digits, out var format)) added.Format = format;
            document.Variables.Add(added);
        }
        return table;
    }
}
