using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.TUI;

/// <summary>Draws a plot in text: lines in Braille patterns of 2 by 4 dots, texts as characters. It draws the same scene as the SVG file and the window.</summary>
public static class BraillePlotter
{
    private static readonly int[,] DotBit = { { 0x01, 0x08 }, { 0x02, 0x10 }, { 0x04, 0x20 }, { 0x40, 0x80 } };
    private static readonly int[,] Steps = { { 0, 8, 2, 10 }, { 12, 4, 14, 6 }, { 3, 11, 1, 9 }, { 15, 7, 13, 5 } };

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
        rows = Math.Clamp((int)Math.Round(scene.Height / scene.Width * columns * CellWidth / CellHeight), 12, 70);
        return Render(scene.Items, scene.Width, scene.Height, columns, rows, scene.Axes);
    }

    /// <summary>The size in characters that a picture needs to be readable.</summary>
    public static (int Columns, int Rows) SizeOf(double width, double height) => ((int)Math.Ceiling(width / CellWidth), (int)Math.Ceiling(height / CellHeight));

    /// <param name="axes">Where the curves of a plot end; null for a drawing, whose areas and pictures are drawn as well.</param>
    public static string Render(IReadOnlyList<SceneItem> items, double width, double height, int columns, int rows, (double Left, double Top, double Right, double Bottom)? axes = null)
    {
        double toX = columns * 2 / width, toY = rows * 4 / height;
        var dots = new int[rows, columns];
        var letters = new char[rows, columns];

        void Line(IReadOnlyList<ScenePoint> points, bool closed, double thickness, string? pattern, (double Left, double Top, double Right, double Bottom) inside)
        {
            double[]? dash = SvgPlotRenderer.DashOf(pattern ?? "solid", thickness);
            double gone = 0;
            int count = closed ? points.Count + 1 : points.Count;
            for (int i = 1; i < count; i++)
            {
                ScenePoint a = points[i - 1], b = points[i % points.Count];
                if (!double.IsFinite(a.X + a.Y + b.X + b.Y)) continue;
                double length = Math.Max(Math.Abs(b.X - a.X) * toX, Math.Abs(b.Y - a.Y) * toY);
                int steps = (int)Math.Clamp(Math.Ceiling(length), 1, 4000);
                double span = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                for (int k = 0; k <= steps; k++)
                {
                    double t = (double)k / steps, x = a.X + (b.X - a.X) * t, y = a.Y + (b.Y - a.Y) * t;
                    if (x < inside.Left - 0.01 || x > inside.Right + 0.01 || y < inside.Top - 0.01 || y > inside.Bottom + 0.01 || IsGap(dash, gone + span * t)) continue;
                    int px = Math.Clamp((int)(x * toX), 0, columns * 2 - 1), py = Math.Clamp((int)(y * toY), 0, rows * 4 - 1);
                    dots[py / 4, px / 2] |= DotBit[py % 4, px % 2];
                }
                gone += span;
            }
        }

        // Every dot whose middle lies in the area: a light area hides what is below it, and a small dark one, such as an arrow head, is filled.
        void Area(IReadOnlyList<IReadOnlyList<ScenePoint>> figures, string fill, bool evenOdd, (double Left, double Top, double Right, double Bottom) inside)
        {
            var all = figures.SelectMany(f => f).Where(p => double.IsFinite(p.X + p.Y)).ToList();
            if (all.Count < 3) return;
            double left = Math.Max(inside.Left, all.Min(p => p.X)), right = Math.Min(inside.Right, all.Max(p => p.X)), top = Math.Max(inside.Top, all.Min(p => p.Y)), bottom = Math.Min(inside.Bottom, all.Max(p => p.Y));
            bool light = IsPale(fill);
            if (!light && (right - left > 60 || bottom - top > 60)) return;
            for (int py = Math.Max(0, (int)(top * toY)); py < rows * 4 && (py + 0.5) / toY <= bottom; py++)
                for (int px = Math.Max(0, (int)(left * toX)); px < columns * 2 && (px + 0.5) / toX <= right; px++)
                {
                    double x = (px + 0.5) / toX, y = (py + 0.5) / toY;
                    int turns = 0, crossings = 0;
                    foreach (var f in figures)
                        for (int i = 0, j = f.Count - 1; i < f.Count; j = i++)
                            if (f[i].Y > y != f[j].Y > y && x < (f[j].X - f[i].X) * (y - f[i].Y) / (f[j].Y - f[i].Y) + f[i].X) { crossings++; turns += f[i].Y > f[j].Y ? 1 : -1; }
                    if (evenOdd ? crossings % 2 == 0 : turns == 0) continue;
                    if (light) dots[py / 4, px / 2] &= ~DotBit[py % 4, px % 2]; else dots[py / 4, px / 2] |= DotBit[py % 4, px % 2];
                }
        }

        foreach (SceneItem item in items)
        {
            var inside = item.Within is { } w ? (w.Left, w.Top, w.Right, w.Bottom) : (0, 0, width, height);
            switch (item)
            {
                case ScenePath { Points.Count: > 1 } path:
                    if (axes == null && path.Fill != null) Area(new[] { path.Points }, path.Fill, true, inside);
                    if (path.Stroke != null && !IsPale(path.Stroke) && path.Width >= (axes == null ? 0 : 0.5)) Line(path.Points, path.Closed, path.Width, path.Dash, path.Clipped && axes is { } a ? a : inside);
                    break;
                case SceneFigures figures:
                    if (axes == null && figures.Fill != null) Area(figures.Figures.Select(f => f.Points).ToList(), figures.Fill, figures.EvenOdd, inside);
                    string? edge = figures.Stroke ?? figures.Fill;
                    if (edge != null && !IsPale(edge)) foreach (SceneFigure figure in figures.Figures) if (figure.Points.Count > 1) Line(figure.Points, figure.Closed || figures.Stroke == null, figures.Width, figures.Dash, inside);
                    break;
                case SceneImage image when axes == null:
                    Shade(image, inside);
                    break;
            }
        }

        // Greys become more or fewer dots.
        void Shade(SceneImage image, (double Left, double Top, double Right, double Bottom) inside)
        {
            int across = image.Pixels.GetLength(0), down = image.Pixels.GetLength(1);
            for (int py = Math.Max(0, (int)(image.Y * toY)); py < rows * 4 && (py + 0.5) / toY < image.Y + image.Height; py++)
                for (int px = Math.Max(0, (int)(image.X * toX)); px < columns * 2 && (px + 0.5) / toX < image.X + image.Width; px++)
                {
                    double x = (px + 0.5) / toX, y = (py + 0.5) / toY;
                    if (x < inside.Left || x > inside.Right || y < inside.Top || y > inside.Bottom) continue;
                    int color = image.Pixels[Math.Clamp((int)((x - image.X) / image.Width * across), 0, across - 1), Math.Clamp((int)((y - image.Y) / image.Height * down), 0, down - 1)];
                    if (color < 0) continue;
                    double light = (0.3 * (color >> 16 & 255) + 0.59 * (color >> 8 & 255) + 0.11 * (color & 255)) / 255;
                    if (light < (Steps[py % 4, px % 4] + 0.5) / 16 * 0.85) dots[py / 4, px / 2] |= DotBit[py % 4, px % 2]; else dots[py / 4, px / 2] &= ~DotBit[py % 4, px % 2];
                }
        }

        // A word can come as single letters, each at its place. They are kept together here.
        (double X, double Y, int Column) end = (double.NaN, 0, 0);
        foreach (SceneText text in items.OfType<SceneText>())
        {
            string letter = string.Concat(text.Runs.Select(r => r.Level == 0 ? r.Text : Raised(r.Text, r.Level > 0)));
            if (text.Anchor != SceneAnchor.Start) letter = letter.Trim();
            int start = text.Anchor switch { SceneAnchor.Middle => letter.Length / 2, SceneAnchor.End => letter.Length, _ => 0 };
            bool upright = Math.Abs(text.Angle) > 60;
            // The line of a text is at its foot; its middle is about a third of its size higher.
            int column = (int)Math.Round((upright ? text.X - text.Size * 0.33 : text.X) * toX / 2 - (upright ? 0.5 : 0));
            int row = (int)((upright ? text.Y : text.Y - text.Size * 0.33) * toY / 4);
            if (!upright) column = Math.Clamp(column - start, 0, Math.Max(0, columns - letter.Length));
            else row = Math.Clamp(row - (text.Angle > 0 ? letter.Length - start : start), 0, Math.Max(0, rows - letter.Length));
            if (!upright && text.Anchor == SceneAnchor.Start)
            {
                if (text.Y == end.Y && Math.Abs(text.X - end.X) < 0.2 * text.Size && end.Column + letter.Length <= columns) column = end.Column;
                end = (text.X + (text.Length > 0 ? text.Length : TextWidth.Of(text.Runs, text.Size)), text.Y, column + letter.Length);
            }
            // Upright text is read from top to bottom here, since the letters cannot be turned.
            for (int k = 0; k < letter.Length; k++)
            {
                int r = upright ? row + k : row, c = upright ? column : column + k;
                if (r >= 0 && r < rows && c >= 0 && c < columns && (letter[k] != ' ' || letters[r, c] == 0 && k < letter.TrimEnd().Length)) letters[r, c] = letter[k];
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
