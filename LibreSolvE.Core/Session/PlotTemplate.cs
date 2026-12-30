using System.Globalization;
using System.Text;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A plot template (.EPT): how a plot looks, without its data. It is a text with a comment on each line. As in EES, a line with -99
/// leaves that property of the plot as it is, and so does a line that is not there.
/// </summary>
public static class PlotTemplate
{
    private const string Heading = "LibreSolvE plot template";

    public static string Text(SessionPlot plot)
    {
        var text = new StringBuilder($"{Heading}\r\n");
        void Say(string key, object value, string comment) => text.Append($"{key} = {value}".PadRight(30)).Append("\" ").Append(comment).Append("\r\n");
        var (width, height) = plot.Size;
        Say("Width", width, "width of the axes in pixels");
        Say("Height", height, "height of the axes in pixels");
        Say("NumberSize", plot.Data.Settings.NumberSize, "size of the numbers on the axes");
        Say("Legend", plot.HasLegend ? 1 : 0, "1 shows the legend");
        foreach (var name in Enum.GetValues<PlotAxisName>())
            if (plot.AxisOf(name) is { } axis)
            {
                Say($"{name}.Log", axis.IsLog ? 1 : 0, "1 for a logarithmic axis");
                Say($"{name}.Grid", axis.Grid ? 1 : 0, "1 for grid lines");
                Say($"{name}.MinorTicks", axis.MinorTicks, "small ticks between two numbers");
                Say($"{name}.MinorGrid", axis.MinorGrid ? 1 : 0, "1 for grid lines at the small ticks");
                Say($"{name}.ZeroLine", axis.ZeroLine ? 1 : 0, "1 for a line through zero");
                Say($"{name}.Power", axis.Power, "the numbers are divided by 10 to this power");
                Say($"{name}.Angle", axis.Angle, "-90 to 90, the slope of the numbers");
                Say($"{name}.Format", axis.Format, "Automatic, Significant, Fixed, Scientific, Engineering, Time, Date or Hidden");
                Say($"{name}.Decimals", axis.Decimals, "digits after the point");
            }
        for (int i = 0; i < plot.Data.Series.Count; i++)
        {
            CurveLook look = plot.LookOf(i);
            Say($"Curve{i + 1}.Line", look.Line, $"0 to 8: {SessionPlot.LineNames[Math.Clamp(look.Line, 0, 8)]}");
            Say($"Curve{i + 1}.Color", SessionPlot.Colors[look.Color], "name of the colour");
            Say($"Curve{i + 1}.Symbol", look.Symbol, $"0 to 16: {SessionPlot.SymbolNames[Math.Clamp(look.Symbol, 0, 16)]}");
            Say($"Curve{i + 1}.SymbolSize", look.SymbolSize, "2 to 40");
            Say($"Curve{i + 1}.Smooth", look.Smooth ? 1 : 0, "1 for a smooth line through the points");
        }
        return text.ToString();
    }

    /// <summary>Gives a plot the look of the template. Lines for axes and curves that the plot does not have are left out.</summary>
    /// <exception cref="InvalidDataException">The text is no template.</exception>
    /// <exception cref="FormatException">A line cannot be read; the message tells which. The plot is as it was.</exception>
    public static void Apply(string text, SessionPlot plot)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines[0].Trim() != Heading) throw new InvalidDataException("This is not a plot template of LibreSolvE. Templates that EES wrote cannot be read.");
        var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1).Select(l => l.Split('"')[0].Trim()).Where(l => l.Length > 0))
        {
            string[] sides = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (sides.Length != 2) throw new FormatException($"'{line}' is not a line of a plot template.");
            if (sides[1] != "-99") given[sides[0]] = sides[1];
        }
        int? Number(string key, int least, int most) => !given.TryGetValue(key, out string? v) ? null
            : int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) && n >= least && n <= most ? n : throw new FormatException($"{key} is a number from {least} to {most}, or -99.");
        bool? Flag(string key) => Number(key, 0, 1) is { } n ? n == 1 : null;

        // Everything is read before anything is changed.
        var changes = new List<Action>();
        int? size = Number("NumberSize", 6, 40);
        foreach (var name in Enum.GetValues<PlotAxisName>())
        {
            bool? log = Flag($"{name}.Log"), grid = Flag($"{name}.Grid"), minorGrid = Flag($"{name}.MinorGrid"), zero = Flag($"{name}.ZeroLine");
            int? power = Number($"{name}.Power", -30, 30), angle = Number($"{name}.Angle", -90, 90);
            int? ticks = Number($"{name}.MinorTicks", 0, 20), decimals = Number($"{name}.Decimals", 0, 12);
            PlotNumberFormat? format = !given.TryGetValue($"{name}.Format", out string? f) ? null : Enum.TryParse(f, true, out PlotNumberFormat known) && Enum.IsDefined(known) ? known : throw new FormatException($"{name}.Format is Automatic, Significant, Fixed, Scientific, Engineering, Time, Date or Hidden.");
            changes.Add(() =>
            {
                if (SessionPlot.AxisIn(plot.Data, name, true) is not { } axis) return;
                bool asLog = log ?? axis.IsLog;
                var changed = axis with { IsLog = asLog, Grid = grid ?? axis.Grid, MinorGrid = minorGrid ?? axis.MinorGrid, ZeroLine = zero ?? axis.ZeroLine, Power = power ?? axis.Power, Angle = angle ?? axis.Angle, MinorTicks = ticks ?? axis.MinorTicks, Decimals = decimals ?? axis.Decimals, Format = format ?? axis.Format };
                // Limits and steps of the other kind of axis do not suit; nor can a logarithmic axis show zero.
                if (asLog != axis.IsLog) changed = changed with { Min = double.NaN, Max = double.NaN, Step = 0 };
                if (asLog && plot.Data.Series.SelectMany(s => name is PlotAxisName.X or PlotAxisName.Top ? s.XValues : s.YValues).Any(v => v <= 0)) changed = changed with { IsLog = axis.IsLog, Min = axis.Min, Max = axis.Max, Step = axis.Step };
                if (changed != axis || size != null) plot.SetAxis(name, changed, null, size);
            });
        }
        for (int i = 0; i < plot.Data.Series.Count; i++)
        {
            int curve = i;
            CurveLook look = plot.LookOf(i);
            string key = $"Curve{i + 1}.";
            look = look with
            {
                Line = Number(key + "Line", 0, 8) ?? look.Line, Symbol = Number(key + "Symbol", 0, 16) ?? look.Symbol, SymbolSize = Number(key + "SymbolSize", 2, 40) ?? look.SymbolSize,
                Smooth = Flag(key + "Smooth") ?? look.Smooth, Color = given.TryGetValue(key + "Color", out string? color) ? SessionPlot.ColorCode(color) : look.Color
            };
            changes.Add(() => plot.ModifyCurve(curve, look));
        }
        var now = plot.Size;
        var (width, height) = (Number("Width", 80, 4000) ?? now.Width, Number("Height", 80, 4000) ?? now.Height);
        bool? legend = Flag("Legend");
        changes.ForEach(c => c());
        plot.Resize(width, height);
        if (legend is { } shown && shown != plot.HasLegend) plot.ShowLegend(shown);
    }
}
