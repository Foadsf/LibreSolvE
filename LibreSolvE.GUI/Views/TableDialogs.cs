using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>Labelled fields with OK and Cancel, for what is asked in passing.</summary>
public static class SmallDialog
{
    /// <summary>
    /// A window with rows of a label and a control. A button among <paramref name="more"/> does what is in its Tag, or the same as OK without closing.
    /// <paramref name="accept"/> throws a FormatException when an entry is wrong, which is then shown.
    /// </summary>
    public static Window Build(string title, double width, IEnumerable<(string Label, Control Field)> rows, Action accept, params Button[] more) => Build(title, width, "OK", rows, accept, more);

    public static Window Build(string title, double width, string okText, IEnumerable<(string Label, Control Field)> rows, Action accept, params Button[] more)
    {
        var window = new Window { Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        foreach (var (label, field) in rows)
        {
            if (label.Length == 0) { panel.Children.Add(field); continue; }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(field, 1);
            row.Children.Add(field);
            if (AutomationProperties.GetName(field) == null) AutomationProperties.SetName(field, label);
            panel.Children.Add(row);
        }
        var wrong = new TextBlock { TextWrapping = TextWrapping.Wrap, [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrInk"), IsVisible = false };
        AutomationProperties.SetLiveSetting(wrong, AutomationLiveSetting.Assertive);
        Button ok = new() { Content = okText, IsDefault = true }, cancel = new() { Content = "Cancel", IsCancel = true };
        void Try(Action action, bool close)
        {
            try { action(); }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or NotSupportedException) { (wrong.Text, wrong.IsVisible) = (ex.Message, true); return; }
            wrong.IsVisible = false;
            if (close) window.Close(true);
        }
        ok.Click += (_, _) => Try(accept, true);
        cancel.Click += (_, _) => window.Close(false);
        // A list keeps Enter for itself and a closed drop-down list opens on it, where the default button should have it.
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not Visual at) return;
            if (at.FindAncestorOfType<ListBox>(true) == null && at.FindAncestorOfType<ComboBox>(true) is not { IsDropDownOpen: false }) return;
            e.Handled = true;
            Try(accept, true);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in more) { button.Click += (_, _) => Try(button.Tag as Action ?? accept, false); buttons.Children.Add(button); }
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(wrong);
        panel.Children.Add(buttons);
        window.Content = panel;
        // Without this the keys would still go to the equations behind a dialog that focuses nothing itself.
        window.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (window.FocusManager?.GetFocusedElement() is Visual focused && TopLevel.GetTopLevel(focused) == window) return;
            panel.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c is TextBox or ComboBox or ListBox or CheckBox or Button && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Focusable)?.Focus();
        }, Avalonia.Threading.DispatcherPriority.Input);
        return window;
    }

    /// <summary>Asks for texts; null after Cancel.</summary>
    public static async Task<string[]?> Ask(Window owner, string title, params (string Label, string Value)[] fields)
    {
        var boxes = fields.Select(f => new TextBox { Text = f.Value }).ToList();
        var window = Build(title, 380, fields.Select((f, i) => (f.Label, (Control)boxes[i])), () => { });
        window.Opened += (_, _) => { boxes[0].Focus(); boxes[0].SelectAll(); };
        return await window.ShowDialog<bool>(owner) ? boxes.Select(b => b.Text ?? "").ToArray() : null;
    }

    internal static double Number(string? text, string what, ITableHost? host)
    {
        text = (text ?? "").Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return v;
        if (text.Length == 0) throw new FormatException($"{what} is empty.");
        try { if (host != null && host.Evaluate(text) is var known && double.IsFinite(known)) return known; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new FormatException($"{what}: {ex.Message}"); }
        throw new FormatException($"{what}: '{text}' is not a number.");
    }
}

/// <summary>The small windows that belong to a table: which runs to solve, what to sort, and how to paste.</summary>
public static class TableDialogs
{
    private static ComboBox Choice(int chosen, params string[] items) => new() { ItemsSource = items, SelectedIndex = chosen, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static StackPanel Side(params Control[] items) { var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; p.Children.AddRange(items); return p; }
    private static TextBlock Word(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
    private static TextBox Box(string name, string text) { var box = new TextBox { Text = text, Width = 80 }; AutomationProperties.SetName(box, name); return box; }
    private static int Whole(TextBox box, string what, int most) => int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= most ? n : throw new FormatException($"{what} is a whole number from 1 to {most}.");

    /// <summary>EES's Solve Table window.</summary>
    /// <param name="tables">The tables with the numbers of their runs.</param>
    /// <param name="solve">Gets the tables to solve and how.</param>
    public static Window SolveTable(IReadOnlyList<(string Name, int Runs)> tables, int chosen, Core.Analysis.TableRunOptions before, Action<IReadOnlyList<string>, Core.Analysis.TableRunOptions> solve)
    {
        var table = Choice(chosen, tables.Select(t => t.Name).Concat(tables.Count > 1 ? new[] { "All Parametric Tables" } : Array.Empty<string>()).ToArray());
        TextBox first = Box("First run", "1"), last = Box("Last run", "");
        CheckBox guesses = new() { Content = "Update guess values", IsChecked = before.UpdateGuesses }, stop = new() { Content = "Stop if an error occurs", IsChecked = before.StopAtError }, backwards = new() { Content = "Solve in reverse order", IsChecked = before.Backwards };
        ToolTip.SetTip(guesses, "Each run starts from the solution of the run before it");
        bool All() => table.SelectedIndex >= tables.Count;
        void Show()
        {
            first.IsEnabled = last.IsEnabled = !All();
            int runs = All() ? tables.Max(t => t.Runs) : tables[table.SelectedIndex].Runs;
            bool again = !All() && table.SelectedIndex == chosen && before.LastRow <= runs;
            (first.Text, last.Text) = again ? ($"{before.FirstRow}", $"{before.LastRow}") : ("1", $"{runs}");
        }
        table.SelectionChanged += (_, _) => Show();
        Show();
        return SmallDialog.Build("Solve Table", 420, "Solve", new (string, Control)[]
        {
            ("Table", table), ("Runs", Side(first, Word("to"), last)), ("", new Separator()), ("", guesses), ("", stop), ("", backwards)
        }, () =>
        {
            var how = new Core.Analysis.TableRunOptions(1, int.MaxValue, backwards.IsChecked == true, stop.IsChecked == true, guesses.IsChecked == true);
            if (All()) { solve(tables.Select(t => t.Name).ToList(), how); return; }
            var (name, runs) = tables[table.SelectedIndex];
            int a = Whole(first, "The first run", runs), b = Whole(last, "The last run", runs);
            if (b < a) throw new FormatException("The last run comes before the first.");
            solve(new[] { name }, how with { FirstRow = a, LastRow = b });
        });
    }

    /// <summary>EES's Sort window: which way, the whole rows or one column, and which rows.</summary>
    public static Window Sort(GridTable table, int column, int first, int last, Action<Action<GridTable>> change)
    {
        var by = Choice(column, Enumerable.Range(0, table.ColumnCount).Select(c => table.Heading(c).Name).ToArray());
        var order = Choice(0, "Increasing", "Decreasing");
        var what = Choice(0, "All columns (the rows stay together)", "This column only");
        TextBox from = Box("First row", $"{first + 1}"), to = Box("Last row", $"{last + 1}");
        return SmallDialog.Build("Sort", 420, new (string, Control)[] { ("Column", by), ("Order", order), ("Apply to", what), ("Rows", Side(from, Word("to"), to)) }, () =>
        {
            int a = Whole(from, "The first row", table.RowCount), b = Whole(to, "The last row", table.RowCount);
            if (b < a) throw new FormatException("The last row comes before the first.");
            change(t => t.Sort(by.SelectedIndex, order.SelectedIndex == 1, a - 1, b - 1, what.SelectedIndex == 1));
        });
    }

    /// <summary>EES's Paste Special for Lookup tables. It guesses from the text what its first rows are and what separates the cells.</summary>
    public static Window PasteSpecial(GridTable table, int row, int column, string text, Action accept)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).Take(5).ToList();
        int separated = lines.Count == 0 || lines[0].Contains('\t') ? 0 : lines[0].Contains(';') ? 2 : lines[0].Contains(',') ? 1 : lines[0].Trim().Contains(' ') ? 3 : 0;
        char Separator(int i) => i switch { 1 => ',', 2 => ';', 3 => ' ', _ => '\0' };
        string[] Cells(string l) => l.Split(separated == 3 ? new[] { ' ', '\t' } : new[] { '\t', separated == 0 ? '\t' : Separator(separated) }, separated == 3 ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None);
        bool Numbers(int i) => i < lines.Count && Cells(lines[i]).Any(c => double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
        int names = lines.Count < 2 || Numbers(0) ? 0 : !Numbers(1) && lines.Count > 2 ? 2 : 1;
        var what = Choice(names, "Data only", "Column names and data", "Column names, units and data");
        var separator = Choice(separated, "Tab", "Tab or comma", "Tab or semicolon", "Spaces");
        var rows = Choice(0, $"At row {row + 1}, over what is there", "At row 1, over what is there", "After the last row", "In new rows before the first");
        var columns = Choice(names > 0 && table.RowCount > 0 && column == 0 ? 1 : 0, $"At column {column + 1} ({(column < table.ColumnCount ? table.Heading(column).Name : "new")})", "At column 1", "After the last column");
        var first = new TextBox { Text = string.Join("\n", lines), IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Cascadia Code,Consolas,Monospace"), FontSize = 11.5, MaxHeight = 110 };
        AutomationProperties.SetName(first, "The first lines on the clipboard");
        return SmallDialog.Build("Paste Special", 520, "Paste", new (string, Control)[] { ("", first), ("Paste", what), ("Column separator", separator), ("Rows", rows), ("Columns", columns) }, () =>
        {
            int r = rows.SelectedIndex switch { 0 => row, 2 => table.RowCount, _ => 0 }, c = columns.SelectedIndex switch { 0 => column, 2 => table.ColumnCount, _ => 0 };
            int skipped = what.SelectedIndex;
            if (rows.SelectedIndex == 3) table.InsertRows(0, Math.Max(1, text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Length - skipped));
            table.PasteSpecial(r, c, text, (PastedHeadings)skipped, Separator(separator.SelectedIndex));
            accept();
        });
    }
}

/// <summary>EES's Alter Values: clears a column, or fills it with a series, a pattern or, in a Lookup table, an equation.</summary>
public static class AlterValuesDialog
{
    /// <param name="applied">Called after each change, for Apply leaves the window open.</param>
    public static Window For(GridTable table, int column, int first, int last, ITableHost? host, Action applied)
    {
        ComboBox Choice(params string[] items) => new() { ItemsSource = items, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        string Row(int r) => (r + 1).ToString(CultureInfo.InvariantCulture);
        var variable = Choice(Enumerable.Range(0, table.ColumnCount).Select(c => table.Heading(c).Name).ToArray());
        variable.SelectedIndex = column;
        TextBox from = new() { Text = Row(first), Width = 80 }, to = new() { Text = Row(last), Width = 80 };
        AutomationProperties.SetName(from, "First row");
        AutomationProperties.SetName(to, "Last row");
        bool lookup = table is LookupGrid;
        var how = lookup ? Choice("Set values", "Clear values", "Equation") : Choice("Set values", "Clear values");
        TextBox value = new() { Text = table.RowCount > first ? table.EditText(first, column) : "" }, second = new();
        var kind = Choice("Last (linear)", "Increment", "Multiplier", "Last (log)");
        var pattern = Choice("No pattern", "Repeat pattern every", "Apply pattern every");
        var every = new TextBox { Width = 60, Text = "5", IsEnabled = false };
        AutomationProperties.SetName(every, "Rows of the pattern");
        AutomationProperties.SetName(second, "Last value, increment or multiplier");
        var equation = new TextBox { Watermark = "5*#2", IsEnabled = false };
        pattern.SelectionChanged += (_, _) => every.IsEnabled = pattern.SelectedIndex > 0;
        how.SelectionChanged += (_, _) =>
        {
            foreach (Control c in new Control[] { value, second, kind, pattern }) c.IsEnabled = how.SelectedIndex == 0;
            every.IsEnabled = how.SelectedIndex == 0 && pattern.SelectedIndex > 0;
            equation.IsEnabled = how.SelectedIndex == 2;
        };
        static StackPanel Side(params Control[] items) { var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; p.Children.AddRange(items); return p; }
        static TextBlock Word(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

        void Accept()
        {
            int Whole(TextBox box, string what) => SmallDialog.Number(box.Text, what, host) is var n && n == Math.Round(n) && n is >= 1 and <= 1e6 ? (int)n : throw new FormatException($"{what} must be a whole number from 1 on.");
            int a = Whole(from, "First row") - 1, b = Whole(to, "Last row") - 1, c = variable.SelectedIndex;
            if (b < a) throw new FormatException("The last row comes before the first.");
            switch (how.SelectedIndex)
            {
                case 1: table.Clear(a, c, b, c); break;
                case 2:
                    if (b >= table.RowCount) table.InsertRows(table.RowCount, b + 1 - table.RowCount);
                    table.Fill(c, a, b, equation.Text ?? "", text => SmallDialog.Number(text, "The equation", host));
                    break;
                default:
                    // One value and nothing else fills the rows with it.
                    double start = SmallDialog.Number(value.Text, "First value", host);
                    bool same = string.IsNullOrWhiteSpace(second.Text);
                    table.Alter(c, a, b, start, same ? SeriesKind.Increment : (SeriesKind)kind.SelectedIndex, same ? 0 : SmallDialog.Number(second.Text, "The second value", host), (SeriesPattern)pattern.SelectedIndex, pattern.SelectedIndex > 0 ? Whole(every, "The rows of the pattern") : 0);
                    break;
            }
            applied();
        }

        var rows = new List<(string, Control)>
        {
            (table is ParametricGrid ? "Variable" : "Column", variable), ("Rows", Side(from, Word("to"), to)), ("", new Separator()), ("Action", how),
            ("First value", value), ("Then", new Grid { ColumnDefinitions = new ColumnDefinitions("150,8,*"), Children = { kind, second } }), ("Pattern", Side(pattern, every, Word("rows")))
        };
        Grid.SetColumn(second, 2);
        if (lookup) rows.Add(("Equation", equation));
        if (lookup) rows.Add(("", new TextBlock { Text = "#2 is column 2 in the same row, #2[5] in row 5, #2[#R-1] in the row above.", FontSize = 11, TextWrapping = TextWrapping.Wrap }));
        var window = SmallDialog.Build($"Alter values: {table.Name}", 460, rows, Accept, new Button { Content = "Apply" });
        window.Opened += (_, _) => { value.Focus(); value.SelectAll(); };
        return window;
    }
}

/// <summary>EES's New Parametric Table and Insert/Delete Vars: variables of the model on the left, those of the table on the right.</summary>
public static class VariableListDialog
{
    public static async Task<(string Name, int Runs, IReadOnlyList<string> Variables)?> Ask(Window owner, string title, IReadOnlyList<string> known, string? name, int? runs)
    {
        var nameBox = new TextBox { Text = name };
        var runsBox = new TextBox { Text = runs?.ToString(CultureInfo.InvariantCulture) };
        var left = new System.Collections.ObjectModel.ObservableCollection<string>(known);
        var right = new System.Collections.ObjectModel.ObservableCollection<string>();
        ListBox from = new() { ItemsSource = left, SelectionMode = SelectionMode.Multiple, Height = 220 }, to = new() { ItemsSource = right, SelectionMode = SelectionMode.Multiple, Height = 220 };
        AutomationProperties.SetName(from, "Variables of the model");
        AutomationProperties.SetName(to, "Variables in the table");
        void Move(ListBox source, System.Collections.ObjectModel.ObservableCollection<string> a, System.Collections.ObjectModel.ObservableCollection<string> b)
        {
            foreach (string item in source.SelectedItems!.Cast<string>().ToList()) { a.Remove(item); b.Add(item); }
        }
        Button add = new() { Content = "Add →", HorizontalAlignment = HorizontalAlignment.Stretch }, remove = new() { Content = "← Remove", HorizontalAlignment = HorizontalAlignment.Stretch };
        add.Click += (_, _) => Move(from, left, right);
        remove.Click += (_, _) => Move(to, right, left);
        from.DoubleTapped += (_, _) => Move(from, left, right);
        to.DoubleTapped += (_, _) => Move(to, right, left);
        // Ahead of the list, for which Space would choose just the current line.
        from.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Space) { Move(from, left, right); e.Handled = true; } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        to.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key is Key.Space or Key.Delete) { Move(to, right, left); e.Handled = true; } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var other = new TextBox { Watermark = "another name" };
        AutomationProperties.SetName(other, "Another variable");
        void AddTyped()
        {
            string typed = (other.Text ?? "").Trim();
            if (typed.Length > 0 && !right.Contains(typed, StringComparer.OrdinalIgnoreCase)) { right.Add(typed); if (left.FirstOrDefault(n => n.Equals(typed, StringComparison.OrdinalIgnoreCase)) is { } same) left.Remove(same); }
            other.Text = "";
        }
        var addTyped = new Button { Content = "Add name", HorizontalAlignment = HorizontalAlignment.Stretch };
        addTyped.Click += (_, _) => AddTyped();
        var middle = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0), Children = { add, remove, other, addTyped } };
        static DockPanel Titled(string text, Control list) { var label = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 4) }; DockPanel.SetDock(label, Dock.Top); return new DockPanel { Children = { label, list } }; }
        Control a = Titled("Variables of the model", from), b = Titled("In the table", to);
        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("*,130,*"), Children = { a, middle, b } };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(b, 2);
        int count = 0;
        var rows = new List<(string, Control)>();
        if (name != null) rows.Add(("Name", nameBox));
        if (runs != null) rows.Add(("Runs", runsBox));
        rows.Add(("", lists));
        var window = SmallDialog.Build(title, 560, rows, () =>
        {
            if (!string.IsNullOrWhiteSpace(other.Text)) AddTyped();
            if (right.Count == 0) throw new FormatException("Choose at least one variable.");
            if (runs != null && !(int.TryParse(runsBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count >= 1)) throw new FormatException("The number of runs must be 1 or more.");
        });
        window.Opened += (_, _) => { if (left.Count > 0) from.SelectedIndex = 0; if (from.ContainerFromIndex(0) is { } first) first.Focus(); else other.Focus(); };
        return await window.ShowDialog<bool>(owner) ? (nameBox.Text ?? "", count, right.ToList()) : null;
    }
}
