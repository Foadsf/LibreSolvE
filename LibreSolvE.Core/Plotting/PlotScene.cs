using LibreSolvE.Core.Formatting;
using System.Globalization;

namespace LibreSolvE.Core.Plotting;

public readonly record struct ScenePoint(double X, double Y);

public abstract record SceneItem
{
    /// <summary>Only the part inside this rectangle is drawn.</summary>
    public SceneBox? Within { get; init; }
}

public readonly record struct SceneBox(double Left, double Top, double Right, double Bottom);

/// <summary>Several outlines that are filled as one, so that one can be a hole in another.</summary>
public sealed record SceneFigures(IReadOnlyList<SceneFigure> Figures, string? Stroke, double Width = 1, string? Fill = null, bool EvenOdd = true, string Dash = "solid") : SceneItem;

public sealed record SceneFigure(IReadOnlyList<ScenePoint> Points, bool Closed);

/// <summary>A line through points, or a filled outline. <paramref name="Clipped"/>: only the part inside the axes is drawn.</summary>
public sealed record ScenePath(IReadOnlyList<ScenePoint> Points, string? Stroke, double Width = 1, string? Fill = null, bool Closed = false, string Dash = "solid", bool Clipped = false) : SceneItem
{
    /// <summary>The area colours what lies under it, and white changes nothing, as Transparent does in EES.</summary>
    public bool SeesThrough { get; init; }
}

public enum SceneAnchor { Start, Middle, End }

/// <summary>Text with its baseline at Y, turned counterclockwise around (X, Y).</summary>
public sealed record SceneText(double X, double Y, IReadOnlyList<TextRun> Runs, double Size, SceneAnchor Anchor = SceneAnchor.Start, double Angle = 0, string Color = "#000000") : SceneItem
{
    /// <summary>Null for the usual sans serif font.</summary>
    public string? Font { get; init; }
    /// <summary>The width the text takes in the original, or 0 when it is not known. Text in another font is squeezed to it.</summary>
    public double Length { get; init; }
}

/// <summary>A picture of W by H pixels in 0xRRGGBB, or -1 where nothing is drawn, stretched over a rectangle.</summary>
public sealed record SceneImage(double X, double Y, double Width, double Height, int[,] Pixels) : SceneItem;

/// <summary>
/// A plot as plain lines, texts and pictures. The SVG file and the window of the graphical program draw the same
/// scene, so a plot looks the same everywhere.
/// </summary>
public sealed class PlotScene
{
    public double Width { get; private set; }
    public double Height { get; private set; }
    /// <summary>The rectangle inside the axes, where clipped lines stay.</summary>
    public (double Left, double Top, double Right, double Bottom) Axes { get; private set; }
    public List<SceneItem> Items { get; } = new();

    private readonly PlotData _plot;
    private readonly PlotSettings _settings;
    private readonly string _ink;

    private PlotScene(PlotData plot, double width, double height, string ink)
    {
        _plot = plot;
        _settings = plot.Settings;
        _ink = ink;
        Width = width;
        Height = height;
    }

    /// <param name="ink">Colour of axes and of text that has no colour of its own.</param>
    public static PlotScene Build(PlotData plot, double width = 800, double height = 560, string ink = "#000000")
    {
        var scene = new PlotScene(plot, width, height, ink);
        if (plot.IsThreeDimensional) scene.DrawSpace();
        else if (plot.Settings.IsPolar) scene.DrawPolar();
        else scene.DrawFlat();
        return scene;
    }

    // ------------------------------------------------------------------ axes

    private sealed class Scale
    {
        public PlotAxis Axis { get; }
        private readonly double _from, _to, _min, _span;

        public Scale(PlotAxis axis, double from, double to)
        {
            Axis = axis;
            (_from, _to) = (from, to);
            _min = axis.IsLog ? Math.Log10(axis.Min) : axis.Min;
            _span = (axis.IsLog ? Math.Log10(axis.Max) : axis.Max) - _min;
        }

        public double At(double value)
        {
            if (Axis.IsLog) value = value > 0 ? Math.Log10(value) : double.NaN;
            return _from + (value - _min) / _span * (_to - _from);
        }

        public bool Contains(double value) => value >= Math.Min(Axis.Min, Axis.Max) - 1e-9 * Math.Abs(Axis.Max - Axis.Min) && value <= Math.Max(Axis.Min, Axis.Max) + 1e-9 * Math.Abs(Axis.Max - Axis.Min);

        public List<double> Majors()
        {
            var at = new List<double>();
            if (Axis.IsLog)
            {
                int first = (int)Math.Floor(Math.Log10(Math.Min(Axis.Min, Axis.Max)) + 1e-9), last = (int)Math.Ceiling(Math.Log10(Math.Max(Axis.Min, Axis.Max)) - 1e-9);
                int every = Math.Max(1, (last - first + 9) / 10);
                for (int e = first; e <= last; e += every) if (Contains(Math.Pow(10, e))) at.Add(Math.Pow(10, e));
                if (at.Count < 2) at = new List<double> { Axis.Min, Axis.Max };
                return at;
            }
            double step = Step;
            int sign = Math.Sign(Axis.Max - Axis.Min);
            // EES counts from the lower limit; a scale that was chosen automatically starts at a round number.
            double start = Axis.Step != 0 ? Axis.Min : Math.Ceiling(Axis.Min / step - 1e-9) * step;
            for (int k = 0; k <= 200; k++)
            {
                double v = start + sign * k * step;
                if (!Contains(v)) break;
                at.Add(Math.Abs(v) < step * 1e-9 ? 0 : v);
            }
            return at;
        }

        public double Step
        {
            get
            {
                double step = Math.Abs(Axis.Step), range = Math.Abs(Axis.Max - Axis.Min);
                return step > 0 && range / step is >= 1 and <= 60 ? step : NiceStep(range / 6);
            }
        }

        public IEnumerable<double> Minors()
        {
            List<double> majors = Majors();
            if (Axis.IsLog)
            {
                int first = (int)Math.Floor(Math.Log10(Math.Min(Axis.Min, Axis.Max)));
                int last = (int)Math.Ceiling(Math.Log10(Math.Max(Axis.Min, Axis.Max)));
                if (last - first > 12) yield break;
                for (int e = first; e < last; e++)
                    for (int k = 2; k <= 9; k++) if (Contains(k * Math.Pow(10, e))) yield return k * Math.Pow(10, e);
                yield break;
            }
            int parts = Math.Clamp(Axis.MinorTicks, 0, 20) + 1;
            for (int i = -1; i < majors.Count && majors.Count > 1; i++)
                for (int k = 1; k < parts; k++)
                {
                    double v = (i < 0 ? majors[0] - (majors[1] - majors[0]) : majors[i]) + (majors[1] - majors[0]) * k / parts;
                    if (Contains(v)) yield return v;
                }
        }

        /// <summary>Whether 10 to a power stands at the end of the axis. Days and hours have none.</summary>
        public bool HasPower => Axis.Power != 0 && Axis.Format is not (PlotNumberFormat.Date or PlotNumberFormat.Time or PlotNumberFormat.Hidden);

        public List<TextRun> Power => new() { new TextRun("×10", 0, false, false, false), new TextRun(Axis.Power.ToString(CultureInfo.InvariantCulture).Replace('-', '−'), 1, false, false, false) };

        public List<TextRun> Number(double v)
        {
            if (HasPower)
            {
                double by = Math.Pow(10, Axis.Power);
                return new Scale(Axis with { Min = Axis.Min / by, Max = Axis.Max / by, Step = Axis.Step / by, Power = 0, Format = Axis.Format == PlotNumberFormat.Scientific ? PlotNumberFormat.Fixed : Axis.Format }, 0, 1).Number(v / by);
            }
            var c = CultureInfo.InvariantCulture;
            string text;
            switch (Axis.Format)
            {
                case PlotNumberFormat.Fixed: text = v.ToString("F" + Math.Min(Axis.Decimals, 9), c); break;
                // Between days the hours are of use.
                case PlotNumberFormat.Date when Step < 1 && v is > -600000 and < 2900000: text = DateTime.FromOADate(v).ToString("HH:mm", c); break;
                case PlotNumberFormat.Date: text = DisplayFormat.Show(v, (DisplayFormat.Date, (byte)Math.Clamp(Axis.Decimals, 0, 9))); break;
                case PlotNumberFormat.Time: text = DisplayFormat.Show(v, (DisplayFormat.Time, (byte)Math.Clamp(Axis.Decimals, 0, 2))); break;
                case PlotNumberFormat.Engineering: text = DisplayFormat.Show(v, (DisplayFormat.Engineering, (byte)Math.Clamp(Axis.Decimals, 0, 9))); break;
                case PlotNumberFormat.Significant: text = DisplayFormat.Show(v, (DisplayFormat.Significant, (byte)Math.Clamp(Axis.Decimals, 0, 9))); break;
                case PlotNumberFormat.Scientific: text = v == 0 ? "0" : v.ToString("E" + Math.Min(Axis.Decimals, 9), c); break;
                default:
                    if (Axis.IsLog) text = v is >= 0.001 and < 100000 ? v.ToString("G6", c) : v.ToString("E" + (IsPowerOfTen(v) ? 0 : 1), c);
                    else
                    {
                        double largest = Math.Max(Math.Abs(Axis.Min), Math.Abs(Axis.Max));
                        if (largest is >= 1e5 or < 1e-3 && v != 0)
                        {
                            int digits = Math.Clamp((int)Math.Floor(Math.Log10(Math.Abs(v)) + 1e-9) - (int)Math.Floor(Math.Log10(Step) + 1e-9) + (HasHalfStep ? 1 : 0), 0, 6);
                            text = v.ToString("E" + digits, c);
                        }
                        else text = v.ToString("F" + Math.Clamp(-(int)Math.Floor(Math.Log10(Step) + 1e-9) + (HasHalfStep ? 1 : 0), 0, 9), c);
                    }
                    break;
            }
            int e = text.IndexOf('E');
            if (e < 0) return Run(text.Replace('-', '−'));
            string mantissa = text[..e];
            string power = int.Parse(text[(e + 1)..], c).ToString(c).Replace('-', '−');
            var runs = Run((mantissa is "1" or "-1" ? mantissa.Replace("1", "") : mantissa + "×").Replace('-', '−') + "10");
            runs.Add(new TextRun(power, 1, false, false, false));
            return runs;
        }

        private static bool IsPowerOfTen(double v) => Math.Abs(Math.Log10(v) - Math.Round(Math.Log10(v))) < 1e-9;

        /// <summary>2.5 needs a digit more than 2.</summary>
        private bool HasHalfStep
        {
            get
            {
                double lead = Step / Math.Pow(10, Math.Floor(Math.Log10(Step) + 1e-9));
                return Math.Abs(lead - Math.Round(lead)) > 1e-6;
            }
        }
    }

    internal static double NiceStep(double raw)
    {
        if (!(raw > 0) || !double.IsFinite(raw)) return 1;
        double power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double lead = raw / power;
        return (lead <= 1.0001 ? 1 : lead <= 2.0001 ? 2 : lead <= 2.5001 ? 2.5 : lead <= 5.0001 ? 5 : 10) * power;
    }

    private static List<TextRun> Run(string text) => new() { new TextRun(text, 0, false, false, false) };

    /// <summary>Limits around the data when none were given.</summary>
    internal static PlotAxis AxisFor(PlotAxis? given, double? min, double? max, bool log, bool grid, IEnumerable<double> data)
    {
        if (given is { IsUsable: true }) return given;
        if (given is { IsAutomatic: true })
        {
            // Some of the axis was chosen; the rest follows the data.
            double? Chosen(double limit) => double.IsNaN(limit) || given.IsLog && limit <= 0 ? null : limit;
            PlotAxis found = AxisFor(null, Chosen(given.Min), Chosen(given.Max), given.IsLog, given.Grid, data);
            return given with { Min = found.Min, Max = found.Max };
        }
        var values = data.Where(v => double.IsFinite(v) && (!log || v > 0)).ToList();
        double lo = min ?? (values.Count > 0 ? values.Min() : 0), hi = max ?? (values.Count > 0 ? values.Max() : 1);
        if (log)
        {
            if (!(lo > 0)) lo = hi > 0 ? hi / 1000 : 0.1;
            if (min == null) lo = Math.Pow(10, Math.Floor(Math.Log10(lo) + 1e-9));
            if (max == null) hi = Math.Pow(10, Math.Ceiling(Math.Log10(hi) - 1e-9));
            if (!(hi > lo)) hi = lo * 10;
            return new PlotAxis { Min = lo, Max = hi, IsLog = true, Grid = grid };
        }
        if (hi - lo <= 1e-12 * Math.Max(Math.Abs(hi), Math.Abs(lo))) { double around = hi == 0 ? 1 : Math.Abs(hi) * 0.1; if (min == null) lo -= around; if (max == null) hi += around; }
        double step = NiceStep((hi - lo) / 6);
        if (min == null) lo = Math.Floor(lo / step + 1e-9) * step;
        if (max == null) hi = Math.Ceiling(hi / step - 1e-9) * step;
        return new PlotAxis { Min = lo, Max = hi > lo ? hi : lo + 1, Grid = grid, MinorTicks = 1 };
    }

    private double NumberSize => _settings.NumberSize;

    private void DrawFlat()
    {
        var left = _plot.Series.Where(s => !s.OnRightAxis || _settings.RightAxis == null);
        var bottom = _plot.Series.Where(s => !s.OnTopAxis || _settings.TopAxis == null);
        PlotAxis xAxis = AxisFor(_settings.XAxis ?? GridAxis(g => (g.XMin, g.XMax)), _settings.XMin, _settings.XMax, _settings.LogX, _settings.ShowGrid, bottom.SelectMany(s => s.XValues));
        PlotAxis yAxis = AxisFor(_settings.YAxis ?? GridAxis(g => (g.YMin, g.YMax)), _settings.YMin, _settings.YMax, _settings.LogY, _settings.ShowGrid, left.SelectMany(s => s.YValues));

        bool placed = _plot.Frame != null;
        double x0, y0, x1, y1;
        double colourBar = _plot.Grid != null ? 78 : 0;
        if (_plot.Frame is { } frame)
        {
            // Everything has a place already: shift it so that all of it is on the page.
            double minX = Math.Min(frame.Left - 60, _plot.Texts.Select(t => (double)Math.Min(t.Left, t.Right)).DefaultIfEmpty(0).Min() - 8);
            double minY = Math.Min(frame.Top - (new Scale(yAxis, 0, 1).HasPower ? NumberSize * 1.8 + 10 : 14), _plot.Texts.Select(t => (double)Math.Min(t.Top, t.Bottom)).DefaultIfEmpty(0).Min() - 8);
            double lastNumber = WidthOf(new Scale(xAxis, 0, 1).Number(xAxis.Max), NumberSize) / 2 + 6;
            if (new Scale(xAxis, 0, 1) is { HasPower: true } powered) lastNumber += WidthOf(powered.Power, NumberSize) + 6;
            double maxX = Math.Max(frame.Right + (_settings.RightAxis != null ? 60 : Math.Max(24, lastNumber)), _plot.Texts.Select(t => (double)Math.Max(t.Left, t.Right)).DefaultIfEmpty(0).Max() + 10);
            double maxY = Math.Max(frame.Bottom + Math.Max(34, Depth(xAxis) + 8), _plot.Texts.Select(t => (double)Math.Max(t.Top, t.Bottom)).DefaultIfEmpty(0).Max() + 10);
            maxX = Math.Max(maxX, frame.Right + colourBar);
            (_shiftX, _shiftY) = (-minX, -minY);
            (Width, Height) = (maxX - minX, maxY - minY);
            (x0, y0, x1, y1) = (frame.Left - minX, frame.Top - minY, frame.Right - minX, frame.Bottom - minY);
        }
        else
        {
            bool title = !string.IsNullOrWhiteSpace(_settings.Title);
            (x0, y0) = (NumberSize * 6 + 10, title ? 44 : 18);
            if (_settings.TopAxis != null) y0 += NumberSize * 3;
            double besides = (_settings.RightAxis != null ? NumberSize * 6 : 24) + colourBar, below = NumberSize * 4 + 4 + Math.Max(0, Depth(xAxis) - NumberSize);
            if (new Scale(xAxis, 0, 1) is { HasPower: true } powered) besides = Math.Max(besides, WidthOf(powered.Number(xAxis.Max), NumberSize) / 2 + WidthOf(powered.Power, NumberSize) + 12);
            if (new Scale(yAxis, 0, 1).HasPower && !title && _settings.TopAxis == null) y0 += NumberSize;
            if (_settings.Size is { } size) (Width, Height) = (x0 + size.Width + besides, y0 + size.Height + below);
            (x1, y1) = (Width - besides, Height - below);
        }
        Axes = (x0, y0, x1, y1);

        var x = new Scale(xAxis, x0, x1);
        var y = new Scale(yAxis, y1, y0);
        Scale? Other(PlotAxis? axis, double from, double to, IEnumerable<double> values) => axis is { IsUsable: true } or { IsAutomatic: true } ? new Scale(AxisFor(axis, null, null, false, false, values), from, to) : null;
        var right = Other(_settings.RightAxis, y1, y0, _plot.Series.Where(s => s.OnRightAxis).SelectMany(s => s.YValues));
        var top = Other(_settings.TopAxis, x0, x1, _plot.Series.Where(s => s.OnTopAxis).SelectMany(s => s.XValues));

        Items.Add(new ScenePath(new ScenePoint[] { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1) }, null, Fill: "#FFFFFF", Closed: true));
        if (_plot.Grid != null) DrawContours(_plot.Grid, x, y);
        const string gridInk = "#C8CCD2", faintInk = "#E6E9ED";
        if (xAxis is { Grid: true, MinorGrid: true }) foreach (double v in x.Minors()) Line(x.At(v), y0, x.At(v), y1, faintInk, 0.8);
        if (yAxis is { Grid: true, MinorGrid: true }) foreach (double v in y.Minors()) Line(x0, y.At(v), x1, y.At(v), faintInk, 0.8);
        if (xAxis.Grid) foreach (double v in x.Majors()) Line(x.At(v), y0, x.At(v), y1, gridInk, 0.8);
        if (yAxis.Grid) foreach (double v in y.Majors()) Line(x0, y.At(v), x1, y.At(v), gridInk, 0.8);

        if (xAxis is { ZeroLine: true, IsLog: false } && x.Contains(0)) Line(x.At(0), y0, x.At(0), y1, _ink, 0.8);
        if (yAxis is { ZeroLine: true, IsLog: false } && y.Contains(0)) Line(x0, y.At(0), x1, y.At(0), _ink, 0.8);

        int bars = 0;
        foreach (PlotSeries s in _plot.Series)
        {
            if (s.MarkerStyle == "bar") bars++;
            DrawSeries(s, s.OnTopAxis && top != null ? top : x, s.OnRightAxis && right != null ? right : y);
        }

        Items.Add(new ScenePath(new ScenePoint[] { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1) }, _ink, 1.2, Closed: true));
        XTicks(x, y1, -1, true);
        if (top != null) XTicks(top, y0, 1, true); else XTicks(x, y0, 1, false);
        YTicks(y, x0, 1, true);
        if (right != null) YTicks(right, x1, -1, true); else YTicks(y, x1, -1, false);

        foreach (PlotText t in _plot.Texts)
            if (t.Within is { } at) Text(t.Text, x0 + at.X * (x1 - x0), y1 - at.Y * (y1 - y0), t.Size, SceneAnchor.Start, t.Angle, color: t.Color == "#000000" ? null : t.Color);
        if (placed) DrawPlaced(x, y);
        else
        {
            Text(_settings.Title, (x0 + x1) / 2, y0 - (_settings.TopAxis != null ? NumberSize * 3 : 0) - 16, NumberSize + 3, SceneAnchor.Middle, bold: true);
            Text(_settings.XLabel, (x0 + x1) / 2, Height - NumberSize, NumberSize + 1, SceneAnchor.Middle);
            Text(_settings.YLabel, NumberSize + 6, (y0 + y1) / 2, NumberSize + 1, SceneAnchor.Middle, 90);
            if (right != null) Text(right.Axis.Label, Width - 6, (y0 + y1) / 2, NumberSize + 1, SceneAnchor.Middle, 90);
            if (top != null) Text(top.Axis.Label, (x0 + x1) / 2, y0 - NumberSize * 2, NumberSize + 1, SceneAnchor.Middle);
            if (_settings.ShowLegend && _plot.Series.Count(s => s.Label.Length > 0) > (_settings.LegendForOne ? 0 : 1)) DrawLegend(x0, y0, x1, y1, x, y);
        }
    }

    private PlotAxis? GridAxis(Func<PlotGrid, (double, double)> limits)
    {
        if (_plot.Grid == null) return null;
        var (min, max) = limits(_plot.Grid);
        return new PlotAxis { Min = min, Max = max };
    }

    private double _shiftX, _shiftY;
    /// <summary>What comes to the places of texts and shapes to get those in the scene.</summary>
    public ScenePoint Shift => new(_shiftX, _shiftY);

    private void Line(double x0, double y0, double x1, double y1, string ink, double width, string dash = "solid", bool clipped = false) =>
        Items.Add(new ScenePath(new ScenePoint[] { new(x0, y0), new(x1, y1) }, ink, width, Dash: dash, Clipped: clipped));

    private void Text(string text, double x, double y, double size, SceneAnchor anchor, double angle = 0, bool bold = false, string? color = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        List<TextRun> runs = PlotMarkup.Parse(text);
        if (bold) runs = runs.Select(r => r with { Bold = true }).ToList();
        Items.Add(new SceneText(x, y, runs, size, anchor, angle, color ?? _ink));
    }

    /// <summary>Ticks at height <paramref name="at"/>; <paramref name="inward"/> is -1 when the inside of the plot is above.</summary>
    private void XTicks(Scale scale, double at, int inward, bool numbers)
    {
        foreach (double v in scale.Minors()) Line(scale.At(v), at, scale.At(v), at + inward * 4, _ink, 0.8);
        double lastEnd = double.NegativeInfinity, slope = Math.Clamp(scale.Axis.Angle, -90, 90);
        foreach (double v in scale.Majors())
        {
            double p = scale.At(v);
            Line(p, at, p, at + inward * 8, _ink, 1);
            if (!numbers || scale.Axis.Format == PlotNumberFormat.Hidden) continue;
            List<TextRun> text = scale.Number(v);
            double width = WidthOf(text, NumberSize);
            if (slope != 0)
            {
                // The end of the number that is next to the axis is at the tick.
                if (p - NumberSize < lastEnd) continue;
                lastEnd = p;
                bool below = inward < 0;
                Items.Add(new SceneText(p + NumberSize * 0.35 * Math.Abs(Math.Sin(slope * Math.PI / 180)) * (slope > 0 == below ? 1 : -1), below ? at + 4 + NumberSize * 0.7 : at - 6, text, NumberSize, slope > 0 == below ? SceneAnchor.End : SceneAnchor.Start, slope, _ink));
                continue;
            }
            if (p - width / 2 < lastEnd + 4) continue;
            lastEnd = p + width / 2;
            Items.Add(new SceneText(p, inward < 0 ? at + NumberSize + 4 : at - 6, text, NumberSize, SceneAnchor.Middle, 0, _ink));
        }
        if (numbers && scale.HasPower) Items.Add(new SceneText(Math.Max(scale.At(scale.Axis.Max), scale.At(scale.Axis.Min)) + (slope != 0 ? 8 : WidthOf(scale.Number(scale.Axis.Max), NumberSize) / 2 + 6), inward < 0 ? at + NumberSize + 4 : at - 6, scale.Power, NumberSize, SceneAnchor.Start, 0, _ink));
    }

    /// <summary>How far the numbers of a horizontal axis reach away from it.</summary>
    private double Depth(PlotAxis axis)
    {
        double slope = Math.Abs(Math.Clamp(axis.Angle, -90, 90)) * Math.PI / 180;
        if (slope == 0 || axis.Format == PlotNumberFormat.Hidden) return NumberSize;
        var scale = new Scale(axis, 0, 1);
        return scale.Majors().Select(v => WidthOf(scale.Number(v), NumberSize)).DefaultIfEmpty(0).Max() * Math.Sin(slope) + NumberSize;
    }

    private void YTicks(Scale scale, double at, int inward, bool numbers)
    {
        foreach (double v in scale.Minors()) Line(at, scale.At(v), at + inward * 4, scale.At(v), _ink, 0.8);
        foreach (double v in scale.Majors())
        {
            double p = scale.At(v);
            Line(at, p, at + inward * 8, p, _ink, 1);
            if (!numbers || scale.Axis.Format == PlotNumberFormat.Hidden) continue;
            Items.Add(new SceneText(at - inward * 5, p + NumberSize * 0.35, scale.Number(v), NumberSize, inward > 0 ? SceneAnchor.End : SceneAnchor.Start, Math.Clamp(scale.Axis.Angle, -90, 90), _ink));
        }
        if (numbers && scale.HasPower) Items.Add(new SceneText(at, Math.Min(scale.At(scale.Axis.Max), scale.At(scale.Axis.Min)) - NumberSize * 0.75, scale.Power, NumberSize, inward > 0 ? SceneAnchor.End : SceneAnchor.Start, 0, _ink));
    }

    /// <summary>Good enough to keep numbers apart; the drawing program measures text itself.</summary>
    public static double WidthOf(IReadOnlyList<TextRun> runs, double size) => runs.Sum(r => r.Text.Length * size * (r.Level == 0 ? 0.56 : 0.4));

    // ------------------------------------------------------------------ curves

    private void DrawSeries(PlotSeries s, Scale x, Scale y) => DrawPoints(s, i => new ScenePoint(x.At(s.XValues[i]), y.At(s.YValues[i])), y, x);

    private void DrawPoints(PlotSeries s, Func<int, ScenePoint> place, Scale? y = null, Scale? x = null)
    {
        int count = Math.Min(s.XValues.Count, s.YValues.Count);
        var pieces = new List<List<ScenePoint>> { new() };
        for (int i = 0; i < count; i++)
        {
            ScenePoint p = place(i);
            if (double.IsFinite(p.X) && double.IsFinite(p.Y)) pieces[^1].Add(p);
            else if (pieces[^1].Count > 0) pieces.Add(new List<ScenePoint>());
        }

        if (s.MarkerStyle == "bar" && y != null)
        {
            double floor = Math.Clamp(y.Axis.IsLog ? Axes.Bottom : y.At(0), Axes.Top, Axes.Bottom), half = Math.Max(1, s.MarkerSize / 2);
            foreach (ScenePoint p in pieces.SelectMany(p => p))
            {
                double middle = p.X + s.BarOffset, end = Math.Clamp(p.Y, Axes.Top, Axes.Bottom);
                Items.Add(new ScenePath(new ScenePoint[] { new(middle - half, floor), new(middle - half, end), new(middle + half, end), new(middle + half, floor) }, _ink, 0.8, s.Color, true, Clipped: true));
            }
            return;
        }

        if (s.LineStyle != "none")
            foreach (var piece in pieces.Where(p => p.Count > 1))
                Items.Add(new ScenePath(s.Smooth && piece.Count is > 2 and < 400 ? Smooth(piece) : Thin(piece), s.Color, s.LineWidth, Dash: s.LineStyle, Clipped: true));

        if (s.YErrors != null && y != null && x != null) ErrorBars(s, count, i => s.XValues[i], i => s.YValues[i], s.YErrors, (a, b) => new ScenePoint(x.At(a), y.At(b)), true);
        if (s.XErrors != null && y != null && x != null) ErrorBars(s, count, i => s.XValues[i], i => s.YValues[i], s.XErrors, (a, b) => new ScenePoint(x.At(a), y.At(b)), false);

        for (int i = 0; i < Math.Min(count, s.PointLabels?.Count ?? 0); i++)
            if (s.PointLabels![i].Length > 0 && place(i) is var p && p.X >= Axes.Left - 1 && p.X <= Axes.Right + 1 && p.Y >= Axes.Top - 1 && p.Y <= Axes.Bottom + 1)
                Text(s.PointLabels[i], p.X + LabelRight, p.Y - LabelUp, NumberSize - 1, SceneAnchor.Start);
        if (s.MarkerStyle == "none") return;
        foreach (ScenePoint p in s.MarkerEvery > 1 ? Enumerable.Range(0, (count + s.MarkerEvery - 1) / s.MarkerEvery).Select(i => place(i * s.MarkerEvery)) : pieces.SelectMany(p => p))
            if (p.X >= Axes.Left - 1 && p.X <= Axes.Right + 1 && p.Y >= Axes.Top - 1 && p.Y <= Axes.Bottom + 1) Marker(s, p.X, p.Y);
    }

    /// <summary>Where the label of a point stands: to the right of it and slightly above, as in EES.</summary>
    internal const int LabelRight = 6, LabelUp = 5;

    private void ErrorBars(PlotSeries s, int count, Func<int, double> xs, Func<int, double> ys, List<double> errors, Func<double, double, ScenePoint> place, bool vertical)
    {
        for (int i = 0; i < Math.Min(count, errors.Count); i++)
        {
            double e = Math.Abs(errors[i]);
            if (!(e > 0) || !double.IsFinite(e)) continue;
            ScenePoint a = vertical ? place(xs(i), ys(i) - e) : place(xs(i) - e, ys(i)), b = vertical ? place(xs(i), ys(i) + e) : place(xs(i) + e, ys(i));
            if (!double.IsFinite(a.X + a.Y + b.X + b.Y)) continue;
            double cx = vertical ? 4 : 0, cy = vertical ? 0 : 4;
            Line(a.X, a.Y, b.X, b.Y, s.Color, 1, clipped: true);
            Line(a.X - cx, a.Y - cy, a.X + cx, a.Y + cy, s.Color, 1, clipped: true);
            Line(b.X - cx, b.Y - cy, b.X + cx, b.Y + cy, s.Color, 1, clipped: true);
        }
    }

    private void Marker(PlotSeries s, double x, double y)
    {
        double r = Math.Max(1.5, s.MarkerSize / 2);
        ScenePoint[] shape;
        switch (s.MarkerStyle)
        {
            case "circle": shape = Enumerable.Range(0, 12).Select(k => new ScenePoint(x + r * Math.Cos(k * Math.PI / 6), y + r * Math.Sin(k * Math.PI / 6))).ToArray(); break;
            case "square": shape = new ScenePoint[] { new(x - r, y - r), new(x + r, y - r), new(x + r, y + r), new(x - r, y + r) }; break;
            case "triangle": shape = new ScenePoint[] { new(x - r, y + r), new(x + r, y + r), new(x, y - r) }; break;
            case "triangledown": shape = new ScenePoint[] { new(x - r, y - r), new(x + r, y - r), new(x, y + r) }; break;
            case "bowtie": shape = new ScenePoint[] { new(x - r, y - r), new(x + r, y + r), new(x + r, y - r), new(x - r, y + r) }; break;
            case "hourglass": shape = new ScenePoint[] { new(x - r, y - r), new(x + r, y - r), new(x - r, y + r), new(x + r, y + r) }; break;
            case "diamond": shape = new ScenePoint[] { new(x, y - r), new(x + r, y), new(x, y + r), new(x - r, y) }; break;
            default:
                Line(x - r, y - r, x + r, y + r, s.Color, 1.2);
                Line(x - r, y + r, x + r, y - r, s.Color, 1.2);
                return;
        }
        Items.Add(new ScenePath(shape, s.Color, 1.1, s.MarkerFilled ? s.Color : "#FFFFFF", true));
    }

    /// <summary>Leaves out points that fall on the pixel before them.</summary>
    private static List<ScenePoint> Thin(List<ScenePoint> points)
    {
        if (points.Count < 800) return points;
        var kept = new List<ScenePoint> { points[0] };
        for (int i = 1; i < points.Count - 1; i++)
            if (Math.Abs(points[i].X - kept[^1].X) + Math.Abs(points[i].Y - kept[^1].Y) > 0.4) kept.Add(points[i]);
        kept.Add(points[^1]);
        return kept;
    }

    /// <summary>A natural cubic spline: y of x where x only grows or only falls, else along the length of the line.</summary>
    private static List<ScenePoint> Smooth(List<ScenePoint> points)
    {
        var p = new List<ScenePoint> { points[0] };
        foreach (ScenePoint q in points) if (Math.Abs(q.X - p[^1].X) + Math.Abs(q.Y - p[^1].Y) > 1e-6) p.Add(q);
        int n = p.Count;
        if (n < 3) return points;
        var t = new double[n];
        bool isFunction = true;
        for (int i = 2; i < n; i++) isFunction &= (p[i].X - p[i - 1].X) * (p[1].X - p[0].X) > 0;
        for (int i = 1; i < n; i++) t[i] = isFunction ? t[i - 1] + Math.Abs(p[i].X - p[i - 1].X) : t[i - 1] + Math.Sqrt(Math.Pow(p[i].X - p[i - 1].X, 2) + Math.Pow(p[i].Y - p[i - 1].Y, 2));
        double[] mx = SecondDerivatives(t, p.Select(q => q.X).ToArray()), my = SecondDerivatives(t, p.Select(q => q.Y).ToArray());
        var curve = new List<ScenePoint> { p[0] };
        for (int i = 0; i + 1 < n; i++)
        {
            double h = t[i + 1] - t[i];
            int steps = Math.Clamp((int)(h / 3), 1, 40);
            for (int k = 1; k <= steps; k++)
            {
                double b = (double)k / steps, a = 1 - b;
                double Mix(double v0, double v1, double m0, double m1) => a * v0 + b * v1 + ((a * a * a - a) * m0 + (b * b * b - b) * m1) * h * h / 6;
                curve.Add(new ScenePoint(Mix(p[i].X, p[i + 1].X, mx[i], mx[i + 1]), Mix(p[i].Y, p[i + 1].Y, my[i], my[i + 1])));
            }
        }
        return curve;
    }

    private static double[] SecondDerivatives(double[] t, double[] v)
    {
        int n = t.Length;
        var m = new double[n];
        var c = new double[n];
        var d = new double[n];
        for (int i = 1; i < n - 1; i++)
        {
            double h0 = t[i] - t[i - 1], h1 = t[i + 1] - t[i];
            double diag = 2 * (h0 + h1) - h0 * c[i - 1];
            c[i] = h1 / diag;
            d[i] = (6 * ((v[i + 1] - v[i]) / h1 - (v[i] - v[i - 1]) / h0) - h0 * d[i - 1]) / diag;
        }
        for (int i = n - 2; i > 0; i--) m[i] = d[i] - c[i] * m[i + 1];
        return m;
    }

    // ------------------------------------------------------------------ texts, shapes, legend

    private void DrawPlaced(Scale? x = null, Scale? y = null)
    {
        foreach (PlotShape shape in _plot.Shapes)
            Items.AddRange(SceneTransform.Apply(Diagrams.DiagramScene.Of(IO.EesPlotContent.EncodeShape(shape)), p => new(p.X + _shiftX, p.Y + _shiftY), 1, 1, 1, 0));
        foreach (PlotText t in _plot.Texts.Where(t => t.Within == null))
        {
            double l = Math.Min(t.Left, t.Right) + _shiftX, r = Math.Max(t.Left, t.Right) + _shiftX, top = Math.Min(t.Top, t.Bottom) + _shiftY, bottom = Math.Max(t.Top, t.Bottom) + _shiftY;
            string ink = t.Color == "#000000" ? _ink : t.Color;
            List<TextRun> runs = PlotMarkup.Parse(t.Text);
            if (t.Curve > 0 && t.Curve <= _plot.Series.Count && t.Axis == 0) Sample(_plot.Series[t.Curve - 1], l - 34, l - 6, (top + bottom) / 2);
            if (t.IsOpaque && t.Angle == 0 && l > Axes.Left && r < Axes.Right && top > Axes.Top && bottom < Axes.Bottom)
                Items.Add(new ScenePath(new ScenePoint[] { new(l, top + 2), new(r, top + 2), new(r, bottom - 2), new(l, bottom - 2) }, null, Fill: "#FFFFFF", Closed: true));
            if (t.Angle == 0) Items.Add(new SceneText(l, (top + bottom) / 2 + t.Size * 0.32, runs, t.Size, SceneAnchor.Start, 0, ink));
            else
            {
                double a = t.Angle * Math.PI / 180;
                Items.Add(new SceneText((l + r) / 2 + t.Size * 0.32 * Math.Sin(a), (top + bottom) / 2 + t.Size * 0.32 * Math.Cos(a), runs, t.Size, SceneAnchor.Middle, t.Angle, ink));
            }
        }
    }

    private void Sample(PlotSeries s, double x0, double x1, double y)
    {
        double mid = (x0 + x1) / 2;
        if (s.MarkerStyle == "bar") { Items.Add(new ScenePath(new ScenePoint[] { new(mid - 9, y - 6), new(mid + 9, y - 6), new(mid + 9, y + 6), new(mid - 9, y + 6) }, _ink, 0.8, s.Color, true)); return; }
        if (s.LineStyle != "none") Line(x0, y, x1, y, s.Color, s.LineWidth, s.LineStyle);
        if (s.MarkerStyle != "none") Marker(s, mid, y);
    }

    private void DrawLegend(double x0, double y0, double x1, double y1, Scale x, Scale y)
    {
        var entries = _plot.Series.Where(s => s.Label.Length > 0).Take(16).ToList();
        double line = NumberSize + 7, width = entries.Max(s => WidthOf(PlotMarkup.Parse(s.Label), NumberSize)) + 52, height = entries.Count * line + 8;
        // The corner with the fewest points.
        var corners = new[] { (X: x1 - width - 12, Y: y0 + 12), (X: x0 + 12, Y: y0 + 12), (X: x1 - width - 12, Y: y1 - height - 12), (X: x0 + 12, Y: y1 - height - 12) };
        var best = corners.MinBy(c => _plot.Series.Sum(s =>
        {
            int inside = 0;
            for (int i = 0; i < Math.Min(s.XValues.Count, s.YValues.Count); i++)
            {
                double px = x.At(s.XValues[i]), py = y.At(s.YValues[i]);
                if (px > c.X - 6 && px < c.X + width + 6 && py > c.Y - 6 && py < c.Y + height + 6) inside++;
            }
            return inside;
        }));
        Items.Add(new ScenePath(new ScenePoint[] { new(best.X, best.Y), new(best.X + width, best.Y), new(best.X + width, best.Y + height), new(best.X, best.Y + height) }, "#9AA0A8", 0.8, "#FFFFFF", true));
        for (int i = 0; i < entries.Count; i++)
        {
            double middle = best.Y + 4 + (i + 0.5) * line;
            Sample(entries[i], best.X + 8, best.X + 36, middle);
            Text(entries[i].Label, best.X + 43, middle + NumberSize * 0.33, NumberSize, SceneAnchor.Start, color: "#000000");
        }
    }

    // ------------------------------------------------------------------ polar

    private void DrawPolar()
    {
        PlotAxis angle = _settings.XAxis is { IsUsable: true } a ? a : new PlotAxis { Min = 0, Max = 360, Step = 30, Grid = true };
        PlotAxis radius = AxisFor(_settings.YAxis, 0, _settings.YMax, false, true, _plot.Series.SelectMany(s => s.YValues));
        double full = Math.Abs(angle.Max) > 7 ? 360 : 2 * Math.PI;
        double cx, cy, size;
        if (_plot.Frame is { } f)
        {
            double minX = Math.Min(f.Left - 44, _plot.Texts.Select(t => (double)Math.Min(t.Left, t.Right)).DefaultIfEmpty(0).Min() - 8);
            double minY = Math.Min(f.Top - 30, _plot.Texts.Select(t => (double)Math.Min(t.Top, t.Bottom)).DefaultIfEmpty(0).Min() - 8);
            (_shiftX, _shiftY) = (-minX, -minY);
            Width = Math.Max(f.Right + 44, _plot.Texts.Select(t => (double)Math.Max(t.Left, t.Right)).DefaultIfEmpty(0).Max() + 10) - minX;
            Height = Math.Max(f.Bottom + 34, _plot.Texts.Select(t => (double)Math.Max(t.Top, t.Bottom)).DefaultIfEmpty(0).Max() + 10) - minY;
            (cx, cy, size) = ((f.Left + f.Right) / 2.0 - minX, (f.Top + f.Bottom) / 2.0 - minY, Math.Min(f.Right - f.Left, f.Bottom - f.Top) / 2.0);
        }
        else
        {
            if (_settings.Size is { } chosen) Width = Height = Math.Min(chosen.Width, chosen.Height) + 104;
            (cx, cy, size) = (Width / 2, Height / 2 + 12, Math.Min(Width, Height) / 2 - 52);
        }
        Axes = (cx - size, cy - size, cx + size, cy + size);

        ScenePoint At(double theta, double r)
        {
            double t = theta / full * 2 * Math.PI * (_settings.Clockwise ? -1 : 1) + (_settings.ZeroAtTop ? Math.PI / 2 : 0);
            double d = (r - radius.Min) / (radius.Max - radius.Min) * size;
            return new ScenePoint(cx + d * Math.Cos(t), cy - d * Math.Sin(t));
        }

        var radial = new Scale(radius, 0, size);
        IReadOnlyList<ScenePoint> Circle(double r) => Enumerable.Range(0, 120).Select(k => At(full * k / 120, r)).ToArray();
        Items.Add(new ScenePath(Circle(radius.Max), _ink, 1.2, "#FFFFFF", true));
        foreach (double r in radial.Majors().Where(r => r > radius.Min && r < radius.Max && radius.Grid)) Items.Add(new ScenePath(Circle(r), "#C8CCD2", 0.8, Closed: true));
        double step = Math.Abs(angle.Step) is > 0 and var given && full / given is >= 2 and <= 36 ? given : full / 12;
        for (double t = 0; t < full - step * 0.01; t += step)
        {
            ScenePoint end = At(t, radius.Max);
            if (angle.Grid) Line(cx, cy, end.X, end.Y, "#C8CCD2", 0.8);
            if (angle.Format == PlotNumberFormat.Hidden) continue;
            ScenePoint label = At(t, radius.Max + (radius.Max - radius.Min) * (NumberSize * 1.3 / size));
            string text = full > 7 ? t.ToString("0.#", CultureInfo.InvariantCulture) + "°" : PartOfPi(t / Math.PI);
            Items.Add(new SceneText(label.X, label.Y + NumberSize * 0.35, Run(text), NumberSize, SceneAnchor.Middle, 0, _ink));
        }
        foreach (PlotSeries s in _plot.Series) DrawPoints(s, i => At(s.XValues[i], s.YValues[i]));
        if (radius.Format != PlotNumberFormat.Hidden)
            foreach (double r in radial.Majors().Where(r => r > radius.Min))
            {
                double d = (r - radius.Min) / (radius.Max - radius.Min) * size;
                Items.Add(new SceneText(cx + 4, cy - d + NumberSize, radial.Number(r), NumberSize - 2, SceneAnchor.Start, 0, _ink));
            }
        if (_plot.Frame != null) DrawPlaced(); else Text(_settings.Title, cx, 20, NumberSize + 3, SceneAnchor.Middle, bold: true);
    }

    private static string PartOfPi(double part)
    {
        for (int below = 1; below <= 18; below++)
        {
            double above = Math.Round(part * below);
            if (Math.Abs(part * below - above) > 1e-3) continue;
            return above == 0 ? "0" : (above == 1 ? "" : above.ToString(CultureInfo.InvariantCulture)) + "π" + (below == 1 ? "" : "/" + below.ToString(CultureInfo.InvariantCulture));
        }
        return part.ToString("0.##", CultureInfo.InvariantCulture) + "π";
    }

    // ------------------------------------------------------------------ contours

    /// <summary>Blue, cyan, green, yellow, red.</summary>
    internal static int Heat(double t)
    {
        t = double.IsFinite(t) ? Math.Clamp(t, 0, 1) : 0;
        int[] stops = { 0x3B4CC0, 0x2AA7DE, 0x3DBB6B, 0xF2DE4A, 0xF08A2C, 0xB40426 };
        double p = t * (stops.Length - 1);
        int k = Math.Min((int)p, stops.Length - 2);
        double f = p - k;
        int Mix(int shift) => (int)Math.Round(((stops[k] >> shift) & 255) * (1 - f) + ((stops[k + 1] >> shift) & 255) * f);
        return Mix(16) << 16 | Mix(8) << 8 | Mix(0);
    }

    private static string Hex(int color) => "#" + color.ToString("X6", CultureInfo.InvariantCulture);

    private void DrawContours(PlotGrid grid, Scale x, Scale y)
    {
        double zMin = grid.ZMin, zMax = grid.ZMax;
        double[,] z = grid.Z;
        int nx = z.GetLength(0), ny = z.GetLength(1);
        if (!(zMax > zMin)) { zMin = z.Cast<double>().Where(double.IsFinite).DefaultIfEmpty(0).Min(); zMax = z.Cast<double>().Where(double.IsFinite).DefaultIfEmpty(1).Max(); if (!(zMax > zMin)) zMax = zMin + 1; }
        double step = grid.ZStep > 0 && (zMax - zMin) / grid.ZStep is >= 1 and <= 60 ? grid.ZStep : NiceStep((zMax - zMin) / 10);
        double Shade(double v) => ((grid.Banded ? Math.Floor((v - zMin) / step + 1e-9) * step + step / 2 : v - zMin)) / (zMax - zMin);

        const int w = 260, h = 200;
        var pixels = new int[w, h];
        for (int i = 0; i < w; i++)
            for (int j = 0; j < h; j++)
            {
                double u = (i + 0.5) / w * (nx - 1), v = (1 - (j + 0.5) / h) * (ny - 1);
                int a = Math.Min((int)u, nx - 2), b = Math.Min((int)v, ny - 2);
                (u, v) = (u - a, v - b);
                double value = z[a, b] * (1 - u) * (1 - v) + z[a + 1, b] * u * (1 - v) + z[a, b + 1] * (1 - u) * v + z[a + 1, b + 1] * u * v;
                pixels[i, j] = double.IsFinite(value) ? Heat(Shade(value)) : 0xFFFFFF;
            }
        double gx0 = x.At(grid.XMin), gx1 = x.At(grid.XMax), gy0 = y.At(grid.YMax), gy1 = y.At(grid.YMin);
        Items.Add(new SceneImage(gx0, gy0, gx1 - gx0, gy1 - gy0, pixels));

        double X(double i) => gx0 + i / (nx - 1) * (gx1 - gx0);
        double Y(double j) => gy1 + j / (ny - 1) * (gy0 - gy1);
        for (double level = zMin + step; level < zMax - step * 0.01; level += step)
            foreach (var line in ContourLines(z, level))
                Items.Add(new ScenePath(line.Select(p => new ScenePoint(X(p.X), Y(p.Y))).ToArray(), "#303030", 0.7, Clipped: true));

        // The key to the colours.
        double bx = Axes.Right + 14, top = Axes.Top, bottom = Axes.Bottom;
        var key = new int[1, 128];
        for (int j = 0; j < 128; j++) key[0, j] = Heat(Shade(zMin + (1 - (j + 0.5) / 128) * (zMax - zMin)));
        Items.Add(new SceneImage(bx, top, 14, bottom - top, key));
        Items.Add(new ScenePath(new ScenePoint[] { new(bx, top), new(bx + 14, top), new(bx + 14, bottom), new(bx, bottom) }, _ink, 0.8, Closed: true));
        var scale = new Scale(new PlotAxis { Min = zMin, Max = zMax, Step = step }, bottom, top);
        double last = double.PositiveInfinity;
        foreach (double v in scale.Majors())
        {
            if (last - scale.At(v) < NumberSize) continue;
            last = scale.At(v);
            Items.Add(new SceneText(bx + 18, last + NumberSize * 0.35, scale.Number(v), NumberSize - 2, SceneAnchor.Start, 0, _ink));
        }
    }

    /// <summary>Marching squares; the pieces are joined into lines. Coordinates are grid numbers.</summary>
    internal static List<List<ScenePoint>> ContourLines(double[,] z, double level)
    {
        int nx = z.GetLength(0), ny = z.GetLength(1);
        var next = new Dictionary<(int, int, bool), List<(int, int, bool)>>();
        var place = new Dictionary<(int, int, bool), ScenePoint>();

        // An edge is named by its lower corner and whether it runs along x.
        void Join((int, int, bool) a, (int, int, bool) b)
        {
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                if (!next.TryGetValue(from, out var list)) next[from] = list = new List<(int, int, bool)>(2);
                list.Add(to);
                if (place.ContainsKey(from)) continue;
                var (i, j, alongX) = from;
                double z0 = z[i, j], z1 = alongX ? z[i + 1, j] : z[i, j + 1], f = (level - z0) / (z1 - z0);
                place[from] = alongX ? new ScenePoint(i + f, j) : new ScenePoint(i, j + f);
            }
        }

        for (int i = 0; i + 1 < nx; i++)
            for (int j = 0; j + 1 < ny; j++)
            {
                if (!double.IsFinite(z[i, j] + z[i + 1, j] + z[i, j + 1] + z[i + 1, j + 1])) continue;
                bool a = z[i, j] >= level, b = z[i + 1, j] >= level, c = z[i + 1, j + 1] >= level, d = z[i, j + 1] >= level;
                var crossed = new List<(int, int, bool)>(4);
                if (a != b) crossed.Add((i, j, true));
                if (b != c) crossed.Add((i + 1, j, false));
                if (c != d) crossed.Add((i, j + 1, true));
                if (d != a) crossed.Add((i, j, false));
                if (crossed.Count == 2) Join(crossed[0], crossed[1]);
                else if (crossed.Count == 4)
                {
                    bool middle = (z[i, j] + z[i + 1, j] + z[i, j + 1] + z[i + 1, j + 1]) / 4 >= level;
                    if (middle == a) { Join(crossed[0], crossed[1]); Join(crossed[2], crossed[3]); }
                    else { Join(crossed[0], crossed[3]); Join(crossed[1], crossed[2]); }
                }
            }

        var lines = new List<List<ScenePoint>>();
        foreach (var start in next.Keys.OrderBy(k => next[k].Count).ToList())
        {
            while (next[start].Count > 0)
            {
                var line = new List<ScenePoint> { place[start] };
                var at = start;
                while (next[at].Count > 0)
                {
                    var to = next[at][0];
                    next[at].RemoveAt(0);
                    next[to].Remove(at);
                    at = to;
                    line.Add(place[at]);
                }
                lines.Add(line);
            }
        }
        return lines;
    }

    // ------------------------------------------------------------------ surfaces and points in space

    private void DrawSpace()
    {
        PlotGrid? grid = _plot.Grid;
        var space = _plot.Series.Where(s => s.ZValues != null).ToList();
        PlotAxis Fit(double? min, double? max, Func<PlotSeries, List<double>> of)
        {
            var values = space.SelectMany(of).Where(double.IsFinite).ToList();
            double lo = min ?? values.DefaultIfEmpty(0).Min(), hi = max ?? values.DefaultIfEmpty(1).Max();
            return new PlotAxis { Min = lo, Max = hi > lo ? hi : lo + 1 };
        }
        PlotAxis ax = Fit(grid?.XMin, grid?.XMax, s => s.XValues), ay = Fit(grid?.YMin, grid?.YMax, s => s.YValues);
        double? zLow = grid?.Z.Cast<double>().Where(double.IsFinite).DefaultIfEmpty(0).Min(), zHigh = grid?.Z.Cast<double>().Where(double.IsFinite).DefaultIfEmpty(1).Max();
        PlotAxis az = Fit(zLow, zHigh, s => s.ZValues!);

        double turn = _settings.Azimuth * Math.PI / 180, tilt = Math.Clamp(_settings.Elevation, 0, 90) * Math.PI / 180;
        double scale = Math.Min(Width, Height) * 0.33, cx = Width / 2, cy = Height / 2 + 6;
        Axes = (0, 0, Width, Height);

        double Unit(double v, PlotAxis a) => (v - a.Min) / (a.Max - a.Min) * 2 - 1;
        // Screen place and depth of a point in the cube -1..1; larger is nearer.
        (ScenePoint P, double Depth) See(double x, double y, double z)
        {
            double r = -x * Math.Sin(turn) + y * Math.Cos(turn), f = x * Math.Cos(turn) + y * Math.Sin(turn);
            z *= 0.7;
            return (new ScenePoint(cx + r * scale, cy - (z * Math.Cos(tilt) - f * Math.Sin(tilt)) * scale), f * Math.Cos(tilt) + z * Math.Sin(tilt));
        }

        // The three faces of the box that lie behind the drawing.
        double backX = Math.Cos(turn) > 0 ? -1 : 1, backY = Math.Sin(turn) > 0 ? -1 : 1;
        var gx = new Scale(ax, -1, 1);
        var gy = new Scale(ay, -1, 1);
        var gz = new Scale(az, -1, 1);
        void Edge(double x0, double y0, double z0, double x1, double y1, double z1, string ink, double width)
        {
            ScenePoint a = See(x0, y0, z0).P, b = See(x1, y1, z1).P;
            Line(a.X, a.Y, b.X, b.Y, ink, width);
        }
        foreach (double v in gx.Majors()) { double u = gx.At(v); Edge(u, -1, -1, u, 1, -1, "#D0D4DA", 0.8); Edge(u, backY, -1, u, backY, 1, "#D0D4DA", 0.8); }
        foreach (double v in gy.Majors()) { double u = gy.At(v); Edge(-1, u, -1, 1, u, -1, "#D0D4DA", 0.8); Edge(backX, u, -1, backX, u, 1, "#D0D4DA", 0.8); }
        foreach (double v in gz.Majors()) { double u = gz.At(v); Edge(-1, backY, u, 1, backY, u, "#D0D4DA", 0.8); Edge(backX, -1, u, backX, 1, u, "#D0D4DA", 0.8); }

        var parts = new List<(double Depth, SceneItem Item)>();
        if (grid != null)
        {
            int nx = grid.Z.GetLength(0), ny = grid.Z.GetLength(1), every = Math.Max(1, Math.Max(nx, ny) / 60);
            for (int i = 0; i + 1 < nx; i += every)
                for (int j = 0; j + 1 < ny; j += every)
                {
                    int i1 = Math.Min(i + every, nx - 1), j1 = Math.Min(j + every, ny - 1);
                    var corners = new[] { (i, j), (i1, j), (i1, j1), (i, j1) };
                    double mean = corners.Average(c => grid.Z[c.Item1, c.Item2]);
                    if (!double.IsFinite(mean)) continue;
                    var seen = corners.Select(c => See(2.0 * c.Item1 / (nx - 1) - 1, 2.0 * c.Item2 / (ny - 1) - 1, Unit(grid.Z[c.Item1, c.Item2], az))).ToArray();
                    string fill = Hex(Heat((mean - az.Min) / (az.Max - az.Min)));
                    parts.Add((seen.Average(s => s.Depth), new ScenePath(seen.Select(s => s.P).ToArray(), "#5A5A5A", 0.3, fill, true)));
                }
        }
        int from = Items.Count;
        foreach (PlotSeries s in space)
            for (int i = 0; i < new[] { s.XValues.Count, s.YValues.Count, s.ZValues!.Count }.Min(); i++)
            {
                var (p, depth) = See(Unit(s.XValues[i], ax), Unit(s.YValues[i], ay), Unit(s.ZValues[i], az));
                if (!double.IsFinite(p.X + p.Y)) continue;
                if (s.MarkerStyle == "none") continue;
                Marker(s, p.X, p.Y);
                for (; Items.Count > from; Items.RemoveAt(Items.Count - 1)) parts.Add((depth + 1e-6, Items[^1]));
            }
        foreach (var (_, item) in parts.OrderBy(p => p.Depth)) Items.Add(item);

        Edge(-1, -backY, -1, 1, -backY, -1, _ink, 1.2);
        Edge(-backX, -1, -1, -backX, 1, -1, _ink, 1.2);
        ScenePoint left = See(backX, -backY, 0).P, other = See(-backX, backY, 0).P;
        (double zx, double zy) = left.X < other.X ? (backX, -backY) : (-backX, backY);
        Edge(zx, zy, -1, zx, zy, 1, _ink, 1.2);
        void Mark(Scale s, Func<double, (double, double, double)> at, string name, (double X, double Y) away, SceneAnchor anchor)
        {
            List<double> majors = s.Majors();
            foreach (double v in majors)
            {
                var (x, y, z) = at(s.At(v));
                ScenePoint p = See(x, y, z).P;
                Items.Add(new SceneText(p.X + away.X, p.Y + away.Y, s.Number(v), NumberSize - 1, anchor, 0, _ink));
            }
            var (mx, my, mz) = at(0);
            ScenePoint mid = See(mx, my, mz).P;
            Text(name, mid.X + away.X * 5, mid.Y + away.Y * (away.Y == 4 ? 1 : 2.4), NumberSize + 2, SceneAnchor.Middle, bold: true);
        }
        double sideX = Math.Sign(See(0, -backY, -1).P.X - cx), sideY = Math.Sign(See(-backX, 0, -1).P.X - cx);
        PlotSeries? first = space.FirstOrDefault();
        Mark(gx, u => (u, -backY, -1), NameOr(_settings.XLabel, first?.XName, "x"), (sideX * 8, 15), sideX < 0 ? SceneAnchor.End : SceneAnchor.Start);
        Mark(gy, u => (-backX, u, -1), NameOr(_settings.YLabel, first?.Name, "y"), (sideY * 8, 15), sideY < 0 ? SceneAnchor.End : SceneAnchor.Start);
        Mark(gz, u => (zx, zy, u), NameOr(grid?.Name, first?.Name, "z"), (-9, 4), SceneAnchor.End);
        Text(_settings.Title, cx, 22, NumberSize + 3, SceneAnchor.Middle, bold: true);

        static string NameOr(params string?[] names) => names.First(n => !string.IsNullOrWhiteSpace(n))!;
    }
}
