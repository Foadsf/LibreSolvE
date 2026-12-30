using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>EES's Constants window: a list to search, to put into the equations and to add one's own to.</summary>
public sealed class ConstantsWindow : Window
{
    private readonly TextBox _word = new() { Watermark = "Search names, descriptions, units..." };
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly ComboBox _system = new() { ItemsSource = new[] { "SI", "English" }, Width = 110 };
    private readonly TextBlock _said = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _change = new() { Content = "Change..." }, _remove = new() { Content = "Remove" };
    private readonly ColumnDefinitions _columns = new("130,140,120,*");
    private bool IsSi => _system.SelectedIndex == 0;

    /// <summary>Puts a name or a directive into the equations.</summary>
    public Action<string>? Insert { get; set; }

    public ConstantsWindow(bool si)
    {
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ("Constants", 820, 560, 560, 320, WindowStartupLocation.CenterOwner);
        Bind(BackgroundProperty, new DynamicResourceExtension("SurfaceBg"));
        AutomationProperties.SetName(_word, "Search");
        AutomationProperties.SetName(_list, "Constants");
        AutomationProperties.SetName(_system, "Unit system");
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        _said.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted"));
        _system.SelectedIndex = si ? 0 : 1;
        _list.ItemTemplate = new FuncDataTemplate<ConstantInfo>((c, _) => c == null ? null : Line(c.Name, c.Text ?? TextGridNumber(IsSi ? c.SiValue : c.EngValue), (IsSi ? c.SiUnit : c.EngUnit) is var u && u == "-" ? "" : u, c.Description, !VariableStore.IsStandardConstant(c.Name)));

        Button insert = new() { Content = "Insert into Equations", IsDefault = true }, add = new() { Content = "Add New Constant..." }, done = new() { Content = "Done", IsCancel = true };
        foreach (var b in new[] { add, _change, _remove, done }) b.Classes.Add("subtle");
        insert.Classes.Add("accent");
        insert.Click += (_, _) => InsertChosen();
        _list.DoubleTapped += (_, _) => InsertChosen();
        add.Click += (_, _) => Edit(null);
        _change.Click += (_, _) => { if (_list.SelectedItem is ConstantInfo c) Edit(c); };
        _remove.Click += (_, _) => { if (_list.SelectedItem is ConstantInfo c) Try(() => UserConstants.Remove(c.Name), $"{c.Name} is removed."); };
        done.Click += (_, _) => Close();
        _word.TextChanged += (_, _) => Fill();
        _system.SelectionChanged += (_, _) => Fill();
        _list.SelectionChanged += (_, _) => Choose();

        static Control At(Control c, Dock dock) { DockPanel.SetDock(c, dock); return c; }
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { At(_system, Dock.Right), new Border { Child = _word, Margin = new Thickness(0, 0, 8, 0) } } };
        var heading = new Border { Padding = new Thickness(12, 4), Child = Line("Name", "Value", "Units", "Description", false, true) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { insert, add, _change, _remove, done } };
        Content = new DockPanel
        {
            Margin = new Thickness(16),
            Children = { At(top, Dock.Top), At(new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { At(buttons, Dock.Right), _said } }, Dock.Bottom), At(heading, Dock.Top), _list }
        };
        Fill();
        Opened += (_, _) => _word.Focus();
        _word.KeyDown += (_, e) => { if (e.Key == Key.Down && _list.ItemCount > 0) { _list.SelectedIndex = Math.Max(0, _list.SelectedIndex); _list.Focus(); e.Handled = true; } };
    }

    private static string TextGridNumber(double v) => Core.Analysis.TextGrid.Number(v);

    private Grid Line(string name, string value, string units, string about, bool own, bool heading = false)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions(_columns.ToString()) };
        string[] texts = { name, value, units, about };
        for (int i = 0; i < texts.Length; i++)
        {
            var t = new TextBlock { Text = texts[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0), FontWeight = heading || i == 0 ? FontWeight.SemiBold : FontWeight.Normal };
            if (i == 1) t.TextAlignment = TextAlignment.Right;
            if (heading || i == 2) t.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted"));
            if (own && i == 3) t.Text = about.Length > 0 ? $"{about} (your own)" : "Your own";
            ToolTip.SetTip(t, i == 3 && texts[i].Length > 40 ? texts[i] : null);
            Grid.SetColumn(t, i);
            line.Children.Add(t);
        }
        return line;
    }

    private void Fill(string? choose = null)
    {
        choose ??= (_list.SelectedItem as ConstantInfo)?.Name;
        string[] words = (_word.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = VariableStore.AllConstants().Where(c => words.All(w => $"{c.Name} {c.Description} {c.SiUnit} {c.EngUnit} {c.Text}".Contains(w, StringComparison.OrdinalIgnoreCase))).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _list.ItemsSource = found;
        _list.SelectedIndex = found.Count == 0 ? -1 : Math.Max(0, found.FindIndex(c => c.Name == choose));
        if (_list.SelectedItem is { } chosen) _list.ScrollIntoView(chosen);
        _said.Text = $"{found.Count} constants";
        Choose();
    }

    private void Choose() => _change.IsEnabled = _remove.IsEnabled = _list.SelectedItem is ConstantInfo c && !VariableStore.IsStandardConstant(c.Name);

    private void InsertChosen() { if (_list.SelectedItem is ConstantInfo c) { Insert?.Invoke(c.Name); Close(); } }

    private void Try(Action change, string done)
    {
        try { change(); Fill(); _said.Text = done; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { _said.Text = ex.Message; }
    }

    private async void Edit(ConstantInfo? old)
    {
        TextBox name = new() { Text = old?.Name ?? "", Watermark = "k_steel#, or fluid#$ for a text", IsEnabled = old == null }, about = new() { Text = old?.Description ?? "" };
        TextBox si = new() { Text = old?.Text ?? (old == null ? "" : ModelFiles.Number(old.SiValue)) }, siUnit = new() { Text = old?.SiUnit ?? "", Watermark = "W/m-K" };
        TextBox english = new() { Text = old is { Text: null } && (old.EngValue != old.SiValue || old.EngUnit != old.SiUnit) ? ModelFiles.Number(old.EngValue) : "", Watermark = "the same" }, englishUnit = new() { Text = old?.EngUnit ?? "", Watermark = "Btu/hr-ft-F" };
        var where = new ComboBox { ItemsSource = new[] { "In all models on this computer", "In this model only ($Constant)" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = old == null };
        AutomationProperties.SetName(siUnit, "SI units");
        AutomationProperties.SetName(englishUnit, "English units");
        static Grid Pair(Control a, Control b) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Children = { a, b } }; Grid.SetColumn(b, 2); return g; }

        void Accept()
        {
            string n = (name.Text ?? "").Trim(), unit = (siUnit.Text ?? "").Trim().Trim('[', ']');
            ConstantInfo made;
            if (n.EndsWith('$')) made = new ConstantInfo(n, (about.Text ?? "").Trim(), double.NaN, "", double.NaN, "", (si.Text ?? "").Trim().Trim('\''));
            else
            {
                double value = SmallDialog.Number(si.Text, "The SI value", null);
                bool same = string.IsNullOrWhiteSpace(english.Text);
                made = new ConstantInfo(n, (about.Text ?? "").Trim(), value, unit, same ? value : SmallDialog.Number(english.Text, "The English value", null), same ? unit : (englishUnit.Text ?? "").Trim().Trim('[', ']'));
            }
            UserConstants.Check(made);
            if (where.SelectedIndex == 1) { Insert?.Invoke(UserConstants.Directive(made)); _said.Text = $"{made.Name} is in the equations."; return; }
            try { UserConstants.Add(made); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException(ex.Message); }
            _word.Text = "";
            Fill(made.Name);
            _said.Text = $"{made.Name} is kept.";
        }
        var dialog = SmallDialog.Build(old == null ? "Add new constant" : "Change constant", 480, new (string, Control)[]
        {
            ("Name", name), ("Description", about), ("SI value, or text", Pair(si, siUnit)), ("English value", Pair(english, englishUnit)), ("Known", where)
        }, Accept);
        await dialog.ShowDialog<bool>(this);
    }
}
