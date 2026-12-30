using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Session;

/// <summary>The directives that take effect before or inside a solution: $Import, $ImportText, $OpenLookup, $ClearLookup, $StopCriteria and $CopyToLookup.</summary>
internal static class InputDirectives
{
    private static IEnumerable<CommandText> Those(IEnumerable<string> directives, params string[] names) =>
        directives.Select(CommandText.Parse).Where(d => names.Contains(d.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>Opens and clears the Lookup tables that $OpenLookup and $ClearLookup name, and reads the values of the $Import directives.</summary>
    public static (Dictionary<string, double> Numbers, Dictionary<string, string> Texts) Read(IReadOnlyList<string> directives, EesFileNode model, LseRunOptions options, LookupTableStore tables)
    {
        var numbers = new Dictionary<string, double>(options.Overrides ?? new(), StringComparer.OrdinalIgnoreCase);
        var texts = new Dictionary<string, string>(options.TextOverrides ?? new(), StringComparer.OrdinalIgnoreCase);
        var wanted = Those(directives, "$Import", "$ImportText", "$OpenLookup", "$ClearLookup").ToList();
        if (wanted.Count == 0) return (numbers, texts);
        var scope = ModelScope.BeforeSolving(model, options, tables);
        foreach (var directive in wanted)
        {
            if (directive.Name.Equals("$OpenLookup", StringComparison.OrdinalIgnoreCase))
            {
                string opened = OpenLookup(directive, scope, tables, options.BaseDirectory);
                if (directive.Arguments.Count < 2) continue;
                string variable = directive.Arguments[1];
                if (!ModelScope.IsText(variable)) throw new FormatException($"$OpenLookup: {variable} is to have the name of the table, so it must be a string variable such as {variable}$.");
                texts[variable] = opened;
                scope.Set(variable, new DataCell(double.NaN, opened));
                continue;
            }
            if (directive.Name.Equals("$ClearLookup", StringComparison.OrdinalIgnoreCase))
            {
                string name = scope.Text(directive.Need(0, "the name of a Lookup table"));
                if (!tables.TryGetTable(name, out var table)) throw new KeyNotFoundException($"$ClearLookup: there is no Lookup table '{name}'.");
                var (row, lastRow) = directive.Option("R") is { Length: > 0 } r ? scope.Range(r) : (1, table.Rows.Count);
                var (column, lastColumn) = directive.Option("C") is { Length: > 0 } c ? scope.Range(c) : (1, table.Columns.Count);
                TableEdit.Clear(table, row, column, lastRow, lastColumn);
                continue;
            }
            foreach (var (name, cell) in Import(directive, scope, options.BaseDirectory, options.Clipboard, needClipboard: false))
            {
                if (cell.Text != null) { if (options.TextOverrides?.ContainsKey(name) != true) texts[name] = cell.Text; }
                else if (options.Overrides?.ContainsKey(name) != true) numbers[name] = cell.Number;
                scope.Set(name, cell);
            }
        }
        return (numbers, texts);
    }

    /// <summary>$OpenLookup 'file' Name$ /Rename='Table'. As in EES, a table that is already open stays, with what was changed in it, until the file changes.</summary>
    private static string OpenLookup(CommandText directive, ModelScope scope, LookupTableStore tables, string? folder)
    {
        string word = directive.Need(0, "the name of a file");
        if (word.StartsWith('?')) throw new FormatException("$OpenLookup: write the name of the file in place of the question mark.");
        if (directive.Has("Format")) throw new NotSupportedException("$OpenLookup: a format file is not supported.");
        string path = ModelFiles.Resolve(scope.Text(word), folder);
        if (!File.Exists(path)) throw new FileNotFoundException($"$OpenLookup: there is no file '{path}'.");
        string name = directive.Option("Rename") is { Length: > 0 } given ? scope.Text(given) : Path.GetFileNameWithoutExtension(path);
        var from = (path, File.GetLastWriteTimeUtc(path));
        if (tables.GetAllTables().Any(t => t.OpenedFrom == from && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return name;
        var table = LookupTableStore.LoadFile(path);
        (table.Name, table.OpenedFrom) = (name, from);
        tables.AddTable(table);
        return name;
    }

    /// <summary>The values that an Import or ImportText line reads, with the variables they are for.</summary>
    public static List<(string Name, DataCell Cell)> Import(CommandText directive, ModelScope scope, string? folder, TextClipboard? clipboard, bool needClipboard)
    {
        var result = new List<(string, DataCell)>();
        string file = scope.Text(directive.Need(0, "the name of a file"));
        bool lines = directive.Name.TrimStart('$').Equals("ImportText", StringComparison.OrdinalIgnoreCase);
        string? content;
        if (ModelFiles.IsClipboard(file))
        {
            content = clipboard?.Text;
            if (string.IsNullOrWhiteSpace(content)) return needClipboard ? throw new InvalidOperationException($"{directive.Name}: the clipboard has no text.") : result;
        }
        else
        {
            string path = ModelFiles.Resolve(file, folder);
            if (!File.Exists(path)) throw new FileNotFoundException($"{directive.Name}: there is no file '{path}'.");
            content = File.ReadAllText(path);
        }
        int skip = directive.Option("SkipLines") is { Length: > 0 } s ? scope.Integer(s) : 0;
        var values = lines
            ? content.Split('\n').Skip(skip).Select(l => l.TrimEnd('\r')).Select(l => new DataCell(double.NaN, l.Length > 1 && l[0] == '\'' && l[^1] == '\'' ? l[1..^1] : l)).ToList()
            : ModelFiles.Values(content, skip);
        int next = 0;
        foreach (string word in directive.Arguments.Skip(1))
            foreach (string name in scope.Names(word))
            {
                if (next >= values.Count) throw new InvalidDataException($"{directive.Name}: '{file}' holds {values.Count} values, which is not enough for {name}.");
                var cell = values[next++];
                bool text = ModelScope.IsText(name);
                if (!text && cell.Text != null) throw new InvalidDataException($"{directive.Name}: '{cell.Text}' in '{file}' is not a number for {name}.");
                if (text && cell.Text == null) cell = new DataCell(double.NaN, ModelFiles.Number(cell.Number));
                result.Add((name, cell));
                scope.Set(name, cell);
            }
        return result;
    }

    public static void ApplyStopCriteria(IReadOnlyList<string> directives, SolverSettings settings)
    {
        foreach (var directive in Those(directives, "$StopCriteria", "$StopCrit")) ApplyStopCriteria(directive, settings, w => double.Parse(w, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Iterations, Residuals, Variables (the change of variables) and Time, which may be abbreviated.</summary>
    public static void ApplyStopCriteria(CommandText directive, SolverSettings settings, Func<string, double> number)
    {
        foreach (string word in directive.Arguments)
        {
            string[] sides = word.Split('=', 2);
            if (sides.Length != 2) throw new FormatException($"{directive.Name}: '{word}' is not of the form Residuals=1e-6.");
            double value = number(sides[1]);
            if (!(value > 0)) throw new FormatException($"{directive.Name}: {word} must be more than 0.");
            string key = sides[0].Trim().ToUpperInvariant();
            if (key.StartsWith("IT")) settings.MaxIterations = (int)Math.Min(value, int.MaxValue);
            else if (key.StartsWith("RES")) settings.Tolerance = value;
            else if (key.StartsWith("VAR")) settings.ChangeTolerance = value;
            else if (key.StartsWith("TIME")) settings.MaxTimeSeconds = value;
            else throw new FormatException($"{directive.Name}: '{sides[0]}' is not a stop criterion. They are Iterations, Residuals, Variables and Time.");
        }
    }

    /// <summary>$CopyToLookup /T /C /R 'Table' 'Column\Units' Row Var1 X[1..N]</summary>
    public static void CopyToLookups(IReadOnlyList<string> directives, VariableStore solution, LookupTableStore tables, string? folder)
    {
        var copies = Those(directives, "$CopyToLookup").ToList();
        if (copies.Count == 0) return;
        var scope = new ModelScope(ModelSession.Given(solution), tables, folder);
        foreach (var copy in copies) CopyToLookup(copy, scope, tables);
    }

    public static LookupTable CopyToLookup(CommandText copy, ModelScope scope, LookupTableStore tables)
    {
        string name = scope.Text(copy.Need(0, "the name of a Lookup table")), column = scope.Text(copy.Need(1, "the name of a column"));
        int row = scope.Integer(copy.Need(2, "a row"));
        if (!tables.TryGetTable(name, out var table))
        {
            if (!copy.Has("T")) throw new KeyNotFoundException($"{copy.Name}: there is no Lookup table '{name}'; the option /T makes one.");
            tables.AddTable(table = new LookupTable(name));
        }
        var (heading, unit) = TableEdit.Heading(column);
        int c = TableEdit.ColumnOf(table, heading);
        if (c < 0)
        {
            if (!copy.Has("C")) throw new KeyNotFoundException($"{copy.Name}: table '{name}' has no column '{heading}'; the option /C makes one.");
            TableEdit.InsertColumn(table, c = table.Columns.Count, heading, unit);
        }
        else if (unit.Length > 0) TableEdit.SetUnit(table, c, unit);
        foreach (string variable in copy.Arguments.Skip(3).SelectMany(scope.Names))
        {
            if (row < 1) throw new ArgumentOutOfRangeException(nameof(copy), $"{copy.Name}: row {row} does not exist; the first is 1.");
            if (row > table.Rows.Count && !copy.Has("R")) break; // without /R, EES fills the rows there are
            TableEdit.Set(table, row++, c, scope.Value(variable));
        }
        return table;
    }
}

/// <summary>Changes to a Lookup table. Rows count from 1, columns from 0.</summary>
internal static class TableEdit
{
    /// <summary>"Column\Units"</summary>
    public static (string Name, string Unit) Heading(string text)
    {
        int slash = text.IndexOf('\\');
        return slash < 0 ? (text, "") : (text[..slash], text[(slash + 1)..].Trim('[', ']'));
    }

    public static int ColumnOf(LookupTable table, string column) =>
        table.Columns.FindIndex(c => c.Equals(column, StringComparison.OrdinalIgnoreCase)) is >= 0 and var found ? found
        : int.TryParse(column.TrimStart('#'), out int number) && number >= 1 && number <= table.Columns.Count ? number - 1 : -1;

    public static int NeedColumn(LookupTable table, string column) => ColumnOf(table, column) is >= 0 and var c ? c : throw new KeyNotFoundException($"Table '{table.Name}' has no column '{column}'.");

    public static void SetUnit(LookupTable table, int column, string unit)
    {
        while (table.Units.Count < table.Columns.Count) table.Units.Add("");
        table.Units[column] = unit;
    }

    public static void Set(LookupTable table, int row, int column, DataCell cell)
    {
        InsertRows(table, table.Rows.Count, row - table.Rows.Count);
        if (table.Rows[row - 1].Length < table.Columns.Count) table.Rows[row - 1] = Resized(table.Rows[row - 1], table.Columns.Count);
        table.Rows[row - 1][column] = cell.Number;
        if (cell.Text != null) table.Text[(row - 1, column)] = cell.Text;
        else table.Text.Remove((row - 1, column));
    }

    private static double[] Resized(double[] row, int width) => Enumerable.Range(0, width).Select(i => i < row.Length ? row[i] : double.NaN).ToArray();

    public static void Clear(LookupTable table, int row, int column, int lastRow, int lastColumn)
    {
        for (int r = Math.Max(1, row); r <= Math.Min(lastRow, table.Rows.Count); r++)
            for (int c = Math.Max(1, column); c <= Math.Min(lastColumn, table.Columns.Count); c++) Set(table, r, c - 1, DataCell.Empty);
    }

    public static void InsertRows(LookupTable table, int after, int count)
    {
        after = Math.Clamp(after, 0, table.Rows.Count);
        for (int i = 0; i < count; i++) table.Rows.Insert(after, Resized(Array.Empty<double>(), table.Columns.Count));
        if (count > 0) MoveText(table, (r, c) => (r >= after ? r + count : r, c));
        table.Look.InsertRows(after, count);
    }

    public static void DeleteRows(LookupTable table, int first, int count)
    {
        int last = Math.Min(first + count - 1, table.Rows.Count);
        if (first < 1 || last < first) return;
        table.Rows.RemoveRange(first - 1, last - first + 1);
        table.Look.DeleteRows(first - 1, last - first + 1);
        MoveText(table, (r, c) => r < first - 1 ? (r, c) : r >= last ? (r - (last - first + 1), c) : null);
    }

    public static void InsertColumn(LookupTable table, int after, string name, string unit)
    {
        if (table.Columns.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"Table '{table.Name}' already has a column '{name}'.");
        after = Math.Clamp(after, 0, table.Columns.Count);
        for (int r = 0; r < table.Rows.Count; r++)
        {
            var cells = Resized(table.Rows[r], table.Columns.Count).ToList();
            cells.Insert(after, double.NaN);
            table.Rows[r] = cells.ToArray();
        }
        while (table.Units.Count < table.Columns.Count) table.Units.Add("");
        table.Columns.Insert(after, name);
        table.Units.Insert(after, unit);
        MoveText(table, (r, c) => (r, c >= after ? c + 1 : c));
    }

    public static void RenameColumn(LookupTable table, int column, string name, string unit)
    {
        string old = table.Columns[column];
        name = name.Trim();
        if (name.Length == 0) throw new FormatException("The column needs a name.");
        if (Enumerable.Range(0, table.Columns.Count).Any(c => c != column && table.Columns[c].Equals(name, StringComparison.OrdinalIgnoreCase))) throw new FormatException($"Table '{table.Name}' already has a column '{name}'.");
        if (name != old)
        {
            int colour = table.Look.ColumnColour(old);
            table.Look.SetColumn(old, 0);
            table.Columns[column] = name;
            table.Look.SetColumn(name, colour);
            if (table.Formats.Remove(old, out string? format)) table.Formats[name] = format;
        }
        SetUnit(table, column, unit.Trim().Trim('[', ']'));
    }

    public static void DeleteColumn(LookupTable table, int column)
    {
        for (int r = 0; r < table.Rows.Count; r++) table.Rows[r] = Resized(table.Rows[r], table.Columns.Count).Where((_, c) => c != column).ToArray();
        table.Look.SetColumn(table.Columns[column], 0);
        table.Formats.Remove(table.Columns[column]);
        table.Columns.RemoveAt(column);
        if (column < table.Units.Count) table.Units.RemoveAt(column);
        MoveText(table, (r, c) => c == column ? null : (r, c > column ? c - 1 : c));
    }

    /// <param name="order">For each new place the column that comes there.</param>
    public static void OrderColumns(LookupTable table, int[] order)
    {
        while (table.Units.Count < table.Columns.Count) table.Units.Add("");
        var (names, units) = (order.Select(c => table.Columns[c]).ToList(), order.Select(c => table.Units[c]).ToList());
        for (int c = 0; c < order.Length; c++) (table.Columns[c], table.Units[c]) = (names[c], units[c]);
        for (int r = 0; r < table.Rows.Count; r++) { double[] row = Resized(table.Rows[r], order.Length); table.Rows[r] = order.Select(c => row[c]).ToArray(); }
        MoveText(table, (r, c) => (r, Array.IndexOf(order, c)));
    }

    private static void MoveText(LookupTable table, Func<int, int, (int, int)?> to)
    {
        var cells = table.Text.ToList();
        table.Text.Clear();
        foreach (var ((r, c), text) in cells) if (to(r, c) is { } moved) table.Text[moved] = text;
    }
}
