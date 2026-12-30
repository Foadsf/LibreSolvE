using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>What the options in EES's smaller windows do: Find, Sort, Paste Special, Constants, Solve Table and Min/Max.</summary>
public class DialogOptionTests
{
    private static LseExecutionResult Run(string text)
    {
        var r = LseEngine.Run(text, new LseRunOptions());
        Assert.True(r.Succeeded, r.FailureMessage);
        return r;
    }

    [Fact]
    public void A_constant_has_a_value_and_units_in_both_systems()
    {
        const string model = "$Constant kw#=0.6 [W/m-K] 0.3467 [Btu/hr-ft-R]\n$Constant half#=kw#/2-1\n$Constant fluid#$='Water'\nf$=fluid#$\nx=kw#\ny=half#\nh=kw#*2 [K]\n";
        var si = Run("$UnitSystem SI K kPa\n" + model).Store!;
        Assert.Equal((0.6, -0.7, "Water"), (si.GetVariable("x"), Math.Round(si.GetVariable("y"), 12), si.GetStringVariable("f$")));
        Assert.Equal("W/m-K", si.GetUnit("kw#"));
        Assert.Equal(0.3467, Run("$UnitSystem Eng R psia\n" + model).Store!.GetVariable("x"));
        // Every function knows it.
        Assert.Equal("Water!", Run("$Constant fluid#$='Water'\nFUNCTION f$(x)\nf$:=concat$(fluid#$,'!')\nEND\na$=f$(1)\n").Store!.GetStringVariable("a$"));
        Assert.False(LseEngine.Run("$Constant k#=what\nx=1\n", new LseRunOptions()).Succeeded);
    }

    [Fact]
    public void The_unit_check_knows_the_units_of_constants()
    {
        var good = Run("$UnitSystem SI K kPa kJ\nT=300 [K]\nh=R#*T\nv=g#*2 [s]\n");
        Assert.Empty(good.UnitReport!.Issues);
        Assert.Equal("m/s", good.Store!.GetUnit("v"));
        Assert.DoesNotContain("g#", good.Store.GetAllUnits().Keys);
        var wrong = LseEngine.Run("$UnitSystem SI K kPa kJ\nv=g#*2 [s]\n$VarInfo v Units='kg'\n", new LseRunOptions());
        Assert.NotEmpty(wrong.UnitReport!.Issues);
    }

    [Fact]
    public void The_file_of_constants_is_the_one_of_EES()
    {
        string file = Path.Combine(Path.GetTempPath(), $"lse-constants-{Guid.NewGuid():N}.txt");
        var before = VariableStore.UserConstants;
        try
        {
            File.WriteAllBytes(file, System.Text.Encoding.Latin1.GetBytes("//Name [tab] Description\r\nmy_k#\tWärme\t2.5\tW/m-K\t1.4\tBtu/hr-ft-R\r\nnot a constant\r\nmy_n#\tOnly one value\t3\t\r\n"));
            var read = UserConstants.Read(file);
            Assert.Equal(new[] { "my_k#", "my_n#" }, read.Select(c => c.Name));
            Assert.Equal(("Wärme", 2.5, "W/m-K", 1.4), (read[0].Description, read[0].SiValue, read[0].SiUnit, read[0].EngValue));
            Assert.Equal(3, read[1].EngValue);

            UserConstants.Add(new ConstantInfo("my_s#$", "a text", double.NaN, "", double.NaN, "", "steel"), file);
            Assert.Equal(3, UserConstants.Read(file).Count);
            Assert.Equal(new object[] { 5.0, "steel" }, Run("x=2*my_k#\ns$=my_s#$\n").Store is { } s ? new object[] { s.GetVariable("x"), s.GetStringVariable("s$") } : Array.Empty<object>());
            Assert.Contains("my_k#", VariableStore.ListConstants(true));
            Assert.Throws<FormatException>(() => UserConstants.Add(new ConstantInfo("g#", "", 1, "", 1, ""), file));
            Assert.Throws<FormatException>(() => UserConstants.Add(new ConstantInfo("k", "", 1, "", 1, ""), file));
            foreach (var c in UserConstants.Read(file)) Assert.True(Run(UserConstants.Directive(c) + "\nz=1\n").Succeeded);
            UserConstants.Remove("my_s#$", file);
            Assert.Equal(2, UserConstants.Read(file).Count);
        }
        finally { VariableStore.UserConstants = before; File.Delete(file); }
    }

    [Theory]
    [InlineData("T", false, false, 6)]
    [InlineData("T", true, false, 5)]
    [InlineData("T", true, true, 2)]
    [InlineData("T_1", false, true, 1)]
    [InlineData("", false, false, 0)]
    public void Find_can_match_the_case_and_whole_names(string what, bool match, bool word, int count)
        => Assert.Equal(count, new TextSearch(what, match, word).Count("T=T_1+Tt\nT[2]=COS_T_1"));

    [Fact]
    public void Find_goes_both_ways_and_replace_keeps_other_names()
    {
        const string text = "T=T_1+2\nh=T";
        var t = new TextSearch("t", WholeWord: true);
        Assert.Equal((0, 10), (t.Next(text, 0), t.Next(text, 1)));
        Assert.Equal(0, t.Around(text, 10, 11, false)); // on to the beginning again
        Assert.Equal(0, t.Around(text, 10, 11, true));
        Assert.Equal(10, t.Around(text, 0, 1, true));
        Assert.Equal("Temp=T_1+2\nh=Temp", t.ReplaceAll(text, "Temp"));
        Assert.True(t.IsAt(text, 10, 11) && !t.IsAt(text, 2, 3));
    }

    private static LookupGrid Lookup(params double[][] rows)
    {
        var table = new LookupTable("L", Enumerable.Range(1, rows[0].Length).Select(i => $"c{i}"));
        table.Rows.AddRange(rows);
        return new LookupGrid(table);
    }

    private static double[] Column(GridTable g, int c) => Enumerable.Range(0, g.RowCount).Select(r => g[r, c].Number).ToArray();

    [Fact]
    public void Sort_takes_some_rows_or_one_column()
    {
        LookupGrid New() => Lookup(new[] { 9.0, 1 }, new[] { 5.0, 2 }, new[] { 7.0, 3 }, new[] { 1.0, 4 });
        var g = New();
        g.Sort(0, false, 0, 2);
        Assert.Equal(new[] { 5.0, 7, 9, 1, 2, 3, 1, 4 }, Column(g, 0).Concat(Column(g, 1)));
        g = New();
        g.Sort(0, true, onlyThis: true);
        Assert.Equal(new[] { 9.0, 7, 5, 1, 1, 2, 3, 4 }, Column(g, 0).Concat(Column(g, 1)));
        Assert.Throws<FormatException>(() => g.Sort(0, false, 3, 1));
    }

    [Fact]
    public void Copy_in_E_format_has_14_digits()
        => Assert.Equal("3.3333333333333E-01\t2.0000000000000E+05\r\n", Lookup(new[] { 1.0 / 3, 2e5 }).Copy(0, 0, 0, 1, exponents: true));

    [Fact]
    public void Paste_special_brings_names_and_units()
    {
        var g = Lookup(new[] { 0.0, 0 });
        g.SetFormat(0, "F2");
        g.Look.SetColumn("c1", 3);
        g.PasteSpecial(0, 0, "c2,Temp,h\n[-],[C],kJ/kg\n1,2,3\n4,5,6\n", PastedHeadings.NamesAndUnits, ',');
        Assert.Equal(new[] { ("c2", "-"), ("Temp", "C"), ("h", "kJ/kg") }, Enumerable.Range(0, 3).Select(g.Heading));
        Assert.Equal((2, 6.0), (g.RowCount, g[1, 2].Number));
        Assert.Equal(("F2", 3), (g.FormatOf(0), g.Look.ColumnColour("c2"))); // the look of a column stays with it

        g.PasteSpecial(2, 3, "P [kPa]\r\n7\r\n", PastedHeadings.Names);
        Assert.Equal(("P", "kPa"), g.Heading(3));
        Assert.Equal(7, g[2, 3].Number);
        g.PasteSpecial(0, 4, "  8   9 ", PastedHeadings.None, ' ');
        Assert.Equal((6, 9.0), (g.ColumnCount, g[0, 5].Number));
        Assert.Throws<FormatException>(() => g.PasteSpecial(0, 0, "h\n1\n", PastedHeadings.Names));
        Assert.Throws<FormatException>(() => g.PasteSpecial(0, 0, "a\tb", PastedHeadings.Names));
        Assert.Throws<FormatException>(() => g.Rename(0, "TEMP", ""));
    }

    [Fact]
    public void Solve_table_with_options_is_what_the_macro_plays()
    {
        var how = new TableRunOptions(2, 5, Backwards: true, StopAtError: true, UpdateGuesses: true);
        var c = CommandText.Parse(MacroText.SolveTable("Table 1", how));
        Assert.True(c.Has("R") && c.Has("S") && c.Has("U"));
        Assert.Equal(("2..5", "Table 1"), (c.Take("Rows"), c.Arguments[0].Trim('\'')));
        Assert.Equal("SolveTable 'Table 1'", MacroText.SolveTable("Table 1", new TableRunOptions()));
    }

    [Fact]
    public void A_search_ends_after_the_calls_it_may_make()
    {
        var spec = new OptimizationSpec("y", new[] { ("x", 0.0, 10.0), ("z", 0.0, 10.0) }, false, OptimizationAlgorithm.NelderMead, MaxCalls: 12);
        var found = OptimizationEngine.Optimize("y=(x-3)^2+(z-4)^2\nx=1\nz=1\n", spec);
        Assert.InRange(found.Evaluations, 5, 14);
        Assert.InRange(found.OptimalObjective, 0, 24.99); // it starts at 25 or more
    }

    private static readonly PlotAxis Fancy = new() { Min = 0, Max = 4e6, Step = 1e6, Grid = true, MinorTicks = 3, MinorGrid = true, ZeroLine = true, Power = 6, Angle = 45 };

    private static PlotData Curve()
    {
        var plot = new PlotData();
        plot.Series.Add(new PlotSeries { Name = "y", XValues = { 0, 1e6, 4e6 }, YValues = { 0, 2, 3 }, MarkerStyle = "circle", MarkerEvery = 2 });
        return plot;
    }

    [Fact]
    public void An_axis_shows_a_power_of_ten_and_sloping_numbers()
    {
        var plot = Curve();
        plot.Settings.XAxis = Fancy;
        var scene = PlotScene.Build(plot);
        var texts = scene.Items.OfType<SceneText>().Select(t => (Text: string.Concat(t.Runs.Select(r => r.Text)), t.Angle)).ToList();
        foreach (string n in new[] { "0", "1", "2", "3", "4" }) Assert.Contains((n, 45.0), texts);
        Assert.Contains(("×106", 0.0), texts); // the 6 is raised
        Assert.DoesNotContain(texts, t => t.Text.Contains('E') || t.Text.Contains("10") && t.Angle != 0);
        plot.Settings.XAxis = Fancy with { MinorGrid = false };
        Assert.Equal(12, scene.Items.Count - PlotScene.Build(plot).Items.Count); // three grid lines in each of four parts
    }

    [Fact]
    public void Axes_and_symbols_are_kept_in_an_EES_file()
    {
        string file = Path.Combine(Path.GetTempPath(), $"lse-axes-{Guid.NewGuid():N}.ees");
        try
        {
            var session = new ModelSession(new EesDocument { EquationsText = "x=1\n" }, file, new LseRunOptions());
            session.Plots.Add(new SessionPlot("Plot 1", () => Curve()));
            session.Plots[0].SetAxis(PlotAxisName.X, Fancy);
            session.Plots[0].SetAxis(PlotAxisName.Y, new PlotAxis { Min = 0, Max = 3, Step = 1, MinorTicks = 0, Power = -2, Angle = -30 });
            session.Save(file);
            var read = EesBinaryCodec.ReadFile(file).Plots.Single().ToPlotData();
            var x = read.Settings.XAxis!;
            Assert.Equal((true, 3, true, true, 6, 45), (x.Grid, x.MinorTicks, x.MinorGrid, x.ZeroLine, x.Power, x.Angle));
            var y = read.Settings.YAxis!;
            Assert.Equal((false, 0, false, false, -2, -30), (y.Grid, y.MinorTicks, y.MinorGrid, y.ZeroLine, y.Power, y.Angle));
            Assert.Equal(2, read.Series[0].MarkerEvery);
            Assert.Throws<FormatException>(() => session.Plots[0].SetAxis(PlotAxisName.X, Fancy with { Angle = 100 }));
        }
        finally { File.Delete(file); }
    }
}
