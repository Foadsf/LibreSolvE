using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.GUI.Views;

/// <summary>Draws a plot as the plot window of EES does. A plot in three dimensions turns when it is dragged.</summary>
public sealed class PlotSceneView : Control
{
    public static readonly StyledProperty<PlotData?> PlotProperty = AvaloniaProperty.Register<PlotSceneView, PlotData?>(nameof(Plot));

    private static readonly FontFamily Fonts = new("Arial, Helvetica, Liberation Sans, Sans-Serif");
    private static readonly Dictionary<string, IBrush> Brushes = new();

    private PlotScene? _scene;
    private readonly Dictionary<SceneImage, WriteableBitmap> _images = new(ReferenceEqualityComparer.Instance);
    private Point? _dragged;

    public PlotData? Plot
    {
        get => GetValue(PlotProperty);
        set => SetValue(PlotProperty, value);
    }

    static PlotSceneView() => AffectsMeasure<PlotSceneView>(PlotProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PlotProperty) return;
        Cursor = new Cursor(Plot is { IsThreeDimensional: true } ? StandardCursorType.SizeAll : StandardCursorType.Arrow);
        Rebuild();
    }

    private void Rebuild()
    {
        foreach (WriteableBitmap image in _images.Values) image.Dispose();
        _images.Clear();
        _scene = Plot == null ? null : PlotScene.Build(Plot);
        InvalidateVisual();
    }

    private double Scale(double width) => _scene == null || double.IsInfinity(width) ? 1 : Math.Min(1.6, width / _scene.Width);

    protected override Size MeasureOverride(Size available)
    {
        if (_scene == null) return default;
        double scale = Scale(available.Width);
        return new Size(_scene.Width * scale, _scene.Height * scale);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Plot is not { IsThreeDimensional: true } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragged = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragged is not { } from || Plot is not { } plot) return;
        Point to = e.GetPosition(this);
        plot.Settings.Azimuth = (plot.Settings.Azimuth - (to.X - from.X) * 0.5 + 720) % 360;
        plot.Settings.Elevation = Math.Clamp(plot.Settings.Elevation + (to.Y - from.Y) * 0.4, 0, 90);
        _dragged = to;
        Rebuild();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragged = null;
        e.Pointer.Capture(null);
    }

    public override void Render(DrawingContext context)
    {
        if (_scene == null) return;
        double scale = Scale(Bounds.Width);
        using (context.PushTransform(Matrix.CreateScale(scale, scale))) Draw(context, _scene);
    }

    private void Draw(DrawingContext context, PlotScene scene)
    {
        var whole = new Rect(0, 0, scene.Width, scene.Height);
        var axes = new Rect(new Point(scene.Axes.Left, scene.Axes.Top), new Point(scene.Axes.Right, scene.Axes.Bottom));
        context.FillRectangle(BrushOf("#FFFFFF"), whole);
        using var inside = context.PushClip(whole);
        foreach (SceneItem item in scene.Items)
        {
            switch (item)
            {
                case ScenePath { Points.Count: > 1 } path:
                    var line = new StreamGeometry();
                    using (StreamGeometryContext to = line.Open())
                    {
                        to.BeginFigure(new Point(path.Points[0].X, path.Points[0].Y), path.Fill != null);
                        for (int i = 1; i < path.Points.Count; i++) to.LineTo(new Point(path.Points[i].X, path.Points[i].Y));
                        to.EndFigure(path.Closed);
                    }
                    double width = Math.Max(0.1, path.Width);
                    // The lengths of dashes are counted in widths of the line here.
                    var dash = SvgPlotRenderer.DashOf(path.Dash, path.Width) is { } lengths ? new ImmutableDashStyle(lengths.Select(d => d / width), 0) : null;
                    var pen = path.Stroke == null ? null : new ImmutablePen((IImmutableBrush)BrushOf(path.Stroke), width, dash, PenLineCap.Flat, PenLineJoin.Round);
                    IBrush? fill = path.Fill == null ? null : BrushOf(path.Fill);
                    if (path.Clipped)
                        using (context.PushClip(axes)) context.DrawGeometry(fill, pen, line);
                    else context.DrawGeometry(fill, pen, line);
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

    private static void DrawText(DrawingContext context, SceneText text)
    {
        var parts = new List<(FormattedText Text, double Shift)>();
        foreach (TextRun run in text.Runs)
        {
            var typeface = new Typeface(Fonts, run.Italic ? FontStyle.Italic : FontStyle.Normal, run.Bold ? FontWeight.Bold : FontWeight.Normal);
            var part = new FormattedText(run.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, text.Size * (run.Level == 0 ? 1 : 0.72), BrushOf(text.Color));
            if (run.Underlined) part.SetTextDecorations(TextDecorations.Underline);
            parts.Add((part, run.Level * -0.38 * text.Size));
        }
        double width = parts.Sum(p => p.Text.WidthIncludingTrailingWhitespace);
        double x = text.Anchor switch { SceneAnchor.Middle => -width / 2, SceneAnchor.End => -width, _ => 0 };
        using var place = context.PushTransform(Matrix.CreateRotation(-text.Angle * Math.PI / 180) * Matrix.CreateTranslation(text.X, text.Y));
        foreach (var (part, shift) in parts)
        {
            context.DrawText(part, new Point(x, shift - part.Baseline));
            x += part.WidthIncludingTrailingWhitespace;
        }
    }

    private static IBrush BrushOf(string color)
    {
        if (!Brushes.TryGetValue(color, out IBrush? brush)) Brushes[color] = brush = new ImmutableSolidColorBrush(Color.Parse(color));
        return brush;
    }

    private static WriteableBitmap BitmapOf(int[,] pixels)
    {
        int width = pixels.GetLength(0), height = pixels.GetLength(1);
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer buffer = bitmap.Lock();
        var row = new int[width];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++) row[x] = pixels[x, y] | unchecked((int)0xFF000000);
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, width);
        }
        return bitmap;
    }

    /// <summary>Saves a plot as a PNG picture, twice as fine as on the screen.</summary>
    public static void SavePng(PlotData plot, string path)
    {
        var view = new PlotSceneView { Plot = plot };
        PlotScene scene = view._scene!;
        using var picture = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(scene.Width * 2), (int)Math.Ceiling(scene.Height * 2)), new Vector(192, 192));
        using (DrawingContext context = picture.CreateDrawingContext()) view.Draw(context, scene);
        picture.Save(path);
    }
}
