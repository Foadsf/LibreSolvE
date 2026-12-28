using System;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.TUI;

/// <summary>Draws a plot in text: lines in Braille patterns of 2 by 4 dots, texts as characters. It draws the same scene as the SVG file and the window.</summary>
public static class BraillePlotter
{
    private static readonly int[,] DotBit = { { 0x01, 0x08 }, { 0x02, 0x10 }, { 0x04, 0x20 }, { 0x40, 0x80 } };

    // The size of a character cell in the scene. The numbers along the axes are about this large there.
    private const double CellWidth = 7.5, CellHeight = 16;

    public static string Render(PlotData plot, int columns = 90, int rows = 30)
    {
        if (plot.Grid == null && !plot.Series.Any(s => s.XValues.Zip(s.YValues).Any(p => double.IsFinite(p.First) && double.IsFinite(p.Second))))
            return $"{PlotMarkup.Plain(plot.Settings.Title)}: no points to draw\n";
        columns = Math.Clamp(columns, 40, 200);
        rows = Math.Clamp(rows, 12, 70);
        PlotScene scene = PlotScene.Build(plot, columns * CellWidth, rows * CellHeight);
        // A plot window from an .EES file brings its own size.
        double toX = columns * 2 / scene.Width;
        rows = Math.Clamp((int)Math.Round(scene.Height / scene.Width * columns * CellWidth / CellHeight), 12, 70);
        double toY = rows * 4 / scene.Height;
        var dots = new int[rows, columns];
        var letters = new char[rows, columns];

        foreach (ScenePath path in scene.Items.OfType<ScenePath>())
        {
            if (path.Stroke == null || path.Points.Count < 2 || IsPale(path.Stroke) || path.Width < 0.5) continue;
            var (left, top, right, bottom) = path.Clipped ? scene.Axes : (0, 0, scene.Width, scene.Height);
            double[]? dash = SvgPlotRenderer.DashOf(path.Dash, path.Width);
            double gone = 0;
            int count = path.Closed ? path.Points.Count + 1 : path.Points.Count;
            for (int i = 1; i < count; i++)
            {
                ScenePoint a = path.Points[i - 1], b = path.Points[i % path.Points.Count];
                if (!double.IsFinite(a.X + a.Y + b.X + b.Y)) continue;
                double length = Math.Max(Math.Abs(b.X - a.X) * toX, Math.Abs(b.Y - a.Y) * toY);
                int steps = (int)Math.Clamp(Math.Ceiling(length), 1, 4000);
                double span = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                for (int k = 0; k <= steps; k++)
                {
                    double t = (double)k / steps, x = a.X + (b.X - a.X) * t, y = a.Y + (b.Y - a.Y) * t;
                    if (x < left - 0.01 || x > right + 0.01 || y < top - 0.01 || y > bottom + 0.01 || IsGap(dash, gone + span * t)) continue;
                    int px = Math.Clamp((int)(x * toX), 0, columns * 2 - 1), py = Math.Clamp((int)(y * toY), 0, rows * 4 - 1);
                    dots[py / 4, px / 2] |= DotBit[py % 4, px % 2];
                }
                gone += span;
            }
        }

        foreach (SceneText text in scene.Items.OfType<SceneText>())
        {
            string letter = string.Concat(text.Runs.Select(r => r.Level == 0 ? r.Text : Raised(r.Text, r.Level > 0))).Trim();
            int start = text.Anchor switch { SceneAnchor.Middle => letter.Length / 2, SceneAnchor.End => letter.Length, _ => 0 };
            bool upright = Math.Abs(text.Angle) > 60;
            // The line of a text is at its foot; its middle is about a third of its size higher.
            int column = (int)Math.Round((upright ? text.X - text.Size * 0.33 : text.X) * toX / 2 - (upright ? 0.5 : 0));
            int row = (int)((upright ? text.Y : text.Y - text.Size * 0.33) * toY / 4);
            if (!upright) column = Math.Clamp(column - start, 0, Math.Max(0, columns - letter.Length));
            else row = Math.Clamp(row - (text.Angle > 0 ? letter.Length - start : start), 0, Math.Max(0, rows - letter.Length));
            // Upright text is read from top to bottom here, since the letters cannot be turned.
            for (int k = 0; k < letter.Length; k++)
            {
                int r = upright ? row + k : row, c = upright ? column : column + k;
                if (r >= 0 && r < rows && c >= 0 && c < columns) letters[r, c] = letter[k];
            }
        }

        var drawn = new StringBuilder();
        for (int r = 0; r < rows; r++)
        {
            var line = new StringBuilder(columns);
            for (int c = 0; c < columns; c++) line.Append(letters[r, c] != 0 ? letters[r, c] : dots[r, c] != 0 ? (char)(0x2800 + dots[r, c]) : ' ');
            drawn.AppendLine(line.ToString().TrimEnd());
        }
        return drawn.ToString();
    }

    /// <summary>Superscripts and subscripts, as far as Unicode has them.</summary>
    private static string Raised(string text, bool up)
    {
        const string plain = "0123456789+-−=()", high = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁻⁼⁽⁾", low = "₀₁₂₃₄₅₆₇₈₉₊₋₋₌₍₎";
        return text.All(plain.Contains) ? string.Concat(text.Select(c => (up ? high : low)[plain.IndexOf(c)])) : text;
    }

    private static bool IsGap(double[]? dash, double at)
    {
        if (dash == null) return false;
        at %= dash.Sum();
        int part = 0;
        while (part < dash.Length - 1 && at >= dash[part]) at -= dash[part++];
        return part % 2 == 1;
    }

    /// <summary>Grid lines would hide the curves: there is only one shade.</summary>
    private static bool IsPale(string color)
    {
        int c = Convert.ToInt32(color[1..], 16);
        int red = c >> 16, green = c >> 8 & 255, blue = c & 255;
        return Math.Min(red, Math.Min(green, blue)) > 180;
    }
}
