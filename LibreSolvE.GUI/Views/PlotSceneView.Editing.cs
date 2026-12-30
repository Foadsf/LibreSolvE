using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>What is done with the texts and drawings on a plot while they are edited, as with the tool bar of EES's plot windows.</summary>
public sealed partial class PlotSceneView
{
    public static readonly StyledProperty<SessionPlot?> EditedProperty = AvaloniaProperty.Register<PlotSceneView, SessionPlot?>(nameof(Edited));
    public static readonly StyledProperty<Action?> ItemsChangedProperty = AvaloniaProperty.Register<PlotSceneView, Action?>(nameof(ItemsChanged));
    /// <summary>The plot whose items are edited; null when they are not.</summary>
    public SessionPlot? Edited { get => GetValue(EditedProperty); set => SetValue(EditedProperty, value); }
    /// <summary>Called after every change.</summary>
    public Action? ItemsChanged { get => GetValue(ItemsChangedProperty); set => SetValue(ItemsChangedProperty, value); }

    private readonly List<PlotItem> _selected = new();
    private int _least;
    private Point? _from;
    private Point _now;
    private bool _sizes, _selects;
    /// <summary>The places while items are dragged; the plot itself changes when the button is let go.</summary>
    private Dictionary<PlotItem, DiagramRect>? _moved;

    private PlotData Shown => Edited!.Data;
    private Point ToScene(Point at) { double scale = Scale(Bounds.Width); return new(at.X / scale, at.Y / scale); }

    private void BeginEditing()
    {
        _selected.Clear();
        (_from, _moved) = (null, null);
        Focusable = Edited != null;
        _least = Edited?.Changes ?? 0;
        InvalidateVisual();
    }

    private Rect Seen(PlotItem item)
    {
        DiagramRect r = _moved != null && _moved.TryGetValue(item, out var now) ? now : SessionPlot.PlaceOf(Shown, item);
        return new Rect(new Point(r.Left + _scene!.Shift.X, r.Top + _scene.Shift.Y), new Point(r.Right + _scene.Shift.X, r.Bottom + _scene.Shift.Y)).Normalize();
    }

    private IEnumerable<PlotItem> All => Enumerable.Range(0, Shown.Texts.Count).Where(i => Shown.Texts[i].Within == null).Select(i => new PlotItem(true, i)).Concat(Enumerable.Range(0, Shown.Shapes.Count).Select(i => new PlotItem(false, i)));

    /// <summary>The end of a line, or the lower right corner.</summary>
    private Rect Handle(PlotItem item)
    {
        DiagramRect r = _moved != null && _moved.TryGetValue(item, out var now) ? now : SessionPlot.PlaceOf(Shown, item);
        return new Rect(r.Right + _scene!.Shift.X - 4, r.Bottom + _scene.Shift.Y - 4, 8, 8);
    }

    private void DrawSelection(DrawingContext context)
    {
        if (Edited == null || _scene == null) return;
        var red = SceneDrawing.BrushOf("#DC2626");
        foreach (PlotItem item in _selected)
        {
            context.DrawRectangle(null, new Pen(red, 1, DashStyle.Dash), Seen(item).Inflate(3));
            if (_selected.Count == 1 && !item.IsText) context.DrawRectangle(red, null, Handle(item));
        }
        if (_selects && _from is { } from) context.DrawRectangle(SceneDrawing.BrushOf("#202563EB"), new Pen(SceneDrawing.BrushOf("#2563EB")), new Rect(from, _now).Normalize());
    }

    private void Do(Action<SessionPlot> change, IEnumerable<PlotItem>? select = null)
    {
        if (Edited is not { } plot) return;
        change(plot);
        if (select != null) { var chosen = select.ToList(); _selected.Clear(); _selected.AddRange(chosen); }
        _moved = null;
        Refresh();
        ItemsChanged?.Invoke();
    }

    /// <summary>Draws the plot again, which may be another one after a change was taken back.</summary>
    private void Refresh()
    {
        if (!ReferenceEquals(Plot, Shown)) SetCurrentValue(PlotProperty, Shown); else Rebuild();
        var all = All.ToHashSet();
        _selected.RemoveAll(i => !all.Contains(i));
        InvalidateMeasure();
    }

    // ------------------------------------------------------------------ the mouse and the keys

    private void PressedWhileEditing(PointerPressedEventArgs e)
    {
        Focus();
        Point at = ToScene(e.GetPosition(this));
        bool more = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0, menu = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        (_from, _now, _sizes, _selects) = (null, at, false, false);
        e.Handled = true;
        if (!menu && _selected.Count == 1 && !_selected[0].IsText && Handle(_selected[0]).Inflate(2).Contains(at)) _sizes = true;
        else
        {
            // The smallest item under the pointer, so that what stands on a large box can be reached.
            var hits = All.Where(i => Touches(i, at)).OrderBy(i => Seen(i).Width * Seen(i).Height).ToList();
            if (hits.Count == 0) { if (!more) _selected.Clear(); _selects = !menu; }
            else if (more && !menu) { if (!_selected.Remove(hits[0])) _selected.Add(hits[0]); }
            else if (!_selected.Contains(hits[0])) { _selected.Clear(); _selected.Add(hits[0]); }
            if (hits.Count > 0 && !menu && e.ClickCount == 2) { InvalidateVisual(); Properties(); return; }
        }
        InvalidateVisual();
        if (menu) { OpenMenu(); return; }
        _from = at;
        e.Pointer.Capture(this);
    }

    /// <summary>A line is touched near itself, other items anywhere inside.</summary>
    private bool Touches(PlotItem item, Point at)
    {
        if (!Seen(item).Inflate(4).Contains(at)) return false;
        if (item.IsText || Shown.Shapes[item.Number].Kind is not (PlotShapeKind.Line or PlotShapeKind.Arrow)) return true;
        DiagramRect r = SessionPlot.PlaceOf(Shown, item);
        double x = at.X - r.Left - _scene!.Shift.X, y = at.Y - r.Top - _scene.Shift.Y, length = Math.Sqrt(r.Width * r.Width + r.Height * r.Height);
        return length < 6 || Math.Abs(x * r.Height - y * r.Width) / length < 6;
    }

    private void MovedWhileEditing(PointerEventArgs e)
    {
        if (_from is not { } from) return;
        _now = ToScene(e.GetPosition(this));
        double dx = _now.X - from.X, dy = _now.Y - from.Y;
        if (!_selects && (_moved != null || Math.Abs(dx) + Math.Abs(dy) >= 3))
            _moved = _selected.ToDictionary(i => i, i => SessionPlot.PlaceOf(Shown, i) is var r && _sizes ? Pulled(r, dx, dy, e.KeyModifiers.HasFlag(KeyModifiers.Shift)) : r with { Left = r.Left + dx, Top = r.Top + dy });
        InvalidateVisual();
    }

    /// <summary>With Shift a line stays level or upright, and a box or ellipse gets sides of one length.</summary>
    private DiagramRect Pulled(DiagramRect r, double dx, double dy, bool even)
    {
        r = r with { Width = r.Width + dx, Height = r.Height + dy };
        if (!even) return r;
        if (Shown.Shapes[_selected[0].Number].Kind is PlotShapeKind.Line or PlotShapeKind.Arrow) return Math.Abs(r.Width) > Math.Abs(r.Height) ? r with { Height = 0 } : r with { Width = 0 };
        double side = Math.Max(Math.Abs(r.Width), Math.Abs(r.Height));
        return r with { Width = r.Width < 0 ? -side : side, Height = r.Height < 0 ? -side : side };
    }

    private void ReleasedWhileEditing()
    {
        if (_selects && _from is { } from)
        {
            var box = new Rect(from, _now).Normalize();
            if (box.Width + box.Height > 4) _selected.AddRange(All.Where(i => box.Contains(Seen(i)) && !_selected.Contains(i)));
        }
        (_from, _selects) = (null, false);
        if (_moved is { } moved) Do(p => p.Place(moved));
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Edited == null || _scene == null) return;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when control: Command(shift ? "Redo" : "Undo"); return;
            case Key.Y when control: Command("Redo"); return;
            case Key.A when control: _selected.Clear(); _selected.AddRange(All); InvalidateVisual(); return;
            case Key.Escape when _selected.Count > 0: _selected.Clear(); InvalidateVisual(); return;
            case Key.Tab when !control && All.Any():
                // To the next item, and on to the next control after the last one.
                var all = All.ToList();
                int next = _selected.Count == 0 ? (shift ? all.Count - 1 : 0) : all.IndexOf(_selected[^1]) + (shift ? -1 : 1);
                _selected.Clear();
                if (next < 0 || next >= all.Count) e.Handled = false; else _selected.Add(all[next]);
                InvalidateVisual();
                return;
        }
        if (_selected.Count == 0) { e.Handled = false; return; }
        var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if (control && dy != 0) Command((dy < 0, shift) switch { (true, true) => "ToFront", (true, false) => "Forward", (false, true) => "ToBack", _ => "Backward" });
        else if (dx != 0 || dy != 0)
            Do(p => p.Place(_selected.ToDictionary(i => i, i => SessionPlot.PlaceOf(Shown, i) is var r && shift && !i.IsText ? r with { Width = r.Width + dx, Height = r.Height + dy } : r with { Left = r.Left + dx, Top = r.Top + dy })));
        else if (e.Key == Key.Delete) Command("Delete");
        else if (e.Key == Key.D && control) Command("Duplicate");
        else if (e.Key == Key.Enter) Properties();
        else if (e.Key == Key.Apps || e.Key == Key.F10 && shift) OpenMenu();
        else e.Handled = false;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>A command of the tool bar or the menu.</summary>
    public void Command(string command)
    {
        if (Edited is not { Data.Frame: { } frame } plot) return;
        int x = (frame.Left + frame.Right) / 2, y = (frame.Top + frame.Bottom) / 2;
        // New items do not cover each other.
        while (All.Any(i => SessionPlot.PlaceOf(Shown, i) is var r && Math.Abs(r.Left - x) < 4 && Math.Abs(r.Top - y) < 4)) (x, y) = (x + 14, y + 14);
        var chosen = _selected.ToArray();
        switch (command)
        {
            case "Text": New(p => p.Add("Text", x, y)); Properties(); break;
            case "Line": New(p => p.Add(new PlotShape(PlotShapeKind.Line, x, y, x + 100, y))); break;
            case "Arrow": New(p => p.Add(new PlotShape(PlotShapeKind.Arrow, x, y, x + 80, y - 40))); break;
            case "Box": New(p => p.Add(new PlotShape(PlotShapeKind.Box, x, y, x + 100, y + 60))); break;
            case "Ellipse": New(p => p.Add(new PlotShape(PlotShapeKind.Ellipse, x, y, x + 80, y + 60))); break;
            case "Undo": if (plot.Undo(_least)) Do(_ => { }); break;
            case "Redo": if (plot.Redo()) Do(_ => { }); break;
            case var _ when chosen.Length == 0: break;
            case "Delete": Do(p => p.Remove(chosen), Array.Empty<PlotItem>()); break;
            case "Duplicate": Several(p => p.Repeat(chosen)); break;
            case "ToFront" or "Forward" or "Backward" or "ToBack": Several(p => p.Arrange(chosen, Enum.Parse<DiagramOrder>(command))); break;
            case "Properties": Properties(); break;
        }

        void New(Func<SessionPlot, PlotItem> add) => Several(p => new[] { add(p) });
        void Several(Func<SessionPlot, IReadOnlyList<PlotItem>> make)
        {
            IReadOnlyList<PlotItem> made = Array.Empty<PlotItem>();
            Do(p => made = make(p));
            _selected.Clear();
            _selected.AddRange(made);
            Focus();
            InvalidateVisual();
        }
    }

    private void OpenMenu()
    {
        MenuItem Item(string header, string command, string? keys = null, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = keys != null ? KeyGesture.Parse(keys) : null };
            item.Click += (_, _) => Command(command);
            return item;
        }
        bool any = _selected.Count > 0;
        new ContextMenu
        {
            ItemsSource = new Control[]
            {
                Item("_Properties...", "Properties", "Enter", any), new Separator(), Item("D_uplicate", "Duplicate", "Ctrl+D", any), Item("_Delete", "Delete", "Delete", any), new Separator(),
                Item("Move F_orward", "Forward", "Ctrl+Up", any), Item("Move to _Front", "ToFront", "Ctrl+Shift+Up", any), Item("Move Back_ward", "Backward", "Ctrl+Down", any), Item("Move to _Back", "ToBack", "Ctrl+Shift+Down", any),
                new Separator(), Item("U_ndo", "Undo", "Ctrl+Z", Edited!.Changes > _least), Item("_Redo", "Redo", "Ctrl+Y", Edited.CanRedo)
            }
        }.Open(this);
    }

    private static readonly string[] LineTypes = { "Thin", "Thick", "Dotted", "Dashed", "Thick dotted", "Thick dashed", "Dash-dot", "Thick dash-dot" }, EdgeTypes = { "Thin", "Thick", "Dotted", "None" };

    /// <summary>Asks what the chosen items look like. What is not changed for the first one stays as it is for the others.</summary>
    private async void Properties()
    {
        if (Edited is not { } plot || _selected.Count == 0 || TopLevel.GetTopLevel(this) is not Window owner) return;
        PlotItem first = _selected.Find(i => i.IsText) is { IsText: true } text ? text : _selected[0];
        var chosen = _selected.Where(i => i.IsText == first.IsText).ToArray();
        static ComboBox Colours(string now, bool none = false)
        {
            var names = SessionPlot.Colors.Select((name, i) => new ColorChoice(name, SessionPlot.ColorOf(i))).ToList();
            if (none) names.Insert(0, new ColorChoice("None", ""));
            int at = names.FindIndex(c => c.Color.Equals(now, StringComparison.OrdinalIgnoreCase));
            if (at < 0) { names.Add(new ColorChoice(now, now)); at = names.Count - 1; }
            return new ComboBox { ItemsSource = names, SelectedIndex = at, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        }
        static string Of(ComboBox box) => ((ColorChoice)box.SelectedItem!).Color;
        static ComboBox List(string[] names, int at) => new() { ItemsSource = names, SelectedIndex = Math.Clamp(at, 0, names.Length - 1), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        static int Whole(TextBox box, string what, int least, int most) => int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= least && n <= most ? n : throw new FormatException($"{what} is a whole number from {least} to {most}.");
        Window dialog;
        if (first.IsText)
        {
            PlotText was = Shown.Texts[first.Number];
            var words = new TextBox { Text = was.Text }; var size = new TextBox { Text = was.Size.ToString(CultureInfo.InvariantCulture) }; var angle = new TextBox { Text = was.Angle.ToString(CultureInfo.InvariantCulture) };
            var color = Colours(was.Color); var opaque = new CheckBox { Content = "Hide what is behind it", IsChecked = was.IsOpaque };
            dialog = SmallDialog.Build("Plot text", 400, new (string, Control)[] { ("Text", words), ("Size", size), ("Color", color), ("Angle in degrees", angle), ("", opaque) }, () =>
            {
                if (string.IsNullOrWhiteSpace(words.Text)) throw new FormatException("The text is empty. Delete removes it.");
                int points = Whole(size, "The size", 6, 96), turn = Whole(angle, "The angle", 0, 255);
                Do(p =>
                {
                    var changed = new Dictionary<PlotItem, PlotText>();
                    foreach (PlotItem item in chosen)
                    {
                        PlotText t = p.Data.Texts[item.Number];
                        var now = t with { Text = item == first ? words.Text : t.Text, Size = points != was.Size || item == first ? points : t.Size, Color = Of(color) != was.Color || item == first ? Of(color) : t.Color, Angle = turn != was.Angle || item == first ? turn : t.Angle, IsOpaque = opaque.IsChecked != was.IsOpaque || item == first ? opaque.IsChecked == true : t.IsOpaque };
                        if (now != t) changed[item] = now;
                    }
                    if (changed.Count > 0) p.Set(changed);
                });
            });
        }
        else
        {
            PlotShape was = Shown.Shapes[first.Number];
            if (was.Kind == PlotShapeKind.Picture) return;
            bool line = was.Kind is PlotShapeKind.Line or PlotShapeKind.Arrow;
            var type = List(line ? LineTypes : EdgeTypes, was.LineType - 1); var color = Colours(was.Color); var fill = Colours(was.Fill ?? "", true); var arrow = new CheckBox { Content = "Arrow at the end", IsChecked = was.Kind == PlotShapeKind.Arrow }; var clear = new CheckBox { Content = "Transparent", IsChecked = was.SeesThrough };
            ToolTip.SetTip(clear, "What lies under the area stays to be seen");
            dialog = SmallDialog.Build(was.Kind.ToString(), 360, new (string, Control)[] { ("Line", type), ("Color", color), line ? ("", arrow) : ("Fill", fill) }.Concat(line ? Array.Empty<(string, Control)>() : new (string, Control)[] { ("", clear) }), () => Do(p =>
            {
                var changed = new Dictionary<PlotItem, PlotShape>();
                foreach (PlotItem item in chosen)
                {
                    PlotShape s = p.Data.Shapes[item.Number];
                    bool isLine = s.Kind is PlotShapeKind.Line or PlotShapeKind.Arrow;
                    if (s.Kind == PlotShapeKind.Picture || isLine != line) continue;
                    var now = s with { Color = Of(color) != was.Color ? Of(color) : s.Color, LineType = type.SelectedIndex != Math.Max(0, was.LineType - 1) ? type.SelectedIndex + 1 : s.LineType };
                    if (line && arrow.IsChecked != (was.Kind == PlotShapeKind.Arrow)) now = now with { Kind = arrow.IsChecked == true ? PlotShapeKind.Arrow : PlotShapeKind.Line };
                    if (!line && Of(fill) != (was.Fill ?? "")) now = now with { Fill = Of(fill).Length > 0 ? Of(fill) : null };
                    if (!line && clear.IsChecked != was.SeesThrough) now = now with { SeesThrough = clear.IsChecked == true };
                    if (now != s) changed[item] = now;
                }
                if (changed.Count > 0) p.Set(changed);
            }));
        }
        await dialog.ShowDialog(owner);
        Focus();
    }

    private sealed record ColorChoice(string Name, string Color) { public override string ToString() => Name; }
}
