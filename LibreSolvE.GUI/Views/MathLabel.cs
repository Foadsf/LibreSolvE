using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using LibreSolvE.Core.Formatting;

namespace LibreSolvE.GUI.Views;

/// <summary>The name of a variable as in the Solution window of EES: Greek letters, indices, dots and bars.</summary>
public sealed class MathLabel : Control
{
    public static readonly StyledProperty<string?> SymbolProperty = AvaloniaProperty.Register<MathLabel, string?>(nameof(Symbol));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<MathLabel, double>(nameof(Size), 15);
    public string? Symbol { get => GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    private readonly SceneDrawing _drawing = new();
    private MathBox? _box;

    static MathLabel() => AffectsMeasure<MathLabel>(SymbolProperty, SizeProperty);

    public MathLabel() => ActualThemeVariantChanged += (_, _) => { InvalidateMeasure(); InvalidateVisual(); };

    protected override Size MeasureOverride(Size available)
    {
        _box = string.IsNullOrEmpty(Symbol) ? null : new MathLayout(ActualThemeVariant == ThemeVariant.Dark ? EquationInk.DarkMath : EquationInk.LightMath, FormattedEquationsView.WidthOf).Set(MathNotation.OfName(Symbol), Size);
        InvalidateVisual();
        return _box == null ? default : new Size(Math.Min(available.Width, _box.Width), _box.Up + _box.Down);
    }

    public override void Render(DrawingContext context)
    {
        if (_box == null) return;
        using var clip = context.PushClip(new Rect(Bounds.Size));
        using var place = context.PushTransform(Matrix.CreateTranslation(0, _box.Up));
        _drawing.Draw(context, _box.Items);
    }
}
