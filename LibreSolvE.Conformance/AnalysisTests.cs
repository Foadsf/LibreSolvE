using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Conformance;

/// <summary>Sweeps, Min/Max and uncertainty propagation, each against its closed-form answer.</summary>
public class AnalysisTests
{
    private static EesDocument WithTable(string equations, string input, params double[] values)
    {
        var doc = new EesDocument { EquationsText = equations };
        var table = new EesParametricTable { Name = "Table 1" };
        table.Columns.AddRange(new[] { input, "y" });
        foreach (double v in values)
        {
            table.Rows.Add(new[] { v, double.NaN });
            table.IsInput.Add(new[] { true, false });
            table.Text.Add(new string?[2]);
        }
        doc.ParametricTables.Add(table);
        return doc;
    }

    [Fact]
    public void Uncertainty_IsTheRootSumOfSquares_WithRelativeInputs()
    {
        var u = LseEngine.RunUncertaintyAnalysis("I = 2; R = 5\nP = I^2 * R\nV = I * R", new[] { "P", "V" }, InputUncertainty.ParseList("I = 0.1, R = 2%"));
        Assert.Equal(Math.Sqrt(Math.Pow(20 * 0.1, 2) + Math.Pow(4 * 0.1, 2)), u[0].TotalUncertainty, 1e-6);
        Assert.Equal(Math.Sqrt(Math.Pow(5 * 0.1, 2) + Math.Pow(2 * 0.1, 2)), u[1].TotalUncertainty, 1e-6);
        Assert.Equal(100, u[0].Contributions.Sum(c => c.PercentContribution), 1e-9);
    }

    [Fact]
    public void Uncertainty_OfVerySmallQuantities()
    {
        var u = LseEngine.RunUncertaintyAnalysis("d = 2e-9\nA = d^2", "A", new Dictionary<string, double> { ["d"] = 1e-11 });
        Assert.InRange(u.TotalUncertainty / (2 * 2e-9 * 1e-11), 0.9999, 1.0001);
    }

    [Fact]
    public void Uncertainty_ReportsAnInputItCannotVary_InsteadOfCallingItHarmless()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LseEngine.RunUncertaintyAnalysis("a = 1\nx = arcsin(a)", "x", new Dictionary<string, double> { ["a"] = 0.01 }));
        Assert.Contains("a = 1.0001", failure.Message);
        Assert.Throws<FormatException>(() => InputUncertainty.ParseList("a"));
    }

    [Fact]
    public void Analyses_UseTheUnitSystemAndTablesOfTheModel()
    {
        var tables = new LookupTableStore();
        var line = new LookupTable("L", new[] { "x", "f" });
        line.Rows.Add(new double[] { 0, 0 });
        line.Rows.Add(new double[] { 100, 200 });
        tables.AddTable(line);
        var options = new LseRunOptions { InitialUnitSystem = new UnitSystemConfig { TrigInDegrees = true }, LookupTables = tables };
        const string model = "a = 30\ny = sin(a)\nf = Interpolate1('L', 'x', 'f', x=a)";
        Assert.Equal(1, LseEngine.RunOptimization1D(model, "y", "a", 10, 170, true, options).OptimalObjective, 1e-9);
        var u = LseEngine.RunUncertaintyAnalysis(model, new[] { "y", "f" }, new[] { new InputUncertainty("a", 1) }, options);
        Assert.Equal(Math.Cos(Math.PI / 6) * Math.PI / 180, u[0].TotalUncertainty, 1e-6);
        Assert.Equal(2, u[1].TotalUncertainty, 1e-6);
        Assert.Equal(new[] { 0, 0.5, 1 }, LseEngine.RunParametricSweep(model, new ParametricSweepSpec("a", 0, 90, 4), options).Rows.Where((_, i) => i != 2).Select(r => Math.Round(r["y"], 12)));
    }

    [Fact]
    public void UnknownVariables_AreErrors()
    {
        Assert.Throws<InvalidOperationException>(() => LseEngine.RunParametricSweep("x = 1", new ParametricSweepSpec("z", 0, 1, 2)));
        Assert.Throws<InvalidOperationException>(() => LseEngine.RunOptimization1D("x = 1\ny = x^2", "zz", "x", 0, 1, true));
        Assert.Throws<InvalidOperationException>(() => LseEngine.RunUncertaintyAnalysis("x = 1", "y", new Dictionary<string, double> { ["x"] = 1 }));
    }

    [Fact]
    public void MinMaxTable_OptimizesEveryRun()
    {
        var doc = WithTable("y = (x - c)^2 + 2*c\n", "c", 1, 2, 5);
        var best = LseEngine.RunMinMaxTable(doc, "model.lse", doc.ParametricTables[0], new OptimizationSpec("y", new[] { ("x", -10.0, 10.0) }, false));
        Assert.Equal(3, best.ConvergedRuns);
        for (int r = 0; r < 3; r++)
        {
            Assert.Equal(best.Rows[r]["c"], best.Rows[r]["x"], 1e-3);
            Assert.Equal(2 * best.Rows[r]["c"], best.Rows[r]["y"], 1e-5);
        }
        Assert.Throws<InvalidOperationException>(() => LseEngine.RunMinMaxTable(doc, "model.lse", doc.ParametricTables[0], new OptimizationSpec("y", new[] { ("c", 0.0, 1.0) }, false)));
    }

    [Fact]
    public void UncertaintyTable_PropagatesInEveryRun()
    {
        var doc = WithTable("y = x^2", "x", 1, 3, 4);
        var u = LseEngine.RunUncertaintyTable(doc, "model.lse", doc.ParametricTables[0], new[] { "y" }, InputUncertainty.ParseList("x=1%"));
        Assert.Equal(3, u.ConvergedRuns);
        foreach (var row in u.Rows) Assert.Equal(0.02 * row["x"] * row["x"], row["U_y"], 1e-7);
    }
}
