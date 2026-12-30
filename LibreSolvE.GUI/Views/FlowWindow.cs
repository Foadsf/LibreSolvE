using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>EES's Computational Flow window: the steps of the calculation on the left, the variables of the chosen step or equation on the right.</summary>
public sealed class FlowWindow : Window
{
    private readonly ComputationalFlow _flow;
    private readonly TreeView _tree = new();
    private readonly StackPanel _variables = new();
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) }, _residuals = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private static readonly FontFamily Mono = new("Cascadia Code,Consolas,DejaVu Sans Mono,Monospace");

    /// <param name="locate">Shows a line of the Equations window.</param>
    public FlowWindow(ComputationalFlow flow, Action<int> locate)
    {
        _flow = flow;
        (Title, Width, Height, WindowStartupLocation) = ("Computational Flow", 960, 560, WindowStartupLocation.CenterOwner);
        foreach (var step in flow.Steps)
        {
            var node = new TreeViewItem { Header = $"{step.Name}  ({step.Summary})", Tag = step, IsExpanded = step.Block is { Converged: false } || flow.Steps.Count == 1 };
            if (step.Block is { Converged: false }) { node.FontWeight = FontWeight.SemiBold; node[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrInk"); }
            foreach (var equation in step.Equations.Take(2000))
            {
                var leaf = new TreeViewItem { Header = new TextBlock { Text = equation.Text, FontFamily = Mono, FontSize = 12 }, Tag = equation };
                AutomationProperties.SetName(leaf, equation.Text);
                leaf.DoubleTapped += (_, e) => { locate(equation.Line); e.Handled = true; };
                leaf.KeyDown += (_, e) => { if (e.Key == Key.Enter) { locate(equation.Line); e.Handled = true; } };
                node.Items.Add(leaf);
            }
            _tree.Items.Add(node);
        }
        _tree.SelectionChanged += (_, _) => Show((_tree.SelectedItem as Control)?.Tag);
        AutomationProperties.SetName(_tree, "Steps of the calculation");
        var hint = new TextBlock { Text = "Double-click an equation to find it in the Equations window.", FontSize = 11, Margin = new Thickness(12, 6) };
        var side = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(_title, Dock.Top);
        DockPanel.SetDock(_residuals, Dock.Bottom);
        side.Children.AddRange(new Control[] { _title, _residuals, new ScrollViewer { Content = _variables, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } });
        var parts = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(side, 2);
        parts.Children.AddRange(new Control[] { _tree, splitter, side });
        var all = new DockPanel();
        DockPanel.SetDock(hint, Dock.Bottom);
        all.Children.AddRange(new Control[] { hint, parts });
        Content = all;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // A block that failed is what the user is here for.
        Opened += (_, _) => { _tree.SelectedItem = _tree.Items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is FlowStep { Block.Converged: false }) ?? _tree.Items.FirstOrDefault(); (_tree.SelectedItem as Control)?.Focus(); };
    }

    private void Show(object? chosen)
    {
        var step = chosen as FlowStep ?? _flow.Steps.FirstOrDefault(s => chosen is FlowEquation e && s.Equations.Contains(e));
        if (step == null) return;
        _title.Text = chosen is FlowEquation one ? one.Text : $"{step.Name}: {step.Summary}";
        IReadOnlyList<string> names = chosen is FlowEquation equation ? equation.Variables : step.Variables;
        _variables.Children.Clear();
        Row("Variable", "Determined in", "Value", "Units", bold: true, own: false);
        foreach (var v in names.Take(1000).Select(_flow.Variable)) Row(v.Name, v.Origin, v.Value, v.Unit, bold: false, own: step.Determines.Contains(v.Name, StringComparer.OrdinalIgnoreCase));
        _residuals.Text = chosen is FlowEquation { Residual: { } residual } e2 ? $"Absolute residual {residual:E2}, relative residual {e2.Relative:E2}" : step.Block is { } block ? $"{block.Method}, largest residual {block.MaxResidual:E2}{(block.Warning is { Length: > 0 } w ? "\n" + w : "")}" : "";
    }

    /// <param name="own">The value is determined in the chosen step.</param>
    private void Row(string name, string origin, string value, string unit, bool bold, bool own)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("120,110,120,*"), Margin = new Thickness(0, 2) };
        void Put(int column, string text, bool accent = false)
        {
            var cell = new TextBlock { Text = text, FontFamily = Mono, FontSize = 12, FontWeight = bold || accent ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
            if (accent) cell[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrInk");
            Grid.SetColumn(cell, column);
            row.Children.Add(cell);
        }
        Put(0, name); Put(1, origin, own); Put(2, value); Put(3, unit);
        _variables.Children.Add(row);
    }
}

/// <summary>EES's Array Editor: the values of an array in a grid, written back as equations of the main program.</summary>
public sealed class ArrayEditorDialog : Window, ITableHost
{
    /// <summary>The equations with the array, after OK.</summary>
    public string Source { get; private set; }
    public IReadOnlyList<string> VariableNames => _model.VariableNames;
    private readonly ITableHost _model;
    private readonly TextBlock _wrong = new() { [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrInk"), TextWrapping = TextWrapping.Wrap };
    private readonly NumericUpDown _rows = Count("Rows", 100_000), _columns = Count("Columns", 1000);
    private readonly TableGrid _grid = new() { MinHeight = 260 };
    private readonly string _source;
    private bool _showing;

    private static NumericUpDown Count(string name, int most) { var n = new NumericUpDown { Minimum = 1, Maximum = most, Increment = 1, FormatString = "0", Width = 120, Value = 1 }; AutomationProperties.SetName(n, name); return n; }

    public ArrayEditorDialog(string source, ITableHost model)
    {
        (_source, Source, _model) = (source, source, model);
        (Title, Width, Height, WindowStartupLocation, ShowInTaskbar) = ("Array Editor", 620, 480, WindowStartupLocation.CenterOwner, false);
        var names = ArrayGrid.NamesIn(source);
        var name = new AutoCompleteBox { ItemsSource = names, Text = names.FirstOrDefault() ?? "", Watermark = "Enter array name", Width = 160, MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.StartsWith };
        AutomationProperties.SetName(name, "Array");
        void Open()
        {
            _wrong.Text = "";
            if (string.IsNullOrWhiteSpace(name.Text)) { _grid.Table = null; return; }
            try { _grid.Table = ArrayGrid.Of(_source, name.Text); }
            catch (FormatException ex) { _grid.Table = null; _wrong.Text = ex.Message; }
            Counts();
        }
        name.TextChanged += (_, _) => Open();
        _rows.ValueChanged += (_, _) => Resize();
        _columns.ValueChanged += (_, _) => Resize();
        _grid.Host = this;

        Button ok = new() { Content = "OK" }, cancel = new() { Content = "Cancel", IsCancel = true }, copy = new() { Content = "Copy all" }, paste = new() { Content = "Paste" };
        copy.Click += (_, _) => { _grid.Edit("SelectAll"); _grid.Edit("Copy"); };
        paste.Click += (_, _) => _grid.Edit("Paste");
        cancel.Click += (_, _) => Close(false);
        ok.Click += (_, _) =>
        {
            _grid.Commit();
            if (_grid.Table is not ArrayGrid array) { _wrong.Text = "Give the array a name."; return; }
            Source = array.WriteInto(_source);
            Close(true);
        };
        static TextBlock Word(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (Control c in new Control[] { Word("Array"), name, Word("Rows"), _rows, Word("Columns"), _columns }) { c.Margin = new Thickness(0, 0, 8, 4); top.Children.Add(c); }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { copy, paste, ok, cancel } };
        var all = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_wrong, Dock.Bottom);
        all.Children.AddRange(new Control[] { top, buttons, _wrong, _grid });
        Content = all;
        Opened += (_, _) => { Open(); name.Focus(); };
    }

    private void Counts()
    {
        _showing = true;
        if (_grid.Table is { } t) (_rows.Value, _columns.Value) = (Math.Max(1, t.RowCount), Math.Max(1, t.ColumnCount));
        _showing = false;
    }

    private void Resize()
    {
        if (_showing || _grid.Table is not { } t || _rows.Value is not { } rows || _columns.Value is not { } columns) return;
        if (rows > t.RowCount) t.InsertRows(t.RowCount, (int)rows - t.RowCount); else if (rows < t.RowCount) t.DeleteRows((int)rows, t.RowCount - (int)rows);
        while (t.ColumnCount < columns) t.InsertColumn(t.ColumnCount, "");
        while (t.ColumnCount > columns) t.DeleteColumn(t.ColumnCount - 1);
        _grid.Refresh();
    }

    public double Evaluate(string expression) => _model.Evaluate(expression);
    public void TableChanged(GridTable table) => Counts();
    public void Report(string message) => _wrong.Text = message;
}
