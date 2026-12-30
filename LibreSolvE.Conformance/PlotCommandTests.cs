using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>EES's Plots menu: New Plot, Overlay, Modify Plot, Modify Axes, Curve Fit and Linear Regression.</summary>
public sealed class PlotCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-plots").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private ModelSession Solved(string equations)
    {
        var session = new ModelSession(new EesDocument { EquationsText = equations }, Path.Combine(_folder, "model.ees"));
        Assert.True(session.Solve().Succeeded);
        return session;
    }

    private const string Squares = "duplicate i=1,5\n x[i]=i\n y[i]=i^2\n z[i]=100-10*i\nend\n";

    private ModelSession Reopened(ModelSession session)
    {
        string path = Path.Combine(_folder, "saved.ees");
        session.Save(path);
        return new ModelSession(path);
    }

    [Fact]
    public void NewPlot_DrawsSeveralVariablesInDifferentColours_AndIsSaved()
    {
        var session = Solved(Squares);
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") { Legend = true }, new CurveRequest("ARR", "x[i]", "z[i]") { Symbol = 1, OnRightAxis = true, Legend = true } }) { Name = "squares" });
        PlotData plot = session.Plots[0].Data;
        Assert.Equal(new[] { 1.0, 4, 9, 16, 25 }, plot.Series[0].YValues);
        Assert.NotEqual(plot.Series[0].Color, plot.Series[1].Color);
        PlotAxis right = session.Plots[0].AxisOf(PlotAxisName.Right)!;
        Assert.True(right.Min <= 50 && right.Max is >= 90 and < 120, $"{right.Min}..{right.Max}");

        var again = Reopened(session);
        SessionPlot read = Assert.Single(again.Plots);
        Assert.Equal("squares", read.Name);
        Assert.Equal(2, read.Data.Series.Count);
        Assert.True(read.Data.Series[1].OnRightAxis);
        Assert.Equal("circle", read.Data.Series[1].MarkerStyle);
        Assert.Equal(2, read.Data.Texts.Count(t => t.Curve > 0));
    }

    [Fact]
    public void AutomaticUpdate_FollowsTheTable_AndOtherCurvesDoNot()
    {
        var session = Solved("n=3\n" + Squares.Replace("i^2", "i^2*n"));
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") { FollowsTable = true }, new CurveRequest("ARR", "x[i]", "y[i]") }));
        session.Refresh(new EesDocument { EquationsText = "n=5\n" + Squares.Replace("i^2", "i^2*n") }, new LseRunOptions(), session.ModelPath);
        session.Solve();
        Assert.Equal(125, session.Plots[0].Data.Series[0].YValues[^1]);
        Assert.Equal(75, session.Plots[0].Data.Series[1].YValues[^1]);
        // The scale is chosen from what is drawn now.
        Assert.True(session.Plots[0].AxisOf(PlotAxisName.Y)!.Max >= 125);

        // The file keeps the difference.
        var curves = EesBinaryCodec.ReadFile(SavedAs(session)).Plots[0].Curves;
        Assert.Equal(new[] { true, false }, curves.Select(c => c.FollowsTable));
    }

    private string SavedAs(ModelSession session) { string path = Path.Combine(_folder, "file.ees"); session.Save(path); return path; }

    /// <summary>What the apps go on with after Stop.</summary>
    [Fact]
    public void ATwin_HasThePlots_AndDrawsThemFromItsOwnTables()
    {
        var session = Solved("n=3\n" + Squares.Replace("i^2", "i^2*n"));
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") { FollowsTable = true } }) { Name = "mine", Title = "before" });
        var twin = session.Twin();
        session.Plots[0].SetTitle("changed by what was stopped");
        session.NewPropertyPlot("Water", "TS", Array.Empty<double>(), Array.Empty<double>());
        SessionPlot plot = Assert.Single(twin.Plots);
        Assert.Equal(("mine", "before"), (plot.Name, plot.Data.Settings.Title));
        twin.Refresh(new EesDocument { EquationsText = "n=5\n" + Squares.Replace("i^2", "i^2*n") }, new LseRunOptions(), session.ModelPath);
        twin.Solve();
        Assert.Equal(125, twin.Plots[0].Data.Series[0].YValues[^1]);
        Assert.Equal(75, session.Plots[0].Data.Series[0].YValues[^1]);
        Assert.Equal("mine", Assert.Single(Reopened(twin).Plots).Name);
    }

    [Fact]
    public void AWrongExpression_IsAFormatException()
    {
        var scope = Solved("a=2\n").Scope;
        Assert.Equal(4, scope.Number("a*2"));
        foreach (string wrong in new[] { "200)", "1e+", "a*" }) Assert.Throws<FormatException>(() => scope.Number(wrong));
    }

    [Theory]
    [InlineData("SI C kPa kJ mass", 101.325)]
    [InlineData("SI C Pa J mass", 101325)]
    [InlineData("SI C bar kJ mass", 1.01325)]
    [InlineData("Eng F psia Btu mass", 14.696)]
    [InlineData("Eng F atm Btu mass", 1)]
    public void ThePressureOfAPsychrometricChart_IsAnAtmosphere(string units, double pressure)
        => Assert.Equal(pressure, PropertyChart.Atmosphere(Solved($"$UnitSystem {units}\na=1\n").Scope.Store.UnitSystem), pressure * 1e-5);

    [Theory]
    [InlineData("Width=12 cm Height=5 in", 454, 480)]
    [InlineData("Width=5 in Height=12 cm", 480, 454)]
    [InlineData("Width=5 Height=5 in", 480, 480)]
    [InlineData("Width=12.7 Height=12.7", 480, 480)]
    public void ModifyPlot_TakesTheUnitBehindEachSize(string sizes, int width, int height)
    {
        var session = Solved(Squares);
        var runner = new MacroRunner(session);
        Assert.True(runner.Run($"NewPlot Name='a' Table=ARR X=x[i] Y=y[i]\nModifyPlot Name='a' {sizes}"), runner.Error);
        Assert.Equal((width, height), session.Plots[0].Size);
    }

    [Fact]
    public void ModifyPlot_ChangesDeletesAndExchanges_AlsoInAPlotFromAFile()
    {
        var first = Solved(Squares);
        first.NewPlot(new PlotRequest(new[] { "y[i]", "z[i]", "x[i]" }.Select(y => new CurveRequest("ARR", "x[i]", y) { Legend = true }).ToList()));
        foreach (var session in new[] { first, Reopened(first) })
        {
            SessionPlot plot = session.Plots[0];
            plot.RemoveCurve(1);
            plot.ModifyCurve(1, plot.LookOf(1) with { Line = 4, Symbol = 8, Color = 2, SymbolSize = 11, Caption = "straight" });
            plot.SetAxis(PlotAxisName.Y, session.AxisOf("0", "30", "10", grid: true), "height");
            plot.Resize(400, 300);
            plot.Update(); // every change is made again
            Assert.Equal(new[] { "y[i]", "x[i]" }, plot.Data.Series.Select(s => s.Name));

            string path = Path.Combine(_folder, "modified.ees");
            session.Save(path);
            var read = new ModelSession(path).Plots[0];
            Assert.Equal(new[] { "y[i]", "x[i]" }, read.Data.Series.Select(s => s.Name));
            Assert.Equal(new CurveLook(4, 8, 11, 2, false, false, false, "straight"), read.LookOf(1));
            Assert.Equal((400, 300), read.Size);
            PlotAxis y = read.AxisOf(PlotAxisName.Y)!;
            Assert.Equal((0, 30, 10, true), (y.Min, y.Max, y.Step, y.Grid));
            Assert.Equal("height", read.HeadingOf(PlotAxisName.Y));
            Assert.Equal(new[] { 1, 2 }, read.Data.Texts.Where(t => t.Curve > 0).Select(t => t.Curve));

            plot.ExchangeAxes();
            Assert.Equal(25, plot.Data.Series[0].XValues[^1]);
            Assert.Equal(30, plot.AxisOf(PlotAxisName.X)!.Max);
            Assert.Equal("height", plot.HeadingOf(PlotAxisName.X));
        }
    }

    [Fact]
    public void Axes_TakeExpressions_AndChooseWhatIsLeftEmpty()
    {
        var session = Solved("top=40\n" + Squares);
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") }) { Y = session.AxisOf("", "top+2", "") });
        PlotAxis y = session.Plots[0].AxisOf(PlotAxisName.Y)!;
        Assert.Equal(42, y.Max);
        Assert.InRange(y.Min, -10, 1);
        Assert.Throws<FormatException>(() => session.AxisOf("0", "10", "", log: true));
        Assert.Throws<FormatException>(() => session.AxisOf("nothing_here", "10", ""));
    }

    [Fact]
    public void BarsAndPolarPlotsAndPointLabels_AreSaved()
    {
        var session = Solved(Squares);
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") { SymbolSize = 20 }, new CurveRequest("ARR", "x[i]", "z[i]") { SymbolSize = 20 } }) { Kind = NewPlotKind.Bars });
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "z[i]", "y[i]") }) { Kind = NewPlotKind.Polar });
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") { PointLabels = true, FirstRow = 2, LastRow = 4 } }));
        Assert.Equal(new[] { "2", "3", "4" }, session.Plots[2].Data.Series[0].PointLabels);
        Assert.Contains(PlotScene.Build(session.Plots[2].Data).Items.OfType<SceneText>(), t => t.Runs[0].Text == "3" && t.Size == 12);
        var read = Reopened(session).Plots;
        Assert.All(read[0].Data.Series, s => Assert.Equal("bar", s.MarkerStyle));
        Assert.Equal(-read[0].Data.Series[0].BarOffset, read[0].Data.Series[1].BarOffset);
        Assert.True(read[1].Data.Settings.IsPolar);
        Assert.Equal(new[] { "2", "3", "4" }, read[2].Data.Texts.Where(t => t.Axis == 0).Select(t => t.Text));
    }

    [Theory]
    [InlineData(SurfaceKind.Bands)]
    [InlineData(SurfaceKind.Surface)]
    public void XyzPlot_IsSaved(SurfaceKind kind)
    {
        var session = Solved("duplicate i=1,4\nduplicate j=1,4\nx[4*(i-1)+j]=i\ny[4*(i-1)+j]=j\nz[4*(i-1)+j]=i*j\nend\nend\n");
        session.NewSurface(new SurfaceRequest("ARR", "x[i]", "y[i]", "z[i]") { Kind = kind, Resolution = 20 });
        PlotGrid made = session.Plots[0].Data.Grid!, read = Reopened(session).Plots[0].Data.Grid!;
        Assert.Equal(kind == SurfaceKind.Surface, read.IsSurface);
        Assert.Equal((1, 4, 1, 4), (read.XMin, read.XMax, read.YMin, read.YMax));
        Assert.Equal(made.Z[20, 20], read.Z[20, 20], 9);
        Assert.InRange(read.Z[20, 20], 15.9, 16.1);
    }

    [Fact]
    public void ErrorBars_ComeFromTheUncertaintyTable_AndAreSaved()
    {
        var document = new EesDocument { EquationsText = "y=x^2" };
        var table = new EesParametricTable { Name = "Table 1" };
        foreach (string column in new[] { "x", "y" }) ParametricEdit.AddColumn(table, column);
        while (table.Rows.Count < 3) { table.Rows.Add(new double[] { double.NaN, double.NaN }); table.IsInput.Add(new bool[2]); table.Text.Add(new string?[2]); }
        for (int r = 0; r < 3; r++) (table.Rows[r][0], table.IsInput[r][0]) = (r + 1, true);
        document.ParametricTables.Add(table);
        var session = new ModelSession(document, Path.Combine(_folder, "u.ees"));
        session.PropagateTable(table, new[] { "y" }, new[] { new InputUncertainty("x", 0.1) }, 1, 3);
        session.NewPlot(new PlotRequest(new[] { new CurveRequest("PAR1", "x", "y") { ErrorBars = true } }));
        Assert.Equal(0.6, session.Plots[0].Data.Series[0].YErrors![2], 5);
        Assert.Equal(0.6, Reopened(session).Plots[0].Data.Series[0].YErrors![2], 5);
    }

    [Fact]
    public void PropertyPlot_TakesACycleOnTop()
    {
        var session = Solved("$UnitSystem SI C kPa kJ mass\nT[1]=20; T[2]=40; s[1]=1.1; s[2]=1.2");
        SessionPlot chart = session.NewPropertyPlot("R134a", "TS", new double[] { 200, 1000 }, Array.Empty<double>());
        int before = chart.Data.Series.Count;
        session.Overlay(chart, new CurveRequest("ARR", "s[i]", "T[i]") { Symbol = 8, PointLabels = true, FollowsTable = true });
        Assert.Equal(before + 1, chart.Data.Series.Count);
        Assert.Equal(40, chart.Data.Series[^1].YValues[1]);
        chart.RemoveCurve(before);
        chart.Update();
        Assert.Equal(before, chart.Data.Series.Count);
        Assert.Equal(before, Reopened(session).Plots[0].Data.Series.Count);
    }

    [Fact]
    public void CurveData_BecomesALookupTable()
    {
        var session = Solved(Squares);
        var plot = session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", "x[i]", "y[i]") }));
        var table = session.CurveToLookup(plot, 0, "points");
        Assert.Equal(16, table.Rows[3][1]);
        Assert.Throws<InvalidOperationException>(() => session.CurveToLookup(plot, 0, "points"));
    }

    [Fact]
    public void Macro_SetsTheSizeOfAPlot_AndDrawsErrorBarsAndLabels()
    {
        var session = Solved(Squares);
        var runner = new MacroRunner(session);
        runner.Run("NewPlot Name='a' Table=ARR X=x[i] Y=y[i] PointLabels ErrorBars\nModifyPlot Name='a' Width=12 cm Height=5 cm\nModifyAxis Y2 Name='a' Min=0 Max=5");
        Assert.Equal((454, 189), session.Plots[0].Size);
        Assert.NotNull(session.Plots[0].Data.Series[0].PointLabels);
    }

    // ------------------------------------------------------------------ fits

    [Fact]
    public void CurveFit_GivesStandardErrorsLikeCurveFit1D()
    {
        double[] x = { 1, 2, 3, 4, 5, 6 }, y = { 2.1, 3.9, 6.2, 7.8, 10.1, 12.2 };
        var fit = Regression.Fit(x, y, "linear");
        // Slope 2.0143 and intercept 0.0, by hand: s² = SSE/4, se(slope) = sqrt(s²/17.5).
        double slope = x.Zip(y).Sum(p => (p.First - 3.5) * p.Second) / 17.5, cut = y.Average() - 3.5 * slope;
        double s2 = x.Zip(y).Sum(p => Math.Pow(p.Second - cut - slope * p.First, 2)) / 4;
        Assert.Equal(slope, fit.Coefficients[1], 10);
        Assert.Equal(Math.Sqrt(s2 / 17.5), fit.Errors[1], 7);
        Assert.Equal(Math.Sqrt(s2 * (1 / 6.0 + 3.5 * 3.5 / 17.5)), fit.Errors[0], 7);
        Assert.Equal(6, fit.Points);
        Assert.StartsWith("y = ", fit.Equation);
    }

    [Theory]
    [InlineData("poly5")]
    [InlineData("poly6")]
    public void CurveFit_FindsPolynomialsOfHighOrder(string form)
    {
        double[] x = Enumerable.Range(0, 12).Select(i => i / 4.0).ToArray(), y = x.Select(v => 1 - 2 * v + 0.5 * Math.Pow(v, 5)).ToArray();
        var fit = Regression.Fit(x, y, form);
        Assert.Equal(0.5, fit.Coefficients[5], 6);
        Assert.Equal(y[^1], fit.CurveY[^1], 6);
    }

    [Fact]
    public void CurveFit_FindsTheUnknownsOfATypedEquation()
    {
        double[] x = Enumerable.Range(0, 25).Select(i => i * 0.4).ToArray(), y = x.Select(v => 3 + 7 * Math.Exp(-0.45 * v)).ToArray();
        var scope = ModelSession.ScopeOf(null, new(), null);
        scope.Store.SetVariable("a1", 99); // a variable of the model with the name of an unknown comes back
        var fit = Regression.FitEquation(x, y, "Y=a0+a1*exp(a2*X)", new[] { (1.0, double.NegativeInfinity, double.PositiveInfinity), (1.0, 0, 100), (-1.0, -5, 0) }, scope);
        Assert.Equal(new[] { 3, 7, -0.45 }, fit.Coefficients.Select(c => Math.Round(c, 6)));
        Assert.Equal("Y = 3+7*exp((-0.45)*X)", fit.Equation);
        Assert.Equal(99, scope.Store.GetVariable("a1"));
        Assert.False(scope.Store.HasVariable("a2"));
        Assert.Throws<FormatException>(() => Regression.FitEquation(x, y, "Y=3*X", Array.Empty<(double, double, double)>(), scope));
    }

    [Fact]
    public void LinearRegression_FitsPowersAndProductsOfSeveralVariables()
    {
        var table = new DataTable { Name = "t" };
        foreach (string name in new[] { "y", "a", "b" }) table.Columns.Add((name, ""));
        for (int i = 0; i < 5; i++) for (int j = 0; j < 5; j++) table.Rows.Add(new[] { 2 + 3.0 * i - j * j + 0.5 * i * j, i, (double)j }.Select(v => new DataCell(v)).ToArray());
        var fit = Regression.Linear(table, "y", new[] { "a", "b" }, new[] { 1, 2 }, products: true);
        double Of(string term) => fit.Terms.Single(t => t.Term == term).Value;
        Assert.Equal((2, 3, -1, 0.5, 0), (Math.Round(Of("1"), 8), Math.Round(Of("a"), 8), Math.Round(Of("b^2"), 8), Math.Round(Of("a*b"), 8), Math.Round(Of("a*b^2"), 8)));
        Assert.Equal(1, fit.RSquared, 10);
        Assert.Equal(25, fit.Fitted.Length);
        // A column that says the same as another gives no answer instead of a wrong one.
        foreach (var (row, i) in table.Rows.Select((r, i) => (r, i))) table.Rows[i][2] = new DataCell(2 * row[1].Number);
        Assert.Throws<InvalidOperationException>(() => Regression.Linear(table, "y", new[] { "a", "b" }, new[] { 1, 1 }, false));
    }

    [Fact]
    public void Guesses_TakeLimitsAndExpressions()
    {
        var scope = Solved("b=4\n").Scope;
        var given = Regression.Guesses("a0=b/2, A2 = 5 (0..10)", scope);
        Assert.Equal((2, double.NegativeInfinity, double.PositiveInfinity), given[0]);
        Assert.Equal((1, double.NegativeInfinity, double.PositiveInfinity), given[1]);
        Assert.Equal((5, 0, 10), given[2]);
        Assert.Throws<FormatException>(() => Regression.Guesses("a7=1", scope));
        Assert.Throws<FormatException>(() => Regression.Guesses("a0=20 (0..10)", scope));
    }

    [Fact]
    public void EveryTypeOfPropertyPlot_SuggestsLinesThatCanBeDrawn()
    {
        var session = Solved("a=1\n");
        foreach (string fluid in new[] { "R134a", "Water", "Air" })
            foreach (string type in PropertyChart.TypeNames)
            {
                var (_, first, _, second) = PropertyChart.Suggested(fluid, type, session.Scope.Store.UnitSystem);
                Assert.True(first.Length >= 3 && second.Length >= 3, $"{fluid} {type}");
                Assert.All(first.Concat(second), v => Assert.True(double.IsFinite(v)));
                Assert.NotEmpty(session.NewPropertyPlot(fluid, type, first, second).Data.Series);
            }
    }

    [Fact]
    public void AnOverlayOnAPropertyPlot_StartsWithTheVariablesOfItsAxes()
    {
        var session = Solved("duplicate i=1,3\n P[i]=100*i\n s[i]=1+i/10\n T[i]=20*i\nend\n");
        var arrays = session.PlottableTables().First(t => t.Word == "ARR").Table;
        var chart = session.NewPropertyPlot("R134a", "TS", new double[] { 200 }, Array.Empty<double>());
        var (x, y) = ModelSession.ColumnsFor(arrays, chart);
        Assert.StartsWith("s[", arrays.Columns[x].Name);
        Assert.StartsWith("T[", arrays.Columns[y].Name);
        var own = session.NewPlot(new PlotRequest(new[] { new CurveRequest("ARR", arrays.Columns[0].Name, arrays.Columns[1].Name) }));
        Assert.Equal((0, 2), ModelSession.ColumnsFor(arrays, own));
    }

    [Theory]
    [InlineData("h=enthalpy(R134a,T=20,x=1)", "R134a")]
    [InlineData("\"about Water\" {Ammonia} h=enthalpy(Air,T=20)", "Air")]
    [InlineData("F$='Steam'\nQ=enthalpy(Air,T=20)", "Steam")]
    [InlineData("N2=3", null)]
    public void ThePropertyPlot_StartsWithTheFluidOfTheModel(string equations, string? fluid) => Assert.Equal(fluid, PropertyChart.FluidOf(equations), ignoreCase: true);
}

public class MenuTests
{
    /// <summary>Alt and a letter must open the menu: an item inside with the letter of its menu would run instead.</summary>
    [Fact]
    public void EveryMenuOfTheWindowHasItsOwnLetters()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "LibreSolvE.sln"))) folder = folder.Parent;
        Assert.True(folder != null, "The sources are not here.");
        var window = System.Xml.Linq.XDocument.Load(Path.Combine(folder!.FullName, "LibreSolvE.GUI", "Views", "MainWindow.axaml"));
        var bar = window.Descendants().First(e => e.Name.LocalName == "Menu");
        static string Header(System.Xml.Linq.XElement item) => (string?)item.Attribute("Header") ?? "";
        static char? Letter(string header) => header.IndexOf('_') is >= 0 and var at && at + 1 < header.Length ? char.ToLowerInvariant(header[at + 1]) : null;
        void Check(IEnumerable<System.Xml.Linq.XElement> items, string where, char? menu)
        {
            var list = items.Where(i => i.Name.LocalName == "MenuItem").ToList();
            var twice = list.Where(i => Letter(Header(i)) != null).GroupBy(i => Letter(Header(i))).Where(g => g.Count() > 1 || g.Key == menu).SelectMany(g => g.Select(Header));
            Assert.True(!twice.Any(), $"{where}: {string.Join(", ", twice)}");
            foreach (var item in list) if (item.Elements().Any()) Check(item.Elements(), Header(item), menu == null ? Letter(Header(item)) : null);
        }
        Check(bar.Elements(), "The menu bar", null);
    }
}
