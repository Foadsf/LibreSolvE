using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.GUI.Views;

/// <summary>Draws the lines, areas, texts and pictures of plots and Diagram windows.</summary>
public sealed class SceneDrawing
{
    private static readonly Dictionary<string, IImmutableBrush> Known = new();
    private static readonly Dictionary<string, FontFamily> Families = new();
    private readonly Dictionary<SceneImage, WriteableBitmap> _images = new(ReferenceEqualityComparer.Instance);

    /// <summary>Lets go of the pictures of an earlier scene.</summary>
    public void Clear()
    {
        foreach (WriteableBitmap image in _images.Values) image.Dispose();
        _images.Clear();
    }

    /// <param name="axes">Where the curves of a plot end.</param>
    public void Draw(DrawingContext context, IEnumerable<SceneItem> items, Rect? axes = null)
    {
        foreach (SceneItem item in items)
        {
            using var within = item.Within is { } w ? context.PushClip(new Rect(new Point(w.Left, w.Top), new Point(w.Right, w.Bottom))) : default;
            switch (item)
            {
                case ScenePath { SeesThrough: true, Fill: { } tint, Points.Count: > 2 } area:
                    var points = area.Points;
                    var around = new Rect(new Point(points.Min(p => p.X), points.Min(p => p.Y)), new Point(points.Max(p => p.X), points.Max(p => p.Y)));
                    context.Custom(new SeeThroughArea(points, Color.Parse(tint), around.Inflate(1)));
                    break;

                case ScenePath { Points.Count: > 1 } path:
                    var line = new StreamGeometry();
                    using (StreamGeometryContext to = line.Open()) Add(to, path.Points, path.Closed, path.Fill != null);
                    using (path.Clipped && axes is { } inside ? context.PushClip(inside) : default)
                        context.DrawGeometry(path.Fill == null ? null : BrushOf(path.Fill), PenOf(path.Stroke, path.Width, path.Dash), line);
                    break;

                case SceneFigures figures:
                    var shape = new StreamGeometry();
                    using (StreamGeometryContext to = shape.Open())
                    {
                        to.SetFillRule(figures.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
                        foreach (SceneFigure figure in figures.Figures) if (figure.Points.Count > 1) Add(to, figure.Points, figure.Closed, figures.Fill != null);
                    }
                    context.DrawGeometry(figures.Fill == null ? null : BrushOf(figures.Fill), PenOf(figures.Stroke, figures.Width, figures.Dash), shape);
                    break;

                case SceneText text:
                    DrawText(context, text);
                    break;

                case SceneImage image:
                    if (!_images.TryGetValue(image, out WriteableBitmap? bitmap)) _images[image] = bitmap = BitmapOf(image.Pixels);
                    context.DrawImage(bitmap, new Rect(image.X, image.Y, image.Width, image.Height));
                    break;
            }
        }
    }

    private static void Add(StreamGeometryContext to, IReadOnlyList<ScenePoint> points, bool closed, bool filled)
    {
        to.BeginFigure(new Point(points[0].X, points[0].Y), filled);
        for (int i = 1; i < points.Count; i++) to.LineTo(new Point(points[i].X, points[i].Y));
        to.EndFigure(closed);
    }

    private static ImmutablePen? PenOf(string? stroke, double width, string? dash)
    {
        if (stroke == null) return null;
        width = Math.Max(0.1, width);
        // The lengths of dashes are counted in widths of the line here.
        var style = dash != null && SvgPlotRenderer.DashOf(dash, width) is { } lengths ? new ImmutableDashStyle(lengths.Select(d => d / width), 0) : null;
        return new ImmutablePen(BrushOf(stroke), width, style, PenLineCap.Flat, PenLineJoin.Round);
    }

    public static FontFamily FontOf(string? name)
    {
        string key = name ?? "";
        if (!Families.TryGetValue(key, out FontFamily? family))
            Families[key] = family = new FontFamily(key switch
            {
                "" => "Arial, Helvetica, Liberation Sans, Sans-Serif",
                _ when key.Contains("Times") || key.Contains("Schoolbook") || key.Contains("Bookman") || key.Contains("Roman") => $"{key}, Times New Roman, Liberation Serif, Serif",
                _ when key.Contains("Courier") || key.Contains("Mono") => $"{key}, Courier New, Liberation Mono, Monospace",
                _ => $"{key}, Arial, Liberation Sans, Sans-Serif"
            });
        return family;
    }

    private static void DrawText(DrawingContext context, SceneText text)
    {
        var parts = new List<(FormattedText Text, double Shift)>();
        foreach (TextRun run in text.Runs)
        {
            var typeface = new Typeface(FontOf(text.Font), run.Italic ? FontStyle.Italic : FontStyle.Normal, run.Bold ? FontWeight.Bold : FontWeight.Normal);
            var part = new FormattedText(run.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Math.Max(0.5, text.Size * (run.Level == 0 ? 1 : 0.72)), BrushOf(text.Color));
            if (run.Underlined) part.SetTextDecorations(TextDecorations.Underline);
            parts.Add((part, run.Level * -0.38 * text.Size));
        }
        double width = parts.Sum(p => p.Text.WidthIncludingTrailingWhitespace);
        double x = text.Anchor switch { SceneAnchor.Middle => -width / 2, SceneAnchor.End => -width, _ => 0 };
        // A picture says how long its texts are, whatever the font here.
        double stretch = text.Length > 0 && width > 0 ? Math.Clamp(text.Length / width, 0.4, 2.5) : 1;
        using var place = context.PushTransform(Matrix.CreateScale(stretch, 1) * Matrix.CreateRotation(-text.Angle * Math.PI / 180) * Matrix.CreateTranslation(text.X, text.Y));
        foreach (var (part, shift) in parts)
        {
            context.DrawText(part, new Point(x, shift - part.Baseline));
            x += part.WidthIncludingTrailingWhitespace;
        }
    }

    public static IImmutableBrush BrushOf(string color)
    {
        if (!Known.TryGetValue(color, out IImmutableBrush? brush)) Known[color] = brush = new ImmutableSolidColorBrush(Color.Parse(color));
        return brush;
    }

    private static WriteableBitmap BitmapOf(int[,] pixels)
    {
        int width = pixels.GetLength(0), height = pixels.GetLength(1);
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer buffer = bitmap.Lock();
        var row = new int[width];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++) row[x] = pixels[x, y] < 0 ? 0 : pixels[x, y] | unchecked((int)0xFF000000);
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, width);
        }
        return bitmap;
    }
}
