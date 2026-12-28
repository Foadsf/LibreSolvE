using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// The Property Plot of EES: the saturation dome on T-s, T-v, P-v, P-h, h-s, T-h or T-rho axes with two sets of
/// lines on which a property is constant and lines of constant quality; or a psychrometric chart.
/// </summary>
public static class PropertyChart
{
    /// <summary>The axes (x, y) and the properties of the two sets of lines.</summary>
    private static readonly Dictionary<string, (char X, char Y, char First, char Second)> Types = new()
    {
        ["TS"] = ('S', 'T', 'P', 'V'), ["TV"] = ('V', 'T', 'P', 'S'), ["PV"] = ('V', 'P', 'T', 'S'), ["PH"] = ('H', 'P', 'T', 'S'),
        ["HS"] = ('S', 'H', 'P', 'T'), ["TH"] = ('H', 'T', 'P', 'S'), ["TRHO"] = ('D', 'T', 'P', 'S')
    };

    /// <summary>The first fluid that the equations name, of those that can condense if there is one: the one that a property plot is most likely for.</summary>
    public static string? FluidOf(string? equations)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(EesText(equations), @"[A-Za-z][\w#\-]*").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase);
        var known = ThermophysicalProperties.SupportedFluids.ToDictionary(f => f, f => f, StringComparer.OrdinalIgnoreCase);
        // N2 may be the name of a variable, but Steam and R134a hardly are.
        var named = words.Where(w => w.Length > 2 && known.ContainsKey(w)).Select(w => known[w]).ToList();
        return named.Find(f => !ThermophysicalProperties.IsIdealGasFluid(f)) ?? named.FirstOrDefault();
        static string EesText(string? s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", "\"[^\"]*\"|\\{[^}]*\\}|//[^\n]*", " ");
    }

    /// <summary>The types of plot that a fluid can have.</summary>
    public static IEnumerable<string> TypeNames => Types.Keys;

    /// <summary>What stays constant along the two sets of lines, and round values of it that spread over the plot.</summary>
    public static (string First, double[] FirstValues, string Second, double[] SecondValues) Suggested(string fluid, string type, UnitSystemConfig units)
    {
        if (!Types.TryGetValue(type.ToUpperInvariant(), out var axes)) throw new ArgumentException($"'{type}' is not a type of property plot.");
        bool condenses = !ThermophysicalProperties.IsIdealGasFluid(fluid);
        double critical = condenses ? ThermophysicalProperties.GetTCrit(Name(fluid)) : 0, low = condenses ? ThermophysicalProperties.GetTTriple(Name(fluid)) : 300, cold = condenses ? Math.Max(low + 1, 0.62 * critical) : 300, warm = condenses ? 0.97 * critical : 1500;
        double T(double kelvin) => ThermophysicalProperties.FromKelvin(kelvin, units);
        double Of(string function, params (string, double)[] state) => ThermophysicalProperties.Evaluate(function, fluid, state.ToDictionary(s => s.Item1, s => s.Item2), units);
        double[] Values(char property)
        {
            try
            {
                double p0 = condenses ? Of("Pressure", ("T", T(cold)), ("x", 0)) : DimensionalUnitsPressure(10, units), p1 = condenses ? Of("Pressure", ("T", T(warm)), ("x", 0)) : DimensionalUnitsPressure(1000, units);
                (double from, double to, bool even) = property switch
                {
                    'P' => (p0, p1, false),
                    'T' => (T(cold), T(condenses ? critical * 1.25 : warm), true),
                    'V' => condenses ? (Of("Volume", ("T", T(warm)), ("x", 1)), Of("Volume", ("T", T(cold)), ("x", 1)), false) : (Of("Volume", ("T", T(cold)), ("P", p1)), Of("Volume", ("T", T(warm)), ("P", p0)), false),
                    _ => condenses ? (Of("Entropy", ("T", T(cold)), ("x", 0.2)), Of("Entropy", ("T", T(cold)), ("x", 1)) * 1.06, true) : (Of("Entropy", ("T", T(cold)), ("P", p1)), Of("Entropy", ("T", T(warm)), ("P", p0)), true)
                };
                if (even)
                {
                    double step = PlotScene.NiceStep((to - from) / 6), start = Math.Ceiling(from / step) * step;
                    return Enumerable.Range(0, 6).Select(i => Math.Round(start + i * step, 10)).Where(v => v <= to + step).ToArray();
                }
                return Enumerable.Range(0, 6).Select(i => TwoDigits(from * Math.Pow(to / from, i / 5.0))).Distinct().ToArray();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return Array.Empty<double>(); } // the fluid has no such data
        }
        static double TwoDigits(double v) { double p = Math.Pow(10, Math.Floor(Math.Log10(v)) - 1); return double.Parse((Math.Round(v / p) * p).ToString("G3", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture); }
        static string Word(char p) => p switch { 'P' => "Pressure", 'V' => "Volume", 'S' => "Entropy", _ => "Temperature" };
        return (Word(axes.First), Values(axes.First), Word(axes.Second), Values(axes.Second));
    }

    public static PlotData Create(string fluid, string type, IReadOnlyList<double> first, IReadOnlyList<double> second, bool quality, UnitSystemConfig units)
    {
        string key = new string(type.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        if (key is "ST" or "VT" or "VP" or "HP" or "SH" or "HT") key = $"{key[1]}{key[0]}";
        if (!Types.TryGetValue(key, out var axes)) throw new ArgumentException($"'{type}' is not a type of property plot. They are {string.Join(", ", Types.Keys)} and PSY.");
        bool logX = axes.X is 'V' or 'D', logY = axes.Y == 'P';
        var plot = new PlotData { Settings = { Title = fluid, XLabel = Label(axes.X, units), YLabel = Label(axes.Y, units), LogX = logX, LogY = logY, ShowGrid = false, ShowLegend = false } };

        bool condenses = !ThermophysicalProperties.IsIdealGasFluid(fluid);
        double critical = condenses ? ThermophysicalProperties.GetTCrit(Name(fluid)) : 0, low = condenses ? ThermophysicalProperties.GetTTriple(Name(fluid)) : 250;
        if (condenses) low += 0.002 * (critical - low);
        double high = condenses ? Math.Min(critical * 1.35, critical + 250) : 2000;
        double T(double kelvin) => ThermophysicalProperties.FromKelvin(kelvin, units);

        double? At(char property, params (string Name, double Value)[] state)
        {
            try
            {
                foreach (var (name, value) in state) if (name[0] == property) return value;
                string function = property switch { 'S' => "Entropy", 'H' => "Enthalpy", 'V' => "Volume", 'D' => "Density", 'P' => "Pressure", _ => "Temperature" };
                double v = ThermophysicalProperties.Evaluate(function, fluid, state.ToDictionary(s => s.Name, s => s.Value), units);
                return double.IsFinite(v) ? v : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; } // outside the range of the property data
        }
        (double X, double Y)? Point(params (string, double)[] state) => At(axes.X, state) is { } x && At(axes.Y, state) is { } y && (!logX || x > 0) && (!logY || y > 0) ? (x, y) : null;

        // More points near the critical temperature, where the dome bends.
        const int n = 80;
        double Saturated(int i) => low + (critical - 1e-4 * critical - low) * Math.Sin(Math.PI / 2 * i / n);
        List<(double X, double Y)?> Quality(double x) => Enumerable.Range(0, n + 1).Select(i => Point(("T", T(Saturated(i))), ("x", x))).ToList();
        if (condenses)
        {
            Add(plot, "", Quality(0).Concat(Enumerable.Reverse(Quality(1))), 3, 0);
            if (quality) foreach (double x in new[] { 0.2, 0.4, 0.6, 0.8 }) Add(plot, $"x = {ModelNumber(x)}", Quality(x), 2, 9);
        }

        // The page: what the dome covers, with room for the vapour beside it.
        var dome = plot.Series.SelectMany(s => s.XValues.Zip(s.YValues)).Where(p => double.IsFinite(p.First + p.Second)).ToList();
        double pressureLow = condenses ? ThermophysicalProperties.Evaluate("Pressure", fluid, new Dictionary<string, double> { ["T"] = T(Math.Max(low, 0.45 * critical)), ["x"] = 1 }, units) : DimensionalUnitsPressure(1, units);
        double pressureHigh = condenses ? ThermophysicalProperties.Evaluate("Pressure", fluid, new Dictionary<string, double> { ["T"] = T(critical * 0.9999), ["x"] = 1 }, units) * 4 : DimensionalUnitsPressure(1e4, units);

        void Lines(char constant, IReadOnlyList<double> values, int color)
        {
            foreach (double value in values)
            {
                string name = constant switch { 'P' => "P", 'V' => "v", 'S' => "s", _ => "T" };
                var points = new List<(double X, double Y)?>();
                if (constant == 'P' || constant == 'V')
                {
                    // Along the line the temperature rises; between the two saturated states of an isobar only the quality changes.
                    double saturation = double.NaN;
                    if (constant == 'P' && condenses && At('T', ("P", value), ("x", 0)) is { } boiling && value < pressureHigh / 4) saturation = boiling;
                    double[] temperatures = Enumerable.Range(0, 161).Select(i => T(low + (high - low) * i / 160)).ToArray();
                    foreach (double t in temperatures.Where(t => !(t >= saturation))) points.Add(Point((name, value), ("T", t)));
                    if (!double.IsNaN(saturation))
                    {
                        for (int q = 0; q <= 10; q++) points.Add(Point(("P", value), ("x", q / 10.0)));
                        foreach (double t in temperatures.Where(t => t > saturation)) points.Add(Point((name, value), ("T", t)));
                    }
                }
                else
                {
                    // Along the line the pressure rises.
                    double saturation = double.NaN;
                    if (constant == 'T' && condenses && At('P', ("T", value), ("x", 1)) is { } vapour && value < T(critical)) saturation = vapour;
                    double[] pressures = Enumerable.Range(0, 161).Select(i => pressureLow * Math.Pow(pressureHigh / pressureLow, i / 160.0)).ToArray();
                    foreach (double p in pressures.Where(p => !(p >= saturation))) points.Add(Point((name, value), ("P", p)));
                    if (!double.IsNaN(saturation))
                    {
                        for (int q = 10; q >= 0; q--) points.Add(Point(("T", value), ("x", q / 10.0)));
                        foreach (double p in pressures.Where(p => p > saturation)) points.Add(Point((name, value), ("P", p)));
                    }
                }
                Add(plot, $"{name} = {ModelNumber(value)} {UnitOf(constant, units)}".TrimEnd(), points, 1, color);
            }
        }
        Lines(axes.First, first, 1);
        Lines(axes.Second, second, 3);

        if (dome.Count > 0)
        {
            Limits(dome.Select(p => p.First), logX, axes.X, out double x0, out double x1);
            Limits(dome.Select(p => p.Second), logY, axes.Y, out double y0, out double y1);
            (plot.Settings.XMin, plot.Settings.XMax, plot.Settings.YMin, plot.Settings.YMax) = (x0, x1, y0, y1);
            if (axes.Y == 'T') plot.Settings.YMax = T(high);
            if (axes.X == 'T') plot.Settings.XMax = T(high);
        }
        foreach (var series in plot.Series.Skip(condenses ? 1 : 0).Where(s => s.Name.Length > 0)) Name(plot, series);
        return plot;
    }

    /// <summary>What EES calls the plot, for example T-s; macros refer to plots by this name.</summary>
    public static string TitleOf(string type) => type.ToUpperInvariant() switch { "TS" => "T-s", "TV" => "T-v", "PV" => "P-v", "PH" => "P-h", "HS" => "h-s", "TH" => "T-h", "TRHO" => "T-rho", var other => other };

    private static string Name(string fluid) => fluid.ToUpperInvariant() is "STEAM" or "STEAM_IAPWS" or "STEAM_NBS" ? "WATER" : fluid.ToUpperInvariant();
    private static string ModelNumber(double v) => v.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>One atmosphere in the units of the model.</summary>
    public static double Atmosphere(UnitSystemConfig units) => UnitConverter(101.325, units);
    private static double DimensionalUnitsPressure(double kPa, UnitSystemConfig units) => UnitConverter(kPa, units);
    private static double UnitConverter(double kPa, UnitSystemConfig units) => units.PressureUnit.ToUpperInvariant() switch { "PA" => kPa * 1000, "BAR" => kPa / 100, "MPA" => kPa / 1000, "ATM" => kPa / 101.325, "PSIA" or "PSI" => kPa / 6.894757, _ => kPa };

    private static void Limits(IEnumerable<double> values, bool log, char property, out double low, out double high)
    {
        var all = values.ToList();
        (low, high) = (all.Min(), all.Max());
        if (log)
        {
            low = Math.Pow(10, Math.Floor(Math.Log10(low)));
            if (property == 'P') low = Math.Max(low, Math.Pow(10, Math.Floor(Math.Log10(high)) - 5));
            high = Math.Pow(10, Math.Ceiling(Math.Log10(high) + 0.3));
            return;
        }
        double span = high - low;
        (low, high) = (low - 0.05 * span, high + 0.25 * span);
        double step = PlotScene.NiceStep((high - low) / 8);
        (low, high) = (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step);
    }

    private static string UnitOf(char property, UnitSystemConfig units)
    {
        string per = units.IsSI ? units.MassBasis.Equals("molar", StringComparison.OrdinalIgnoreCase) ? "kmol" : "kg" : units.MassBasis.Equals("molar", StringComparison.OrdinalIgnoreCase) ? "lbmol" : "lbm", volume = units.IsSI ? "m^3" : "ft^3";
        return property switch
        {
            'T' => units.TemperatureUnit, 'P' => units.PressureUnit, 'V' => $"{volume}/{per}", 'D' => $"{per}/{volume}",
            'H' => $"{units.EnergyUnit}/{per}", _ => $"{units.EnergyUnit}/{per}-{units.TemperatureUnit switch { "C" => "K", "F" => "R", var t => t }}"
        };
    }

    private static string Label(char property, UnitSystemConfig units) => $"{(property == 'P' ? "P" : property == 'T' ? "T" : property == 'D' ? "\\sr\\s" : char.ToLowerInvariant(property).ToString())} [{UnitOf(property, units)}]".Replace("\\sr\\s", "ρ");

    private static void Add(PlotData plot, string name, IEnumerable<(double X, double Y)?> points, int line, int color)
    {
        var all = points.ToList();
        if (all.All(p => p == null)) return;
        var curve = new EesPlotCurve { YName = name, Line = line, Color = color };
        // A gap where the property data have no value.
        plot.Series.Add(EesPlot.SeriesOf(curve, all.Select(p => p?.X ?? double.NaN), all.Select(p => p?.Y ?? double.NaN)));
    }

    /// <summary>Writes the value of a line where it leaves the page, or further back when another value is there already.</summary>
    private static void Name(PlotData plot, PlotSeries series)
    {
        var s = plot.Settings;
        PlotAxis x = PlotScene.AxisFor(null, s.XMin, s.XMax, s.LogX, false, plot.Series.SelectMany(p => p.XValues)), y = PlotScene.AxisFor(null, s.YMin, s.YMax, s.LogY, false, plot.Series.SelectMany(p => p.YValues));
        static double Part(double v, PlotAxis a) => a.IsLog ? Math.Log(v / a.Min) / Math.Log(a.Max / a.Min) : (v - a.Min) / (a.Max - a.Min);
        var inside = series.XValues.Zip(series.YValues, (a, b) => (X: Part(a, x), Y: Part(b, y))).Where(p => p.X is >= 0 and <= 0.9 && p.Y is >= 0.02 and <= 0.95).ToList();
        if (inside.Count == 0) return;
        if (!series.Name.StartsWith('x')) inside.Reverse();
        static double Width(string text) => 0.0115 * text.Length;
        bool Free((double X, double Y) at) => plot.Texts.All(t => t.Within is not { } other || Math.Abs(other.Y - at.Y - 0.01) > 0.035
            || at.X + 0.005 > other.X + Width(t.Text) || other.X > at.X + 0.005 + Width(series.Name));
        var end = inside.Where(Free).Append(inside[0]).First();
        plot.Texts.Add(new PlotText { Text = series.Name, Size = 10, Color = series.Color ?? "#000000", Within = (end.X + 0.005, end.Y + 0.01) });
    }

    /// <summary>AirH2O at one pressure: lines of relative humidity, wet bulb temperature and volume.</summary>
    public static PlotData Psychrometric(IReadOnlyList<double> wetBulbs, IReadOnlyList<double> volumes, double? pressure, bool mollier, UnitSystemConfig units)
    {
        double p = pressure ?? Atmosphere(units);
        double T(double celsius) => ThermophysicalProperties.FromKelvin(celsius + 273.15, units);
        double Air(string function, params (string, double)[] state) { try { return ThermophysicalProperties.Evaluate(function, "AirH2O", state.Append(("P", p)).ToDictionary(s => s.Item1, s => s.Item2), units); } catch (Exception ex) when (ex is not OutOfMemoryException) { return double.NaN; } }
        const double last = 50, most = 0.045;
        double[] temperatures = Enumerable.Range(0, 121).Select(i => T(-10 + (last + 10) * i / 120.0)).ToArray();
        var plot = new PlotData { Settings = { Title = $"AirH2O   P = {ModelNumber(p)} {units.PressureUnit}", XLabel = $"T [{units.TemperatureUnit}]", YLabel = "Humidity ratio", ShowGrid = false, ShowLegend = false } };
        void Curve(string name, IEnumerable<(double T, double W)> points, int line, int color) =>
            Add(plot, name, points.Select(q => double.IsFinite(q.W) && q.W >= 0 && q.W <= most ? mollier ? (q.W, q.T) : ((double, double)?)(q.T, q.W) : null), line, color);
        for (int r = 10; r >= 2; r -= 2) { double rh = r / 10.0; Curve(r == 10 ? "" : ModelNumber(rh), temperatures.Select(t => (t, Air("HumRat", ("T", t), ("R", rh)))), r == 10 ? 3 : 1, 0); }
        foreach (double b in wetBulbs) Curve($"{ModelNumber(b)} {units.TemperatureUnit}", temperatures.Where(t => t >= b).Select(t => (t, Air("HumRat", ("T", t), ("B", b)))), 4, 2);
        foreach (double v in volumes) Curve($"{ModelNumber(v)} {UnitOf('V', units)}", temperatures.Select(t => (t, Air("HumRat", ("T", t), ("V", v)))).Where(q => Air("RelHum", ("T", q.t), ("w", q.Item2)) <= 1.0001), 2, 3);
        (plot.Settings.XMin, plot.Settings.XMax, plot.Settings.YMin, plot.Settings.YMax) = (T(-10), T(last), 0, most);
        if (mollier)
        {
            (plot.Settings.XLabel, plot.Settings.YLabel) = (plot.Settings.YLabel, plot.Settings.XLabel);
            (plot.Settings.XMin, plot.Settings.XMax, plot.Settings.YMin, plot.Settings.YMax) = (0, most, T(-10), T(last));
        }
        foreach (var series in plot.Series.Where(s => s.Name.Length > 0)) Name(plot, series);
        return plot;
    }
}
