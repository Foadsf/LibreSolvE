using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LibreSolvE.Core;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>The Help Index: a list that narrows while you type, and what the chosen topic says.</summary>
public sealed class HelpWindow : Window
{
    private IReadOnlyList<HelpTopic> _all = Array.Empty<HelpTopic>();
    private readonly TextBox _word = new() { Watermark = "Search functions, directives, substances...", Margin = new Thickness(0, 0, 0, 8) };
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly TextBlock _name = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _group = new() { FontSize = 12 };
    private readonly SelectableTextBlock _usage = new() { FontFamily = new FontFamily("Cascadia Code,Consolas,Monospace"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
    private readonly Border _usageCard;
    private readonly Button _insert = new() { Content = "Insert into Equations", HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>Puts the usage of a topic into the equations.</summary>
    public Action<string>? Insert { get; set; }

    private readonly Button _file = new() { Content = "Open Help File", HorizontalAlignment = HorizontalAlignment.Left };

    public HelpWindow()
    {
        _file.Classes.Add("subtle");
        _file.Click += (_, _) => { if (_list.SelectedItem is HelpTopic { File: { } file }) Open(file); };
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ("Help Index", 760, 560, 480, 300, WindowStartupLocation.CenterOwner);
        Bind(BackgroundProperty, new DynamicResourceExtension("SurfaceBg"));
        _group.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted"));
        _usageCard = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9), Child = _usage };
        _usageCard.Bind(Border.BackgroundProperty, new DynamicResourceExtension("CardAltBg"));
        _insert.Classes.Add("subtle");
        AutomationProperties.SetName(_word, "Search");
        AutomationProperties.SetName(_list, "Topics");
        _list.ItemTemplate = new FuncDataTemplate<HelpTopic>((topic, _) =>
        {
            var group = new TextBlock { Text = topic?.Group, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            group.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted"));
            DockPanel.SetDock(group, Dock.Right);
            return new DockPanel { Children = { group, new TextBlock { Text = topic?.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) } } };
        });
        var left = new DockPanel { Width = 290, Margin = new Thickness(14, 14, 0, 14) };
        DockPanel.SetDock(_word, Dock.Top);
        left.Children.AddRange(new Control[] { _word, _list });
        DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel
        {
            Children =
            {
                left,
                new ScrollViewer { Margin = new Thickness(18, 14, 14, 14), Content = new StackPanel { Spacing = 10, Children = { new StackPanel { Children = { _name, _group } }, _usageCard, _text, _insert, _file } } }
            }
        };
        _word.TextChanged += (_, _) => Narrow();
        _word.KeyDown += (_, e) =>
        {
            if (e.Key is not (Avalonia.Input.Key.Down or Avalonia.Input.Key.Up) || _list.ItemCount == 0) return;
            _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (e.Key == Avalonia.Input.Key.Down ? 1 : -1), 0, _list.ItemCount - 1);
            e.Handled = true;
        };
        _list.SelectionChanged += (_, _) => ShowTopic();
        _insert.Click += (_, _) => { if (_list.SelectedItem is HelpTopic { Usage.Length: > 0 } topic) Insert?.Invoke(topic.Usage); };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
        Opened += (_, _) => { _word.Focus(); _word.SelectAll(); };
        Narrow();
    }

    /// <summary>Another model can have other libraries.</summary>
    public void Load(string? modelFolder) => _all = HelpTopics.All(modelFolder);

    /// <summary>Looks a word up; one that the index does not have shows the whole index.</summary>
    public void Search(string word)
    {
        _word.Text = HelpTopics.Find(_all, word).Any() ? word : word == HelpTopics.ExternalLibraries ? "Libraries" : "";
        Narrow();
    }

    private void Narrow()
    {
        _list.ItemsSource = HelpTopics.Find(_all, _word.Text ?? "").ToList();
        _list.SelectedIndex = _list.ItemCount > 0 ? 0 : -1;
        ShowTopic();
    }

    private void ShowTopic()
    {
        var topic = _list.SelectedItem as HelpTopic;
        (_name.Text, _group.Text, _usage.Text, _text.Text) = (topic?.Name ?? "Nothing found", topic?.Group, topic?.Usage, topic?.Text);
        _usageCard.IsVisible = _insert.IsVisible = topic is { Usage.Length: > 0 };
        _file.IsVisible = topic?.File != null;
    }

    /// <summary>Opens a page or a file with the program that the computer has for it.</summary>
    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception none) when (none is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException) { }
    }

    public static void About(Window owner)
    {
        TextBlock Line(string text, double size = 13, bool strong = false) => new() { Text = text, FontSize = size, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window
        {
            Title = "About LibreSolvE", Width = 420, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 10,
                Children =
                {
                    Line("LibreSolvE", 22, true), Line($"Version {LseEngine.Version}"),
                    Line("A free equation solver for engineers. It reads and writes the files of EES, the Engineering Equation Solver, and adds partial differential equations, dimensional analysis and more."),
                    Line("EES is a product of F-Chart Software, which has no part in LibreSolvE."), Line("github.com/Foadsf/LibreSolvE"), close
                }
            }
        };
        close.Click += (_, _) => window.Close();
        window.ShowDialog(owner);
    }
}

/// <summary>The Units List: the units of one kind, to put into the equations.</summary>
public static class UnitsDialog
{
    /// <summary>The chosen unit, or null.</summary>
    public static async System.Threading.Tasks.Task<string?> Ask(Window owner)
    {
        var kinds = Core.Units.DimensionalUnits.UnitsByKind();
        var kind = new ListBox { ItemsSource = kinds.Select(k => k.Kind).ToList(), SelectedIndex = 0, Height = 300 };
        var unit = new ListBox { Height = 300 };
        AutomationProperties.SetName(kind, "Quantity");
        AutomationProperties.SetName(unit, "Unit");
        void Fill() { unit.ItemsSource = kinds[Math.Max(0, kind.SelectedIndex)].Units; unit.SelectedIndex = 0; }
        kind.SelectionChanged += (_, _) => Fill();
        Fill();
        var both = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Children = { kind, unit } };
        Grid.SetColumn(unit, 2);
        string? chosen = null;
        var window = SmallDialog.Build("Units List", 440, "Insert", new (string, Control)[] { ("", both) }, () => chosen = unit.SelectedItem as string);
        unit.DoubleTapped += (_, _) => { chosen = unit.SelectedItem as string; window.Close(true); };
        await window.ShowDialog<bool>(owner);
        return chosen;
    }
}
