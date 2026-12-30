using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Printing;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Session;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>EES's Plots menu, and Linear Regression of the Tables menu.</summary>
internal sealed partial class WorkbenchWindow
{
    // ----- A form with typed fields, choices and ticks -----

    private sealed class Field
    {
        public required string Label { get; init; }
        public string Text { get; set; } = "";
        public IReadOnlyList<string>? Options { get; init; }
        public bool Several { get; init; }
        public List<int> Chosen { get; set; } = new();
        public bool IsTick { get; init; }
        public bool On { get; set; }
        public int Index => Chosen.Count > 0 ? Chosen[0] : -1;
        public string Shown => Options == null ? Text : Chosen.Count == 0 ? "none" : string.Join(", ", Chosen.Select(i => Options[i]));

        public static Field Typed(string label, string text = "") => new() { Label = label, Text = text };
        public static Field Pick(string label, IEnumerable<string> options, int chosen = 0) => new() { Label = label, Options = options.ToList(), Chosen = { chosen } };
        public static Field Marks(string label, IEnumerable<string> options, params int[] chosen) => new() { Label = label, Options = options.ToList(), Several = true, Chosen = chosen.ToList() };
        public static Field Tick(string label, bool on = false) => new() { Label = label, IsTick = true, On = on };
    }

    /// <summary>Asks until <paramref name="accept"/> takes the entries; it returns false to show the form once more.</summary>
    private static void Form(string title, string okText, IReadOnlyList<Field> fields, Func<bool> accept)
    {
        var rows = fields.Where(f => !f.IsTick).ToList();
        var ticks = fields.Where(f => f.IsTick).ToList();
        int labels = rows.Count == 0 ? 2 : rows.Max(f => f.Label.Length) + 4, tickWidth = ticks.Count == 0 ? 1 : ticks.Max(t => t.Label.Length) + 5, perRow = Math.Max(1, 72 / tickWidth);
        while (true)
        {
            var dialog = new Dialog(title, 78, rows.Count + (ticks.Count + perRow - 1) / perRow + 5);
            var reads = new List<Action>();
            for (int i = 0; i < rows.Count; i++)
            {
                Field field = rows[i];
                dialog.Add(new Label(field.Label + ":") { X = 2, Y = i });
                if (field.Options == null)
                {
                    var input = new TextField(field.Text) { X = labels, Y = i, Width = Dim.Fill(2) };
                    input.Enter += _ => input.SelectAll();
                    reads.Add(() => field.Text = input.Text.ToString()!.Trim());
                    dialog.Add(input);
                    continue;
                }
                string Face() { string s = field.Shown; int room = 78 - labels - 10; return (s.Length > room ? s[..(room - 1)] + "…" : s) + " ▾"; }
                // HotKeySpecifier: an underscore in the name of a variable is no key.
                var button = new Button { X = labels, Y = i, HotKeySpecifier = '\uffff', Text = Face() };
                button.Clicked += () =>
                {
                    if (field.Several) { if (Mark(field.Label, field.Options, field.Chosen) is { } marked) field.Chosen = marked; }
                    else if (Choose(field.Label, field.Options, "OK", Math.Max(0, field.Index)) is int at) field.Chosen = new List<int> { at };
                    button.Text = Face();
                };
                dialog.Add(button);
            }
            for (int i = 0; i < ticks.Count; i++)
            {
                Field tick = ticks[i];
                var box = new CheckBox(tick.Label, tick.On) { X = 2 + i % perRow * tickWidth, Y = rows.Count + i / perRow };
                box.Toggled += _ => tick.On = box.Checked;
                dialog.Add(box);
            }
            bool accepted = false;
            Button ok = new(okText, true), cancel = new("Cancel");
            ok.Clicked += () => { foreach (var read in reads) read(); accepted = true; Application.RequestStop(); };
            cancel.Clicked += () => Application.RequestStop();
            dialog.AddButton(ok);
            dialog.AddButton(cancel);
            Application.Run(dialog);
            if (!accepted) return;
            try { if (accept()) return; }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or KeyNotFoundException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidDataException) { MessageBox.ErrorQuery(title, Wrap(ex.Message, 60), "OK"); }
        }
    }

    /// <summary>Marks any number of lines with Space; null after Cancel.</summary>
    private static List<int>? Mark(string title, IReadOnlyList<string> lines, IReadOnlyList<int> marked, string button = "OK")
    {
        List<int>? result = null;
        var dialog = new Dialog(title + " (Space marks)", 60, Math.Clamp(lines.Count, 3, 14) + 5);
        var list = new ListView(lines.ToList()) { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(2), AllowsMarking = true, AllowsMultipleSelection = true };
        foreach (int i in marked) list.Source.SetMark(i, true);
        if (marked.Count > 0) list.SelectedItem = marked[0];
        Button ok = new(button, true), cancel = new("Cancel");
        ok.Clicked += () => { result = Enumerable.Range(0, lines.Count).Where(i => list.Source.IsMarked(i)).ToList(); Application.RequestStop(); };
        cancel.Clicked += () => Application.RequestStop();
        dialog.Add(list);
        dialog.AddButton(ok);
        dialog.AddButton(cancel);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
        return result;
    }

    // ----- What the commands need first -----

    /// <summary>Brings the plots up to date, solving first when the command needs results that are not there yet.</summary>
    private void WithPlots(bool needsTable, Action<ModelSession> run)
    {
        string said = _banner.Text.ToString()!.Trim();
        WithSession("Plots", session =>
        {
            LseSolved? solved = needsTable && session.Solution is not { Succeeded: true } && !string.IsNullOrWhiteSpace(session.Document.EquationsText) ? new LseSolved(session.Solve()) : null;
            session.RefreshPlots();
            return solved;
        }, solved =>
        {
            Banner(said);
            if (solved != null)
            {
                ShowResult(solved.Result);
                if (!solved.Result.Succeeded) return;
            }
            Attempt("Plots", () => run(_session!));
        });
    }

    private sealed record LseSolved(LibreSolvE.Core.LseExecutionResult Result);

    private void OnPlottable(Action<ModelSession, string, DataTable> run) => WithPlots(true, session =>
    {
        var tables = session.PlottableTables();
        if (tables.Count == 0) { MessageBox.Query("Plots", "There is no table with values yet. Solve a Parametric Table,\nfill a Lookup table, or use array variables such as T[1].", "OK"); return; }
        if ((tables.Count == 1 ? 0 : Choose("Table", tables.Select(t => t.Caption).ToList(), "OK")) is int i) run(session, tables[i].Word, tables[i].Table);
    });

    private void OnPlot(Action<ModelSession, SessionPlot> run) => WithPlots(false, session => { if (PickPlot(session) is { } plot) run(session, plot); });

    private static SessionPlot? PickPlot(ModelSession session)
    {
        if (session.Plots.Count == 0) { MessageBox.Query("Plots", "There is no plot window yet.\nNew X-Y Plot or Property Plot in the Plots menu makes one.", "OK"); return null; }
        return (session.Plots.Count == 1 ? 0 : Choose("Plot", session.Plots.Select(p => p.Name).ToList(), "OK", session.Plots.Count - 1)) is int i ? session.Plots[i] : null;
    }

    private static int? PickCurve(SessionPlot plot, string title)
    {
        if (plot.Data.IsThreeDimensional || plot.Data.Series.Count == 0) throw new InvalidOperationException("This plot has no curves.");
        return plot.Data.Series.Count == 1 ? 0 : Choose(title, plot.Data.Series.Select((s, i) => $"{i + 1}. {(s.Label.Length > 0 ? s.Label : "line")}{(s.XName.Length > 0 ? $" over {s.XName}" : "")}").ToList(), "OK");
    }

    private bool PlotsChanged(ModelSession session)
    {
        _tablesChanged = true;
        RenderPlots(_lastResult, _plottedSweep);
        ShowTab(_plotView);
        Banner((session.Plots.Count == 1 ? "1 plot window" : $"{session.Plots.Count} plot windows") + (_editorFrame.Visible ? "" : " | Ctrl+E shows the equations again"));
        return true;
    }

    // ----- Entries -----

    private static string Short(double v) => double.IsFinite(v) ? v.ToString("G6", CultureInfo.InvariantCulture) : "";

    private static int Count(string text, string what, int otherwise) => text.Length == 0 ? otherwise : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 ? n : throw new FormatException($"{what} must be a whole number from 1 on.");

    /// <summary>"2 to 10", where the end may be left out. The last is 0 when it is the end, so that a table that grows is drawn to its end.</summary>
    private static (int First, int Last) RowsOf(string text, int count)
    {
        if (text.Length == 0) return (1, 0);
        var m = Regex.Match(text, @"^(\d+)(?:\s*(?:to|-|\.\.)\s*(\d+)?)?$", RegexOptions.IgnoreCase);
        if (!m.Success) throw new FormatException($"'{text}' are no rows. Write for example 1 to {count}.");
        int first = Count(m.Groups[1].Value, "The first row", 1), last = Count(m.Groups[2].Value, "The last row", count);
        return (first, last >= count ? 0 : last);
    }

    private const string ScaleHint = " (from to every, log grid)";

    /// <summary>"0 100 20 log grid": limits and interval, each of which may be an expression without spaces, and words.</summary>
    private static PlotAxis AxisOf(ModelSession session, string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool Has(string word) => words.RemoveAll(w => w.Equals(word, StringComparison.OrdinalIgnoreCase)) > 0;
        bool log = Has("log"), grid = Has("grid");
        Has("to");
        Has("every");
        if (words.Count is 1 or > 3) throw new FormatException("Give the two ends of the scale and, if you like, the interval: 0 100 20.");
        string? At(int i) => i < words.Count && !words[i].Equals("auto", StringComparison.OrdinalIgnoreCase) ? words[i] : null;
        return session.AxisOf(At(0), At(1), At(2), log, grid);
    }

    // ----- New plots -----

    private void NewPlot(NewPlotKind kind, bool overlay = false) => OnPlottable((session, word, table) =>
    {
        SessionPlot? over = null;
        if (overlay && (over = PickPlot(session)) == null) return;
        var names = table.Columns.Select(c => c.Name).ToList();
        var (x0, y0) = ModelSession.ColumnsFor(table, over);
        bool polar = kind == NewPlotKind.Polar, bars = kind == NewPlotKind.Bars;
        Field name = Field.Typed("Tab name", session.NewPlotName()), title = Field.Typed("Title"), rows = Field.Typed("Rows", $"1 to {table.Rows.Count}");
        Field x = Field.Pick(polar ? "Angle" : "X axis", names, x0), y = Field.Marks(polar ? "Radius" : "Y axis", names, y0);
        Field xScale = Field.Typed("X scale" + ScaleHint), yScale = Field.Typed((polar ? "Radius" : "Y") + " scale" + (polar ? ScaleHint : ""));
        Field line = Field.Pick("Line", SessionPlot.LineNames, 1), symbol = Field.Pick("Symbol", SessionPlot.SymbolNames.Take(16)), size = Field.Typed(bars ? "Width of a bar" : "Symbol size", bars ? "20" : "8"), color = Field.Pick("Color", SessionPlot.Colors.Prepend("Automatic"));
        Field right = Field.Tick("Right Y axis"), top = Field.Tick("Top X axis"), spline = Field.Tick("Spline fit"), follows = Field.Tick("Automatic update", true), legend = Field.Tick("Legend item"), labels = Field.Tick("Point labels"), errors = Field.Tick("Error bars");
        var fields = new List<Field>();
        if (over == null) fields.AddRange(new[] { name, title });
        fields.AddRange(new[] { rows, x, y });
        if (over == null) { if (!polar) fields.Add(xScale); fields.Add(yScale); }
        if (!bars) fields.AddRange(new[] { line, symbol });
        fields.AddRange(new[] { size, color });
        if (over != null) fields.AddRange(new[] { right, top });
        if (!bars) fields.Add(spline);
        fields.AddRange(new[] { follows, legend, labels, errors });
        Form(over != null ? $"Overlay {over.Name}" : bars ? "New Bar Plot" : polar ? "New Polar Plot" : "New X-Y Plot", "OK", fields, () =>
        {
            var (first, last) = RowsOf(rows.Text, table.Rows.Count);
            if (y.Chosen.Count == 0) throw new FormatException("Mark at least one variable for the Y axis.");
            var curves = y.Chosen.Select(c => new CurveRequest(word, names[x.Index], names[c])
            {
                FirstRow = first, LastRow = last, Line = line.Index, Symbol = symbol.Index, SymbolSize = Count(size.Text, "The size", 8), Color = color.Index - 1, Smooth = spline.On, FollowsTable = follows.On,
                Legend = legend.On, PointLabels = labels.On, ErrorBars = errors.On, OnRightAxis = right.On, OnTopAxis = top.On
            }).ToList();
            if (over == null) session.NewPlot(new PlotRequest(curves) { Name = name.Text, Title = title.Text, Kind = kind, X = polar ? null : AxisOf(session, xScale.Text), Y = AxisOf(session, yScale.Text) });
            else foreach (var curve in curves) session.Overlay(over, curve);
            return PlotsChanged(session);
        });
    });

    private void NewSurfacePlot() => OnPlottable((session, word, table) =>
    {
        var names = table.Columns.Select(c => c.Name).ToList();
        int Nth(int i) => Math.Min(i, names.Count - 1);
        Field name = Field.Typed("Tab name", session.NewPlotName()), rows = Field.Typed("Rows", $"1 to {table.Rows.Count}"), x = Field.Pick("X", names, Nth(0)), y = Field.Pick("Y", names, Nth(1)), z = Field.Pick("Z", names, Nth(2));
        Field xs = Field.Typed("X limits (from to)"), ys = Field.Typed("Y limits (from to)"), zs = Field.Typed("Contours (from to every)"), points = Field.Typed("Grid points", "40");
        Field kind = Field.Pick("Type", new[] { "Isometric lines and bands", "Gradient of colour", "Three-dimensional surface" });
        Form("New X-Y-Z Plot", "OK", new[] { name, rows, x, xs, y, ys, z, zs, kind, points }, () =>
        {
            var (first, last) = RowsOf(rows.Text, table.Rows.Count);
            (double, double)? Limits(Field f) => AxisOf(session, f.Text) is { IsUsable: true } a ? (Math.Min(a.Min, a.Max), Math.Max(a.Min, a.Max)) : null;
            PlotAxis levels = AxisOf(session, zs.Text);
            session.NewSurface(new SurfaceRequest(word, names[x.Index], names[y.Index], names[z.Index])
            {
                Name = name.Text, Kind = new[] { SurfaceKind.Bands, SurfaceKind.Gradient, SurfaceKind.Surface }[kind.Index], FirstRow = first, LastRow = last, Resolution = Count(points.Text, "The number of grid points", 40),
                XLimits = Limits(xs), YLimits = Limits(ys), ZMin = double.IsNaN(levels.Min) ? null : levels.Min, ZMax = double.IsNaN(levels.Max) ? null : levels.Max, ZStep = levels.Step == 0 ? null : levels.Step
            });
            return PlotsChanged(session);
        });
    });

    private void NewPropertyPlot() => WithPlots(false, session =>
    {
        var units = session.Scope.Store.UnitSystem;
        string[] types = PropertyChart.TypeNames.ToArray();
        Field fluid = Field.Typed("Substance", PropertyChart.FluidOf(Source) ?? "Water"), type = Field.Pick("Coordinates", types.Select(PropertyChart.TitleOf).Append("Psychrometric chart"));
        Form("Property Plot", "Next", new[] { fluid, type }, () =>
        {
            bool air = type.Index == types.Length;
            string chosen = ThermophysicalProperties.SupportedFluids.FirstOrDefault(f => f.Equals(fluid.Text, StringComparison.OrdinalIgnoreCase)) ?? (air ? "" : throw new FormatException($"There is no fluid '{fluid.Text}'. Help, Functions and Fluids lists them."));
            var (a, av, b, bv) = air ? ("Wet bulb", units.IsSI ? new double[] { 5, 10, 15, 20, 25, 30 } : new double[] { 40, 50, 60, 70, 80, 90 }, "Volume", Array.Empty<double>()) : PropertyChart.Suggested(chosen, types[type.Index], units);
            Field first = Field.Typed($"{a} values", string.Join(" ", av.Select(Short))), second = Field.Typed($"{b} values", string.Join(" ", bv.Select(Short))), pressure = Field.Typed("Pressure", Short(PropertyChart.Atmosphere(units)));
            Field firstOn = Field.Tick($"Lines of {a}", true), secondOn = Field.Tick($"Lines of {b}"), quality = Field.Tick("Lines of quality", true), mollier = Field.Tick("Mollier (h-w)");
            bool made = false;
            double[] Values(Field f) => f.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(session.Scope.Number).ToArray();
            Form(air ? "Psychrometric Chart" : $"{PropertyChart.TitleOf(types[type.Index])} of {chosen}", "OK", air ? new[] { pressure, first, second, firstOn, secondOn, mollier } : new[] { first, second, firstOn, secondOn, quality }, () =>
            {
                session.NewPropertyPlot(air ? "AirH2O" : chosen, air ? "PSY" : types[type.Index], firstOn.On ? Values(first) : Array.Empty<double>(), secondOn.On ? Values(second) : Array.Empty<double>(), quality.On, air ? session.Scope.Number(pressure.Text) : null, mollier.On);
                return made = PlotsChanged(session);
            });
            return made;
        });
    });

    // ----- Changes -----

    private void ModifyPlot() => OnPlot((session, plot) =>
    {
        int curve = plot.Data.IsThreeDimensional || plot.Data.Series.Count == 0 ? -1 : PickCurve(plot, "Curve") ?? -2;
        if (curve == -2) return;
        var settings = plot.Data.Settings;
        CurveLook? look = curve >= 0 ? plot.LookOf(curve) : null;
        Field title = Field.Typed("Title", settings.Title), size = Field.Typed("Width and height in pixels", $"{plot.Size.Width} {plot.Size.Height}"), legend = Field.Tick("Legend", plot.HasLegend);
        var fields = new List<Field> { title, size };
        Field caption = Field.Typed("Legend text", look?.Caption ?? ""), line = Field.Pick("Line", SessionPlot.LineNames, look?.Line ?? 0), symbol = Field.Pick("Symbol", SessionPlot.SymbolNames, look?.Symbol ?? 0), points = Field.Typed("Symbol size", $"{look?.SymbolSize ?? 8}"), every = Field.Typed("A symbol every ... points", $"{look?.SymbolEvery ?? 1}"), color = Field.Pick("Color", SessionPlot.Colors, look?.Color ?? 0);
        Field spline = Field.Tick("Spline fit", look?.Smooth == true), right = Field.Tick("Right Y axis", look?.OnRightAxis == true), top = Field.Tick("Top X axis", look?.OnTopAxis == true);
        if (look != null) fields.AddRange(new[] { caption, line, symbol, points, every, color, spline, right, top });
        fields.Add(legend);
        bool inRadians = settings.XAxis is { IsUsable: true } a && Math.Abs(a.Max) <= 7;
        Field clockwise = Field.Tick("Clockwise", settings.Clockwise), zeroTop = Field.Tick("0 at the top", settings.ZeroAtTop), radians = Field.Tick("Radians", inRadians);
        if (settings.IsPolar) fields.AddRange(new[] { clockwise, zeroTop, radians });
        Form($"Modify {plot.Name}" + (look != null ? $": {plot.Data.Series[curve].Label}" : ""), "OK", fields, () =>
        {
            var both = size.Text.Split(new[] { ' ', 'x', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (both.Length != 2) throw new FormatException("Give the width and the height: 600 400.");
            int width = Count(both[0], "The width", 1), height = Count(both[1], "The height", 1);
            if (look != null) plot.ModifyCurve(curve, new CurveLook(line.Index, symbol.Index, Count(points.Text, "The size", 8), color.Index, spline.On, right.On, top.On, caption.Text, Count(every.Text, "The number of points", 1)));
            if ((width, height) != plot.Size) plot.Resize(width, height);
            if (title.Text != settings.Title) plot.SetTitle(title.Text);
            if (legend.On != plot.HasLegend) plot.ShowLegend(legend.On);
            if (settings.IsPolar && (clockwise.On, zeroTop.On, radians.On) != (settings.Clockwise, settings.ZeroAtTop, inRadians)) plot.SetAngles(clockwise.On, zeroTop.On, radians.On);
            return PlotsChanged(session);
        });
    });

    private static readonly (PlotAxisName Axis, string Name)[] PlotAxes = { (PlotAxisName.X, "X"), (PlotAxisName.Y, "Y"), (PlotAxisName.Right, "Right Y"), (PlotAxisName.Top, "Top X") };

    private void ModifyAxes() => OnPlot((session, plot) =>
    {
        if (plot.Data.IsThreeDimensional) throw new InvalidOperationException("The axes of a plot in three dimensions follow its data.");
        var there = PlotAxes.Where(a => plot.AxisOf(a.Axis) != null).ToList();
        if (Choose("Axis", there.Select(a => a.Name).ToList(), "OK") is not int at) return;
        PlotAxis axis = plot.AxisOf(there[at].Axis)!;
        Field heading = Field.Typed("Name", plot.HeadingOf(there[at].Axis)), from = Field.Typed("Minimum (empty: automatic)", Short(axis.Min)), to = Field.Typed("Maximum (empty: automatic)", Short(axis.Max)), every = Field.Typed("Interval (empty: automatic)", axis.Step == 0 ? "" : Short(Math.Abs(axis.Step)));
        Field format = Field.Pick("Numbers", PlotAxis.Formats.Select(f => f.Name), axis.FormatIndex), decimals = Field.Typed("Decimals", $"{axis.Decimals}"), numbers = Field.Typed("Size of the numbers", $"{plot.Data.Settings.NumberSize}");
        Field log = Field.Tick("Logarithmic", axis.IsLog), grid = Field.Tick("Grid lines", axis.Grid), fine = Field.Tick("Also at the small ticks", axis.MinorGrid), zero = Field.Tick("Zero line", axis.ZeroLine);
        Field ticks = Field.Typed("Small ticks between numbers", $"{axis.MinorTicks}"), power = Field.Typed("Numbers divided by 10^", $"{axis.Power}"), slope = Field.Typed("Slope of the numbers, degrees", $"{axis.Angle}");
        static int Signed(Field f) => f.Text.Trim().Length == 0 ? 0 : int.TryParse(f.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : throw new FormatException($"{f.Label} is a whole number.");
        Form($"{there[at].Name} Axis of {plot.Name}", "OK", new[] { heading, from, to, every, format, decimals, numbers, ticks, power, slope, log, grid, fine, zero }, () =>
        {
            int digits = decimals.Text == "0" ? 0 : Count(decimals.Text, "The number of decimals", 2);
            plot.SetAxis(there[at].Axis, session.AxisOf(from.Text, to.Text, every.Text, log.On, grid.On, PlotAxis.Formats[format.Index].Format, PlotAxis.Formats[format.Index].Digits ?? digits) with { MinorTicks = Signed(ticks), Power = Signed(power), Angle = Signed(slope), MinorGrid = fine.On, ZeroLine = zero.On }, heading.Text, Count(numbers.Text, "The size of the numbers", 13));
            return PlotsChanged(session);
        });
    });

    private void ExchangePlotAxes() => OnPlot((session, plot) => { plot.ExchangeAxes(); PlotsChanged(session); });

    private void DeleteCurve() => OnPlot((session, plot) =>
    {
        if (PickCurve(plot, "Delete Curve") is not int curve) return;
        if (MessageBox.Query("Delete Curve", $"Delete {plot.Data.Series[curve].Label} from {plot.Name}?", "Delete", "Cancel") != 0) return;
        plot.RemoveCurve(curve);
        PlotsChanged(session);
    });

    private void DeletePlots() => WithPlots(false, session =>
    {
        if (session.Plots.Count == 0) { Banner("There is no plot window."); return; }
        if (Mark("Delete Plot Windows", session.Plots.Select(p => p.Name).ToList(), Array.Empty<int>(), "Delete") is not { Count: > 0 } marked) return;
        foreach (int i in marked.OrderByDescending(i => i)) session.Plots.RemoveAt(i);
        PlotsChanged(session);
    });

    private void RenamePlot() => OnPlot((session, plot) => Ask("Rename Plot", new[] { ("Tab name", plot.Name) }, v =>
    {
        if (v[0].Length == 0) throw new FormatException("The name is empty.");
        if (v[0] != plot.Name) plot.Name = session.NewPlotName(v[0]);
        PlotsChanged(session);
    }));

    private void DuplicatePlot() => OnPlot((session, plot) => { session.Plots.Insert(session.Plots.IndexOf(plot) + 1, plot.Copy(session.NewPlotName(plot.Name))); PlotsChanged(session); });

    private void SavePlot() => OnPlot((_, plot) =>
    {
        var dialog = new SaveDialog("Save Plot", "An .svg drawing or a .pdf document") { DirectoryPath = _currentDir, FilePath = string.Concat(plot.Name.Split(Path.GetInvalidFileNameChars())) + ".svg" };
        Application.Run(dialog);
        if (dialog.Canceled || dialog.FilePath?.ToString() is not { Length: > 0 } path) return;
        bool pdf = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        if (!pdf && !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) path += ".svg";
        if (File.Exists(path) && MessageBox.Query("Save Plot", $"Replace {Path.GetFileName(path)}?", "Replace", "Cancel") != 0) return;
        if (pdf) File.WriteAllBytes(path, PrintJob.PlotPdf(plot.Data));
        else new SvgPlotRenderer().SaveToFile(plot.Data, path);
        Banner($"Saved {Path.GetFileName(path)}");
    });

    // ----- Fits -----

    private void CurveFit() => OnPlot((session, plot) =>
    {
        if (PickCurve(plot, "Data to fit") is not int curve) return;
        PlotSeries s = plot.Data.Series[curve];
        int count = s.XValues.Count;
        Field points = Field.Typed("Points", $"1 to {count}"), form = Field.Pick("Form", Regression.Forms.Select(f => f.Form).Append("The equation below")), equation = Field.Typed("Equation", "Y=a0+a1*exp(a2*X)"), guesses = Field.Typed("Guesses, as a0=1, a1=2 (0..10)"), legend = Field.Tick("Plot legend", true);
        Form($"Curve Fit of {s.Label}", "Fit", new[] { points, form, equation, guesses, legend }, () =>
        {
            var (first, end) = RowsOf(points.Text, count);
            int last = end == 0 ? count : end;
            if (last <= first) throw new FormatException("The last point must come after the first.");
            var (xs, ys) = (s.XValues.GetRange(first - 1, last - first + 1), s.YValues.GetRange(first - 1, last - first + 1));
            var fit = form.Index < Regression.Forms.Count ? Regression.Fit(xs, ys, Regression.Forms[form.Index].Word, s.XName, s.Name) : Regression.FitEquation(xs, ys, equation.Text, Regression.Guesses(guesses.Text, session.Scope), session.Scope);
            int answer = MessageBox.Query("Curve Fit", Wrap(fit.Equation, 70) + "\n\n" + Regression.Statistics(fit), "Plot", "Plot and Copy", "Back");
            if (answer is not (0 or 1)) return false;
            session.OverlayFit(plot, curve, fit, legend.On);
            if (answer == 1) session.Clipboard.Text = fit.Equation;
            return PlotsChanged(session);
        });
    });

    private void CurveToLookup() => OnPlot((session, plot) =>
    {
        if (PickCurve(plot, "Curve") is not int curve) return;
        var table = session.CurveToLookup(plot, curve);
        _tablesChanged = true;
        Banner($"The {table.Rows.Count} points are in the Lookup table '{table.Name}'.");
    });

    private void LinearRegression() => OnPlottable((session, _, table) =>
    {
        var names = table.Columns.Select(c => c.Name).ToList();
        Field rows = Field.Typed("Rows", $"1 to {table.Rows.Count}"), y = Field.Pick("Dependent variable", names, names.Count - 1), x = Field.Marks("Independent variables", names, 0), power = Field.Typed("Highest power (1 to 6)", "1"), products = Field.Tick("Products of the variables as well");
        Form("Linear Regression", "Fit", new[] { rows, y, x, power, products }, () =>
        {
            var (first, last) = RowsOf(rows.Text, table.Rows.Count);
            if (x.Chosen.Count == 0) throw new FormatException("Mark at least one independent variable.");
            int order = Count(power.Text, "The highest power", 1);
            if (order > 6) throw new FormatException("The highest power is at most 6.");
            var fit = Regression.Linear(table, names[y.Index], x.Chosen.Select(i => names[i]).ToList(), x.Chosen.Select(_ => order).ToList(), products.On, first, last);
            int answer = MessageBox.Query("Linear Regression", Wrap(fit.Equation, 70) + "\n\n" + Regression.Statistics(fit.Terms, fit.Rms, fit.Bias, fit.RSquared), "Copy and Close", "Back", "Close");
            if (answer == 0) session.Clipboard.Text = fit.Equation;
            return answer != 1;
        });
    });
}
