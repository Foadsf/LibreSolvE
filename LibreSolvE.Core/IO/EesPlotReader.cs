using System.Buffers.Binary;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.IO;

/// <summary>Where the points of a stored curve came from.</summary>
public enum EesPlotSource { Fixed = 0, Parametric = 1, Lookup = 2, Arrays = 3, Integral = 4 }

public sealed record EesPlotCurve
{
    /// <summary>The first 20 values of a 3-D record, or the first 3 of a contour record, describe the grid.</summary>
    internal double[] RawX = Array.Empty<double>();
    internal double[] RawY = Array.Empty<double>();

    public string XName { get; init; } = string.Empty;
    public string YName { get; init; } = string.Empty;
    public string ZName { get; init; } = string.Empty;
    public EesPlotSource Source { get; init; }
    /// <summary>Which of the tables of that kind, from 1.</summary>
    public int TableNumber { get; init; } = 1;
    /// <summary>For a curve that was made here: the name of its table.</summary>
    internal string? TableName { get; init; }
    /// <summary>Which curve of the plot in the file it is, from 0; -1 for one that was made here.</summary>
    internal int Index { get; set; } = -1;
    /// <summary>The curve as it is in the file.</summary>
    internal EesSections.Curve? Stored { get; init; }
    public int FirstRow { get; init; }
    public int LastRow { get; init; }
    /// <summary>"Automatic update": the curve follows its table.</summary>
    public bool FollowsTable { get; init; }
    public PlotAxis X { get; init; } = new();
    public PlotAxis Y { get; init; } = new();
    public bool OnTopAxis { get; init; }
    public bool OnRightAxis { get; init; }
    /// <summary>EES code 0..8, see the NewPlot macro command.</summary>
    public int Line { get; init; }
    /// <summary>EES code 0..15; 16 and 17 are bars.</summary>
    public int Symbol { get; init; }
    public int SymbolSize { get; init; }
    public int Color { get; init; }
    public int BarOffset { get; init; }
    /// <summary>Only every so many points has a symbol.</summary>
    public int SymbolEvery { get; init; } = 1;
    /// <summary>Contour lines: every two points are a separate piece of line.</summary>
    public bool IsPieces { get; init; }
    public bool Smoothed { get; init; }
    /// <summary>Polar plots: bit 0 = clockwise, bit 1 = angle 0 at the top.</summary>
    public int PolarOptions { get; init; }
    /// <summary>Contour and surface plots: colours change in steps instead of gradually.</summary>
    public bool Banded { get; init; }
    public double[]? XErrors { get; internal set; }
    public double[]? YErrors { get; internal set; }
}

/// <summary>A plot window as EES saved it.</summary>
public sealed class EesPlot
{
    public string Title { get; init; } = string.Empty;
    public (int Left, int Top, int Right, int Bottom) Frame { get; init; }
    public int NumberSize { get; init; }
    /// <summary>The power of ten and the slope of the numbers on the x, y, right and top axis.</summary>
    public (int Power, int Angle)[] NumberLooks { get; init; } = new (int, int)[4];
    public bool IsThreeDimensional { get; init; }
    public List<EesPlotCurve> Curves { get; } = new();
    public List<PlotText> Texts { get; } = new();
    public List<PlotShape> Shapes { get; } = new();

    internal EesSections.Plot? Stored { get; init; }

    /// <summary>The colours of EES, in the order of its Color codes 0..15.</summary>
    public static readonly string[] Colors =
    {
        "#000000", "#0000FF", "#FF0000", "#008000", "#800080", "#800000", "#E6C800", "#00E000",
        "#00C8C8", "#808080", "#FF00FF", "#000080", "#008080", "#C0C0C0", "#FF8000", "#FFFFFF"
    };

    /// <summary>The plot in the form that every LibreSolvE program can draw.</summary>
    public PlotData ToPlotData()
    {
        var plot = new PlotData { Frame = new PlotFrame(Frame.Left, Frame.Top, Frame.Right, Frame.Bottom) };
        PlotSettings settings = plot.Settings;
        settings.Title = Title;
        settings.NumberSize = NumberSize;
        plot.Texts.AddRange(Texts);
        plot.Shapes.AddRange(Shapes);
        if (Curves.Count == 0) return plot;

        EesPlotCurve first = Curves.FirstOrDefault(c => !c.OnRightAxis && !c.OnTopAxis) ?? Curves[0];
        PlotAxis With(PlotAxis axis, int which) => axis with { Power = NumberLooks[which].Power, Angle = NumberLooks[which].Angle };
        settings.XAxis = With(first.X, 0);
        settings.YAxis = With(first.Y, 1);
        settings.XLabel = LabelFor(1, first.XName, t => t.Angle == 0 && t.Curve == 0 && t.Top >= Frame.Bottom);
        settings.YLabel = LabelFor(2, first.YName, t => t.Angle == 90 && t.Curve == 0 && t.Left < Frame.Left);
        settings.IsPolar = first.X.Step < 0; // how EES marks a polar plot
        if (settings.IsPolar) (settings.XAxis, settings.YAxis) = (settings.XAxis with { IsLog = false, ZeroLine = false, Power = 0 }, settings.YAxis with { IsLog = false, ZeroLine = false, Power = 0 });
        settings.Clockwise = (first.PolarOptions & 1) != 0;
        settings.ZeroAtTop = (first.PolarOptions & 2) != 0;
        // EES keeps the curves of a property plot on "the right axis" with the scale of the left one.
        if (Curves.FirstOrDefault(c => c.OnRightAxis && !SameScale(c.Y, first.Y)) is { } right) settings.RightAxis = With(right.Y, 2);
        if (Curves.FirstOrDefault(c => c.OnTopAxis && !SameScale(c.X, first.X)) is { } top) settings.TopAxis = With(top.X, 3);

        foreach (EesPlotCurve curve in Curves)
        {
            if (IsThreeDimensional)
            {
                Add3D(plot, curve);
                continue;
            }
            if (GridOf(curve, 3) is { } grid)
            {
                plot.Grid = grid;
                settings.XAxis = Between(settings.XAxis!, grid.XMin, grid.XMax);
                settings.YAxis = Between(settings.YAxis!, grid.YMin, grid.YMax);
                continue;
            }
            plot.Series.Add(curve.IsPieces ? SeriesOf(curve, Pieces(curve.RawX), Pieces(curve.RawY)) : SeriesOf(curve, curve.RawX, curve.RawY));
        }
        return plot;

        string LabelFor(int axis, string fallback, Func<PlotText, bool> isThere) =>
            PlotMarkup.Plain((Texts.FirstOrDefault(t => t.Axis == axis) ?? Texts.FirstOrDefault(isThere))?.Text ?? fallback);
    }

    private static IEnumerable<double> Pieces(double[] ends)
    {
        for (int i = 0; i < ends.Length; i++)
        {
            if (i > 0 && i % 2 == 0) yield return double.NaN;
            yield return ends[i];
        }
    }

    private static bool SameScale(PlotAxis a, PlotAxis b) => a.Min == b.Min && a.Max == b.Max && a.IsLog == b.IsLog;

    private static PlotAxis Between(PlotAxis axis, double min, double max) => axis with { Min = min, Max = max };

    /// <summary>EES's lines 0..8.</summary>
    internal static (string Style, double Width) LineOf(int code) => code switch
    {
        1 => ("solid", 1.2), 2 => ("dotted", 1.2), 3 => ("solid", 2.4), 4 => ("dashed", 1.2), 5 => ("dotted", 2.4),
        6 => ("dashed", 2.4), 7 => ("dashdot", 1.2), 8 => ("dashdot", 2.4), _ => ("none", 0.0)
    };

    private static readonly string[] Markers = { "circle", "square", "triangle", "bowtie", "triangledown", "hourglass", "diamond" };

    /// <summary>EES's symbols 0..15, and 16 and 17 for bars.</summary>
    internal static (string Style, bool Filled) MarkerOf(int code) => code switch
    {
        >= 1 and <= 14 => (Markers[(code - 1) % 7], code >= 8), 15 => ("cross", false), 16 or 17 => ("bar", false), _ => ("none", false)
    };

    internal static PlotSeries SeriesOf(EesPlotCurve curve, IEnumerable<double> x, IEnumerable<double> y)
    {
        var (line, width) = LineOf(curve.Line);
        var (marker, filled) = MarkerOf(curve.Symbol);
        return new PlotSeries
        {
            Curve = curve,
            Name = curve.YName,
            XName = curve.XName,
            XValues = x.ToList(),
            YValues = y.ToList(),
            Color = Colors[curve.Color is >= 0 and < 16 ? curve.Color : 0],
            LineStyle = line,
            LineWidth = width,
            MarkerStyle = marker,
            MarkerFilled = filled,
            MarkerSize = curve.SymbolSize,
            BarOffset = curve.BarOffset,
            MarkerEvery = curve.SymbolEvery,
            Smooth = curve.Smoothed,
            OnRightAxis = curve.OnRightAxis,
            OnTopAxis = curve.OnTopAxis,
            XErrors = curve.XErrors?.ToList(),
            YErrors = curve.YErrors?.ToList()
        };
    }

    /// <summary>A surface is a grid after 20 header values; points in space are stored scaled to -1..1, z after x.</summary>
    private static void Add3D(PlotData plot, EesPlotCurve curve)
    {
        double[] x = curve.RawX, y = curve.RawY;
        if (x.Length < 20) return;
        if (GridOf(curve, 20) is { } grid)
        {
            plot.Grid = grid with { IsSurface = true };
            return;
        }
        int count = (x.Length - 20) / 2;
        double zMin = x[3], zMax = y[3];
        double Unscale(double v, double min, double max) => min + (v + 1) / 2 * (max - min);
        PlotSeries series = SeriesOf(curve, x.Skip(20).Take(count).Select(v => Unscale(v, x[1], x[2])), y.Skip(20).Take(count).Select(v => Unscale(v, y[1], y[2])));
        series.Name = curve.ZName;
        series.ZValues = x.Skip(20 + count).Take(count).Select(v => Unscale(v, zMin, zMax)).ToList();
        plot.Series.Add(series);
    }

    /// <summary>
    /// Contours are stored as x = [n, xmin, xmax, (n+1)² values of z], y = [n, ymin, ymax, zmin, zmax, zstep, ...];
    /// surfaces have x[3] = zmin, y[3] = zmax and y[4] = zstep.
    /// </summary>
    private static PlotGrid? GridOf(EesPlotCurve curve, int header)
    {
        double[] x = curve.RawX, y = curve.RawY;
        if (x.Length < 24 || x[0] != y[0] || x[0] != Math.Floor(x[0]) || x[0] is < 3 or > 2000) return null;
        int points = (int)x[0] + 1;
        if (x.Length != header + points * points || !(x[2] > x[1]) || !(y[2] > y[1])) return null;
        var z = new double[points, points];
        for (int i = 0; i < points; i++)
            for (int j = 0; j < points; j++) z[i, j] = x[header + i * points + j];
        var (zMin, zMax, zStep) = header == 3 ? (y[3], y[4], y[5]) : (x[3], y[3], y[4]);
        return new PlotGrid(x[1], x[2], y[1], y[2], z, zMin, zMax, zStep) { Banded = curve.Banded, Name = curve.ZName };
    }
}

/// <summary>
/// Reads the plot windows that EES stores after the tables of an .EES file: for every plot its curves (a 524-byte
/// record, then all x and all y values as 80-bit floats), its texts (408 bytes), its lines and boxes (165 bytes),
/// and the window itself (1160 bytes).
/// </summary>
public static class EesPlotReader
{
    private const int CurveSize = 524, TextSize = 408, ShapeSize = 165, WindowSize = 1160;

    public static List<EesPlot> Read(byte[] tail, int start)
    {
        // The plots follow the tables; what lies between them differs between versions of EES.
        for (int at = Math.Max(4, start - 8); at + 4 + CurveSize < tail.Length; at++)
        {
            if (tail[at] != 0x0C || tail[at + 1] != 0x02 || tail[at + 2] != 0 || tail[at + 3] != 0) continue;
            try
            {
                if (new Reader(tail, at - 4).ReadPlots() is { Count: > 0 } plots) return plots;
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or FormatException or OverflowException)
            {
                // Not the start of the plots after all.
            }
        }
        return new List<EesPlot>();
    }

    /// <summary>A plot from the records of a file that was read completely.</summary>
    internal static EesPlot Decode(EesSections.Plot stored)
    {
        EesPlot plot = OfWindow(stored.Window, stored);
        foreach (EesSections.Curve curve in stored.Curves)
        {
            var values = new double[curve.Points.Length / 10];
            for (int i = 0; i < values.Length; i++) values[i] = EesTableContent.Number(curve.Points, i);
            double[] first = values[..(values.Length / 2)], second = values[(values.Length / 2)..];
            if (curve.Role == EesSections.CurveRole.Curve)
            {
                EesPlotCurve decoded = CurveOf(curve.Record, curve);
                (decoded.RawX, decoded.RawY) = (first, second);
                plot.Curves.Add(decoded);
            }
            else if (curve.Role == EesSections.CurveRole.ErrorBars) (plot.Curves[^1].XErrors, plot.Curves[^1].YErrors) = (first, second);
        }
        for (int i = 0; i < plot.Curves.Count; i++) plot.Curves[i].Index = i;
        plot.Texts.AddRange(stored.Texts.Select(t => TextOf(t)));
        plot.Shapes.AddRange(stored.Shapes.Select(ShapeOf).OfType<PlotShape>());
        return plot;
    }

    private static (int Power, int Angle) Look(ReadOnlySpan<byte> window, int axis)
    {
        int power = I16(window, 0x18F + 2 * axis), angle = I16(window, 0x197 + 2 * axis);
        return (power is >= -30 and <= 30 ? power : 0, angle is >= -90 and <= 90 ? angle : 0);
    }

    private static EesPlot OfWindow(ReadOnlySpan<byte> window, EesSections.Plot? stored = null) => new()
    {
        Stored = stored,
        Title = Text(window, 0x1BF, 255),
        Frame = (I16(window, 0), I16(window, 2), I16(window, 4), I16(window, 6)),
        NumberSize = Math.Clamp((int)I16(window, 0x2E), 8, 40),
        IsThreeDimensional = window[0x155] != 0,
        // Files of older versions have something else in place of the slope of the top axis.
        NumberLooks = new[] { Look(window, 0), Look(window, 1), Look(window, 2), (Look(window, 3).Power, 0) }
    };

    private sealed class Reader(byte[] data, int position)
    {
        private int _at = position;

        private int U16() { _at += 2; return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_at - 2)); }

        private bool TakeSize(int expected)
        {
            if (_at + 4 > data.Length || BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(_at)) != expected) return false;
            _at += 4;
            return true;
        }

        private void NeedSize(int expected)
        {
            if (!TakeSize(expected)) throw new FormatException($"No {expected}-byte record at {_at}.");
        }

        private ReadOnlySpan<byte> Take(int count) { _at += count; return data.AsSpan(_at - count, count); }

        private double[] Floats(int count)
        {
            var values = new double[count];
            for (int i = 0; i < count; i++, _at += 10) values[i] = EesBinaryCodec.ReadFloat80(data, _at);
            return values;
        }

        public List<EesPlot>? ReadPlots()
        {
            int count = U16();
            if (count is 0 or > 500) return null;
            var plots = new List<EesPlot>(count);
            for (int i = 0; i < count; i++) plots.Add(ReadPlot());
            return plots;
        }

        private EesPlot ReadPlot()
        {
            var curves = new List<EesPlotCurve>();
            var texts = new List<PlotText>();
            var shapes = new List<PlotShape>();

            int count = U16();
            if (count > 500) throw new FormatException("Too many curves.");
            for (int i = 0; i < count; i++)
            {
                if (TakeSize(CurveSize))
                {
                    byte[] record = Take(CurveSize).ToArray();
                    int points = BinaryPrimitives.ReadUInt16LittleEndian(record);
                    EesPlotCurve curve = CurveOf(record);
                    curve.RawX = Floats(points);
                    curve.RawY = Floats(points);
                    curves.Add(curve);
                }
                else
                {
                    // The error bars of the curve before: a record of the same length without the size in front.
                    if (curves.Count == 0 || BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_at)) != curves[^1].RawX.Length)
                        throw new FormatException("Neither a curve nor its error bars.");
                    _at += CurveSize;
                    curves[^1].XErrors = Floats(curves[^1].RawX.Length);
                    curves[^1].YErrors = Floats(curves[^1].RawX.Length);
                }
            }

            int textCount = U16();
            NeedSize(TextSize);
            for (int i = 0; i < textCount; i++) texts.Add(TextOf(Take(TextSize)));

            int shapeCount = U16();
            NeedSize(ShapeSize);
            for (int i = 0; i < shapeCount; i++)
                if (ShapeOf(new EesSections.Shape { Record = Take(ShapeSize).ToArray() }) is { Kind: < PlotShapeKind.Polygon } shape) shapes.Add(shape);

            while (!TakeSize(WindowSize))
            {
                // A picture that was pasted into the plot: its size, then a Windows metafile.
                int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(_at));
                if (size <= 44 || !data.AsSpan(_at + 4, size).Slice(40, 4).SequenceEqual(" EMF"u8)) throw new FormatException("No plot window record.");
                _at += 4 + size;
            }
            ReadOnlySpan<byte> window = Take(WindowSize);
            EesPlot plot = OfWindow(window);
            if (plot.Frame.Right <= plot.Frame.Left || plot.Frame.Bottom <= plot.Frame.Top) throw new FormatException("A plot without a size.");
            plot.Curves.AddRange(curves);
            plot.Texts.AddRange(texts);
            plot.Shapes.AddRange(shapes);
            return plot;
        }
    }

    private static short I16(ReadOnlySpan<byte> record, int at) => BinaryPrimitives.ReadInt16LittleEndian(record[at..]);

    private static string Text(ReadOnlySpan<byte> record, int at, int longest)
    {
        int length = Math.Min(record[at], longest);
        return EesBinaryCodec.DecodeText(record.Slice(at + 1, Math.Min(length, record.Length - at - 1)));
    }

    internal static EesPlotCurve CurveOf(byte[] r, EesSections.Curve? stored = null)
    {
        int source = I16(r, 0x95);
        double F(int at) => EesBinaryCodec.ReadFloat80(r, at);
        PlotNumberFormat Format(int code) => code switch
        {
            0 => PlotNumberFormat.Scientific, 1 => PlotNumberFormat.Fixed, 2 => PlotNumberFormat.Hidden, 5 => PlotNumberFormat.Engineering, 6 => PlotNumberFormat.Time, 7 => PlotNumberFormat.Significant, 8 => PlotNumberFormat.Date, _ => PlotNumberFormat.Automatic
        };
        return new EesPlotCurve
        {
            X = new PlotAxis { Min = F(0x10), Max = F(0x24), Step = F(0xD4), IsLog = r[0x0C] != 0, Grid = r[0x0E] != 0, Decimals = r[0x9B], Format = Format(r[0x9F]), MinorTicks = Math.Abs((int)I16(r, 0xA1)), MinorGrid = r[0x0E] != 0 && I16(r, 0xA1) < 0, ZeroLine = I16(r, 0xB0) != 0 },
            Y = new PlotAxis { Min = F(0x1A), Max = F(0x2E), Step = F(0xDE), IsLog = r[0x0D] != 0, Grid = r[0x0F] != 0, Decimals = r[0x9D], Format = Format(r[0xA0]), MinorTicks = Math.Abs((int)I16(r, 0xA3)), MinorGrid = r[0x0F] != 0 && I16(r, 0xA3) < 0, ZeroLine = I16(r, 0xB2) != 0 },
            Stored = stored,
            TableNumber = Math.Max(1, EesSections.I(r, 0xB8)),
            FirstRow = I16(r, 0x38),
            LastRow = I16(r, 0x3A),
            XName = Text(r, 0x44, 30),
            YName = Text(r, 0x63, 30),
            ZName = Text(r, 0x10C, 30),
            Source = source is >= 1 and <= 4 ? (EesPlotSource)source : EesPlotSource.Fixed,
            OnRightAxis = r[0x97] == 2,
            OnTopAxis = r[0xD0] == 2,
            SymbolSize = Math.Clamp((int)r[0xA5], 2, 40),
            Banded = r[0xA7] == 0,
            IsPieces = r[0xA7] == 0 && (r[0xA5] == 0 || r[0x10C] != 0),
            Line = r[0xA9],
            Symbol = r[0xAB],
            Color = r[0xAD],
            Smoothed = r[0xAF] != 0,
            PolarOptions = r[0xB0],
            FollowsTable = r[0xBD] != 0,
            BarOffset = I16(r, 0xBE),
            SymbolEvery = Math.Max(1, (int)I16(r, 0xA7))
        };
    }

    internal static PlotText TextOf(ReadOnlySpan<byte> r)
    {
        string full = Text(r, 0x98, 255);
        return new PlotText
        {
            Text = full.Length > 0 ? full : Text(r, 0, 80),
            Left = I16(r, 0x51), Top = I16(r, 0x53), Right = I16(r, 0x55), Bottom = I16(r, 0x57),
            Curve = Math.Max(0, (int)I16(r, 0x65)),
            Size = Math.Clamp((int)I16(r, 0x69), 6, 96),
            Angle = r[0x75] switch { 1 => 90, 2 => r[0x76], _ => 0 },
            Axis = r[0x84] <= 4 ? r[0x84] : 0,
            Color = EesPlot.Colors[r[0x8A] & 15],
            IsOpaque = r[0x6B] != 0
        };
    }

    internal static PlotShape? ShapeOf(EesSections.Shape stored)
    {
        byte[] r = stored.Record;
        PlotShapeKind kind;
        switch (r[0])
        {
            case 0: kind = r[0x35] != 0 ? PlotShapeKind.Arrow : PlotShapeKind.Line; break;
            case 1: kind = PlotShapeKind.Box; break;
            case 2: kind = PlotShapeKind.Ellipse; break;
            case 3: kind = PlotShapeKind.Picture; break;
            case 9: kind = PlotShapeKind.Polygon; break;
            default: return null;
        }
        return new PlotShape(kind, I16(r, 5), I16(r, 7), I16(r, 9), I16(r, 11))
        {
            Color = $"#{r[0x0D]:X2}{r[0x0E]:X2}{r[0x0F]:X2}",
            Fill = kind is PlotShapeKind.Box or PlotShapeKind.Ellipse or PlotShapeKind.Polygon && r[0x41] != 0 ? $"#{r[0x11]:X2}{r[0x12]:X2}{r[0x13]:X2}" : null,
            SeesThrough = kind is PlotShapeKind.Box or PlotShapeKind.Ellipse or PlotShapeKind.Polygon && r[0x4D] != 0,
            LineType = I16(r, 1),
            Stored = stored
        };
    }
}
