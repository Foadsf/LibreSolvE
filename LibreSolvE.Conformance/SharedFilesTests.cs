using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Files that go from one model to another: .VAR, .UNC, .TXB, .EPT, macros that were recorded, and folders for other people.</summary>
public sealed class SharedFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-shared").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private string Put(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static EesVariableInfo Variable(string name, double? guess = null, double? lower = null, double? upper = null, string units = "", string display = "")
    {
        var v = new EesVariableInfo { Name = name, Units = units, LowerBound = lower, UpperBound = upper, Display = display };
        if (guess is { } g) v.SetGuess(g);
        return v;
    }

    [Fact]
    public void Variable_information_goes_to_another_model_and_keeps_what_else_the_file_says()
    {
        string first = VariableFile.Text(new[] { Variable("T[1]", 300, 250, 400, "K", "F2"), Variable("a", 5) });
        string both = VariableFile.Text(new[] { Variable("a", 7, units: "m"), Variable("plain") }, first);
        Assert.Contains("$VarInfo T[1] Guess=300 Lower=250 Upper=400 Units='K' Display=F2", both);
        Assert.Contains("$VarInfo a Guess=7 Units='m'", both);
        Assert.DoesNotContain("Guess=5", both);
        Assert.DoesNotContain("plain", both);

        var taken = new[] { Variable("t[1]"), Variable("other", 3) };
        Assert.Equal(1, VariableFile.Read(both, taken));
        Assert.Equal((300, 250, 400, "K", "F2"), (taken[0].GuessValue, taken[0].LowerBound, taken[0].UpperBound, taken[0].Units, taken[0].Display));
        Assert.Equal(3, taken[1].GuessValue);
        Assert.Throws<InvalidDataException>(() => VariableFile.Read("A1.03\t0\t0\t", taken));
        Assert.Contains("t[1]", Assert.Throws<FormatException>(() => VariableFile.Read("$VarInfo T[1] Guess=900", taken)).Message);
    }

    [Fact]
    public void A_display_format_survives_an_ees_file_and_shows_in_the_solution()
    {
        var document = new EesDocument { EquationsText = "x = 2/3\ny = 1000*x\nz = x\n" };
        document.Variables.AddRange(new[] { Variable("x", display: "F2"), Variable("y", display: "e1"), Variable("z") });
        string path = Path.Combine(_folder, "m.ees");
        EesBinaryCodec.WriteFile(document, path);
        var read = EesBinaryCodec.ReadFile(path);
        Assert.Equal(new[] { "F2", "E1", "" }, read.Variables.Select(v => v.Display));
        var look = VariableLook.In(LseEngine.Run(read.EquationsText), read);
        Assert.Equal(("0.67", "6.7E+02", null), (look("x").Value, look("y").Value, look("z").Value));
        foreach (string wrong in new[] { "Q2", "F99", "F-1", "2" }) Assert.Throws<FormatException>(() => Variable("x", display: wrong));
    }

    [Fact]
    public void Uncertainty_information_is_read_as_it_was_written()
    {
        Assert.Equal(("y, z", "T=0.5, P=2%"), UncertaintyFile.Read(UncertaintyFile.Text(" y, z ", "T=0.5, P=2%")));
        Assert.Throws<InvalidDataException>(() => UncertaintyFile.Read("something else"));
    }

    [Fact]
    public void A_textbook_index_becomes_a_menu()
    {
        Put("Book/One.EES", "x=1");
        Put("Book/help.txt", "Read this");
        string index = Put("Book/book.txb", "Heat Transfer\r\n1\r\nA book\r\n\r\nby someone\r\nReserved\r\n>Chapter 1\r\nFirst problem | one.ees | help.txt | NO.bmp\r\n\r\n>-\r\n>Chapter 2\r\n>>Fins\r\nA fin|fin.ees|NO.HLP|NO.bmp\r\n>>Walls\r\nA wall|..\\Book\\wall.ees|no.hlp|NO.bmp\r\n");
        var book = Textbook.Read(index);
        Assert.Equal(("Heat Transfer", "A book\nby someone"), (book.Title, book.About));
        Assert.Equal(new[] { "Chapter 1", "-", "Chapter 2" }, book.Entries.Select(e => e.Name));
        var first = book.Entries[0].Entries.Single();
        Assert.Equal("First problem", first.Name);
        Assert.True(File.Exists(first.File), first.File);
        Assert.Equal("help.txt", Path.GetFileName(first.Help));
        Assert.Equal(new[] { "Fins", "Walls" }, book.Entries[2].Entries.Select(e => e.Name));
        Assert.Null(book.Entries[2].Entries[0].Entries.Single().Help);
        Assert.Equal("wall.ees", Path.GetFileName(book.Entries[2].Entries[1].Entries.Single().File));
        Assert.Throws<InvalidDataException>(() => Textbook.Read(Put("x.txb", "a\nb\nc")));
    }

    [Fact]
    public void A_template_gives_one_plot_the_look_of_another()
    {
        static SessionPlot Plot() => new("p", () => new PlotData { Series = { new PlotSeries { Name = "y", XName = "x", XValues = { 1, 10, 100 }, YValues = { 1, 2, 3 } } } });
        var from = Plot();
        from.SetAxis(PlotAxisName.X, from.AxisOf(PlotAxisName.X)! with { IsLog = true, Min = 1, Max = 100, Step = 0, Grid = true, Decimals = 2, Format = PlotNumberFormat.Fixed }, null, 17);
        from.ModifyCurve(0, from.LookOf(0) with { Line = 4, Symbol = 3, SymbolSize = 11, Color = SessionPlot.ColorCode("Red"), Smooth = true });
        from.Resize(640, 300);
        string text = PlotTemplate.Text(from);

        var to = Plot();
        PlotTemplate.Apply(text, to);
        Assert.Equal(from.LookOf(0), to.LookOf(0));
        Assert.Equal((640, 300), to.Size);
        Assert.Equal(17, to.Data.Settings.NumberSize);
        var x = to.AxisOf(PlotAxisName.X)!;
        Assert.Equal((true, true, 2, PlotNumberFormat.Fixed), (x.IsLog, x.Grid, x.Decimals, x.Format));

        // -99 leaves a property alone, and a wrong line leaves the whole plot alone.
        var other = Plot();
        var was = other.LookOf(0);
        PlotTemplate.Apply("LibreSolvE plot template\nCurve1.Color = -99\nCurve1.Line = 4\nCurve7.Line = 2", other);
        Assert.Equal(was with { Line = 4 }, other.LookOf(0));
        Assert.Contains("Curve1.Symbol", Assert.Throws<FormatException>(() => PlotTemplate.Apply("LibreSolvE plot template\nCurve1.Line = 1\nCurve1.Symbol = 90", other)).Message);
        Assert.Equal(4, other.LookOf(0).Line);
        Assert.Throws<InvalidDataException>(() => PlotTemplate.Apply("0.5 \"something", other));
    }

    [Fact]
    public void A_library_file_can_be_switched_off()
    {
        // A name that no other test uses: the list of skipped files belongs to the whole program.
        string library = Put("Userlib/own.lib", "FUNCTION switchedoff_f(x)\nswitchedoff_f := 2*x\nEND\n");
        const string model = "y = switchedoff_f(3)";
        var options = new LseRunOptions { BaseDirectory = _folder };
        Assert.Equal(6, LseEngine.Run(model, options).Store!.GetVariable("y"));
        var listed = Assert.Single(UserlibLoader.AllFiles(_folder), f => f.Path == library);
        Assert.Equal(("SWITCHEDOFF_F", true), (listed.Defines.ToUpperInvariant(), listed.Used));
        try
        {
            UserlibLoader.SkippedFiles = new[] { library };
            Assert.False(LseEngine.Run(model, options).Succeeded);
            Assert.False(UserlibLoader.AllFiles(_folder).Single(f => f.Path == library).Used);
        }
        finally { UserlibLoader.SkippedFiles = Array.Empty<string>(); }
    }

    [Fact]
    public void The_sensitivity_shows_how_flat_an_optimum_is()
    {
        var spec = new OptimizationSpec("f", new[] { ("a", -10.0, 10.0), ("b", 0.0, 4.0) }, false, SensitivityPercent: 10);
        var best = LseEngine.RunOptimization("f = 1 + (a-1)^2 + 100*(b-4)^2", spec);
        Assert.Equal(2, best.Sensitivity.Count);
        var a = best.Sensitivity[0];
        Assert.Equal(-1, a.Lower, 1e-3);
        Assert.Equal(5, a.AtLower!.Value, 1e-2);
        Assert.Equal(5, a.AtHigher!.Value, 1e-2);
        // The optimum of b is its limit: there is nothing above it.
        var b = best.Sensitivity[1];
        Assert.Equal(17, b.AtLower!.Value, 0.1);
        Assert.Equal(4, b.Higher, 1e-3);
        Assert.Contains("optimum", best.SensitivityText());
        Assert.Empty(LseEngine.RunOptimization("f = (a-1)^2", new OptimizationSpec("f", new[] { ("a", -10.0, 10.0) }, false)).Sensitivity);
    }

    [Fact]
    public void A_recorded_macro_does_the_same_again()
    {
        string model = Put("it's here.lse", "f = (a-x)^2 + 3\nx = 2\n");
        string macro = string.Join('\n', MacroText.Open(model.Replace("'", "")), MacroText.Optimize(new OptimizationSpec("f", new[] { ("a", -10.0, 10.0) }, false, OptimizationAlgorithm.GoldenSection)));
        File.Copy(model, model.Replace("'", ""));
        var session = new ModelSession(new EesDocument(), Path.Combine(_folder, "m.lse")) { MayChangeFiles = true };
        var runner = new MacroRunner(session);
        Assert.True(runner.Run(macro), runner.Error);
        Assert.Contains(runner.Log, l => l.StartsWith("  f = 3") && (l.Contains("a = 1.99999") || l.Contains("a = 2")));

        session = new ModelSession(new EesDocument { EquationsText = "y = 3*x\nx = 2\n" }, Path.Combine(_folder, "m.lse"));
        runner = new MacroRunner(session);
        Assert.True(runner.Run(MacroText.Uncertainty(new[] { "y" }, InputUncertainty.ParseList("x=10%"))), runner.Error);
        Assert.Contains(runner.Log, l => l.Contains("y = 6 ± 0.6"));
    }

    [Fact]
    public void A_folder_for_other_people_has_the_models_and_what_they_need()
    {
        string one = Put("one.lse", "$Include 'part.txt'\n$OpenLookup 'data/d.csv'\ny = x + 1\n");
        Put("part.txt", "x = 2\n");
        Put("data/d.csv", "a,b\n1,2\n");
        Put("private.txt", "not named by a model");
        string two = Put("sub/one.lse", "z = 1\n");
        string target = Path.Combine(_folder, "out"), program = Put("bin/lse-gui", "the program");
        string start = Distribution.Make(target, "My models", new[] { one, two }, program);
        Assert.True(File.Exists(start));
        Assert.True(File.Exists(Path.Combine(target, "program", "lse-gui")));
        string models = Path.Combine(target, "models");
        Assert.True(File.Exists(Path.Combine(models, "data", "d.csv")));
        Assert.False(File.Exists(Path.Combine(models, "private.txt")));
        var book = Textbook.Read(Path.Combine(models, "models.txb"));
        Assert.Equal("My models", book.Title);
        Assert.Equal(new[] { "one", "one 2" }, book.Entries.Single().Entries.Select(e => e.Name));
        Assert.All(book.Entries.Single().Entries, e => Assert.True(File.Exists(e.File), e.File));
        var run = LseEngine.Run(File.ReadAllText(Path.Combine(models, "one.lse")), new LseRunOptions { BaseDirectory = models });
        Assert.Equal(3, run.Store!.GetVariable("y"));
        Assert.Throws<IOException>(() => Distribution.Make(target, "Again", new[] { one }, null));
    }
}
