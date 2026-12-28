using System.Text;
using System.Xml.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Plot windows saved in .EES files, and how plots are drawn. The records here are written by the tests themselves.</summary>
public class PlotTests
{
    /// <summary>Writes the part of an .EES file that holds the plots.</summary>
    private sealed class PlotBytes
    {
        public readonly MemoryStream Out = new();

        public PlotBytes U16(int v) { Out.Write(BitConverter.GetBytes((ushort)v)); return this; }
        public PlotBytes U32(int v) { Out.Write(BitConverter.GetBytes(v)); return this; }
        public PlotBytes Record(int size, bool withSize, Action<byte[]> fill)
        {
            if (withSize) U32(size);
            var record = new byte[size];
            fill(record);
            Out.Write(record);
            return this;
        }
        public PlotBytes Floats(params double[] values)
        {
            foreach (double v in values) { var b = new byte[10]; EesBinaryCodec.WriteFloat80(v, b, 0); Out.Write(b); }
            return this;
        }

        public static void I16(byte[] r, int at, int v) => BitConverter.GetBytes((short)v).CopyTo(r, at);
        public static void Text(byte[] r, int at, string text) { r[at] = (byte)text.Length; Encoding.Latin1.GetBytes(text).CopyTo(r, at + 1); }

        public static void Curve(byte[] r, int n, string x, string y, (double, double, double) xs, (double, double, double) ys)
        {
            I16(r, 0, n);
            EesBinaryCodec.WriteFloat80(xs.Item1, r, 0x10); EesBinaryCodec.WriteFloat80(xs.Item2, r, 0x24); EesBinaryCodec.WriteFloat80(xs.Item3, r, 0xD4);
            EesBinaryCodec.WriteFloat80(ys.Item1, r, 0x1A); EesBinaryCodec.WriteFloat80(ys.Item2, r, 0x2E); EesBinaryCodec.WriteFloat80(ys.Item3, r, 0xDE);
            I16(r, 0x38, 1); I16(r, 0x3A, n);
            Text(r, 0x44, x); Text(r, 0x63, y);
            r[0x9F] = r[0xA0] = 3; r[0xA5] = 8; r[0xA7] = 1; r[0xA9] = 1;
        }

        public static void Window(byte[] r, string title)
        {
            I16(r, 0, 60); I16(r, 2, 40); I16(r, 4, 460); I16(r, 6, 340); I16(r, 0x2E, 14);
            Text(r, 0x1BF, title);
        }
    }

    private static byte[] TwoCurvesWithErrorBars()
    {
        var b = new PlotBytes().U16(1).U16(3); // one plot, two curves and one set of error bars
        b.Record(524, true, r =>
        {
            PlotBytes.Curve(r, 3, "x[i]", "y[i]", (0, 4, 1), (1, 1000, 0));
            r[0x0D] = 1; r[0x95] = 3; r[0xBD] = 1; r[0xAB] = 8; r[0xAD] = 2; // log y, from the Arrays table, updated, red filled circles
        }).Floats(1, 2, 3).Floats(10, 20, 30);
        b.Record(524, false, r => PlotBytes.I16(r, 0, 3)).Floats(0.1, 0.1, 0.1).Floats(1, 2, 3);
        b.Record(524, true, r =>
        {
            PlotBytes.Curve(r, 2, "x[i]", "eta", (0, 4, 1), (0, 1, 0.25));
            r[0x97] = 2; r[0xA9] = 4; r[0xAD] = 1; // right axis, dashed, blue
        }).Floats(0, 4).Floats(0.25, 0.75);
        b.U16(2).U32(408);
        b.Record(408, false, r => { PlotBytes.Text(r, 0x98, "\\bT\\d1\\n [K]"); r[0x84] = 1; PlotBytes.I16(r, 0x51, 200); PlotBytes.I16(r, 0x53, 380); PlotBytes.I16(r, 0x55, 260); PlotBytes.I16(r, 0x57, 400); PlotBytes.I16(r, 0x69, 16); });
        b.Record(408, false, r => { PlotBytes.Text(r, 0, "a < b & c"); PlotBytes.I16(r, 0x51, 100); PlotBytes.I16(r, 0x53, 60); PlotBytes.I16(r, 0x55, 160); PlotBytes.I16(r, 0x57, 76); PlotBytes.I16(r, 0x69, 12); });
        b.U16(1).U32(165).Record(165, false, r => { PlotBytes.I16(r, 5, 100); PlotBytes.I16(r, 7, 100); PlotBytes.I16(r, 9, 150); PlotBytes.I16(r, 11, 150); r[53] = 1; });
        b.Record(1160, true, r => PlotBytes.Window(r, "Plot 1"));
        return b.Out.ToArray();
    }

    /// <summary>The text of an .EES file with this behind its variables.</summary>
    private static EesDocument WithPlots(byte[] plots, string equations = "")
    {
        var tail = new byte[16 + plots.Length + 8];
        plots.CopyTo(tail, 16);
        return new EesDocument { EquationsText = equations, RawPostVarTrailer = tail, EndOfTables = 16 };
    }

    [Fact]
    public void A_stored_plot_keeps_its_curves_axes_texts_and_shapes()
    {
        EesPlot plot = Assert.Single(EesPlotReader.Read(TwoCurvesWithErrorBars(), 0));
        Assert.Equal("Plot 1", plot.Title);
        Assert.Equal((60, 40, 460, 340), plot.Frame);
        Assert.Equal(2, plot.Curves.Count);
        Assert.Equal(new[] { 0.1, 0.1, 0.1 }, plot.Curves[0].XErrors);
        Assert.Equal(new[] { 1.0, 2.0, 3.0 }, plot.Curves[0].YErrors);

        PlotData data = plot.ToPlotData();
        Assert.Equal(new[] { 10.0, 20.0, 30.0 }, data.Series[0].YValues);
        Assert.True(data.Series[0].MarkerFilled);
        Assert.Equal("#FF0000", data.Series[0].Color);
        Assert.True(data.Settings.YAxis!.IsLog);
        Assert.Equal(1000, data.Settings.YAxis.Max, 9);
        Assert.True(data.Series[1].OnRightAxis);
        Assert.Equal("dashed", data.Series[1].LineStyle);
        Assert.Equal(0.25, data.Settings.RightAxis!.Step, 9);
        Assert.Equal("T_1 [K]", data.Settings.XLabel);
        Assert.Equal(PlotShapeKind.Arrow, Assert.Single(data.Shapes).Kind);
    }

    [Fact]
    public void A_curve_that_follows_a_table_shows_the_new_solution()
    {
        const string equations = "Duplicate i=1,3\n x[i] = i\n y[i] = i^2 * 7\nEnd\n";
        EesDocument document = WithPlots(TwoCurvesWithErrorBars(), equations);
        var solved = LseEngine.Run(equations);
        Assert.True(solved.Succeeded, solved.FailureMessage);
        PlotData plot = Assert.Single(document.CurrentPlots(solved));
        Assert.Equal(new[] { 7.0, 28.0, 63.0 }, plot.Series[0].YValues);
        Assert.Equal(new[] { 0.25, 0.75 }, plot.Series[1].YValues); // this one does not follow a table

        // Without a solution, or when it has other variables, the saved points stay.
        Assert.Equal(new[] { 10.0, 20.0, 30.0 }, Assert.Single(document.CurrentPlots()).Series[0].YValues);
        Assert.Equal(new[] { 10.0, 20.0, 30.0 }, Assert.Single(document.CurrentPlots(LseEngine.Run("a = 1"))).Series[0].YValues);
    }

    [Fact]
    public void A_curve_finds_its_column_after_an_underscore_was_added_to_the_name()
    {
        byte[] bytes = new PlotBytes().U16(1).U16(1).Record(524, true, r =>
        {
            PlotBytes.Curve(r, 2, "T1", "QEvap", (0, 4, 1), (0, 9, 1));
            r[0x95] = 1; r[0xBD] = 1;
        }).Floats(1, 2).Floats(3, 4).U16(0).U32(408).U16(0).U32(165).Record(1160, true, r => PlotBytes.Window(r, "Plot 1")).Out.ToArray();
        var table = LseEngine.RunParametricSweep("Q_Evap = 2 * T[1]", new ParametricSweepSpec("T[1]", 1, 3, 2), new LseRunOptions());
        Assert.Equal(new[] { 2.0, 6.0 }, Assert.Single(WithPlots(bytes).CurrentPlots(null, table)).Series[0].YValues);
    }

    [Fact]
    public void Bytes_that_only_look_like_a_plot_are_not_read_as_one()
    {
        byte[] cut = TwoCurvesWithErrorBars()[..900];
        Assert.Empty(EesPlotReader.Read(cut, 0));
        Assert.Empty(EesPlotReader.Read(new byte[3000], 0));
        Assert.Empty(EesPlotReader.Read(Array.Empty<byte>(), 0));
    }

    [Fact]
    public void Points_are_drawn_where_the_axes_say()
    {
        PlotData data = Assert.Single(EesPlotReader.Read(TwoCurvesWithErrorBars(), 0)).ToPlotData();
        PlotScene scene = PlotScene.Build(data);
        var (left, top, right, bottom) = scene.Axes;
        Assert.Equal(400, right - left, 6);
        Assert.Equal(300, bottom - top, 6);
        ScenePath red = scene.Items.OfType<ScenePath>().First(p => p.Stroke == "#FF0000" && p.Clipped && p.Points.Count == 3);
        Assert.Equal(left + 100, red.Points[0].X, 6); // x = 1 on 0..4
        Assert.Equal(bottom - 100, red.Points[0].Y, 6); // y = 10 on 1..1000, logarithmic
        ScenePath blue = scene.Items.OfType<ScenePath>().First(p => p.Stroke == "#0000FF" && p.Clipped);
        Assert.Equal(bottom - 75, blue.Points[0].Y, 6); // 0.25 on the right axis, 0..1
    }

    [Fact]
    public void An_svg_file_is_valid_xml_with_the_texts_of_the_plot()
    {
        string svg = new SvgPlotRenderer().RenderToSvg(Assert.Single(EesPlotReader.Read(TwoCurvesWithErrorBars(), 0)).ToPlotData());
        XElement root = XDocument.Parse(svg).Root!;
        XNamespace ns = "http://www.w3.org/2000/svg";
        var texts = root.Elements(ns + "text").Select(t => t.Value).ToList();
        Assert.Contains("a < b & c", texts);
        Assert.Contains("T1 [K]", texts);
        Assert.Contains("100", texts); // on the logarithmic axis
    }

    [Theory]
    [InlineData(@"\bT\d1\n [K]", "T_1 [K]")]
    [InlineData(@"m\u3\n/s", "m^3/s")]
    [InlineData(@"V\. [L]", "V\u0307 [L]")]
    [InlineData(@"\\ and plain", null)]
    [InlineData("", "")]
    [InlineData(@"ends with \", null)]
    public void Formatting_codes_do_not_show_in_a_text(string marked, string? plain)
    {
        string got = PlotMarkup.Plain(marked);
        if (plain != null) Assert.Equal(plain, got);
        else Assert.DoesNotContain(@"\b", got);
    }

    [Fact]
    public void A_contour_plot_runs_from_left_to_right_and_from_the_bottom_up()
    {
        // z = x + 10 y; the first index of the stored matrix is x.
        const int n = 5;
        var z = new double[(n + 1) * (n + 1)];
        for (int i = 0; i <= n; i++) for (int j = 0; j <= n; j++) z[i * (n + 1) + j] = i / 5.0 + 10 * j / 5.0;
        var b = new PlotBytes().U16(1).U16(1);
        b.Record(524, true, r => { PlotBytes.Curve(r, 3 + z.Length, "x", "y", (0, 1, 0.2), (0, 1, 0.2)); PlotBytes.Text(r, 0x10C, "z"); r[0xA9] = 0; })
            .Floats(new[] { n, 0.0, 1.0 }.Concat(z).ToArray())
            .Floats(new[] { n, 0.0, 1.0, 0.0, 11.0, 1.0 }.Concat(new double[z.Length - 3]).ToArray());
        b.U16(0).U32(408).U16(0).U32(165).Record(1160, true, r => PlotBytes.Window(r, "Contour"));
        PlotData plot = Assert.Single(EesPlotReader.Read(b.Out.ToArray(), 0)).ToPlotData();
        Assert.NotNull(plot.Grid);
        Assert.Equal(1.0, plot.Grid.Z[n, 0], 9);
        Assert.Equal(10.0, plot.Grid.Z[0, n], 9);
        SceneImage picture = PlotScene.Build(plot).Items.OfType<SceneImage>().First();
        int w = picture.Pixels.GetLength(0), h = picture.Pixels.GetLength(1);
        int Red(int x, int y) => picture.Pixels[x, y] >> 16;
        int Blue(int x, int y) => picture.Pixels[x, y] & 255;
        Assert.True(Red(w / 2, 1) > Blue(w / 2, 1), "large values, at the top, are red");
        Assert.True(Blue(w / 2, h - 2) > Red(w / 2, h - 2), "small values, at the bottom, are blue");
    }

    /// <summary>
    /// In EES's own files: the points of a curve from a Parametric Table are the cells of that table. Not in all: some
    /// tables were solved again by a newer EES, with other steam properties, than the one that drew the plot.
    /// </summary>
    [CorpusFact]
    public void Stored_curves_agree_with_the_stored_tables()
    {
        int plots = 0, compared = 0;
        var problems = new List<string>();
        foreach (string file in Directory.EnumerateFiles(CorpusFactAttribute.Folder!).Where(f => Path.GetExtension(f).Equals(".ees", StringComparison.OrdinalIgnoreCase)))
        {
            EesDocument document = EesBinaryCodec.ReadFile(file);
            foreach (EesPlot plot in document.Plots)
            {
                plots++;
                string svg = new SvgPlotRenderer().RenderToSvg(plot.ToPlotData());
                XDocument.Parse(svg);
                if (svg.Contains("NaN") || svg.Contains("Infinity")) problems.Add($"{Path.GetFileName(file)} {plot.Title}: not a number in the drawing");
                PlotData data = plot.ToPlotData();
                if (data.Series.Count != plot.Curves.Count) continue; // a contour or a surface
                foreach (EesPlotCurve curve in plot.Curves.Where(c => c is { Source: EesPlotSource.Parametric, FollowsTable: true, ZName: "" }))
                {
                    var points = data.Series[plot.Curves.IndexOf(curve)];
                    bool agrees = document.ParametricTables.Any(t => Column(t, curve.XName, curve) is { } x && Column(t, curve.YName, curve) is { } y && Same(x, points.XValues) && Same(y, points.YValues));
                    if (agrees) compared++;
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.True(plots >= 100, $"only {plots} plots were read");
        Assert.True(compared >= 30, $"only {compared} curves equal the columns of a table");

        static List<double>? Column(EesParametricTable table, string name, EesPlotCurve curve)
        {
            int c = table.Columns.ToList().FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (c < 0 || curve.FirstRow < 1 || curve.LastRow > table.Rows.Count) return null;
            return Enumerable.Range(curve.FirstRow - 1, curve.LastRow - curve.FirstRow + 1).Select(r => table.Rows[r][c]).ToList();
        }
        static bool Same(List<double> a, List<double> b) => a.Count == b.Count && a.Zip(b).All(p => Math.Abs(p.First - p.Second) <= 1e-6 * Math.Max(1e-12, Math.Abs(p.Second)));
    }
}
