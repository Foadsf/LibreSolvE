using System.Buffers.Binary;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Session;
using static LibreSolvE.Core.IO.EesSections;

namespace LibreSolvE.Core.IO;

/// <summary>Between the table records of an .EES file and the tables that LibreSolvE works with.</summary>
internal static class EesTableContent
{
    /// <summary>How EES writes an empty cell: a number too small to be one.</summary>
    public static readonly byte[] Blank = { 0xC7, 0x79, 0x07, 0xEA, 0xE3, 0x1B, 0x3C, 0xA4, 0x12, 0xB3 };
    /// <summary>In front of text cells: a version that EES reads over.</summary>
    private static readonly byte[] TextCellVersion = { 7, (byte)'T', (byte)'1', (byte)'0', (byte)'.', (byte)'5', (byte)'0', (byte)'6', 0, 0, 0, 0, 0, 0, 0, 0 };
    private const byte TypedText = 4;
    private const char UsualWidth = (char)90;

    // ------------------------------------------------------------------ reading

    public static double Number(byte[] values, int row)
    {
        if (values.AsSpan(row * 10, 10).SequenceEqual(Blank)) return double.NaN;
        double value = EesBinaryCodec.ReadFloat80(values, row * 10);
        return double.IsFinite(value) && Math.Abs(value + 9999) > 1e-9 && Math.Abs(value) < 1e200 ? value : double.NaN;
    }

    private static string CellText(byte[] cell) => cell.Length > 1 ? EesBinaryCodec.ReadShortString(cell, 0, cell.Length - 1) : string.Empty;

    /// <summary>"name\r[unit]\n" and a last character that is the width of the column.</summary>
    private static (string Name, string Unit) Caption(Column column)
    {
        string caption = EesBinaryCodec.ReadShortString(column.Header, 0, 255);
        int end = caption.IndexOf('\n');
        if (end >= 0) caption = caption[..end];
        int unit = caption.IndexOf('\r');
        return unit < 0 ? (caption.Trim(), "") : (caption[..unit].Trim(), caption[(unit + 1)..].Trim().TrimStart('[').TrimEnd(']'));
    }

    public static string NameOf(Table table) => table.Settings == null ? "" : EesBinaryCodec.ReadShortString(table.Settings, 0x30, 255).Trim();

    public static void Read(EesSections file, EesDocument document)
    {
        var names = document.Variables.Where(v => v.RecordIndex >= 0).ToDictionary(v => v.RecordIndex + 1, v => v.Name);
        var parametric = file[TableKind.Parametric].Tables;
        for (int i = 0; i < parametric.Count; i++)
        {
            Table from = parametric[i];
            if (from.Columns.Count == 0) continue;
            var table = new EesParametricTable { Name = NameOf(from) is { Length: > 0 } name ? name : $"Table {i + 1}", FileIndex = i };
            table.Columns.AddRange(from.Variables.Select((v, c) => names.GetValueOrDefault(v) is { Length: > 0 } variable ? variable : $"Col{c + 1}"));
            for (int r = 0; r < from.Rows; r++)
            {
                table.Rows.Add(from.Columns.Select((c, k) => IsText(table.Columns[k]) ? double.NaN : Number(c.Values, r)).ToArray());
                table.IsInput.Add(from.Columns.Select(c => c.Status[r] == 1).ToArray());
                table.Text.Add(from.Columns.Select((c, k) => IsText(table.Columns[k]) ? c.Text != null ? CellText(c.Text[r]) : "" : null).ToArray());
            }
            ReadLook(from, table.Columns, table.Look);
            document.ParametricTables.Add(table);
            document.EmbeddedLookupTables.AddTable(AsLookup(table)); // TableValue('Table 1', row, 'Col')
        }

        var lookups = file[TableKind.Lookup].Tables;
        for (int i = 0; i < lookups.Count; i++)
        {
            Table from = lookups[i];
            if (from.Columns.Count == 0) continue;
            var captions = from.Columns.Select(Caption).ToList();
            var table = new LookupTable(NameOf(from) is { Length: > 0 } name ? name : $"Lookup {i + 1}", captions.Select((c, k) => c.Name.Length > 0 ? c.Name : $"Col{k + 1}")) { FileIndex = i };
            table.Units.AddRange(captions.Select(c => c.Unit));
            for (int c = 0; c < from.Columns.Count; c++)
                if (from.Columns[c].Format is { } format && Formatting.DisplayFormat.Say((format[0], format[1])) is { Length: > 0 } said) table.Formats[table.Columns[c]] = said;
            for (int r = 0; r < from.Rows; r++) table.Rows.Add(from.Columns.Select(c => c.Text != null ? double.NaN : Number(c.Values, r)).ToArray());
            for (int c = 0; c < from.Columns.Count; c++)
                if (from.Columns[c].Text is { } cells)
                    for (int r = 0; r < cells.Count; r++) if (CellText(cells[r]) is { Length: > 0 } text) table.Text[(r, c)] = text;
            ReadLook(from, table.Columns, table.Look);
            document.EmbeddedLookupTables.AddTable(table);
        }
    }

    /// <summary>The colour of a column is a character after the one for its width. A row has a byte for a line under it and the number of its colour.</summary>
    private static void ReadLook(Table from, IReadOnlyList<string> columns, TableLook look)
    {
        for (int c = 0; c < columns.Count; c++) look.SetColumn(columns[c], ColourOf(from.Columns[c].Header));
        if (from.RowHeights is { } rows)
            for (int r = 0; r < from.Rows; r++) look.SetRow(r, BinaryPrimitives.ReadInt16LittleEndian(rows.AsSpan(4 * r + 2)), rows[4 * r] != 0);
    }

    private static int ColourOf(byte[] header)
    {
        int last = header[0];
        while (last > 0 && header[last] == 0) last--;
        return last > 0 && header[last] < TableLook.Colours.Count ? header[last] : 0;
    }

    private static LookupTable AsLookup(EesParametricTable table)
    {
        var lookup = new LookupTable(table.Name, table.Columns) { IsParametric = true };
        lookup.Rows.AddRange(table.Rows); // shared, so that solving the table changes both
        for (int r = 0; r < table.Rows.Count; r++) for (int c = 0; c < table.Columns.Count; c++) if (table.Text[r][c] is { Length: > 0 } text) lookup.Text[(r, c)] = text;
        return lookup;
    }

    private static bool IsText(string column) => column.Split('[')[0].EndsWith('$');

    // ------------------------------------------------------------------ writing

    /// <summary>What a table is to hold.</summary>
    private sealed record Content(string Name, IReadOnlyList<(string Name, string Unit)> Columns, int Rows, Func<int, int, DataCell> Cell, Func<int, int, bool> IsTyped)
    {
        /// <summary>The format of a column of its own; null where the table has none.</summary>
        public Func<int, string>? FormatOf { get; init; }
        public TableLook? Look { get; init; }
    }

    private static Content Of(EesParametricTable t) => new(t.Name, t.Columns.ConvertAll(c => (c, "")), t.Rows.Count,
        (r, c) => IsText(t.Columns[c]) ? new DataCell(double.NaN, t.Text[r][c] ?? "") : new DataCell(t.Rows[r][c]), (r, c) => t.IsInput[r][c]) { Look = t.Look };

    private static Content Of(LookupTable t) => new(t.Name, t.Columns.Select((c, i) => (c, i < t.Units.Count ? t.Units[i] : "")).ToList(), t.Rows.Count,
        (r, c) => t.Text.TryGetValue((r, c), out string? text) ? new DataCell(double.NaN, text) : c < t.Rows[r].Length ? new DataCell(t.Rows[r][c]) : DataCell.Empty, (_, _) => true)
        { FormatOf = c => t.Formats.GetValueOrDefault(t.Columns[c], ""), Look = t.Look };

    private static Content Of(DataTable t) => new(t.Name, t.Columns, t.Rows.Count, (r, c) => t.Rows[r][c], (_, _) => true);

    /// <summary>Two tables that would be saved alike. Whether a cell counts as typed matters for Parametric tables only.</summary>
    private static bool Same(Content a, Content b)
    {
        if (a.Name != b.Name || a.Rows != b.Rows || a.Columns.Count != b.Columns.Count) return false;
        if (a.Look is { } one && b.Look is { } other && (one.HasRows || other.HasRows))
            for (int r = 0; r < a.Rows; r++) if (one.RowColour(r) != other.RowColour(r) || one.HasLine(r) != other.HasLine(r)) return false;
        for (int c = 0; c < a.Columns.Count; c++)
        {
            if (a.Look?.ColumnColour(a.Columns[c].Name) != b.Look?.ColumnColour(b.Columns[c].Name)) return false;
            if (a.Columns[c] != b.Columns[c] || a.FormatOf?.Invoke(c) != b.FormatOf?.Invoke(c)) return false;
            for (int r = 0; r < a.Rows; r++) if (a.IsTyped(r, c) != b.IsTyped(r, c) || !SameCell(a.Cell(r, c), b.Cell(r, c))) return false;
        }
        return true;
    }

    private static bool SameCell(DataCell a, DataCell b) => (a.Text ?? "") == (b.Text ?? "") && (a.Number.Equals(b.Number) || a.Number == b.Number);

    /// <summary>Puts the tables of <paramref name="document"/> into the file. Tables that are as they were in <paramref name="before"/> keep their bytes.</summary>
    /// <param name="indexOf">The number of a variable in the file, from 1.</param>
    /// <returns>For every kind of table, the new numbers of the tables by their old ones; 0 for a table that is gone.</returns>
    public static Dictionary<TableKind, int[]> Write(EesSections file, EesDocument document, EesDocument before, Func<string, ushort> indexOf)
    {
        var numbers = new Dictionary<TableKind, int[]>();
        var oldParametric = before.ParametricTables.ToDictionary(t => t.FileIndex);
        numbers[TableKind.Parametric] = Replace(file[TableKind.Parametric], document.ParametricTables.Select(t => (t.FileIndex, Of(t))).ToList(), i => oldParametric.TryGetValue(i, out var old) ? Of(old) : null, _ => false,
            (old, oldContent, now) => Encode(TableKind.Parametric, old, oldContent, now, indexOf));

        // Tables with the name of an earlier one cannot be seen in LibreSolvE; they stay.
        var lookups = document.EmbeddedLookupTables.GetAllTables().Where(t => !t.IsParametric && !t.IsFromFile && t.Rows.Count > 0 && t.Columns.Count > 0).ToList();
        var oldLookups = before.EmbeddedLookupTables.GetAllTables().Where(t => t.FileIndex >= 0).ToDictionary(t => t.FileIndex);
        numbers[TableKind.Lookup] = Replace(file[TableKind.Lookup], lookups.Select(t => (t.FileIndex, Of(t))).ToList(), i => oldLookups.TryGetValue(i, out var old) ? Of(old) : null, i => !oldLookups.ContainsKey(i),
            (old, oldContent, now) => Encode(TableKind.Lookup, old, oldContent, now, indexOf));

        // The Arrays and Integral windows show the latest solution.
        if (document.SolvedArrays is { } arrays) Solved(TableKind.Arrays, arrays);
        if (document.SolvedIntegral is { } integral) Solved(TableKind.Integral, integral);
        return numbers;

        void Solved(TableKind kind, DataTable table)
        {
            TableGroup group = file[kind];
            if (table.Rows.Count == 0 || table.Columns.Count == 0) return;
            int at = Math.Max(0, group.Tables.FindIndex(t => t.Columns.Count > 0 && (group.Tables.Count == 1 || NameOf(t).Equals(table.Name, StringComparison.OrdinalIgnoreCase))));
            Table? old = at < group.Tables.Count && group.Tables[at].Columns.Count > 0 ? group.Tables[at] : null;
            Content? was = old == null ? null : Decoded(old);
            Content now = Of(table) with { Name = old != null ? was!.Name : table.Name };
            if (was != null && Same(was with { IsTyped = (_, _) => true }, now)) return;
            Table changed = Encode(kind, old, was, now, indexOf);
            if (at < group.Tables.Count) group.Tables[at] = changed;
            else group.Tables.Add(changed);
            if (group.Active < 1) group.Active = 1;
        }
    }

    private static Content Decoded(Table table)
    {
        var captions = table.Columns.Select(Caption).ToList();
        return new Content(NameOf(table), captions, table.Rows, (r, c) => table.Columns[c].Text is { } text ? new DataCell(double.NaN, CellText(text[r])) : new DataCell(Number(table.Columns[c].Values, r)), (r, c) => table.Columns[c].Status[r] == 1);
    }

    private static int[] Replace(TableGroup group, List<(int FileIndex, Content Now)> tables, Func<int, Content?> before, Func<int, bool> stays, Func<Table?, Content?, Content, Table> encode)
    {
        var numbers = new int[group.Tables.Count + 1];
        var result = new List<Table>();
        bool changed = false;
        // First what was in the file, in its order, then what is new.
        for (int i = 0; i < group.Tables.Count; i++)
        {
            int at = tables.FindIndex(t => t.FileIndex == i);
            Table old = group.Tables[i];
            if (at < 0 && !stays(i) && old.Columns.Count > 0) { changed = true; continue; }
            if (at >= 0 && before(i) is { } was && !Same(was, tables[at].Now)) { old = encode(old, was, tables[at].Now); changed = true; }
            result.Add(old);
            numbers[i + 1] = result.Count;
        }
        foreach (var (index, now) in tables.Where(t => t.FileIndex < 0 && t.Now.Rows > 0 && t.Now.Columns.Count > 0)) { result.Add(encode(null, null, now)); changed = true; }
        if (!changed) return numbers;
        if (group.Tables.Count == 0) group.HasSettings = 1;
        for (int i = 0; i < result.Count; i++) if (result[i].Settings is { } settings && EesSections.I(settings, 0) is var number && number != i + 1)
        {
            // Numbered from 1 in the order of the tabs.
            result[i].Settings = settings = (byte[])settings.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(settings, i + 1);
        }
        group.Tables = result;
        group.Active = Math.Clamp(group.Active, Math.Min(1, result.Count), result.Count);
        return numbers;
    }

    private static Table Encode(TableKind kind, Table? old, Content? was, Content now, Func<string, ushort> indexOf)
    {
        var table = new Table { Rows = now.Rows, Version = old?.Version, ArraysFlag = old?.ArraysFlag ?? new byte[] { 1, 0 } };
        table.Settings = old?.Settings != null ? (byte[])old.Settings.Clone() : NewSettings();
        SetNumber(4, now.Rows); SetNumber(8, now.Columns.Count);
        SetNumber(12, now.Rows + 1); SetNumber(16, now.Columns.Count + 1);
        if (NameOf(table) != now.Name) EesBinaryCodec.WriteShortString(now.Name, table.Settings, 0x30, 255);
        if ((old?.RowHeights != null || now.Look is { HasRows: true }) && now.Rows <= short.MaxValue)
        {
            table.RowHeights = new byte[4 * now.Rows];
            for (int r = 0; r < now.Rows; r++)
            {
                table.RowHeights[4 * r] = now.Look?.HasLine(r) == true ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteInt16LittleEndian(table.RowHeights.AsSpan(4 * r + 2), (short)(now.Look?.RowColour(r) ?? -1));
            }
        }
        if (kind == TableKind.Parametric) table.Variables = now.Columns.Select(c => indexOf(c.Name)).ToArray();

        var free = Enumerable.Range(0, was?.Columns.Count ?? 0).ToList();
        for (int c = 0; c < now.Columns.Count; c++)
        {
            // The column it was, also when columns before it were inserted or removed.
            int from = free.FindIndex(i => was!.Columns[i].Name.Equals(now.Columns[c].Name, StringComparison.OrdinalIgnoreCase));
            if (from < 0 && was?.Columns.Count == now.Columns.Count && free.Contains(c)) from = free.IndexOf(c); // renamed
            Column? source = null;
            int sourceIndex = -1;
            if (from >= 0) { sourceIndex = free[from]; source = old!.Columns[sourceIndex]; free.RemoveAt(from); }
            table.Columns.Add(EncodeColumn(kind, source, was, sourceIndex, now, c));
        }
        if (table.Columns.Exists(c => c.Text != null)) table.Version ??= (byte[])TextCellVersion.Clone();
        return table;

        void SetNumber(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(table.Settings.AsSpan(at), value);
    }

    private static byte[] NewSettings()
    {
        var settings = new byte[TableSettingsSize];
        foreach (var (at, value) in new[] { (0, 1), (24, 1), (28, 1), (32, 363), (36, 480) }) BinaryPrimitives.WriteInt32LittleEndian(settings.AsSpan(at), value);
        return settings;
    }

    private static Column EncodeColumn(TableKind kind, Column? source, Content? was, int sourceIndex, Content now, int c)
    {
        bool isText = kind == TableKind.Parametric ? IsText(now.Columns[c].Name) : Enumerable.Range(0, now.Rows).Any(r => now.Cell(r, c).Text != null) || source?.Text != null && Enumerable.Range(0, now.Rows).All(r => now.Cell(r, c).IsEmpty);
        var column = new Column { Header = source != null ? (byte[])source.Header.Clone() : NewHeader(), Values = new byte[10 * now.Rows], Status = new byte[now.Rows], Format = kind == TableKind.Parametric ? null : (byte[]?)source?.Format?.Clone() ?? new byte[] { 3, 3, 0 } };
        var (name, unit) = now.Columns[c];
        int colour = now.Look?.ColumnColour(name) ?? (source == null ? 0 : ColourOf(source.Header));
        if (source == null || was!.Columns[sourceIndex] != now.Columns[c] || ColourOf(source.Header) != colour)
        {
            string old = source == null ? "" : EesBinaryCodec.ReadShortString(source.Header, 0, 255);
            char width = old.LastIndexOf('\n') is >= 0 and var end && end + 1 < old.Length ? old[end + 1] : UsualWidth;
            // The caption of a column of a Parametric table can have the units of the variable in it.
            string caption = kind == TableKind.Parametric && source != null ? old.Split('\n')[0].TrimEnd((char)ColourOf(source.Header), '\0') : name + (unit.Length > 0 ? $"\r[{unit}]" : "");
            if (width < 8) width = UsualWidth;
            EesBinaryCodec.WriteShortString(caption + "\n" + width + (colour > 0 ? ((char)colour).ToString() : ""), column.Header, 0, 255);
        }
        if (isText) column.Text = new List<byte[]>(now.Rows);
        if (column.Format is { } format && isText != (format[0] == TypedText)) format[0] = isText ? TypedText : (byte)3;
        // A format that was not changed keeps its bytes.
        if (!isText && column.Format is { } shown && now.FormatOf?.Invoke(c) is { } chosen && chosen != Formatting.DisplayFormat.Say((shown[0], shown[1])) && Formatting.DisplayFormat.TryRead(chosen, out var style))
            (shown[0], shown[1]) = style;
        for (int r = 0; r < now.Rows; r++)
        {
            DataCell cell = now.Cell(r, c);
            // All 80 bits stay where the value is the same.
            bool same = source != null && r < was!.Rows && SameCell(was.Cell(r, sourceIndex), cell);
            Span<byte> value = column.Values.AsSpan(10 * r, 10);
            if (same) source!.Values.AsSpan(10 * r, 10).CopyTo(value);
            else if (double.IsFinite(cell.Number)) EesBinaryCodec.WriteFloat80(cell.Number, column.Values, 10 * r);
            else Blank.CopyTo(value);
            bool typed = now.IsTyped(r, c);
            column.Status[r] = same && was!.IsTyped(r, sourceIndex) == typed ? source!.Status[r] : typed ? (byte)1 : (byte)0;
            if (!isText) continue;
            if (same && source!.Text != null) { column.Text!.Add(source.Text[r]); continue; }
            byte[] text = EesBinaryCodec.EncodeCp1252(cell.Text ?? (double.IsFinite(cell.Number) ? ModelFiles.Number(cell.Number) : ""));
            int length = Math.Min(text.Length, 255);
            var stored = new byte[length + 1];
            stored[0] = (byte)length;
            text.AsSpan(0, length).CopyTo(stored.AsSpan(1));
            column.Text!.Add(stored);
        }
        return column;
    }

    /// <summary>The heading of a column in an old file, which is only a caption.</summary>
    public static byte[] HeaderOf(byte[] caption)
    {
        byte[] header = NewHeader();
        caption.CopyTo(header, 0);
        return header;
    }

    private static byte[] NewHeader()
    {
        var header = new byte[ColumnHeaderSize];
        // 7 numbers that are not set: 256 + 256 + 4 + 4 + 32 + 1 + 1 + 7 bytes from the start.
        for (int i = 0; i < 7; i++) Blank.CopyTo(header, 561 + 10 * i);
        return header;
    }
}
