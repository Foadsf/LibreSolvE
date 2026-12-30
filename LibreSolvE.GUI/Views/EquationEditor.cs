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
    private int[] _starts = { 0 };
    private Size _letter;
    /// <summary>Of a long text: the lines that are seen now, and those that are laid out around them and around the caret.</summary>
    private (int First, int Last) _seen = (0, 100), _around, _aroundCaret;
    private bool _inPart;

    public EquationPresenter() => EffectiveViewportChanged += (_, e) =>
    {
        if (_letter.Height <= 0 || e.EffectiveViewport.Height <= 0) return;
        _seen = ((int)Math.Max(0, e.EffectiveViewport.Top / _letter.Height), (int)Math.Clamp(e.EffectiveViewport.Bottom / _letter.Height, 0, _starts.Length));
        if (_inPart && (_seen.First < _around.First || _seen.Last > _around.Last)) InvalidateTextLayout();
    };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        // The caret gets its place from the layout, so the line it goes to must be there first.
        if (_inPart && change.Property == CaretIndexProperty && EquationText.LineOf(_starts, CaretIndex) is var line
            && !(line > _around.First && line < _around.Last) && !(line > _aroundCaret.First && line < _aroundCaret.Last)) InvalidateTextLayout();
        base.OnPropertyChanged(change);
    }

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
            _starts = EquationText.StartsOf(text);
            using (var letter = new TextLayout("0", typeface, FontSize, Foreground, letterSpacing: LetterSpacing)) _letter = new Size(letter.Width, LineHeight > 0 ? LineHeight : letter.Height);
            _styles = EquationColors.Of(text).Where(p => p.Part != EquationPart.Number).Select(p => new ValueSpan<TextRunProperties>(p.Start, p.Length, looks[p.Part])).ToList();
        }
        _inPart = _starts.Length > EquationText.Short && TextWrapping == TextWrapping.NoWrap;
        if (_inPart)
        {
            int page = _seen.Last - _seen.First + 1, caret = EquationText.LineOf(_starts, CaretIndex);
            _around = (_seen.First - page, _seen.Last + page);
            _aroundCaret = (caret - page, caret + page);
            var plain = new GenericTextRunProperties(typeface, FontSize, null, Foreground);
            return new TextLayout(new EquationText(text, _starts, _styles, plain, _letter, _around, _aroundCaret), new GenericTextParagraphProperties(plain, TextAlignment, TextWrapping, _letter.Height, LetterSpacing));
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
    /// <summary>The highlighted lines, from 1.</summary>
    public IReadOnlyCollection<int> Marked { get; set; } = Array.Empty<int>();

    static EditorLines() => AffectsRender<EditorLines>(ErrorLineProperty, CaretProperty, TextProperty, LineSizeProperty);

    public EditorLines() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (Presenter is not { } text || text.TextLayout.TextLines.Count == 0) return;
        double height = text.TextLayout.TextLines[0].Height;
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        string all = Text ?? "";
        int line = all.AsSpan(0, Math.Min(Caret, all.Length)).Count('\n');
        context.FillRectangle(SceneDrawing.BrushOf(dark ? "#1A2436" : "#F3F7FC"), new Rect(0, text.Bounds.Top + line * height, Bounds.Width, height));
        foreach (int marked in Marked) context.FillRectangle(SceneDrawing.BrushOf(dark ? "#4A4215" : "#FFF3A3"), new Rect(0, text.Bounds.Top + (marked - 1) * height, Bounds.Width, height));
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
    private EditorLines? _lines;
    private readonly SortedSet<int> _marked = new();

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
        if (e.NameScope.Find<EditorLines>("PART_Lines") is { } lines) (_lines, lines.Presenter, lines.Marked) = (lines, _text, _marked);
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
        if (change.Property != TextProperty) return;
        ErrorLine = 0;
        if (_marked.Count > 0) MoveMarks(change.GetOldValue<string?>() ?? "", change.GetNewValue<string?>() ?? "");
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _popup.IsOpen = false;
    }

    /// <summary>The list was asked for, or the user went through it.</summary>
    private bool _isChosen;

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
        _isChosen = least == 1;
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
        if (IsReadOnly && e.Key is Key.Z or Key.Y && e.KeyModifiers == KeyModifiers.Control) { e.Handled = IsReadOnly; return; }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control) { Offer(1); e.Handled = true; return; }
        if (!_popup.IsOpen)
        {
            if (e.Key is Key.PageDown or Key.PageUp && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) { Page(e.Key == Key.PageDown ? 1 : -1, e.KeyModifiers == KeyModifiers.Shift); e.Handled = true; return; }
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
            // T_1 may be complete although there is a T_10: Enter ends the line unless something was chosen from the list.
            case Key.Enter when !_isChosen || e.KeyModifiers != KeyModifiers.None: _popup.IsOpen = false; return;
            case Key.Tab or Key.Enter when e.KeyModifiers == KeyModifiers.None: Take(); break;
            case Key.Escape: _popup.IsOpen = false; break;
            case Key.Left or Key.Right or Key.Home or Key.End: _popup.IsOpen = false; return;
            case Key.Back: Avalonia.Threading.Dispatcher.UIThread.Post(() => Offer(2)); return;
            default: return;
        }
        _isChosen = true;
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

    /// <summary>Highlights the lines of the selection, or takes that away when all of them are highlighted.</summary>
    public void Highlight()
    {
        var text = (Text ?? "").AsSpan();
        int start = Math.Min(SelectionStart, SelectionEnd), end = Math.Max(SelectionStart, SelectionEnd);
        if (end > start && text[end - 1] == '\n') end--;
        int first = text[..start].Count('\n') + 1;
        var lines = Enumerable.Range(first, text[start..end].Count('\n') + 1).ToList();
        if (!lines.All(_marked.Remove)) _marked.UnionWith(lines);
        _lines?.InvalidateVisual();
    }

    public void ClearHighlights()
    {
        _marked.Clear();
        _lines?.InvalidateVisual();
    }

    /// <summary>Keeps the highlight on its lines when lines are added or taken away before them.</summary>
    private void MoveMarks(string old, string now)
    {
        int same = old.AsSpan().CommonPrefixLength(now), tail = 0, most = Math.Min(old.Length, now.Length) - same;
        while (tail < most && old[^(tail + 1)] == now[^(tail + 1)]) tail++;
        int before = old.AsSpan(0, same).Count('\n') + 1, removed = old.AsSpan(same, old.Length - same - tail).Count('\n'), added = now.AsSpan(same, now.Length - same - tail).Count('\n');
        if (removed == added) return;
        // A line break typed at the start of a line moves that line down.
        bool moves = same == 0 || old[same - 1] == '\n';
        var kept = _marked.Where(m => m <= before || m > before + removed).Select(m => m < before || m == before && !(moves && removed == 0) ? m : m + added - removed).ToList();
        _marked.Clear();
        _marked.UnionWith(kept);
        _lines?.InvalidateVisual();
    }

    /// <summary>Puts another text in place of all, as one step that can be undone.</summary>
    public void Replace(string text)
    {
        string old = Text ?? "";
        int same = old.AsSpan().CommonPrefixLength(text), tail = 0, most = Math.Min(old.Length, text.Length) - same;
        while (tail < most && old[^(tail + 1)] == text[^(tail + 1)]) tail++;
        (SelectionStart, SelectionEnd) = (same, old.Length - tail);
        SelectedText = text[same..(text.Length - tail)];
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

    private double LineStep => _text is { } shown && shown.TextLayout.TextLines.Count > 0 ? shown.TextLayout.TextLines[0].Height : 0;

    /// <summary>Moves the caret and the view by what is visible. The editor is as high as its text and the pane around it scrolls, so the text box itself knows no pages.</summary>
    private void Page(int way, bool select)
    {
        if (this.FindAncestorOfType<ScrollViewer>() is not { } pane || LineStep is not (> 0 and var step)) return;
        string text = Text ?? "";
        int[] starts = EquationText.StartsOf(text);
        int from = CaretIndex, line = EquationText.LineOf(starts, from), rows = Math.Max(1, (int)(pane.Viewport.Height / step) - 1);
        int to = Math.Clamp(line + way * rows, 0, starts.Length - 1);
        int end = to + 1 < starts.Length ? starts[to + 1] - 1 : text.Length;
        if (end > starts[to] && end < text.Length && text[end - 1] == '\r') end--;
        int at = to == line ? way > 0 ? text.Length : 0 : Math.Min(starts[to] + from - starts[line], end);
        int anchor = SelectionStart;
        pane.Offset = pane.Offset.WithY(Math.Clamp(pane.Offset.Y + way * rows * step, 0, Math.Max(0, pane.Extent.Height - pane.Viewport.Height)));
        CaretIndex = at;
        if (select) (SelectionStart, SelectionEnd) = (anchor, at);
        else (SelectionStart, SelectionEnd) = (at, at);
    }

    /// <summary>Scrolls to the caret after a jump, with lines above and below it; does nothing when its line is well in view.</summary>
    public void Reveal()
    {
        if (this.FindAncestorOfType<ScrollViewer>() is not { } pane || LineStep is not (> 0 and var step)) return;
        double y = Padding.Top + (CaretLine - 1) * step;
        if (y >= pane.Offset.Y + step && y + 3 * step <= pane.Offset.Y + pane.Viewport.Height) return;
        pane.Offset = pane.Offset.WithY(Math.Clamp(y - pane.Viewport.Height / 3, 0, Math.Max(0, pane.Extent.Height - pane.Viewport.Height)));
    }

    /// <summary>The line of the caret, counted from 1.</summary>
    public int CaretLine => (Text ?? "").AsSpan(0, Math.Min(CaretIndex, (Text ?? "").Length)).Count('\n') + 1;
}
