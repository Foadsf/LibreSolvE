using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using LibreSolvE.Core.Printing;

namespace LibreSolvE.GUI.Views;

/// <summary>The pages of a report as they will be printed, one below the other.</summary>
public sealed class ReportView : Control
{
    /// <summary>The room for text on an A4 page with the margins of a printed report, in points.</summary>
    public const double TextWidth = 499;
    private const double Margins = 28;
    private readonly SceneDrawing _drawing = new();
    private IReadOnlyList<ReportStrip> _strips = Array.Empty<ReportStrip>();
    private Rect _seen;

    public ReportView() => EffectiveViewportChanged += (_, e) => { _seen = e.EffectiveViewport; InvalidateVisual(); };

    public IReadOnlyList<ReportStrip> Strips
    {
        get => _strips;
        set { _strips = value; _drawing.Clear(); InvalidateMeasure(); InvalidateVisual(); }
    }

    private double Scale(double width) => double.IsInfinity(width) ? 1 : Math.Max(0.2, width / (TextWidth + 2 * Margins));
    private static double HeightOf(ReportStrip strip) => strip.NewPage ? 24 : strip.Height;

    protected override Size MeasureOverride(Size available)
    {
        double scale = Scale(available.Width);
        return new Size((TextWidth + 2 * Margins) * scale, (_strips.Sum(HeightOf) + 2 * Margins) * scale);
    }

    public override void Render(DrawingContext context)
    {
        double scale = Scale(Bounds.Width), y = Margins;
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        foreach (ReportStrip strip in _strips)
        {
            double height = HeightOf(strip);
            if (strip.NewPage) context.DrawLine(new Pen(Brushes.LightGray, 1, DashStyle.Dash), new Point(0, (y + 12) * scale), new Point(Bounds.Width, (y + 12) * scale));
            else if (strip.Items.Count > 0 && (_seen.Height <= 0 || (y + height) * scale >= _seen.Top && y * scale <= _seen.Bottom))
                using (context.PushTransform(Matrix.CreateScale(strip.Scale * scale, strip.Scale * scale) * Matrix.CreateTranslation((Margins + strip.X) * scale, y * scale)))
                    _drawing.Draw(context, strip.Items, strip.Axes is { } a ? new Rect(new Point(a.Left, a.Top), new Point(a.Right, a.Bottom)) : null);
            y += height;
        }
    }
}

/// <summary>The Report window: the text on the left, and the report with its values, equations and plots on the right.</summary>
public sealed class ReportWindow : Window
{
    private readonly TextBox _text = new() { AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Code,Consolas,Monospace"), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Top };
    private readonly ReportView _view = new();
    private readonly TextBlock _note = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly MenuFlyout _values = new(), _windows = new();
    private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _setting;

    /// <summary>Draws the text again: gives the strips and what to say below them.</summary>
    public Func<string, (IReadOnlyList<ReportStrip> Strips, string Note)>? Draw { get; set; }
    public string Text => _text.Text ?? "";
    /// <summary>The text was changed since it was last saved.</summary>
    public bool Changed { get; set; }
    public event Action<string>? Asked;

    public ReportWindow()
    {
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ("Report", 1080, 720, 640, 360, WindowStartupLocation.CenterOwner);
        Bind(BackgroundProperty, new DynamicResourceExtension("SurfaceBg"));
        _note.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted"));
        AutomationProperties.SetName(_text, "Text of the report");
        AutomationProperties.SetName(_view, "Report");
        Button Does(string text, string tip, Action action)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6) };
            button.Classes.Add("subtle");
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => { action(); };
            return button;
        }
        Button Lists(string text, string tip, MenuFlyout flyout) { var button = Does(text, tip, () => { }); button.Flyout = flyout; return button; }
        var bar = new WrapPanel
        {
            Margin = new Thickness(14, 12, 14, 2),
            Children =
            {
                Lists("Value ▾", "Put in a variable that follows the solution", _values), Lists("Window ▾", "Put in a plot, table, Diagram or the equations", _windows),
                Does("Heading", "Make the line a heading", () => StartLine("## ")), Does("List", "Make the line a point of a list", () => StartLine("- ")),
                Does("Bold", "Ctrl+B", () => Around("**")), Does("Italic", "Ctrl+I", () => Around("*")), Does("New Page", "Go on at a new page", () => Put("\n\n{New Page}\n\n")),
                Does("Update", "Take over the values of the last solution (F5)", Redraw), Does("Save", "Keep the report beside the model (Ctrl+S)", () => Asked?.Invoke("Save")),
                Does("Save PDF...", "Save the pages as a PDF file", () => Asked?.Invoke("Pdf")), Does("Save HTML...", "Save as a web page, which word processors open too", () => Asked?.Invoke("Html")), Does("Print...", "Ctrl+P", () => Asked?.Invoke("Print"))
            }
        };
        var pages = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Brushes.White, Child = new ScrollViewer { Content = _view } };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,8,3*"), Margin = new Thickness(14, 0), Children = { _text, new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent }, pages } };
        for (int i = 0; i < 3; i++) Grid.SetColumn(body.Children[i], i);
        var below = new Border { Padding = new Thickness(14, 8), Child = _note };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(below, Dock.Bottom);
        Content = new DockPanel { Children = { bar, below, body } };
        _text.TextChanged += (_, _) => { if (_setting) return; Changed = true; _wait.Stop(); _wait.Start(); };
        _wait.Tick += (_, _) => Redraw();
        Activated += (_, _) => Redraw();
        Closed += (_, _) => _wait.Stop();
    }

    public void Show(string text, IEnumerable<string> variables, IEnumerable<string> windows)
    {
        _setting = true;
        _text.Text = text;
        _setting = false;
        Offer(variables, windows);
        Redraw();
        _text.Focus();
    }

    /// <summary>What the lists have to choose from.</summary>
    public void Offer(IEnumerable<string> variables, IEnumerable<string> windows)
    {
        MenuItem Item(string name, Func<string> puts)
        {
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            item.Click += (_, _) => Put(puts());
            return item;
        }
        _values.Items.Clear();
        foreach (string name in variables)
        {
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            item.Items.Add(Item("Name = value and units", () => $"{{{name}:name}} = {{{name}}}"));
            item.Items.Add(Item("Value and units", () => $"{{{name}}}"));
            item.Items.Add(Item("Value", () => $"{{{name}:value}}"));
            item.Items.Add(Item("Units", () => $"{{{name}:units}}"));
            item.Items.Add(Item("Name", () => $"{{{name}:name}}"));
            _values.Items.Add(item);
        }
        if (_values.Items.Count == 0) _values.Items.Add(new MenuItem { Header = "Solve the model first", IsEnabled = false });
        _windows.Items.Clear();
        foreach (string name in windows) _windows.Items.Add(Item(name, () => $"\n\n{{{name}}}\n\n"));
    }

    private void Redraw()
    {
        _wait.Stop();
        if (Draw == null) return;
        (_view.Strips, _note.Text) = Draw(Text);
    }

    private void Put(string text)
    {
        _text.SelectedText = text;
        _text.Focus();
    }

    private void Around(string mark)
    {
        string chosen = _text.SelectedText ?? "";
        Put(mark + chosen + mark);
        if (chosen.Length == 0) _text.CaretIndex -= mark.Length;
    }

    private void StartLine(string mark)
    {
        string all = Text;
        int start = _text.CaretIndex <= 0 ? 0 : all.LastIndexOf('\n', Math.Min(all.Length, _text.CaretIndex) - 1) + 1;
        (_text.SelectionStart, _text.SelectionEnd) = (start, start);
        Put(mark);
        _text.CaretIndex = Text.IndexOf('\n', start) is >= 0 and var end ? end : Text.Length;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool control = e.KeyModifiers == KeyModifiers.Control;
        switch (e.Key)
        {
            case Key.B when control: Around("**"); break;
            case Key.I when control: Around("*"); break;
            case Key.S when control: Asked?.Invoke("Save"); break;
            case Key.P when control: Asked?.Invoke("Print"); break;
            case Key.F5: Redraw(); break;
            case Key.Escape: Close(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }
}
