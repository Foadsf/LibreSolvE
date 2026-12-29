using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace LibreSolvE.GUI.Views;

/// <summary>A line drawing for a button, 20 by 20, in the colour of the text around it and one accent.</summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<Icon, string?>(nameof(Kind));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<Icon, IBrush?>(nameof(Accent));
    public string? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    static Icon() => AffectsRender<Icon>(KindProperty, AccentProperty, TextElement.ForegroundProperty);

    public Icon() => (Width, Height) = (20, 20);

    // Lines in the colour of the text, then lines in the accent colour.
    private static readonly Dictionary<string, (string Lines, string Accents)> Drawings = new()
    {
        ["new"] = ("M5,2.5H12L15.5,6V17.5H5Z M12,2.5V6H15.5", ""),
        ["open"] = ("M2.5,16V4.5H7.5L9,6.5H15V8.5 M2.5,16L5,8.5H17.5L15,16Z", ""),
        ["save"] = ("M3,3H14.5L17,5.5V17H3Z M6.5,3V7H13V3", "M6,17V11.5H14V17"),
        ["print"] = ("M5.5,7V2.5H14.5V7 M5.5,14.5H2.5V7H17.5V14.5H14.5", "M5.5,12H14.5V17.5H5.5Z"),
        ["cut"] = ("M6,2.5L13,13.5 M14,2.5L7,13.5", "M6,13.2A2.1,2.1 0 1 0 6,17.4A2.1,2.1 0 1 0 6,13.2 M14,13.2A2.1,2.1 0 1 0 14,17.4A2.1,2.1 0 1 0 14,13.2"),
        ["copy"] = ("M12.5,6.5V3H3V13.5H7.5", "M7.5,6.5H17V17H7.5Z"),
        ["paste"] = ("M7,4H4V17.5H8.5 M13,4H16V7.5 M7,2.5H13V5.5H7Z", "M8.5,8.5H16.5V17.5H8.5Z M10.5,11.5H14.5 M10.5,14.5H14.5"),
        ["comment"] = ("M7,3C5,3 5,4 5,5.5C5,8 5,9 3,10C5,11 5,12 5,14.5C5,16 5,17 7,17 M13,3C15,3 15,4 15,5.5C15,8 15,9 17,10C15,11 15,12 15,14.5C15,16 15,17 13,17", "M8.5,10H11.5"),
        ["varinfo"] = ("M2.5,3.5H17.5V16.5H2.5Z M2.5,7.5H17.5 M8,7.5V16.5", "M4,5.5H6 M10,10.5H15.5 M10,13.5H13.5"),
        ["funcinfo"] = ("M8.5,3C6.5,2.5 6,4 5.7,6L4.3,15C4,17 3.5,17.5 2,17 M3.5,8H8.5", "M10.5,9L16.5,16 M16.5,9L10.5,16"),
        ["units"] = ("M2.5,13L13,2.5L17.5,7L7,17.5Z", "M5.5,10L7.5,12 M8,7.5L9.5,9 M10.5,5L12.5,7"),
        ["check"] = ("M3,4H11 M3,8H9 M3,12H7", "M8.5,13L11.5,16.5L17,8"),
        ["checkunits"] = ("M3,3V9.5C3,11.5 7.5,11.5 7.5,9.5V3 M3,14V17.5 M7,14V17.5", "M9.5,12L12.5,16L17.5,7"),
        ["solve"] = ("", "M5.5,3.5L16,10L5.5,16.5Z"),
        ["solvetable"] = ("M2.5,3H14V8.5 M2.5,3V16.5H8.5 M2.5,7H14 M2.5,11.5H8.5 M7,3V16.5", "M11.5,10L18,14L11.5,18Z"),
        ["minmax"] = ("M2.5,2.5V17.5H17.5", "M4.5,5C6,14 8.5,14.5 10.5,10C12,6 14,5 16.5,11 M6.8,14.4H8.8"),
        ["uncertainty"] = ("M10,3V17 M7,3H13 M7,17H13", "M10,7A3,3 0 1 0 10,13A3,3 0 1 0 10,7"),
        ["guesses"] = ("M16.5,8A7,7 0 0 0 4,6.5 M3.5,12A7,7 0 0 0 16,13.5 M4,2.5V6.5H8 M16,17.5V13.5H12", ""),
        ["table"] = ("M2.5,3.5H17.5V16.5H2.5Z M2.5,7.5H17.5 M2.5,12H17.5 M7.5,3.5V16.5 M12.5,3.5V16.5", ""),
        ["newtable"] = ("M10,16.5H2.5V3.5H17.5V10 M2.5,7.5H17.5 M2.5,12H10 M7.5,3.5V16.5 M12.5,3.5V10", "M15,12V18 M12,15H18"),
        ["lookup"] = ("M11,16.5H2.5V3.5H17.5V8 M2.5,7.5H17.5 M7.5,3.5V16.5", "M13,9.5A3,3 0 1 0 13,15.5A3,3 0 1 0 13,9.5 M15.2,14.8L18,17.5"),
        ["plot"] = ("M2.5,2.5V17.5H17.5", "M4.5,14L8,9L11,11.5L16.5,4"),
        ["newplot"] = ("M2.5,2.5V17.5H11", "M4.5,13L8,8L11,10.5L16,4 M15,12V18 M12,15H18"),
        ["overlay"] = ("M2.5,2.5V17.5H17.5 M4.5,6L9,10L16.5,12", "M4.5,14L9,8L16.5,4"),
        ["property"] = ("M2.5,2.5V17.5H17.5", "M4.5,16C6,8 8,5 10.5,5C13,5 14.5,9 15.5,16 M3.8,11H17"),
        ["solution"] = ("M3,3H17V17H3Z", "M5.5,7H8 M5.5,10H8 M5.5,13H8 M10,7H14.5 M10,10H14.5 M10,13H14.5"),
        ["formatted"] = ("M4,10H16", "M7,3L12,7.5 M12,3L7,7.5 M8,12.5L9.7,15 M12.2,12.5L8.3,17.8"),
        ["residuals"] = ("M2.5,10H17.5", "M4.5,10V5 M7.5,10V13 M10.5,10V7.5 M13.5,10V15.5 M16,10V8"),
        ["flow"] = ("M7,2.5H13V6.5H7Z M2.5,13.5H8V17.5H2.5Z M12,13.5H17.5V17.5H12Z", "M10,6.5V10 M5.2,13.5V10H14.8V13.5"),
        ["arrays"] = ("M6,3H3V17H6 M14,3H17V17H14", "M7.5,7H8.5 M11.5,7H12.5 M7.5,10H8.5 M11.5,10H12.5 M7.5,13H8.5 M11.5,13H12.5"),
        ["integral"] = ("", "M13.5,4.5C13.5,2.5 11,2 10.5,5L9,15C8.5,18 6,17.5 6,15.5"),
        ["diagram"] = ("M2.5,7H7V13H2.5Z M13,10A2.8,2.8 0 1 0 18.5,10A2.8,2.8 0 1 0 13,10", "M7,10H13 M10.8,7.8L13,10L10.8,12.2"),
        ["report"] = ("M4,2.5H12.5L16,6V17.5H4Z M12.5,2.5V6H16", "M6.5,9H13.5 M6.5,12H13.5 M6.5,15H10.5"),
        ["macro"] = ("M2.5,4H17.5V16H2.5Z", "M5,7.5L7.5,10L5,12.5 M9.5,12.5H14"),
        ["playmacro"] = ("M10,16H2.5V4H17.5V8.5", "M5,7L7.5,9.5L5,12 M12,10.5L18,14.2L12,18Z"),
        ["help"] = ("M10,2.5A7.5,7.5 0 1 0 10,17.5A7.5,7.5 0 1 0 10,2.5", "M7.8,8C7.8,5 12.2,5 12.2,8C12.2,9.8 10,9.8 10,11.8 M10,14V14.4"),
        ["calculator"] = ("M4,2.5H16V17.5H4Z", "M6.5,5H13.5V7.5H6.5Z M7,11H7.2 M10,11H10.2 M13,11H13.2 M7,14.5H7.2 M10,14.5H10.2 M13,14.5H13.2"),
        ["examples"] = ("M10,5C8,3.5 5,3.5 2.5,4V15.5C5,15 8,15 10,16.5C12,15 15,15 17.5,15.5V4C15,3.5 12,3.5 10,5Z M10,5V16.5", ""),
        ["warning"] = ("M10,3L18,16.5H2Z", "M10,8V12 M10,14V14.4"),
        ["debug"] = ("M6.5,8A3.5,4 0 0 1 13.5,8V12.5A3.5,4 0 0 1 6.5,12.5Z M10,8V16.5", "M6.5,9L3,7 M6.5,12H2.5 M7,14.5L4,17 M13.5,9L17,7 M13.5,12H17.5 M13,14.5L16,17 M8,4.5L6.5,2.5 M12,4.5L13.5,2.5"),
        ["fit"] = ("M2.5,2.5V17.5H17.5 M6,13.5V13.7 M8.5,9V9.2 M12,9.5V9.7 M15,4.5V4.7", "M4.5,14.5C9,12.5 13,9 16.5,4"),
        ["sliders"] = ("M3,5.5H17 M3,10H17 M3,14.5H17", "M7,3.8V7.2 M13,8.3V11.7 M9,12.8V16.2"),
        ["pi"] = ("M3,5.5H17", "M7,5.5V16 M13,5.5V14C13,16 14.5,16.5 16,15.5"),
        ["popout"] = ("M8,4H3V17H16V12", "M11,3H17V9 M17,3L9.5,10.5"),
        ["moon"] = ("M15.5,12.5A7,7 0 1 1 8,3.5A5.5,5.5 0 0 0 15.5,12.5Z", ""),
        ["more"] = ("", "M5,8L10,13L15,8"),
        ["close"] = ("M5,5L15,15 M15,5L5,15", "")
    };
    private static readonly Dictionary<string, Geometry> Read = new();
    public static bool Exists(string kind) => Drawings.ContainsKey(kind);

    protected override Size MeasureOverride(Size available) => new(Width, Height);

    public override void Render(DrawingContext context)
    {
        if (Kind == null || !Drawings.TryGetValue(Kind, out var drawing)) return;
        IBrush ink = TextElement.GetForeground(this) ?? Brushes.Gray;
        using var fit = context.PushTransform(Matrix.CreateScale(Bounds.Width / 20, Bounds.Height / 20));
        Draw(drawing.Lines, ink);
        Draw(drawing.Accents, Accent ?? ink);

        void Draw(string data, IBrush brush)
        {
            if (data.Length == 0) return;
            if (!Read.TryGetValue(data, out Geometry? shape)) Read[data] = shape = Geometry.Parse(data);
            context.DrawGeometry(null, new Pen(brush, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), shape);
        }
    }
}
