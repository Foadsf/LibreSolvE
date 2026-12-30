using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LibreSolvE.Core.Plotting;
using SkiaSharp;

namespace LibreSolvE.GUI.Views;

/// <summary>An area that colours what lies under it, as ink on paper: lines below it stay to be seen.</summary>
internal sealed class SeeThroughArea(IReadOnlyList<ScenePoint> outline, Color color, Rect bounds) : ICustomDrawOperation
{
    public Rect Bounds => bounds;
    public bool HitTest(Point p) => false;
    public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
    public void Dispose() { }

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature) return;
        using var lease = feature.Lease();
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        path.MoveTo((float)outline[0].X, (float)outline[0].Y);
        for (int i = 1; i < outline.Count; i++) path.LineTo((float)outline[i].X, (float)outline[i].Y);
        path.Close();
        using var paint = new SKPaint { Color = new SKColor(color.R, color.G, color.B), BlendMode = SKBlendMode.Multiply, IsAntialias = true };
        lease.SkCanvas.DrawPath(path, paint);
    }
}
