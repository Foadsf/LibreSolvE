using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.GUI.Views;

/// <summary>Draws a plot as the plot window of EES does. A plot in three dimensions turns when it is dragged.</summary>
public sealed partial class PlotSceneView : Control
{
    public static readonly StyledProperty<PlotData?> PlotProperty = AvaloniaProperty.Register<PlotSceneView, PlotData?>(nameof(Plot));


    private PlotScene? _scene;
    private readonly SceneDrawing _drawing = new();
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
        if (change.Property == EditedProperty) BeginEditing();
        if (change.Property != PlotProperty) return;
        Cursor = new Cursor(Plot is { IsThreeDimensional: true } ? StandardCursorType.SizeAll : StandardCursorType.Arrow);
        Rebuild();
    }

    private void Rebuild()
    {
        _drawing.Clear();
        _scene = Plot == null ? null : PlotScene.Build(Plot);
        InvalidateVisual();
    }

    /// <summary>What lies at a place: the inside of the axes, or the axis next to it.</summary>
    public Core.Session.PlotAxisName? AxisAt(Point place)
    {
        if (_scene == null || Plot is { IsThreeDimensional: true }) return null;
        double scale = Scale(Bounds.Width), x = place.X / scale, y = place.Y / scale;
        var (left, top, right, bottom) = _scene.Axes;
        if (y > bottom && x > left - 20 && x < right + 20) return Core.Session.PlotAxisName.X;
        if (x < left) return Core.Session.PlotAxisName.Y;
        if (x > right) return Core.Session.PlotAxisName.Right;
        return y < top ? Core.Session.PlotAxisName.Top : null;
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
        if (Edited != null && _scene != null) { PressedWhileEditing(e); return; }
        if (Plot is not { IsThreeDimensional: true } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragged = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Edited != null && _scene != null) { MovedWhileEditing(e); return; }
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
        if (Edited != null) ReleasedWhileEditing();
        _dragged = null;
        e.Pointer.Capture(null);
    }

    public override void Render(DrawingContext context)
    {
        if (_scene == null) return;
        double scale = Scale(Bounds.Width);
        using (context.PushTransform(Matrix.CreateScale(scale, scale))) { Draw(context, _scene); DrawSelection(context); }
    }

    private void Draw(DrawingContext context, PlotScene scene)
    {
        var whole = new Rect(0, 0, scene.Width, scene.Height);
        context.FillRectangle(Brushes.White, whole);
        using var inside = context.PushClip(whole);
        _drawing.Draw(context, scene.Items, new Rect(new Point(scene.Axes.Left, scene.Axes.Top), new Point(scene.Axes.Right, scene.Axes.Bottom)));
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
