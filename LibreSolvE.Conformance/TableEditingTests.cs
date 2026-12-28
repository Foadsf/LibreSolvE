using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>What the table windows, the Array Editor, Purge Unused Variables and the Computational Flow window do.</summary>
public class TableEditingTests
{
    private static ParametricGrid Grid(EesDocument document, params string[] variables)
        => new(ParametricGrid.New(document, "Table 1", variables, 5), _ => "");

    [Fact]
    public void APasteThatIsRefusedChangesNothing()
    {
        var grid = Grid(new EesDocument { EquationsText = "y=x\n" }, "x", "y");
        grid.Paste(0, 0, "1\n2\n");
        Assert.Throws<FormatException>(() => grid.Paste(1, 0, "7\n8\n9\n10\n11\nnote\n"));
        Assert.Equal(5, grid.RowCount);
        Assert.Equal(new[] { 1, 2, double.NaN }, Column(grid, 0)[..3]);
        var array = ArrayGrid.Of("", "T", 2);
        Assert.Throws<FormatException>(() => array.Paste(0, 0, "1\n{2}\n3"));
        Assert.Equal((2, ""), (array.RowCount, array.Text(0, 0)));
    }

    [Theory]
    [InlineData("T[1, 2]", "T[1,2]")]
    [InlineData(" T [ 3 ] ", "T[3]")]
    public void AColumnForAnArrayElementHasItsNameWithoutSpaces(string typed, string name)
    {
        var document = new EesDocument { EquationsText = $"y={name}+1\n" };
        var grid = Grid(document, typed, "y");
        Assert.Equal(name, grid.Heading(0).Name);
        grid.Alter(0, 0, 4, 1, SeriesKind.Increment, 1);
        Assert.Equal(5, new ModelSession(document, Path.Combine(Path.GetTempPath(), "model.lse")).SolveTable(grid.Table).ConvergedRuns);
        Assert.Equal(new double[] { 2, 3, 4, 5, 6 }, Column(grid, 1));
        Assert.Equal(name, ParametricTableFile.Read(ParametricTableFile.Write(grid.Table, document), "again", new EesDocument()).Columns[0]);
        Assert.Throws<FormatException>(() => grid.InsertColumn(0, "my var"));
    }

    [Fact]
    public void AnArrayIsSortedByItsNumbers()
    {
        var grid = ArrayGrid.Of("T[1]=100 {hot}\nT[2]=9 [C]\nT[3]=a+1\nT[4]=10\n", "T");
        grid.Sort(0, descending: false);
        Assert.Equal(new[] { "9 [C]", "10", "100", "a+1" }, Enumerable.Range(0, 4).Select(r => grid.Text(r, 0)));
        Assert.Contains("T[3]=100 {hot}\n", grid.WriteInto(""));
    }

    [Fact]
    public void CommentsBehindTheElementsStayWithThem()
    {
        string source = "T[1]=300 \"inlet temperature\"\nx=2 \"other\"\nT[2]=310 {outlet,\n measured}; y=3\nT[3]=5 // last\nz=1\n";
        string changed = ArrayGrid.Of(source, "T").WriteInto(source);
        Assert.Equal("{Array T}\nT[1]=300 \"inlet temperature\"\nT[2]=310 {outlet,\n measured}\nT[3]=5 // last\n{Array T end}\nx=2 \"other\"\n y=3\nz=1\n", changed);
        Assert.Equal(changed, ArrayGrid.Of(changed, "T").WriteInto(changed));
        Assert.True(LseEngine.Run(changed).Succeeded);

        var matrix = ArrayGrid.Of("A[1,1]=1 // one\nA[1,2]=2 {two}\n", "A");
        matrix.InsertColumn(1, "");
        Assert.Contains("A[1,1]=1 // one\nA[1,3]=2 {two}\n", matrix.WriteInto(""));
        matrix.DeleteColumn(0);
        Assert.Contains("{Array A}\nA[1,2]=2 {two}\n", matrix.WriteInto(""));
    }

    private static double[] Column(GridTable grid, int column) => Enumerable.Range(0, grid.RowCount).Select(r => grid[r, column].Number).ToArray();

    [Fact]
    public void ANewTableIsFilledSolvedAndSavedWithTheModel()
    {
        var document = new EesDocument { EquationsText = "y = x^2 + 1\n" };
        var grid = Grid(document, "x", "y");
        grid.Alter(0, 0, 4, 1, SeriesKind.LinearToLast, 9);
        Assert.Equal(new double[] { 1, 3, 5, 7, 9 }, Column(grid, 0));
        var session = new ModelSession(document, Path.Combine(Path.GetTempPath(), "model.lse"));
        Assert.Equal(5, session.SolveTable(grid.Table).ConvergedRuns);
        Assert.Equal(new double[] { 2, 10, 26, 50, 82 }, Column(grid, 1));
        Assert.True(grid.IsEntered(2, 0));
        Assert.False(grid.IsEntered(2, 1));

        var saved = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(document));
        var again = new ParametricGrid(Assert.Single(saved.ParametricTables), _ => "");
        Assert.Equal(Column(grid, 1), Column(again, 1));
        Assert.True(again.IsEntered(4, 0));
        Assert.False(again.IsEntered(4, 1));
    }

    [Theory]
    [InlineData(SeriesKind.Increment, 2, SeriesPattern.None, 0, new double[] { 1, 3, 5, 7, 9, 11 })]
    [InlineData(SeriesKind.Multiplier, 2, SeriesPattern.None, 0, new double[] { 1, 2, 4, 8, 16, 32 })]
    [InlineData(SeriesKind.LogarithmicToLast, 100000, SeriesPattern.None, 0, new double[] { 1, 10, 100, 1000, 10000, 100000 })]
    [InlineData(SeriesKind.Increment, 1, SeriesPattern.RepeatEvery, 3, new double[] { 1, 2, 3, 1, 2, 3 })]
    [InlineData(SeriesKind.Increment, 1, SeriesPattern.HoldFor, 2, new double[] { 1, 1, 2, 2, 3, 3 })]
    [InlineData(SeriesKind.LinearToLast, 3, SeriesPattern.HoldFor, 2, new double[] { 1, 1, 2, 2, 3, 3 })]
    [InlineData(SeriesKind.LinearToLast, 5, SeriesPattern.RepeatEvery, 3, new double[] { 1, 3, 5, 1, 3, 5 })]
    public void AlterValuesFillsSeriesAndPatternsAndMakesTheTableLonger(SeriesKind kind, double second, SeriesPattern pattern, int every, double[] expected)
    {
        var grid = Grid(new EesDocument(), "x");
        grid.Alter(0, 0, 5, 1, kind, second, pattern, every);
        Assert.Equal(6, grid.RowCount);
        for (int i = 0; i < 6; i++) Assert.Equal(expected[i], grid[i, 0].Number, 9);
    }

    [Fact]
    public void RowsAndColumnsAreInsertedDeletedAndSorted()
    {
        var grid = Grid(new EesDocument(), "a", "c");
        grid.Paste(0, 0, "3\t30\n1\t10\n2\t20\n");
        grid.InsertColumn(1, "b");
        Assert.Equal(new[] { "a", "b", "c" }, Enumerable.Range(0, 3).Select(c => grid.Heading(c).Name));
        grid.Sort(0, descending: false);
        Assert.Equal(new[] { "1", "2", "3", "", "" }, Enumerable.Range(0, 5).Select(r => grid.Text(r, 0)));
        Assert.Equal("30", grid.Text(2, 2));
        grid.DeleteRows(3, 2);
        grid.DeleteColumn(1);
        Assert.Equal("1\t10\r\n2\t20\r\n3\t30\r\n", grid.Copy(0, 0, 2, 1));
        grid.InsertRows(1, 1);
        Assert.Equal("", grid.Text(1, 0));
        Assert.Throws<FormatException>(() => grid.InsertColumn(0, "A"));
        Assert.Throws<FormatException>(() => grid.Enter(0, 0, "abc"));
        Assert.Throws<FormatException>(() => grid.Paste(0, 1, "1\t2"));
    }

    [Fact]
    public void ALookupColumnIsFilledByAnEquationOfOtherColumns()
    {
        var tables = new LookupTableStore();
        var grid = new LookupGrid(LookupGrid.New(tables, "T", 2, 3));
        grid.Paste(0, 1, "10\n20\n30\n40\n");
        var scope = new ModelScope(new LibreSolvE.Core.Evaluation.VariableStore(), tables, null);
        grid.Fill(0, 0, 3, "ConvertTemp(C, K, #2)", scope.Number);
        Assert.Equal(new[] { 283.15, 293.15, 303.15, 313.15 }, Column(grid, 0));
        grid.Fill(0, 0, 3, "#2[3] + #R", scope.Number);
        Assert.Equal(new double[] { 31, 32, 33, 34 }, Column(grid, 0));
        grid.Fill(0, 1, 3, "#2[#R-1]", scope.Number);
        Assert.Equal(new double[] { 31, 10, 20, 30 }, Column(grid, 0));
        Assert.Equal(20, scope.Number("Lookup('T', 3, 1)"));
        Assert.Throws<FormatException>(() => grid.Fill(0, 0, 3, "#7", scope.Number));
        grid.Fill(0, 0, 3, "#2*z", ModelSession.ScopeOf(LseEngine.Run("x+y=3\nx-y=1\nz=x*y\n"), tables, null).Number);
        Assert.Equal(80, grid[3, 0].Number, 6);
        Assert.Throws<KeyNotFoundException>(() => grid.Fill(0, 0, 3, "unknown", scope.Number));
        grid.Enter(0, 0, "a text");
        Assert.Equal("a text", grid.Text(0, 0));
    }

    /// <summary>The file in EES's help on Retrieve Parametric Table.</summary>
    [Fact]
    public void AParametricTableIsRetrievedFromTheTextFormatOfEes()
    {
        string folder = Directory.CreateTempSubdirectory("lse").FullName;
        try
        {
            string file = Path.Combine(folder, "T data.txt");
            File.WriteAllText(file, "S$ (S0)\tTC (F1)\tTK (N3)\r\nC {K}\t C {K}\tK\r\nK is specified\t \t2.732E+02\r\n\t10\t\r\n\t20\t\r\n \t30\t \r\nK is specified\t\t3.732E+02\r\n");
            var session = new ModelSession(new EesDocument { EquationsText = "TK = ConvertTemp(C, K, TC)\nq = TK\n" }, Path.Combine(folder, "model.lse"));
            var table = session.RetrieveParametric("T data.txt");
            Assert.Equal("T data", table.Name);
            Assert.Equal(new[] { "S$", "TC", "TK" }, table.Columns);
            Assert.Equal(5, table.Rows.Count);
            Assert.Equal("K is specified", table.Text[0][0]);
            Assert.False(table.IsInput[0][1]);
            Assert.Equal(20, table.Rows[2][1]);
            Assert.Equal("C", session.Document.Variables.Single(v => v.Name == "TC").Units);
            Assert.Equal((1, 1), session.Document.Variables.Single(v => v.Name == "TC").Format);
            var solved = session.SolveTable(table);
            Assert.Equal(5, solved.ConvergedRuns);
            Assert.Equal(100.05, table.Rows[4][1], 6);

            // Calculated cells stay empty in the file.
            session.StoreParametric(table, "again.txt");
            string[] lines = File.ReadAllLines(Path.Combine(folder, "again.txt"));
            Assert.Equal("S$ (S0)\tTC (F1)\tTK (A3)", lines[0]);
            Assert.Equal("K is specified\t\t273.2", lines[2]);
            Assert.Equal("\t10\t", lines[3]);
            var again = session.RetrieveParametric("again.txt");
            Assert.Equal(table.IsInput.SelectMany(r => r), again.IsInput.SelectMany(r => r));
            Assert.Throws<NotSupportedException>(() => session.StoreParametric(table, "again.par"));
            Assert.Throws<FileNotFoundException>(() => session.RetrieveParametric("missing.txt"));

            // The same from a macro.
            File.WriteAllText(Path.Combine(folder, "m.emf"), "StoreParametric 'again' 'third.txt'\nRetrieveParametric 'third.txt'\nSolveTable 'third'\n");
            var runner = new MacroRunner(session);
            Assert.True(runner.RunFile(Path.Combine(folder, "m.emf")), runner.Error);
            Assert.Equal(100.05, session.Document.ParametricTables.Single(t => t.Name == "third").Rows[4][1], 6);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheArrayEditorFindsAndRewritesTheElementsOfTheMainProgram()
    {
        const string source = "FUNCTION f(x)\nA[1] = 99\nf = x\nEND\n{A[7]=1}\nn = 3\nA[1] = 5 [m]; A[2]=n^2\nA[3]=7 \"note\"\nB[1,2]=4\ntotal = sum(A[1..3])\n";
        Assert.Equal(new[] { "A", "B" }, ArrayGrid.NamesIn(source));
        var grid = ArrayGrid.Of(source, "a");
        Assert.Equal((3, 1), (grid.RowCount, grid.ColumnCount));
        Assert.Equal(new[] { "5 [m]", "n^2", "7" }, Enumerable.Range(0, 3).Select(r => grid.Text(r, 0)));
        grid.Enter(1, 0, "12 [m]");
        grid.InsertRows(3, 1);
        grid.Enter(3, 0, "8");
        string changed = grid.WriteInto(source);
        Assert.Contains("{Array A}\nA[1]=5 [m]\nA[2]=12 [m]\nA[3]=7 \"note\"\nA[4]=8\n{Array A end}\n", changed);
        Assert.Contains("A[1] = 99", changed);
        Assert.Contains("{A[7]=1}", changed);
        Assert.Contains("total = sum(A[1..3])", changed);
        Assert.DoesNotContain("n^2", changed);

        // Edited again, the block is replaced where it is.
        var second = ArrayGrid.Of(changed, "A");
        second.DeleteRows(3, 1);
        string twice = second.WriteInto(changed);
        Assert.Equal(changed.Replace("A[4]=8\n", ""), twice);
        var result = LseEngine.Run(twice);
        Assert.True(result.Succeeded, result.FailureMessage);
        Assert.Equal(24, result.Store!.GetVariable("total"));

        var matrix = ArrayGrid.Of("", "K", 2, 2);
        matrix.Paste(0, 0, "1\t2\n3\t4");
        Assert.Equal("x=1\n{Array K}\nK[1,1]=1; K[1,2]=2\nK[2,1]=3; K[2,2]=4\n{Array K end}\n", matrix.WriteInto("x=1\n"));
        Assert.Equal("4", ArrayGrid.Of(matrix.WriteInto("x=1\n"), "K").Text(1, 1));
        Assert.Throws<FormatException>(() => ArrayGrid.Of(source, "2x"));
        Assert.Throws<FormatException>(() => matrix.Enter(0, 0, "1; z=2"));
    }

    [Fact]
    public void PurgedVariablesLeaveTheFileAndTheOthersKeepTheirPlace()
    {
        var first = new EesDocument { EquationsText = "x = 1 {old2 = 3}\ny = x + 1\n" };
        var solved = LseEngine.Run(first.EquationsText);
        foreach (string name in new[] { "old1", "x", "old2", "y", "last" }) first.Variables.Add(new EesVariableInfo { Name = name, Units = "m" });
        ParametricGrid.New(first, "Table 1", new[] { "x", "y" }, 2);
        first.Variables.Single(v => v.Name == "y").SetEntries("last", "-infinity", "infinity");
        var document = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(first));
        Assert.Equal(new[] { "old1", "old2" }, document.UnusedVariables(solved).Select(v => v.Name)); // y takes its guess from last
        document.Variables.Single(v => v.Name == "y").SetEntries("1", "-infinity", "infinity");
        var unused = document.UnusedVariables(solved);
        Assert.Equal(3, unused.Count);
        document.Purge(unused);
        document = document.CloneForEditing();
        Assert.Equal(new[] { "x", "y" }, document.Variables.Select(v => v.Name));
        document.Variables.Add(new EesVariableInfo { Name = "old2", Units = "kg" });
        var saved = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(document));
        Assert.Equal(new[] { "old1", "x", "old2", "y" }, saved.Variables.Select(v => v.Name));
        Assert.Equal(new[] { "", "m", "kg", "m" }, saved.Variables.Select(v => v.Units));
        Assert.Equal(new[] { "x", "y" }, Assert.Single(saved.ParametricTables).Columns);

        // Loops, texts and what a function shares with the main program are in use.
        var other = new EesDocument { EquationsText = "Function f(q)\n$Common w\nf = q*w\nEnd\nDuplicate i=1,3\nX[i]=i\nEnd\nw=2\nr$='R134a'\nh=f(X[2])\n" };
        foreach (string name in new[] { "X[1]", "X[3]", "X[4]", "w", "r$", "h", "H_2" }) other.Variables.Add(new EesVariableInfo { Name = name });
        Assert.Equal(new[] { "X[4]", "H_2" }, other.UnusedVariables(LseEngine.Run(other.EquationsText)).Select(v => v.Name));
    }

    [Theory]
    [InlineData(".lkt")]
    [InlineData(".csv")]
    [InlineData(".txt")]
    public void ALookupTableIsSavedWithNamesAndUnits(string extension)
    {
        var tables = new LookupTableStore();
        var grid = new LookupGrid(LookupGrid.New(tables, "Lookup 1", 2, 3));
        grid.Alter(0, 0, 2, 1.5, SeriesKind.Increment, 1);
        grid.InsertColumn(2, "P", "kPa");
        grid.Enter(1, 2, "101.3");
        string file = Path.Combine(Path.GetTempPath(), $"lse-{Guid.NewGuid():N}{extension}");
        try
        {
            new ModelSession(new EesDocument(), Path.Combine(Path.GetTempPath(), "model.lse")).SaveLookup(tables.GetAllTables().Single(), file);
            var read = LookupTableStore.LoadFile(file);
            Assert.Equal(new[] { "Column1", "Column2", "P" }, read.Columns);
            Assert.Equal("kPa", read.Units[2]);
            Assert.Equal(new[] { 1.5, 2.5, 3.5 }, read.Rows.Select(r => r[0]));
            Assert.Equal(101.3, read.Rows[1][2], 9);
            Assert.True(double.IsNaN(read.Rows[0][2]));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void NamesAreFoundWithoutSolving()
        => Assert.Equal(new[] { "A[2]", "h", "n", "T" }, ModelScope.NamesIn("h = Enthalpy(Water, T=T, x=0) + pi#\nA[2] = n\nh = h {k}\n", null).Order(StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void TheComputationalFlowShowsTheOrderAlsoWhenABlockFails()
    {
        var solved = LseEngine.Run("a = 2\nb = 3*a\nx + y = b\nx*y = 8\nz^3 + z = x\n");
        Assert.True(solved.Succeeded, solved.FailureMessage);
        var flow = ComputationalFlow.Of(solved);
        Assert.Equal("a = 2", Assert.Single(flow.Steps[0].Equations).Text.Replace("2.0", "2"));
        Assert.Equal(ComputationalFlow.Single, flow.Steps[1].Name);
        var together = flow.StepOf("x")!;
        Assert.Equal(2, together.Equations.Count);
        Assert.Equal(new[] { "x", "y" }, together.Determines.Order());
        Assert.Contains("b", together.Variables);
        Assert.Equal("Single", flow.Variable("b").Origin);
        Assert.Equal(together.Name, flow.Variable("y").Origin);
        Assert.Equal("6", flow.Variable("b").Value);
        Assert.All(flow.Steps.SelectMany(s => s.Equations), e => Assert.True(e.Residual < 1e-6));
        Assert.Equal(5, flow.Steps.Sum(s => s.Equations.Count));

        var failed = LseEngine.Run("a = 2\nx^2 = -a\n");
        Assert.False(failed.Succeeded);
        Assert.Contains(ComputationalFlow.Of(failed).Steps, s => s.Block is { Converged: false } && s.Summary.Contains("NOT SOLVED"));
    }
}
