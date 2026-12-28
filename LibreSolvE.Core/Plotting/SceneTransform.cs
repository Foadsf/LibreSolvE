namespace LibreSolvE.Core.Plotting;

/// <summary>Moves, stretches and turns parts of a scene.</summary>
public static class SceneTransform
{
    /// <summary>
    /// Every point goes through <paramref name="map"/>. Texts grow by <paramref name="text"/>, their lengths by <paramref name="across"/>,
    /// lines by <paramref name="line"/>, and texts and pictures turn by <paramref name="angle"/> degrees counterclockwise.
    /// </summary>
    public static IEnumerable<SceneItem> Apply(IEnumerable<SceneItem> items, Func<ScenePoint, ScenePoint> map, double line, double text, double across, double angle, double thinnest = 0)
    {
        ScenePoint To(double x, double y) => map(new(x, y));
        foreach (SceneItem item in items)
        {
            SceneBox? within = item.Within is { } w ? Around(new[] { To(w.Left, w.Top), To(w.Right, w.Top), To(w.Right, w.Bottom), To(w.Left, w.Bottom) }) : null;
            switch (item)
            {
                case SceneFigures f:
                    yield return f with { Figures = f.Figures.Select(g => g with { Points = g.Points.Select(map).ToArray() }).ToArray(), Width = Math.Max(thinnest, f.Width * line), Within = within };
                    break;
                case ScenePath p:
                    yield return p with { Points = p.Points.Select(map).ToArray(), Width = Math.Max(thinnest, p.Width * line), Within = within };
                    break;
                case SceneText t:
                    ScenePoint at = To(t.X, t.Y);
                    yield return t with { X = at.X, Y = at.Y, Size = t.Size * text, Length = t.Length * across, Angle = t.Angle + angle, Within = within };
                    break;
                case SceneImage i:
                    ScenePoint a = To(i.X, i.Y), b = To(i.X + i.Width, i.Y), c = To(i.X + i.Width, i.Y + i.Height), d = To(i.X, i.Y + i.Height);
                    SceneBox box = Around(new[] { a, b, c, d });
                    int[,] pixels = Math.Abs(a.Y - b.Y) < 1e-6 * (1 + Math.Abs(a.X - b.X)) ? Mirror(i.Pixels, b.X < a.X, d.Y < a.Y) : Turned(i.Pixels, a, b, d, box);
                    yield return i with { X = box.Left, Y = box.Top, Width = box.Right - box.Left, Height = box.Bottom - box.Top, Pixels = pixels, Within = within };
                    break;
            }
        }
    }

    public static SceneBox Around(IReadOnlyCollection<ScenePoint> points) => new(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    internal static int[,] Mirror(int[,] pixels, bool x, bool y)
    {
        if (!x && !y) return pixels;
        int w = pixels.GetLength(0), h = pixels.GetLength(1);
        var other = new int[w, h];
        for (int i = 0; i < w; i++) for (int j = 0; j < h; j++) other[i, j] = pixels[x ? w - 1 - i : i, y ? h - 1 - j : j];
        return other;
    }

    /// <summary>The picture with corners a (first pixel), b (end of the first row) and d (end of the first column), in the rectangle around it.</summary>
    private static int[,] Turned(int[,] pixels, ScenePoint a, ScenePoint b, ScenePoint d, SceneBox box)
    {
        int w = pixels.GetLength(0), h = pixels.GetLength(1);
        int across = (int)Math.Clamp(Math.Ceiling(box.Right - box.Left), 1, 2000), down = (int)Math.Clamp(Math.Ceiling(box.Bottom - box.Top), 1, 2000);
        double ux = b.X - a.X, uy = b.Y - a.Y, vx = d.X - a.X, vy = d.Y - a.Y, area = ux * vy - uy * vx;
        var turned = new int[across, down];
        for (int i = 0; i < across; i++)
            for (int j = 0; j < down; j++)
            {
                double x = box.Left + (i + 0.5) * (box.Right - box.Left) / across - a.X, y = box.Top + (j + 0.5) * (box.Bottom - box.Top) / down - a.Y;
                double s = area == 0 ? -1 : (x * vy - y * vx) / area, t = area == 0 ? -1 : (y * ux - x * uy) / area;
                turned[i, j] = s is < 0 or >= 1 || t is < 0 or >= 1 ? -1 : pixels[(int)(s * w), (int)(t * h)];
            }
        return turned;
    }
}

/// <summary>About how wide a text is in a sans serif font, for placing texts before anything is drawn.</summary>
public static class TextWidth
{
    // The letters from space to ~ of Arial, in thousandths of the size.
    private static readonly short[] Regular = { 278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584 };
    private static readonly short[] Bold = { 278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584 };

    public static double Of(string text, double size, bool bold = false)
    {
        double all = 0;
        foreach (char c in text)
            all += c is >= ' ' and <= '~' ? (bold ? Bold : Regular)[c - ' '] : char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark ? 0 : char.IsUpper(c) ? 700 : 556;
        return all * size / 1000;
    }

    public static double Of(IEnumerable<TextRun> runs, double size) => runs.Sum(r => Of(r.Text, r.Level == 0 ? size : 0.7 * size, r.Bold));
}
