using System.Globalization;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Session;

/// <summary>What a curve of a plot is to be drawn from, and how: the choices of the New Plot and Overlay Plot windows and macro commands.</summary>
public sealed record CurveRequest(string Table, string X, string Y)
{
    /// <summary>From 1.</summary>
    public int FirstRow { get; init; } = 1;
    /// <summary>0 for all rows, also those that come later.</summary>
    public int LastRow { get; init; }
    /// <summary>EES's number of the line, 0..8.</summary>
    public int Line { get; init; } = 1;
    /// <summary>EES's number of the symbol, 0..15; 16 is a bar.</summary>
    public int Symbol { get; init; }
    public int SymbolSize { get; init; } = 8;
    /// <summary>EES's number of the colour, 0..15; -1 takes one that the plot does not have yet.</summary>
    public int Color { get; init; } = -1;
    public bool Smooth { get; init; }
    public bool OnRightAxis { get; init; }
    public bool OnTopAxis { get; init; }
    /// <summary>"Automatic update": the curve changes with its table.</summary>
    public bool FollowsTable { get; init; }
    public bool Legend { get; init; }
    /// <summary>The number of the row beside every point.</summary>
    public bool PointLabels { get; init; }
    /// <summary>A column of the table to label the points with, in place of the row.</summary>
    public string? LabelColumn { get; init; }
    /// <summary>Bars of the propagated uncertainties, which stand in the columns U_x and U_y.</summary>
    public bool ErrorBars { get; init; }
}

public enum NewPlotKind { Curves, Bars, Polar }

/// <summary>A plot window that is to be made.</summary>
public sealed record PlotRequest(IReadOnlyList<CurveRequest> Curves)
{
    public string? Name { get; init; }
    public string Title { get; init; } = "";
    public NewPlotKind Kind { get; init; }
    public PlotAxis? X { get; init; }
    public PlotAxis? Y { get; init; }
}

public enum SurfaceKind { Lines, Bands, Gradient, Surface }

/// <summary>A plot of z over x and y, from three columns of a table.</summary>
public sealed record SurfaceRequest(string Table, string X, string Y, string Z)
{
    public string? Name { get; init; }
    public SurfaceKind Kind { get; init; } = SurfaceKind.Bands;
    public int FirstRow { get; init; } = 1;
    public int LastRow { get; init; }
    public int Resolution { get; init; } = 40;
    public (double Min, double Max)? XLimits { get; init; }
    public (double Min, double Max)? YLimits { get; init; }
    public double? ZMin { get; init; }
    public double? ZMax { get; init; }
    public double? ZStep { get; init; }
}

public sealed partial class ModelSession
{
    /// <summary>The tables that can be plotted now: Parametric, Lookup, Arrays and Integral, with what to call them.</summary>
    public IReadOnlyList<(string Word, string Caption, DataTable Table)> PlottableTables()
    {
        var all = new List<(string, string, DataTable)>();
        for (int i = 0; i < Document.ParametricTables.Count; i++) all.Add(($"PAR{i + 1}", $"Parametric: {Document.ParametricTables[i].Name}", DataTable.Of(Document.ParametricTables[i], UnitOf)));
        var lookups = Tables.GetAllTables().Where(t => !t.IsParametric).ToList();
        foreach (var lookup in lookups) all.Add(($"Lookup:{lookup.Name}", $"Lookup: {lookup.Name}", DataTable.Of(lookup)));
        if (Solution is { Succeeded: true })
        {
            if (DataTable.OfArrays(Scope.Store) is { Rows.Count: > 0 } arrays) all.Add(("ARR", "Arrays", arrays));
            if (Solution.IntegralTable is { Count: > 0 } integral) all.Add(("INT", "Integral", DataTable.OfIntegral(integral, UnitOf)));
        }
        return all.Where(t => t.Item3.Columns.Count > 0 && t.Item3.Rows.Count > 0).ToList();
    }

    /// <summary>A name that no other plot has.</summary>
    public string NewPlotName(string? wanted = null)
    {
        string start = string.IsNullOrWhiteSpace(wanted) ? "Plot" : wanted.Trim(), name = string.IsNullOrWhiteSpace(wanted) ? $"Plot {Plots.Count + 1}" : start;
        for (int i = 2; Plots.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{start} {i}";
        return name;
    }

    public SessionPlot NewPlot(PlotRequest request)
    {
        if (request.Curves.Count == 0) throw new InvalidOperationException("Choose at least one variable for the Y axis.");
        var curves = request.Curves.Select(c => Prepared(c)).ToList();
        bool polar = request.Kind == NewPlotKind.Polar;
        if (request.Kind == NewPlotKind.Bars)
        {
            // Bars of several variables stand side by side.
            int width = curves.Count == 1 ? Math.Clamp(curves[0].Request.SymbolSize, 2, 40) : Math.Clamp(Math.Min(curves[0].Request.SymbolSize, 60 / curves.Count), 2, 40);
            for (int i = 0; i < curves.Count; i++)
                curves[i] = curves[i] with { Request = curves[i].Request with { Symbol = 16, Line = 0, SymbolSize = width }, BarOffset = (int)Math.Round((i - (curves.Count - 1) / 2.0) * width) };
        }
        string y = string.Join(", ", curves.Where(c => !c.Request.OnRightAxis).Select(c => c.YHeading).Distinct());
        var made = new SessionPlot(NewPlotName(request.Name), this, _ => new PlotData
        {
            Settings = { Title = request.Title, XLabel = curves[0].XHeading, YLabel = y, ShowGrid = false, ShowLegend = false, IsPolar = polar, XAxis = request.X, YAxis = request.Y }
        });
        foreach (var curve in curves) Add(made, curve);
        Plots.Add(made);
        return made;
    }

    /// <summary>
    /// The columns of a table that most likely go over a plot: x as it is there, and a y that it does not have yet.
    /// On a T-s chart those are s[i] and T[i].
    /// </summary>
    public static (int X, int Y) ColumnsFor(DataTable table, SessionPlot? plot)
    {
        int count = table.Columns.Count;
        if (plot == null) return (0, Math.Min(1, count - 1));
        static string Bare(string s) { int end = s.IndexOfAny(new[] { ' ', '[', ',' }); return (end > 0 ? s[..end] : s).Trim(); }
        // T[i] is what is wanted, not T_max.
        int Find(string heading) { string name = Bare(heading); int at = table.Columns.FindIndex(c => Bare(c.Name).Equals(name, StringComparison.Ordinal)); return at >= 0 ? at : table.Columns.FindIndex(c => Bare(c.Name).Equals(name, StringComparison.OrdinalIgnoreCase)); }
        int x = plot.Data.Series.Select(s => table.IndexOf(s.XName)).Append(Find(plot.Data.Settings.XLabel)).FirstOrDefault(i => i >= 0, 0);
        bool Drawn(int column) => plot.Data.Series.Any(s => s.Name.Equals(table.Columns[column].Name, StringComparison.OrdinalIgnoreCase));
        int y = Find(plot.Data.Settings.YLabel);
        if (y < 0 || y == x || Drawn(y)) y = Enumerable.Range(0, count).FirstOrDefault(i => i != x && !Drawn(i), Math.Min(1, count - 1));
        return (x, y);
    }

    public void Overlay(SessionPlot plot, CurveRequest request)
    {
        if (plot.Data.IsThreeDimensional) throw new InvalidOperationException($"'{plot.Name}' is a plot in three dimensions; a curve cannot be laid over it.");
        Add(plot, Prepared(request));
    }

    private sealed record PreparedCurve(CurveRequest Request, DataTable Table, string XHeading, string YHeading, int BarOffset);

    private static int Column(DataTable table, string name) => table.IndexOf(name) is >= 0 and var i ? i : throw new KeyNotFoundException($"Table '{table.Name}' has no column '{name}'.");

    private static string Heading(DataTable table, int column) => table.Columns[column].Unit is { Length: > 0 } unit ? $"{table.Columns[column].Name} [{unit}]" : table.Columns[column].Name;

    private PreparedCurve Prepared(CurveRequest request)
    {
        DataTable table = Table(request.Table);
        int cx = Column(table, request.X), cy = Column(table, request.Y);
        if (request.LastRow > 0 && request.LastRow < request.FirstRow) throw new FormatException("The last row comes before the first.");
        var (xs, ys, _, _, _) = PointsOf(table, request);
        if (!xs.Zip(ys).Any(p => double.IsFinite(p.First + p.Second)))
            throw new InvalidOperationException($"Columns {request.X} and {request.Y} of table '{table.Name}' hold no points in rows {request.FirstRow}..{(request.LastRow > 0 ? request.LastRow : table.Rows.Count)}. Solve the table first.");
        return new PreparedCurve(request, table, Heading(table, cx), Heading(table, cy), 0);
    }

    private static (double[] X, double[] Y, double[]? XErrors, double[]? YErrors, string[]? Labels) PointsOf(DataTable table, CurveRequest request)
    {
        int cx = Column(table, request.X), cy = Column(table, request.Y), first = Math.Max(1, request.FirstRow), last = request.LastRow > 0 ? Math.Min(request.LastRow, table.Rows.Count) : table.Rows.Count;
        var rows = table.Rows.Skip(first - 1).Take(last - first + 1).ToList();
        double[] Of(int column) => rows.Select(r => r[column].Number).ToArray();
        double[]? Errors(string name) => request.ErrorBars && table.IndexOf("U_" + name) is >= 0 and var at ? Of(at) : null;
        string[]? labels = null;
        if (request.LabelColumn is { Length: > 0 } by) { int at = Column(table, by); labels = rows.Select(r => r[at].Text ?? (r[at].IsEmpty ? "" : r[at].Number.ToString("G5", CultureInfo.InvariantCulture))).ToArray(); }
        else if (request.PointLabels) labels = rows.Select((_, i) => (first + i).ToString(CultureInfo.InvariantCulture)).ToArray();
        return (Of(cx), Of(cy), Errors(request.X), Errors(request.Y), labels);
    }

    private void Add(SessionPlot plot, PreparedCurve prepared)
    {
        CurveRequest request = prepared.Request;
        var (kind, name) = (prepared.Table.Kind, prepared.Table.Name);
        var points = PointsOf(prepared.Table, request);
        // The table by its own name, which stays when others are added or deleted.
        string word = kind switch { EesPlotSource.Lookup => "Lookup:" + name, EesPlotSource.Arrays => "ARR", EesPlotSource.Integral => "INT", _ => "Parametric:" + name };
        plot.Change((data, session) =>
        {
            if (request.FollowsTable)
                try { points = PointsOf((session ?? this).Table(word), request); }
                catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException) { } // the table is gone: the points stay
            int color = request.Color is >= 0 and <= 15 ? request.Color : SessionPlot.FreeColor(data);
            var curve = new EesPlotCurve
            {
                Source = kind, TableName = name, FirstRow = Math.Max(1, request.FirstRow), LastRow = Math.Max(1, request.FirstRow) + points.X.Length - 1, XName = request.X, YName = request.Y,
                Line = request.Line, Symbol = request.Symbol, SymbolSize = request.SymbolSize, Color = color, Smoothed = request.Smooth, BarOffset = prepared.BarOffset,
                OnRightAxis = request.OnRightAxis, OnTopAxis = request.OnTopAxis, FollowsTable = request.FollowsTable, XErrors = points.XErrors, YErrors = points.YErrors
            };
            PlotSeries series = EesPlot.SeriesOf(curve, points.X, points.Y);
            series.PointLabels = points.Labels?.ToList();
            plot.Put(data, series, request.Legend, prepared.XHeading, prepared.YHeading);
        });
    }

    public SessionPlot NewSurface(SurfaceRequest request)
    {
        DataTable table = Table(request.Table);
        int[] at = { Column(table, request.X), Column(table, request.Y), Column(table, request.Z) };
        var rows = table.Rows.Skip(Math.Max(1, request.FirstRow) - 1).Take((request.LastRow > 0 ? request.LastRow : table.Rows.Count) - Math.Max(1, request.FirstRow) + 1);
        var grid = ScatteredGrid.Fit(rows.Select(r => (r[at[0]].Number, r[at[1]].Number, r[at[2]].Number)).ToList(), request.Resolution, request.XLimits, request.YLimits);
        grid = grid with { ZMin = request.ZMin ?? grid.ZMin, ZMax = request.ZMax ?? grid.ZMax, ZStep = request.ZStep ?? grid.ZStep, Banded = request.Kind != SurfaceKind.Gradient, IsSurface = request.Kind == SurfaceKind.Surface, Name = table.Columns[at[2]].Name };
        if (!(grid.ZMax > grid.ZMin)) throw new InvalidOperationException("The highest value of Z must be above the lowest.");
        var plot = new SessionPlot(NewPlotName(request.Name), this, _ => new PlotData { Grid = grid, Settings = { Title = Heading(table, at[2]), XLabel = Heading(table, at[0]), YLabel = Heading(table, at[1]), ShowGrid = false } });
        Plots.Add(plot);
        return plot;
    }

    /// <summary>A chart of a fluid, on which the states of a cycle can then be overlaid.</summary>
    /// <param name="type">TS, TV, PV, PH, HS, TH, TRHO, or PSY for moist air.</param>
    public SessionPlot NewPropertyPlot(string fluid, string type, IReadOnlyList<double> first, IReadOnlyList<double> second, bool quality = true, double? pressure = null, bool mollier = false, string? name = null)
    {
        bool air = type.StartsWith("PSY", StringComparison.OrdinalIgnoreCase);
        var units = Scope.Store.UnitSystem;
        var chart = air ? PropertyChart.Psychrometric(first, second, pressure, mollier, units) : PropertyChart.Create(fluid, type, first, second, quality, units);
        var plot = new SessionPlot(NewPlotName(name ?? (air ? "AirH2O" : $"{PropertyChart.TitleOf(type)}: {fluid}")), this, _ => chart.Copied());
        Plots.Add(plot);
        return plot;
    }

    /// <summary>Lays the fitted curve over the points that it was fitted to.</summary>
    public void OverlayFit(SessionPlot plot, int curve, CurveFitPlotResult fit, bool legend)
    {
        PlotSeries of = plot.Data.Series[curve];
        var (right, top) = (of.OnRightAxis, of.OnTopAxis);
        plot.Change(data =>
        {
            var series = EesPlot.SeriesOf(new EesPlotCurve { XName = of.XName, YName = of.Name, Line = 1, Color = SessionPlot.FreeColor(data), SymbolSize = 8, OnRightAxis = right, OnTopAxis = top }, fit.CurveX, fit.CurveY);
            series.Caption = fit.Equation;
            plot.Put(data, series, legend, "", "");
        });
    }

    /// <summary>"Get Data": the points of a curve as a new Lookup table.</summary>
    public LookupTable CurveToLookup(SessionPlot plot, int curve, string? name = null)
    {
        PlotSeries s = plot.Data.Series[curve];
        string x = s.XName.Length > 0 ? s.XName : "X", y = s.Name.Length > 0 ? s.Name : "Y";
        if (y.Equals(x, StringComparison.OrdinalIgnoreCase)) y += "_2";
        var table = new LookupTable(string.IsNullOrWhiteSpace(name) ? LookupGrid.FreeName(Tables) : name.Trim(), s.ZValues != null ? new[] { x, y, "Z" } : new[] { x, y });
        if (Tables.TryGetTable(table.Name, out _)) throw new InvalidOperationException($"There is a table '{table.Name}' already.");
        table.Units.AddRange(table.Columns.Select(UnitOf));
        for (int i = 0; i < Math.Min(s.XValues.Count, s.YValues.Count); i++) table.Rows.Add(s.ZValues != null ? new[] { s.XValues[i], s.YValues[i], s.ZValues[i] } : new[] { s.XValues[i], s.YValues[i] });
        Tables.AddTable(table);
        Changed();
        return table;
    }

    /// <summary>
    /// The limits of an axis as they were typed. An empty limit is chosen from the data. A limit may be an expression
    /// with variables of the model.
    /// </summary>
    public PlotAxis AxisOf(string? min, string? max, string? interval, bool log = false, bool grid = false, PlotNumberFormat format = PlotNumberFormat.Automatic, int decimals = 2)
    {
        double Value(string? text, string what)
        {
            if (string.IsNullOrWhiteSpace(text)) return double.NaN;
            try { return Scope.Number(text); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw new FormatException($"{what}: {ex.Message}"); }
        }
        double low = Value(min, "Minimum"), high = Value(max, "Maximum"), step = Value(interval, "Interval");
        if (low == high) throw new FormatException("The minimum and the maximum of an axis must differ.");
        if (log && (low <= 0 || high <= 0)) throw new FormatException("The limits of a logarithmic axis must be above zero.");
        if (step == 0) throw new FormatException("The interval must not be zero.");
        return new PlotAxis { Min = low, Max = high, Step = double.IsNaN(step) ? 0 : Math.Abs(step), IsLog = log, Grid = grid, Format = format, Decimals = Math.Clamp(decimals, 0, 9), MinorTicks = 1 };
    }

    /// <summary>Draws the curves with "automatic update" from their tables as they are now.</summary>
    public void RefreshPlots() => UpdatePlots();
}
