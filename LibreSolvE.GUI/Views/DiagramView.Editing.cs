using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.GUI.Views;

public sealed partial class DiagramView
{
    /// <summary>What is done with the mouse and the keys while the Diagram is edited.</summary>
    private sealed partial class Sheet
    {
        private enum Drags { Move, Size, Corner, Select }

        private readonly List<DiagramItem> _selected = new();
        private static IReadOnlyList<DiagramItem> _copies = Array.Empty<DiagramItem>();
        private int _pasted;

        private Drags _drags;
        private Point? _from;
        private Point _now;
        private int _corner;
        private bool _begun;
        /// <summary>Where the items were when the drag began: their own rectangle and what is seen.</summary>
        private Dictionary<DiagramItem, (DiagramRect Own, DiagramRect Seen)> _were = new();
        private double? _guideX, _guideY;

        private static Rect Frame(DiagramRect r) => new(r.Left, r.Top, Math.Max(r.Width, 6), Math.Max(r.Height, 6));
        private static Rect Handle(DiagramRect r) => new(Math.Max(r.Left + 2, r.Right - 4), Math.Max(r.Top + 2, r.Bottom - 4), 8, 8);
        private DiagramRect Seen(DiagramItem item) => _scene!.Places.FirstOrDefault(p => p.Item == item).Rect;
        /// <summary>The corners of a polygon can be pulled while it stands alone and is not turned.</summary>
        private DiagramItem? Polygon => _selected.Count == 1 && _selected[0] is { Kind: DiagramKind.Polygon } p && Diagram.AngleOf(p) == 0 ? p : null;

        private void KeepSelection() => _selected.RemoveAll(i => _scene == null || _scene.Places.All(p => p.Item != i));

        private void DrawSelection(DrawingContext context)
        {
            var red = SceneDrawing.BrushOf("#DC2626");
            foreach (DiagramItem item in _selected)
            {
                context.DrawRectangle(null, new Pen(red, 1, DashStyle.Dash), Frame(Seen(item)).Inflate(2));
                if (Polygon == null && _selected.Count == 1) context.DrawRectangle(red, null, Handle(Seen(item)));
            }
            if (Polygon is { } polygon)
                foreach (ScenePoint p in Diagram.CornersOf(polygon)) context.DrawEllipse(Brushes.White, new Pen(red, 1.5), new Point(p.X, p.Y), 4, 4);
            var blue = SceneDrawing.BrushOf("#2563EB");
            if (_guideX is { } x) context.DrawLine(new Pen(blue), new Point(x, 0), new Point(x, Height));
            if (_guideY is { } y) context.DrawLine(new Pen(blue), new Point(0, y), new Point(Width, y));
            if (_drags == Drags.Select && _from is { } from) context.DrawRectangle(SceneDrawing.BrushOf("#202563EB"), new Pen(blue), new Rect(from, _now).Normalize());
        }

        // ------------------------------------------------------------------ the mouse

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!_view.IsEditing || _scene == null) return;
            Focus();
            Point at = e.GetPosition(this);
            bool more = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0, menu = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
            (_from, _now, _begun, _drags) = (null, at, false, Drags.Move);
            e.Handled = true;
            if (!menu && Polygon is { } polygon && Diagram.CornersOf(polygon).ToList().FindIndex(p => Math.Abs(p.X - at.X) + Math.Abs(p.Y - at.Y) < 9) is >= 0 and var corner) (_drags, _corner) = (Drags.Corner, corner);
            else if (!menu && _selected.Count == 1 && Polygon == null && Handle(Seen(_selected[0])).Inflate(2).Contains(at)) _drags = Drags.Size;
            else
            {
                // The smallest item under the pointer, so that what stands on a large box can be reached.
                var hit = _scene.Places.Where(p => Frame(p.Rect).Inflate(3).Contains(at)).OrderBy(p => Frame(p.Rect).Width * Frame(p.Rect).Height).FirstOrDefault().Item;
                if (hit == null)
                {
                    if (!more) _selected.Clear();
                    _drags = Drags.Select;
                }
                else if (more && !menu) { if (!_selected.Remove(hit)) _selected.Add(hit); }
                else if (!_selected.Contains(hit)) { _selected.Clear(); _selected.Add(hit); }
                if (!menu && hit != null && e.ClickCount == 2) { _view.User?.Edit(hit); return; }
            }
            _paper.InvalidateVisual();
            if (menu) { OpenMenu(at); return; }
            _from = at;
            _were = _selected.ToDictionary(i => i, i => (i.Rect, Seen(i)));
            e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_from is not { } from || _view.User is not { } user) return;
            _now = e.GetPosition(this);
            double dx = _now.X - from.X, dy = _now.Y - from.Y;
            if (_drags == Drags.Select) { _paper.InvalidateVisual(); return; }
            if (!_begun && Math.Abs(dx) + Math.Abs(dy) < 3 || _were.Count == 0) return;
            bool first = !_begun;
            _begun = true;
            (_guideX, _guideY) = (null, null);
            if (_drags == Drags.Move && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) (dx, dy) = Snapped(dx, dy);
            user.Arrange(diagram =>
            {
                if (_drags == Drags.Corner) diagram.MoveCorner(_selected[0], _corner, _now.X, _now.Y);
                else foreach (var (item, (own, seen)) in _were) diagram.Move(item, Changed(item, own, seen, dx, dy, _drags == Drags.Size));
                return null;
            }, first);
        }

        /// <summary>Items stop where they are in line with another one; a line shows with which.</summary>
        private (double, double) Snapped(double dx, double dy)
        {
            const double near = 4;
            double left = _were.Values.Min(w => w.Seen.Left), right = _were.Values.Max(w => w.Seen.Right), top = _were.Values.Min(w => w.Seen.Top), bottom = _were.Values.Max(w => w.Seen.Bottom);
            var others = _scene!.Places.Where(p => !_were.ContainsKey(p.Item)).Select(p => p.Rect).ToList();
            static (double Shift, double? Guide) Best(IEnumerable<double> mine, IEnumerable<double> theirs, double shift)
            {
                var pairs = from m in mine from t in theirs let gap = t - m - shift where Math.Abs(gap) <= near orderby Math.Abs(gap) select (shift + gap, (double?)t);
                return pairs.FirstOrDefault((shift, null));
            }
            (dx, _guideX) = Best(new[] { left, (left + right) / 2, right }, others.SelectMany(r => new[] { r.Left, r.Left + r.Width / 2, r.Right }), dx);
            (dy, _guideY) = Best(new[] { top, (top + bottom) / 2, bottom }, others.SelectMany(r => new[] { r.Top, r.Top + r.Height / 2, r.Bottom }), dy);
            return (dx, dy);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_from is { } from && _drags == Drags.Select && _scene != null)
            {
                var box = new Rect(from, e.GetPosition(this)).Normalize();
                if (box.Width + box.Height > 4) _selected.AddRange(_scene.Places.Where(p => box.Contains(new Rect(p.Rect.Left, p.Rect.Top, p.Rect.Width, p.Rect.Height)) && !_selected.Contains(p.Item)).Select(p => p.Item));
            }
            (_from, _guideX, _guideY) = (null, null, null);
            e.Pointer.Capture(null);
            _paper.InvalidateVisual();
        }

        /// <summary>The new place in terms of the item itself: a line has ends, and what a variable places stays where it says.</summary>
        private static DiagramRect Changed(DiagramItem item, DiagramRect own, DiagramRect shown, double dx, double dy, bool sizes)
        {
            if (item.Kind == DiagramKind.Line)
                return sizes ? own with { Width = Math.Round(Math.Sign(own.Width == 0 ? 1 : own.Width) * Math.Max(0, shown.Width + dx)), Height = Math.Round(Math.Sign(own.Height == 0 ? 1 : own.Height) * Math.Max(0, shown.Height + dy)) }
                    : own with { Left = Math.Round(shown.Left + dx + (own.Width < 0 ? -own.Width : 0)), Top = Math.Round(shown.Top + dy + (own.Height < 0 ? -own.Height : 0)) };
            return sizes ? own with { Width = Math.Max(4, Math.Round(shown.Width + dx)), Height = Math.Max(4, Math.Round(shown.Height + dy)) } : own with { Left = Math.Round(shown.Left + dx), Top = Math.Round(shown.Top + dy) };
        }

        // ------------------------------------------------------------------ commands

        /// <summary>Does something with the Diagram that can be taken back, and selects what comes out of it.</summary>
        private void Do(Func<Diagram, IReadOnlyList<DiagramItem>?> change)
        {
            if (_view.User?.Arrange(change, true) is not { } made) { _paper.InvalidateVisual(); return; }
            _selected.Clear();
            _selected.AddRange(made);
            KeepSelection();
            _paper.InvalidateVisual();
        }

        private void DoEach(Action<Diagram, DiagramItem> change) => Do(d => { foreach (DiagramItem item in _selected.ToArray()) change(d, item); return null; });

        private void Copy() { if (_selected.Count > 0) (_copies, _pasted) = (Diagram.Copy(_selected), 0); }
        private void Delete() => DoEach((d, i) => d.Remove(i));
        private void Paste()
        {
            if (_copies.Count == 0) return;
            _pasted++;
            Do(d => d.Paste(_copies, _view.Window, 16 * _pasted, 16 * _pasted));
        }

        private void Repeat() => Do(d => d.Paste(Diagram.Copy(_selected), _view.Window));
        private void SelectAll() { _selected.Clear(); _selected.AddRange(_scene!.Places.Select(p => p.Item).Distinct()); _paper.InvalidateVisual(); }
        private void Group() => Do(d => new[] { d.Group(_selected) });
        private void Ungroup() => Do(d => _selected.Where(Diagram.IsGroup).ToArray().SelectMany(d.Ungroup).ToArray());

        private void OpenMenu(Point at)
        {
            static MenuItem Item(string header, Action run, string? keys = null, bool enabled = true)
            {
                var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = keys != null ? KeyGesture.Parse(keys) : null };
                item.Click += (_, _) => run();
                return item;
            }
            bool any = _selected.Count > 0, turns = any && _selected.All(Diagram.CanTurn);
            MenuItem Align(string header, DiagramSide side) => Item(header, () => Do(d => { d.Align(_selected, side, Seen); return null; }));
            var items = new List<Control>
            {
                Item("_Properties...", () => _view.User?.Edit(_selected[0]), "Enter", _selected.Count == 1), new Separator(),
                Item("Cu_t", () => { Copy(); Delete(); }, "Ctrl+X", any), Item("_Copy", Copy, "Ctrl+C", any), Item("P_aste", Paste, "Ctrl+V", _copies.Count > 0), Item("D_uplicate", Repeat, null, any), Item("_Delete", Delete, "Delete", any), new Separator(),
                Item("Move to _Front", () => Do(d => { d.Arrange(_selected, DiagramOrder.ToFront); return null; }), "Ctrl+Shift+Up", any), Item("Move F_orward", () => Do(d => { d.Arrange(_selected, DiagramOrder.Forward); return null; }), "Ctrl+Up", any),
                Item("Move Back_ward", () => Do(d => { d.Arrange(_selected, DiagramOrder.Backward); return null; }), "Ctrl+Down", any), Item("Move to _Back", () => Do(d => { d.Arrange(_selected, DiagramOrder.ToBack); return null; }), "Ctrl+Shift+Down", any), new Separator(),
                Item("_Group", Group, null, _selected.Count > 1), Item("U_ngroup", Ungroup, null, _selected.Any(Diagram.IsGroup)),
                new MenuItem { Header = "A_lign", IsEnabled = _selected.Count > 1, ItemsSource = new Control[] { Align("_Left", DiagramSide.Left), Align("_Center", DiagramSide.Center), Align("_Right", DiagramSide.Right), new Separator(), Align("_Top", DiagramSide.Top), Align("_Middle", DiagramSide.Middle), Align("_Bottom", DiagramSide.Bottom) } },
                new Separator(),
                Item("Flip _Horizontal", () => DoEach((d, i) => d.Flip(i, true)), null, turns), Item("Flip _Vertical", () => DoEach((d, i) => d.Flip(i, false)), null, turns),
                Item("_Rotate 90° left", () => DoEach((d, i) => d.Turn(i, 90)), null, turns), Item("Rotate 90° r_ight", () => DoEach((d, i) => d.Turn(i, -90)), null, turns)
            };
            if (Polygon is { } polygon)
                items.AddRange(new Control[] { new Separator(), Item("Add Point", () => Do(d => { d.AddCorner(polygon, at.X, at.Y); return null; })), Item("Delete Point", () => Do(d => { d.RemoveCorner(polygon, at.X, at.Y); return null; })) });
            items.AddRange(new Control[] { new Separator(), Item("Undo", () => _view.User?.TakeBack(false), "Ctrl+Z"), Item("Redo", () => _view.User?.TakeBack(true), "Ctrl+Y"), Item("Select All", SelectAll, "Ctrl+A") });
            new ContextMenu { ItemsSource = items }.Open(this);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!_view.IsEditing || _scene == null) return;
            bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Z when control: _view.User?.TakeBack(shift); return;
                case Key.Y when control: _view.User?.TakeBack(true); return;
                case Key.A when control: SelectAll(); return;
                case Key.V when control: Paste(); return;
                case Key.Tab when !control && _scene.Places.Count > 0:
                    // To the next item, and on to the next control after the last one.
                    var all = _scene.Places.Select(p => p.Item).ToList();
                    int next = _selected.Count == 0 ? (shift ? all.Count - 1 : 0) : all.IndexOf(_selected[^1]) + (shift ? -1 : 1);
                    _selected.Clear();
                    if (next < 0 || next >= all.Count) e.Handled = false; else _selected.Add(all[next]);
                    _paper.InvalidateVisual();
                    return;
                case Key.Escape when _selected.Count > 0: _selected.Clear(); _paper.InvalidateVisual(); return;
            }
            if (_selected.Count == 0) { e.Handled = false; return; }
            var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
            if (control && dy != 0) Do(d => { d.Arrange(_selected, (dy < 0, shift) switch { (true, true) => DiagramOrder.ToFront, (true, false) => DiagramOrder.Forward, (false, true) => DiagramOrder.ToBack, _ => DiagramOrder.Backward }); return null; });
            else if (dx != 0 || dy != 0) DoEach((d, i) => d.Move(i, Changed(i, i.Rect, Seen(i), dx, dy, shift)));
            else if (e.Key == Key.C && control) Copy();
            else if (e.Key == Key.X && control) { Copy(); Delete(); }
            else if (e.Key == Key.Delete) Delete();
            else if (e.Key == Key.Enter && _selected.Count == 1) _view.User?.Edit(_selected[0]);
            else if (e.Key == Key.Apps || e.Key == Key.F10 && shift) OpenMenu(new Point(Seen(_selected[0]).Left, Seen(_selected[0]).Top));
            else e.Handled = false;
        }
    }
}
