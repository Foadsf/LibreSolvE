using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>The windows of EES's Plots menu. They change the plots of the session; <c>applied</c> is called after every change.</summary>
public static class PlotDialogs
{
    private static ComboBox Choice(IEnumerable<string> items, int selected = 0) => new() { ItemsSource = items.ToList(), SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static T Named<T>(T control, string name) where T : Control { AutomationProperties.SetName(control, name); return control; }
    private static TextBox Box(string name, double width = 82, string text = "", string? hint = null) => Named(new TextBox { Text = text, Width = width, Watermark = hint, HorizontalAlignment = HorizontalAlignment.Left }, name);
    private static TextBlock Word(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
    private static StackPanel Side(params Control[] items) { var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; p.Children.AddRange(items); return p; }
    private static WrapPanel Wrap(params Control[] items) { var p = new WrapPanel(); foreach (var c in items) { c.Margin = new Thickness(0, 0, 14, 0); p.Children.Add(c); } return p; }
    private static string Text(double v) => double.IsFinite(v) ? v.ToString("G6", CultureInfo.InvariantCulture) : "";
    private static int Whole(TextBox box, string what, int otherwise) => string.IsNullOrWhiteSpace(box.Text) ? otherwise : int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 ? n : throw new FormatException($"{what} must be a whole number from 1 on.");
    private static double[] Numbers(TextBox box, ModelSession session) => (box.Text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(session.Scope.Number).ToArray();
    /// <summary>A Button for <see cref="SmallDialog"/> with something of its own to do.</summary>
    private static Button Does(string text, Action action) => new() { Content = text, Tag = action };

    /// <summary>Minimum, maximum and interval of an axis with its scale, grid lines and number format.</summary>
    private sealed class AxisFields
    {
        private readonly TextBox _min, _max, _step, _digits;
        private readonly CheckBox _log = new() { Content = "Log" }, _grid = new() { Content = "Grid lines" };
        private readonly ComboBox _format;
        public Control Limits { get; }
        public Control Look { get; }
        public Control More { get; }
        private readonly TextBox _ticks, _power, _angle;
        private readonly CheckBox _minorGrid = new() { Content = "Grid lines there too" }, _zero = new() { Content = "Zero line" };

        public AxisFields(string axis)
        {
            (_min, _max, _step, _digits) = (Box($"{axis} minimum", hint: "auto"), Box($"{axis} maximum", hint: "auto"), Box($"{axis} interval", hint: "auto"), Box($"{axis} decimals", 44, "2"));
            _format = Named(Choice(PlotAxis.Formats.Select(f => f.Name).ToArray()), $"{axis} number format");
            _format.Width = 170;
            Named(_log, $"{axis} logarithmic");
            Named(_grid, $"{axis} grid lines");
            _format.SelectionChanged += (_, _) => _digits.IsEnabled = _format.SelectedIndex >= 0 && PlotAxis.Formats[_format.SelectedIndex] is { Digits: null, Format: not (PlotNumberFormat.Automatic or PlotNumberFormat.Hidden) };
            _digits.IsEnabled = false;
            Limits = Side(_min, Word("to"), _max, Word("every"), _step);
            Look = Side(_log, _grid, _format, _digits);
            (_ticks, _power, _angle) = (Box($"{axis} small ticks between two numbers", 44, "1"), Box($"{axis} numbers divided by 10 to the power", 44, "0"), Box($"{axis} slope of the numbers in degrees", 44, "0"));
            _grid.IsCheckedChanged += (_, _) => _minorGrid.IsEnabled = _grid.IsChecked == true;
            _minorGrid.IsEnabled = false;
            More = new StackPanel { Spacing = 6, Children = { Side(_ticks, Word("small ticks between numbers"), _minorGrid), Side(Word("Numbers ×10^"), _power, Word("sloping"), _angle, Word("degrees"), _zero) } };
        }

        public PlotAxis Read(ModelSession session) => session.AxisOf(_min.Text, _max.Text, _step.Text, _log.IsChecked == true, _grid.IsChecked == true, PlotAxis.Formats[_format.SelectedIndex].Format, PlotAxis.Formats[_format.SelectedIndex].Digits ?? (int.TryParse(_digits.Text, out int d) ? d : 2));

        /// <summary>The rest of the axis, where <see cref="More"/> is shown.</summary>
        public PlotAxis ReadMore(PlotAxis axis) => axis with
        {
            MinorTicks = Signed(_ticks, "The number of small ticks", 1), MinorGrid = _minorGrid.IsChecked == true, ZeroLine = _zero.IsChecked == true,
            Power = Signed(_power, "The power of ten", 0), Angle = Signed(_angle, "The slope of the numbers", 0)
        };

        private static int Signed(TextBox box, string what, int otherwise) => string.IsNullOrWhiteSpace(box.Text) ? otherwise
            : int.TryParse(box.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : throw new FormatException($"{what} is a whole number.");

        public void Show(PlotAxis axis)
        {
            string Said(int n) => n.ToString(CultureInfo.InvariantCulture);
            (_ticks.Text, _power.Text, _angle.Text) = (Said(axis.MinorTicks), Said(axis.Power), Said(axis.Angle));
            (_minorGrid.IsChecked, _zero.IsChecked) = (axis.MinorGrid, axis.ZeroLine);
            (_min.Text, _max.Text, _step.Text) = (Text(axis.Min), Text(axis.Max), axis.Step == 0 ? "" : Text(Math.Abs(axis.Step)));
            (_log.IsChecked, _grid.IsChecked) = (axis.IsLog, axis.Grid);
            _format.SelectedIndex = axis.FormatIndex;
            _digits.Text = axis.Decimals.ToString(CultureInfo.InvariantCulture);
        }

        public void Clear() => _min.Text = _max.Text = _step.Text = "";
    }

    /// <summary>The table with the rows to take from it. <paramref name="changed"/> is called when another table is chosen.</summary>
    private sealed class TableFields
    {
        public IReadOnlyList<(string Word, string Caption, DataTable Table)> Tables { get; }
        private readonly ComboBox _table;
        private readonly TextBox _first = Box("First row", 64, "1"), _last = Box("Last row", 64);
        public Control Choice => _table;
        public Control Rows { get; }
        public string Word => Tables[_table.SelectedIndex].Word;
        public DataTable Table => Tables[_table.SelectedIndex].Table;
        /// <summary>0 for the last row when that is the end of the table, so that a table that grows is drawn to its end.</summary>
        public (int First, int Last) Range { get { int first = Whole(_first, "First row", 1), last = Whole(_last, "Last row", Table.Rows.Count); return (first, last >= Table.Rows.Count ? 0 : last); } }

        public TableFields(ModelSession session, Action changed)
        {
            Tables = session.PlottableTables();
            _table = PlotDialogs.Choice(Tables.Select(t => t.Caption));
            Rows = Side(_first, PlotDialogs.Word("to"), _last);
            _last.Text = Table.Rows.Count.ToString(CultureInfo.InvariantCulture);
            _table.SelectionChanged += (_, _) => { (_first.Text, _last.Text) = ("1", Table.Rows.Count.ToString(CultureInfo.InvariantCulture)); changed(); };
        }
    }

    private static ListBox Columns(string name, bool several = false) => Named(new ListBox { Height = 150, SelectionMode = several ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Single }, name);
    private static Control Titled(string title, Control list) { var label = new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 4) }; DockPanel.SetDock(label, Dock.Top); return new DockPanel { Children = { label, list } }; }
    private static Grid Halves(Control left, Control right) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Children = { left, right } }; Grid.SetColumn(right, 2); return g; }

    // ------------------------------------------------------------------ new plots and overlays

    /// <param name="over">The plot to draw over; null makes a new one.</param>
    public static Window NewPlot(ModelSession session, NewPlotKind kind, int? over, Action applied)
    {
        ListBox x = Columns("X axis"), y = Columns("Y axis", several: true);
        TableFields table = null!;
        var plots = Choice(session.Plots.Select(p => p.Name), over ?? 0);
        void Fill()
        {
            var names = table.Table.Columns.Select(c => c.Name).ToList();
            (x.ItemsSource, y.ItemsSource) = (names, names.ToList());
            (x.SelectedIndex, y.SelectedIndex) = ModelSession.ColumnsFor(table.Table, over == null ? null : session.Plots[plots.SelectedIndex]);
        }
        table = new TableFields(session, Fill);
        Fill();
        plots.SelectionChanged += (_, _) => Fill();
        TextBox name = new() { Text = session.NewPlotName() }, title = new();
        var line = Choice(SessionPlot.LineNames, 1);
        var symbol = Choice(SessionPlot.SymbolNames.Take(16));
        var color = Choice(SessionPlot.Colors.Prepend("Automatic"));
        var size = Box("Symbol size", 50, kind == NewPlotKind.Bars ? "20" : "8");
        CheckBox spline = new() { Content = "Spline fit" }, follows = new() { Content = "Automatic update", IsChecked = true }, legend = new() { Content = "Add legend item" }, labels = new() { Content = "Point labels" }, bars = new() { Content = "Error bars" };
        CheckBox right = new() { Content = "Right Y axis" }, top = new() { Content = "Top X axis" };
        ToolTip.SetTip(bars, "The propagated uncertainties, which the Uncertainty Table puts in the columns U_...");
        AxisFields xAxis = new("X"), yAxis = new("Y");
        foreach (Control c in new Control[] { line, symbol, color }) (c.Width, c.HorizontalAlignment) = (150, HorizontalAlignment.Left);

        void Accept()
        {
            var (first, last) = table.Range;
            if (x.SelectedItem is not string xName) throw new FormatException("Choose a variable for the X axis.");
            var chosen = y.SelectedItems!.Cast<string>().OrderBy(n => table.Table.IndexOf(n)).ToList();
            if (chosen.Count == 0) throw new FormatException("Choose at least one variable for the Y axis.");
            var curves = chosen.Select((v, i) => new CurveRequest(table.Word, xName, v)
            {
                FirstRow = first, LastRow = last, Line = line.SelectedIndex, Symbol = symbol.SelectedIndex, SymbolSize = Whole(size, "The size", 8), Color = color.SelectedIndex - 1, Smooth = spline.IsChecked == true, FollowsTable = follows.IsChecked == true,
                Legend = legend.IsChecked == true, PointLabels = labels.IsChecked == true, ErrorBars = bars.IsChecked == true, OnRightAxis = right.IsChecked == true, OnTopAxis = top.IsChecked == true
            }).ToList();
            if (over == null) session.NewPlot(new PlotRequest(curves) { Name = name.Text, Title = title.Text ?? "", Kind = kind, X = kind == NewPlotKind.Polar ? null : xAxis.Read(session), Y = yAxis.Read(session) });
            else foreach (var curve in curves) session.Overlay(session.Plots[plots.SelectedIndex], curve);
            applied();
        }

        var rows = new List<(string, Control)>();
        if (over == null) { rows.Add(("Tab name", name)); rows.Add(("Title", title)); } else rows.Add(("Plot", plots));
        rows.AddRange(new (string, Control)[] { ("Table", table.Choice), ("Rows", table.Rows), ("", Halves(Titled(kind == NewPlotKind.Polar ? "Angle" : "X axis", x), Titled(kind == NewPlotKind.Polar ? "Radius" : "Y axis: one or more", y))) });
        if (over == null)
        {
            if (kind != NewPlotKind.Polar) { rows.Add(("X scale", xAxis.Limits)); rows.Add(("", Indented(xAxis.Look))); }
            rows.Add((kind == NewPlotKind.Polar ? "Radius scale" : "Y scale", yAxis.Limits));
            rows.Add(("", Indented(yAxis.Look)));
        }
        if (kind != NewPlotKind.Bars) { rows.Add(("Line", line)); rows.Add(("Symbol", Side(symbol, Word("size"), size))); } else rows.Add(("Width of a bar", size));
        rows.Add(("Color", color));
        rows.Add(("", kind == NewPlotKind.Bars ? Wrap(follows, legend, labels, bars) : over != null ? Wrap(right, top, spline, follows, legend, labels, bars) : Wrap(spline, follows, legend, labels, bars)));
        string heading = over != null ? "Overlay plot" : kind switch { NewPlotKind.Bars => "New bar plot", NewPlotKind.Polar => "New polar plot", _ => "New X-Y plot" };
        var window = SmallDialog.Build(heading, 580, rows, Accept);
        window.Opened += (_, _) => { if (over == null) { name.Focus(); name.SelectAll(); } else x.Focus(); };
        return window;
    }

    private static Control Indented(Control c) { c.Margin = new Thickness(130, 0, 0, 0); return c; }

    public static Window NewSurface(ModelSession session, Action applied)
    {
        ComboBox x = Choice(Array.Empty<string>()), y = Choice(Array.Empty<string>()), z = Choice(Array.Empty<string>());
        TableFields table = null!;
        void Fill()
        {
            var names = table.Table.Columns.Select(c => c.Name).ToList();
            var all = new[] { x, y, z };
            for (int i = 0; i < 3; i++) { all[i].ItemsSource = names.ToList(); all[i].SelectedIndex = Math.Min(i, names.Count - 1); }
        }
        table = new TableFields(session, Fill);
        Fill();
        var name = new TextBox { Text = session.NewPlotName() };
        var kind = Choice(new[] { "Isometric lines and bands", "Gradient of colour", "Three-dimensional surface" });
        var resolution = Box("Grid points", 60, "40");
        AxisFields xAxis = new("X"), yAxis = new("Y"), zAxis = new("Z");
        void Accept()
        {
            var (first, last) = table.Range;
            (double, double)? Both(AxisFields axis, string what)
            {
                PlotAxis a = axis.Read(session);
                if (double.IsNaN(a.Min) != double.IsNaN(a.Max)) throw new FormatException($"Give both limits of {what}, or neither.");
                return a.IsUsable ? (Math.Min(a.Min, a.Max), Math.Max(a.Min, a.Max)) : null;
            }
            PlotAxis zs = zAxis.Read(session);
            double? Known(double v) => double.IsNaN(v) ? null : v;
            session.NewSurface(new SurfaceRequest(table.Word, (string)x.SelectedItem!, (string)y.SelectedItem!, (string)z.SelectedItem!)
            {
                Name = name.Text, Kind = new[] { SurfaceKind.Bands, SurfaceKind.Gradient, SurfaceKind.Surface }[kind.SelectedIndex], FirstRow = first, LastRow = last, Resolution = Whole(resolution, "The number of grid points", 40),
                XLimits = Both(xAxis, "X"), YLimits = Both(yAxis, "Y"), ZMin = Known(zs.Min), ZMax = Known(zs.Max), ZStep = zs.Step == 0 ? null : zs.Step
            });
            applied();
        }
        return SmallDialog.Build("New X-Y-Z plot", 560, new (string, Control)[]
        {
            ("Tab name", name), ("Table", table.Choice), ("Rows", table.Rows), ("X", x), ("X limits", xAxis.Limits), ("Y", y), ("Y limits", yAxis.Limits), ("Z", z), ("Contours", zAxis.Limits), ("Type", kind), ("Grid points", resolution)
        }, Accept);
    }

    public static Window NewPropertyPlot(ModelSession session, IReadOnlyList<string> fluids, string fluid, Action applied)
    {
        var units = session.Scope.Store.UnitSystem;
        var substance = new AutoCompleteBox { ItemsSource = fluids, Text = fluid, FilterMode = AutoCompleteFilterMode.ContainsOrdinal, MinimumPrefixLength = 0 };
        string[] types = PropertyChart.TypeNames.ToArray();
        var type = Choice(types.Select(PropertyChart.TitleOf).Append("Psychrometric chart"));
        CheckBox firstOn = new() { IsChecked = true }, secondOn = new(), quality = new() { Content = "Lines of quality", IsChecked = true }, mollier = new() { Content = "Mollier (h-w) chart", IsVisible = false };
        TextBox first = new(), second = new(), pressure = Box("Pressure", 100, Text(PropertyChart.Atmosphere(units)));
        TextBlock firstName = Word(""), secondName = Word("");
        Control Lines(CheckBox on, TextBlock label, TextBox values) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") }; g.Children.Add(Side(on, label)); Grid.SetColumn(values, 1); g.Children.Add(values); return g; }
        var pressureRow = Side(Word("Pressure"), pressure);
        void Suggest()
        {
            bool air = type.SelectedIndex == types.Length;
            (substance.IsEnabled, pressureRow.IsVisible, mollier.IsVisible, quality.IsVisible) = (!air, air, air, !air);
            var (a, av, b, bv) = air ? ("Wet bulb", units.IsSI ? new double[] { 5, 10, 15, 20, 25, 30 } : new double[] { 40, 50, 60, 70, 80, 90 }, "Volume", Array.Empty<double>()) : ("", Array.Empty<double>(), "", Array.Empty<double>());
            if (!air)
                try { (a, av, b, bv) = PropertyChart.Suggested(substance.Text ?? "", types[type.SelectedIndex], units); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return; } // not the name of a fluid yet
            (firstName.Text, secondName.Text) = (a, b);
            (first.Text, second.Text) = (string.Join(" ", av.Select(Text)), string.Join(" ", bv.Select(Text)));
            AutomationProperties.SetName(first, $"{a} values");
            AutomationProperties.SetName(second, $"{b} values");
            AutomationProperties.SetName(firstOn, $"Lines of constant {a}");
            AutomationProperties.SetName(secondOn, $"Lines of constant {b}");
        }
        substance.TextChanged += (_, _) => { if (fluids.Contains(substance.Text ?? "", StringComparer.OrdinalIgnoreCase)) Suggest(); };
        type.SelectionChanged += (_, _) => Suggest();
        Suggest();
        void Accept()
        {
            bool air = type.SelectedIndex == types.Length;
            string chosen = (substance.Text ?? "").Trim();
            if (!air && !fluids.Contains(chosen, StringComparer.OrdinalIgnoreCase)) throw new FormatException($"There is no fluid '{chosen}'.");
            session.NewPropertyPlot(air ? "AirH2O" : chosen, air ? "PSY" : types[type.SelectedIndex], firstOn.IsChecked == true ? Numbers(first, session) : Array.Empty<double>(), secondOn.IsChecked == true ? Numbers(second, session) : Array.Empty<double>(),
                quality.IsChecked == true, air ? session.Scope.Number(pressure.Text ?? "") : null, mollier.IsChecked == true);
            applied();
        }
        return SmallDialog.Build("Property plot", 540, new (string, Control)[]
        {
            ("Substance", substance), ("Coordinates", type), ("", new TextBlock { Text = "Lines on which a property is constant:", Margin = new Thickness(0, 6, 0, 0) }), ("", Lines(firstOn, firstName, first)), ("", Lines(secondOn, secondName, second)), ("", quality), ("", pressureRow), ("", mollier),
            ("", new TextBlock { Text = "Overlay Plot then puts the states of a cycle on it, for example T[i] over s[i] from the Arrays table.", TextWrapping = TextWrapping.Wrap, FontSize = 11 })
        }, Accept);
    }

    // ------------------------------------------------------------------ changes

    public static Window ModifyPlot(ModelSession session, int which, Action applied, IClipboard? clipboard)
    {
        var plots = Choice(session.Plots.Select(p => p.Name), which);
        var curves = Choice(Array.Empty<string>());
        ComboBox line = Choice(SessionPlot.LineNames), symbol = Choice(SessionPlot.SymbolNames), color = Choice(SessionPlot.Colors);
        TextBox size = Box("Symbol size", 60), every = Box("Points for one symbol", 50), caption = new(), title = new(), width = Box("Width", 70), height = Box("Height", 70);
        CheckBox spline = new() { Content = "Spline fit" }, right = new() { Content = "Right Y axis" }, top = new() { Content = "Top X axis" }, legend = new() { Content = "Legend" };
        CheckBox clockwise = new() { Content = "Clockwise" }, zeroTop = new() { Content = "0 at the top" }, radians = new() { Content = "Radians" };
        var angles = Wrap(clockwise, zeroTop, radians);
        SessionPlot Plot() => session.Plots[plots.SelectedIndex];
        bool filling = false;
        CurveLook? shown = null;
        string Describe(PlotSeries s, int i) => $"{i + 1}. {(s.Label.Length > 0 ? s.Label : "line")}{(s.XName.Length > 0 ? $" over {s.XName}" : "")}";
        void FillCurve()
        {
            if (filling) return;
            bool any = curves.SelectedIndex >= 0;
            foreach (Control c in new Control[] { line, symbol, color, size, every, caption, spline, right, top }) c.IsEnabled = any;
            shown = null;
            if (!any) return;
            shown = Plot().LookOf(curves.SelectedIndex);
            (line.SelectedIndex, symbol.SelectedIndex, color.SelectedIndex, size.Text, caption.Text) = (shown.Line, shown.Symbol, shown.Color, shown.SymbolSize.ToString(CultureInfo.InvariantCulture), shown.Caption);
            (spline.IsChecked, right.IsChecked, top.IsChecked) = (shown.Smooth, shown.OnRightAxis, shown.OnTopAxis);
            every.Text = shown.SymbolEvery.ToString(CultureInfo.InvariantCulture);
        }
        void FillPlot(int curve = 0)
        {
            filling = true;
            SessionPlot plot = Plot();
            curves.ItemsSource = plot.Data.IsThreeDimensional ? Array.Empty<string>() : plot.Data.Series.Select(Describe).ToList();
            curves.SelectedIndex = Math.Min(curve, curves.ItemCount - 1);
            (title.Text, legend.IsChecked) = (plot.Data.Settings.Title, plot.HasLegend);
            (width.Text, height.Text) = (plot.Size.Width.ToString(CultureInfo.InvariantCulture), plot.Size.Height.ToString(CultureInfo.InvariantCulture));
            var s = plot.Data.Settings;
            (angles.IsVisible, clockwise.IsChecked, zeroTop.IsChecked, radians.IsChecked) = (s.IsPolar, s.Clockwise, s.ZeroAtTop, s.XAxis is { IsUsable: true } x && Math.Abs(x.Max) <= 7);
            filling = false;
            FillCurve();
        }
        plots.SelectionChanged += (_, _) => FillPlot();
        curves.SelectionChanged += (_, _) => FillCurve();
        FillPlot();

        void Accept()
        {
            SessionPlot plot = Plot();
            var settings = plot.Data.Settings;
            if (shown != null)
                plot.ModifyCurve(curves.SelectedIndex, new CurveLook(line.SelectedIndex, symbol.SelectedIndex, Whole(size, "The size", 8), color.SelectedIndex, spline.IsChecked == true, right.IsChecked == true, top.IsChecked == true, caption.Text ?? "", Whole(every, "The number of points", 1)));
            if (width.Text != plot.Size.Width.ToString(CultureInfo.InvariantCulture) || height.Text != plot.Size.Height.ToString(CultureInfo.InvariantCulture)) plot.Resize(Whole(width, "The width", plot.Size.Width), Whole(height, "The height", plot.Size.Height));
            if ((title.Text ?? "") != settings.Title) plot.SetTitle(title.Text ?? "");
            if (legend.IsChecked != plot.HasLegend) plot.ShowLegend(legend.IsChecked == true);
            bool inRadians = settings.XAxis is { IsUsable: true } x && Math.Abs(x.Max) <= 7;
            if (settings.IsPolar && (clockwise.IsChecked, zeroTop.IsChecked, radians.IsChecked) != (settings.Clockwise, settings.ZeroAtTop, inRadians)) plot.SetAngles(clockwise.IsChecked == true, zeroTop.IsChecked == true, radians.IsChecked == true);
            FillPlot(curves.SelectedIndex);
            applied();
        }
        int Curve() => shown != null ? curves.SelectedIndex : throw new InvalidOperationException("This plot has no curves that can be changed.");
        void Delete() { int at = Curve(); Plot().RemoveCurve(at); FillPlot(Math.Max(0, at - 1)); applied(); }
        void Exchange() { Plot().ExchangeAxes(); FillPlot(curves.SelectedIndex); applied(); }
        var said = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        void Data() { var table = session.CurveToLookup(Plot(), Curve()); said.Text = $"The {table.Rows.Count} points are in the Lookup table '{table.Name}'."; applied(); }
        return SmallDialog.Build("Modify plot", 600, new (string, Control)[]
        {
            ("Plot", plots), ("Title", title), ("Size in pixels", Side(width, Word("by"), height, legend)), ("", angles), ("", new Separator()),
            ("Curve", curves), ("Legend text", caption), ("Line", line), ("Symbol", Halves(symbol, Side(Word("size"), size))), ("Show a symbol", Side(Word("every"), every, Word("points"))), ("Color", color), ("", Wrap(spline, right, top)), ("", said)
        }, Accept, Does("Delete Curve", Delete), Does("Get Data", Data), Does("Exchange X and Y", Exchange), new Button { Content = "Apply" });
    }

    private static readonly (PlotAxisName Axis, string Name)[] AxisNames = { (PlotAxisName.X, "X"), (PlotAxisName.Y, "Y"), (PlotAxisName.Right, "Right Y"), (PlotAxisName.Top, "Top X") };

    public static Window ModifyAxes(ModelSession session, int which, PlotAxisName? start, Action applied)
    {
        var plots = Choice(session.Plots.Select(p => p.Name), which);
        var axis = Choice(Array.Empty<string>());
        var fields = new AxisFields("Axis");
        TextBox heading = new(), numbers = Box("Size of the numbers", 60);
        SessionPlot Plot() => session.Plots[plots.SelectedIndex];
        var there = new List<PlotAxisName>();
        bool filling = false;
        void FillAxis()
        {
            if (filling || axis.SelectedIndex < 0) return;
            fields.Show(Plot().AxisOf(there[axis.SelectedIndex])!);
            heading.Text = Plot().HeadingOf(there[axis.SelectedIndex]);
            numbers.Text = Plot().Data.Settings.NumberSize.ToString(CultureInfo.InvariantCulture);
        }
        void FillPlot(PlotAxisName? wanted)
        {
            filling = true;
            there = AxisNames.Where(a => Plot().AxisOf(a.Axis) != null).Select(a => a.Axis).ToList();
            axis.ItemsSource = there.Select(a => Plot().Data.Settings.IsPolar ? a == PlotAxisName.X ? "Angle" : "Radius" : AxisNames.First(n => n.Axis == a).Name).ToList();
            axis.SelectedIndex = wanted is { } w ? Math.Max(0, there.IndexOf(w)) : 0;
            filling = false;
            FillAxis();
        }
        plots.SelectionChanged += (_, _) => FillPlot(null);
        axis.SelectionChanged += (_, _) => FillAxis();
        FillPlot(start);
        void Accept()
        {
            if (Plot().Data.IsThreeDimensional) throw new InvalidOperationException("The axes of a plot in three dimensions follow its data.");
            Plot().SetAxis(there[axis.SelectedIndex], fields.ReadMore(fields.Read(session)), heading.Text ?? "", Whole(numbers, "The size of the numbers", 13));
            applied();
            FillAxis();
        }
        return SmallDialog.Build("Modify axes", 640, new (string, Control)[]
        {
            ("Plot", plots), ("Axis", axis), ("Name", heading), ("Scale", fields.Limits), ("", Indented(fields.Look)), ("", Indented(fields.More)), ("Size of numbers", numbers),
            ("", new TextBlock { Text = "Empty limits are chosen from the data. A limit may be an expression with variables of the model.", FontSize = 11, TextWrapping = TextWrapping.Wrap })
        }, Accept, Does("Automatic Scale", fields.Clear), new Button { Content = "Apply" });
    }

    /// <summary>EES's list with a check box for every plot window.</summary>
    public static Window DeletePlots(ModelSession session, Action applied)
    {
        var boxes = session.Plots.Select(p => new CheckBox { Content = p.Name }).ToList();
        var list = new StackPanel { Spacing = 2 };
        list.Children.AddRange(boxes);
        void Set(bool on) { foreach (var b in boxes) b.IsChecked = on; }
        void Accept()
        {
            for (int i = boxes.Count - 1; i >= 0; i--) if (boxes[i].IsChecked == true) session.Plots.RemoveAt(i);
            applied();
        }
        return SmallDialog.Build("Delete plot windows", 400, "Delete", new (string, Control)[] { ("", new ScrollViewer { MaxHeight = 320, Content = list }) }, Accept, Does("All", () => Set(true)), Does("None", () => Set(false)));
    }

    // ------------------------------------------------------------------ fits

    private static readonly FontFamily Mono = new("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace");

    public static Window CurveFit(ModelSession session, int which, Action applied, IClipboard? clipboard)
    {
        var plots = Choice(session.Plots.Select(p => p.Name), which);
        var curves = Choice(Array.Empty<string>());
        TextBox first = Box("First point", 70, "1"), last = Box("Last point", 70), equation = new() { Text = "Y=a0+a1*exp(a2*X)", IsEnabled = false }, guesses = new() { Watermark = "a0=1, a1=2 (0..10)", IsEnabled = false };
        var form = Choice(Regression.Forms.Select(f => f.Form).Append("Enter an equation"));
        var result = Named(new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 150, FontFamily = Mono, FontSize = 12 }, "Fitted equation and statistics");
        CheckBox legend = new() { Content = "Plot legend", IsChecked = true }, copy = new() { Content = "Equation to clipboard" };
        SessionPlot Plot() => session.Plots[plots.SelectedIndex];
        CurveFitPlotResult? fit = null;
        void FillCurve()
        {
            fit = null;
            result.Text = "";
            if (curves.SelectedIndex >= 0) (first.Text, last.Text) = ("1", Plot().Data.Series[curves.SelectedIndex].XValues.Count.ToString(CultureInfo.InvariantCulture));
        }
        void FillPlot()
        {
            curves.ItemsSource = Plot().Data.IsThreeDimensional ? Array.Empty<string>() : Plot().Data.Series.Select((s, i) => $"{i + 1}. {s.Label} over {s.XName}").ToList();
            curves.SelectedIndex = curves.ItemCount > 0 ? 0 : -1;
            FillCurve();
        }
        plots.SelectionChanged += (_, _) => FillPlot();
        curves.SelectionChanged += (_, _) => FillCurve();
        form.SelectionChanged += (_, _) => { fit = null; equation.IsEnabled = guesses.IsEnabled = form.SelectedIndex == Regression.Forms.Count; };
        foreach (var box in new[] { first, last, equation, guesses }) box.TextChanged += (_, _) => fit = null;
        FillPlot();
        void Fit()
        {
            if (curves.SelectedIndex < 0) throw new InvalidOperationException("This plot has no points to fit a curve to.");
            PlotSeries s = Plot().Data.Series[curves.SelectedIndex];
            int a = Whole(first, "The first point", 1), b = Math.Min(Whole(last, "The last point", s.XValues.Count), s.XValues.Count);
            if (b <= a) throw new FormatException("The last point must come after the first.");
            var (xs, ys) = (s.XValues.GetRange(a - 1, b - a + 1), s.YValues.GetRange(a - 1, b - a + 1));
            var found = form.SelectedIndex < Regression.Forms.Count ? Regression.Fit(xs, ys, Regression.Forms[form.SelectedIndex].Word, s.XName, s.Name) : Regression.FitEquation(xs, ys, equation.Text ?? "", Regression.Guesses(guesses.Text ?? "", session.Scope), session.Scope);
            result.Text = found.Equation + "\n\n" + Regression.Statistics(found);
            fit = found;
        }
        void Accept()
        {
            if (fit == null) Fit();
            session.OverlayFit(Plot(), curves.SelectedIndex, fit!, legend.IsChecked == true);
            if (copy.IsChecked == true) _ = clipboard?.SetTextAsync(fit!.Equation);
            applied();
        }
        return SmallDialog.Build("Curve fit", 580, "Plot", new (string, Control)[]
        {
            ("Plot", plots), ("Data", curves), ("Points", Side(first, Word("to"), last)), ("Form", form), ("Equation", equation), ("Guesses (limits)", guesses), ("", result), ("", Wrap(legend, copy))
        }, Accept, Does("Fit", Fit));
    }

    /// <summary>EES's Linear Regression in the Tables menu: one variable as a sum of powers and products of others.</summary>
    public static Window LinearRegression(ModelSession session, IClipboard? clipboard)
    {
        ComboBox y = Choice(Array.Empty<string>());
        var x = Columns("Independent variables", several: true);
        TableFields table = null!;
        void Fill()
        {
            var names = table.Table.Columns.Select(c => c.Name).ToList();
            y.ItemsSource = names;
            x.ItemsSource = names.ToList();
            y.SelectedIndex = names.Count - 1;
            x.SelectedIndex = 0;
        }
        table = new TableFields(session, Fill);
        Fill();
        var order = Choice(Enumerable.Range(1, 6).Select(i => i.ToString(CultureInfo.InvariantCulture)));
        var products = new CheckBox { Content = "Products of the variables as well" };
        var result = Named(new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 170, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap }, "Fitted equation and statistics");
        RegressionResult? fit = null;
        void Fit()
        {
            var (first, last) = table.Range;
            var names = x.SelectedItems!.Cast<string>().OrderBy(n => table.Table.IndexOf(n)).ToList();
            fit = Regression.Linear(table.Table, (string)y.SelectedItem!, names, names.Select(_ => order.SelectedIndex + 1).ToList(), products.IsChecked == true, first, last);
            result.Text = fit.Equation + "\n\n" + Regression.Statistics(fit.Terms, fit.Rms, fit.Bias, fit.RSquared);
        }
        return SmallDialog.Build("Linear regression", 580, "Copy and Close", new (string, Control)[]
        {
            ("Table", table.Choice), ("Rows", table.Rows), ("Dependent", y), ("", Titled("Independent variables: one or more", x)), ("Highest power", order), ("", products), ("", result)
        }, () => { Fit(); _ = clipboard?.SetTextAsync(fit!.Equation); }, Does("Fit", Fit));
    }
}
