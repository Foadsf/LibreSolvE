using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Terminal.Gui;
using Attribute = Terminal.Gui.Attribute;

namespace LibreSolvE.TUI;

/// <summary>A table to move about in and type into, one line per row.</summary>
internal sealed class CellGrid : View
{
    private const int RowHeading = 6, Gap = 1;
    private readonly Attribute _given = Application.Driver.MakeAttribute(Color.BrightYellow, Color.Black), _found = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Black),
        _chosen = Application.Driver.MakeAttribute(Color.White, Color.Blue), _typing = Application.Driver.MakeAttribute(Color.Black, Color.BrightCyan), _head = Application.Driver.MakeAttribute(Color.Black, Color.Gray);
    /// <summary>The colours that <see cref="Core.IO.TableLook"/> has, as near as a terminal comes.</summary>
    private readonly Attribute[] _tints = new[] { Color.Gray, Color.BrightCyan, Color.Gray, Color.BrightYellow, Color.Cyan, Color.BrightMagenta, Color.BrightGreen, Color.Brown }.Select(c => Application.Driver.MakeAttribute(Color.Black, c)).ToArray();
    private int _top, _left, _anchorRow, _anchorColumn;
    private string? _typed;

    public GridTable Table { get; }
    public int Row { get; private set; }
    public int Column { get; private set; }
    /// <summary>What was typed was wrong, or the place in the table changed.</summary>
    public Action<string?>? Said { get; set; }
    public Action? Edited { get; set; }
    public bool ReadOnly { get; set; }
    public bool IsTyping => _typed != null;
    public (int Row, int Column, int LastRow, int LastColumn) Chosen => (Math.Min(Row, _anchorRow), Math.Min(Column, _anchorColumn), Math.Max(Row, _anchorRow), Math.Max(Column, _anchorColumn));

    public CellGrid(GridTable table) { Table = table; CanFocus = true; }

    private int WidthOf(int column)
    {
        var (name, unit) = Table.Heading(column);
        int width = Math.Max(10, Math.Max(name.Length, unit.Length + 2));
        for (int r = _top; r < Math.Min(Table.RowCount, _top + Math.Max(1, Bounds.Height)); r++) width = Math.Max(width, Table.Text(r, column).Length);
        return Math.Min(width, 28);
    }

    private static string Fit(string text, int width, bool right) => text.Length > width ? text[..(width - 1)] + "…" : right ? text.PadLeft(width) : text.PadRight(width);
    private int RowsShown => Math.Max(1, Bounds.Height - 2);

    /// <summary>After the table was changed from outside.</summary>
    public void Changed()
    {
        Row = Math.Clamp(Row, 0, Math.Max(0, Table.RowCount - 1));
        Column = Math.Clamp(Column, 0, Math.Max(0, Table.ColumnCount - 1));
        (_anchorRow, _anchorColumn) = (Row, Column);
        SetNeedsDisplay();
        Said?.Invoke(null);
    }

    public void MoveTo(int row, int column, bool extend = false)
    {
        Row = Math.Clamp(row, 0, Math.Max(0, Table.RowCount - 1));
        Column = Math.Clamp(column, 0, Math.Max(0, Table.ColumnCount - 1));
        if (!extend) (_anchorRow, _anchorColumn) = (Row, Column);
        if (Row < _top) _top = Row;
        if (Row >= _top + RowsShown) _top = Row - RowsShown + 1;
        if (Column < _left) _left = Column;
        while (_left < Column && RowHeading + Enumerable.Range(_left, Column - _left + 1).Sum(c => WidthOf(c) + Gap) > Bounds.Width) _left++;
        SetNeedsDisplay();
        Said?.Invoke(null);
    }

    /// <summary>Puts what is being typed into the table. False when it is no value; the text then stays to be corrected.</summary>
    public bool Commit()
    {
        if (_typed == null) return true;
        try { Table.Enter(Row, Column, _typed); }
        catch (FormatException wrong) { Said?.Invoke(wrong.Message); return false; }
        _typed = null;
        Edited?.Invoke();
        SetNeedsDisplay();
        return true;
    }

    public override void Redraw(Rect bounds)
    {
        Clear();
        var (r1, c1, r2, c2) = Chosen;
        void Put(int x, int y, string text, Attribute colour)
        {
            if (x >= Bounds.Width) return;
            Driver.SetAttribute(colour);
            Move(x, y);
            Driver.AddStr(text.Length > Bounds.Width - x ? text[..(Bounds.Width - x)] : text);
        }
        Put(0, 0, new string(' ', RowHeading), _head);
        Put(0, 1, new string(' ', RowHeading), _head);
        int x = RowHeading;
        for (int c = _left; c < Table.ColumnCount && x < Bounds.Width; c++)
        {
            int width = WidthOf(c);
            var (name, unit) = Table.Heading(c);
            Put(x, 0, Fit(name, width, true) + " ", _head);
            Put(x, 1, Fit(unit.Length > 0 ? $"[{unit}]" : "", width, true) + " ", _head);
            for (int r = _top; r < Math.Min(Table.RowCount, _top + RowsShown); r++)
            {
                bool here = r == Row && c == Column, typing = here && _typed != null;
                string text = typing ? (_typed!.Length >= width ? _typed[^(width - 1)..] : _typed) + "_" : Table.Text(r, c);
                Attribute? tint = Table.Look?.At(r, name) is > 0 and var colour ? _tints[colour] : null;
                Put(x, r - _top + 2, Fit(text, width, !typing && Table is not ArrayGrid), typing || here && HasFocus ? _typing : r >= r1 && r <= r2 && c >= c1 && c <= c2 ? _chosen : tint is { } on ? on : Table.IsEntered(r, c) ? _given : _found);
            }
            x += width + Gap;
        }
        for (int r = _top; r < Math.Min(Table.RowCount, _top + RowsShown); r++) Put(0, r - _top + 2, $"{r + 1,5} ", _head);
        if (Table.RowCount == 0) Put(RowHeading, 2, "No rows. Ins adds some.", _found);
    }

    public override bool MouseEvent(MouseEvent me)
    {
        if (me.Flags.HasFlag(MouseFlags.WheeledDown)) { MoveTo(Row + 3, Column); return true; }
        if (me.Flags.HasFlag(MouseFlags.WheeledUp)) { MoveTo(Row - 3, Column); return true; }
        if (!me.Flags.HasFlag(MouseFlags.Button1Clicked) && !me.Flags.HasFlag(MouseFlags.Button1Pressed)) return false;
        if (!HasFocus) SetFocus();
        if (!Commit()) return true;
        int x = RowHeading, column = _left;
        while (column < Table.ColumnCount - 1 && me.X >= x + WidthOf(column) + Gap) x += WidthOf(column++) + Gap;
        MoveTo(_top + Math.Max(0, me.Y - 2), column);
        return true;
    }

    public bool Handle(Key key)
    {
        if (Table.ColumnCount == 0) return false;
        bool shift = (key & Key.ShiftMask) != 0;
        Key plain = key & ~Key.ShiftMask;
        if (_typed != null)
        {
            switch (key)
            {
                case Key.Esc: _typed = null; SetNeedsDisplay(); Said?.Invoke(null); return true;
                case Key.Backspace or Key.Delete or Key.DeleteChar: _typed = _typed.Length > 0 ? _typed[..^1] : ""; SetNeedsDisplay(); return true;
            }
        }
        (int Row, int Column)? to = plain switch
        {
            Key.CursorUp => (Row - 1, Column), Key.CursorDown => (Row + 1, Column), Key.CursorLeft => (Row, Column - 1), Key.CursorRight or Key.Tab => (Row, Column + 1), Key.BackTab => (Row, Column - 1),
            Key.PageUp => (Row - RowsShown, Column), Key.PageDown => (Row + RowsShown, Column), Key.Home => (Row, 0), Key.End => (Row, Table.ColumnCount - 1),
            Key.CtrlMask | Key.Home => (0, 0), Key.CtrlMask | Key.End => (Table.RowCount - 1, Table.ColumnCount - 1), _ => null
        };
        if (to is { } place) { if (Commit()) MoveTo(place.Row, place.Column, shift && plain is not (Key.Tab or Key.BackTab)); return true; }
        if (key == (Key.CtrlMask | Key.A)) { if (Commit()) { (_anchorRow, _anchorColumn) = (0, 0); MoveTo(Table.RowCount - 1, Table.ColumnCount - 1, true); } return true; }
        if (key == Key.Enter)
        {
            if (_typed != null) { if (Commit()) MoveTo(Row + 1, Column); }
            else if (MayEdit()) { _typed = Table.EditText(Row, Column); MoveTo(Row, Column); }
            return true;
        }
        if (_typed == null && key is Key.Delete or Key.DeleteChar or Key.Backspace)
        {
            if (!MayEdit()) return true;
            var (r1, c1, r2, c2) = Chosen;
            Table.Clear(r1, c1, r2, c2);
            Edited?.Invoke();
            SetNeedsDisplay();
            return true;
        }
        uint letter = (uint)key;
        if ((key & (Key.CtrlMask | Key.AltMask)) != 0 || letter < 32 || letter > 0xFFFF || char.IsControl((char)letter) || letter == 127) return false;
        if (!MayEdit()) return true;
        if (_typed == null) MoveTo(Row, Column);
        _typed = (_typed ?? "") + (char)letter;
        SetNeedsDisplay();
        return true;
    }

    private bool MayEdit()
    {
        if (ReadOnly) { Said?.Invoke("Still calculating."); return false; }
        return Table.RowCount > 0;
    }
}

/// <summary>The Tables menu, the Array Editor, Purge Unused Variables and Computational Flow.</summary>
internal sealed partial class WorkbenchWindow
{
    /// <summary>Tables or the list of variables were changed since the model was last saved.</summary>
    private bool _tablesChanged;
    /// <summary>Something was entered in Variable Info since the model was saved.</summary>
    private bool _variablesChanged;

    private LookupTableStore Lookups => _session?.Tables ?? _doc.EmbeddedLookupTables;
    private List<LookupTable> LookupList => Lookups.GetAllTables().Where(t => !t.IsParametric).ToList();
    private string ModelFolder => Path.GetDirectoryName(Path.GetFullPath(ModelPath))!;

    private List<string> KnownNames() => ModelScope.NamesIn(Source, ModelFolder).Concat(_lastResult?.VariableNames ?? Array.Empty<string>()).Concat(_doc.Variables.Select(v => v.Name))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, VariableNameOrder.Instance).ToList();

    private string UnitOf(string variable) => _doc.Variables.FirstOrDefault(v => v.Name.Equals(variable, StringComparison.OrdinalIgnoreCase))?.Units is { Length: > 0 } unit ? unit
        : _lastResult?.Store?.GetUnit(variable) is { } found && found != "-" ? found : "";

    /// <summary>A number, or an expression of the model's variables.</summary>
    private double Evaluate(string text, string what)
    {
        text = text.Trim();
        if (text.Length == 0) throw new FormatException($"{what} is empty.");
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return v;
        try { if (ModelSession.ScopeOf(_lastResult, Lookups, ModelFolder).Number(text) is var known && double.IsFinite(known)) return known; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new FormatException($"{what}: {ex.Message}"); }
        throw new FormatException($"{what}: '{text}' is not a number.");
    }

    private int Whole(string text, string what) => Evaluate(text, what) is var n && n == Math.Round(n) && n is >= 1 and <= 1e6 ? (int)n : throw new FormatException($"{what} must be a whole number from 1 on.");

    private static void Attempt(string title, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidOperationException or ArgumentException or InvalidDataException or KeyNotFoundException)
        {
            MessageBox.ErrorQuery(title, Wrap(ex.Message, 60), "OK");
        }
    }

    // ----- Parametric tables -----

    private void NewParametric()
    {
        var names = PickVariables("New Parametric Table: variables", KnownNames());
        if (names == null) return;
        EesParametricTable? table = null;
        Ask("New Parametric Table", new[] { ("Name", ParametricGrid.FreeName(_doc)), ("Runs", "10") }, v => table = ParametricGrid.New(_doc, v[0], names, Whole(v[1], "The number of runs")));
        if (table == null) return;
        _tablesChanged = true;
        ShowStoredTables();
        EditParametric(table);
    }

    /// <summary>Marks variables with Space; others can be typed. Null after Cancel or without any.</summary>
    private static List<string>? PickVariables(string title, IReadOnlyList<string> known)
    {
        List<string>? picked = null;
        var dialog = new Dialog(title, 60, Math.Clamp(known.Count, 4, 12) + 8);
        var list = new ListView(known.ToList()) { X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(4), AllowsMarking = true, AllowsMultipleSelection = true };
        var other = new TextField("") { X = 16, Y = Pos.Bottom(list) + 1, Width = Dim.Fill(2) };
        dialog.Add(new Label("Space marks a variable") { X = 1, Y = 0 }, list, new Label("Other names:") { X = 1, Y = Pos.Bottom(list) + 1 }, other);
        Button ok = new("OK", true), cancel = new("Cancel");
        ok.Clicked += () =>
        {
            var names = known.Where((_, i) => list.Source.IsMarked(i)).Concat(other.Text.ToString()!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) { MessageBox.ErrorQuery(title, "Mark at least one variable with Space, or type a name.", "OK"); return; }
            picked = names;
            Application.RequestStop();
        };
        cancel.Clicked += () => Application.RequestStop();
        dialog.AddButton(ok);
        dialog.AddButton(cancel);
        dialog.Loaded += () => { if (known.Count > 0) list.SetFocus(); else other.SetFocus(); };
        Application.Run(dialog);
        return picked;
    }

    /// <summary>Asks which one when there are several.</summary>
    private void OnLookup(Action<LookupTable> run)
    {
        var tables = LookupList;
        if (tables.Count == 0) { MessageBox.Query("Lookup Table", "This model has no Lookup table.\nTables, New Lookup Table makes one.", "OK"); return; }
        if ((tables.Count == 1 ? 0 : Choose("Lookup tables", tables.Select(t => $"{t.Name}  ({t.Rows.Count} rows, {t.Columns.Count} columns)").ToList())) is int i) run(tables[i]);
    }

    private void EditParametric(EesParametricTable table) => ShowGrid(new ParametricGrid(table, UnitOf, n => _doc.Variables.Find(v => v.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Display));
    private void EditLookup(LookupTable table) => ShowGrid(new LookupGrid(table));

    private void DeleteParametric() => OnTable(table =>
    {
        if (MessageBox.Query("Delete Parametric Table", $"Delete '{table.Name}' with its {table.Rows.Count} runs?", "Delete", "Cancel") != 0) return;
        _doc.ParametricTables.Remove(table);
        _tablesChanged = true;
        _tableView.Text = "";
        ShowStoredTables();
        Banner($"Deleted {table.Name}");
    });

    private void StoreParametric() => OnTable(table => Ask("Store Parametric Table", new[] { ("File (.txt)", table.Name + ".txt") }, v => Attempt("Store Parametric Table", () =>
    {
        string file = ModelFiles.Resolve(v[0], ModelFolder);
        if (Path.GetExtension(file).Length == 0) file += ".txt";
        if (File.Exists(file) && MessageBox.Query("Store Parametric Table", $"Replace {Path.GetFileName(file)}?", "Replace", "Cancel") != 0) return;
        new ModelSession(_doc, ModelPath).StoreParametric(table, file);
        Banner($"Stored {table.Name} in {Path.GetFileName(file)}");
        RefreshFileList();
    })));

    private void RetrieveParametric()
    {
        var dialog = new OpenDialog("Retrieve Parametric Table", "A table stored as .txt") { DirectoryPath = _currentDir };
        Application.Run(dialog);
        if (dialog.Canceled || dialog.FilePath?.ToString() is not { } path || !File.Exists(path)) return;
        Attempt("Retrieve Parametric Table", () =>
        {
            var table = new ModelSession(_doc, ModelPath).RetrieveParametric(path);
            _tablesChanged = true;
            ShowStoredTables();
            EditParametric(table);
        });
    }

    // ----- Lookup tables -----

    private void NewLookup()
    {
        LookupTable? table = null;
        Ask("New Lookup Table", new[] { ("Name", LookupGrid.FreeName(Lookups)), ("Columns", "2"), ("Rows", "10") }, v => table = LookupGrid.New(Lookups, v[0], Whole(v[1], "The number of columns"), Whole(v[2], "The number of rows")));
        if (table == null) return;
        _tablesChanged = true;
        EditLookup(table);
    }

    private void OpenLookup()
    {
        var dialog = new OpenDialog("Open Lookup Table", "A table as .lkt, .csv or .txt") { DirectoryPath = _currentDir };
        Application.Run(dialog);
        if (dialog.Canceled || dialog.FilePath?.ToString() is not { } path || !File.Exists(path)) return;
        Attempt("Open Lookup Table", () =>
        {
            var table = LookupTableStore.LoadFile(path);
            if (Lookups.TryGetTable(table.Name, out _) && MessageBox.Query("Open Lookup Table", $"Replace the table '{table.Name}'?", "Replace", "Cancel") != 0) return;
            Lookups.AddTable(table);
            _tablesChanged = true;
            EditLookup(table);
        });
    }

    private void SaveLookup() => OnLookup(table => Ask("Save Lookup Table", new[] { ("File (.lkt .csv .txt)", table.Name + ".lkt") }, v => Attempt("Save Lookup Table", () =>
    {
        string file = ModelFiles.Resolve(v[0], ModelFolder);
        if (Path.GetExtension(file).Length == 0) file += ".lkt";
        if (File.Exists(file) && MessageBox.Query("Save Lookup Table", $"Replace {Path.GetFileName(file)}?", "Replace", "Cancel") != 0) return;
        new ModelSession(_doc, ModelPath).SaveLookup(table, file);
        Banner($"Saved {table.Name} in {Path.GetFileName(file)}");
        RefreshFileList();
    })));

    private void DeleteLookup() => OnLookup(table =>
    {
        if (MessageBox.Query("Delete Lookup Table", $"Delete '{table.Name}' with its {table.Rows.Count} rows?", "Delete", "Cancel") != 0) return;
        Lookups.RemoveTable(table.Name);
        _tablesChanged = true;
        Banner($"Deleted {table.Name}");
    });

    // ----- The array editor, unused variables, the order of calculation -----

    private void EditArray()
    {
        string source = Source, name = ArrayGrid.NamesIn(source).FirstOrDefault() ?? "";
        ArrayGrid? array = null;
        Ask("Array Editor", new[] { ("Array", name), ("Rows, if it is new", "10"), ("Columns, if it is new", "1") }, v =>
            array = ArrayGrid.Of(source, v[0], Whole(v[1], "The number of rows"), Whole(v[2], "The number of columns")));
        if (array == null || !ShowGrid(array)) return;
        _editor.Text = array.WriteInto(source);
        Banner($"The array {array.Name} is in the equations. F2 solves.");
    }

    /// <summary>Which variables are in use is known only from equations without errors, so they are solved first.</summary>
    private void PurgeUnused() => WithSession("Solving", session => session.Solve(), solved =>
    {
        ShowResult(solved);
        if (!solved.Succeeded) { MessageBox.ErrorQuery("Purge Unused Variables", Wrap("The equations must be solved first. " + solved.FailureMessage, 60), "OK"); return; }
        var unused = _doc.UnusedVariables(solved);
        if (unused.Count == 0) { MessageBox.Query("Purge Unused Variables", "Every variable is in use.", "OK"); return; }
        string list = string.Join(", ", unused.Take(12).Select(v => v.Name)) + (unused.Count > 12 ? ", ..." : "");
        if (MessageBox.Query("Purge Unused Variables", Wrap($"Nothing refers to {list}. Forget {(unused.Count == 1 ? "it" : "them")}, with guess values, limits and units?", 60), "Purge", "Cancel") != 0) return;
        _doc.Purge(unused);
        _tablesChanged = true;
        Banner($"Purged {unused.Count} variable(s)");
    });

    private void ShowFlow()
    {
        if (_lastResult is { } known) Flow(known);
        else WithSession("Solving", session => session.Solve(), result => { ShowResult(result); Flow(result); });

        void Flow(LseExecutionResult result)
        {
            var flow = ComputationalFlow.Of(result);
            if (flow.Steps.Count == 0) { MessageBox.Query("Computational Flow", Wrap(result.FailureMessage ?? "There are no equations.", 60), "OK"); return; }
            var lines = new List<(string Text, FlowStep Step, FlowEquation? Equation)>();
            foreach (var step in flow.Steps)
            {
                lines.Add(($"{step.Name}: {step.Summary}", step, null));
                lines.AddRange(step.Equations.Select(e => ("    " + e.Text, step, (FlowEquation?)e)));
            }
            int? line = null;
            var dialog = new Dialog("Computational Flow", 0, 0) { Width = Dim.Fill(2), Height = Dim.Fill(2) };
            var list = new ListView(lines.Select(l => l.Text).ToList()) { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Percent(50) };
            var details = new TextView { X = 1, Y = Pos.Bottom(list) + 1, Width = Dim.Fill(1), Height = Dim.Fill(2), ReadOnly = true, ColorScheme = EditorScheme };
            void Describe()
            {
                var (text, step, equation) = lines[list.SelectedItem];
                var sb = new System.Text.StringBuilder(text.Trim()).Append($"\n\n{"Variable",-22}{"Determined in",-28}{"Value",-16}Units\n");
                foreach (var v in (equation?.Variables ?? step.Variables).Take(1000).Select(flow.Variable)) sb.Append($"{v.Name,-22}{v.Origin,-28}{v.Value,-16}{v.Unit}\n");
                if (equation is { Residual: { } residual }) sb.Append($"\nAbsolute residual {residual:E2}, relative residual {equation.Relative:E2}");
                else if (equation == null && step.Block is { } block) sb.Append($"\n{block.Method}, largest residual {block.MaxResidual:E2}{(block.Warning is { Length: > 0 } w ? "\n" + w : "")}");
                details.Text = sb.ToString();
            }
            list.SelectedItemChanged += _ => Describe();
            list.OpenSelectedItem += e => { if ((lines[e.Item].Equation ?? lines[e.Item].Step.Equations.FirstOrDefault()) is { Line: > 0 } chosen) { line = chosen.Line; Application.RequestStop(); } };
            dialog.Add(list, new LineView { X = 1, Y = Pos.Bottom(list), Width = Dim.Fill(1) }, details);
            var close = new Button("Close");
            close.Clicked += () => Application.RequestStop();
            dialog.AddButton(close);
            // A block that failed is what the user is here for.
            dialog.Loaded += () => { list.SelectedItem = Math.Max(0, lines.FindIndex(l => l.Step.Block is { Converged: false })); list.EnsureSelectedItemVisible(); Describe(); list.SetFocus(); };
            Application.Run(dialog);
            if (line is not int at) return;
            ShowEquations();
            _editor.CursorPosition = new Point(0, Math.Min(at - 1, Math.Max(0, _editor.Lines - 1)));
        }
    }

    // ----- The table on the whole screen -----

    /// <summary>Opens a table for editing. Of an array it says whether the changes are wanted.</summary>
    private bool ShowGrid(GridTable table)
    {
        bool array = table is ArrayGrid, changed = false, accepted = !array;
        var screen = new Toplevel { ColorScheme = StudioBase };
        var head = new Label("") { X = 0, Y = 0, Width = Dim.Fill(), Height = 1, AutoSize = false, ColorScheme = BannerScheme };
        var grid = new CellGrid(table) { X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Fill(1), ColorScheme = StudioBase };
        var foot = new Label("") { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1, AutoSize = false, ColorScheme = BannerScheme };
        screen.Add(head, grid, foot);

        void Say(string? message)
        {
            var (r1, c1, r2, c2) = grid.Chosen;
            string about = table.About(r1, c1, r2, c2);
            head.Text = $" {table.Name}   {(r1 == r2 && c1 == c2 || about.Length == 0 ? $"{table.RowCount} rows, {table.ColumnCount} columns   " : "")}{about}";
            foot.Text = " " + (message ?? (array ? "F2 puts the array into the equations · Esc leaves it as it was · Enter edits · F9 more"
                : $"Enter edits · {(table is ParametricGrid ? "F3 Solve Table · " : "")}F4 Alter Values · Ins/Del rows, copy, sort: F9 · Esc closes"));
            foot.SetNeedsDisplay();
        }
        grid.Said = Say;
        grid.Edited = () => { changed = true; if (!array) _tablesChanged = true; };
        void Edit(string title, Action action) => Attempt(title, () => { action(); grid.Edited(); grid.Changed(); });

        void Solve()
        {
            if (table is not ParametricGrid parametric) return;
            grid.ReadOnly = true;
            Say("Solving; Esc stops");
            WithSession($"Solving {table.Name}", session => session.SolveTable(parametric.Table), result =>
            {
                ShowTable(table.Name, result);
                grid.Edited();
                grid.SetNeedsDisplay();
                string? why = result.ConvergedRuns < result.TotalRuns ? result.Runs.FirstOrDefault(r => r is { Succeeded: false })?.FailureMessage : null;
                Say($"{result.ConvergedRuns} of {result.TotalRuns} runs solved{(why == null ? "" : ": " + why.Split('\n')[0])}");
            });
        }

        void Alter()
        {
            var (r1, c1, r2, _) = grid.Chosen;
            if (r1 == r2) (r1, r2) = (0, Math.Max(0, table.RowCount - 1));
            string[] kinds = { "linear", "increment", "multiplier", "log" }, patterns = { "none", "repeat", "hold" };
            var fields = new List<(string, string)> { ("Rows", $"{r1 + 1}-{r2 + 1}"), ("First value", table.RowCount > r1 ? table.EditText(r1, c1) : ""), ("Second value", ""), ("Second is (linear, log, increment, multiplier)", "linear"), ("Pattern (none, repeat 5, hold 5)", "none") };
            if (table is LookupGrid) fields.Add(("or Equation, as 5*#2", ""));
            Ask($"Alter {table.Heading(c1).Name}", fields.ToArray(), v =>
            {
                string[] rows = v[0].Split('-', 2);
                int a = Whole(rows[0], "First row") - 1, b = Whole(rows[^1], "Last row") - 1;
                if (b < a) throw new FormatException("The last row comes before the first.");
                if (v.Length > 5 && v[5].Length > 0)
                {
                    if (b >= table.RowCount) table.InsertRows(table.RowCount, b + 1 - table.RowCount);
                    table.Fill(c1, a, b, v[5], text => Evaluate(text, "The equation"));
                }
                else if (v[1].Length == 0 && v[2].Length == 0) table.Clear(a, c1, b, c1);
                else
                {
                    int Word(string[] words, string text, string what) => Array.FindIndex(words, w => text.Length > 0 && w.StartsWith(text, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : throw new FormatException($"{what} is one of {string.Join(", ", words)}.");
                    // In the order of SeriesKind.
                    int kind = Word(kinds, v[3], "The second value"), pattern = Word(patterns, v[4].Split(' ')[0], "The pattern");
                    int every = pattern == 0 ? 0 : Whole(v[4].Contains(' ') ? v[4][(v[4].IndexOf(' ') + 1)..] : "", "The rows of the pattern");
                    // One value and nothing else fills the rows with it.
                    bool same = v[2].Length == 0;
                    table.Alter(c1, a, b, Evaluate(v[1], "First value"), same ? SeriesKind.Increment : (SeriesKind)kind, same ? 0 : Evaluate(v[2], "Second value"), (SeriesPattern)pattern, every);
                }
                grid.Edited!();
            });
            grid.Changed();
        }

        void InsertRows() => Ask("Insert rows", new[] { ("How many", "1"), ("Before row", (grid.Row + 1).ToString(CultureInfo.InvariantCulture)) }, v =>
        {
            int count = Whole(v[0], "The number of rows"), at = Whole(v[1], "The row");
            Edit("Insert rows", () => table.InsertRows(Math.Min(at - 1, table.RowCount), count));
        });

        void DeleteRows()
        {
            var (r1, _, r2, _) = grid.Chosen;
            if (table.RowCount == 0 || MessageBox.Query("Delete rows", r1 == r2 ? $"Delete row {r1 + 1}?" : $"Delete rows {r1 + 1} to {r2 + 1}?", "Delete", "Cancel") != 0) return;
            Edit("Delete rows", () => table.DeleteRows(r1, r2 - r1 + 1));
        }

        // The cursor goes along, so that the same command moves the column on.
        void MoveColumn(int by)
        {
            int at = grid.Column;
            Edit("Move column", () => { table.MoveColumn(at, at + by); grid.MoveTo(grid.Row, at + by); });
        }

        void InsertColumns()
        {
            int at = Math.Min(grid.Column + 1, table.ColumnCount);
            if (table is ParametricGrid parametric)
            {
                if (PickVariables("Insert variables", KnownNames().Except(parametric.Table.Columns, StringComparer.OrdinalIgnoreCase).ToList()) is { } names)
                    Edit("Insert variables", () => { foreach (string name in names) table.InsertColumn(at++, name); });
            }
            else if (array) Edit("Insert column", () => table.InsertColumn(at, ""));
            else Ask("Insert column", new[] { ("Name", ""), ("Units", "") }, v => { table.InsertColumn(at, v[0], v[1]); grid.Edited!(); grid.Changed(); });
        }

        void DeleteColumns()
        {
            var (_, c1, _, c2) = grid.Chosen;
            string names = string.Join(", ", Enumerable.Range(c1, c2 - c1 + 1).Select(c => table.Heading(c).Name));
            if (table.ColumnCount <= c2 - c1 + 1) { Say("A table needs one column."); return; }
            if (MessageBox.Query("Delete columns", Wrap($"Delete {names}?", 50), "Delete", "Cancel") != 0) return;
            Edit("Delete columns", () => { for (int c = c2; c >= c1; c--) table.DeleteColumn(c); });
        }

        void Copy(bool headings, bool exponents = false)
        {
            var (r1, c1, r2, c2) = grid.Chosen;
            if (table.RowCount == 0) return;
            _tableClipboard.Text = table.Copy(r1, c1, r2, c2, headings, exponents);
            Say($"Copied {r2 - r1 + 1} x {c2 - c1 + 1} cells");
        }

        void Paste()
        {
            if (_tableClipboard.Text is not { Length: > 0 } text) { Say("The clipboard is empty."); return; }
            Edit("Paste", () => table.Paste(grid.Row, grid.Column, text));
        }

        void More()
        {
            var actions = new List<(string Name, Action Run)> { ("Alter Values...            F4", Alter), ("Insert rows...             Ins", InsertRows), ("Delete rows...", DeleteRows), (table is ParametricGrid ? "Insert variables..." : "Insert column...", InsertColumns), ("Delete columns...", DeleteColumns) };
            if (!array)
            {
                actions.Add(("Sort increasing", () => Edit("Sort", () => table.Sort(grid.Column, false))));
                actions.Add(("Sort decreasing", () => Edit("Sort", () => table.Sort(grid.Column, true))));
                actions.Add(("Sort some rows, or this column only...", () =>
                {
                    var (r1, _, r2, _) = grid.Chosen;
                    Field order = Field.Pick("Order", new[] { "Increasing", "Decreasing" }), what = Field.Pick("Apply to", new[] { "All columns", "This column only" });
                    Field first = Field.Typed("First row", $"{(r2 > r1 ? r1 : 0) + 1}"), last = Field.Typed("Last row", $"{(r2 > r1 ? r2 : table.RowCount - 1) + 1}");
                    Form($"Sort by {table.Heading(grid.Column).Name}", "Sort", new[] { order, what, first, last }, () =>
                    {
                        int a = Whole(first.Text, "The first row"), b = Whole(last.Text, "The last row");
                        Edit("Sort", () => table.Sort(grid.Column, order.Index == 1, a - 1, b - 1, what.Index == 1));
                        return true;
                    });
                }));
            }
            else actions.RemoveAt(0);
            if (grid.Column > 0) actions.Add(("Move column left", () => MoveColumn(-1)));
            if (grid.Column < table.ColumnCount - 1) actions.Add(("Move column right", () => MoveColumn(1)));
            if (table.TakesFormat) actions.Add(("Format of the numbers", () =>
            {
                var formats = Core.Formatting.DisplayFormat.Choices;
                if (Choose($"Format of {table.Heading(grid.Column).Name}", formats.Select(f => f.Name).ToList(), "OK") is int f) Edit("Format", () => table.SetFormat(grid.Column, formats[f].Format));
            }));
            if (table.Look is { } look && table.RowCount > 0) actions.Add(("Color and line of rows and columns", () =>
            {
                var (r1, c1, r2, c2) = grid.Chosen;
                var colours = Core.IO.TableLook.Colours.Select(c => c.Name).ToList();
                bool has = look.HasLine(r1);
                var what = new List<string> { "Color of the columns", "Color of the rows", has ? "Remove the line below the rows" : "Line below the rows" };
                if (Choose("Colors", what, "OK") is not int chosen) return;
                if (chosen == 2) { Edit("Line", () => { for (int r = r1; r <= r2; r++) look.SetRow(r, look.RowColour(r), !has); }); return; }
                colours[0] = chosen == 0 ? "None" : "White";
                if (chosen == 1) colours.Insert(0, "None (as the columns)");
                if (Choose(what[chosen], colours, "OK") is not int i) return;
                Edit("Color", () =>
                {
                    if (chosen == 0) for (int c = c1; c <= c2; c++) look.SetColumn(table.Heading(c).Name, i);
                    else for (int r = r1; r <= r2; r++) look.SetRow(r, i - 1, look.HasLine(r));
                });
            }));
            actions.Add(("Select all                 Ctrl+A", () => grid.Handle(Key.CtrlMask | Key.A)));
            actions.Add(("Copy                       Ctrl+C", () => Copy(false)));
            actions.Add(("Copy with headings", () => Copy(true)));
            actions.Add(("Copy (E-format), all digits", () => Copy(false, true)));
            actions.Add(("Paste                      Ctrl+V", Paste));
            if (table.NamesColumns)
            {
                actions.Add(("Paste special, with column names...", () =>
                {
                    if (_tableClipboard.Text is not { Length: > 0 } text) { Say("The clipboard is empty."); return; }
                    Field what = Field.Pick("Paste", new[] { "Data only", "Column names and data", "Column names, units and data" }, 1), separator = Field.Pick("Column separator", new[] { "Tab", "Tab or comma", "Tab or semicolon", "Spaces" });
                    Field row = Field.Typed("First row", $"{grid.Row + 1}"), column = Field.Typed("First column", $"{grid.Column + 1}");
                    Form("Paste Special", "Paste", new[] { what, separator, row, column }, () =>
                    {
                        int r = Whole(row.Text, "The first row"), c = Whole(column.Text, "The first column");
                        Edit("Paste", () => table.PasteSpecial(r - 1, c - 1, text, (PastedHeadings)what.Index, separator.Index switch { 1 => ',', 2 => ';', 3 => ' ', _ => '\0' }));
                        return true;
                    });
                }));
                actions.Add(("Column name and units...", () =>
                {
                    int c = grid.Column;
                    Ask("Column", new[] { ("Name", table.Heading(c).Name), ("Units", table.Heading(c).Unit) }, v => Edit("Column", () => table.Rename(c, v[0], v[1])));
                }));
            }
            if (Choose(table.Name, actions.Select(a => a.Name).ToList(), "OK") is int i) actions[i].Run();
        }

        void Leave()
        {
            if (_running != null) { Stop(); grid.ReadOnly = false; Say("Stopped"); return; }
            if (array && changed)
                switch (MessageBox.Query("Array Editor", "Put the changed array into the equations?", "Yes", "No", "Cancel")) { case 0: accepted = true; break; case 1: break; default: return; }
            Application.RequestStop();
        }

        // Ahead of the focused view, as in the main window.
        _screen = (screen, key =>
        {
            if (grid.ReadOnly && _running == null) grid.ReadOnly = false;
            if (key == Key.Esc && !grid.IsTyping) { Leave(); return true; }
            bool command = key is Key.F2 or Key.F3 or Key.F4 or Key.F9 or Key.InsertChar || key == (Key.CtrlMask | Key.C) || key == (Key.CtrlMask | Key.X) || key == (Key.CtrlMask | Key.V);
            if (!command) return grid.Handle(key);
            if (!grid.Commit()) return true;
            if (grid.ReadOnly && key != (Key.CtrlMask | Key.C)) { Say("Still calculating; Esc stops."); return true; }
            switch (key)
            {
                case Key.F2 when array: accepted = true; Application.RequestStop(); break;
                case Key.F2 or Key.F3: Solve(); break;
                case Key.F4: if (array) Say("Alter Values is for Parametric and Lookup tables."); else Alter(); break;
                case Key.F9: More(); break;
                case Key.InsertChar: InsertRows(); break;
                case Key.CtrlMask | Key.V: Paste(); break;
                default:
                    Copy(false);
                    if (key == (Key.CtrlMask | Key.X)) grid.Handle(Key.DeleteChar);
                    break;
            }
            return true;
        });
        screen.Loaded += () => { grid.SetFocus(); Say(null); };
        Application.Run(screen);
        _screen = null;
        screen.Dispose();
        if (!array)
        {
            if (table is ParametricGrid) ShowStoredTables();
            else _tableView.Text = $"{table.Name}\n\n" + TextGrid.Of(Lookups.TryGetTable(table.Name, out var stored) ? stored : throw new InvalidOperationException(table.Name));
        }
        Application.Refresh();
        return accepted;
    }

    private readonly TextClipboard _tableClipboard = new TerminalClipboard();
}
