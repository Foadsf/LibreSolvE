// LibreSolvE.Core/Plotting/PlotData.cs
using LibreSolvE.Core.Formatting;

namespace LibreSolvE.Core.Plotting;

/// <summary>One curve. X and Y have the same length; a point that is not finite interrupts the line.</summary>
public class PlotSeries
{
    public string Name { get; set; } = string.Empty;
    public string XName { get; set; } = string.Empty;
    /// <summary>What the legend says in place of the name.</summary>
    public string? Caption { get; set; }
    public string Label => Caption ?? Name;
    public List<double> XValues { get; set; } = new();
    public List<double> YValues { get; set; } = new();
    /// <summary>Set for points in space.</summary>
    public List<double>? ZValues { get; set; }
    public string Color { get; set; } = "#1E88E5";
    /// <summary>none, solid, dotted, dashed or dashdot.</summary>
    public string LineStyle { get; set; } = "solid";
    public double LineWidth { get; set; } = 2;
    /// <summary>none, circle, square, triangle, triangledown, bowtie, hourglass, diamond, cross or bar.</summary>
    public string MarkerStyle { get; set; } = "none";
    public bool MarkerFilled { get; set; }
    /// <summary>Size of the markers, or width of the bars, in pixels.</summary>
    public double MarkerSize { get; set; } = 6;
    /// <summary>Only every so many points has a symbol, so that the symbols of a long curve do not run together; the line goes through all of them.</summary>
    public int MarkerEvery { get; set; } = 1;
    /// <summary>How far bars stand from their x value, in pixels.</summary>
    public double BarOffset { get; set; }
    /// <summary>Draw a smooth curve through the points.</summary>
    public bool Smooth { get; set; }
    public bool OnRightAxis { get; set; }
    public bool OnTopAxis { get; set; }
    internal PlotSeries Copied() => (PlotSeries)MemberwiseClone();
    /// <summary>The curve in an .EES file that this one was, or its settings in the terms of EES.</summary>
    internal IO.EesPlotCurve? Curve { get; set; }
    public List<double>? XErrors { get; set; }
    public List<double>? YErrors { get; set; }
    /// <summary>A text beside each point.</summary>
    public List<string>? PointLabels { get; set; }
}

/// <summary>How the numbers of an axis are written; <see cref="PlotAxis.Decimals"/> says how precisely, as <see cref="Formatting.DisplayFormat"/> has it.</summary>
public enum PlotNumberFormat { Automatic, Fixed, Scientific, Date, Hidden, Engineering, Time, Significant }

/// <summary>The scale of an axis that is not chosen automatically.</summary>
public sealed record PlotAxis
{
    public double Min { get; init; }
    public double Max { get; init; }
    /// <summary>Distance between numbers; 0 chooses one.</summary>
    public double Step { get; init; }
    public bool IsLog { get; init; }
    public bool Grid { get; init; }
    public int MinorTicks { get; init; }
    /// <summary>Grid lines at the small ticks too, where the axis has grid lines.</summary>
    public bool MinorGrid { get; init; }
    /// <summary>A line through zero.</summary>
    public bool ZeroLine { get; init; }
    /// <summary>The numbers are divided by 10 to this power, which stands at the end of the axis.</summary>
    public int Power { get; init; }
    /// <summary>The slope of the numbers in degrees, -90 to 90; positive rises to the right.</summary>
    public int Angle { get; init; }
    public int Decimals { get; init; }
    public PlotNumberFormat Format { get; init; }
    public string Label { get; init; } = string.Empty;

    /// <summary>What there is to choose from for the numbers. The number of figures is part of the choice for times and dates, and free for the others.</summary>
    public static readonly IReadOnlyList<(PlotNumberFormat Format, int? Digits, string Name)> Formats = new (PlotNumberFormat, int?, string)[]
        {
            (PlotNumberFormat.Automatic, null, "Automatic"), (PlotNumberFormat.Significant, null, "Significant figures"), (PlotNumberFormat.Fixed, null, "Fixed"),
            (PlotNumberFormat.Scientific, null, "Exponential"), (PlotNumberFormat.Engineering, null, "Engineering")
        }
        .Concat(DisplayFormat.Choices.Where(c => c.Format.Length > 0 && c.Format[0] is 'T' or 'D').Select(c => (c.Format[0] == 'T' ? PlotNumberFormat.Time : PlotNumberFormat.Date, (int?)(c.Format[1] - '0'), c.Name)))
        .Append((PlotNumberFormat.Hidden, null, "No numbers")).ToArray();

    /// <summary>Which of <see cref="Formats"/> the axis has.</summary>
    public int FormatIndex => Enumerable.Range(0, Formats.Count).Cast<int?>().FirstOrDefault(i => Formats[i!.Value].Format == Format && (Formats[i.Value].Digits ?? Decimals) == Decimals)
        ?? Math.Max(0, Formats.ToList().FindIndex(f => f.Format == Format));

    /// <summary>Limits that are chosen from the data. Where only one of them is NaN, only that one is chosen.</summary>
    public static readonly PlotAxis Automatic = new() { Min = double.NaN, Max = double.NaN, MinorTicks = 1 };
    public bool IsAutomatic => double.IsNaN(Min) || double.IsNaN(Max);

    public bool IsUsable => double.IsFinite(Min) && double.IsFinite(Max) && Min != Max && (!IsLog || (Min > 0 && Max > 0));
}

public class PlotSettings
{
    public string Title { get; set; } = string.Empty;
    public string XLabel { get; set; } = string.Empty;
    public string YLabel { get; set; } = string.Empty;
    public bool ShowLegend { get; set; } = true;
    /// <summary>Also when there is only one curve.</summary>
    public bool LegendForOne { get; set; }
    public bool ShowGrid { get; set; } = true;
    public bool LogX { get; set; }
    public bool LogY { get; set; }
    public double? XMin { get; set; } = null;
    public double? XMax { get; set; } = null;
    public double? YMin { get; set; } = null;
    public double? YMax { get; set; } = null;
    /// <summary>Complete axes, as EES saves them; they win over the limits above.</summary>
    public PlotAxis? XAxis { get; set; }
    public PlotAxis? YAxis { get; set; }
    public PlotAxis? RightAxis { get; set; }
    public PlotAxis? TopAxis { get; set; }
    /// <summary>X is an angle, Y a radius.</summary>
    public bool IsPolar { get; set; }
    /// <summary>Polar: angles run clockwise.</summary>
    public bool Clockwise { get; set; }
    /// <summary>Polar: angle 0 points up instead of to the right.</summary>
    public bool ZeroAtTop { get; set; }
    public int NumberSize { get; set; } = 13;
    /// <summary>The rectangle inside the axes, in pixels, when it was chosen and the plot has no <see cref="PlotFrame"/>.</summary>
    public (int Width, int Height)? Size { get; set; }
    internal PlotSettings Copied() => (PlotSettings)MemberwiseClone();
    /// <summary>From where a surface is seen, in degrees.</summary>
    public double Azimuth { get; set; } = 225;
    public double Elevation { get; set; } = 30;
}

/// <summary>The rectangle of the axes, in the pixels in which <see cref="PlotText"/> and <see cref="PlotShape"/> are placed.</summary>
public sealed record PlotFrame(int Left, int Top, int Right, int Bottom);

/// <summary>A text placed on the plot, with the formatting codes of EES (\b, \i, \s, \u, \d, \n ...).</summary>
public sealed record PlotText
{
    public string Text { get; init; } = string.Empty;
    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }
    public int Size { get; init; } = 14;
    public double Angle { get; init; }
    public string Color { get; init; } = "#000000";
    /// <summary>Hides what lies behind the text.</summary>
    public bool IsOpaque { get; init; }
    /// <summary>1 = x, 2 = left y, 3 = right y, 4 = top x, 0 = none.</summary>
    public int Axis { get; init; }
    /// <summary>For a legend: the number of the curve, from 1, whose line and symbol stand in front of the text.</summary>
    public int Curve { get; init; }
    /// <summary>Where the text starts as a part of the axes, from (0, 0) at the lower left to (1, 1); then Left, Top, Right and Bottom are not used.</summary>
    public (double X, double Y)? Within { get; init; }
}

public enum PlotShapeKind { Line, Arrow, Box, Ellipse, Polygon, Picture }

public sealed record PlotShape(PlotShapeKind Kind, int X1, int Y1, int X2, int Y2)
{
    /// <summary>Null for an outline only.</summary>
    public string? Fill { get; init; }
    /// <summary>What lies under the area stays to be seen.</summary>
    public bool SeesThrough { get; init; }
    public string Color { get; init; } = "#000000";
    /// <summary>1 thin, 2 thick, 3 dotted; lines also 4 dashed, 5 and 6 dotted and dashed but thick, 7 and 8 dash-dotted; other drawings 4 for no line.</summary>
    public int LineType { get; init; } = 1;
    /// <summary>The record of the .EES file, for what LibreSolvE does not know of it.</summary>
    internal IO.EesSections.Shape? Stored { get; init; }
}

/// <summary>z on an even grid, z[i, j] at x number i and y number j: a contour plot, or a surface.</summary>
public sealed record PlotGrid(double XMin, double XMax, double YMin, double YMax, double[,] Z, double ZMin, double ZMax, double ZStep)
{
    public string Name { get; init; } = string.Empty;
    /// <summary>Colours change in steps of <see cref="ZStep"/>.</summary>
    public bool Banded { get; init; }
    public bool IsSurface { get; init; }
}

public class PlotData
{
    public PlotSettings Settings { get; set; } = new PlotSettings();
    public List<PlotSeries> Series { get; set; } = new List<PlotSeries>();
    /// <summary>Set when texts and shapes were placed by hand; without it the plot gets a title, axis labels and a legend.</summary>
    public PlotFrame? Frame { get; set; }
    public List<PlotText> Texts { get; } = new();
    public List<PlotShape> Shapes { get; } = new();
    public PlotGrid? Grid { get; set; }

    /// <summary>A plot that can be changed without changing this one.</summary>
    public PlotData Copied()
    {
        var copy = new PlotData { Settings = Settings.Copied(), Frame = Frame, Grid = Grid };
        copy.Series.AddRange(Series.Select(s => s.Copied()));
        copy.Texts.AddRange(Texts);
        copy.Shapes.AddRange(Shapes);
        return copy;
    }

    public bool IsThreeDimensional => Grid is { IsSurface: true } || Series.Any(s => s.ZValues != null);
}
