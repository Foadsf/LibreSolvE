using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>What a model does besides its equations: $Export, $Import, $SaveTable, $CopyToLookup, $RunMacroAfter, and macro files.</summary>
public sealed class SessionAndMacroTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-session-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ModelSession Session(string equations) => new(new EesDocument { EquationsText = equations }, Path.Combine(_folder, "model.lse"));
    private string Read(string file) => File.ReadAllText(Path.Combine(_folder, file)).Replace("\r", "");
    private void Write(string file, string text) => File.WriteAllText(Path.Combine(_folder, file), text);

    private ModelSession Solved(string equations)
    {
        var session = Session(equations);
        var result = session.Solve();
        Assert.True(result.Succeeded, result.FailureMessage);
        return session;
    }

    private static MacroRunner Play(ModelSession session, string macro, params string[] arguments)
    {
        session.MayChangeFiles = true;
        var runner = new MacroRunner(session, arguments);
        Assert.True(runner.Run(macro), runner.Error + "\n" + string.Join("\n", runner.Log));
        return runner;
    }

    // ----- Directives -----

    [Fact]
    public void Export_WritesTheFormatsOfEes()
    {
        var session = Solved("""
            A=5 [m]
            B=A^2
            S$='two words'
            $Export 'plain.csv' A,B:F2,S$
            $Export 'table.txt' A B
            $Export /H/Q 'bare.txt' A S$
            $Export /H/D/V/U 'named.txt' A
            $ExportText 'lines.txt' S$
            """);
        Assert.Equal("5.00000000E+00,25.00,'two words'\n", Read("plain.csv"));
        Assert.Equal("1\t-2\nE8 A [m]\nE8 B [m^2]\n5.00000000E+00\t2.50000000E+01\n", Read("table.txt"));
        Assert.Equal("5.00000000E+00\ttwo words\n", Read("bare.txt"));
        Assert.Equal("A\t5\t[m]\n", Read("named.txt"));
        Assert.Equal("two words\n", Read("lines.txt"));
        Assert.Equal(5, session.Messages.Count(m => m.StartsWith("Wrote ")));
    }

    [Fact]
    public void Export_AppendsARowToALookupFile()
    {
        for (int i = 0; i < 2; i++) Solved("A=5\n$Export /A 'grow.txt' A");
        Assert.StartsWith("2\t-1\n", Read("grow.txt"));
        Assert.Equal(2, LookupTableStore.LoadFile(Path.Combine(_folder, "grow.txt")).Rows.Count);
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData(".bashrc")]
    [InlineData("model.lse")]
    public void Export_RefusesFilesThatAreNotData(string file)
    {
        var session = Solved($"A=5\n$Export '{file}' A");
        Assert.False(File.Exists(Path.Combine(_folder, file)));
        Assert.Contains(session.Messages, m => m.Contains("was not written"));
    }

    [Fact]
    public void Engine_WritesNoFiles()
    {
        var result = LseEngine.Run("A=5\n$Export 'plain.csv' A\n$RunMacroAfter\nExport 'b.csv' A\n$EndMacro", new LseRunOptions { BaseDirectory = _folder });
        Assert.True(result.Succeeded, result.FailureMessage);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Import_ReadsNumbersAndTextsFromAFile()
    {
        Write("in.csv", "3, 4, 'R134a'\n5");
        var store = Solved("$Import 'in.csv' x[1..2], F$, z\ny=x[1]+x[2]+z").Solution!.Store!;
        Assert.Equal(12, store.GetVariable("y"));
        Assert.Equal("R134a", store.GetStringVariable("F$"));
    }

    [Fact]
    public void Import_ExplainsAMissingFile()
    {
        var result = Session("$Import 'nowhere.csv' x\ny=x").Solve();
        Assert.False(result.Succeeded);
        Assert.Contains("nowhere.csv", result.FailureMessage);
    }

    [Fact]
    public void StopCriteria_LimitTheTime()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(Session("$StopCriteria Time=0.3\ndydt=-y\ny=1+Integral(dydt,t,0,1,1e-8)").Solve().Succeeded);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
        Assert.Contains("not a stop criterion", Session("$StopCriteria Patience=1\nx=1").Solve().FailureMessage);
    }

    [Fact]
    public void SaveTable_And_CopyToLookup()
    {
        Solved("""
            duplicate i=1,3
              x[i]=i
              y[i]=i^2
            end
            $SaveTable 'Arrays' 'arrays.csv' /N
            $CopyToLookup /T /R /C 'Squares' 'y' 1 y[1..3]
            $SaveTable 'Lookup:Squares' 'squares.txt' /E
            """);
        Assert.Equal("x[i],y[i]\n1,1\n2,4\n3,9\n", Read("arrays.csv"));
        var squares = LookupTableStore.LoadFile(Path.Combine(_folder, "squares.txt"));
        Assert.Equal(new[] { 1.0, 4, 9 }, squares.Rows.Select(r => r[0]));
    }

    [Fact]
    public void RunMacroAfter_WithAFile_KeepsTheEquationsBehindIt()
    {
        Write("after.emf", "Export 'after.csv' z:F0");
        var session = Solved("x=1\n$RunMacroAfter after.emf\ny=x+1\nz=y+1");
        Assert.Equal(3, session.Solution!.Store!.GetVariable("z"));
        Assert.Equal("3\n", Read("after.csv"));
    }

    [Fact]
    public void RunMacroAfter_MayNotDeleteFiles()
    {
        Write("keep.csv", "1");
        var session = Solved("x=1\n$RunMacroAfter\nDelete 'keep.csv'\n$EndMacro");
        Assert.True(File.Exists(Path.Combine(_folder, "keep.csv")));
        Assert.Contains(session.Messages, m => m.Contains("may not change or remove"));
    }

    // ----- Macros -----

    [Fact]
    public void Macro_RepeatsThroughTheClipboard()
    {
        var session = Session("$Import 'clipboard' a\ny=1+a\n$Export /C 'clipboard' y");
        var runner = Play(session, "a1=0\nExport /C 'clipboard' a1\nrepeat\nSolve\nuntil y>10");
        Assert.Equal(11, session.Solution!.Store!.GetVariable("y"));
        Assert.Equal(11, runner.Log.Count(l => l.Trim() == "solved"));
    }

    [Fact]
    public void Macro_IfGotoAndOnError()
    {
        var runner = Play(Session("y=x^2"), """
            x=1
            10: x=x+1
            if (x<5) and (x>0) then goto 10 else y$='end'   // a comment
            OnError Goto 20
            Import 'nothing.csv' q
            Log 'not reached'
            20: Log 'handled at '||String$(x)||' '||y$
            Stop
            Log 'not reached either'
            """);
        Assert.Contains("handled at 5 end", runner.Log);
        Assert.DoesNotContain(runner.Log, l => l.StartsWith("not reached"));
    }

    [Theory]
    [InlineData("Frobnicate 1", "Frobnicate")]
    [InlineData("x=1\nUntil x>0", "Until without Repeat")]
    [InlineData("Goto 7", "label 7")]
    [InlineData("x=nowhere+1", "nowhere")]
    [InlineData("Solve", "Underspecified")]
    [InlineData("Run 'calc.exe'", "not allowed")]
    [InlineData("MATLAB.Show", "is not a command")]
    public void Macro_SaysWhatIsWrong(string macro, string message)
    {
        var runner = new MacroRunner(Session("y=x^2"));
        Assert.False(runner.Run(macro));
        Assert.Contains(message, runner.Error);
    }

    [Fact]
    public void Macro_DoesNotOverrideAnEquation()
    {
        var runner = new MacroRunner(Session("x=3\ny=x^2"));
        Assert.False(runner.Run("x=4\nSolve"));
        Assert.Contains("set by the macro and by the equations", runner.Error);
    }

    [Fact]
    public void Macro_TakesArguments()
    {
        var session = Session("y=x^2");
        Play(session, "x=%%1\nSolve\nExport '%%2' y:F1", "3", "out.csv");
        Assert.Equal("9.0\n", Read("out.csv"));
        var missing = new MacroRunner(session);
        Assert.False(missing.Run("x=%%1"));
        Assert.Contains("%%1", missing.Error);
    }

    [Fact]
    public void Macro_BuildsSolvesAndSavesATable()
    {
        var session = Session("y=x^2+a");
        Play(session, """
            a=1
            NewTable 'Runs' x y Rows=5
            AlterValues 'Runs' x First=0 Last=4
            SolveTable 'Runs' Rows=1..4
            SaveTable 'Runs' 'runs.csv' /N
            Copy ParametricTable 'Runs' R2 C1:R3 C2
            NewLookup 'Mine' Rows=2 Cols=2
            Paste Lookup 'Mine' R1 C1
            z=Lookup('Mine',2,2)
            NewPlot Name='Curve' Table=PAR1 X=x Y=y Rows=1..4 Line=1
            ModifyAxis X Min=0 Max=5 Int=1
            OverlayPlot 'Curve' Table=PAR1 X=x Y=y Rows=1..4 Symbol=1 Color=Red
            SavePlot 'Curve' 'curve.svg'
            """);
        Assert.Equal("x,y\n0,1\n1,2\n2,5\n3,10\n4,\n", Read("runs.csv"));
        Assert.Equal(5, session.Scope.Number("z"));
        var plot = Assert.Single(session.Plots).Data;
        Assert.Equal(2, plot.Series.Count);
        Assert.Equal(5, plot.Settings.XAxis!.Max);
        Assert.Contains("<svg", Read("curve.svg"));
    }

    // EES's "$IF StringVariable2" example: the table supplies the text that the skipped branch also sets.
    [Fact]
    public void CurveFit1D_GivesTheCorrelationInPercentAsEesDoes()
    {
        var fit = LseEngine.Run("X[1..4]=[1,2,3,4]\nY[1..4]=[3,5,7,9]\nCALL CURVEFIT1D('LINEAR', X[1..4], Y[1..4] : a[0..1], rms, bias, R2)", new LseRunOptions());
        Assert.True(fit.Succeeded, fit.FailureMessage);
        Assert.Equal(100, fit.Store!.GetVariable("R2"), 1e-9);
    }

    [Fact]
    public void Table_TextChoosesTheBranchOfEachRun()
    {
        const string model = "$ifnot ParametricTable\nY=3\nA$='A'\n$endif\n$if A$='A'\nX=Y\n$else\n$if A$='B'\nX=Y^2\n$elseif\nX=Y^3\n$endif\n$endif";
        var plain = LseEngine.Run(model, new LseRunOptions());
        Assert.True(plain.Succeeded, plain.FailureMessage);
        Assert.Equal(3, plain.Store!.GetVariable("X"), 1e-9);
        var table = new EesParametricTable { Name = "T" };
        table.Columns.AddRange(new[] { "A$", "Y", "X" });
        foreach (string text in new[] { "A", "B", "C" })
        {
            table.Rows.Add(new[] { double.NaN, 3, double.NaN });
            table.Text.Add(new[] { text, null, null });
            table.IsInput.Add(new[] { true, true, false });
        }
        var result = ParametricTableSolver.Solve(EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes(model)), "model.ees", table);
        Assert.Equal(new[] { 3.0, 9.0, 27.0 }, result.Rows.Select(r => Math.Round(r["X"], 9)));
    }

    [Fact]
    public void Table_NamesTheEquationThatContradictsAnInput()
    {
        var session = Session("x=2\ny=x^2");
        var runner = new MacroRunner(session);
        Assert.True(runner.Run("NewTable 'T' x y Rows=2\nAlterValues 'T' x First=2 Last=3\nSolveTable 'T'"), runner.Error);
        Assert.Contains("Line 1 sets x to 2, but the table gives it the value 3", session.TableResult!.Failures[1]);
        Assert.False(session.TableResult.Failures.ContainsKey(0));
    }

    [Fact]
    public void Macro_FindsAMaximumAndAnUncertainty()
    {
        var session = Session("y=4*x-x^2");
        Play(session, "VarInfo x Lower=0 Upper=10\nMaximize y x /Method=Golden");
        Assert.Equal(4, session.Solution!.Store!.GetVariable("y"), 5);
        session = Session("y=3*x");
        var runner = Play(session, "x=2\nUncertainty y x=A0.1");
        Assert.Equal(0.3, Assert.Single(session.Uncertainties).TotalUncertainty, 6);
        Assert.Contains(runner.Log, l => l.Contains("±"));
    }

    [Fact]
    public void Macro_DrawsAPropertyPlotWithTheNameEesGivesIt()
    {
        var session = Session("$UnitSystem SI C kPa kJ mass\nx=1");
        Play(session, "Solve\nPropPlot R134a TS 2 200 1000 0 DoQLines\nAddPlotText 'T-s: R134a' 0.1 0.9 'note'\nPropPlot AirH2O PSY 2 10 20 1 0.86 P=101.3");
        Assert.Equal(new[] { "T-s: R134a", "AirH2O" }, session.Plots.Select(p => p.Name));
        // The saturation dome ends at the critical temperature of R134a, 101.06 °C.
        Assert.InRange(session.Plots[0].Data.Series[0].YValues.Where(double.IsFinite).Max(), 100.5, 101.1);
    }

    [Fact]
    public void Macro_ReadsAndWritesWorkbooksAndDocuments()
    {
        var session = Session("y=x^2");
        Play(session, """
            EXCEL.FileNew
            EXCEL.Cell('A1','height')
            EXCEL.Cell('B1',2.5)
            EXCEL.FileSaveAs('book.xlsx')
            EXCEL.Quit
            EXCEL.FileOpen('book.xlsx')
            EXCEL.Copy('B1:B1')
            Import 'clipboard' x
            Solve
            EXCEL.Cell('C1',y)
            EXCEL.FileSaveAs('book.xlsx')
            WORD.FileNew
            WORD.Insert('The square is '||String$(y))
            WORD.FileSaveAs('note.docx')
            """);
        var book = new Workbook(Path.Combine(_folder, "book.xlsx"));
        Assert.Equal("height", book[1, 1].Text);
        Assert.Equal(6.25, book[1, 3].Number);
        using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(_folder, "note.docx"));
        using var text = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        Assert.Contains("The square is 6.25", text.ReadToEnd());
    }

    [Fact]
    public void Macro_LooksForWindowsPathsNextToTheModel()
    {
        Write("DATA.csv", "7");
        var session = Session("y=x");
        Play(session, "Import 'C:\\EES32\\Userlib\\data.csv' x\nSolve\nSaveSolution '..\\Userlib\\Examples\\sol.txt'");
        Assert.Contains("y = 7", Read("sol.txt"));
    }

    [Fact]
    public void Session_KeepsWhatAMacroMadeWhenTheModelIsEdited()
    {
        var session = Session("y=x^2");
        Play(session, "x=2\nPropPlot Water TS 0 0");
        session.Refresh(new EesDocument { EquationsText = "y=x^3" }, new LseRunOptions(), session.ModelPath);
        Assert.Equal(8, session.Solve().Store!.GetVariable("y"));
        Assert.Single(session.Plots);
    }

    // ----- The macros that come with EES, on copies -----

    [CorpusTheory]
    [InlineData("testmacrocycle.emf", "testmacrocycle.EES")]
    [InlineData("EXCEL1.emf", "testexcelmacro.EES", "Excel_ws1.xlsx")]
    [InlineData("Case B.EMF", "macrocases.EES")]
    public void EesExampleMacrosPlay(string macro, string model, params string[] others)
    {
        string corpus = CorpusFactAttribute.Folder!;
        foreach (string file in others.Append(macro).Append(model)) File.Copy(Path.Combine(corpus, file), Path.Combine(_folder, file));
        var session = new ModelSession(Path.Combine(_folder, model)) { MayChangeFiles = true };
        var runner = new MacroRunner(session);
        Assert.True(runner.RunFile(Path.Combine(_folder, macro)), runner.Error);
    }

    [CorpusTheory]
    [InlineData("SteamCyclePlot.EES", "T-s: Steam")]
    [InlineData("RefrigCyclePlot.EES", "T-s: R134a")]
    public void EesExamplesDrawTheirCycle(string model, string plot)
    {
        string corpus = CorpusFactAttribute.Folder!;
        File.Copy(Path.Combine(corpus, model), Path.Combine(_folder, model));
        var session = new ModelSession(Path.Combine(_folder, model));
        Assert.True(session.Solve().Succeeded);
        Assert.Empty(session.Messages);
        Assert.Contains(session.Plots, p => p.Name == plot && p.Data.Series.Any(s => s.Name.Length > 0));
    }

    [Fact]
    public void Functions_know_the_run_of_the_table()
    {
        string model = "FUNCTION f(x)\nf := x + 10*TableRun#\nEND\ny = f(x)\n";
        var table = new EesParametricTable { Name = "T" };
        table.Columns.AddRange(new[] { "x", "y" });
        for (int r = 0; r < 3; r++) { table.Rows.Add(new[] { 1.0, double.NaN }); table.IsInput.Add(new[] { true, false }); table.Text.Add(new string?[2]); }
        var result = ParametricTableSolver.Solve(EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes(model)), "model.ees", table);
        Assert.Equal(new double[] { 11, 21, 31 }, result.Rows.Select(r => Math.Round(r["y"], 9)));
    }
}
