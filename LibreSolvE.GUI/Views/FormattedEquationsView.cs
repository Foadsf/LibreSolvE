using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using LibreSolvE.Core.Formatting;

namespace LibreSolvE.GUI.Views;

/// <summary>The Formatted Equations window: the equations as they are written by hand.</summary>
public sealed class FormattedEquationsView : Control
{
    public static readonly StyledProperty<IReadOnlyList<MathNotation.Entry>?> EntriesProperty = AvaloniaProperty.Register<FormattedEquationsView, IReadOnlyList<MathNotation.Entry>?>(nameof(Entries));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<FormattedEquationsView, double>(nameof(Size), 16);
    public IReadOnlyList<MathNotation.Entry>? Entries { get => GetValue(EntriesProperty); set => SetValue(EntriesProperty, value); }
    /// <summary>Of the letters.</summary>
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    private const double Margins = 14;
    private readonly SceneDrawing _drawing = new();
    private List<MathLine> _lines = new();
    private double _setFor = -1;
    private int _under = -1, _chosen = -1;

    static FormattedEquationsView()
    {
        AffectsMeasure<FormattedEquationsView>(EntriesProperty, SizeProperty);
        FocusableProperty.OverrideDefaultValue<FormattedEquationsView>(true);
    }

    private Rect _seen;

    public FormattedEquationsView()
    {
        ActualThemeVariantChanged += (_, _) => { _setFor = -1; InvalidateMeasure(); };
        EffectiveViewportChanged += (_, e) => { _seen = e.EffectiveViewport; InvalidateVisual(); };
    }

    private bool Dark => ActualThemeVariant == ThemeVariant.Dark;

    internal static double WidthOf(string text, double size, bool bold, bool italic)
        => new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(SceneDrawing.FontOf(MathLayout.Family), italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size, null).WidthIncludingTrailingWhitespace;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != EntriesProperty && change.Property != SizeProperty) return;
        _setFor = -1;
        _under = _chosen = -1;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 900 : available.Width;
        if (_setFor != width)
        {
            _setFor = width;
            _lines = Entries is { } entries ? new MathLayout(Dark ? EquationInk.DarkMath : EquationInk.LightMath, WidthOf).Page(entries, Math.Max(120, width - 2 * Margins), Size) : new();
        }
        return new Size(_lines.Count == 0 ? 0 : _lines.Max(l => l.Width) + 2 * Margins, _lines.Count == 0 ? 0 : _lines[^1].Top + _lines[^1].Height + 2 * Margins);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so that it feels the mouse everywhere
        // Only what is on the screen: a model may have thousands of equations.
        Rect seen = _seen;
        for (int i = 0; i < _lines.Count; i++)
        {
            MathLine line = _lines[i];
            if (line.Top + line.Height + Margins < seen.Top || line.Top + Margins > seen.Bottom) continue;
            if (i == _under || i == _chosen) context.DrawRectangle(SceneDrawing.BrushOf(Dark ? i == _chosen ? "#24344F" : "#1A2436" : i == _chosen ? "#DCEBFF" : "#F1F6FC"), null, new Rect(4, Margins + line.Top, Math.Max(20, Bounds.Width - 8), line.Height), 5, 5);
            using (context.PushTransform(Matrix.CreateTranslation(Margins, Margins + line.Top))) _drawing.Draw(context, line.Items.Select(item => MathLayout.Shifted(item, 0, -line.Top)));
        }
    }

    /// <summary>The line at a place, or null.</summary>
    public MathLine? LineAt(Point place) => IndexAt(place) is >= 0 and var i ? _lines[i] : null;

    private int IndexAt(Point place) => _lines.FindIndex(l => place.Y >= l.Top + Margins && place.Y < l.Top + l.Height + Margins);

    /// <summary>Marks the formula of a line of the equations and scrolls to it.</summary>
    public void Choose(int line)
    {
        int at = -1;
        for (int i = 0; i < _lines.Count; i++) if (_lines[i].Line <= line && (at < 0 || _lines[i].Line > _lines[at].Line)) at = i;
        if (at < 0) return;
        _chosen = at;
        InvalidateVisual();
        this.BringIntoView(new Rect(0, _lines[at].Top - 40, 10, _lines[at].Height + 80));
    }

    public MathLine? Chosen => _chosen >= 0 && _chosen < _lines.Count ? _lines[_chosen] : null;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IndexAt(e.GetPosition(this)) is var now && now != _under) { _under = now; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _under = -1;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        _chosen = IndexAt(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_lines.Count == 0 || e.Key is not (Key.Up or Key.Down)) return;
        _chosen = Math.Clamp(_chosen + (e.Key == Key.Down ? 1 : -1), 0, _lines.Count - 1);
        this.BringIntoView(new Rect(0, _lines[_chosen].Top, 10, _lines[_chosen].Height + 2 * Margins));
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>One formula, or the whole window, as a picture in three times the size of the screen.</summary>
    public RenderTargetBitmap Picture(MathLine? only)
    {
        var lines = only == null ? new MathLayout(null, WidthOf).Page(Entries ?? Array.Empty<MathNotation.Entry>(), 900, Size) : new MathLayout(null, WidthOf).Page(new[] { only.Entry with { Indent = 0 } }, 900, Size);
        double width = lines.Count == 0 ? 10 : lines.Max(l => l.Width) + 16, height = lines.Count == 0 ? 10 : lines[^1].Top + lines[^1].Height + 12;
        double fine = Math.Min(3, 12000 / Math.Max(width, height));
        var picture = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(width * fine), (int)Math.Ceiling(height * fine)), new Vector(96 * fine, 96 * fine));
        using DrawingContext context = picture.CreateDrawingContext();
        context.FillRectangle(Brushes.White, new Rect(0, 0, width, height));
        using (context.PushTransform(Matrix.CreateTranslation(8, 6))) _drawing.Draw(context, lines.SelectMany(l => l.Items));
        return picture;
    }
}
