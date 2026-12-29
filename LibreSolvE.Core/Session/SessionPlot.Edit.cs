using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

/// <summary>How a curve looks, in the numbers of EES.</summary>
public sealed record CurveLook(int Line, int Symbol, int SymbolSize, int Color, bool Smooth, bool OnRightAxis, bool OnTopAxis, string Caption, int SymbolEvery = 1);

public enum PlotAxisName { X, Y, Right, Top }

/// <summary>EES's Modify Plot and Modify Axes. Every change is made again when the plot is drawn from new data.</summary>
public sealed partial class SessionPlot
{
    /// <summary>The lines in the order of EES's numbers 0..8.</summary>
    public static readonly IReadOnlyList<string> LineNames = new[] { "None", "Solid", "Dotted", "Thick", "Dashed", "Thick dotted", "Thick dashed", "Dash-dot", "Thick dash-dot" };
    /// <summary>The symbols in the order of EES's numbers 0..16.</summary>
    public static readonly IReadOnlyList<string> SymbolNames = new[]
    {
        "None", "Circle", "Square", "Triangle", "Butterfly", "Triangle down", "Hourglass", "Diamond",
        "Filled circle", "Filled square", "Filled triangle", "Filled butterfly", "Filled triangle down", "Filled hourglass", "Filled diamond", "Cross", "Bar"
    };
    public static IReadOnlyList<string> Colors => ColorNames;
    /// <summary>The colour with a number in <see cref="Colors"/>, as #RRGGBB.</summary>
    public static string ColorOf(int number) => EesPlot.Colors[number];

    // Easy to tell apart on white, the darkest first.
    private static readonly int[] ColorOrder = { 1, 2, 3, 4, 14, 12, 5, 10, 11, 9, 7, 8, 0, 6 };

    /// <summary>A colour that no curve of the plot has yet.</summary>
    internal static int FreeColor(PlotData plot)
    {
        var used = plot.Series.Select(s => EesPlotContent.ColorCode(s.Color)).ToHashSet();
        return ColorOrder.FirstOrDefault(c => !used.Contains(c), ColorOrder[plot.Series.Count % ColorOrder.Length]);
    }

    /// <summary>Adds a curve with, if it needs one, an axis of its own and an entry in the legend.</summary>
    internal void Put(PlotData data, PlotSeries series, bool legend, string xHeading, string yHeading)
    {
        PlotSettings s = data.Settings;
        // Curves of a property chart are "on the right axis" while there is no such axis: they stay where they are.
        if (series.OnRightAxis && s.RightAxis == null)
        {
            foreach (var other in data.Series) other.OnRightAxis = false;
            s.RightAxis = PlotAxis.Automatic with { Label = yHeading };
        }
        if (series.OnTopAxis && s.TopAxis == null)
        {
            foreach (var other in data.Series) other.OnTopAxis = false;
            s.TopAxis = PlotAxis.Automatic with { Label = xHeading };
        }
        data.Series.Add(series);
        if (!legend) return;
        if (data.Frame is { } frame)
        {
            // This plot has its texts placed by hand: the entry goes below those that are there.
            var entries = data.Texts.Where(t => t.Curve > 0 && t.Axis == 0).ToList();
            var (left, top) = entries.Count > 0 ? (entries[^1].Left, entries.Max(t => t.Bottom) + 2) : (frame.Left + 50, frame.Top + 10);
            data.Texts.Add(new PlotText { Text = series.Label, Left = left, Top = top, Right = left + EesPlotContent.Width(series.Label, 14), Bottom = top + 18, Size = 14, Curve = data.Series.Count });
        }
        else (s.ShowLegend, s.LegendForOne) = (true, true);
    }

    public CurveLook LookOf(int curve)
    {
        PlotSeries s = Data.Series[curve];
        return new CurveLook(EesPlotContent.LineCode(s), EesPlotContent.SymbolCode(s), (int)Math.Round(s.MarkerSize), EesPlotContent.ColorCode(s.Color), s.Smooth, s.OnRightAxis && Data.Settings.RightAxis != null, s.OnTopAxis && Data.Settings.TopAxis != null, EntryOf(Data, curve)?.Text ?? s.Label, s.MarkerEvery);
    }

    private static PlotText? EntryOf(PlotData data, int curve) => data.Texts.Find(t => t.Curve == curve + 1 && t.Axis == 0);

    /// <summary>What differs from the look as it is changes; the rest stays, also where EES has no number for it.</summary>
    public void ModifyCurve(int curve, CurveLook look)
    {
        CurveLook old = LookOf(curve);
        if (look == old) return;
        if (look.Line is < 0 or > 8 || look.Symbol is < 0 or > 16 || look.Color is < 0 or > 15) throw new FormatException("There is no such line, symbol or colour.");
        if (look.SymbolSize is < 2 or > 40) throw new FormatException("The size of the symbols is 2 to 40.");
        if (look.SymbolEvery is < 1 or > short.MaxValue) throw new FormatException("A symbol stands at every point (1) or at every so many points (2 or more).");
        Change(data =>
        {
            if (curve >= data.Series.Count) return;
            PlotSeries s = data.Series[curve];
            if (look.Line != old.Line) (s.LineStyle, s.LineWidth) = EesPlot.LineOf(look.Line);
            if (look.Symbol != old.Symbol) (s.MarkerStyle, s.MarkerFilled) = EesPlot.MarkerOf(look.Symbol);
            if (look.SymbolSize != old.SymbolSize) s.MarkerSize = look.SymbolSize;
            s.MarkerEvery = look.SymbolEvery;
            if (look.Color != old.Color) s.Color = EesPlot.Colors[look.Color];
            s.Smooth = look.Smooth;
            if (look.OnRightAxis != old.OnRightAxis)
            {
                if (look.OnRightAxis && data.Settings.RightAxis == null)
                {
                    foreach (var other in data.Series) other.OnRightAxis = false;
                    data.Settings.RightAxis = PlotAxis.Automatic with { Label = s.Name };
                }
                s.OnRightAxis = look.OnRightAxis;
                if (!data.Series.Any(q => q.OnRightAxis)) data.Settings.RightAxis = null;
            }
            if (look.OnTopAxis != old.OnTopAxis)
            {
                if (look.OnTopAxis && data.Settings.TopAxis == null)
                {
                    foreach (var other in data.Series) other.OnTopAxis = false;
                    data.Settings.TopAxis = PlotAxis.Automatic with { Label = s.XName };
                }
                s.OnTopAxis = look.OnTopAxis;
                if (!data.Series.Any(q => q.OnTopAxis)) data.Settings.TopAxis = null;
            }
            if (s.Curve != null) s.Curve = s.Curve with { Line = EesPlotContent.LineCode(s), Symbol = EesPlotContent.SymbolCode(s) };
            if (look.Caption == old.Caption) return;
            if (EntryOf(data, curve) is { } entry) data.Texts[data.Texts.IndexOf(entry)] = entry with { Text = look.Caption, Right = entry.Left + EesPlotContent.Width(look.Caption, entry.Size) };
            else s.Caption = look.Caption;
        });
    }

    public void RemoveCurve(int curve) => Change(data =>
    {
        if (curve >= data.Series.Count) return;
        data.Series.RemoveAt(curve);
        // The entries of the legend count the curves.
        data.Texts.RemoveAll(t => t.Curve == curve + 1);
        for (int i = 0; i < data.Texts.Count; i++) if (data.Texts[i].Curve > curve + 1) data.Texts[i] = data.Texts[i] with { Curve = data.Texts[i].Curve - 1 };
        if (!data.Series.Any(q => q.OnRightAxis)) data.Settings.RightAxis = null;
        if (!data.Series.Any(q => q.OnTopAxis)) data.Settings.TopAxis = null;
    });

    /// <summary>Exchanges X and Y of every curve, with the axes.</summary>
    public void ExchangeAxes()
    {
        if (Data.IsThreeDimensional || Data.Grid != null || Data.Settings.IsPolar || Data.Series.Any(s => s.MarkerStyle == "bar")) throw new InvalidOperationException("Only the axes of an X-Y plot can be exchanged.");
        Change(data =>
        {
            foreach (PlotSeries s in data.Series)
            {
                (s.XValues, s.YValues) = (s.YValues, s.XValues);
                (s.XErrors, s.YErrors) = (s.YErrors, s.XErrors);
                (s.OnRightAxis, s.OnTopAxis) = (s.OnTopAxis, s.OnRightAxis);
                s.Caption ??= s.Name;
                (s.XName, s.Name) = (s.Name, s.XName);
                if (s.Curve != null) s.Curve = s.Curve with { XName = s.XName, YName = s.Name };
            }
            PlotSettings t = data.Settings;
            (t.XAxis, t.YAxis) = (t.YAxis, t.XAxis);
            (t.RightAxis, t.TopAxis) = (t.TopAxis, t.RightAxis);
            (t.XLabel, t.YLabel) = (t.YLabel, t.XLabel);
            (t.LogX, t.LogY) = (t.LogY, t.LogX);
            (t.XMin, t.YMin) = (t.YMin, t.XMin);
            (t.XMax, t.YMax) = (t.YMax, t.XMax);
            if (data.Frame == null) return;
            // The names of the axes stand in texts, which change places as well.
            int x = data.Texts.FindIndex(q => q.Axis == 1), y = data.Texts.FindIndex(q => q.Axis == 2);
            if (x >= 0 && y >= 0) (data.Texts[x], data.Texts[y]) = (data.Texts[x] with { Text = data.Texts[y].Text }, data.Texts[y] with { Text = data.Texts[x].Text });
        });
    }

    /// <summary>The axis as it is drawn, or null when the plot does not have it.</summary>
    public PlotAxis? AxisOf(PlotAxisName which) => AxisIn(Data, which, false);

    /// <summary>The axis with the limits that are chosen from the data now.</summary>
    internal static PlotAxis? AxisIn(PlotData data, PlotAxisName which, bool asSet)
    {
        PlotSettings s = data.Settings;
        PlotAxis? given = which switch { PlotAxisName.X => s.XAxis, PlotAxisName.Y => s.YAxis, PlotAxisName.Right => s.RightAxis, _ => s.TopAxis };
        if (which is PlotAxisName.Right or PlotAxisName.Top && given == null) return null;
        if (asSet && given != null) return given;
        IEnumerable<double> values = data.Series.SelectMany(q => which switch
        {
            PlotAxisName.X => q.OnTopAxis && s.TopAxis != null ? Enumerable.Empty<double>() : q.XValues,
            PlotAxisName.Y => q.OnRightAxis && s.RightAxis != null ? Enumerable.Empty<double>() : q.YValues,
            PlotAxisName.Right => q.OnRightAxis ? q.YValues : Enumerable.Empty<double>(),
            _ => q.OnTopAxis ? q.XValues : Enumerable.Empty<double>()
        });
        if (data.Grid is { } g) values = which == PlotAxisName.X ? new[] { g.XMin, g.XMax } : new[] { g.YMin, g.YMax };
        return which switch
        {
            PlotAxisName.X => PlotScene.AxisFor(given, s.XMin, s.XMax, s.LogX, s.ShowGrid, values),
            PlotAxisName.Y => PlotScene.AxisFor(given, s.YMin, s.YMax, s.LogY, s.ShowGrid, values),
            _ => PlotScene.AxisFor(given, null, null, false, false, values)
        };
    }

    public string HeadingOf(PlotAxisName which) => which switch { PlotAxisName.X => Data.Settings.XLabel, PlotAxisName.Y => Data.Settings.YLabel, PlotAxisName.Right => Data.Settings.RightAxis?.Label ?? "", _ => Data.Settings.TopAxis?.Label ?? "" };

    /// <param name="axis">Its limits may be NaN, to be chosen from the data.</param>
    public void SetAxis(PlotAxisName which, PlotAxis axis, string? heading = null, int? numberSize = null)
    {
        if (!axis.IsUsable && !axis.IsAutomatic) throw new FormatException($"{ModelFiles.Number(axis.Min)} to {ModelFiles.Number(axis.Max)} are no limits for {(axis.IsLog ? "a logarithmic" : "an")} axis.");
        if (AxisOf(which) == null) throw new InvalidOperationException("The plot does not have this axis.");
        if (axis.Power is < -30 or > 30) throw new FormatException("The power of ten is -30 to 30.");
        if (axis.Angle is < -90 or > 90) throw new FormatException("The slope of the numbers is -90 to 90 degrees.");
        if (axis.MinorTicks is < 0 or > 20) throw new FormatException("There are 0 to 20 small ticks between two numbers.");
        if (numberSize is < 6 or > 40) throw new FormatException("The size of the numbers is 6 to 40.");
        string was = HeadingOf(which);
        Change(data =>
        {
            PlotSettings s = data.Settings;
            string label = heading ?? was;
            switch (which)
            {
                case PlotAxisName.X: (s.XAxis, s.XMin, s.XMax, s.LogX, s.XLabel) = (axis, null, null, axis.IsLog, label); break;
                case PlotAxisName.Y: (s.YAxis, s.YMin, s.YMax, s.LogY, s.YLabel) = (axis, null, null, axis.IsLog, label); break;
                case PlotAxisName.Right: s.RightAxis = axis with { Label = label }; break;
                default: s.TopAxis = axis with { Label = label }; break;
            }
            if (numberSize is { } size) s.NumberSize = size;
            int code = which switch { PlotAxisName.X => 1, PlotAxisName.Y => 2, PlotAxisName.Right => 3, _ => 4 };
            if (heading != null && heading != was && data.Texts.FindIndex(t => t.Axis == code) is >= 0 and var at) data.Texts[at] = data.Texts[at] with { Text = heading };
        });
    }

    /// <summary>The size of the rectangle inside the axes, in pixels.</summary>
    public (int Width, int Height) Size => Data.Frame is { } f ? (f.Right - f.Left, f.Bottom - f.Top) : Data.Settings.Size ?? Drawn;

    private (int, int) Drawn { get { var (left, top, right, bottom) = PlotScene.Build(Data).Axes; return ((int)Math.Round(right - left), (int)Math.Round(bottom - top)); } }

    public void Resize(int width, int height)
    {
        if (width is < 80 or > 4000 || height is < 80 or > 4000) throw new FormatException("A plot is 80 to 4000 pixels wide and high.");
        if ((width, height) == Size) return;
        Change(data =>
        {
            data.Settings.Size = (width, height);
            if (data.Frame is not { } f) return;
            double fx = (double)width / (f.Right - f.Left), fy = (double)height / (f.Bottom - f.Top);
            data.Frame = f with { Right = f.Left + width, Bottom = f.Top + height };
            // A text keeps its size; its middle moves with the axes, and stays as far outside of them as it was.
            int X(int v) => v <= f.Left ? v : v >= f.Right ? v + width - (f.Right - f.Left) : f.Left + (int)Math.Round((v - f.Left) * fx);
            int Y(int v) => v <= f.Top ? v : v >= f.Bottom ? v + height - (f.Bottom - f.Top) : f.Top + (int)Math.Round((v - f.Top) * fy);
            for (int i = 0; i < data.Texts.Count; i++)
            {
                PlotText t = data.Texts[i];
                int mx = (t.Left + t.Right) / 2, my = (t.Top + t.Bottom) / 2, dx = X(mx) - mx, dy = Y(my) - my;
                data.Texts[i] = t with { Left = t.Left + dx, Right = t.Right + dx, Top = t.Top + dy, Bottom = t.Bottom + dy };
            }
            for (int i = 0; i < data.Shapes.Count; i++) data.Shapes[i] = data.Shapes[i] with { X1 = X(data.Shapes[i].X1), X2 = X(data.Shapes[i].X2), Y1 = Y(data.Shapes[i].Y1), Y2 = Y(data.Shapes[i].Y2) };
        });
    }

    /// <summary>The settings of the plot as a whole.</summary>
    public void SetTitle(string title) => Change(data => data.Settings.Title = title);

    public void ShowLegend(bool shown)
    {
        if (Data.Frame == null) { Change(data => (data.Settings.ShowLegend, data.Settings.LegendForOne) = (shown, shown)); return; }
        if (!shown) Change(data => data.Texts.RemoveAll(t => t.Curve > 0 && t.Axis == 0));
        else for (int i = 0; i < Data.Series.Count; i++)
            if (EntryOf(Data, i) == null)
            {
                int curve = i;
                Change(data =>
                {
                    if (curve >= data.Series.Count) return;
                    PlotSeries s = data.Series[curve];
                    int top = data.Texts.Where(t => t.Curve > 0 && t.Axis == 0).Select(t => t.Bottom + 2).DefaultIfEmpty(data.Frame!.Top + 10).Max(), left = data.Frame!.Left + 50;
                    data.Texts.Add(new PlotText { Text = s.Label, Left = left, Top = top, Right = left + EesPlotContent.Width(s.Label, 14), Bottom = top + 18, Size = 14, Curve = curve + 1 });
                });
            }
    }

    public bool HasLegend => Data.Frame == null ? Data.Settings.ShowLegend && (Data.Settings.LegendForOne || Data.Series.Count > 1) : Data.Texts.Exists(t => t.Curve > 0 && t.Axis == 0);

    /// <summary>Polar plots: how the angles run.</summary>
    public void SetAngles(bool clockwise, bool zeroAtTop, bool radians) => Change(data =>
    {
        (data.Settings.Clockwise, data.Settings.ZeroAtTop) = (clockwise, zeroAtTop);
        double full = radians ? 2 * Math.PI : 360;
        if ((data.Settings.XAxis is { IsUsable: true } x ? Math.Abs(x.Max) > 7 : true) == radians) data.Settings.XAxis = (data.Settings.XAxis ?? new PlotAxis { Grid = true }) with { Min = 0, Max = full, Step = full / 12 };
    });
}
