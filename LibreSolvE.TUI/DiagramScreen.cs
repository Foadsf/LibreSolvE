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

    private void MarkSaved() => (_saved, _savedDiagram) = (Source, _doc.Diagram?.Version ?? 0);

    private void ShowDiagram(int window)
    {
        if (_doc.Diagram is not { } diagram) { Banner("This model has no Diagram window."); return; }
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
            return DiagramScene.Build(diagram, window, values, n => n >= 1 && n <= plots.Count ? plots[n - 1] : null);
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
            foreach (var c in scene.Controls.OrderBy(c => Math.Round(c.Rect.Top / 12)).ThenBy(c => c.Rect.Left)) Place(c, toX, toY);
            scroll.ContentOffset = at;
            var controls = scroll.Subviews[0].Subviews;
            if (focus > 0 && focus < controls.Count) controls[focus].SetFocus(); else controls.FirstOrDefault(v => v.CanFocus)?.SetFocus();
            foot.Text = diagram.Windows.Count > 1 ? " Tab next  F2 Solve  F3 Animate  Ctrl+W windows  Esc close" : " Tab next  F2 Solve  F3 Animate  Esc close";
            filling = false;
            screen.SetNeedsDisplay();
        }

        void Change(Action change)
        {
            if (filling) return;
            try { change(); }
            catch (ArgumentException wrong) { MessageBox.ErrorQuery("Diagram", Wrap(wrong.Message, 60), "OK"); }
            // The control that raised the event is replaced, so it has to be done with the event first.
            Application.MainLoop.Invoke(Draw);
        }

        void Place(DiagramControl c, double toX, double toY)
        {
            int x = (int)Math.Round(c.Rect.Left * toX), y = (int)((c.Rect.Top + c.Rect.Height / 2) * toY), wide = Math.Max(3, (int)Math.Round(c.Rect.Width * toX));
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
            (window, scroll.ContentOffset) = (number, Point.Empty);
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
            switch (key)
            {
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
