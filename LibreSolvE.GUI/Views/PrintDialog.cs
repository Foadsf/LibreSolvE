using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Printing;

namespace LibreSolvE.GUI.Views;

/// <summary>Which windows to print, and where.</summary>
public sealed class PrintDialog : Window
{
    /// <summary>The parts that were chosen, or null when nothing is to be printed.</summary>
    public IReadOnlyList<string>? Parts { get; private set; }
    public PrinterSettings Settings { get; private set; }
    /// <summary>Whether the pages go into a file that is asked for next.</summary>
    public bool ToFile { get; private set; }
    /// <summary>Shows the pages of the chosen windows, upright or landscape, and says so in the dialog.</summary>
    public Action<IReadOnlyList<string>, bool, Action<string>>? Preview { get; set; }

    public PrintDialog(IReadOnlyList<(string Name, string Window)> parts, string? chosen, PrinterSettings settings, IReadOnlyList<string> printers)
    {
        Settings = settings;
        Title = "Print";
        (Width, SizeToContent, CanResize, WindowStartupLocation, ShowInTaskbar) = (420, SizeToContent.Height, false, WindowStartupLocation.CenterOwner, false);
        var ticks = parts.Select(p => new CheckBox { Content = p.Window, IsChecked = chosen == null ? p.Name is "Equ" or "Sol" : p.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase) }).ToList();
        var list = new StackPanel { Spacing = 2 };
        list.Children.AddRange(ticks);

        const string file = "PDF file...";
        var places = printers.Append(file).ToList();
        var printer = new ComboBox { ItemsSource = places, SelectedIndex = Math.Max(0, settings.Printer == null ? 0 : places.IndexOf(settings.Printer)), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(printer, "Printer");
        var landscape = new CheckBox { Content = "Landscape", IsChecked = settings.Landscape };
        var copies = new NumericUpDown { Value = settings.Copies, Minimum = 1, Maximum = 99, Increment = 1, FormatString = "0", Width = 120 };
        AutomationProperties.SetName(copies, "Copies");
        void Show() => copies.IsEnabled = (string?)printer.SelectedItem != file;
        printer.SelectionChanged += (_, _) => Show();
        Show();

        var print = new Button { Content = "Print", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var preview = new Button { Content = "Preview" };
        ToolTip.SetTip(preview, "The pages in your PDF viewer; nothing is printed");
        preview.Classes.Add("subtle");
        cancel.Classes.Add("subtle");
        print.Classes.Add("accent");
        var said = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        List<string> Chosen() => parts.Where((_, i) => ticks[i].IsChecked == true).Select(p => p.Name).ToList();
        preview.Click += (_, _) => { said.Text = "Preparing the pages..."; Preview?.Invoke(Chosen(), landscape.IsChecked == true, text => said.Text = text); };
        void Check() => preview.IsEnabled = print.IsEnabled = ticks.Any(t => t.IsChecked == true);
        foreach (var tick in ticks) tick.IsCheckedChanged += (_, _) => Check();
        Check();
        cancel.Click += (_, _) => Close();
        print.Click += (_, _) =>
        {
            Parts = Chosen();
            ToFile = (string?)printer.SelectedItem == file;
            Settings = new PrinterSettings(ToFile ? null : (string?)printer.SelectedItem, landscape.IsChecked == true, (int)(copies.Value ?? 1));
            Close();
        };

        static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                Label("Windows"), new ScrollViewer { MaxHeight = 260, Content = list },
                Label("Printer"), printer,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { landscape, new TextBlock { Text = "Copies", VerticalAlignment = VerticalAlignment.Center }, copies } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { said, preview, print, cancel } }
            }
        };
        Opened += (_, _) => preview.IsVisible = Preview != null;
        Opened += (_, _) => print.Focus(); // Enter on a check box would only change it
    }
}
