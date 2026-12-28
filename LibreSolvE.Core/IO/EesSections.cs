using System.Buffers.Binary;

namespace LibreSolvE.Core.IO;

/// <summary>
/// Everything in a native .EES file that follows the variables, record by record: tables, plots, windows and the
/// Diagram. <see cref="Read"/> accepts only files in which every record is where it should be, and
/// <see cref="Write"/> gives the same bytes back, so a change to one table leaves all else as EES wrote it.
/// This is the layout since EES 9.37; older files had no sizes in front of their records.
/// </summary>
internal sealed class EesSections
{
    public const int ColumnHeaderSize = 0x296, TableSettingsSize = 899, CurveSize = 0x20C, PlotTextSize = 0x198, ShapeSize = 0xA5, PlotWindowSize = 0x488, DiagramTextSize = 0x18D;

    public enum TableKind { Parametric, Lookup, Arrays, Integral }

    public sealed class Column
    {
        public byte[] Header = new byte[ColumnHeaderSize];
        public byte[] Values = Array.Empty<byte>();
        /// <summary>One byte for each row: 1 for a value that was typed.</summary>
        public byte[] Status = Array.Empty<byte>();
        /// <summary>Number style (4 = text), decimals and highlighting. Parametric tables use the format of the variable.</summary>
        public byte[]? Format;
        /// <summary>The cells of a text column; only in files that <see cref="Table.Version"/> marks as holding them.</summary>
        public List<byte[]>? Text;
    }

    public sealed class Table
    {
        /// <summary>Position, name and font of the table window.</summary>
        public byte[]? Settings;
        /// <summary>A version tag and 8 bytes; tables with text cells have it.</summary>
        public byte[]? Version;
        public int Rows;
        public byte[]? RowHeights;
        /// <summary>For Parametric tables: the variables of the columns, by their number in the file from 1.</summary>
        public ushort[] Variables = Array.Empty<ushort>();
        public byte[] ArraysFlag = { 1, 0 };
        public List<Column> Columns = new();
    }

    public sealed class TableGroup
    {
        public byte HasSettings = 1;
        public int Active;
        public List<Table> Tables = new();
    }

    public sealed class Curve
    {
        public byte[] Record = Array.Empty<byte>();
        /// <summary>All x, then all y, as 80-bit numbers.</summary>
        public byte[] Points = Array.Empty<byte>();
        /// <summary>The record of an error bar may have no size in front.</summary>
        public bool HasSize = true;
        public CurveRole Role;
    }

    public enum CurveRole { Curve, ErrorBars, Companion }

    public sealed class Shape
    {
        public byte[] Record = Array.Empty<byte>();
        /// <summary>The points of a polygon, or a picture or formatted text.</summary>
        public byte[]? Data;
        // On the Diagram window only:
        public List<Shape>? Parts;
        public List<int>? Members;
        /// <summary>Check boxes: caption, statements when off, statements when on. Radio groups: a caption, then a caption and statements for each button.</summary>
        public List<byte[]>? Strings;
        public List<DiagramText>? Texts;
    }

    public sealed class Plot
    {
        public List<Curve> Curves = new();
        public List<byte[]> Texts = new();
        public List<Shape> Shapes = new();
        public byte[] Window = Array.Empty<byte>();
    }

    /// <summary>A text, input, output, button or drop-down list on the Diagram window.</summary>
    public sealed class DiagramText
    {
        public byte[] Record = new byte[DiagramTextSize];
        /// <summary>A length byte and the text.</summary>
        public byte[] Text = { 0 };
        /// <summary>For a child window: 8 bytes with the size and a Windows metafile.</summary>
        public byte[]? Picture;
        public byte[]? PictureFrame;
        internal int PictureCount = 1;
        public List<DiagramText> Options = new();
    }

    public TableGroup[] Tables = { new(), new(), new(), new() };
    public int AfterTables;
    public List<Plot> Plots = new();
    public byte[] Settings = new byte[0x200];
    public int WindowSize = 0x13;
    public List<byte[]> Windows = new();
    public ushort AfterWindows;
    public byte[]? BackgroundFrame;
    public byte[]? Background;
    public List<DiagramText> DiagramTexts = new();
    public byte[] DiagramStrings = Array.Empty<byte>();
    /// <summary>The Diagram of an old file could not be read.</summary>
    public bool LacksDiagram;
    public List<Shape> DiagramShapes = new();
    /// <summary>What LibreSolvE does not change: information on the variables of subprograms, Min/Max and Uncertainty settings, colours, constants, the Report window and comments.</summary>
    public byte[] Rest = Array.Empty<byte>();

    public TableGroup this[TableKind kind] => Tables[(int)kind];

    /// <summary>The text behind a length byte. What stands after it is left over from longer texts.</summary>
    public static string TextOf(byte[] text)
    {
        string all = text.Length > 1 ? EesBinaryCodec.ReadShortString(text, 0, Math.Min(255, text.Length - 1)) : "";
        int end = all.IndexOf('\0');
        return end < 0 ? all : all[..end];
    }

    /// <summary>A text with its length byte; the record of the text keeps the length and the text as well.</summary>
    public static byte[] ToShortString(string text, byte[] record)
    {
        byte[] letters = EesBinaryCodec.EncodeCp1252(text.Length > 255 ? text[..255] : text);
        BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(0x49), (short)letters.Length);
        byte[] counted = letters.Prepend((byte)letters.Length).ToArray();
        counted.CopyTo(record, 0x4B);
        return counted;
    }

    private static readonly string[] UsualColors = { "000000", "FF0000", "0000FF", "408000", "800080", "004080", "00FFFF", "00FF00", "008080", "FFFF80", "808080", "FF80FF", "C0C0C0", "800000", "808040", "4080FF" };

    /// <summary>Those of a model without tables, plots and diagram, with the usual places of the windows.</summary>
    public static EesSections New()
    {
        var all = new EesSections { AfterWindows = 2, DiagramStrings = new byte[1] };
        BinaryPrimitives.WriteInt16LittleEndian(all.Settings.AsSpan(3), 400); // steps and tolerance of an integral
        EesBinaryCodec.WriteFloat80(1e-4, all.Settings, 5);
        new byte[] { 2, 0, 1, 3, 0x95, 1, 0x20 }.CopyTo(all.Settings, 0x25);
        all.Settings[0x2F] = 0x80;

        // Left, top, right, bottom of the 12 windows, all of them closed or behind the Equations window.
        for (int i = 0; i < 12; i++)
        {
            var window = new byte[0x13];
            foreach (var (at, value) in new[] { (0, 10 + 12 * i), (2, 53 + 12 * i), (4, 730), (6, 474) }) BinaryPrimitives.WriteInt16LittleEndian(window.AsSpan(at), (short)value);
            all.Windows.Add(window);
        }

        // The first object of the Diagram is its Calculate button, not shown.
        var button = new DiagramText { Text = new byte[] { 9, (byte)'C', (byte)'a', (byte)'l', (byte)'c', (byte)'u', (byte)'l', (byte)'a', (byte)'t', (byte)'e' } };
        button.Record[0] = 11;
        button.Record[0x13] = button.Record[0x15] = 10;
        button.Record[0x43] = 1;
        button.Record[0x49] = 9;
        button.Text.CopyTo(button.Record, 0x4B);
        all.DiagramTexts.Add(button);

        using var stream = new MemoryStream();
        using var rest = new BinaryWriter(stream);
        rest.Write((ushort)0); rest.Write(0x85);                    // no subprograms
        const int limits = 200;
        var minMax = new byte[4 + 18 + 4 * (limits + 1) + 0x136 + 5 * (limits + 1) + 8];
        BinaryPrimitives.WriteInt32LittleEndian(minMax, limits);
        minMax.AsSpan(0x16, 4 * (limits + 1)).Fill(0xFF);           // no variables chosen
        // Steps and tolerances of Min/Max and uncertainty calculations.
        foreach (var (at, value) in new[] { (0x43E, -4e-3), (0x448, 5e-4), (0x452, 0.02), (0x45C, 1e-3), (0x466, 1e-5) }) EesBinaryCodec.WriteFloat80(value, minMax, at);
        rest.Write(minMax);
        rest.Write(UsualColors.Length);
        for (int i = 0; i < UsualColors.Length; i++) Sized(rest, System.Text.Encoding.ASCII.GetBytes($"\rColor{(char)('A' + i)}={UsualColors[i]}"));
        rest.Write(0); rest.Write(0x128);                           // no constants
        rest.Write(0); rest.Write(1); rest.Write(0); rest.Write(-2); rest.Write(0); // no report and comments
        all.Rest = stream.ToArray();
        return all;
    }

    /// <summary>Null when the bytes do not have this layout.</summary>
    /// <param name="isText">Whether variable number n, from 1, holds text.</param>
    public static EesSections? Read(byte[] data, Func<int, bool> isText)
    {
        try
        {
            var reader = new Reader(data, isText);
            EesSections all = reader.Read();
            // Without this a file with something unknown in it could be damaged by saving it.
            return all.Write().AsSpan().SequenceEqual(data) ? all : null;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The tables and plots of a file from before EES 9.37 in the records of today. Null when they are not
    /// where they should be. Those files had shorter records: a column began with its caption only, and a plot had its title among its texts.
    /// </summary>
    public static EesSections? ReadOld(byte[] data, Func<int, bool> isText)
    {
        try
        {
            var reader = new Reader(data, isText);
            EesSections all = reader.ReadOld();
            all.LacksDiagram = !reader.HasOldDiagram;
            return all;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException) { return null; }
    }

    private const int OldColumnHeaderSize = 31, OldTableSettingsSize = 0x283, OldPlotTextSize = 0x98;

    private sealed class Reader(byte[] data, Func<int, bool> isText)
    {
        private bool _old;

        public EesSections ReadOld()
        {
            _old = true;
            EesSections all = New();
            for (int kind = 0; kind < 4; kind++) ReadTables(all.Tables[kind], (TableKind)kind);
            all.AfterTables = I32();
            int plots = U16();
            for (int i = 0; i < plots; i++) all.Plots.Add(ReadPlot());
            HasOldDiagram = ReadOldDiagram(all);
            return all;
        }

        public bool HasOldDiagram { get; private set; }

        /// <summary>
        /// The Diagram: the same records as today without the fields added since. No size tells where it starts, so it is
        /// looked for: a count, that many windows of 19 bytes and then the settings of the Diagram, its first text.
        /// </summary>
        private bool ReadOldDiagram(EesSections all)
        {
            const int window = 0x13, text = 0x4B, shape = 0x73;
            int from = _at;
            for (int start = from; start < data.Length - 200; start++)
            {
                int windows = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start)), after = start + 2 + windows * window;
                if (windows is < 5 or > 500 || after + 8 + text > data.Length || data[after + 8] != 11 || BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(after + 2)) is < 0 or > 1) continue;
                try
                {
                    var texts = new List<DiagramText>();
                    var stored = new List<byte[]>();
                    _at = start + 2;
                    for (int i = 0; i < windows; i++) stored.Add(Take(window));
                    ushort afterWindows = U16();
                    byte[]? frame = null, background = null;
                    if (I32() > 0) (frame, background) = (Take(8), Sized());
                    int count = U16();
                    for (int i = 0; i < count; i++)
                    {
                        texts.Add(ReadText(text));
                        i += texts[^1].Options.Count;
                    }
                    byte[] strings = Sized();
                    List<Shape> shapes = ReadShapes(shape);
                    (all.Windows, all.AfterWindows, all.BackgroundFrame, all.Background) = (stored, afterWindows, frame, background);
                    (all.DiagramTexts, all.DiagramStrings, all.DiagramShapes) = (texts, strings, shapes);
                    return true;
                }
                catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException) { }
            }
            _at = from;
            return false;
        }

        /// <summary>A record with room for what was added to it since.</summary>
        private byte[] Enlarged(byte[] record, int size)
        {
            Array.Resize(ref record, size);
            return record;
        }

        private int _at;

        private byte[] Take(int count)
        {
            if (count < 0 || count > data.Length - _at) throw new InvalidDataException($"No record of {count} bytes at {_at}.");
            _at += count;
            return data[(_at - count).._at];
        }

        private ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        private int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        private byte[] Sized() => Take(I32());

        private int Size(int expected)
        {
            int size = I32();
            return size == expected ? size : throw new InvalidDataException($"Records of {size} instead of {expected} bytes at {_at}.");
        }

        private byte[] Sized(int expected) => Take(Size(expected));

        public EesSections Read()
        {
            var all = new EesSections();
            for (int kind = 0; kind < 4; kind++) ReadTables(all.Tables[kind], (TableKind)kind);
            all.AfterTables = I32();
            int plots = U16();
            for (int i = 0; i < plots; i++) all.Plots.Add(ReadPlot());
            all.Settings = Sized(0x200);
            int windows = U16();
            all.WindowSize = I32();
            for (int i = 0; i < windows; i++) all.Windows.Add(Take(all.WindowSize));
            all.AfterWindows = U16();
            if (I32() is > 0 and var pictures)
            {
                all.BackgroundCount = pictures;
                all.BackgroundFrame = Take(8);
                all.Background = Sized();
            }
            int texts = U16();
            Size(DiagramTextSize);
            for (int i = 0; i < texts; i++)
            {
                all.DiagramTexts.Add(ReadText());
                i += all.DiagramTexts[^1].Options.Count;
            }
            all.DiagramStrings = Sized();
            all.DiagramShapes = ReadShapes();
            int rest = _at;
            U16();
            Size(0x85); // the first record of what follows
            all.Rest = data[rest..];
            return all;
        }

        private void ReadTables(TableGroup group, TableKind kind)
        {
            int count = I32();
            if (count == 0) return;
            if (count is < 0 or > 10000) throw new InvalidDataException("Too many tables.");
            group.HasSettings = Take(1)[0];
            group.Active = I32();
            for (int i = 0; i < count; i++)
            {
                byte[]? settings = group.HasSettings == 0 ? null : _old ? Enlarged(Take(OldTableSettingsSize), TableSettingsSize) : Sized(TableSettingsSize);
                Table table = ReadTable(kind);
                table.Settings = settings;
                group.Tables.Add(table);
            }
        }

        private Table ReadTable(TableKind kind)
        {
            var table = new Table();
            int columns = (short)U16();
            if (columns == 0) return table;
            if (columns < 0)
            {
                columns = -columns;
                table.Version = Take(16);
            }
            int rows = (short)U16();
            if (rows == -0x7FFD) rows = I32();
            if (rows == 0) throw new InvalidDataException("A table without rows.");
            if (rows < 0)
            {
                rows = -rows;
                table.RowHeights = Take(checked(4 * rows));
            }
            table.Rows = rows;
            if (kind == TableKind.Parametric) table.Variables = Enumerable.Range(0, columns).Select(_ => U16()).ToArray();
            if (kind == TableKind.Arrays) table.ArraysFlag = Take(2);
            for (int c = 0; c < columns; c++)
            {
                var column = new Column { Header = _old ? EesTableContent.HeaderOf(Take(OldColumnHeaderSize)) : Take(ColumnHeaderSize), Values = Take(checked(10 * rows)), Status = Take(rows) };
                if (kind != TableKind.Parametric) column.Format = Take(3);
                bool text = column.Format is { } format ? format[0] == 4 : isText(table.Variables[c]);
                if (text && table.Version != null) column.Text = Enumerable.Range(0, rows).Select(_ => Sized()).ToList();
                table.Columns.Add(column);
            }
            return table;
        }

        private Plot ReadPlot()
        {
            var plot = new Plot();
            int curves = U16();
            while (plot.Curves.Count < curves)
            {
                Curve curve = Add(true, CurveRole.Curve);
                byte[] r = curve.Record;
                bool x = I(r, 0x8D) != 0 && S(r, 0xEC) != -9999, y = I(r, 0x91) != 0 && S(r, 0xEE) != -9999;
                if (!x && !y) continue;
                Add(S(r, 0x95) != 1, CurveRole.ErrorBars);
                if (I(r, 0xF4) != 0 || I(r, 0xF8) != 0) Add(true, CurveRole.Companion);

                Curve Add(bool hasSize, CurveRole role)
                {
                    byte[] record = hasSize ? Sized(CurveSize) : Take(CurveSize);
                    int points = role == CurveRole.Curve ? BinaryPrimitives.ReadUInt16LittleEndian(record) : BinaryPrimitives.ReadUInt16LittleEndian(plot.Curves[^1].Record);
                    plot.Curves.Add(new Curve { Record = record, HasSize = hasSize, Role = role, Points = Take(20 * points) });
                    return plot.Curves[^1];
                }
            }
            int texts = U16();
            if (_old) return OldPlot(plot, texts);
            Size(PlotTextSize);
            for (int i = 0; i < texts; i++) plot.Texts.Add(Take(PlotTextSize));
            int shapes = U16();
            Size(ShapeSize);
            for (int i = 0; i < shapes; i++)
            {
                var shape = new Shape { Record = Take(ShapeSize) };
                if (shape.Record[0] is 3 or 9) shape.Data = Sized();
                plot.Shapes.Add(shape);
            }
            plot.Window = Sized(PlotWindowSize);
            return plot;
        }

        private Plot OldPlot(Plot plot, int texts)
        {
            string title = "";
            for (int i = 0; i < texts; i++)
            {
                byte[] text = Enlarged(Take(OldPlotTextSize), PlotTextSize);
                text.AsSpan(0, 81).CopyTo(text.AsSpan(OldPlotTextSize)); // the text is there again, with room for 255 characters
                if (S(text, 0x65) == -99) title = EesBinaryCodec.ReadShortString(text, 0, 80);
                else plot.Texts.Add(text);
            }
            if (U16() != 0) throw new InvalidDataException("Lines and boxes on a plot of an old file.");
            int size = I32();
            if (size is < 0x30 or > PlotWindowSize) throw new InvalidDataException($"A plot window of {size} bytes.");
            plot.Window = Enlarged(Take(size), PlotWindowSize);
            EesBinaryCodec.WriteShortString(title, plot.Window, 0x1BF, 255);
            return plot;
        }

        /// <summary>The record of a text of the Diagram, followed by the text. Before 9.37 the colours stood only at their old place.</summary>
        private DiagramText ReadRecord(int size)
        {
            byte[] record = Take(size);
            byte[] words = Take(S(record, 0x49) + 1);
            if (size < DiagramTextSize)
            {
                record = Enlarged(record, DiagramTextSize);
                words.AsSpan(0, Math.Min(words.Length, 256)).CopyTo(record.AsSpan(0x4B));
                record.AsSpan(0x1F, 4).CopyTo(record.AsSpan(0x16E));
                record.AsSpan(0x1B, 4).CopyTo(record.AsSpan(0x172));
            }
            return new DiagramText { Record = record, Text = words };
        }

        private DiagramText ReadText(int size = DiagramTextSize)
        {
            DiagramText text = ReadRecord(size);
            if (S(text.Record, 0x3D) == -2)
            {
                text.PictureFrame = Array.Empty<byte>();
                if (I32() is > 0 and var pictures)
                {
                    text.PictureCount = pictures;
                    text.PictureFrame = Take(8);
                    text.Picture = Sized();
                }
            }
            if (I(text.Record, 5) != 0)
                for (int i = S(text.Record, 0x41); i > 0; i--)
                    text.Options.Add(ReadRecord(size));
            return text;
        }

        private List<Shape> ReadShapes(int size = ShapeSize)
        {
            var shapes = new List<Shape>();
            int count = U16();
            if (size == ShapeSize) Size(ShapeSize);
            for (int i = 0; i < count; i++)
            {
                var shape = new Shape { Record = Enlarged(Take(size), ShapeSize) };
                shapes.Add(shape);
                int type = shape.Record[0];
                if (type > 11) throw new InvalidDataException($"An unknown object {type}.");
                if (type == 4)
                {
                    // The texts of a group: all that remains of the list.
                    shape.Texts = new List<DiagramText>();
                    while (++i < count) shape.Texts.Add(ReadText(size == ShapeSize ? DiagramTextSize : 0x4B));
                    break;
                }
                if (I(shape.Record, 0x67) != 0)
                {
                    if (type == 11) shape.Members = Enumerable.Range(0, I32() & 0xFFFF).Select(_ => I32()).ToList();
                    else shape.Parts = ReadShapes(size);
                }
                switch (type)
                {
                    case 3 or 5 or 9: shape.Data = Sized(); break;
                    case 7: shape.Strings = new List<byte[]> { Sized(), Sized(), Sized() }; break;
                    case 8:
                        shape.Strings = new List<byte[]> { Sized() };
                        for (int n = I32() & 0xFFFF; n > 0; n--)
                        {
                            shape.Strings.Add(Sized());
                            shape.Strings.Add(Sized());
                        }
                        break;
                }
            }
            return shapes;
        }
    }

    private int BackgroundCount = 1;

    public static short S(byte[] record, int at) => BinaryPrimitives.ReadInt16LittleEndian(record.AsSpan(at));
    public static int I(byte[] record, int at) => BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(at));

    public byte[] Write()
    {
        using var stream = new MemoryStream();
        using var to = new BinaryWriter(stream);
        for (int kind = 0; kind < 4; kind++) WriteTables(to, Tables[kind], (TableKind)kind);
        to.Write(AfterTables);
        to.Write((ushort)Plots.Count);
        foreach (Plot plot in Plots) WritePlot(to, plot);
        Sized(to, Settings);
        to.Write((ushort)Windows.Count);
        to.Write(WindowSize);
        foreach (byte[] window in Windows) to.Write(window);
        to.Write(AfterWindows);
        if (Background == null) to.Write(0);
        else
        {
            to.Write(BackgroundCount);
            to.Write(BackgroundFrame!);
            Sized(to, Background);
        }
        to.Write((ushort)DiagramTexts.Sum(t => 1 + t.Options.Count));
        to.Write(DiagramTextSize);
        foreach (DiagramText text in DiagramTexts) WriteText(to, text);
        Sized(to, DiagramStrings);
        WriteShapes(to, DiagramShapes);
        to.Write(Rest);
        return stream.ToArray();
    }

    private static void Sized(BinaryWriter to, byte[] record)
    {
        to.Write(record.Length);
        to.Write(record);
    }

    private static void WriteTables(BinaryWriter to, TableGroup group, TableKind kind)
    {
        to.Write(group.Tables.Count);
        if (group.Tables.Count == 0) return;
        to.Write(group.HasSettings);
        to.Write(group.Active);
        foreach (Table table in group.Tables)
        {
            if (group.HasSettings != 0) Sized(to, table.Settings!);
            to.Write((short)(table.Version != null ? -table.Columns.Count : table.Columns.Count));
            if (table.Columns.Count == 0) continue;
            if (table.Version != null) to.Write(table.Version);
            if (table.Rows > short.MaxValue)
            {
                to.Write((short)-0x7FFD);
                to.Write(table.Rows);
            }
            else to.Write((short)(table.RowHeights != null ? -table.Rows : table.Rows));
            if (table.RowHeights != null) to.Write(table.RowHeights);
            if (kind == TableKind.Parametric) foreach (ushort variable in table.Variables) to.Write(variable);
            if (kind == TableKind.Arrays) to.Write(table.ArraysFlag);
            foreach (Column column in table.Columns)
            {
                to.Write(column.Header);
                to.Write(column.Values);
                to.Write(column.Status);
                if (column.Format != null) to.Write(column.Format);
                if (column.Text != null) foreach (byte[] cell in column.Text) Sized(to, cell);
            }
        }
    }

    private static void WritePlot(BinaryWriter to, Plot plot)
    {
        to.Write((ushort)plot.Curves.Count);
        foreach (Curve curve in plot.Curves)
        {
            if (curve.HasSize) to.Write(CurveSize);
            to.Write(curve.Record);
            to.Write(curve.Points);
        }
        to.Write((ushort)plot.Texts.Count);
        to.Write(PlotTextSize);
        foreach (byte[] text in plot.Texts) to.Write(text);
        to.Write((ushort)plot.Shapes.Count);
        to.Write(ShapeSize);
        foreach (Shape shape in plot.Shapes)
        {
            to.Write(shape.Record);
            if (shape.Data != null) Sized(to, shape.Data);
        }
        Sized(to, plot.Window);
    }

    private static void WriteText(BinaryWriter to, DiagramText text)
    {
        to.Write(text.Record);
        to.Write(text.Text);
        if (text.PictureFrame != null)
        {
            to.Write(text.Picture != null ? text.PictureCount : 0);
            if (text.Picture != null)
            {
                to.Write(text.PictureFrame);
                Sized(to, text.Picture);
            }
        }
        foreach (DiagramText option in text.Options)
        {
            to.Write(option.Record);
            to.Write(option.Text);
        }
    }

    private static void WriteShapes(BinaryWriter to, List<Shape> shapes)
    {
        to.Write((ushort)shapes.Sum(s => 1 + (s.Texts?.Sum(t => 1) ?? 0)));
        to.Write(ShapeSize);
        foreach (Shape shape in shapes)
        {
            to.Write(shape.Record);
            if (shape.Texts != null) foreach (DiagramText text in shape.Texts) WriteText(to, text);
            if (shape.Members != null)
            {
                to.Write(shape.Members.Count);
                foreach (int member in shape.Members) to.Write(member);
            }
            if (shape.Parts != null) WriteShapes(to, shape.Parts);
            if (shape.Data != null) Sized(to, shape.Data);
            if (shape.Strings == null) continue;
            for (int i = 0; i < shape.Strings.Count; i++)
            {
                if (i == 1 && shape.Record[0] == 8) to.Write((shape.Strings.Count - 1) / 2);
                Sized(to, shape.Strings[i]);
            }
            if (shape.Record[0] == 8 && shape.Strings.Count == 1) to.Write(0);
        }
    }
}
