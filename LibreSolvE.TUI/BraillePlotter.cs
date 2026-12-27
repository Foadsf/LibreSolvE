// LibreSolvE.TUI/BraillePlotter.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.TUI;

/// <summary>
/// Renders high-resolution 2D engineering curves directly in the terminal using
/// Unicode Braille sub-pixel patterns (2x4 dots per character cell) with axes,
/// tick labels, title, and series legend.
/// </summary>
public static class BraillePlotter
{
    private static readonly int[,] DotBit =
    {
        { 0x01, 0x08 },
        { 0x02, 0x10 },
        { 0x04, 0x20 },
        { 0x40, 0x80 }
    };

    public static string Render(PlotData plot, int charWidth = 74, int charHeight = 18)
    {
        charWidth = Math.Clamp(charWidth, 30, 140);
        charHeight = Math.Clamp(charHeight, 8, 40);

        var validSeries = plot.Series
            .Where(s => s.XValues.Count > 0 && s.YValues.Count > 0)
            .ToList();
        if (validSeries.Count == 0)
            return "(No plottable data points)";

        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        foreach (var s in validSeries)
        {
            int n = Math.Min(s.XValues.Count, s.YValues.Count);
            for (int i = 0; i < n; i++)
            {
                double x = s.XValues[i], y = s.YValues[i];
                if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
                if (x < xMin) xMin = x; if (x > xMax) xMax = x;
                if (y < yMin) yMin = y; if (y > yMax) yMax = y;
            }
        }
        if (!double.IsFinite(xMin) || !double.IsFinite(yMin)) return "(Non-finite plot values)";
        if (Math.Abs(xMax - xMin) < 1e-12) { xMin -= 1; xMax += 1; }
        if (Math.Abs(yMax - yMin) < 1e-12) { yMin -= 1; yMax += 1; }

        int pw = charWidth * 2;
        int ph = charHeight * 4;
        var cells = new int[charHeight, charWidth];

        void SetPixel(int px, int py)
        {
            if (px < 0 || px >= pw || py < 0 || py >= ph) return;
            cells[py / 4, px / 2] |= DotBit[py % 4, px % 2];
        }

        void DrawLine(int x0, int y0, int x1, int y1)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                SetPixel(x0, y0);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        foreach (var s in validSeries)
        {
            int n = Math.Min(s.XValues.Count, s.YValues.Count);
            int? prevX = null, prevY = null;
            for (int i = 0; i < n; i++)
            {
                double x = s.XValues[i], y = s.YValues[i];
                if (!double.IsFinite(x) || !double.IsFinite(y)) { prevX = null; continue; }
                int px = (int)Math.Round((x - xMin) / (xMax - xMin) * (pw - 1));
                int py = (ph - 1) - (int)Math.Round((y - yMin) / (yMax - yMin) * (ph - 1));
                if (prevX.HasValue && prevY.HasValue) DrawLine(prevX.Value, prevY.Value, px, py);
                else SetPixel(px, py);
                prevX = px; prevY = py;
            }
        }

        var sb = new StringBuilder();
        string title = string.IsNullOrWhiteSpace(plot.Settings.Title) ? "Plot" : plot.Settings.Title;
        sb.AppendLine($"  {title}");
        sb.AppendLine($"  Y: {plot.Settings.YLabel}   vs   X: {plot.Settings.XLabel}   |   Series: {string.Join(", ", validSeries.Select(s => s.Name))}");
        sb.AppendLine($"  ┌{new string('─', charWidth)}┐");

        for (int r = 0; r < charHeight; r++)
        {
            string yLabel = r == 0 ? FormatTick(yMax)
                : r == charHeight / 2 ? FormatTick(0.5 * (yMin + yMax))
                : r == charHeight - 1 ? FormatTick(yMin)
                : "";
            sb.Append($"{yLabel,10} │");
            for (int c = 0; c < charWidth; c++)
                sb.Append((char)(0x2800 + cells[r, c]));
            sb.AppendLine("│");
        }

        sb.AppendLine($"           └{new string('─', charWidth)}┘");
        string xLeft = FormatTick(xMin);
        string xMid = FormatTick(0.5 * (xMin + xMax));
        string xRight = FormatTick(xMax);
        int gap1 = Math.Max(1, charWidth / 2 - xLeft.Length - xMid.Length / 2);
        int gap2 = Math.Max(1, charWidth - xLeft.Length - gap1 - xMid.Length - xRight.Length);
        sb.AppendLine($"            {xLeft}{new string(' ', gap1)}{xMid}{new string(' ', gap2)}{xRight}");
        return sb.ToString();
    }

    private static string FormatTick(double v) => v.ToString("G4", CultureInfo.InvariantCulture);
}
