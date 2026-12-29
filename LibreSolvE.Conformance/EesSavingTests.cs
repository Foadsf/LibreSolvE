using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;
using static LibreSolvE.Core.IO.EesSections;

namespace LibreSolvE.Conformance;

/// <summary>Tables and plots that were changed or made in LibreSolvE are in the .EES file afterwards, and nothing else in it has changed.</summary>
public sealed class EesSavingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-saving-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ModelSession Played(string equations, string macro)
    {
        var session = new ModelSession(new EesDocument { EquationsText = equations }, Path.Combine(_folder, "model.lse")) { MayChangeFiles = true };
        Assert.True(session.Solve().Succeeded);
        var runner = new MacroRunner(session);
        Assert.True(runner.Run(macro), runner.Error + "\n" + string.Join("\n", runner.Log));
        return session;
    }

    private EesDocument Reopened(string file)
    {
        var doc = EesBinaryCodec.ReadFile(Path.Combine(_folder, file));
        Assert.NotNull(doc.Sections); // read to the last byte
        return doc;
    }

    private const string Model = """
        y = x^2
        s$ = 'text'
        z = y + 1
        $VarInfo x guess=2
        x = 3
        A[1] = 4 [m]; A[2] = 5 [m]
        """;

    [Fact]
    public void Tables_and_plots_that_a_macro_made_are_in_the_file()
    {
        Played(Model.Replace("x = 3\n", "").Replace("x = 3\r\n", "") + "\n$ifnot ParametricTable\nx=3\n$endif", """
            NewTable 'Runs' Rows=4 x y z
            AlterValues 'Runs' x Rows=1..4 First=1 Last=4
            SolveTable 'Runs'
            NewLookup 'Data' Rows=3 Cols=2
            Lookup['Data',1,1]=1.5
            Lookup['Data',3,2]=-7e-12
            NewPlot Name='Squares' Table='Runs' X=x Y=y Rows=1..4 Line=1 Symbol=2 Color=Red
            ModifyAxis Name='Squares' Y Min=0 Max=20 Int=5
            Save 'made.ees'
            """);
        var doc = Reopened("made.ees");
        var runs = Assert.Single(doc.ParametricTables);
        Assert.Equal(("Runs", "x,y,z"), (runs.Name, string.Join(",", runs.Columns)));
        Assert.Equal(new[] { 1.0, 4, 9, 16 }, runs.Rows.Select(r => Math.Round(r[1], 9)));
        Assert.All(runs.IsInput, r => Assert.Equal(new[] { true, false, false }, r));

        Assert.True(doc.EmbeddedLookupTables.TryGetTable("Data", out var data));
        Assert.Equal((3, 2), (data.Rows.Count, data.Columns.Count));
        Assert.Equal((1.5, -7e-12), (data.Rows[0][0], data.Rows[2][1]));
        Assert.True(double.IsNaN(data.Rows[1][0]), "an empty cell is not a zero");

        PlotData plot = Assert.Single(doc.CurrentPlots());
        Assert.Equal("Squares", plot.Settings.Title);
        var curve = Assert.Single(plot.Series);
        Assert.Equal(new[] { 1.0, 2, 3, 4 }, curve.XValues.Select(v => Math.Round(v, 9)));
        Assert.Equal(new[] { 1.0, 4, 9, 16 }, curve.YValues.Select(v => Math.Round(v, 9)));
        Assert.Equal((0.0, 20.0, 5.0), (plot.Settings.YAxis!.Min, plot.Settings.YAxis.Max, plot.Settings.YAxis.Step));
        Assert.Equal((EesPlotSource.Parametric, 1, 4), (doc.Plots[0].Curves[0].Source, doc.Plots[0].Curves[0].FirstRow, doc.Plots[0].Curves[0].LastRow));
        Assert.True(doc.Sections![TableKind.Arrays].Tables.Count == 1, "the Arrays window is saved with the solution");
    }

    [Fact]
    public void An_unchanged_file_is_saved_as_it_was()
    {
        Played(Model, """
            NewLookup 'Data' Rows=3 Cols=2
            Lookup['Data',2,1]=1/3
            Lookup$['Data',3,2]='steel'
            NewPlot Name='P' Table='Data' X='Column1' Y='Column1' Rows=1..3
            Save 'made.ees'
            """);
        byte[] first = File.ReadAllBytes(Path.Combine(_folder, "made.ees"));
        var session = new ModelSession(Path.Combine(_folder, "made.ees"));
        session.Save("again.ees");
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(_folder, "again.ees")));
    }

    [Fact]
    public void Text_cells_units_and_column_names_survive()
    {
        var doc = new EesDocument { EquationsText = "x=1" };
        var table = new LookupTable("Names", new[] { "A[1]", "Kind" }) { Text = { [(0, 1)] = "steel", [(1, 1)] = "naïve ±5" } };
        table.Units.AddRange(new[] { "kJ/kg-K", "" });
        table.Rows.AddRange(new[] { new[] { 0.1, double.NaN }, new[] { 1e-300, double.NaN } });
        doc.EmbeddedLookupTables.AddTable(table);
        EesBinaryCodec.WriteFile(doc, Path.Combine(_folder, "text.ees"));

        Assert.True(Reopened("text.ees").EmbeddedLookupTables.TryGetTable("Names", out var back));
        Assert.Equal((new[] { "A[1]", "Kind" }, "kJ/kg-K"), (back.Columns.ToArray(), back.Units[0]), new PairComparer());
        Assert.Equal((0.1, 1e-300), (back.Rows[0][0], back.Rows[1][0]));
        Assert.Equal(("steel", "naïve ±5"), (back.Text[(0, 1)], back.Text[(1, 1)]));
    }

    private sealed class PairComparer : IEqualityComparer<(string[], string)>
    {
        public bool Equals((string[], string) a, (string[], string) b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2;
        public int GetHashCode((string[], string) p) => 0;
    }

    [Fact]
    public void Degrees_or_radians_are_saved_with_the_factor_that_EES_uses()
    {
        var doc = new EesDocument { EquationsText = "x=sin(90)" };
        foreach (bool degrees in new[] { true, false, true })
        {
            doc.UnitSystem = new() { TrigInDegrees = degrees };
            byte[] file = EesBinaryCodec.WriteBinary(doc);
            int units = 20 + BitConverter.ToInt32(file, 16);
            Assert.Equal(degrees ? Math.PI / 180 : 1, EesBinaryCodec.ReadFloat80(file, units + 6), 15);
            doc = EesBinaryCodec.ReadBinary(file); // the next one is saved over it
        }
    }

    /// <summary>Changes every table of every example file, adds one of each kind and a plot, and looks for anything else that differs.</summary>
    [CorpusFact]
    public void Only_what_was_changed_differs_in_the_example_files()
    {
        var problems = new List<string>();
        int tables = 0, files = 0;
        foreach (string file in Directory.EnumerateFiles(CorpusFactAttribute.Folder!).Where(f => Path.GetExtension(f).Equals(".ees", StringComparison.OrdinalIgnoreCase)))
        {
            string name = Path.GetFileName(file);
            var before = EesBinaryCodec.ReadFile(file);
            if (before.IsOldLayout) continue;
            files++;
            var session = new ModelSession(EesBinaryCodec.ReadFile(file), file);
            foreach (var t in session.Document.ParametricTables)
            {
                ParametricEdit.InsertRows(t, 1, 1);
                ParametricEdit.AddColumn(t, "lse_new");
                ParametricEdit.Set(t, 2, t.Columns.Count - 1, new DataCell(0.1));
                tables++;
            }
            foreach (var t in session.Tables.GetAllTables().Where(t => !t.IsParametric))
            {
                TableEdit.InsertColumn(t, 1, "lse_text", "");
                TableEdit.InsertRows(t, 1, 1);
                TableEdit.Set(t, 2, 1, new DataCell(double.NaN, "typed"));
                tables++;
            }
            session.Tables.AddTable(new LookupTable("lse table", new[] { "a", "b" }) { Rows = { new[] { 1.0, 2 }, new[] { 3.0, double.NaN } } });
            session.Plots.Add(new SessionPlot("lse plot", () => new PlotData { Series = { new PlotSeries { Name = "v", XName = "u", XValues = { 0, 1 }, YValues = { 2, 3 } } } }));
            session.StoreIn(session.Document);

            byte[] written = EesBinaryCodec.WriteBinary(session.Document);
            var after = EesBinaryCodec.ReadBinary(written);
            void Check(bool good, string what) { if (!good) problems.Add($"{name}: {what}"); }
            if (after.Sections is not { } now) { problems.Add($"{name}: cannot be read back"); continue; }
            EesSections old = before.Sections!;
            Check(now.Rest.SequenceEqual(old.Rest) && now.Settings.SequenceEqual(old.Settings), "settings differ");
            Check(new EesSections { DiagramTexts = now.DiagramTexts, DiagramShapes = now.DiagramShapes, Background = now.Background, BackgroundFrame = now.BackgroundFrame }.Write()
                .SequenceEqual(new EesSections { DiagramTexts = old.DiagramTexts, DiagramShapes = old.DiagramShapes, Background = old.Background, BackgroundFrame = old.BackgroundFrame }.Write()), "the diagram differs");
            Check(now.Plots.Count == old.Plots.Count + 1, "number of plots");
            for (int i = 0; i < old.Plots.Count; i++)
            {
                // Lookup tables before the new one keep their numbers, so the records are the same.
                var a = new EesSections { Plots = { old.Plots[i] } }.Write(); var b = new EesSections { Plots = { now.Plots[i] } }.Write();
                Check(a.SequenceEqual(b), $"plot {i + 1} differs");
            }
            Check(after.CurrentPlots()[^1] is { } p && p.Settings.Title == "lse plot" && p.Series[0].YValues.SequenceEqual(new double[] { 2, 3 }), "the new plot");

            for (int i = 0; i < before.ParametricTables.Count; i++)
            {
                var (a, b) = (before.ParametricTables[i], after.ParametricTables[i]);
                Check(b.Name == a.Name && b.Columns.SequenceEqual(a.Columns.Append("lse_new")) && b.Rows.Count == a.Rows.Count + 1, $"shape of {a.Name}");
                Check(b.Rows[1][^1] == 0.1 && b.IsInput[1][^1] && b.Rows[1][..^1].All(double.IsNaN), $"new row of {a.Name}");
                for (int r = 0; r < a.Rows.Count; r++)
                {
                    int to = r < 1 ? r : r + 1;
                    Check(a.Rows[r].SequenceEqual(b.Rows[to][..^1]) && a.IsInput[r].SequenceEqual(b.IsInput[to][..^1]) && a.Text[r].SequenceEqual(b.Text[to][..^1]), $"row {r + 1} of {a.Name}");
                }
            }
            foreach (var a in before.EmbeddedLookupTables.GetAllTables().Where(t => !t.IsParametric))
            {
                if (!after.EmbeddedLookupTables.TryGetTable(a.Name, out var b) || b == null) { problems.Add($"{name}: {a.Name} is gone"); continue; }
                Check(b.Columns.Count == a.Columns.Count + 1 && b.Rows.Count == a.Rows.Count + 1 && b.Text.GetValueOrDefault((1, 1)) == "typed", $"shape of {a.Name}");
                for (int r = 0; r < a.Rows.Count; r++)
                    for (int c = 0; c < a.Columns.Count; c++)
                    {
                        var (r2, c2) = (r < 1 ? r : r + 1, c < 1 ? c : c + 1);
                        if (!a.Rows[r][c].Equals(b.Rows[r2][c2]) || a.Text.GetValueOrDefault((r, c)) != b.Text.GetValueOrDefault((r2, c2))) { Check(false, $"cell {r + 1},{c + 1} of {a.Name}"); r = a.Rows.Count; break; }
                    }
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} problems\n" + string.Join("\n", problems.Take(40)));
        Assert.True(files > 100 && tables > 50, $"only {files} files and {tables} tables");
    }

    [CorpusFact]
    public void Changed_plots_of_the_example_files_keep_all_their_other_settings()
    {
        var problems = new List<string>();
        int plots = 0;
        foreach (string file in Directory.EnumerateFiles(CorpusFactAttribute.Folder!).Where(f => Path.GetExtension(f).Equals(".ees", StringComparison.OrdinalIgnoreCase)))
        {
            var session = new ModelSession(EesBinaryCodec.ReadFile(file), file);
            if (session.Document.IsOldLayout) continue;
            var expected = session.Plots.Select(p => p.Data).ToList();
            foreach (var plot in session.Plots.Where(p => p.Data.Series.Count > 0 && p.Data.Settings.XAxis != null))
                plot.Change(d =>
                {
                    d.Settings.XAxis = d.Settings.XAxis! with { Max = d.Settings.XAxis!.Max * 1.25 };
                    d.Series[0].Color = "#FF00FF";
                    d.Texts.Add(new PlotText { Text = "added", Left = 100, Top = 90, Right = 150, Bottom = 110, Size = 14 });
                });
            session.StoreIn(session.Document);
            var back = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(session.Document));
            for (int i = 0; i < back.Plots.Count; i++)
            {
                if (back.Plots[i].IsThreeDimensional) continue;
                plots++;
                string a = Text(expected[i]), b = Text(back.Plots[i].ToPlotData());
                if (a != b) problems.Add($"{Path.GetFileName(file)} plot {i + 1}\n  {a}\n  {b}");
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} of {plots} differ\n" + string.Join("\n", problems.Take(6)));
        Assert.True(plots > 50, $"only {plots} plots");

        static string Text(PlotData p) => $"{p.Settings.Title}|{p.Frame}|{p.Settings.XAxis}|{p.Settings.YAxis}|{p.Settings.RightAxis}|{p.Settings.TopAxis}|{p.Settings.NumberSize}|"
            + string.Join(";", p.Series.Select(c => $"{c.Name},{c.XName},{c.Color},{c.LineStyle},{c.LineWidth},{c.MarkerStyle},{c.MarkerSize},{c.Smooth},{c.OnRightAxis},{c.XValues.Sum():G6},{c.YValues.Count},{c.YErrors?.Count}"))
            + "|" + string.Join(";", p.Texts) + "|" + string.Join(";", p.Shapes);
    }

    [Fact]
    public void Contour_and_property_plots_are_saved()
    {
        Played("x=1", """
            NewLookup 'Points' Rows=9 Cols=3
            i=0
            repeat
            i=i+1
            Lookup['Points',i,1]=mod(i-1,3)
            Lookup['Points',i,2]=trunc((i-1)/3)
            Lookup['Points',i,3]=i
            until (i>=9)
            NewContourPlot Name='Levels' Table='Points' X='Column1' Y='Column2' Z='Column3' Resolution=20 ZMin=0 ZMax=10 ZInt=2
            PropPlot Water TS 1 100 0
            AddPlotText 'Levels' 0.5 0.5 'middle' 14 Bold Red
            Save 'plots.ees'
            """);
        var plots = Reopened("plots.ees").CurrentPlots();
        Assert.Equal(2, plots.Count);
        var grid = plots[0].Grid;
        Assert.NotNull(grid);
        Assert.Equal((0.0, 2.0, 0.0, 2.0, 0.0, 10.0, 2.0, 21), (grid.XMin, grid.XMax, grid.YMin, grid.YMax, grid.ZMin, grid.ZMax, grid.ZStep, grid.Z.GetLength(0)));
        Assert.Equal(1, grid.Z[0, 0], 1);
        Assert.Equal(3, grid.Z[20, 0], 1);
        Assert.Contains(plots[0].Texts, t => PlotMarkup.Plain(t.Text) == "middle" && t.Color == "#FF0000");
        Assert.True(plots[1].Series.Count > 1 && plots[1].Series.All(c => c.XValues.Count > 2));
    }

    /// <summary>Files from before EES 9.37 cannot be changed in place; with a changed table they become files of the present layout.</summary>
    [CorpusFact]
    public void An_old_file_with_a_changed_table_is_written_in_the_present_layout()
    {
        var old = Directory.EnumerateFiles(CorpusFactAttribute.Folder!).Where(f => Path.GetExtension(f).Equals(".ees", StringComparison.OrdinalIgnoreCase)).Select(EesBinaryCodec.ReadFile).Where(d => d.IsOldLayout).ToList();
        Assert.All(old, d => Assert.NotNull(d.Sections));
        Assert.NotEmpty(old);
        foreach (var doc in old)
        {
            doc.EmbeddedLookupTables.AddTable(new LookupTable("added", new[] { "a" }) { Rows = { new[] { 7.0 } } });
            var back = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(doc));
            Assert.NotNull(back.Sections);
            Assert.False(back.IsOldLayout);
            Assert.True(back.EmbeddedLookupTables.TryGetTable("added", out var table) && table.Rows[0][0] == 7);
            Assert.Equal(doc.ParametricTables.Select(t => t.Name), back.ParametricTables.Select(t => t.Name));
            Assert.Equal(doc.Variables.Select(v => (v.Name, v.SolvedValue, v.GuessValue, v.LowerBound, v.Units)), back.Variables.Select(v => (v.Name, v.SolvedValue, v.GuessValue, v.LowerBound, v.Units)));
            Assert.Null(doc.SavingNote);
            Assert.NotEmpty(back.Sections!.DiagramTexts);
            Assert.Equal(doc.Sections!.DiagramTexts.Select(t => t.Text), back.Sections.DiagramTexts.Select(t => t.Text));
            Assert.Equal(doc.Plots.Count, back.Plots.Count);
            Assert.Equal(doc.EquationsText.Trim(), back.EquationsText.Trim());
            for (int i = 0; i < doc.Plots.Count; i++) Assert.Equal((doc.Plots[i].Title, doc.Plots[i].Texts.Count, doc.Plots[i].Curves.Count, doc.Plots[i].Frame), (back.Plots[i].Title, back.Plots[i].Texts.Count, back.Plots[i].Curves.Count, back.Plots[i].Frame));
        }
    }

    /// <summary>With an EES installation its 397 lookup files, otherwise one written here.</summary>
    [Fact]
    public void Lookup_files_are_written_as_they_were_read()
    {
        string folder = Directory.CreateTempSubdirectory("lse-lkt-").FullName;
        try
        {
            var made = new LookupTable("made");
            made.Columns.AddRange(new[] { "T", "name", "a rather long column title" });
            made.Units.AddRange(new[] { "K", "", "W/m^2-K" });
            made.Rows.AddRange(new[] { new[] { 1.5, double.NaN, -2e-30 }, new[] { double.NaN, double.NaN, 3 } });
            made.Text[(0, 1)] = "Öl"; made.Text[(1, 1)] = "";
            var tables = new List<LookupTable> { made };
            if (CorpusFactAttribute.Folder is { } examples)
                tables.AddRange(Directory.EnumerateFiles(Path.GetFullPath(Path.Combine(examples, "..", "..")), "*.lkt", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive }).Select(LookupTableStore.LoadFile));
            foreach (var table in tables)
            {
                string path = Path.Combine(folder, "t.lkt");
                File.WriteAllBytes(path, EesLibraryFiles.WriteLookup(DataTable.Of(table), out var withoutUnits));
                var again = LookupTableStore.LoadFile(path);
                Assert.Equal(table.Columns, again.Columns);
                Assert.Equal(table.Units.Select((u, c) => withoutUnits.Contains(table.Columns[c]) ? "" : u), again.Units);
                Assert.Equal(table.Rows.SelectMany((r, i) => r.Select((v, c) => table.Text.ContainsKey((i, c)) ? 0 : v)), again.Rows.SelectMany((r, i) => r.Select((v, c) => again.Text.ContainsKey((i, c)) ? 0 : v)));
                Assert.Equal(table.Text.OrderBy(t => t.Key), again.Text.OrderBy(t => t.Key));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void An_imported_table_keeps_texts_and_empty_cells()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "T [K],\"a, b\",name\n1.5,,'x, y'\n,2e3,plain\n");
            var table = LookupTableStore.LoadCsv(path, "t");
            Assert.Equal(new[] { "T", "a, b", "name" }, table.Columns);
            Assert.Equal(new[] { "K", "", "" }, table.Units);
            Assert.Equal(new[] { 1.5, double.NaN }, table.Rows[0][..2]);
            Assert.Equal(new[] { double.NaN, 2000 }, table.Rows[1][..2]);
            Assert.Equal(new[] { "x, y", "plain" }, new[] { table.Text[(0, 2)], table.Text[(1, 2)] });
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_formats_of_variables_columns_and_axes_are_kept()
    {
        Played(Model, "NewLookup 'Days' Rows=2 Cols=2\nLookup['Days',1,1]=46385\nLookup['Days',2,1]=46386\nLookup['Days',1,2]=8.5\nLookup['Days',2,2]=9\nNewPlot Name='When' Table='Days' X=Column1 Y=Column2 Line=1\nSave 'plain.ees'");
        var doc = Reopened("plain.ees");
        var session = new ModelSession(doc, Path.Combine(_folder, "plain.ees")) { MayChangeFiles = true };
        Assert.True(doc.EmbeddedLookupTables.TryGetTable("Days", out var days));
        var grid = new LookupGrid(days);
        grid.SetFormat(0, "D1");
        grid.SetFormat(1, "T1");
        Assert.Equal(("29/12/2026", "8:30"), (grid.Text(0, 0), grid.Text(0, 1)));
        Assert.Throws<FormatException>(() => grid.SetFormat(0, "Q"));
        doc.Variables.Single(v => v.Name == "y").Display = "E3";
        doc.Variables.Single(v => v.Name == "z").Display = "H";
        var plot = Assert.Single(session.Plots);
        plot.SetAxis(PlotAxisName.X, plot.AxisOf(PlotAxisName.X)! with { Format = PlotNumberFormat.Date, Decimals = 7 });
        var runner = new MacroRunner(session);
        Assert.True(runner.Run("Save 'shown.ees'"), runner.Error);

        var again = Reopened("shown.ees");
        Assert.Equal(("E3", "H"), (again.Variables.Single(v => v.Name == "y").Display, again.Variables.Single(v => v.Name == "z").Display));
        Assert.True(again.EmbeddedLookupTables.TryGetTable("Days", out var kept));
        Assert.Equal(("D1", "T1"), (kept.Formats["Column1"], kept.Formats["Column2"]));
        Assert.Equal(new byte[] { 8, 1 }, again.Sections![TableKind.Lookup].Tables[0].Columns[0].Format![..2]);
        Assert.Equal((PlotNumberFormat.Date, 7), (again.CurrentPlots().Single().Settings.XAxis!.Format, again.CurrentPlots().Single().Settings.XAxis!.Decimals));
    }
}
