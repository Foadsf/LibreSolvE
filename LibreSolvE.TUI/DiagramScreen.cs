using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>The Diagram windows on the whole screen: the drawing in Braille dots, with fields, lists and buttons that work.</summary>
internal sealed partial class WorkbenchWindow
{
    private int _savedDiagram;
    /// <summary>The Diagram that is on the screen and what it does with keys.</summary>
    private (Toplevel Screen, Func<Key, bool> Keys)? _screen;

    private void MarkSaved()
    {
        (_saved, _savedDiagram, _tablesChanged, _variablesChanged) = (Source, _doc.Diagram?.Version ?? 0, false, false);
        DropAutosave();
    }

    private void ShowDiagram(int window)
    {
        bool editing = false;
        if (_doc.Diagram == null)
        {
            if (MessageBox.Query("Diagram", "This model has no Diagram window.\nStart one?", "Start", "Cancel") != 0) return;
            _doc.EquationsText = Source;
            _doc.StartDiagram();
            editing = true;
        }
        var diagram = _doc.Diagram!;
        DiagramItem? selected = null;
        IReadOnlyList<DiagramItem> copies = Array.Empty<DiagramItem>();
        diagram.IsShown = true; // EES reads the controls only while the window is open

        var screen = new Window("") { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(), ColorScheme = StudioBase };
        var scroll = new ScrollView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(1), ColorScheme = EditorScheme, ShowHorizontalScrollIndicator = false, ShowVerticalScrollIndicator = true };
        var foot = new Label("") { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), AutoSize = false };
        screen.Add(scroll, foot);
        IReadOnlyList<DiagramValues> frames = Array.Empty<DiagramValues>();
        object? timer = null;
        bool filling = false;

        void StopAnimation()
        {
            if (timer != null) Application.MainLoop.RemoveTimeout(timer);
            timer = null;
        }

        DiagramScene Scene(DiagramValues? frame)
        {
            var values = frame ?? DiagramValues.Of(_doc, _lastResult is { Succeeded: true } solved ? solved.Store : null);
            var plots = _session?.Plots.Select(p => p.Data).ToList() ?? _doc.CurrentPlots(_lastResult, null);
            return DiagramScene.Build(diagram, window, values, n => n >= 1 && n <= plots.Count ? plots[n - 1] : null, showHidden: editing);
        }

        Label? drawing = null;
        (int Columns, int Rows) size = default;

        string Picture(DiagramScene scene) => BraillePlotter.Render(scene.Items, scene.Width, scene.Height, size.Columns, size.Rows).Replace("\r", "");

        void Draw()
        {
            filling = true;
            int focus = scroll.Subviews[0].Subviews.IndexOf(scroll.Subviews[0].MostFocused);
            Point at = scroll.ContentOffset;
            var scene = Scene(null);
            size = BraillePlotter.SizeOf(scene.Width, scene.Height);
            // A drawing that is a little too wide is squeezed; a much wider one can be scrolled.
            int room = Application.Driver.Cols - 3;
            if (size.Columns > room) size = (Math.Max(room, size.Columns * 3 / 4), size.Rows);
            size = (Math.Clamp(size.Columns, 20, 240), Math.Clamp(size.Rows, 8, 120));
            screen.Title = $" {diagram.Windows[window].Name}{(_currentFile != null ? ": " + Path.GetFileName(_currentFile) : "")} ";
            scroll.RemoveAll();
            scroll.ContentSize = new Size(size.Columns, size.Rows);
            scroll.Add(drawing = new Label(Picture(scene)) { X = 0, Y = 0, Width = size.Columns, Height = size.Rows, AutoSize = false, CanFocus = false });
            double toX = size.Columns / scene.Width, toY = size.Rows / scene.Height;
            foreach (var c in scene.Controls.OrderBy(c => Math.Round(c.Rect.Top / 12)).ThenBy(c => c.Rect.Left))
                if (!editing) Place(c, toX, toY);
                else
                {
                    string shown = c.Kind switch { ControlKind.CheckBox => "[ ] " + c.Text, ControlKind.List => c.Item!.Choices[c.Item.Choice] + " ▾", ControlKind.RadioGroup => c.Text + " (•) " + string.Join(" ( ) ", c.Item!.Choices), ControlKind.Entry or ControlKind.Slider => c.Text.PadRight(6), _ => "[ " + PlotMarkup.Plain(c.Text) + " ]" };
                    scroll.Add(new Label(shown) { X = (int)Math.Round(c.Rect.Left * toX), Y = Row(c, toY), CanFocus = false, ColorScheme = BannerScheme });
                }
            if (editing)
            {
                drawing.MouseClick += e => { Select(ItemAt((e.MouseEvent.X + 0.5) / toX, (e.MouseEvent.Y + 0.5) / toY)); e.Handled = true; };
                Mark(toX, toY);
            }
            scroll.ContentOffset = at;
            var controls = scroll.Subviews[0].Subviews;
            if (focus > 0 && focus < controls.Count) controls[focus].SetFocus(); else controls.FirstOrDefault(v => v.CanFocus)?.SetFocus();
            foot.Text = editing ? $" EDIT {(selected == null ? "" : Describe(selected) + "  ")}Tab next  Arrows move  Shift+Arrows size  Enter change  Ins add  Del remove  F5 commands  Ctrl+Z undo  F4 done"
                : $" Tab next  F2 Solve  F3 Animate  F4 Edit  {(diagram.Windows.Count > 1 ? "Ctrl+W windows  " : "")}Esc close";
            filling = false;
            screen.SetNeedsDisplay();
        }

        List<DiagramItem> Items() => diagram.Items.Where(i => i.Window == window).OrderBy(i => Math.Round(i.Rect.Top / 12)).ThenBy(i => i.Rect.Left).ToList();

        // The smallest item there, so that one on top of a box or picture can be reached.
        DiagramItem? ItemAt(double x, double y) => Items().Where(i => x >= i.Rect.Left - 4 && x <= i.Rect.Left + i.Rect.Width + 4 && y >= i.Rect.Top - 8 && y <= i.Rect.Top + i.Rect.Height + 8).MinBy(i => i.Rect.Width * i.Rect.Height);

        void Select(DiagramItem? item)
        {
            selected = item;
            Application.MainLoop.Invoke(Draw);
        }

        // The corners of the selected item.
        void Mark(double toX, double toY)
        {
            if (selected == null) return;
            var r = selected.Rect;
            int x = Math.Max(0, (int)(r.Left * toX) - 1), y = Math.Max(0, (int)(r.Top * toY)), x2 = Math.Max(x + 1, (int)Math.Ceiling((r.Left + r.Width) * toX)), y2 = Math.Max(y + 1, (int)Math.Ceiling((r.Top + r.Height) * toY));
            bool sized = r.Width >= 4 && r.Height >= 4; // others are as large as their text
            foreach (var (text, at, line) in !sized ? new[] { ("►", Math.Max(0, (int)Math.Round(r.Left * toX) - 1), (int)(r.Top * toY + 0.5)) } : new[] { ("┌", x, y), ("┐", x2, y), ("└", x, y2), ("┘", x2, y2) }) scroll.Add(new Label(text) { X = at, Y = line, CanFocus = false, ColorScheme = BannerScheme });
            int up = -scroll.ContentOffset.Y, left = -scroll.ContentOffset.X, high = scroll.Bounds.Height - 2, wide = scroll.Bounds.Width - 2;
            if (y < up || y2 > up + high) up = Math.Max(0, y - high / 3);
            if (x < left || x2 > left + wide) left = Math.Max(0, x - 2);
            scroll.ContentOffset = new Point(-left, -up);
        }

        bool EditKey(Key key)
        {
            var items = Items();
            int now = selected == null ? -1 : items.IndexOf(selected);
            var scene = Scene(null);
            // One place of the terminal at a time.
            double dx = scene.Width / size.Columns, dy = scene.Height / size.Rows;
            void Move(double x, double y, double w, double h)
            {
                if (selected == null) return;
                var r = selected.Rect;
                diagram.BeginChange();
                Change(() => diagram.Move(selected, new DiagramRect(Math.Max(0, r.Left + x), Math.Max(0, r.Top + y), w == 0 ? r.Width : Math.Max(4, r.Width + w), h == 0 ? r.Height : Math.Max(4, r.Height + h))));
            }
            switch (key)
            {
                case Key.Tab: if (items.Count > 0) Select(items[(now + 1) % items.Count]); break;
                case Key.BackTab or Key.BackTab | Key.ShiftMask: if (items.Count > 0) Select(items[(Math.Max(now, 0) + items.Count - 1) % items.Count]); break;
                case Key.CursorLeft: Move(-dx, 0, 0, 0); break;
                case Key.CursorRight: Move(dx, 0, 0, 0); break;
                case Key.CursorUp: Move(0, -dy, 0, 0); break;
                case Key.CursorDown: Move(0, dy, 0, 0); break;
                case Key.CursorLeft | Key.ShiftMask: Move(0, 0, -dx, 0); break;
                case Key.CursorRight | Key.ShiftMask: Move(0, 0, dx, 0); break;
                case Key.CursorUp | Key.ShiftMask: Move(0, 0, 0, -dy); break;
                case Key.CursorDown | Key.ShiftMask: Move(0, 0, 0, dy); break;
                case Key.Enter: if (selected != null) { diagram.BeginChange(); EditDiagramItem(diagram, selected); Draw(); } break;
                case Key.InsertChar: Insert(); break;
                case Key.F5: Commands(); break;
                case Key.CtrlMask | Key.Z: if (!diagram.Undo()) foot.Text = " Nothing to take back."; else { selected = null; Draw(); } break;
                case Key.CtrlMask | Key.Y: if (!diagram.Redo()) foot.Text = " Nothing to do again."; else { selected = null; Draw(); } break;
                case Key.DeleteChar:
                    if (selected == null || MessageBox.Query("Diagram", $"Remove {Describe(selected)}?", "Remove", "Cancel") != 0) break;
                    diagram.BeginChange();
                    diagram.Remove(selected);
                    Select(null);
                    break;
                case Key.F4 or Key.Esc: (editing, selected) = (false, null); Draw(); break;
                case Key.F2 or Key.F3: foot.Text = " F4 ends editing first."; break;
                default: return false;
            }
            return true;
        }

        // What the menu of the right mouse button has in the window app.
        void Commands()
        {
            var item = selected;
            var can = new List<(string Name, Action Run)>();
            if (item != null)
            {
                can.Add(("Copy", () => copies = Diagram.Copy(new[] { item })));
                can.Add(("Duplicate", () => selected = diagram.Paste(Diagram.Copy(new[] { item }), window).FirstOrDefault()));
            }
            if (copies.Count > 0) can.Add(("Paste", () => selected = diagram.Paste(copies, window).FirstOrDefault()));
            if (item != null)
            {
                foreach (var (name, order) in new[] { ("Move to front", DiagramOrder.ToFront), ("Move forward", DiagramOrder.Forward), ("Move backward", DiagramOrder.Backward), ("Move to back", DiagramOrder.ToBack) })
                    can.Add((name, () => diagram.Arrange(new[] { item }, order)));
                if (Diagram.CanTurn(item))
                {
                    can.Add(("Flip horizontal", () => diagram.Flip(item, true)));
                    can.Add(("Flip vertical", () => diagram.Flip(item, false)));
                    can.Add(("Rotate 90 degrees left", () => diagram.Turn(item, 90)));
                    can.Add(("Rotate 90 degrees right", () => diagram.Turn(item, -90)));
                }
                if (Diagram.IsGroup(item)) can.Add(("Ungroup", () => selected = diagram.Ungroup(item).FirstOrDefault()));
            }
            var drawn = Items().Where(Diagram.CanGroup).ToList();
            if (drawn.Count > 1) can.Add(("Group all drawings and texts", () => selected = diagram.Group(drawn)));
            if (can.Count == 0) { foot.Text = " Select an item first (Tab)."; return; }
            int chosen = PickFrom("Diagram", can.Select(c => c.Name).ToArray(), 0);
            if (chosen < 0) return;
            diagram.BeginChange();
            Change(can[chosen].Run);
        }

        void Insert()
        {
            diagram.BeginChange();
            var kinds = new[] { DiagramKind.Text, DiagramKind.Input, DiagramKind.Output, DiagramKind.Line, DiagramKind.Box, DiagramKind.Ellipse, DiagramKind.CalculateButton, DiagramKind.CheckBox, DiagramKind.RadioGroup };
            int chosen = PickFrom("Add to the Diagram", new[] { "Text", "Input variable", "Output variable", "Line", "Box", "Ellipse", "Calculate button", "Check box", "Radio buttons" }, 0);
            if (chosen < 0) return;
            // Below what is there already.
            double top = 24;
            while (diagram.Items.Any(i => i.Window == window && Math.Abs(i.Rect.Top - top) < 24 && i.Rect.Left < 200)) top += 32;
            var item = diagram.Add(kinds[chosen], window, 24, top);
            if (!EditDiagramItem(diagram, item)) { diagram.Remove(item); item = null; }
            else if (item is { Kind: DiagramKind.Input, IsText: false, Variable: { } name } && DiagramValues.Of(_doc, _lastResult?.Store).Number(name) is { } value) // it starts at the value of the variable
                diagram.Enter(item, value.ToString("G10", System.Globalization.CultureInfo.InvariantCulture));
            Select(item);
        }

        void Change(Action change)
        {
            if (filling) return;
            try { change(); }
            catch (ArgumentException wrong) { MessageBox.ErrorQuery("Diagram", Wrap(wrong.Message, 60), "OK"); }
            // The control that raised the event is replaced, so it has to be done with the event first.
            Application.MainLoop.Invoke(Draw);
        }

        // An input box stands on the row of its name and units, which goes by the line of the text.
        static int Row(DiagramControl c, double toY) => (int)((c.Kind is ControlKind.Entry or ControlKind.List or ControlKind.Slider ? c.Rect.Top + 2 + 0.62 * c.FontSize : c.Rect.Top + c.Rect.Height / 2) * toY);

        void Place(DiagramControl c, double toX, double toY)
        {
            int x = (int)Math.Round(c.Rect.Left * toX), y = Row(c, toY), wide = Math.Max(3, (int)Math.Round(c.Rect.Width * toX));
            DiagramItem? item = c.Item;
            switch (c.Kind)
            {
                case ControlKind.Entry or ControlKind.Slider:
                    var field = new TextField(c.Text) { X = x, Y = y, Width = Math.Max(wide, Math.Min(c.Text.Length + 1, 24)), ColorScheme = BannerScheme };
                    void Enter() { if (field.Text.ToString() is { } typed && typed != c.Text) Change(() => diagram.Enter(item!, typed)); }
                    field.Enter += _ => field.SelectAll();
                    field.Leave += _ => Enter();
                    field.KeyPress += e =>
                    {
                        if (e.KeyEvent.Key == Key.Enter) { Enter(); e.Handled = true; }
                        else if (c.Kind == ControlKind.Slider && e.KeyEvent.Key is Key.CursorUp or Key.CursorDown)
                        {
                            var (low, high) = diagram.LimitsOf(item!);
                            double step = (high - low) / 20, now = Math.Clamp(item!.Value + (e.KeyEvent.Key == Key.CursorUp ? step : -step), low, high);
                            Change(() => diagram.Enter(item, (item.WholeNumbers ? Math.Round(now) : now).ToString("G5", System.Globalization.CultureInfo.InvariantCulture)));
                            e.Handled = true;
                        }
                    };
                    scroll.Add(field);
                    break;
                case ControlKind.List:
                    var list = new Label(Cut(item!.Choices[item.Choice], Math.Max(wide, 6) - 2) + " ▾") { X = x, Y = y, CanFocus = true, ColorScheme = BannerScheme };
                    void Pick()
                    {
                        int chosen = PickFrom(item.Variable ?? "Choose", item.Choices, item.Choice);
                        if (chosen >= 0 && chosen != item.Choice) Change(() => diagram.Choose(item, chosen));
                    }
                    list.Clicked += Pick;
                    list.KeyPress += e => { if (e.KeyEvent.Key is Key.Enter or Key.Space or Key.CursorDown) { Pick(); e.Handled = true; } };
                    scroll.Add(list);
                    break;
                case ControlKind.CheckBox:
                    var check = new CheckBox(c.Text, item!.IsChecked) { X = x, Y = y };
                    check.Toggled += _ => Change(() => diagram.Check(item, check.Checked));
                    scroll.Add(check);
                    break;
                case ControlKind.RadioGroup:
                    int top = (int)(c.Rect.Top * toY);
                    if (c.Text.Length > 0) scroll.Add(new Label(c.Text) { X = x, Y = top++ });
                    var radio = new RadioGroup(x, top, item!.Choices.Select(t => NStack.ustring.Make(t)).ToArray(), item.Choice);
                    radio.SelectedItemChanged += e => Change(() => diagram.Choose(item, e.SelectedItem));
                    scroll.Add(radio);
                    break;
                default:
                    bool area = c.Kind == ControlKind.HotArea; // its button stands below what the area shows
                    var button = new Button(area ? "Open" : PlotMarkup.Plain(c.Text)) { X = area ? x + Math.Max(0, wide / 2 - 4) : x, Y = area ? Math.Min(size.Rows - 1, (int)Math.Ceiling((c.Rect.Top + c.Rect.Height) * toY)) : y };
                    button.Clicked += () => { if (item != null) Press(item); else Open(c.Window); };
                    scroll.Add(button);
                    break;
            }
        }

        void Open(int number)
        {
            if (number < 0 || number >= diagram.Windows.Count) return;
            (window, scroll.ContentOffset, selected) = (number, Point.Empty, null);
            Application.MainLoop.Invoke(Draw);
        }

        void Leave(Action then)
        {
            Application.RequestStop();
            Application.MainLoop.Invoke(then);
        }

        void Animate(int table)
        {
            if (_doc.ParametricTables.Count == 0) { foot.Text = " An animation shows the runs of a Parametric table, and this model has none."; return; }
            var stored = _doc.ParametricTables[Math.Clamp(table, 1, _doc.ParametricTables.Count) - 1];
            foot.Text = $" Solving {stored.Name}...";
            WithSession($"Solving {stored.Name}", session => { session.SolveTable(stored); return session.DiagramFrames(table); }, runs =>
            {
                StopAnimation();
                (frames, int k) = (runs, 0);
                timer = Application.MainLoop.AddTimeout(TimeSpan.FromMilliseconds(120), _ =>
                {
                    if (k >= frames.Count) { timer = null; Draw(); return false; }
                    drawing!.Text = Picture(Scene(frames[k++]));
                    foot.Text = $" Run {k} of {frames.Count}";
                    return true;
                });
            });
        }

        void Press(DiagramItem button)
        {
            StopAnimation();
            var request = DiagramRequest.Of(button);
            switch (request.Kind)
            {
                case DiagramRequestKind.Solve: Solve(); break;
                case DiagramRequestKind.Update or DiagramRequestKind.None: Draw(); break;
                case DiagramRequestKind.Reset: Change(diagram.ResetInputs); break;
                case DiagramRequestKind.Animate: Animate(request.Number); break;
                case DiagramRequestKind.ShowDiagram: Open(request.Number); break;
                case DiagramRequestKind.ShowPlot: Leave(() => ShowTab(_plotView)); break;
                case DiagramRequestKind.MinMax or DiagramRequestKind.MinMaxTable: Leave(() => MinMax(request.Kind == DiagramRequestKind.MinMaxTable)); break;
                case DiagramRequestKind.Uncertainty or DiagramRequestKind.UncertaintyTable: Leave(() => Uncertainty(request.Kind == DiagramRequestKind.UncertaintyTable)); break;
                case DiagramRequestKind.PlayMacro: Leave(() => PlayMacro(ModelFiles.Resolve(request.Target, Path.GetDirectoryName(Path.GetFullPath(ModelPath))!))); break;
                case DiagramRequestKind.OpenModel: Leave(() => LoadFile(ModelFiles.Resolve(request.Target, Path.GetDirectoryName(Path.GetFullPath(ModelPath))!))); break;
                case DiagramRequestKind.SaveInputs or DiagramRequestKind.LoadInputs:
                    bool save = request.Kind == DiagramRequestKind.SaveInputs;
                    Ask(save ? "Save Inputs" : "Load Inputs", new[] { ("File", Path.GetFileNameWithoutExtension(ModelPath) + ".var") }, v =>
                    {
                        string file = ModelFiles.Resolve(v[0], Path.GetDirectoryName(Path.GetFullPath(ModelPath))!);
                        try { if (save) File.WriteAllText(file, diagram.InputsText()); else diagram.TakeInputs(File.ReadAllText(file)); }
                        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException) { throw new FormatException(failure.Message); }
                    });
                    Draw();
                    break;
                case DiagramRequestKind.SolveTable or DiagramRequestKind.OpenLookup:
                    foot.Text = " Working...";
                    WithSession("Diagram", session => { session.Press(button); return session.TableResult; }, table =>
                    {
                        if (table != null && request.Kind == DiagramRequestKind.SolveTable) ShowTable(table.TableName ?? "Table", table);
                        Draw();
                    });
                    break;
                default: MessageBox.Query("Diagram", Wrap($"This button is for {request}, which a terminal cannot show.", 60), "OK"); break;
            }
        }

        void Solve()
        {
            foot.Text = " Solving...";
            WithSession("Solving", session => session.Solve(), result =>
            {
                ShowResult(result);
                Draw();
                if (!result.Succeeded) MessageBox.ErrorQuery("Not solved", Wrap(result.FailureMessage ?? "", 70), "OK");
                else if (result.DiagramConflict is { } conflict) MessageBox.Query("Diagram", Wrap(conflict, 70), "OK");
                else foot.Text = $" Solved in {result.ElapsedMs:F0} ms";
            });
        }

        // Ahead of the focused field, as in the main window.
        _screen = (screen, key =>
        {
            if (editing && key != (Key.CtrlMask | Key.W)) return EditKey(key);
            switch (key)
            {
                case Key.F4: StopAnimation(); editing = true; selected = Items().FirstOrDefault(); Draw(); break;
                case Key.Tab: Step(1); break;
                case Key.BackTab or Key.BackTab | Key.ShiftMask: Step(-1); break;
                case Key.F2: Commit(); Solve(); break;
                case Key.F3: if (timer != null) StopAnimation(); else Animate(1); break;
                case Key.Esc: StopAnimation(); Application.RequestStop(); break;
                case Key.CtrlMask | Key.W when diagram.Windows.Count > 1:
                    int chosen = PickFrom("Diagram windows", diagram.Windows.Select(w => w.Name).ToList(), window);
                    if (chosen >= 0) Open(chosen);
                    break;
                default: return false;
            }
            return true;
        });

        // To the next control, which is scrolled into sight.
        void Step(int by)
        {
            var controls = scroll.Subviews[0].Subviews.Where(v => v.CanFocus).ToList();
            if (controls.Count == 0) return;
            int now = controls.FindIndex(v => v.HasFocus);
            View next = controls[(now + by + controls.Count) % controls.Count];
            next.SetFocus();
            int up = -scroll.ContentOffset.Y, left = -scroll.ContentOffset.X, high = scroll.Bounds.Height - 2, wide = scroll.Bounds.Width - 2;
            if (next.Frame.Top < up || next.Frame.Bottom > up + high) up = Math.Max(0, next.Frame.Top - high / 2);
            if (next.Frame.Left < left || next.Frame.Right > left + wide) left = Math.Max(0, next.Frame.Right - wide);
            scroll.ContentOffset = new Point(-left, -up);
        }

        // What is being typed counts when the model is solved with F2.
        void Commit()
        {
            if (screen.MostFocused is not TextField typed) return;
            var scene = Scene(null);
            int index = scroll.Subviews[0].Subviews.OfType<TextField>().ToList().IndexOf(typed);
            var fields = scene.Controls.OrderBy(c => Math.Round(c.Rect.Top / 12)).ThenBy(c => c.Rect.Left).Where(c => c.Kind is ControlKind.Entry or ControlKind.Slider).ToList();
            if (index < 0 || index >= fields.Count || typed.Text.ToString() == fields[index].Text) return;
            try { diagram.Enter(fields[index].Item!, typed.Text.ToString()!); }
            catch (ArgumentException wrong) { MessageBox.ErrorQuery("Diagram", Wrap(wrong.Message, 60), "OK"); }
        }

        screen.Loaded += Draw;
        Application.Run(screen);
        _screen = null;
        StopAnimation();
        screen.Dispose();
        Application.Refresh();
    }

    private static string Describe(DiagramItem item) => item.Kind switch
    {
        DiagramKind.Input => $"input {item.Variable}", DiagramKind.Output => $"output {item.Variable}", DiagramKind.CalculateButton => $"button '{Cut(item.Caption, 20).Trim()}'",
        DiagramKind.Text or DiagramKind.CheckBox or DiagramKind.RadioGroup => $"'{Cut(PlotMarkup.Plain(item.Caption), 20).Trim()}'", _ => item.Kind.ToString().ToLowerInvariant()
    };

    private static readonly string[] CalculateActions = { "Solve", "Solve Table", "Min/Max", "Min/Max Table", "Uncertainty Propagation", "Uncertainty Table", "Update Diagram", "Reset inputs", "Animation" };

    /// <summary>What an item says and how it looks. Only what the item has is asked for. True after OK.</summary>
    private bool EditDiagramItem(Diagram diagram, DiagramItem item)
    {
        bool shows = item.Kind is DiagramKind.Input or DiagramKind.Output, drawn = item.Kind is DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon or DiagramKind.Line;
        bool styled = item.Kind == DiagramKind.Text || shows, colored = styled || drawn, area = colored && item.Kind != DiagramKind.Line;
        var known = _doc.Variables.Concat((_lastResult?.VariableNames ?? Array.Empty<string>()).Select(n => new EesVariableInfo { Name = n, Units = _lastResult?.Store?.GetUnit(n) ?? "" })).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        static string Number(double v) => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        static string Tick(bool on) => on ? "yes" : "no";
        var r = item.Rect;
        var options = Diagram.OptionsOf(item);
        var fields = new List<(string Key, string Label, string Value)>();
        if (shows) fields.Add(("variable", "Variable", item.Variable ?? known.Select(v => v.Name).FirstOrDefault(n => !diagram.Items.Any(i => n.Equals(i.Variable, StringComparison.OrdinalIgnoreCase))) ?? ""));
        if (item.Kind is DiagramKind.Text or DiagramKind.CheckBox or DiagramKind.RadioGroup || item.IsButton) fields.Add(("caption", "Text", item.Caption.Replace("\r\n", "|").Replace('\n', '|')));
        if (item.Kind is DiagramKind.Input or DiagramKind.RadioGroup) fields.Add(("options", item.Kind == DiagramKind.Input ? "Choices, a|b" : "Buttons, text//equations|...", string.Join("|", options)));
        if (item.Kind == DiagramKind.CheckBox && diagram.StatementsOf(item) is var (whenOff, whenOn)) { fields.Add(("off", "Equations when off, a|b", whenOff.Replace("\r", "").Replace('\n', '|'))); fields.Add(("on", "Equations when on, a|b", whenOn.Replace("\r", "").Replace('\n', '|'))); }
        if (item.Kind == DiagramKind.CalculateButton) { fields.Add(("action", "Does", CalculateActions[(int)item.Action])); fields.Add(("table", "Table number", Number(item.Number))); }
        fields.Add(("place", "Left, top, width, height", string.Join(", ", new[] { r.Left, r.Top, r.Width, r.Height }.Select(Number))));
        if (!drawn && item.Kind is not (DiagramKind.Picture or DiagramKind.Group or DiagramKind.FormattedText) && !item.IsButton) fields.Add(("size", "Letter size", Number(item.FontSize)));
        if (styled) { fields.Add(("bold", "Bold (yes/no)", Tick(item.IsBold))); fields.Add(("italic", "Italic (yes/no)", Tick(item.IsItalic))); }
        if (shows) { fields.Add(("name", "Shows the name (yes/no)", Tick(item.ShowsName))); fields.Add(("units", "Shows the units (yes/no)", Tick(item.ShowsUnits))); }
        if (colored) fields.Add(("ink", drawn ? "Line colour" : "Text colour", item.Ink));
        if (area) { fields.Add(("paper", "Fill colour", item.Paper)); fields.Add(("filled", "Filled (yes/no)", Tick(item.IsFilled))); }
        fields.Add(("hidden", "Hidden (yes/no)", Tick(item.IsHidden)));

        bool done = false;
        Ask("Diagram item", fields.Select(f => (f.Label, f.Value)).ToArray(), answers =>
        {
            string? Get(string key) => fields.FindIndex(f => f.Key == key) is >= 0 and var i && answers[i] != fields[i].Value.Trim() ? answers[i] : null;
            bool? Yes(string key) => Get(key)?.ToLowerInvariant() switch { null => null, "yes" or "y" or "on" => true, "no" or "n" or "off" => false, var other => throw new FormatException($"'{other}': write yes or no.") };
            uint? ColorOf(string key)
            {
                if (Get(key) is not { } text) return null;
                if (text.Length != 7 || text[0] != '#' || !uint.TryParse(text[1..], System.Globalization.NumberStyles.HexNumber, null, out uint rgb)) throw new FormatException($"'{text}' is not a colour. Write it as #RRGGBB.");
                return (rgb & 0xFF) << 16 | rgb & 0xFF00 | rgb >> 16;
            }
            EesVariableInfo? variable = null;
            if (shows && answers[0] is var wanted && !wanted.Equals(item.Variable, StringComparison.OrdinalIgnoreCase))
                variable = known.FirstOrDefault(v => v.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? throw new FormatException($"The model has no variable '{wanted}'. Solve it (F2) if you have just added it.");
            int? action = Get("action") is not { } does ? null : Array.FindIndex(CalculateActions, a => a.Equals(does, StringComparison.OrdinalIgnoreCase)) is >= 0 and var found ? found : throw new FormatException($"A button does one of: {string.Join(", ", CalculateActions)}.");
            var place = r;
            if (Get("place") is { } spot)
            {
                var parts = spot.Split(',').Select(p => Parse(p.Trim())).ToArray();
                if (parts.Length != 4) throw new FormatException("The place needs four numbers: left, top, width, height.");
                place = new DiagramRect(parts[0], parts[1], parts[2], parts[3]);
            }
            try
            {
                diagram.Set(item, caption: Get("caption")?.Replace("|", "\n"), variable: variable, fontSize: Get("size") is { } points ? (int)Parse(points) : null, bold: Yes("bold"), italic: Yes("italic"),
                    textColor: ColorOf("ink"), backColor: ColorOf("paper"), filled: Yes("filled"), withName: Yes("name"), withUnits: Yes("units"), hidden: Yes("hidden"),
                    action: action is { } a ? (CalculateAction)a : null, table: Get("table") is { } table ? (int)Parse(table) : null,
                    options: Get("options")?.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), whenOff: Get("off")?.Replace("|", "\n"), whenOn: Get("on")?.Replace("|", "\n"));
                if (place != r) diagram.Move(item, place);
            }
            catch (ArgumentException wrong) { throw new FormatException(wrong.Message); }
            done = true;
        });
        return done;
    }

    private static string Cut(string text, int width) => text.Length <= width ? text.PadRight(width) : text[..Math.Max(1, width - 1)] + "…";

    /// <summary>The number of the entry that was chosen, or -1.</summary>
    private static int PickFrom(string title, IReadOnlyList<string> entries, int now)
    {
        int chosen = -1;
        var dialog = new Dialog(title, Math.Clamp(entries.Max(e => e.Length) + 8, 30, 76), Math.Min(entries.Count + 4, 20));
        var list = new ListView(entries.ToList()) { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(1), SelectedItem = Math.Clamp(now, 0, entries.Count - 1) };
        list.OpenSelectedItem += e => { chosen = e.Item; Application.RequestStop(); };
        dialog.Add(list);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
        return chosen;
    }
}
