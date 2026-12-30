using System.Globalization;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Formatting;

/// <summary>Formatted equations as an SVG picture, for a report or a file.</summary>
public static class MathSvg
{
    public static string Of(IReadOnlyList<MathLine> lines)
        => lines.Count == 0 ? "" : Of(lines.SelectMany(l => l.Items), lines.Max(l => l.Width) + 6, lines[^1].Top + lines[^1].Height + 4);

    public static string Of(IEnumerable<SceneItem> items, double width, double height)
    {
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(width)}\" height=\"{N(height)}\" viewBox=\"0 0 {N(width)} {N(height)}\" style=\"max-width:100%\">\n");
        // Every text says how wide it was set, so that another font does not move the bars and brackets.
        SvgPlotRenderer.WriteItems(svg, items.Select(Fixed), "math");
        return svg.Append("</svg>").ToString();
    }

    /// <summary>A text with the width it was set in.</summary>
    internal static SceneItem Fixed(SceneItem item)
        => item is SceneText { Length: 0 } t && t.Runs[0].Text.Trim().Length > 1 ? t with { Length = Printing.PdfWriter.Measure(t.Runs, t.Size, t.Font) } : item;
}
