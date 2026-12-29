using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;

namespace LibreSolvE.GUI.Views;

/// <summary>What an item of a Diagram window says and how it looks. Only what the item has is asked for. The result is true after OK.</summary>
public sealed class DiagramItemDialog : Window
{
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _wrong = new() { [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ErrInk"), TextWrapping = TextWrapping.Wrap, IsVisible = false };

    public DiagramItemDialog(Diagram diagram, DiagramItem item, IReadOnlyList<EesVariableInfo> variables)
    {
        Title = "Diagram item";
        (Width, SizeToContent, CanResize, WindowStartupLocation) = (430, SizeToContent.Height, false, WindowStartupLocation.CenterOwner);
        bool shows = item.Kind is DiagramKind.Input or DiagramKind.Output, drawn = item.Kind is DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon or DiagramKind.Line;

        ComboBox? variable = null;
        var names = variables.Select(v => v.Name).ToList();
        if (shows)
        {
            // A new item shows the first variable that is not in the Diagram yet.
            int chosen = names.FindIndex(n => n.Equals(item.Variable, StringComparison.OrdinalIgnoreCase));
            if (chosen < 0) chosen = Math.Min(names.Count - 1, Math.Max(0, names.FindIndex(n => !diagram.Items.Any(i => n.Equals(i.Variable, StringComparison.OrdinalIgnoreCase)))));
            variable = new ComboBox { ItemsSource = names, SelectedIndex = chosen, HorizontalAlignment = HorizontalAlignment.Stretch };
            Row("Variable", variable);
        }
        TextBox? caption = item.Kind is DiagramKind.Text or DiagramKind.CheckBox or DiagramKind.RadioGroup || item.IsButton ? Row("Text", new TextBox { Text = item.Caption }) : null;
        TextBox? options = item.Kind is DiagramKind.Input or DiagramKind.RadioGroup ? Row(item.Kind == DiagramKind.Input ? "Choices, one on\neach line" : "Buttons, one on\neach line:\ntext//equations", new TextBox { Text = string.Join("\n", Diagram.OptionsOf(item)), AcceptsReturn = true, MinHeight = 54, MaxHeight = 140 }) : null;
        TextBox? off = null, on = null;
        if (item.Kind == DiagramKind.CheckBox && diagram.StatementsOf(item) is var (whenOff, whenOn))
        {
            off = Row("Equations when off", new TextBox { Text = whenOff, AcceptsReturn = true, MaxHeight = 110 });
            on = Row("Equations when on", new TextBox { Text = whenOn, AcceptsReturn = true, MaxHeight = 110 });
        }
        ComboBox? action = null;
        TextBox? table = null;
        if (item.Kind == DiagramKind.CalculateButton)
        {
            action = Row("Does", new ComboBox { ItemsSource = new[] { "Solve", "Solve Table", "Min/Max", "Min/Max Table", "Uncertainty Propagation", "Uncertainty Table", "Update Diagram", "Reset inputs", "Animation" }, SelectedIndex = (int)item.Action, HorizontalAlignment = HorizontalAlignment.Stretch });
            table = Row("Table number", new TextBox { Text = item.Number.ToString(CultureInfo.InvariantCulture) });
        }

        var r = item.Rect;
        TextBox Number(double value, string name) { var box = new TextBox { Text = value.ToString("0", CultureInfo.InvariantCulture), Width = 66 }; AutomationProperties.SetName(box, name); return box; }
        TextBox left = Number(r.Left, "Left"), top = Number(r.Top, "Top"), width = Number(r.Width, "Width"), height = Number(r.Height, "Height");
        Row("Left, top", Side(left, top));
        Row("Width, height", Side(width, height));

        TextBox? size = !drawn && item.Kind is not (DiagramKind.Picture or DiagramKind.Group or DiagramKind.FormattedText) && !item.IsButton ? Row("Letter size", Number(item.FontSize, "Letter size")) : null;
        bool styled = item.Kind is DiagramKind.Text or DiagramKind.Input or DiagramKind.Output;
        CheckBox Tick(string text, bool value) => new() { Content = text, IsChecked = value };
        CheckBox bold = Tick("Bold", item.IsBold), italic = Tick("Italic", item.IsItalic), withName = Tick("Name", item.ShowsName), withUnits = Tick("Units", item.ShowsUnits);
        if (styled) Row("Style", Side(bold, italic));
        if (shows) Row("Shows", Side(withName, withUnits));

        bool colored = styled || drawn;
        TextBox ink = new() { Text = item.Ink, Width = 90 }, back = new() { Text = item.Paper, Width = 90 };
        CheckBox filled = Tick("Filled", item.IsFilled), hidden = Tick("Hidden", item.IsHidden);
        AutomationProperties.SetName(back, "Fill colour");
        if (colored) Row(drawn ? "Line colour" : "Text colour", ink);
        if (colored && item.Kind != DiagramKind.Line) Row("Fill colour", Side(back, filled));
        ComboBox? line = drawn ? Row(item.Kind == DiagramKind.Line ? "Line" : "Outline", new ComboBox { ItemsSource = item.Kind == DiagramKind.Line ? LineTypes : AreaTypes, SelectedIndex = item.Kind == DiagramKind.Line ? Math.Clamp(item.LineType - 1, 0, 7) : item.LineType == -1 ? 4 : Math.Clamp(item.LineType - 1, 0, 3) }) : null;
        ComboBox? arrow = item.Kind == DiagramKind.Line ? new ComboBox { ItemsSource = new[] { "No arrow", "Filled arrow", "White arrow", "Open arrow" }, SelectedIndex = item.Arrow switch { 0 => 0, 1 or 3 => 1, 2 => 2, _ => 3 } } : null;
        CheckBox both = Tick("At both ends", item.HasBothArrows && item.Arrow > 0);
        if (arrow != null) { AutomationProperties.SetName(arrow, "Arrow"); Row("Arrow", Side(arrow, both)); }
        TextBox? corner = item.Kind == DiagramKind.Box ? Row("Round corners", Number(item.Corner, "Round corners")) : null;
        TextBox? angle = Diagram.CanTurn(item) && item.Kind != DiagramKind.Line ? Row("Angle in degrees", Number(Diagram.AngleOf(item), "Angle in degrees")) : null;
        Row("", hidden);
        _rows.Children.Add(_wrong);

        var ok = new Button { Content = "OK", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) =>
        {
            static double Value(TextBox box, string what) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : throw new ArgumentException($"{what} needs a number.");
            static uint ColorOf(TextBox box) => Color.TryParse(box.Text, out Color c) ? (uint)(c.R | c.G << 8 | c.B << 16) : throw new ArgumentException($"'{box.Text}' is not a colour. Write it as #RRGGBB.");
            try
            {
                if (variable is { SelectedIndex: < 0 }) throw new ArgumentException("There is no variable to show. Solve the model, or give it equations, first.");
                var place = new DiagramRect(Value(left, "Left"), Value(top, "Top"), Value(width, "Width"), Value(height, "Height"));
                var entries = options?.Text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                diagram.Set(item,
                    caption: caption != null && caption.Text != item.Caption ? caption.Text ?? "" : null,
                    variable: variable is { SelectedIndex: >= 0 } && names[variable.SelectedIndex] != item.Variable ? variables[variable.SelectedIndex] : null,
                    fontSize: size != null && Value(size, "Letter size") is var points && points != item.FontSize ? (int)points : null,
                    bold: styled ? bold.IsChecked : null, italic: styled ? italic.IsChecked : null,
                    textColor: colored ? ColorOf(ink) : null, backColor: colored && item.Kind != DiagramKind.Line ? ColorOf(back) : null, filled: colored && item.Kind != DiagramKind.Line ? filled.IsChecked : null,
                    withName: shows ? withName.IsChecked : null, withUnits: shows ? withUnits.IsChecked : null, hidden: hidden.IsChecked,
                    action: action != null ? (CalculateAction)action.SelectedIndex : null, table: table != null ? (int)Value(table, "Table number") : null,
                    options: entries != null && !entries.SequenceEqual(Diagram.OptionsOf(item)) ? entries : null, whenOff: off?.Text, whenOn: on?.Text,
                    lineType: line == null ? null : item.Kind != DiagramKind.Line && line.SelectedIndex == 4 ? -1 : line.SelectedIndex + 1,
                    arrow: arrow == null ? null : arrow.SelectedIndex switch { 0 => 0, 1 => item.Arrow == 3 ? 3 : 1, 2 => 2, _ => 4 }, bothEnds: arrow != null ? both.IsChecked : null,
                    corner: corner != null ? (int)Value(corner, "Round corners") : null, angle: angle != null ? Value(angle, "Angle in degrees") : null);
                if (place != r) diagram.Move(item, place);
                Close(true);
            }
            catch (ArgumentException wrong) { (_wrong.Text, _wrong.IsVisible) = (wrong.Message, true); }
        };
        Content = new StackPanel { Margin = new Thickness(16), Spacing = 14, Children = { _rows, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } } } };
        Opened += (_, _) => (caption ?? (Control?)variable ?? left).Focus();
    }

    private static readonly string[] LineTypes = { "Thin", "Thick", "Dotted", "Dashed", "Thick dotted", "Thick dashed", "Dash-dotted", "Thick dash-dotted" };
    private static readonly string[] AreaTypes = { "Thin", "Thick", "Dotted", "None", "Raised" };

    private static StackPanel Side(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.AddRange(controls);
        return panel;
    }

    private T Row<T>(string label, T control) where T : Control
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        if (!double.IsNaN(control.Width)) control.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        if (label.Length > 0 && control is not Panel) AutomationProperties.SetName(control, label.Replace("\n", " "));
        _rows.Children.Add(row);
        return control;
    }
}
