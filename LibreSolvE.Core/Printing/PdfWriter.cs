using System.Globalization;
using System.IO.Compression;
using System.Text;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Printing;

/// <summary>
/// Writes pages as PDF with the fonts that every PDF reader has. Places are in points from the top left corner.
/// </summary>
public sealed class PdfWriter
{
    private static readonly string[] Fonts =
    {
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique", "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique", "Symbol"
    };
    private const int Times = 4, Courier = 8, SymbolFont = 12;

    // The widths of the letters from space to ~ of Times, in thousandths of the size.
    private static readonly short[] TimesWidths = { 250,333,408,500,500,833,778,180,333,333,500,564,250,333,250,278,500,500,500,500,500,500,500,500,500,500,278,278,564,564,564,444,921,722,667,667,722,611,556,722,722,333,389,722,611,889,722,722,556,722,667,556,611,722,722,944,722,722,611,333,278,333,469,500,333,444,500,444,500,444,333,500,500,278,278,500,278,778,500,500,500,500,333,389,278,500,500,722,500,500,444,480,200,480,541 };
    // The letters of the Symbol font by the Latin letter of their key.
    private static readonly short[] SymbolCapitals = { 722,667,722,612,611,763,603,722,333,631,722,686,889,722,722,768,741,556,592,611,690,439,768,645,795,611 };
    private static readonly short[] SymbolLetters = { 631,549,549,494,439,521,411,603,329,603,549,549,576,521,549,549,521,549,603,439,576,713,686,493,686,494 };

    private sealed class Page
    {
        public double Width, Height;
        public readonly StringBuilder Content = new();
        public readonly List<int> Images = new();
    }

    private readonly List<Page> _pages = new();
    private readonly List<(byte[] Colors, byte[]? Shape, int Width, int Height)> _images = new();
    private Page Now => _pages.Count > 0 ? _pages[^1] : throw new InvalidOperationException("There is no page yet.");
    public int PageCount => _pages.Count;

    public void NewPage(double width, double height) => _pages.Add(new Page { Width = width, Height = height });

    private static string N(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
    private static string ColorOf(string hex, string command)
    {
        int c = int.Parse(hex.TrimStart('#')[..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return $"{N((c >> 16 & 255) / 255.0)} {N((c >> 8 & 255) / 255.0)} {N((c & 255) / 255.0)} {command}\n";
    }

    // ------------------------------------------------------------------ text

    private readonly record struct Piece(int Font, byte[] Letters, double At, double Up, double Size);

    private static int FontOf(string? family, bool bold, bool italic) => (family switch
    {
        null => 0,
        _ when family.Contains("Times") || family.Contains("Roman") || family.Contains("Schoolbook") || family.Contains("Bookman") || family.Contains("Serif") => Times,
        _ when family.Contains("Courier") || family.Contains("Mono") || family.Contains("Consolas") => Courier,
        _ => 0
    }) + (bold ? 1 : 0) + (italic ? 2 : 0);

    private static double WidthOf(int font, byte letter)
    {
        if (font is >= Courier and < SymbolFont) return 600;
        if (font == SymbolFont) return letter switch { >= (byte)'A' and <= (byte)'Z' => SymbolCapitals[letter - 'A'], >= (byte)'a' and <= (byte)'z' => SymbolLetters[letter - 'a'], 0xA5 => 713, 0xAE => 987, 0xF2 => 274, 0xE5 => 713, 0xD1 => 713, 0xA2 => 247, 0xD7 => 250, _ => 549 };
        if (letter is < 32 or > 126) return letter is 0xB0 or 0xB2 or 0xB3 or 0xB9 ? 370 : letter == 0xB7 ? 278 : letter is >= 0xC0 and <= 0xDE ? 700 : 556;
        return font >= Times ? TimesWidths[letter - 32] : 1000 * TextWidth.Of(((char)letter).ToString(), 1, (font & 1) == 1);
    }

    /// <summary>Which font has each letter and where it goes. Accents that no font has beside a letter are put above it.</summary>
    private static (List<Piece> Pieces, double Width) Layout(IEnumerable<TextRun> runs, double size, string? family)
    {
        var pieces = new List<Piece>();
        double at = 0;
        foreach (TextRun run in runs)
        {
            int plain = FontOf(family, run.Bold, run.Italic);
            double runSize = run.Level == 0 ? size : 0.7 * size, runUp = run.Level switch { > 0 => 0.38 * size, < 0 => -0.2 * size, _ => 0 };
            var letters = new List<byte>();
            (int Font, double Up, double Size, double At) now = (plain, runUp, runSize, at);
            double last = 0; // the width of the letter before an accent

            void Flush()
            {
                if (letters.Count > 0) pieces.Add(new Piece(now.Font, letters.ToArray(), now.At, now.Up, now.Size));
                letters.Clear();
            }
            void Put(int font, byte letter, double up, double height)
            {
                if (letters.Count == 0 || font != now.Font || up != now.Up || height != now.Size) { Flush(); now = (font, up, height, at); }
                letters.Add(letter);
                at += last = WidthOf(font, letter) * height / 1000;
            }

            foreach (char c in Known(run.Text))
            {
                int digit = "₀₁₂₃₄₅₆₇₈₉".IndexOf(c), high = "⁰¹²³⁴⁵⁶⁷⁸⁹".IndexOf(c);
                if (digit >= 0) Put(plain, (byte)('0' + digit), runUp - 0.2 * runSize, 0.7 * runSize);
                else if (high >= 0) Put(plain, (byte)('0' + high), runUp + 0.38 * runSize, 0.7 * runSize);
                else if (c is >= '\u2090' and <= '\u209C' or >= '\u1D62' and <= '\u1D6A')
                    foreach (char low in c.ToString().Normalize(NormalizationForm.FormKD))
                        if (PlotMarkup.SymbolKey(low) is { } greek && !InWindowsSet(low)) Put(SymbolFont, (byte)greek, runUp - 0.2 * runSize, 0.7 * runSize);
                        else Put(plain, EesBinaryCodec.EncodeCp1252(low.ToString())[0], runUp - 0.2 * runSize, 0.7 * runSize);
                else if (c is '\u0307' or '\u0308' or '\u0304' or '\u0305' or '\u0302' or '\u0303')
                {
                    Flush();
                    byte mark = c switch { '\u0307' => (byte)'.', '\u0308' => 0xA8, '\u0302' => (byte)'^', '\u0303' => (byte)'~', _ => 0xAF };
                    double wide = WidthOf(plain, mark) * runSize / 1000, up = runUp + c switch { '\u0307' => 0.78, '\u0304' or '\u0305' => 0.22, _ => 0.2 } * runSize;
                    pieces.Add(new Piece(plain, new[] { mark }, at - last / 2 - wide / 2, up, runSize));
                    now = (-1, 0, 0, at);
                }
                else if (PlotMarkup.SymbolKey(c) is { } key && !InWindowsSet(c)) Put(SymbolFont, (byte)key, runUp, runSize);
                else Put(plain, EesBinaryCodec.EncodeCp1252(c.ToString())[0], runUp, runSize);
            }
            Flush();
        }
        return (pieces, at);
    }

    private static bool InWindowsSet(char c) => c < 0x80 || EesBinaryCodec.EncodeCp1252(c.ToString()) is { Length: 1 } one && one[0] != '?' ;

    /// <summary>The text with letters taken apart that no font here has, such as a letter with a dot.</summary>
    private static string Known(string text)
    {
        if (text.All(c => c < 0x80)) return text;
        var known = new StringBuilder();
        foreach (char c in text)
            known.Append(InWindowsSet(c) || PlotMarkup.SymbolKey(c) != null || "₀₁₂₃₄₅₆₇₈₉⁰¹²³⁴⁵⁶⁷⁸⁹".Contains(c) || c is >= '\u2090' and <= '\u209C' or >= '\u1D62' and <= '\u1D6A' ? c.ToString() : c.ToString().Normalize(NormalizationForm.FormKD));
        return known.ToString();
    }

    public static double Measure(IEnumerable<TextRun> runs, double size, string? family = null) => Layout(runs, size, family).Width;

    public double Text(double x, double y, string text, double size, string? family = null, bool bold = false, string color = "#000000")
        => Text(x, y, new[] { new TextRun(text, 0, bold, false, false) }, size, family, color);

    /// <summary>Text with its baseline at <paramref name="y"/>. Returns its width.</summary>
    public double Text(double x, double y, IReadOnlyList<TextRun> runs, double size, string? family = null, string color = "#000000", double angle = 0, SceneAnchor anchor = SceneAnchor.Start, double length = 0)
        => Write(x, y, runs, size, family, color, angle, anchor, length, Now.Height, 1);

    // Inside a scene y goes down as well, but the page is turned over there: `down` is -1 and height 0.
    private double Write(double x, double y, IReadOnlyList<TextRun> runs, double size, string? family, string color, double angle, SceneAnchor anchor, double length, double height, int up)
    {
        var (pieces, width) = Layout(runs, size, family);
        double stretch = length > 0 && width > 0 ? Math.Clamp(length / width, 0.4, 2.5) : 1;
        double start = anchor switch { SceneAnchor.Middle => -width / 2, SceneAnchor.End => -width, _ => 0 };
        double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        var content = Now.Content.Append(ColorOf(color, "rg")).Append("BT\n");
        foreach (Piece piece in pieces)
        {
            double along = (start + piece.At) * stretch;
            // Along the line and across it, in the directions of the page.
            double px = x + along * cos - piece.Up * sin, py = y - along * sin - piece.Up * cos;
            content.Append($"/F{piece.Font} {N(piece.Size)} Tf {N(cos * stretch)} {N(up * sin * stretch)} {N(-sin)} {N(up * cos)} {N(px)} {N(up == 1 ? height - py : py)} Tm (");
            foreach (byte b in piece.Letters)
                if (b is (byte)'(' or (byte)')' or (byte)'\\') content.Append('\\').Append((char)b);
                else if (b is < 32 or > 126) content.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                else content.Append((char)b);
            content.Append(") Tj\n");
        }
        content.Append("ET\n");
        double from = 0;
        foreach (TextRun run in runs)
        {
            double to = from + Layout(new[] { run }, size, family).Width;
            if (run.Underlined && angle == 0)
            {
                double line = y + 0.12 * size, at = up == 1 ? height - line : line;
                content.Append(ColorOf(color, "RG")).Append($"{N(0.06 * size)} w {N(x + (start + from) * stretch)} {N(at)} m {N(x + (start + to) * stretch)} {N(at)} l S\n");
            }
            from = to;
        }
        return width * stretch;
    }

    public void Line(double x1, double y1, double x2, double y2, double width = 0.5, string color = "#000000")
        => Now.Content.Append(ColorOf(color, "RG")).Append($"[] 0 d {N(width)} w {N(x1)} {N(Now.Height - y1)} m {N(x2)} {N(Now.Height - y2)} l S\n");

    // ------------------------------------------------------------------ scenes

    /// <summary>A plot or a Diagram window with its corner at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public void Scene(IEnumerable<SceneItem> items, double width, double height, double x, double y, double scale, (double Left, double Top, double Right, double Bottom)? axes = null)
    {
        var to = Now.Content;
        to.Append($"q {N(scale)} 0 0 {N(-scale)} {N(x)} {N(Now.Height - y)} cm 0 0 {N(width)} {N(height)} re W n 1 j\n");
        void Clip(double left, double top, double right, double bottom) => to.Append($"q {N(left)} {N(top)} {N(right - left)} {N(bottom - top)} re W n\n");
        void Outline(IReadOnlyList<ScenePoint> points, bool closed)
        {
            bool open = false;
            foreach (ScenePoint p in points)
            {
                if (!double.IsFinite(p.X + p.Y)) { open = false; continue; }
                to.Append($"{N(p.X)} {N(p.Y)} {(open ? "l" : "m")}\n");
                open = true;
            }
            if (closed) to.Append("h\n");
        }
        void Paint(string? stroke, double thickness, string? fill, string dash, bool evenOdd, Action outline)
        {
            if (stroke == null && fill == null) return;
            if (fill != null) to.Append(ColorOf(fill, "rg"));
            if (stroke != null) to.Append(ColorOf(stroke, "RG")).Append($"{N(Math.Max(0.1, thickness))} w [{string.Join(' ', (SvgPlotRenderer.DashOf(dash, thickness) ?? Array.Empty<double>()).Select(N))}] 0 d\n");
            outline();
            to.Append(fill == null ? "S\n" : (stroke == null ? "f" : "B") + (evenOdd ? "*\n" : "\n"));
        }

        foreach (SceneItem item in items)
        {
            if (item.Within is { } w) Clip(w.Left, w.Top, w.Right, w.Bottom);
            switch (item)
            {
                case ScenePath { Points.Count: > 1 } path:
                    bool cut = path.Clipped && axes != null;
                    if (cut) Clip(axes!.Value.Left, axes.Value.Top, axes.Value.Right, axes.Value.Bottom);
                    if (path.SeesThrough) to.Append("q /Tint gs\n");
                    Paint(path.Stroke, path.Width, path.Fill, path.Dash, true, () => Outline(path.Points, path.Closed));
                    if (path.SeesThrough) to.Append("Q\n");
                    if (cut) to.Append("Q\n");
                    break;
                case SceneFigures figures:
                    Paint(figures.Stroke, figures.Width, figures.Fill, figures.Dash, figures.EvenOdd, () => { foreach (SceneFigure f in figures.Figures) if (f.Points.Count > 1) Outline(f.Points, f.Closed); });
                    break;
                case SceneText text:
                    Write(text.X, text.Y, text.Runs, text.Size, text.Font, text.Color, text.Angle, text.Anchor, text.Length, 0, -1);
                    break;
                case SceneImage image:
                    to.Append($"q {N(image.Width)} 0 0 {N(-image.Height)} {N(image.X)} {N(image.Y + image.Height)} cm /I{Image(image.Pixels)} Do Q\n");
                    break;
            }
            if (item.Within != null) to.Append("Q\n");
        }
        to.Append("Q\n");
    }

    private int Image(int[,] pixels)
    {
        int width = pixels.GetLength(0), height = pixels.GetLength(1);
        var colors = new byte[3 * width * height];
        var shape = new byte[width * height];
        for (int y = 0, i = 0; y < height; y++)
            for (int x = 0; x < width; x++, i++)
            {
                int c = pixels[x, y];
                if (c >= 0) (shape[i], colors[3 * i], colors[3 * i + 1], colors[3 * i + 2]) = (255, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
            }
        _images.Add((colors, shape.All(s => s == 255) ? null : shape, width, height));
        Now.Images.Add(_images.Count - 1);
        return _images.Count - 1;
    }

    /// <summary>One page of the size of a plot or Diagram, at 96 pixels to the inch.</summary>
    public static byte[] Picture(IReadOnlyList<SceneItem> items, double width, double height, string title = "", (double, double, double, double)? axes = null)
    {
        var pdf = new PdfWriter();
        pdf.NewPage(0.75 * width, 0.75 * height);
        pdf.Scene(items, width, height, 0, 0, 0.75, axes);
        return pdf.Save(title);
    }

    // ------------------------------------------------------------------ file

    public byte[] Save(string title = "")
    {
        using var file = new MemoryStream();
        var starts = new List<long>();
        void Raw(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        int Begin() { starts.Add(file.Position); Raw($"{starts.Count} 0 obj\n"); return starts.Count; }
        int Data(string entries, byte[] data)
        {
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(data);
            int number = Begin();
            Raw($"<<{entries}/Filter/FlateDecode/Length {packed.Length}>>stream\n");
            packed.WriteTo(file);
            Raw("\nendstream\nendobj\n");
            return number;
        }

        Raw("%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n");
        // 1 is the catalog, 2 the list of pages; both are written last but numbered first.
        starts.Add(0); starts.Add(0);
        var fonts = new StringBuilder();
        for (int i = 0; i < Fonts.Length; i++)
        {
            fonts.Append($"/F{i} {Begin()} 0 R");
            Raw($"<</Type/Font/Subtype/Type1/BaseFont/{Fonts[i]}{(i == SymbolFont ? "" : "/Encoding/WinAnsiEncoding")}>>\nendobj\n");
        }
        var pictures = _images.ConvertAll(image =>
        {
            string size = $"/Type/XObject/Subtype/Image/Width {image.Width}/Height {image.Height}/BitsPerComponent 8";
            int? shape = image.Shape == null ? null : Data(size + "/ColorSpace/DeviceGray", image.Shape);
            return Data(size + "/ColorSpace/DeviceRGB" + (shape == null ? "" : $"/SMask {shape} 0 R"), image.Colors);
        });
        var pages = new List<int>();
        foreach (Page page in _pages)
        {
            int content = Data("", Encoding.Latin1.GetBytes(page.Content.ToString()));
            pages.Add(Begin());
            Raw($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {N(page.Width)} {N(page.Height)}]/Contents {content} 0 R/Resources<</ExtGState<</Tint<</BM/Multiply>>>>/Font<<{fonts}>>/XObject<<{string.Concat(page.Images.Select(i => $"/I{i} {pictures[i]} 0 R"))}>>>>>>\nendobj\n");
        }
        int info = Begin();
        Raw($"<</Producer(LibreSolvE)/Title<FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(title))}>>>\nendobj\n");
        starts[0] = file.Position;
        Raw("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        starts[1] = file.Position;
        Raw($"2 0 obj\n<</Type/Pages/Count {pages.Count}/Kids[{string.Join(' ', pages.Select(p => $"{p} 0 R"))}]>>\nendobj\n");
        long table = file.Position;
        Raw($"xref\n0 {starts.Count + 1}\n0000000000 65535 f \n");
        foreach (long start in starts) Raw($"{start:D10} 00000 n \n");
        Raw($"trailer\n<</Size {starts.Count + 1}/Root 1 0 R/Info {info} 0 R>>\nstartxref\n{table}\n%%EOF\n");
        return file.ToArray();
    }
}
