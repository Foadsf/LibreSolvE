using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Diagrams;

/// <summary>Writes a drawing as an enhanced Windows metafile, the form in which a .EES file holds its pictures.</summary>
internal sealed class MetafileWriter
{
    // Whole numbers only are allowed, so a pixel has this many steps.
    private const int Steps = 16;
    private readonly MemoryStream _stream = new();
    private int _records;

    public static byte[] Write(IEnumerable<SceneItem> items, double left, double top, double width, double height)
    {
        (width, height) = (Math.Max(1, width), Math.Max(1, height));
        var to = new MetafileWriter();
        int w = (int)Math.Ceiling(width), h = (int)Math.Ceiling(height);
        // Three handles: the first one is reserved, then come a pen and a brush.
        to.Record(1, 0, 0, w, h, 0, 0, (int)Math.Round(width * 2540 / 96), (int)Math.Round(height * 2540 / 96), 0x464D4520, 0x10000, 0, 0, 3, 0, 0, 0, 9600, 9600, 2540, 2540, 0, 0, 0, 2540000, 2540000);
        to.Record(17, 8);
        to.Record(9, (int)Math.Round(width * Steps), (int)Math.Round(height * Steps));
        to.Record(10, (int)Math.Round(left * Steps), (int)Math.Round(top * Steps));
        to.Record(11, w, h);
        to.Record(12, 0, 0);
        to.Record(18, 1);
        to.Record(22, 24);
        foreach (SceneItem item in items) to.Add(item);
        to.Record(14, 0, 0, 20);
        byte[] all = to._stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(48), all.Length);
        BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(52), to._records);
        return all;
    }

    /// <summary>A picture made of pixels, 0xRRGGBB or -1 for nothing.</summary>
    public static byte[] Write(int[,] pixels) => Write(new[] { new SceneImage(0, 0, pixels.GetLength(0), pixels.GetLength(1), pixels) }, 0, 0, pixels.GetLength(0), pixels.GetLength(1));

    private void Record(int type, params int[] fields) => Record(type, fields, Array.Empty<byte>());

    private void Record(int type, int[] fields, byte[] rest)
    {
        int size = 8 + 4 * fields.Length + (rest.Length + 3) / 4 * 4;
        var record = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(record, type);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), size);
        for (int i = 0; i < fields.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8 + 4 * i), fields[i]);
        rest.CopyTo(record, 8 + 4 * fields.Length);
        _stream.Write(record);
        _records++;
    }

    private static int At(double v) => (int)Math.Round(v * Steps);
    private static int ColorOf(string color)
    {
        int rgb = int.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v & 0xFFFFFF : 0;
        return (rgb & 0xFF) << 16 | rgb & 0xFF00 | rgb >> 16;
    }

    private static int[] Around(IEnumerable<ScenePoint> points) => SceneTransform.Around(points.ToArray()) is var b ? new[] { (int)b.Left, (int)b.Top, (int)Math.Ceiling(b.Right), (int)Math.Ceiling(b.Bottom) } : Array.Empty<int>();

    private void Add(SceneItem item)
    {
        switch (item)
        {
            case ScenePath { Points.Count: > 1 } p: Figures(new[] { new SceneFigure(p.Points, p.Closed) }, p.Stroke, p.Width, p.Fill, p.Dash); break;
            case SceneFigures f: Figures(f.Figures.Where(g => g.Points.Count > 1).ToArray(), f.Stroke, f.Width, f.Fill, f.Dash, f.EvenOdd); break;
            case SceneText t: Text(t); break;
            case SceneImage i: Image(i); break;
        }
    }

    private void Figures(IReadOnlyList<SceneFigure> figures, string? stroke, double width, string? fill, string dash, bool evenOdd = true)
    {
        if (figures.Count == 0) return;
        Record(38, 1, stroke == null ? 5 : dash switch { "dashed" => 1, "dotted" => 2, "dashdot" => 3, _ => 0 }, At(width), 0, stroke == null ? 0 : ColorOf(stroke));
        Record(39, 2, fill == null ? 1 : 0, fill == null ? 0 : ColorOf(fill), 0);
        Record(37, 1);
        Record(37, 2);
        Record(19, evenOdd ? 1 : 2);
        // Open lines with a filling are filled too, as on the screen, but closed only for that.
        bool closed = fill != null || figures.All(f => f.Closed);
        if (closed)
        {
            var fields = new List<int>(Around(figures.SelectMany(f => f.Points))) { figures.Count, figures.Sum(f => f.Points.Count) };
            fields.AddRange(figures.Select(f => f.Points.Count));
            foreach (var point in figures.SelectMany(f => f.Points)) { fields.Add(At(point.X)); fields.Add(At(point.Y)); }
            Record(8, fields.ToArray());
        }
        else
            foreach (var figure in figures)
            {
                var points = figure.Closed ? figure.Points.Append(figure.Points[0]).ToArray() : figure.Points;
                Record(4, Around(points).Append(points.Count).Concat(points.SelectMany(p => new[] { At(p.X), At(p.Y) })).ToArray());
            }
        // Windows takes back the tools of its own (white brush, black pen) before these go.
        Record(37, unchecked((int)0x80000000));
        Record(37, unchecked((int)0x80000007));
        Record(40, 1);
        Record(40, 2);
    }

    private void Text(SceneText text)
    {
        double turn = text.Angle * Math.PI / 180, length = text.Length > 0 ? text.Length : TextWidth.Of(text.Runs, text.Size);
        double along = text.Anchor switch { SceneAnchor.Middle => -length / 2, SceneAnchor.End => -length, _ => 0 };
        Record(24, ColorOf(text.Color));
        foreach (TextRun run in text.Runs)
        {
            if (run.Text.Length == 0) continue;
            double size = text.Size * (run.Level == 0 ? 1 : 0.72), up = run.Level * 0.38 * text.Size;
            double x = text.X + along * Math.Cos(turn) - up * Math.Sin(turn), y = text.Y - along * Math.Sin(turn) - up * Math.Cos(turn);
            var font = new byte[92 + 232];
            void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(font.AsSpan(at), value);
            Put(0, -At(size));
            Put(8, (int)Math.Round(text.Angle * 10));
            Put(12, (int)Math.Round(text.Angle * 10));
            Put(16, run.Bold ? 700 : 400);
            (font[20], font[21], font[23]) = ((byte)(run.Italic ? 1 : 0), (byte)(run.Underlined ? 1 : 0), 1);
            Encoding.Unicode.GetBytes((text.Font ?? "Arial") is { Length: > 31 } face ? face[..31] : text.Font ?? "Arial").CopyTo(font, 28);
            Record(82, new[] { 1 }, font);
            Record(37, 1);
            byte[] letters = Encoding.Unicode.GetBytes(run.Text);
            byte[] padded = new byte[(letters.Length + 3) / 4 * 4 + 4 * run.Text.Length];
            letters.CopyTo(padded, 0);
            // How far each letter reaches; whole steps that add up to the length of the text.
            double end = 0;
            for (int i = 0, was = 0; i < run.Text.Length; i++)
            {
                end += TextWidth.Of(run.Text[i].ToString(), size, run.Bold);
                BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(padded.Length - 4 * run.Text.Length + 4 * i), At(end) - was);
                was = At(end);
            }
            Record(84, new[] { (int)x, (int)(y - size), (int)(x + end), (int)y, 1, 0x3F800000, 0x3F800000, At(x), At(y), run.Text.Length, 76, 0, 0, 0, -1, -1, 76 + (letters.Length + 3) / 4 * 4 }, padded);
            Record(37, unchecked((int)0x8000000D));
            Record(40, 1);
            along += end;
        }
    }

    private void Image(SceneImage image)
    {
        int w = image.Pixels.GetLength(0), h = image.Pixels.GetLength(1), stride = (3 * w + 3) / 4 * 4;
        if (w == 0 || h == 0) return;
        var data = new byte[40 + stride * h];
        void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
        Put(0, 40);
        Put(4, w);
        Put(8, h);
        Put(12, 1 | 24 << 16);
        Put(20, stride * h);
        for (int y = 0; y < h; y++)
            for (int x = 0, at = 40 + (h - 1 - y) * stride; x < w; x++, at += 3)
            {
                int rgb = image.Pixels[x, y] is var p && p < 0 ? 0xFFFFFF : p;
                (data[at], data[at + 1], data[at + 2]) = ((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16));
            }
        Record(81, new[] { (int)image.X, (int)image.Y, (int)(image.X + image.Width), (int)(image.Y + image.Height), At(image.X), At(image.Y), 0, 0, w, h, 80, 40, 120, stride * h, 0, 0x00CC0020, At(image.Width), At(image.Height) }, data);
    }
}
