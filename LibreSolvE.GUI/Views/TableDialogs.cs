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
