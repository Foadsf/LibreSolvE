// LibreSolvE.Core/Plotting/SvgPlotRenderer.cs
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace LibreSolvE.Core.Plotting;

/// <summary>Writes a <see cref="PlotScene"/> as an SVG picture.</summary>
public class SvgPlotRenderer
{
    public string RenderToSvg(PlotData plotData) => RenderToSvg(plotData, 800, 560, true);

    /// <param name="withDeclaration">False for a picture inside an HTML page.</param>
    public string RenderToSvg(PlotData plotData, double width, double height, bool withDeclaration)
    {
        PlotScene scene = PlotScene.Build(plotData, width, height);
        var svg = new StringBuilder();
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        string id = "axes" + Math.Abs(HashCode.Combine(plotData.Settings.Title, plotData.Series.Count, scene.Items.Count)).ToString(CultureInfo.InvariantCulture);
        if (withDeclaration) svg.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>");
        svg.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{N(scene.Width)}\" height=\"{N(scene.Height)}\" viewBox=\"0 0 {N(scene.Width)} {N(scene.Height)}\" font-family=\"Arial, Helvetica, 'Liberation Sans', sans-serif\">");
        svg.AppendLine($"  <title>{Escape(PlotMarkup.Plain(plotData.Settings.Title))}</title>");
        var (l, t, r, b) = scene.Axes;
        svg.AppendLine($"  <defs><clipPath id=\"{id}\"><rect x=\"{N(l)}\" y=\"{N(t)}\" width=\"{N(r - l)}\" height=\"{N(b - t)}\"/></clipPath></defs>");
        svg.AppendLine("  <rect width=\"100%\" height=\"100%\" fill=\"#FFFFFF\"/>");

        WriteItems(svg, scene.Items, id);
        svg.AppendLine("</svg>");
        return svg.ToString();
    }

    /// <param name="id">Of the clip path for lines that stay inside the axes; also the first part of the names of others.</param>
    internal static void WriteItems(StringBuilder svg, IEnumerable<SceneItem> items, string id)
    {
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var boxes = new Dictionary<SceneBox, string>();
        foreach (SceneItem item in items)
        {
            if (item.Within is { } box && !boxes.ContainsKey(box))
            {
                boxes[box] = $"{id}w{boxes.Count}";
                svg.AppendLine($"  <clipPath id=\"{boxes[box]}\"><rect x=\"{N(box.Left)}\" y=\"{N(box.Top)}\" width=\"{N(Math.Max(0, box.Right - box.Left))}\" height=\"{N(Math.Max(0, box.Bottom - box.Top))}\"/></clipPath>");
            }
            if (item.Within is { } around) svg.Append($"  <g clip-path=\"url(#{boxes[around]})\">");
            switch (item)
            {
                case ScenePath path:
                    svg.Append(path.Closed ? "  <polygon points=\"" : "  <polyline points=\"");
                    foreach (ScenePoint p in path.Points) svg.Append(N(p.X)).Append(',').Append(N(p.Y)).Append(' ');
                    svg.Length--;
                    svg.Append($"\" fill=\"{path.Fill ?? "none"}\"");
                    if (path.SeesThrough) svg.Append(" style=\"mix-blend-mode:multiply\"");
                    if (path.Stroke != null) svg.Append($" stroke=\"{path.Stroke}\" stroke-width=\"{N(path.Width)}\"");
                    if (DashOf(path.Dash, path.Width) is { } dash) svg.Append($" stroke-dasharray=\"{string.Join(' ', dash.Select(N))}\"");
                    if (path.Clipped) svg.Append($" clip-path=\"url(#{id})\"");
                    svg.AppendLine("/>");
                    break;
                case SceneFigures figures:
                    svg.Append("  <path d=\"");
                    foreach (SceneFigure figure in figures.Figures)
                    {
                        for (int i = 0; i < figure.Points.Count; i++) svg.Append(i == 0 ? 'M' : i == 1 ? 'L' : ' ').Append(N(figure.Points[i].X)).Append(',').Append(N(figure.Points[i].Y));
                        if (figure.Closed) svg.Append('Z');
                    }
                    svg.Append($"\" fill=\"{figures.Fill ?? "none"}\"");
                    if (figures.EvenOdd && figures.Fill != null) svg.Append(" fill-rule=\"evenodd\"");
                    if (figures.Stroke != null) svg.Append($" stroke=\"{figures.Stroke}\" stroke-width=\"{N(figures.Width)}\"");
                    if (DashOf(figures.Dash, figures.Width) is { } dashes) svg.Append($" stroke-dasharray=\"{string.Join(' ', dashes.Select(N))}\"");
                    svg.AppendLine("/>");
                    break;
                case SceneText text:
                    string anchor = text.Anchor switch { SceneAnchor.Middle => "middle", SceneAnchor.End => "end", _ => "start" };
                    svg.Append($"  <text x=\"{N(text.X)}\" y=\"{N(text.Y)}\" font-size=\"{N(text.Size)}\" fill=\"{text.Color}\" text-anchor=\"{anchor}\" xml:space=\"preserve\"");
                    if (text.Font != null) svg.Append($" font-family=\"'{Escape(text.Font)}', Arial, sans-serif\"");
                    if (text.Length > 0) svg.Append($" textLength=\"{N(text.Length)}\" lengthAdjust=\"spacingAndGlyphs\"");
                    if (text.Angle != 0) svg.Append($" transform=\"rotate({N(-text.Angle)} {N(text.X)} {N(text.Y)})\"");
                    svg.Append('>');
                    double shifted = 0;
                    foreach (TextRun run in text.Runs)
                    {
                        // dy counts from the text before; baseline-shift is not drawn by every program.
                        double shift = run.Level * -0.38 * text.Size;
                        svg.Append("<tspan");
                        if (shift != shifted) svg.Append($" dy=\"{N(shift - shifted)}\"");
                        shifted = shift;
                        if (run.Level != 0) svg.Append($" font-size=\"{N(text.Size * 0.72)}\"");
                        if (run.Bold) svg.Append(" font-weight=\"bold\"");
                        if (run.Italic) svg.Append(" font-style=\"italic\"");
                        if (run.Underlined) svg.Append(" text-decoration=\"underline\"");
                        svg.Append('>').Append(Escape(run.Text)).Append("</tspan>");
                    }
                    svg.AppendLine("</text>");
                    break;
                case SceneImage image:
                    svg.AppendLine($"  <image x=\"{N(image.X)}\" y=\"{N(image.Y)}\" width=\"{N(image.Width)}\" height=\"{N(image.Height)}\" preserveAspectRatio=\"none\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(Png(image.Pixels))}\"/>");
                    break;
            }
            if (item.Within != null) svg.AppendLine("  </g>");
        }
    }

    /// <summary>A picture that is not a plot.</summary>
    public static string RenderToSvg(IEnumerable<SceneItem> items, double width, double height, string title, string background = "#FFFFFF", bool withDeclaration = true)
    {
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var svg = new StringBuilder();
        if (withDeclaration) svg.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>");
        svg.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{N(width)}\" height=\"{N(height)}\" viewBox=\"0 0 {N(width)} {N(height)}\" font-family=\"Arial, Helvetica, 'Liberation Sans', sans-serif\">");
        svg.AppendLine($"  <title>{Escape(title)}</title>");
        svg.AppendLine($"  <rect width=\"100%\" height=\"100%\" fill=\"{background}\"/>");
        WriteItems(svg, items, "d" + Math.Abs(string.GetHashCode(title, StringComparison.Ordinal)).ToString(CultureInfo.InvariantCulture));
        svg.AppendLine("</svg>");
        return svg.ToString();
    }

    /// <summary>Lengths of the dashes and gaps in pixels, or null for an unbroken line.</summary>
    public static double[]? DashOf(string style, double width)
    {
        double w = Math.Max(1, width);
        return style switch
        {
            "dotted" => new[] { 1.5 * w, 2.5 * w },
            "dashed" => new[] { 6 * w, 4 * w },
            "dashdot" => new[] { 7 * w, 3 * w, 1.5 * w, 3 * w },
            _ => null
        };
    }

    public void SaveToFile(PlotData plotData, string filePath) => File.WriteAllText(filePath, RenderToSvg(plotData));

    /// <summary>Text for XML: control characters cannot be written there at all.</summary>
    private static string Escape(string text) => WebUtility.HtmlEncode(new string(text.Where(c => c >= ' ').ToArray()));

    /// <summary>A PNG file of the pixels, 0xRRGGBB or -1 for none, addressed [x, y] from the top left.</summary>
    internal static byte[] Png(int[,] pixels)
    {
        int width = pixels.GetLength(0), height = pixels.GetLength(1);
        bool holes = false;
        foreach (int pixel in pixels) if (pixel < 0) { holes = true; break; }
        var raw = new byte[height * (1 + width * (holes ? 4 : 3))];
        for (int y = 0, at = 0; y < height; y++)
        {
            at++; // no filter
            for (int x = 0; x < width; x++)
            {
                int c = pixels[x, y];
                raw[at++] = (byte)(c >> 16);
                raw[at++] = (byte)(c >> 8);
                raw[at++] = (byte)c;
                if (holes) raw[at++] = (byte)(c < 0 ? 0 : 255);
            }
        }
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, (byte)(holes ? 6 : 2));
        Chunk("IHDR", header);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return png.ToArray();

        void Chunk(string kind, byte[] body)
        {
            Span<byte> number = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
            png.Write(number);
            byte[] named = Encoding.ASCII.GetBytes(kind).Concat(body).ToArray();
            png.Write(named);
            uint crc = 0xFFFFFFFF;
            foreach (byte value in named)
            {
                crc ^= value;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }
}
