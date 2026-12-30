using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Nothing that the user made gets lost: lines of files, tables after an error, reports after Save As; and what the checks of a model may not say.</summary>
public sealed class KeptWorkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-kept").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private string Put(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_version_is_that_of_the_repository() => Assert.NotEqual("1.0.0", LseEngine.Version);

    // ----- files of the user -----

    [Fact]
    public void Constants_that_change_leave_the_other_lines_alone()
    {
        var before = VariableStore.UserConstants;
        try
        {
            string file = Put("Constants.txt", "//Name\tmy remark\nk_a#\tone\t1\tm\t1\tm\nnot a constant at all\n//λ of steel\nk_b#\ttwo\t2\tm\t2\tm\n");
            UserConstants.Add(new ConstantInfo("K_A#", "new", 5, "m", 5, "m"), file);
            UserConstants.Add(new ConstantInfo("k_c#", "three", 3, "m", 3, "m"), file);
            UserConstants.Remove("k_b#", file);
            string[] lines = File.ReadAllLines(file);
            Assert.Equal(new[] { "//Name\tmy remark", "K_A#\tnew\t5\tm\t5\tm", "not a constant at all", "//λ of steel", "k_c#\tthree\t3\tm\t3\tm" }, lines);
            Assert.Equal(new[] { "K_A#", "k_c#" }, UserConstants.Read(file).Select(c => c.Name));
        }
        finally { VariableStore.UserConstants = before; }
    }

    [Fact]
    public void Constants_that_cannot_be_read_are_not_replaced()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // there is no such right to take away
        var before = VariableStore.UserConstants;
        string file = Put("Constants.txt", "k_a#\tone\t1\tm\t1\tm\n");
        try
        {
            File.SetUnixFileMode(file, UnixFileMode.None);
            Assert.Throws<UnauthorizedAccessException>(() => UserConstants.Add(new ConstantInfo("k_c#", "", 3, "m", 3, "m"), file));
            File.SetUnixFileMode(file, UnixFileMode.UserRead);
            Assert.StartsWith("k_a#", File.ReadAllText(file));
        }
        finally { VariableStore.UserConstants = before; }
    }

    private static EesVariableInfo Variable(string name, double guess, double? lower = null, double? upper = null) { var v = new EesVariableInfo { Name = name, LowerBound = lower, UpperBound = upper }; v.SetGuess(guess); return v; }

    [Fact]
    public void A_variable_file_forgets_limits_that_are_gone_and_replaces_no_file_of_EES()
    {
        string old = VariableFile.Text(new[] { Variable("x", 5, 0, 10) });
        Assert.DoesNotContain("x", VariableFile.Text(new[] { new EesVariableInfo { Name = "x" } }, old));
        Assert.Throws<IOException>(() => VariableFile.Text(new[] { Variable("x", 5) }, "A1.03\t0\t0\t"));
        Assert.DoesNotContain('\n', VariableFile.Text(new[] { new EesVariableInfo { Name = "x", KeyOrder = 1, KeyComment = "one\ntwo" } }).TrimEnd());
    }

    [Fact]
    public void A_variable_file_that_is_refused_changes_nothing()
    {
        var variables = new[] { Variable("a", 1), Variable("b", 5, 0, 10) };
        Assert.Throws<FormatException>(() => VariableFile.Read("$VarInfo a Guess=7 Units='m'\n$VarInfo b Guess=900\n", variables));
        Assert.Equal((1, "", 5), (variables[0].GuessValue, variables[0].Units, variables[1].GuessValue));
        // Limits alone say nothing about the guess, which EES itself saves outside of them.
        Assert.Equal(1, VariableFile.Read("$VarInfo a Lower=2 Upper=3\n", variables));
        Assert.Equal((1, 2, 3), (variables[0].GuessValue, variables[0].LowerBound, variables[0].UpperBound));
    }

    [Fact]
    public void Paste_special_that_is_refused_leaves_the_table_as_it_was()
    {
        static LookupTable Table() { var t = new LookupTable("t", new[] { "a", "b", "T" }); t.Rows.Add(new double[] { 1, 2, 3 }); return t; }
        var table = Table();
        Assert.Throws<FormatException>(() => new LookupGrid(table).PasteSpecial(0, 0, "x\tT\n8\t9", PastedHeadings.Names, inNewRows: true));
        Assert.Equal(new[] { "a", "b", "T" }, table.Columns);
        Assert.Equal(new double[] { 1, 2, 3 }, table.Rows.Single());
        // Names that change places, and a table that grows.
        new LookupGrid(table).PasteSpecial(0, 0, "b\ta\tT\tz\n8\t9\t10\t11", PastedHeadings.Names, inNewRows: true);
        Assert.Equal(new[] { "b", "a", "T", "z" }, table.Columns);
        Assert.Equal(new double[] { 8, 9, 10, 11 }, table.Rows[0]);
        Assert.Equal(new double[] { 1, 2, 3 }, table.Rows[1][..3]);
    }

    [Fact]
    public void A_folder_for_other_people_keeps_files_of_the_same_name_apart()
    {
        string[] models = { "a", "b" };
        foreach (string m in models) { Put($"{m}/λ_{m}.lse", "$Include 'part.txt'\ny = x + 1\n"); Put($"{m}/part.txt", $"x = {(m == "a" ? 2 : 7)}\n"); }
        string target = Path.Combine(_folder, "out");
        Distribution.Make(target, "Wärme λ", models.Select(m => Path.Combine(_folder, m, $"λ_{m}.lse")).ToList(), null);
        var book = Textbook.Read(Path.Combine(target, "models", "models.txb"));
        Assert.Equal("Wärme λ", book.Title);
        var entries = book.Entries.Single().Entries;
        Assert.Equal(new[] { "λ_a", "λ_b" }, entries.Select(e => e.Name));
        Assert.Equal(new double[] { 3, 8 }, entries.Select(e => new ModelSession(e.File!).Solve().Store!.GetVariable("y")));
    }

    [Fact]
    public void The_report_goes_along_to_another_file_name()
    {
        var session = new ModelSession(new EesDocument { EquationsText = "x=1" }, Path.Combine(_folder, "one.lse")) { ReportText = "mine" };
        string two = Path.Combine(_folder, "sub", "two.lse");
        session.Refresh(new EesDocument { EquationsText = "x=2" }, new LseRunOptions(), two);
        Assert.Equal((two, Path.GetDirectoryName(two), "mine"), (session.ModelPath, session.Folder, session.ReportText));
    }

    [Fact]
    public void A_macro_tells_what_it_changed_and_what_it_saved()
    {
        var session = new ModelSession(new EesDocument { EquationsText = "x=1" }, Path.Combine(_folder, "one.lse")) { MayChangeFiles = true };
        string before = session.Contents();
        Assert.True(new MacroRunner(session).Run("Solve"));
        Assert.Equal((null, before), (session.Kept, session.Contents()));
        Assert.True(new MacroRunner(session).Run("NewLookup 'T' Rows=3 Cols=2"));
        Assert.NotEqual(before, session.Contents());
        session.Save("one.ees");
        Assert.Equal(("x=1", session.Contents()), (session.Kept!.Value.Text, session.Kept.Value.Contents));
    }

    [Fact]
    public void An_entry_in_Variable_Info_can_be_taken_back()
    {
        var v = Variable("x", 5, 0, 10);
        (v.Display, v.KeyComment) = ("F2", "note");
        var undo = v.Remember();
        v.SetEntries("7", "1", "y");
        (v.Display, v.Units, v.KeyOrder, v.KeyComment) = ("E3", "m", 2, "");
        undo();
        Assert.Equal((5, 0, 10, null, "F2", "", 0, "note"), (v.GuessValue, v.LowerBound, v.UpperBound, v.UpperFrom, v.Display, v.Units, v.KeyOrder, v.KeyComment));
    }

    [Fact]
    public void A_new_column_does_not_have_the_format_of_a_deleted_one()
    {
        var table = new LookupTable("t", new[] { "a", "b" });
        var grid = new LookupGrid(table);
        grid.SetFormat(1, "F2");
        grid.DeleteColumn(1);
        grid.InsertColumn(1, "b");
        Assert.Equal("", grid.FormatOf(1));
    }

    [Fact]
    public void A_picture_reserves_a_place_for_its_pen_and_its_brush()
    {
        byte[] file = MetafileWriter.Write(new int[2, 2]);
        int header = BitConverter.ToUInt32(file, 0) == 0x9AC6CDD7 ? 22 : 0;
        if (BitConverter.ToUInt32(file, 40) == 0x464D4520) Assert.True(BitConverter.ToUInt16(file, 56) >= 3);
        else Assert.True(BitConverter.ToUInt16(file, header + 10) >= 1);
    }

    // ----- $OpenLookup and the other directives of the Help Index -----

    [Fact]
    public void OpenLookup_reads_a_table_once_under_the_name_that_is_given()
    {
        string file = Put("data.csv", "a,b\n1,2\n3,4\n");
        var tables = new LookupTableStore();
        var options = new LseRunOptions { BaseDirectory = _folder, LookupTables = tables };
        const string model = "$OpenLookup 'data.csv' N$ /Rename='Lookup 2'\ny = Lookup('Lookup 2', 2, 'b')\nz = Lookup(N$, 1, 'a')\n";
        var run = LseEngine.Run(model, options);
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.Equal((4, 1, "Lookup 2"), (run.Store!.GetVariable("y"), run.Store.GetVariable("z"), run.Store.GetStringVariable("N$")));
        // What was changed in the table stays, until the file is another one.
        tables.SetCell("Lookup 2", 2, "b", 40);
        Assert.Equal(40, LseEngine.Run(model, options).Store!.GetVariable("y"));
        File.WriteAllText(file, "a,b\n1,2\n3,5\n");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(5, LseEngine.Run(model, options).Store!.GetVariable("y"));
        Assert.Contains("nothing.csv", LseEngine.Run("$OpenLookup 'nothing.csv'\nx=1\n", options).FailureMessage);
        Assert.Contains("question mark", LseEngine.Run("$OpenLookup ??.csv\nx=1\n", options).FailureMessage);
    }

    [Fact]
    public void The_lines_of_the_help_index_work()
    {
        string Usage(string name) => HelpTopics.All().First(t => t.Group == "Directives" && t.Usage.TrimStart('{').StartsWith(name)).Usage;
        var table = new LookupTable("Lookup 1", new[] { "x" });
        var tables = new LookupTableStore();
        tables.AddTable(table);
        var run = LseEngine.Run(Usage("$CopyToLookup") + "\nduplicate i=1,10\nX[i]=i^2\nend\n", new LseRunOptions { LookupTables = tables });
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.Equal((10, 100), (table.Rows.Count, table.Rows[9][0]));

        run = LseEngine.Run("y = 2*T\nT = 300\n" + Usage("$PARAMETRIC") + "\n");
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.Equal(20, run.ParametricTables.Single().Rows.Count);

        Assert.Contains("Warnings", DisplayDirectives.Of(LseEngine.Run(Usage("$HideWindow") + "\nx=1\n")).Hidden);
        foreach (var topic in HelpTopics.All().Where(t => t.Group == "Directives" && t.Name.StartsWith('$') && !t.Name.StartsWith("$PDE") && t.Usage.StartsWith('$')))
            Assert.Contains(topic.Name[1..], EesPreprocessor.Directives, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_terminal_app_is_not_told_about_windows_it_does_not_have()
    {
        var topics = HelpTopics.All(inTerminal: true).Where(t => t.Group == "How to").ToList();
        Assert.DoesNotContain(topics, t => t.Text.Contains("Cascade") || t.Text.Contains("Ctrl+M") || t.Text.Contains("Distributable"));
        Assert.Contains(topics, t => t.Name == "Macros");
    }

    // ----- what a check says about a model -----

    [Fact]
    public void A_function_that_refuses_other_values_is_no_error_in_a_solution()
    {
        var run = LseEngine.Run("FUNCTION f(x)\nIF (x<>2) AND (abs(x-2)<0.1) THEN CALL ERROR('no')\nf := x\nEND\na + b = 4\na*b = 4\nc = f(2)\n");
        Assert.True(run.Succeeded, run.FailureMessage);
    }

    [Theory]
    [InlineData("$Constant Po#=90 [kPa]\nx=Po#", 90)]
    [InlineData("$Constant k_x#=1.2 [W/m-K] // of steel", 1.2)]
    [InlineData("$Constant k_x#=1.2 [W/m-K] measured by hand", 1.2)]
    [InlineData("$Constant k_x#=1.2 [W/m-K];", 1.2)]
    public void A_constant_line_counts_as_it_is_written(string line, double expected)
    {
        var run = LseEngine.Run("$UnitSystem SI bar\n" + line + (line.Contains("k_x#") ? "\nx=k_x#\n" : "\n"));
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.Equal(expected, run.Store!.GetVariable("x"), 12);
    }

    [Theory]
    [InlineData("PROCEDURE p(a : b, c)\nb := a\nc := 2*a\nEND\nCALL p(3 : x, y)\n")]
    [InlineData("y = Integral(t, t, 0, 2)\n")]
    public void Calls_and_integrals_do_not_look_like_open_equations(string model)
    {
        var check = ModelCheck.Of(LseEngine.Run(model));
        Assert.NotNull(check);
        Assert.Empty(check.Open);
        Assert.Empty(check.Surplus);
    }

    [Fact]
    public void An_equation_with_a_bare_factor_does_not_give_a_variable_its_units()
    {
        var run = LseEngine.Run("$UnitSystem SI kJ kPa\nm = 2 [kg]\nz = 10 [m]\ng = 9.81 [m/s^2]\nE = m*g*z/1000\nq = 3 [kJ]\nw = q + E\n");
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.DoesNotContain(run.UnitReport?.Issues ?? new(), i => i.Equation.StartsWith('w'));
        Assert.NotEqual("J", run.Store!.GetUnit("E"));
    }
}
