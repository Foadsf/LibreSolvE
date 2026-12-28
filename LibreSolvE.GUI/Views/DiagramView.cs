using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.GUI.Views;

/// <summary>What the user did on a Diagram window. The program carries it out and gives the view a new scene.</summary>
public interface IDiagramUser
{
    void Entered(DiagramItem item, string text);
    void Chosen(DiagramItem item, int choice);
    void Checked(DiagramItem item, bool on);
    void Pressed(DiagramItem button);
    void OpenWindow(int number);
    void PickFile(DiagramItem item);
    void Moved(DiagramItem item, DiagramRect to);
    void Edit(DiagramItem item);
    void Deleted(DiagramItem item);
    (double Low, double High) LimitsOf(DiagramItem item);
}

/// <summary>A Diagram window: the drawing, with controls on it that work. While it is edited its items can be moved instead.</summary>
public sealed class DiagramView : UserControl
{
    public static readonly StyledProperty<DiagramScene?> SceneProperty = AvaloniaProperty.Register<DiagramView, DiagramScene?>(nameof(Scene));
    public static readonly StyledProperty<IDiagramUser?> UserProperty = AvaloniaProperty.Register<DiagramView, IDiagramUser?>(nameof(User));
    public static readonly StyledProperty<bool> IsEditingProperty = AvaloniaProperty.Register<DiagramView, bool>(nameof(IsEditing));
    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<DiagramView, double>(nameof(Zoom), 0);

    public DiagramScene? Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public IDiagramUser? User { get => GetValue(UserProperty); set => SetValue(UserProperty, value); }
    public bool IsEditing { get => GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }
    /// <summary>1 is the size in EES; 0 fits the width of the window.</summary>
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }

    private readonly Sheet _sheet;
    private readonly LayoutTransformControl _scaled;
    private readonly ScrollViewer _scroll;

    public DiagramView()
    {
        _sheet = new Sheet(this);
        _scaled = new LayoutTransformControl { Child = _sheet, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _scroll = new ScrollViewer { Content = _scaled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;
        _scroll.SizeChanged += (_, _) => Fit();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty || change.Property == IsEditingProperty) { _sheet.Show(Scene); Fit(); }
        else if (change.Property == ZoomProperty) Fit();
    }

    private void Fit()
    {
        double scale = Zoom > 0 ? Zoom : Scene is { Width: > 0 } scene && _scroll.Bounds.Width > 40 ? Math.Clamp((_scroll.Bounds.Width - 18) / scene.Width, 0.35, 1) : 1;
        if (_scaled.LayoutTransform is ScaleTransform now && Math.Abs(now.ScaleX - scale) < 0.004) return;
        _scaled.LayoutTransform = new ScaleTransform(scale, scale);
    }

    /// <summary>The sheet with the drawing, on which the controls stand.</summary>
    private sealed class Sheet : Canvas
    {
        private readonly DiagramView _view;
        private readonly SceneDrawing _drawing = new();
        private DiagramScene? _scene;
        private bool _filling;
        private readonly Paper _paper;

        public Sheet(DiagramView view)
        {
            _paper = new Paper(this) { IsHitTestVisible = false };
            _view = view;
            Focusable = true;
            ClipToBounds = true;
            Background = Brushes.White;
        }

        public void Show(DiagramScene? scene)
        {
            // The control that is in use stays in use when the drawing changes.
            object? focused = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control) is { } control && Children.Contains(control) ? control.Tag : null;
            _filling = true;
            _drawing.Clear();
            _scene = scene;
            Children.Clear();
            Children.Add(_paper);
            if (_selected != null && scene?.Places.All(p => p.Item != _selected) != false) _selected = null;
            (Width, Height) = (_paper.Width, _paper.Height) = (scene?.Width ?? 0, scene?.Height ?? 0);
            if (scene != null && !_view.IsEditing) foreach (DiagramControl c in scene.Controls) Place(c);
            _filling = false;
            if (focused != null) Children.FirstOrDefault(c => Equals(c.Tag, focused) && c.Focusable)?.Focus();
            _paper.InvalidateVisual();
        }

        /// <summary>The layer below the controls.</summary>
        private sealed class Paper(Sheet sheet) : Control
        {
            public override void Render(DrawingContext context) => sheet.Paint(context);
        }

        private void Paint(DrawingContext context)
        {
            if (_scene == null) return;
            _drawing.Draw(context, _scene.Items);
            if (!_view.IsEditing) return;
            foreach (var (item, place) in _scene.Places)
            {
                var frame = new Rect(place.Left, place.Top, Math.Max(place.Width, 6), Math.Max(place.Height, 6)).Inflate(2);
                if (_scene.Controls.FirstOrDefault(c => c.Item == item) is { } control)
                {
                    context.DrawRectangle(SceneDrawing.BrushOf("#80DCE6F2"), new Pen(SceneDrawing.BrushOf("#94A3B8")), new Rect(control.Rect.Left, control.Rect.Top, control.Rect.Width, control.Rect.Height));
                    _drawing.Draw(context, new SceneItem[] { new SceneText(control.Rect.Left + 4, control.Rect.Top + control.Rect.Height / 2 + 4, new[] { new TextRun(control.Kind == ControlKind.RadioGroup && control.Text.Length == 0 ? string.Join(" / ", item.Choices) : control.Text, 0, false, false, false) }, Math.Min(12, control.FontSize)) });
                }
                if (item != _selected) continue;
                context.DrawRectangle(null, new Pen(SceneDrawing.BrushOf("#DC2626"), 1, DashStyle.Dash), frame);
                context.DrawRectangle(SceneDrawing.BrushOf("#DC2626"), null, Corner(place));
            }
        }

        // -------------------------------------------------------------- controls

        private void Place(DiagramControl c)
        {
            DiagramItem? item = c.Item;
            string name = item == null ? c.Text : Diagram.NameOf(item);
            Control control;
            switch (c.Kind)
            {
                case ControlKind.Entry:
                    var box = new TextBox { Text = c.Text, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0), MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(2) };
                    void Enter() { if (!_filling && box.Text != null && box.Text != item!.Entered) _view.User?.Entered(item, box.Text); }
                    box.LostFocus += (_, _) => Enter();
                    box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Enter(); box.SelectAll(); e.Handled = true; } };
                    control = box;
                    if (item!.PicksFile)
                    {
                        var browse = Styled(new Button { Content = "…", Padding = new Thickness(5, 0), Tag = null }, c);
                        browse.Click += (_, _) => _view.User?.PickFile(item);
                        Put(browse, c.Rect with { Left = c.Rect.Right + 2, Width = 24 }, $"Choose a file for {name}");
                    }
                    break;
                case ControlKind.List:
                    var list = new ComboBox { ItemsSource = item!.Choices, SelectedIndex = item.Choice, Padding = new Thickness(4, 0, 0, 0), MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(2) };
                    list.SelectionChanged += (_, _) => { if (!_filling && list.SelectedIndex >= 0) _view.User?.Chosen(item, list.SelectedIndex); };
                    control = list;
                    break;
                case ControlKind.Slider:
                    var (low, high) = _view.User?.LimitsOf(item!) ?? (0, 1);
                    var slider = new Slider { Minimum = low, Maximum = high, Value = Math.Clamp(item!.Value, low, high), MinHeight = 0, SmallChange = (high - low) / 100, LargeChange = (high - low) / 10 };
                    slider.ValueChanged += (_, e) => { if (!_filling) _view.User?.Entered(item, item.WholeNumbers ? Math.Round(e.NewValue).ToString(System.Globalization.CultureInfo.InvariantCulture) : e.NewValue.ToString("G4", System.Globalization.CultureInfo.InvariantCulture)); };
                    slider.Tag = item;
                    // The knob is higher than the line of text that the slider stands in.
                    Put(slider, c.Rect with { Top = c.Rect.Top + c.Rect.Height / 2 - 16, Height = 32 }, name);
                    return;
                case ControlKind.CheckBox:
                    var check = new CheckBox { Content = c.Text, IsChecked = item!.IsChecked, MinHeight = 0, Padding = new Thickness(5, 0, 0, 0) };
                    check.IsCheckedChanged += (_, _) => { if (!_filling) _view.User?.Checked(item, check.IsChecked == true); };
                    control = check;
                    break;
                case ControlKind.RadioGroup:
                    var frame = new Border { BorderBrush = SceneDrawing.BrushOf("#B4B4B4"), BorderThickness = new Thickness(1), Background = c.BackColor != null ? SceneDrawing.BrushOf(c.BackColor) : null, IsHitTestVisible = false };
                    Put(frame, c.Rect, null);
                    if (c.Text.Length > 0) Put(Styled(new TextBlock { Text = c.Text }, c), new(c.Rect.Left + 8, c.Rect.Top + 1, c.Rect.Width - 10, 1.3 * c.FontSize), null);
                    foreach (var (choice, place) in DiagramScene.Buttons(c))
                    {
                        var radio = Styled(new RadioButton { Content = item!.Choices[choice], IsChecked = choice == item.Choice, GroupName = $"group{item.GetHashCode()}", MinHeight = 0, Padding = new Thickness(5, 0, 0, 0), Tag = (item, choice) }, c);
                        radio.IsCheckedChanged += (_, _) => { if (!_filling && radio.IsChecked == true) _view.User?.Chosen(item, choice); };
                        Put(radio, place, item.Choices[choice]);
                    }
                    return;
                case ControlKind.HotArea:
                    control = new Border { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
                    control.PointerPressed += (_, e) => { _view.User?.OpenWindow(c.Window); e.Handled = true; };
                    ToolTip.SetTip(control, $"Opens {c.Text}");
                    break;
                default:
                    var button = new Button { Content = PlotMarkup.Plain(c.Text), Padding = new Thickness(2, 0), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3) };
                    button.Click += (_, _) => { if (item != null) _view.User?.Pressed(item); else _view.User?.OpenWindow(c.Window); };
                    control = button;
                    break;
            }
            control.Tag = item ?? (object)c.Window;
            Put(control is TemplatedControl styled ? Styled(styled, c) : control, c.Rect, name);
        }

        private static T Styled<T>(T control, DiagramControl c) where T : Control
        {
            IBrush ink = SceneDrawing.BrushOf(c.TextColor);
            FontWeight weight = c.Bold ? FontWeight.Bold : FontWeight.Normal;
            FontStyle style = c.Italic ? FontStyle.Italic : FontStyle.Normal;
            if (control is TemplatedControl t)
            {
                (t.FontSize, t.FontFamily, t.FontWeight, t.FontStyle) = (c.FontSize, SceneDrawing.FontOf(c.Font == "Symbol" ? null : c.Font), weight, style);
                // Buttons keep the look of the program.
                if (t is not Button || t is ToggleButton) t.Foreground = ink;
                if (c.BackColor != null && t is TextBox or ComboBox) t.Background = SceneDrawing.BrushOf(c.BackColor ?? "#FFFFFF");
            }
            else if (control is TextBlock text) (text.FontSize, text.FontFamily, text.FontWeight, text.Foreground) = (c.FontSize, SceneDrawing.FontOf(c.Font), weight, ink);
            return control;
        }

        private void Put(Control control, DiagramRect r, string? name)
        {
            SetLeft(control, r.Left);
            SetTop(control, r.Top);
            (control.Width, control.Height) = (Math.Max(r.Width, 12), Math.Max(r.Height, 10));
            if (name != null) AutomationProperties.SetName(control, name);
            Children.Add(control);
        }

        // -------------------------------------------------------------- editing

        private DiagramItem? _selected;
        private (Point From, DiagramRect Rect, bool Sizes)? _drag;

        private static Rect Corner(DiagramRect r) => new(Math.Max(r.Left + 2, r.Right - 4), Math.Max(r.Top + 2, r.Bottom - 4), 8, 8);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!_view.IsEditing || _scene == null) return;
            Focus();
            Point at = e.GetPosition(this);
            if (_selected != null && _scene.Places.FirstOrDefault(p => p.Item == _selected) is { Item: not null } mine && Corner(mine.Rect).Inflate(2).Contains(at)) _drag = (at, mine.Rect, true);
            else
            {
                // The smallest item under the pointer, so that what stands on a large box can be reached.
                var hit = _scene.Places.Where(p => new Rect(p.Rect.Left, p.Rect.Top, Math.Max(p.Rect.Width, 6), Math.Max(p.Rect.Height, 6)).Inflate(3).Contains(at)).OrderBy(p => Math.Max(p.Rect.Width, 6) * Math.Max(p.Rect.Height, 6)).FirstOrDefault();
                _selected = hit.Item;
                _drag = hit.Item != null ? (at, hit.Rect, false) : null;
                if (hit.Item != null && (e.ClickCount == 2 || e.GetCurrentPoint(this).Properties.IsRightButtonPressed)) { _drag = null; _view.User?.Edit(hit.Item); }
            }
            if (_drag != null) e.Pointer.Capture(this);
            _paper.InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_drag is not { } drag || _selected == null) return;
            Point at = e.GetPosition(this);
            double dx = at.X - drag.From.X, dy = at.Y - drag.From.Y;
            if (Math.Abs(dx) + Math.Abs(dy) < 2) return;
            _view.User?.Moved(_selected, Changed(_selected, drag.Rect, dx, dy, drag.Sizes));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _drag = null;
            e.Pointer.Capture(null);
        }

        /// <summary>The new place in terms of the item itself: a line has ends, and what a variable places stays where it says.</summary>
        private DiagramRect Changed(DiagramItem item, DiagramRect shown, double dx, double dy, bool sizes)
        {
            DiagramRect r = item.Rect;
            if (item.Kind == DiagramKind.Line)
                return sizes ? r with { Width = Math.Round(Math.Sign(r.Width == 0 ? 1 : r.Width) * Math.Max(0, shown.Width + dx)), Height = Math.Round(Math.Sign(r.Height == 0 ? 1 : r.Height) * Math.Max(0, shown.Height + dy)) }
                    : r with { Left = Math.Round(shown.Left + dx + (r.Width < 0 ? -r.Width : 0)), Top = Math.Round(shown.Top + dy + (r.Height < 0 ? -r.Height : 0)) };
            return sizes ? r with { Width = Math.Max(4, Math.Round(shown.Width + dx)), Height = Math.Max(4, Math.Round(shown.Height + dy)) } : r with { Left = Math.Round(shown.Left + dx), Top = Math.Round(shown.Top + dy) };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!_view.IsEditing || _selected == null || _scene?.Places.FirstOrDefault(p => p.Item == _selected) is not { Item: not null } place) return;
            var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
            if (dx != 0 || dy != 0) _view.User?.Moved(_selected, Changed(_selected, place.Rect, dx, dy, e.KeyModifiers.HasFlag(KeyModifiers.Control)));
            else if (e.Key == Key.Delete) _view.User?.Deleted(_selected);
            else if (e.Key == Key.Enter) _view.User?.Edit(_selected);
            else return;
            e.Handled = true;
        }
    }
}
