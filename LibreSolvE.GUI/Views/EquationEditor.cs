using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Utilities;
using Avalonia.VisualTree;
using LibreSolvE.Core.Formatting;

namespace LibreSolvE.GUI.Views;

/// <summary>The colours of the parts of the equations: those of EES on a light page, lighter ones on a dark page.</summary>
internal static class EquationInk
{
    public static readonly MathInk LightMath = new(), DarkMath = new("#F1F5F9", "#94A3B8", "#7DB4FF", "#FF8FB1", "#5CC8FF");

    public static IBrush? Of(EquationPart part, bool dark) => SceneDrawing.BrushOf(part switch
    {
        EquationPart.Comment => dark ? "#7DB4FF" : "#1D4ED8",
        EquationPart.Heading => dark ? "#FF8FB1" : "#C2185B",
        EquationPart.Hidden => dark ? "#8593A8" : "#64748B",
        EquationPart.Directive => dark ? "#D3A6FF" : "#7E22CE",
        EquationPart.Keyword => dark ? "#5CC8FF" : "#1F5F99",
        EquationPart.Function => dark ? "#5EDCC0" : "#0C6B5E",
        EquationPart.Text => dark ? "#F5BD74" : "#9A4B00",
        EquationPart.Unit => dark ? "#9FB3C8" : "#5B6B7F",
        _ => dark ? "#F1F5F9" : "#0F172A"
    });
}

/// <summary>Shows the text of the equations with colours.</summary>
public sealed class EquationPresenter : TextPresenter
{
    private string? _colored;
    private bool _dark;
    private double _size;
    private IReadOnlyList<ValueSpan<TextRunProperties>> _styles = Array.Empty<ValueSpan<TextRunProperties>>();

    protected override TextLayout CreateTextLayout()
    {
        string text = Text ?? "";
        if (!string.IsNullOrEmpty(PreeditText)) return base.CreateTextLayout(); // while an input method composes a character
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        if (_colored != text || _dark != dark || _size != FontSize)
        {
            (_colored, _dark, _size) = (text, dark, FontSize);
            var italic = new Typeface(FontFamily, FontStyle.Italic, FontWeight, FontStretch);
            var bold = new Typeface(FontFamily, FontStyle, FontWeight.SemiBold, FontStretch);
            var looks = Enum.GetValues<EquationPart>().ToDictionary(p => p, p => (TextRunProperties)new GenericTextRunProperties(p switch { EquationPart.Heading or EquationPart.Keyword => bold, EquationPart.Hidden => italic, _ => typeface }, FontSize, null, EquationInk.Of(p, dark)));
            _styles = EquationColors.Of(text).Where(p => p.Part != EquationPart.Number).Select(p => new ValueSpan<TextRunProperties>(p.Start, p.Length, looks[p.Part])).ToList();
        }
        return new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping, maxWidth: double.PositiveInfinity, maxHeight: double.PositiveInfinity, lineHeight: LineHeight, letterSpacing: LetterSpacing, textStyleOverrides: _styles);
    }
}

/// <summary>Behind the text: the line of the caret and the line of an error.</summary>
public sealed class EditorLines : Control
{
    public static readonly StyledProperty<int> ErrorLineProperty = AvaloniaProperty.Register<EditorLines, int>(nameof(ErrorLine));
    public static readonly StyledProperty<int> CaretProperty = AvaloniaProperty.Register<EditorLines, int>(nameof(Caret));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<EditorLines, string?>(nameof(Text));
    public static readonly StyledProperty<double> LineSizeProperty = AvaloniaProperty.Register<EditorLines, double>(nameof(LineSize));
    public int ErrorLine { get => GetValue(ErrorLineProperty); set => SetValue(ErrorLineProperty, value); }
    public int Caret { get => GetValue(CaretProperty); set => SetValue(CaretProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Of the font, so that the marks move with the zoom.</summary>
    public double LineSize { get => GetValue(LineSizeProperty); set => SetValue(LineSizeProperty, value); }
    public TextPresenter? Presenter { get; set; }

    static EditorLines() => AffectsRender<EditorLines>(ErrorLineProperty, CaretProperty, TextProperty, LineSizeProperty);

    public EditorLines() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (Presenter is not { } text || text.TextLayout.TextLines.Count == 0) return;
        double height = text.TextLayout.TextLines[0].Height;
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        string all = Text ?? "";
        int line = 0;
        for (int i = 0; i < Math.Min(Caret, all.Length); i++) if (all[i] == '\n') line++;
        context.FillRectangle(SceneDrawing.BrushOf(dark ? "#1A2436" : "#F3F7FC"), new Rect(0, text.Bounds.Top + line * height, Bounds.Width, height));
        if (ErrorLine < 1) return;
        var wrong = new Rect(0, text.Bounds.Top + (ErrorLine - 1) * height, Bounds.Width, height);
        context.FillRectangle(SceneDrawing.BrushOf(dark ? "#4A1D24" : "#FDE4E4"), wrong);
        context.FillRectangle(SceneDrawing.BrushOf("#DC2626"), wrong.WithWidth(3));
    }
}

/// <summary>The editor of the Equations window: colours, the commands of EES's menu for the right mouse button, and names to choose from while typing.</summary>
public sealed class EquationEditor : TextBox
{
    public static readonly StyledProperty<int> ErrorLineProperty = AvaloniaProperty.Register<EquationEditor, int>(nameof(ErrorLine));
    /// <summary>The line that an error message is about, counted from 1, or 0.</summary>
    public int ErrorLine { get => GetValue(ErrorLineProperty); set => SetValue(ErrorLineProperty, value); }

    protected override Type StyleKeyOverride => typeof(EquationEditor);

    /// <summary>Gives the names that begin with a word, with what they are.</summary>
    public Func<string, string, IEnumerable<(string Name, string What)>>? Names { get; set; }

    private readonly ListBox _choices = new() { MaxHeight = 210, MinWidth = 260, Focusable = false, BorderThickness = new Thickness(0), Padding = new Thickness(2) };
    private readonly Popup _popup = new() { Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.BottomLeft, PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight, IsLightDismissEnabled = false };
    private TextPresenter? _text;

    public EquationEditor()
    {
        _popup.Child = new Border { Child = _choices, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(2), Classes = { "choices" } };
        _choices.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Choice>((c, _) =>
        {
            var what = new TextBlock { Text = c?.What, FontSize = 10.5, Opacity = 0.65, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            DockPanel.SetDock(what, Dock.Right);
            return new DockPanel { Children = { what, new TextBlock { Text = c?.Name, FontFamily = FontFamily, FontSize = 12 } } };
        });
        _choices.Tapped += (_, _) => Take();
        AddHandler(KeyDownEvent, OnKeysOfChoices, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private sealed record Choice(string Name, string What);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _text = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
        if (e.NameScope.Find<EditorLines>("PART_Lines") is { } lines) lines.Presenter = _text;
        if (e.NameScope.Find<Panel>("PART_Room") is { } room)
        {
            (_popup.Parent as Panel)?.Children.Remove(_popup);
            room.Children.Add(_popup);
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (string.IsNullOrEmpty(e.Text)) return;
        if (char.IsLetterOrDigit(e.Text[^1]) || e.Text[^1] is '_' or '$') Offer(2);
        else _popup.IsOpen = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) ErrorLine = 0;
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _popup.IsOpen = false;
    }

    /// <summary>Shows the names that begin with the word before the caret.</summary>
    /// <param name="least">How many letters it must have.</param>
    private void Offer(int least)
    {
        string text = Text ?? "";
        _popup.IsOpen = false;
        if (IsReadOnly || Names == null || _text == null || EquationColors.WordBefore(text, CaretIndex) is not { } word || word.Word.Length < least) return;
        if (CaretIndex < text.Length && char.IsLetterOrDigit(text[CaretIndex])) return; // inside a word
        var found = Names(word.Word, text).Take(60).Select(n => new Choice(n.Name, n.What)).ToList();
        if (found.Count == 0 || found.Count == 1 && found[0].Name.Equals(word.Word, StringComparison.OrdinalIgnoreCase)) return;
        _choices.ItemsSource = found;
        _choices.SelectedIndex = 0;
        Rect at = _text.TextLayout.HitTestTextPosition(word.Start);
        _popup.PlacementTarget = _text;
        _popup.PlacementRect = at.WithWidth(1);
        _popup.IsOpen = true;
    }

    private void Take()
    {
        if (_choices.SelectedItem is Choice chosen && EquationColors.WordBefore(Text ?? "", CaretIndex) is { } word)
        {
            string text = Text ?? "";
            bool call = chosen.What.StartsWith("function", StringComparison.Ordinal) && !(CaretIndex < text.Length && text[CaretIndex] == '(');
            (SelectionStart, SelectionEnd) = (word.Start, CaretIndex);
            SelectedText = chosen.Name + (call ? "(" : "");
        }
        _popup.IsOpen = false;
        Focus();
    }

    private void OnKeysOfChoices(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control) { Offer(1); e.Handled = true; return; }
        if (!_popup.IsOpen)
        {
            if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && SelectedText.Contains('\n')) { Indent(e.KeyModifiers == KeyModifiers.Shift); e.Handled = true; }
            return;
        }
        int count = _choices.ItemCount;
        switch (e.Key)
        {
            case Key.Down: _choices.SelectedIndex = (_choices.SelectedIndex + 1) % count; break;
            case Key.Up: _choices.SelectedIndex = (_choices.SelectedIndex + count - 1) % count; break;
            case Key.PageDown: _choices.SelectedIndex = Math.Min(count - 1, _choices.SelectedIndex + 8); break;
            case Key.PageUp: _choices.SelectedIndex = Math.Max(0, _choices.SelectedIndex - 8); break;
            case Key.Tab or Key.Enter when e.KeyModifiers == KeyModifiers.None: Take(); break;
            case Key.Escape: _popup.IsOpen = false; break;
            case Key.Left or Key.Right or Key.Home or Key.End: _popup.IsOpen = false; return;
            case Key.Back: Avalonia.Threading.Dispatcher.UIThread.Post(() => Offer(2)); return;
            default: return;
        }
        if (_choices.SelectedItem is { } shown) _choices.ScrollIntoView(shown);
        e.Handled = true;
    }

    /// <summary>True when Escape has something to close here first.</summary>
    public bool IsChoosing => _popup.IsOpen;

    /// <summary>Puts the selection between marks, or takes them away: { } or " ".</summary>
    public void Comment(char open, char close)
    {
        if (IsReadOnly) return;
        Focus();
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        string text = Text ?? "";
        if (start == end)
        {
            start = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
            end = text.IndexOf('\n', end) is >= 0 and var next ? next : text.Length;
            if (end > start && text[end - 1] == '\r') end--;
        }
        string chosen = text[start..end], bare = chosen.Trim();
        (SelectionStart, SelectionEnd) = (start, end);
        string changed = bare.Length > 1 && bare[0] == open && bare[^1] == close
            ? chosen[..chosen.IndexOf(open)] + bare[1..^1] + chosen[(chosen.LastIndexOf(close) + 1)..]
            : open + chosen + close;
        SelectedText = changed;
        (SelectionStart, SelectionEnd) = (start, start + changed.Length);
    }

    private void Indent(bool back)
    {
        string text = Text ?? "";
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        start = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        (SelectionStart, SelectionEnd) = (start, end);
        string changed = string.Join('\n', text[start..end].Split('\n').Select(l => !back ? "  " + l : l.StartsWith("  ") ? l[2..] : l.TrimStart(' ', '\t')));
        SelectedText = changed;
        (SelectionStart, SelectionEnd) = (start, start + changed.Length);
    }

    /// <summary>The line of the caret, counted from 1.</summary>
    public int CaretLine => (Text ?? "").Take(CaretIndex).Count(c => c == '\n') + 1;
}
