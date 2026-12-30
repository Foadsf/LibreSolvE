using System.Buffers.Binary;
using System.Globalization;
using LibreSolvE.Core.Plotting;
using static LibreSolvE.Core.IO.EesSections;

namespace LibreSolvE.Core.IO;

/// <summary>A plot window as it is to be saved.</summary>
/// <param name="FileIndex">Which plot of the file it was, from 0; -1 for a new one.</param>
public sealed record EesPlotState(int FileIndex, string Name, PlotData Data);

/// <summary>
/// Writes plots as the records of an .EES file. A plot from the file starts as the records it had, and only what differs
/// from what they say is written, so settings that LibreSolvE does not know stay.
/// </summary>
internal static class EesPlotContent
{
    private static readonly PlotFrame UsualFrame = new(90, 52, 655, 449);
    private const int MostPoints = 65535;

    /// <param name="tableNumbers">The new numbers of the tables by their old ones.</param>
    public static void Write(EesSections file, IReadOnlyList<EesPlotState> plots, Dictionary<TableKind, int[]> tableNumbers, Func<string, ushort> indexOf)
    {
        var result = new List<Plot>();
        var fresh = new HashSet<Curve>();
        int NumberOf(EesPlotCurve curve) => file.Tables[(int)curve.Source - 1].Tables.FindIndex(t => EesTableContent.NameOf(t).Equals(curve.TableName, StringComparison.OrdinalIgnoreCase)) + 1;
        foreach (EesPlotState state in plots.OrderBy(p => p.FileIndex < 0 ? int.MaxValue : p.FileIndex))
        {
            Plot? old = state.FileIndex >= 0 && state.FileIndex < file.Plots.Count ? file.Plots[state.FileIndex] : null;
            result.Add(Encode(old, state.Name, state.Data, indexOf, NumberOf, fresh));
        }
        foreach (Curve curve in result.SelectMany(p => p.Curves).Where(c => !fresh.Contains(c)))
        {
            // Tables may have moved or gone.
            int kind = S(curve.Record, 0x95) - 1, number = I(curve.Record, 0xB8);
            if (kind is not (0 or 1) || !tableNumbers.TryGetValue((TableKind)kind, out int[]? numbers) || number < 1 || number >= numbers.Length || numbers[number] == number) continue;
            curve.Record = (byte[])curve.Record.Clone();
            Put32(curve.Record, 0xB8, numbers[number]);
        }
        file.Plots = result;
    }

    private static void Put16(byte[] record, int at, int value) => BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(at), (short)Math.Clamp(value, short.MinValue, short.MaxValue));
    private static void Put32(byte[] record, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(at), value);

    private static Plot Encode(Plot? old, string name, PlotData now, Func<string, ushort> indexOf, Func<EesPlotCurve, int> numberOf, HashSet<Curve> fresh)
    {
        EesPlot? stored = old == null ? null : EesPlotReader.Decode(old);
        PlotData? was = stored?.ToPlotData();
        var plot = new Plot { Window = old != null ? (byte[])old.Window.Clone() : NewWindow() };

        PlotFrame frame = now.Frame ?? (now.Settings.Size is { } size ? UsualFrame with { Right = UsualFrame.Left + size.Width, Bottom = UsualFrame.Top + size.Height } : UsualFrame);
        if (was == null || was.Frame != frame)
        {
            Put16(plot.Window, 0, frame.Left); Put16(plot.Window, 2, frame.Top);
            Put16(plot.Window, 4, frame.Right); Put16(plot.Window, 6, frame.Bottom);
        }
        if (was == null || was.Settings.NumberSize != now.Settings.NumberSize) Put16(plot.Window, 0x2E, now.Settings.NumberSize);
        var looks = new Func<PlotSettings, PlotAxis?>[] { s => s.XAxis, s => s.YAxis, s => s.RightAxis, s => s.TopAxis };
        for (int i = 0; i < looks.Length; i++)
        {
            PlotAxis? axis = looks[i](now.Settings), before = was == null ? null : looks[i](was.Settings);
            if (axis != null && axis.Power != (before?.Power ?? 0)) Put16(plot.Window, 0x18F + 2 * i, axis.Power);
            if (axis != null && axis.Angle != (before?.Angle ?? 0)) Put16(plot.Window, 0x197 + 2 * i, axis.Angle);
        }
        string title = name.Length > 0 ? name : now.Settings.Title;
        if (was == null ? title.Length > 0 : title != stored!.Title && !(stored.Title.Length == 0 && name.StartsWith("Plot ", StringComparison.Ordinal))) EesBinaryCodec.WriteShortString(title, plot.Window, 0x1BF, 255);

        var labels = new List<PlotText>();
        if (was != null && (stored!.IsThreeDimensional || stored.Curves.Count != was.Series.Count))
            // Surfaces, contours and points in space cannot be changed in LibreSolvE beyond their texts.
            plot.Curves.AddRange(old!.Curves);
        else
        {
            AxisSet axes = AxisSet.Of(now), oldAxes = was != null ? AxisSet.Of(was) : axes;
            if (now.Grid is { } grid && was?.Grid == null) plot.Curves.Add(grid.IsSurface ? SurfaceCurve(grid, axes, plot.Window) : GridCurve(grid, axes));
            for (int i = 0; i < now.Series.Count; i++)
            {
                // Curves may have been deleted since the plot was read.
                int at = now.Series[i].Curve?.Index ?? -1;
                bool known = was != null && at >= 0 && at < was.Series.Count;
                int before = plot.Curves.Count;
                plot.Curves.AddRange(EncodeCurve(known ? stored!.Curves[at] : null, known ? was!.Series[at] : null, known ? CompanionsOf(old!, at) : Enumerable.Empty<Curve>(), now, now.Series[i], axes, oldAxes, indexOf, numberOf));
                if (!known) fresh.UnionWith(plot.Curves.Skip(before));
                labels.AddRange(LabelsOf(now.Series[i], axes, frame));
            }
        }

        // Texts and shapes that are as they were keep their records.
        var texts = old == null ? new List<(PlotText Text, byte[] Record)>() : old.Texts.Select(r => (Text: EesPlotReader.TextOf(r), Record: r)).ToList();
        foreach (PlotText text in now.Texts)
        {
            int at = texts.FindIndex(t => t.Text == text);
            plot.Texts.Add(at >= 0 ? texts[at].Record : EncodeText(text.Within is { } place ? Placed(text, place, frame) : text));
            if (at >= 0) texts.RemoveAt(at);
        }
        if (now.Frame == null) plot.Texts.AddRange(Captions(now, frame).Select(EncodeText));
        plot.Texts.AddRange(labels.Select(EncodeText));

        plot.Shapes.AddRange(now.Shapes.Select(EncodeShape));
        if (old != null) plot.Shapes.AddRange(old.Shapes.Where(s => EesPlotReader.ShapeOf(s) == null)); // kinds that LibreSolvE does not know
        return plot;
    }

    /// <summary>The error bars that belong to a curve.</summary>
    private static IEnumerable<Curve> CompanionsOf(Plot plot, int curve)
    {
        int at = -1;
        foreach (Curve c in plot.Curves)
        {
            if (c.Role == CurveRole.Curve) at++;
            else if (at == curve) yield return c;
        }
    }

    private sealed record AxisSet(PlotAxis? X, PlotAxis? Y, PlotAxis? Right, PlotAxis? Top)
    {
        public static AxisSet Of(PlotData plot)
        {
            PlotSettings s = plot.Settings;
            PlotAxis Scale(PlotAxis? given, double? min, double? max, bool log, Func<PlotSeries, IEnumerable<double>> values)
            {
                if (given is { IsUsable: true }) return given;
                PlotAxis axis = PlotScene.AxisFor(given, min, max, log, s.ShowGrid, plot.Series.SelectMany(values));
                return axis.Step == 0 && !axis.IsLog ? axis with { Step = (axis.Max - axis.Min) / 5 } : axis;
            }
            if (plot.Grid is { } g) return new AxisSet(s.XAxis ?? Even(g.XMin, g.XMax), s.YAxis ?? Even(g.YMin, g.YMax), null, null);
            return new AxisSet(
                Scale(s.XAxis, s.XMin, s.XMax, s.LogX, c => c.OnTopAxis ? Enumerable.Empty<double>() : c.XValues),
                Scale(s.YAxis, s.YMin, s.YMax, s.LogY, c => c.OnRightAxis ? Enumerable.Empty<double>() : c.YValues),
                Other(SessionAxis(plot, Session.PlotAxisName.Right)), Other(SessionAxis(plot, Session.PlotAxisName.Top)));
            static PlotAxis? SessionAxis(PlotData plot, Session.PlotAxisName which) => Session.SessionPlot.AxisIn(plot, which, false);
            static PlotAxis? Other(PlotAxis? axis) => axis is { Step: 0, IsLog: false } ? axis with { Step = (axis.Max - axis.Min) / 5 } : axis;
            static PlotAxis Even(double min, double max) => new() { Min = min, Max = max, Step = (max - min) / 5 };
        }
    }

    private static IEnumerable<Curve> EncodeCurve(EesPlotCurve? stored, PlotSeries? was, IEnumerable<Curve> companions, PlotData plot, PlotSeries now, AxisSet axes, AxisSet oldAxes, Func<string, ushort> indexOf, Func<EesPlotCurve, int> numberOf)
    {
        byte[] r = stored != null ? (byte[])stored.Stored!.Record.Clone() : NewCurve();
        byte[] points = stored?.Stored!.Points ?? Array.Empty<byte>();
        if (was == null || !was.XValues.SequenceEqual(now.XValues) || !was.YValues.SequenceEqual(now.YValues))
        {
            IEnumerable<int> which = Enumerable.Range(0, Math.Min(now.XValues.Count, now.YValues.Count));
            if (stored is { IsPieces: true }) which = which.Where(i => double.IsFinite(now.XValues[i]));
            int[] kept = which.Take(MostPoints).ToArray();
            points = new byte[20 * kept.Length];
            for (int i = 0; i < kept.Length; i++)
            {
                PutNumber(points, 10 * i, now.XValues[kept[i]]);
                PutNumber(points, 10 * (kept.Length + i), now.YValues[kept[i]]);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(r, (ushort)kept.Length);
            // A curve without gaps in its rows: they now hold as many points.
            if (stored == null || stored.Source == EesPlotSource.Integral) { Put16(r, 0x38, Math.Max(1, now.Curve?.FirstRow ?? 1)); Put16(r, 0x3A, now.Curve is { LastRow: > 0 } c ? c.LastRow : kept.Length); }
        }
        if (was == null || was.XName != now.XName) EesBinaryCodec.WriteShortString(now.XName, r, 0x44, 30);
        if (was == null || was.Name != now.Name) EesBinaryCodec.WriteShortString(now.Name, r, 0x63, 30);
        if (stored is { Source: EesPlotSource.Parametric } && (was!.XName != now.XName || was.Name != now.Name))
        {
            // The variables of the axes changed places.
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x3C), indexOf(now.XName));
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x3E), indexOf(now.Name));
        }
        if (stored == null)
        {
            // A copy of a plot has curves that are in the file already.
            EesPlotSource source = now.Curve?.Source ?? EesPlotSource.Fixed;
            int number = source == EesPlotSource.Fixed ? 0 : now.Curve!.TableName == null ? now.Curve.TableNumber : numberOf(now.Curve);
            if (number == 0) source = EesPlotSource.Fixed;
            Put16(r, 0x95, source == EesPlotSource.Fixed ? -14 : (int)source); // -14: a line that belongs to no table
            Put32(r, 0xB8, number);
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x3C), source == EesPlotSource.Parametric ? indexOf(now.XName) : (ushort)0);
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x3E), source == EesPlotSource.Parametric ? indexOf(now.Name) : (ushort)0);
            r[0xBD] = (byte)(source == EesPlotSource.Fixed || now.Curve is { Stored: null, FollowsTable: false } ? 0 : 1);
            bool xBars = now.XErrors?.Exists(e => e != 0 && double.IsFinite(e)) == true, yBars = now.YErrors?.Exists(e => e != 0 && double.IsFinite(e)) == true;
            if (xBars || yBars)
            {
                Put32(r, 0x8D, xBars ? 1 : 0); Put32(r, 0x91, yBars ? 1 : 0);
                Put16(r, 0xEC, xBars ? 0 : -9999); Put16(r, 0xEE, yBars ? 0 : -9999);
                companions = new[] { ErrorCurve(now, points.Length / 20) };
            }
        }

        if (was == null || was.LineStyle != now.LineStyle || was.LineWidth != now.LineWidth) r[0xA9] = (byte)(now.Curve?.Line ?? LineCode(now));
        if (was == null || was.MarkerStyle != now.MarkerStyle || was.MarkerFilled != now.MarkerFilled) r[0xAB] = (byte)(now.Curve?.Symbol ?? SymbolCode(now));
        if (was == null || was.MarkerSize != now.MarkerSize) r[0xA5] = (byte)Math.Clamp(now.MarkerSize, 2, 40);
        if (was != null ? was.MarkerEvery != now.MarkerEvery : now.MarkerEvery > 1) Put16(r, 0xA7, now.MarkerEvery);
        if (was == null || was.Color != now.Color) r[0xAD] = (byte)ColorCode(now.Color);
        if (was == null || was.Smooth != now.Smooth) r[0xAF] = (byte)(now.Smooth ? 1 : 0);
        if (was == null || was.BarOffset != now.BarOffset) Put16(r, 0xBE, (int)now.BarOffset);
        if (was == null || was.OnRightAxis != now.OnRightAxis) Put16(r, 0x97, now.OnRightAxis ? 2 : 1);
        if (was == null || was.OnTopAxis != now.OnTopAxis) Put16(r, 0xD0, now.OnTopAxis ? 2 : 1);
        if (was == null) r[0xB0] = (byte)((plot.Settings.Clockwise ? 1 : 0) | (plot.Settings.ZeroAtTop ? 2 : 0));

        var (x, oldX) = now.OnTopAxis ? (axes.Top ?? axes.X, oldAxes.Top ?? oldAxes.X) : (axes.X, oldAxes.X);
        var (y, oldY) = now.OnRightAxis ? (axes.Right ?? axes.Y, oldAxes.Right ?? oldAxes.Y) : (axes.Y, oldAxes.Y);
        if (was == null || x != oldX) PutAxis(r, true, x!, was == null ? null : oldX, plot.Settings.IsPolar);
        if (was == null || y != oldY) PutAxis(r, false, y!, was == null ? null : oldY, false);
        var curve = new Curve { Record = r, Points = points };
        yield return curve;
        foreach (Curve bars in companions.Where(c => c.Record.Length == 0).ToList())
        {
            // The error bars of a new curve: its own record without symbols.
            bars.Record = (byte[])r.Clone();
            Put16(bars.Record, 0x99, -1);
            bars.Record[0xAB] = 0;
            bars.HasSize = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(0x95)) != 1;
            yield return bars;
            yield break;
        }

        int count = points.Length / 20;
        foreach (Curve companion in companions)
        {
            int before = companion.Points.Length / 20;
            if (before == count) { yield return companion; continue; }
            // More or fewer points than before: the new ones get the last error bar.
            var values = new byte[20 * count];
            if (before > 0)
                for (int i = 0; i < 2 * count; i++) companion.Points.AsSpan(10 * (Math.Min(i % count, before - 1) + (i < count ? 0 : before)), 10).CopyTo(values.AsSpan(10 * i));
            var record = (byte[])companion.Record.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(record, (ushort)count);
            yield return new Curve { Record = record, Points = values, HasSize = companion.HasSize, Role = companion.Role };
        }
    }

    private static Curve ErrorCurve(PlotSeries s, int count)
    {
        var values = new byte[20 * count];
        double At(List<double>? errors, int i) => errors != null && i < errors.Count && double.IsFinite(errors[i]) ? errors[i] : 0;
        for (int i = 0; i < count; i++) { PutNumber(values, 10 * i, At(s.XErrors, i)); PutNumber(values, 10 * (count + i), At(s.YErrors, i)); }
        return new Curve { Points = values, Role = CurveRole.ErrorBars };
    }

    /// <summary>The labels of the points as texts, where the points are now.</summary>
    private static IEnumerable<PlotText> LabelsOf(PlotSeries s, AxisSet axes, PlotFrame frame)
    {
        if (s.PointLabels == null || axes.X == null || axes.Y == null) yield break;
        PlotAxis x = s.OnTopAxis ? axes.Top ?? axes.X : axes.X, y = s.OnRightAxis ? axes.Right ?? axes.Y : axes.Y;
        static double Part(PlotAxis axis, double v) => axis.IsLog ? Math.Log(v / axis.Min) / Math.Log(axis.Max / axis.Min) : (v - axis.Min) / (axis.Max - axis.Min);
        const int size = 12;
        for (int i = 0; i < Math.Min(s.PointLabels.Count, Math.Min(s.XValues.Count, s.YValues.Count)); i++)
        {
            double fx = Part(x, s.XValues[i]), fy = Part(y, s.YValues[i]);
            if (s.PointLabels[i].Length == 0 || !(fx is >= 0 and <= 1 && fy is >= 0 and <= 1)) continue;
            int left = (int)(frame.Left + fx * (frame.Right - frame.Left)) + PlotScene.LabelRight, bottom = (int)(frame.Bottom - fy * (frame.Bottom - frame.Top)) - PlotScene.LabelUp + 4;
            yield return new PlotText { Text = s.PointLabels[i], Left = left, Top = bottom - size - 4, Right = left + Width(s.PointLabels[i], size), Bottom = bottom, Size = size };
        }
    }

    private static readonly byte[] NoNumber = { 0xC7, 0x79, 0x07, 0xEA, 0xE3, 0x1B, 0x3C, 0xA4, 0x12, 0xB3 };

    private static void PutNumber(byte[] to, int at, double value)
    {
        if (double.IsFinite(value)) EesBinaryCodec.WriteFloat80(value, to, at);
        else NoNumber.CopyTo(to, at);
    }

    /// <summary>Writes what differs from the axis as it was.</summary>
    private static void PutAxis(byte[] r, bool isX, PlotAxis axis, PlotAxis? was, bool isPolar)
    {
        if (axis.Min != was?.Min) EesBinaryCodec.WriteFloat80(axis.Min, r, isX ? 0x10 : 0x1A);
        if (axis.Max != was?.Max) EesBinaryCodec.WriteFloat80(axis.Max, r, isX ? 0x24 : 0x2E);
        if (axis.Step != was?.Step) EesBinaryCodec.WriteFloat80(isPolar ? -Math.Abs(axis.Step == 0 ? 30 : axis.Step) : axis.Step, r, isX ? 0xD4 : 0xDE);
        if (axis.IsLog != was?.IsLog) r[isX ? 0x0C : 0x0D] = (byte)(axis.IsLog ? 1 : 0);
        if (axis.Grid != was?.Grid) r[isX ? 0x0E : 0x0F] = (byte)(axis.Grid ? 1 : 0);
        if (axis.Decimals != was?.Decimals) r[isX ? 0x9B : 0x9D] = (byte)Math.Clamp(axis.Decimals, 0, 12);
        if (axis.Format != was?.Format) r[isX ? 0x9F : 0xA0] = axis.Format switch { PlotNumberFormat.Scientific => 0, PlotNumberFormat.Fixed => 1, PlotNumberFormat.Hidden => 2, PlotNumberFormat.Engineering => 5, PlotNumberFormat.Time => 6, PlotNumberFormat.Significant => 7, PlotNumberFormat.Date => 8, _ => 3 };
        // EES keeps a negative number of ticks while the grid is off, which would come back with the grid.
        if (axis.MinorTicks != was?.MinorTicks || axis.Grid != was.Grid || axis.MinorGrid != was.MinorGrid) Put16(r, isX ? 0xA1 : 0xA3, Math.Clamp(axis.MinorTicks, 0, 20) * (axis is { Grid: true, MinorGrid: true } ? -1 : 1));
        // On a polar plot this place says where the angles begin and which way they go.
        if (!isPolar && axis.ZeroLine != (was?.ZeroLine ?? false)) Put16(r, isX ? 0xB0 : 0xB2, axis.ZeroLine ? 1 : 0);
    }

    internal static int LineCode(PlotSeries s) => (s.LineStyle, s.LineWidth >= 2) switch
    {
        ("none", _) => 0, ("dotted", false) => 2, ("dotted", true) => 5, ("dashed", false) => 4, ("dashed", true) => 6,
        ("dashdot", false) => 7, ("dashdot", true) => 8, (_, true) => 3, _ => 1
    };

    internal static int SymbolCode(PlotSeries s)
    {
        if (s.MarkerStyle == "cross") return 15;
        if (s.MarkerStyle == "bar") return 16;
        int at = Array.IndexOf(new[] { "circle", "square", "triangle", "bowtie", "triangledown", "hourglass", "diamond" }, s.MarkerStyle);
        return at < 0 ? 0 : at + (s.MarkerFilled ? 8 : 1);
    }

    /// <summary>The nearest of the 16 colours that EES has for curves.</summary>
    internal static int ColorCode(string color)
    {
        static (int R, int G, int B) Parts(string c) => c.Length == 7 && int.TryParse(c.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? (v >> 16, v >> 8 & 255, v & 255) : (0, 0, 0);
        var (r, g, b) = Parts(color);
        return Enumerable.Range(0, 16).MinBy(i => { var (r2, g2, b2) = Parts(EesPlot.Colors[i]); return (r - r2) * (r - r2) + (g - g2) * (g - g2) + (b - b2) * (b - b2); });
    }

    /// <summary>x = [n, xmin, xmax, (n+1)² values], y = [n, ymin, ymax, zmin, zmax, zstep, ...].</summary>
    private static Curve GridCurve(PlotGrid grid, AxisSet axes)
    {
        int points = grid.Z.GetLength(0), count = 3 + points * points;
        if (points != grid.Z.GetLength(1) || count > MostPoints) throw new InvalidOperationException("Only contour plots on an even grid of up to 255 by 255 points can be saved in an .EES file.");
        byte[] r = NewCurve(), values = new byte[20 * count];
        BinaryPrimitives.WriteUInt16LittleEndian(r, (ushort)count);
        PutAxis(r, true, axes.X!, null, false);
        PutAxis(r, false, axes.Y!, null, false);
        Put16(r, 0x95, -14);
        r[0xA7] = (byte)(grid.Banded ? 0 : 1);
        EesBinaryCodec.WriteShortString(grid.Name, r, 0x10C, 30);
        void Put(int at, double v) => PutNumber(values, 10 * at, v);
        Put(0, points - 1); Put(1, grid.XMin); Put(2, grid.XMax);
        for (int i = 0; i < points; i++) for (int j = 0; j < points; j++) Put(3 + i * points + j, grid.Z[i, j]);
        var second = new[] { points - 1, grid.YMin, grid.YMax, grid.ZMin, grid.ZMax, grid.ZStep > 0 ? grid.ZStep : (grid.ZMax - grid.ZMin) / 10 };
        for (int i = 0; i < second.Length; i++) Put(count + i, second[i]);
        return new Curve { Record = r, Points = values };
    }

    /// <summary>
    /// A surface has 20 numbers ahead of the grid: x = [n, xmin, xmax, zmin, 0, eye, -1, 1], y = [n, ymin, ymax, zmax, zstep, scales, -1, 1],
    /// and the window says that it is in three dimensions.
    /// </summary>
    private static Curve SurfaceCurve(PlotGrid grid, AxisSet axes, byte[] window)
    {
        const int header = 20;
        int points = grid.Z.GetLength(0), count = header + points * points;
        if (points != grid.Z.GetLength(1) || count > MostPoints) throw new InvalidOperationException("Only surfaces on an even grid of up to 255 by 255 points can be saved in an .EES file.");
        byte[] r = NewCurve(), values = new byte[20 * count];
        BinaryPrimitives.WriteUInt16LittleEndian(r, (ushort)count);
        PutAxis(r, true, axes.X!, null, false);
        PutAxis(r, false, axes.Y!, null, false);
        Put16(r, 0x95, -14);
        r[0xA5] = 0;
        r[0xA7] = 0;
        EesBinaryCodec.WriteShortString(grid.Name, r, 0x10C, 30);
        double step = grid.ZStep > 0 ? grid.ZStep : (grid.ZMax - grid.ZMin) / 10;
        double[] first = { points - 1, grid.XMin, grid.XMax, grid.ZMin, 0, 6.2802, 4.2634, 5.0475, -1, 1 }, second = { points - 1, grid.YMin, grid.YMax, grid.ZMax, step, 1, 1, 1, -1, 1 };
        for (int i = 0; i < header; i++) { PutNumber(values, 10 * i, i < first.Length ? first[i] : 0); PutNumber(values, 10 * (count + i), i < second.Length ? second[i] : 0); }
        for (int i = 0; i < points; i++) for (int j = 0; j < points; j++) PutNumber(values, 10 * (header + i * points + j), grid.Z[i, j]);
        new byte[] { 1, 1, 1, 2, 0, 1, 3, 1 }.CopyTo(window, 0x155);
        Put16(window, 0x166, 659); Put16(window, 0x168, 694);
        window[0x17D] = 0xD3;
        return new Curve { Record = r, Points = values };
    }

    // ------------------------------------------------------------------ texts and shapes

    private static byte[] EncodeText(PlotText text)
    {
        var r = new byte[PlotTextSize];
        EesBinaryCodec.WriteShortString(text.Text, r, 0, 80);
        EesBinaryCodec.WriteShortString(text.Text, r, 0x98, 255);
        Put16(r, 0x51, text.Left); Put16(r, 0x53, text.Top); Put16(r, 0x55, text.Right); Put16(r, 0x57, text.Bottom);
        Put16(r, 0x5D, text.Right - text.Left); Put16(r, 0x5F, text.Bottom - text.Top);
        Put16(r, 0x61, 999); Put16(r, 0x63, 999); // not anchored
        Put16(r, 0x65, text.Curve);
        Put16(r, 0x69, text.Size);
        r[0x6B] = (byte)(text.IsOpaque ? 1 : 0);
        if (text.Angle != 0) { r[0x75] = (byte)(text.Angle == 90 ? 1 : 2); r[0x76] = (byte)Math.Clamp(text.Angle, 0, 255); }
        r[0x7F] = r[0x80] = 1;
        r[0x84] = (byte)text.Axis;
        r[0x8A] = (byte)ColorCode(text.Color);
        r[0x8C] = r[0x8D] = r[0x8E] = 0xFF;
        return r;
    }

    private static PlotText Placed(PlotText text, (double X, double Y) at, PlotFrame frame)
    {
        int left = (int)(frame.Left + at.X * (frame.Right - frame.Left)), top = (int)(frame.Bottom - at.Y * (frame.Bottom - frame.Top)) - text.Size;
        return text with { Within = null, Left = left, Top = top, Right = left + Width(text.Text, text.Size), Bottom = top + text.Size + 4 };
    }

    internal static int Width(string text, int size) => (int)(PlotMarkup.Plain(text).Length * size * 0.55) + 4;

    /// <summary>The names of the axes and the legend, which a plot in LibreSolvE has without anyone placing them.</summary>
    private static IEnumerable<PlotText> Captions(PlotData data, PlotFrame frame)
    {
        PlotSettings s = data.Settings;
        const int size = 14;
        int middle = (frame.Left + frame.Right) / 2, center = (frame.Top + frame.Bottom) / 2;
        if (s.XLabel.Length > 0) yield return At(s.XLabel, middle - Width(s.XLabel, size) / 2, frame.Bottom + 28, 0, 1);
        if (s.YLabel.Length > 0) yield return At(s.YLabel, frame.Left - 62, center - Width(s.YLabel, size) / 2, 90, 2);
        if (s.RightAxis is { Label.Length: > 0 } right) yield return At(right.Label, frame.Right + 40, center - Width(right.Label, size) / 2, 90, 3);
        if (s.TopAxis is { Label.Length: > 0 } above) yield return At(above.Label, middle - Width(above.Label, size) / 2, frame.Top - 46, 0, 4);
        if (!s.ShowLegend || data.Series.Count < 2 && !s.LegendForOne) yield break;
        for (int i = 0, line = 0; i < data.Series.Count; i++)
            if (data.Series[i].Label.Length > 0) yield return At(data.Series[i].Label, frame.Left + 50, frame.Top + 10 + 20 * line++, 0, 0, i + 1);

        PlotText At(string text, int left, int top, int angle, int axis, int curve = 0)
        {
            int width = Width(text, size), height = size + 4;
            return new PlotText { Text = text, Left = left, Top = top, Right = left + (angle == 0 ? width : height), Bottom = top + (angle == 0 ? height : width), Size = size, Angle = angle, Axis = axis, Curve = curve };
        }
    }

    /// <summary>Makes texts with a place of their own of what a plot shows by itself.</summary>
    internal static void PlaceCaptions(PlotData data)
    {
        if (data.Frame != null) return;
        PlotFrame frame = data.Settings.Size is { } size ? UsualFrame with { Right = UsualFrame.Left + size.Width, Bottom = UsualFrame.Top + size.Height } : UsualFrame;
        for (int i = 0; i < data.Texts.Count; i++) if (data.Texts[i].Within is { } at) data.Texts[i] = Placed(data.Texts[i], at, frame);
        data.Texts.AddRange(Captions(data, frame));
        if (data.Settings.Title is { Length: > 0 } title && data.Settings.TopAxis == null)
        {
            const int large = 16;
            int left = (frame.Left + frame.Right) / 2 - Width(title, large) / 2;
            data.Texts.Add(new PlotText { Text = @"\b" + title, Left = left, Top = frame.Top - 30, Right = left + Width(title, large), Bottom = frame.Top - 30 + large + 4, Size = large });
        }
        data.Frame = frame;
    }

    /// <summary>The record of a drawing. What was not changed stays as the file has it.</summary>
    internal static Shape EncodeShape(PlotShape shape)
    {
        PlotShape? was = shape.Stored == null ? null : EesPlotReader.ShapeOf(shape.Stored);
        bool isLine = shape.Kind is PlotShapeKind.Line or PlotShapeKind.Arrow;
        byte[] r;
        if (shape.Stored != null) r = (byte[])shape.Stored.Record.Clone();
        else
        {
            r = new byte[ShapeSize];
            r[0] = (byte)(shape.Kind switch { PlotShapeKind.Box => 1, PlotShapeKind.Ellipse => 2, _ => 0 });
            r[0x38] = 1;
            if (isLine) Put16(r, 0x3B, 3);
        }
        Put16(r, 1, shape.LineType);
        Put16(r, 5, shape.X1); Put16(r, 7, shape.Y1); Put16(r, 9, shape.X2); Put16(r, 11, shape.Y2);
        void Paint(int at, string color)
        {
            int rgb = int.Parse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            (r[at], r[at + 1], r[at + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        Paint(0x0D, shape.Color);
        if (isLine && (was == null || was.Kind != shape.Kind)) r[0x35] = (byte)(shape.Kind == PlotShapeKind.Arrow ? 1 : 0);
        if (!isLine && (was == null || was.Fill != shape.Fill))
        {
            if (shape.Fill == null) Put16(r, 0x41, 0);
            else
            {
                Paint(0x11, shape.Fill);
                if (r[0x41] == 0) Put16(r, 0x41, 1);
            }
        }
        if (!isLine && (was == null || was.SeesThrough != shape.SeesThrough)) r[0x4D] = (byte)(shape.SeesThrough ? 1 : 0);
        return new Shape { Record = r, Data = shape.Stored?.Data };
    }

    // ------------------------------------------------------------------ what EES has in new records

    private static byte[] NewCurve()
    {
        var r = new byte[CurveSize];
        Put16(r, 0x38, 1);
        r[0x97] = r[0x99] = r[0xA7] = r[0xD0] = 1;
        r[0xA1] = r[0xA3] = 1;
        return r;
    }

    private static byte[] NewWindow()
    {
        var r = new byte[PlotWindowSize];
        r[0x08] = r[0x0A] = 0x60;                                   // colours of the frame
        r[0x2C] = r[0x2E] = r[0x30] = r[0x32] = 16;                 // sizes of the numbers on the axes
        r[0x37] = 1; r[0x39] = 5; r[0x3B] = 3; r[0x3F] = 9;
        r[0x46] = 1; r[0x4D] = 1;
        return r;
    }
}
