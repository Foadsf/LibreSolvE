// LibreSolvE.TUI/Program.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using Terminal.Gui;

namespace LibreSolvE.TUI;

internal static class Program
{
    private const string AppVersion = "2.3.0";

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Contains("--version") || args.Contains("-v"))
        {
            Console.WriteLine($"LibreSolvE TUI (lse-tui) v{AppVersion}");
            return 0;
        }
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine($"LibreSolvE TUI (lse-tui) v{AppVersion} - Interactive Engineering Equation Solver Workbench");
            Console.WriteLine("Usage: lse-tui [<file.ees|file.eez|file.lse|file.ris>] [--smoke-check]");
            return 0;
        }

        // Headless CI smoke verification (verifies Core + BraillePlotter + theme setup without requiring a TTY)
        if (args.Contains("--smoke-check"))
        {
            var r = LseEngine.Run("$UnitSystem SI C kPa kJ mass\nT = 100 [C]\nh = Enthalpy(Water, T=T, P=101.325)\n");
            if (!r.Succeeded) { Console.Error.WriteLine($"SMOKE FAIL: {r.FailureMessage}"); return 1; }
            var samplePlot = new PlotData
            {
                Settings = new PlotSettings { Title = "Smoke", XLabel = "x", YLabel = "y" },
                Series = { new PlotSeries { Name = "y", XValues = new() { 0, 1, 2 }, YValues = new() { 0, 1, 4 } } }
            };
            string rendered = BraillePlotter.Render(samplePlot, 40, 10);
            Console.WriteLine($"SMOKE OK: h={r.Store!.GetVariable("h"):F2} kJ/kg, brailleChars={rendered.Length}");
            return 0;
        }

        string? initialFile = args.FirstOrDefault(a => !a.StartsWith('-') && File.Exists(a));

        Application.Init();
        try
        {
            var win = new WorkbenchWindow(initialFile);
            Application.Top.Add(win);
            Application.Run();
        }
        finally
        {
            Application.Shutdown();
        }
        return 0;
    }
}

internal sealed class WorkbenchWindow : Window
{
    private readonly ListView _fileList;
    private readonly TextView _editor;
    private readonly TextView _solutionView;
    private readonly TextView _formattedView;
    private readonly TextView _blocksView;
    private readonly TextView _unitsView;
    private readonly TextView _tableView;
    private readonly TextView _plotView;
    private readonly TextView _referenceView;
    private readonly Label _kpiBanner;

    private List<string> _entries = new();
    private string _currentDir = Directory.GetCurrentDirectory();
    private string? _currentFile;
    private EesDocumentEnvelope? _currentEnvelope;
    private SolverType _solverType = SolverType.HybridNewton;
    private LseExecutionResult? _lastResult;

    // Midnight Navy + Crisp Cyan + Emerald Engineering Palette
    private static readonly ColorScheme StudioBase = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.Gray, Color.Black),
        Focus = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Blue),
        HotNormal = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Black),
        HotFocus = Application.Driver.MakeAttribute(Color.BrightYellow, Color.Blue),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Black)
    };

    private static readonly ColorScheme EditorScheme = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.White, Color.Black),
        Focus = Application.Driver.MakeAttribute(Color.BrightYellow, Color.Black),
        HotNormal = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Black),
        HotFocus = Application.Driver.MakeAttribute(Color.White, Color.Blue),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Black)
    };

    private static readonly ColorScheme BannerScheme = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.Black, Color.Cyan),
        Focus = Application.Driver.MakeAttribute(Color.Black, Color.BrightCyan),
        HotNormal = Application.Driver.MakeAttribute(Color.Blue, Color.Cyan),
        HotFocus = Application.Driver.MakeAttribute(Color.Blue, Color.BrightCyan),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Cyan)
    };

    public WorkbenchWindow(string? initialFile) : base(" LibreSolvE v2.3.0 - Engineering Equation Solver Workbench ")
    {
        X = 0; Y = 0;
        Width = Dim.Fill();
        Height = Dim.Fill();
        ColorScheme = StudioBase;

        // Top Menu Bar
        var menu = new MenuBar(new[]
        {
            new MenuBarItem("_File", new[]
            {
                new MenuItem("_New Model", "Clear editor", NewModel),
                new MenuItem("_Open...", "Browse files", OpenFileDialog),
                new MenuItem("_Save", "Save current file", SaveCurrentFile),
                new MenuItem("Import ._ris...", "Convert EngineeringSuite .ris to EES", ImportRisDialog),
                null!,
                new MenuItem("_Quit", "Exit LibreSolvE TUI", () => Application.RequestStop())
            }),
            new MenuBarItem("_Calculate", new[]
            {
                new MenuItem("_Solve (F2)", "Solve equation system", SolveCurrent),
                new MenuItem("Check _Units (F5)", "Run static dimensional analysis", CheckUnitsOnly),
                new MenuItem("_Fluid Property Lookup (F6)", "Instant 70+ fluid property table", OpenFluidLookupDialog),
                new MenuItem("_Parametric Sweep (F7)", "Run 1D parametric table", OpenParametricDialog),
                new MenuItem("_Optimize Min/Max (F8)", "1D/ND nonlinear optimization", OpenOptimizeDialog),
                new MenuItem("_Buckingham Pi Lab (F9)", "Exact rational dimensionless groups", OpenBuckinghamPiDialog),
                null!,
                new MenuItem("Solver: Hybrid Newton-SCC", "", () => SetSolver(SolverType.HybridNewton)),
                new MenuItem("Solver: Levenberg-Marquardt", "", () => SetSolver(SolverType.LevenbergMarquardt)),
                new MenuItem("Solver: Nelder-Mead", "", () => SetSolver(SolverType.NelderMead))
            }),
            new MenuBarItem("_Templates", new[]
            {
                new MenuItem("Steam Rankine Cycle (IAPWS-97)", "", () => LoadTemplate(RankineTemplate, "Rankine Cycle")),
                new MenuItem("R134a Throttling Valve (EES Ch.1)", "", () => LoadTemplate(R134aTemplate, "R134a Valve")),
                new MenuItem("1D Fin PDE (DUPLICATE Arrays)", "", () => LoadTemplate(FinPdeTemplate, "1D Fin PDE")),
                new MenuItem("Lorenz Chaotic Attractor (ODE)", "", () => LoadTemplate(LorenzTemplate, "Lorenz ODE")),
                new MenuItem("Psychrometrics HVAC (AirH2O)", "", () => LoadTemplate(PsychroTemplate, "Psychrometrics"))
            }),
            new MenuBarItem("_Help", new[]
            {
                new MenuItem("_Shortcuts & EES Rules", "", ShowHelp)
            })
        });
        Add(menu);

        // Sleek Top KPI Banner
        _kpiBanner = new Label(" READY  |  Solver: HybridNewton (Tarjan SCC)  |  Press F2 to Solve  |  F5 Units  |  F7 Sweep ")
        {
            X = 0, Y = 1,
            Width = Dim.Fill(),
            Height = 1,
            ColorScheme = BannerScheme
        };
        Add(_kpiBanner);

        // Left Explorer Frame
        var explorerFrame = new FrameView(" Models & Examples ")
        {
            X = 0, Y = 2,
            Width = 28,
            Height = Dim.Fill(1),
            ColorScheme = StudioBase
        };
        _fileList = new ListView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ColorScheme = StudioBase
        };
        _fileList.OpenSelectedItem += OnFileEntryActivated;
        explorerFrame.Add(_fileList);
        Add(explorerFrame);

        // Top-Right Equations Editor Frame
        var editorFrame = new FrameView(" Equations Editor (EES / LibreSolvE) ")
        {
            X = Pos.Right(explorerFrame),
            Y = 2,
            Width = Dim.Fill(),
            Height = Dim.Percent(46),
            ColorScheme = StudioBase
        };
        _editor = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ColorScheme = EditorScheme
        };
        editorFrame.Add(_editor);
        Add(editorFrame);

        // Bottom-Right Multi-Tab Engineering Workbench
        var resultsFrame = new FrameView(" Engineering Workbench ")
        {
            X = Pos.Right(explorerFrame),
            Y = Pos.Bottom(editorFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            ColorScheme = StudioBase
        };

        _solutionView = MakeReadOnlyView();
        _formattedView = MakeReadOnlyView();
        _blocksView = MakeReadOnlyView();
        _unitsView = MakeReadOnlyView();
        _tableView = MakeReadOnlyView();
        _plotView = MakeReadOnlyView();
        _referenceView = MakeReadOnlyView();
        _referenceView.Text = BuildReferenceText();

        var tabs = new TabView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ColorScheme = StudioBase
        };
        tabs.AddTab(new TabView.Tab("Solution", _solutionView), true);
        tabs.AddTab(new TabView.Tab("Formatted", _formattedView), false);
        tabs.AddTab(new TabView.Tab("Blocks", _blocksView), false);
        tabs.AddTab(new TabView.Tab("Units", _unitsView), false);
        tabs.AddTab(new TabView.Tab("Tables", _tableView), false);
        tabs.AddTab(new TabView.Tab("Plot", _plotView), false);
        tabs.AddTab(new TabView.Tab("Reference", _referenceView), false);

        resultsFrame.Add(tabs);
        Add(resultsFrame);

        // Bottom Shortcut Bar
        var statusBar = new StatusBar(new[]
        {
            new StatusItem(Key.F2, "~F2~ Solve", SolveCurrent),
            new StatusItem(Key.F5, "~F5~ Units", CheckUnitsOnly),
            new StatusItem(Key.F6, "~F6~ Props", OpenFluidLookupDialog),
            new StatusItem(Key.F7, "~F7~ Sweep", OpenParametricDialog),
            new StatusItem(Key.F8, "~F8~ Opt", OpenOptimizeDialog),
            new StatusItem(Key.F9, "~F9~ Pi", OpenBuckinghamPiDialog),
            new StatusItem(Key.CtrlMask | Key.S, "~^S~ Save", SaveCurrentFile),
            new StatusItem(Key.CtrlMask | Key.Q, "~^Q~ Quit", () => Application.RequestStop())
        });
        Add(statusBar);

        // Auto-navigate to examples/ if present
        string exDir = Path.Combine(_currentDir, "examples");
        if (Directory.Exists(exDir)) _currentDir = exDir;
        RefreshFileList();

        if (!string.IsNullOrEmpty(initialFile) && File.Exists(initialFile))
        {
            LoadFile(initialFile);
            SolveCurrent();
        }
        else
        {
            LoadTemplate(RankineTemplate, "Steam Rankine Cycle (IAPWS-97)");
            SolveCurrent();
        }
    }

    private static TextView MakeReadOnlyView() => new()
    {
        X = 0, Y = 0,
        Width = Dim.Fill(),
        Height = Dim.Fill(),
        ReadOnly = true,
        ColorScheme = EditorScheme
    };

    private void RefreshFileList()
    {
        _entries.Clear();
        _entries.Add("[..]");
        try
        {
            foreach (var d in Directory.GetDirectories(_currentDir).OrderBy(Path.GetFileName))
                _entries.Add($"[{Path.GetFileName(d)}]");
            foreach (var f in Directory.GetFiles(_currentDir)
                .Where(f => f.EndsWith(".lse", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".ees", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".eez", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName))
                _entries.Add(Path.GetFileName(f));
        }
        catch { }
        _fileList.SetSource(_entries);
    }

    private void OnFileEntryActivated(ListViewItemEventArgs e)
    {
        if (e.Item < 0 || e.Item >= _entries.Count) return;
        string item = _entries[e.Item];
        if (item == "[..]")
        {
            var parent = Directory.GetParent(_currentDir);
            if (parent != null) { _currentDir = parent.FullName; RefreshFileList(); }
            return;
        }
        if (item.StartsWith('[') && item.EndsWith(']'))
        {
            _currentDir = Path.Combine(_currentDir, item[1..^1]);
            RefreshFileList();
            return;
        }
        string full = Path.Combine(_currentDir, item);
        LoadFile(full);
        SolveCurrent();
    }

    private void LoadFile(string path)
    {
        _currentFile = path;
        _currentEnvelope = EesFileCodec.Load(path);
        _editor.Text = _currentEnvelope.GetEffectiveSource();
        string tag = _currentEnvelope.Kind is EesContainerKind.BinaryEes or EesContainerKind.CompressedEez
            ? $" [{_currentEnvelope.EesVersion ?? "Binary EES"}]"
            : "";
        UpdateBanner($" LOADED {Path.GetFileName(path)}{tag}  |  Solver: {_solverType} ");
    }

    private void LoadTemplate(string code, string name)
    {
        _currentFile = null;
        _currentEnvelope = null;
        _editor.Text = code.Trim();
        UpdateBanner($" TEMPLATE: {name}  |  Solver: {_solverType} ");
    }

    private void NewModel()
    {
        _currentFile = null;
        _currentEnvelope = null;
        _editor.Text = "{ New EES / LibreSolvE Model }\n$UnitSystem SI C kPa kJ mass\n\nx + y = 10\nx - y = 4\n";
        UpdateBanner(" NEW MODEL  |  Press F2 to Solve ");
    }

    private void SetSolver(SolverType st)
    {
        _solverType = st;
        UpdateBanner($" Solver set to {st}  |  Press F2 to Solve ");
    }

    private void SolveCurrent()
    {
        string source = _editor.Text.ToString() ?? "";
        var opts = new LseRunOptions
        {
            SolverSettings = new SolverSettings { SolverType = _solverType },
            BaseDirectory = _currentFile != null ? Path.GetDirectoryName(_currentFile) : _currentDir
        };
        _currentEnvelope?.ApplyToRunOptions(opts);

        var res = LseEngine.Run(source, opts);
        _lastResult = res;

        if (!res.Succeeded)
        {
            UpdateBanner($" ✗ ERROR ({res.ElapsedMs:F1} ms): {res.FailureMessage} ");
            _solutionView.Text = $"=== {(res.ParseSucceeded ? "SOLVE FAILED" : "SYNTAX ERROR")} ===\n\n{res.FailureMessage}";
            _formattedView.Text = string.Join("\n", res.FormattedEquations);
            return;
        }

        int blocks = res.SolveReport?.BlockCount ?? 0;
        double maxRes = res.SolveReport?.MaxResidual ?? 0.0;
        string unitFlag = res.UnitReport?.IsConsistent == false ? $" | ⚠ {res.UnitReport.Issues.Count} Unit Issues" : " | Units OK";
        UpdateBanner($" ✓ SOLVED in {res.ElapsedMs:F2} ms  |  {blocks} Blocks  |  Res {maxRes:E2}  |  {res.UnitSystem}{unitFlag} ");

        // 1. Solution Table
        var solSb = new StringBuilder();
        solSb.AppendLine($"{"Variable",-22} {"Value",18}  {"Units",-14} {"Source",-10}");
        solSb.AppendLine(new string('─', 68));
        if (res.Store != null)
        {
            foreach (var v in res.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                double val = res.Store.GetVariable(v);
                string u = res.Store.GetUnit(v);
                string src = res.Store.IsUserExplicitlySet(v) ? "Explicit" : "Solved";
                solSb.AppendLine($"{v,-22} {val,18:G10}  {(string.IsNullOrEmpty(u) ? "-" : "[" + u + "]"),-14} {src,-10}");
            }
            foreach (var s in res.Store.GetAllStringVariables())
                solSb.AppendLine($"{s.Key,-22} '{s.Value}'  (String)");
        }
        _solutionView.Text = solSb.ToString();

        // 2. Formatted Equations
        _formattedView.Text = res.FormattedEquations.Count > 0
            ? string.Join("\n", res.FormattedEquations.Select((l, i) => $"{i + 1,3}.  {l}"))
            : "(No equations)";

        // 3. Tarjan Blocks & Residuals
        var blkSb = new StringBuilder();
        if (res.SolveReport != null)
        {
            blkSb.AppendLine($"Tarjan SCC Decomposition: {res.SolveReport.BlockCount} blocks, max size {res.SolveReport.MaxBlockSize}, max residual {res.SolveReport.MaxResidual:E3}\n");
            blkSb.AppendLine($"{"Blk",4} {"Size",5} {"Method",-12} {"Iter",5} {"Residual",12}  Variables");
            blkSb.AppendLine(new string('─', 72));
            foreach (var b in res.SolveReport.Blocks)
                blkSb.AppendLine($"{b.BlockIndex,4} {b.Size,5} {b.Method,-12} {b.Iterations,5} {b.MaxResidual,12:E2}  {string.Join(", ", b.Variables.Take(8))}");
            if (res.SolveReport.Residuals.Count > 0)
            {
                blkSb.AppendLine("\nPer-Equation Residuals:");
                foreach (var er in res.SolveReport.Residuals.Take(40))
                    blkSb.AppendLine($"  L{er.Line,-4} | {er.Residual,10:E2} | {er.Equation}");
            }
        }
        _blocksView.Text = blkSb.ToString();

        // 4. Units Audit
        RenderUnitsReport(res);

        // 5. Integral / Parametric Table
        RenderTables(res, null);

        // 6. High-res Braille Plots
        RenderPlots(res, null);
    }

    private void CheckUnitsOnly()
    {
        SolveCurrent();
        if (_lastResult?.UnitReport != null)
        {
            string msg = _lastResult.UnitReport.IsConsistent
                ? $"All {_lastResult.UnitReport.EquationsChecked} equations passed dimensional consistency."
                : string.Join("\n", _lastResult.UnitReport.Issues.Select(i => $"Line {i.Line}: {i.Message}"));
            MessageBox.Query("Dimensional Unit Check", msg, "OK");
        }
    }

    private void RenderUnitsReport(LseExecutionResult res)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Active $UnitSystem: {res.UnitSystem}" + (res.AutoUnitsApplied ? "  [AUTO-UNITS SI MODE]" : ""));
        if (res.UnitReport == null)
        {
            sb.AppendLine("No equations checked.");
        }
        else if (res.UnitReport.IsConsistent)
        {
            sb.AppendLine($"\n✓ PASS - All {res.UnitReport.EquationsChecked} equation(s) are dimensionally & scale consistent.");
        }
        else
        {
            sb.AppendLine($"\n⚠ {res.UnitReport.Issues.Count} dimensional/scale issue(s) found:");
            foreach (var iss in res.UnitReport.Issues)
            {
                sb.AppendLine($"  [{iss.Severity}] Line {iss.Line}: {iss.Message}");
                if (!string.IsNullOrEmpty(iss.Suggestion)) sb.AppendLine($"    Fix: {iss.Suggestion}");
            }
        }

        if (res.BuckinghamPiResults.Count > 0)
        {
            foreach (var pi in res.BuckinghamPiResults)
            {
                sb.AppendLine($"\n=== BUCKINGHAM PI THEOREM (n={pi.VariableCount}, r={pi.DimensionalRank} => p={pi.PiGroupCount}) ===");
                sb.AppendLine($"Active Dimensions : {string.Join(", ", pi.ActiveDimensions)}");
                sb.AppendLine($"Repeating Basis   : {string.Join(", ", pi.RepeatingVariables)}");
                sb.AppendLine($"Functional Form   : {pi.FunctionalRelation}");
                foreach (var g in pi.PiGroups)
                {
                    string name = g.RecognizedName != null ? $" [{g.RecognizedName}]" : "";
                    string val = g.NumericalValue.HasValue ? $" = {g.NumericalValue.Value:G8}" : "";
                    sb.AppendLine($"  {g.Symbol} = {g.UnicodeFormula}{val}{name}  (dim=1: {g.IsVerifiedDimensionless})");
                }
            }
        }
        _unitsView.Text = sb.ToString();
    }

    private void RenderTables(LseExecutionResult? res, ParametricTableResult? sweep)
    {
        var sb = new StringBuilder();
        if (sweep != null)
        {
            sb.AppendLine($"=== Parametric Sweep: {sweep.SweepVariable} ({sweep.ConvergedRuns}/{sweep.TotalRuns} converged) ===");
            var cols = sweep.Columns.Take(7).ToList();
            sb.AppendLine(string.Join("  ", cols.Select(c => $"{c,13}")));
            sb.AppendLine(new string('─', cols.Count * 15));
            foreach (var row in sweep.Rows)
                sb.AppendLine(string.Join("  ", cols.Select(c => row.TryGetValue(c, out double v) ? $"{v,13:G6}" : $"{"-",13}")));
            sb.AppendLine();
        }
        if (res != null && res.IntegralTable.Count > 0)
        {
            var cols = res.IntegralTable.Keys.Take(7).ToList();
            int total = res.IntegralTable.Values.First().Count;
            sb.AppendLine($"=== $IntegralTable ({total} rows) ===");
            sb.AppendLine(string.Join("  ", cols.Select(c => $"{c,13}")));
            sb.AppendLine(new string('─', cols.Count * 15));
            int step = Math.Max(1, total / 30);
            for (int r = 0; r < total; r += step)
                sb.AppendLine(string.Join("  ", cols.Select(c => $"{res.IntegralTable[c][r],13:G6}")));
        }
        if (sb.Length == 0) sb.AppendLine("No Integral Table or Parametric Sweep yet.\nPress F7 to run a Parametric Sweep, or run an ODE example.");
        _tableView.Text = sb.ToString();
    }

    private void RenderPlots(LseExecutionResult? res, ParametricTableResult? sweep)
    {
        var sb = new StringBuilder();
        if (sweep != null && sweep.Rows.Count >= 2 && sweep.Columns.Count >= 2)
        {
            string xCol = sweep.SweepVariable;
            string yCol = sweep.Columns.First(c => !string.Equals(c, xCol, StringComparison.OrdinalIgnoreCase));
            var pd = new PlotData
            {
                Settings = new PlotSettings { Title = $"Parametric: {yCol} vs {xCol}", XLabel = xCol, YLabel = yCol },
                Series =
                {
                    new PlotSeries
                    {
                        Name = yCol,
                        XValues = sweep.Rows.Select(r => r.GetValueOrDefault(xCol, double.NaN)).ToList(),
                        YValues = sweep.Rows.Select(r => r.GetValueOrDefault(yCol, double.NaN)).ToList()
                    }
                }
            };
            sb.AppendLine(BraillePlotter.Render(pd, 68, 14));
        }
        if (res != null && res.PdeInfo != null && res.PdeInfo.Dimensions == 1 && res.Store != null)
        {
            int nx = res.PdeInfo.GridCounts[0];
            string ax = res.PdeInfo.Axes[0];
            var xs = Enumerable.Range(1, nx).Select(i => res.Store.GetVariable($"{ax}[{i}]")).ToList();
            var pd = new PlotData
            {
                Settings = new PlotSettings { Title = $"1D PDE Spatial Profile ({string.Join(", ", res.PdeInfo.Fields)})", XLabel = ax, YLabel = "Field" }
            };
            foreach (var field in res.PdeInfo.Fields.Take(3))
            {
                pd.Series.Add(new PlotSeries
                {
                    Name = field,
                    XValues = xs,
                    YValues = Enumerable.Range(1, nx).Select(i => res.Store.GetVariable($"{field}[{i}]")).ToList()
                });
            }
            sb.AppendLine(BraillePlotter.Render(pd, 68, 14));
        }
        if (res != null && res.Plots.Count > 0)
        {
            foreach (var p in res.Plots)
                sb.AppendLine(BraillePlotter.Render(p, 68, 14));
        }
        else if (res != null && res.IntegralTable.Count >= 2)
        {
            var keys = res.IntegralTable.Keys.ToList();
            var pd = new PlotData
            {
                Settings = new PlotSettings { Title = $"{keys[1]} vs {keys[0]}", XLabel = keys[0], YLabel = keys[1] },
                Series = { new PlotSeries { Name = keys[1], XValues = res.IntegralTable[keys[0]], YValues = res.IntegralTable[keys[1]] } }
            };
            sb.AppendLine(BraillePlotter.Render(pd, 68, 14));
        }

        if (sb.Length == 0)
            sb.AppendLine("No plots generated yet.\nAdd a comment directive like {$PLOT t, y} or press F7 for a Parametric Sweep.");
        _plotView.Text = sb.ToString();
    }

    private void OpenFluidLookupDialog()
    {
        var d = new Dialog(" Fluid Property Lookup (70+ Fluids) ", 58, 13);
        var fField = new TextField("Water") { X = 16, Y = 1, Width = 36 };
        var a1Field = new TextField("T=500") { X = 16, Y = 3, Width = 36 };
        var a2Field = new TextField("P=8000") { X = 16, Y = 5, Width = 36 };
        d.Add(new Label("Fluid:") { X = 2, Y = 1 }, fField,
              new Label("State Arg 1:") { X = 2, Y = 3 }, a1Field,
              new Label("State Arg 2:") { X = 2, Y = 5 }, a2Field);

        var runBtn = new Button("Lookup", true);
        runBtn.Clicked += () =>
        {
            try
            {
                var us = _lastResult?.UnitSystem ?? new LibreSolvE.Core.Units.UnitSystemConfig();
                var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in new[] { a1Field.Text.ToString(), a2Field.Text.ToString() })
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    int eq = raw.IndexOf('=');
                    if (eq > 0 && double.TryParse(raw[(eq + 1)..].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                        named[raw[..eq].Trim()] = v;
                }
                var snap = ThermophysicalProperties.GetFullStateSnapshot(fField.Text.ToString()!.Trim(), named, us);
                string msg = $"{snap.Fluid} ({snap.Phase})\nT={snap.T:G7} {us.TemperatureUnit}, P={snap.P:G7} {us.PressureUnit}\nh={snap.H:G7}, u={snap.U:G7}, s={snap.S:G7}\nv={snap.V:G7}, rho={snap.Density:G7}\nCp={snap.Cp:G6}, Cv={snap.Cv:G6}, gamma={snap.IsentropicExponent:G5}, Z={snap.CompressibilityFactor:G5}\nmu={snap.Viscosity:E3}, k={snap.Conductivity:G5}, Pr={snap.Prandtl:G5}";
                Application.RequestStop();
                MessageBox.Query($" {snap.Fluid} State ", msg, "OK");
            }
            catch (Exception ex) { MessageBox.ErrorQuery("Property Error", ex.Message, "OK"); }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn); d.AddButton(cancelBtn);
        Application.Run(d);
    }

    private void OpenBuckinghamPiDialog()
    {
        var d = new Dialog(" Buckingham Pi Dimensional Analyzer ", 68, 12);
        var vField = new TextField("F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2]") { X = 14, Y = 1, Width = 48 };
        var rField = new TextField("rho, V, D") { X = 14, Y = 3, Width = 48 };
        d.Add(new Label("Variables:") { X = 2, Y = 1 }, vField,
              new Label("Repeating:") { X = 2, Y = 3 }, rField);

        var runBtn = new Button("Compute Pi", true);
        runBtn.Clicked += () =>
        {
            try
            {
                string repRaw = rField.Text.ToString() ?? "";
                var rep = string.IsNullOrWhiteSpace(repRaw) ? null : repRaw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var pi = LibreSolvE.Core.Units.BuckinghamPiEngine.AnalyzeFromSpec(vField.Text.ToString() ?? "", rep);
                var sb = new StringBuilder();
                sb.AppendLine($"n={pi.VariableCount}, r={pi.DimensionalRank} ({string.Join(",", pi.ActiveDimensions)}) => p={pi.PiGroupCount}");
                sb.AppendLine($"Repeating: {string.Join(", ", pi.RepeatingVariables)}");
                sb.AppendLine($"Relation:  {pi.FunctionalRelation}\n");
                foreach (var g in pi.PiGroups)
                    sb.AppendLine($"  {g.Symbol} = {g.UnicodeFormula}  [{g.RecognizedName ?? "-"}]");
                _unitsView.Text = sb.ToString();
                Application.RequestStop();
                MessageBox.Query(" Buckingham Pi Result ", sb.ToString(), "OK");
            }
            catch (Exception ex) { MessageBox.ErrorQuery("Buckingham Pi Error", ex.Message, "OK"); }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn); d.AddButton(cancelBtn);
        Application.Run(d);
    }

    private void OpenParametricDialog()
    {
        var d = new Dialog(" Parametric Sweep ", 54, 13);
        var vField = new TextField("P_boiler") { X = 18, Y = 1, Width = 28 };
        var sField = new TextField("2000") { X = 18, Y = 3, Width = 28 };
        var eField = new TextField("12000") { X = 18, Y = 5, Width = 28 };
        var nField = new TextField("11") { X = 18, Y = 7, Width = 28 };
        d.Add(new Label("Variable:") { X = 2, Y = 1 }, vField,
              new Label("Start:") { X = 2, Y = 3 }, sField,
              new Label("End:") { X = 2, Y = 5 }, eField,
              new Label("Steps:") { X = 2, Y = 7 }, nField);

        var runBtn = new Button("Run Sweep", true);
        runBtn.Clicked += () =>
        {
            if (double.TryParse(sField.Text.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double s) &&
                double.TryParse(eField.Text.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double e) &&
                int.TryParse(nField.Text.ToString(), out int steps))
            {
                var sw = LseEngine.RunParametricSweep(_editor.Text.ToString() ?? "",
                    new ParametricSweepSpec(vField.Text.ToString()!.Trim(), s, e, Math.Max(2, steps)));
                RenderTables(_lastResult, sw);
                RenderPlots(_lastResult, sw);
                UpdateBanner($" ✓ Parametric sweep complete: {sw.ConvergedRuns}/{sw.TotalRuns} converged (see Tables & Plot tabs) ");
                Application.RequestStop();
            }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn);
        d.AddButton(cancelBtn);
        Application.Run(d);
    }

    private void OpenOptimizeDialog()
    {
        var d = new Dialog(" 1D Min/Max Optimization ", 56, 14);
        var objF = new TextField("eta_thermal") { X = 20, Y = 1, Width = 28 };
        var decF = new TextField("P_boiler") { X = 20, Y = 3, Width = 28 };
        var loF = new TextField("1000") { X = 20, Y = 5, Width = 28 };
        var hiF = new TextField("15000") { X = 20, Y = 7, Width = 28 };
        var maxCb = new CheckBox("Maximize (unchecked = Minimize)", true) { X = 2, Y = 9 };
        d.Add(new Label("Objective Var:") { X = 2, Y = 1 }, objF,
              new Label("Decision Var:") { X = 2, Y = 3 }, decF,
              new Label("Lower Bound:") { X = 2, Y = 5 }, loF,
              new Label("Upper Bound:") { X = 2, Y = 7 }, hiF, maxCb);

        var runBtn = new Button("Optimize", true);
        runBtn.Clicked += () =>
        {
            if (double.TryParse(loF.Text.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double lo) &&
                double.TryParse(hiF.Text.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double hi))
            {
                var opt = LseEngine.RunOptimization1D(_editor.Text.ToString() ?? "",
                    objF.Text.ToString()!.Trim(), decF.Text.ToString()!.Trim(), lo, hi, maxCb.Checked);
                Application.RequestStop();
                string decStr = string.Join(", ", opt.OptimalDecisionVariables.Select(k => $"{k.Key} = {k.Value:G8}"));
                MessageBox.Query("Optimization Result",
                    $"{(opt.IsMaximize ? "Max" : "Min")} {opt.ObjectiveVariable} = {opt.OptimalObjective:G8}\nAt {decStr}\nEvaluations: {opt.Evaluations}", "OK");
            }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn);
        d.AddButton(cancelBtn);
        Application.Run(d);
    }

    private void OpenFileDialog()
    {
        var dlg = new OpenDialog("Open Model (.ees / .eez / .lse / .ris)", "Select an equation file");
        Application.Run(dlg);
        if (!dlg.Canceled && dlg.FilePath != null && File.Exists(dlg.FilePath.ToString()))
        {
            LoadFile(dlg.FilePath.ToString()!);
            SolveCurrent();
        }
    }

    private void ImportRisDialog()
    {
        var dlg = new OpenDialog("Import EngineeringSuite (.ris)", "Convert .ris to canonical EES");
        Application.Run(dlg);
        if (!dlg.Canceled && dlg.FilePath != null && File.Exists(dlg.FilePath.ToString()))
        {
            string converted = RisConverter.ConvertToEes(File.ReadAllText(dlg.FilePath.ToString()!));
            _editor.Text = converted;
            _currentFile = null;
            _currentEnvelope = null;
            UpdateBanner($" Imported & converted {Path.GetFileName(dlg.FilePath.ToString())} to canonical EES ");
        }
    }

    private void SaveCurrentFile()
    {
        if (string.IsNullOrEmpty(_currentFile))
        {
            var dlg = new SaveDialog("Save Model", "Save as .lse, .ees, or .eez");
            Application.Run(dlg);
            if (dlg.Canceled || dlg.FilePath == null) return;
            _currentFile = dlg.FilePath.ToString();
        }
        string eqs = _editor.Text.ToString() ?? "";
        if (_currentEnvelope != null && (_currentFile!.EndsWith(".ees", StringComparison.OrdinalIgnoreCase) || _currentFile.EndsWith(".eez", StringComparison.OrdinalIgnoreCase)))
        {
            _currentEnvelope.EquationsText = eqs;
            EesFileCodec.Save(_currentEnvelope, _currentFile);
        }
        else if (_currentFile!.EndsWith(".eez", StringComparison.OrdinalIgnoreCase))
        {
            _currentEnvelope = EesFileCodec.CreateBinaryEnvelope(eqs, compressed: true);
            EesFileCodec.Save(_currentEnvelope, _currentFile);
        }
        else
        {
            File.WriteAllText(_currentFile!, eqs);
        }
        UpdateBanner($" Saved {Path.GetFileName(_currentFile)} ");
        RefreshFileList();
    }

    private void ShowHelp()
    {
        MessageBox.Query("LibreSolvE TUI Shortcuts & EES Rules",
            "F2  : Solve current model\n" +
            "F5  : Static dimensional unit check\n" +
            "F7  : Parametric sweep + Braille plot\n" +
            "F8  : 1D Min/Max Optimization\n" +
            "^S  : Save   |   ^Q : Quit\n\n" +
            "Canonical EES Rules:\n" +
            "• Comments: { ... } (nestable) or \" ... \"\n" +
            "• Main scope uses '=' (':=' only in FUNCTION/PROCEDURE)\n" +
            "• Units: T = 50 [C], CONVERT(ft^2/s^2, Btu/lbm)\n" +
            "• Properties: Enthalpy(Water, T=500, P=8000)\n" +
            "• Superset comments: {$PLOT x, y}, {$GUESS x=1}", "OK");
    }

    private void UpdateBanner(string text) => _kpiBanner.Text = text;

    private static string BuildReferenceText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Pure-Managed Thermophysical Fluids & Materials ===");
        sb.AppendLine(string.Join(", ", ThermophysicalProperties.SupportedFluids));
        sb.AppendLine("\nExample Calls:");
        sb.AppendLine("  h = Enthalpy(Water, T=500, P=8000)");
        sb.AppendLine("  v = Volume(R134a, T=50, P=700)");
        sb.AppendLine("  w = HumRat(AirH2O, T=25, P=101.325, R=0.5)");
        sb.AppendLine("  T_sat = T_sat(Water, P=101.325)");
        sb.AppendLine("\n=== Built-in EES Functions ===");
        var reg = new FunctionRegistry();
        foreach (var grp in reg.GetAllFunctions().GroupBy(f => f.Category).OrderBy(g => g.Key))
            sb.AppendLine($"  {grp.Key,-12}: {string.Join(", ", grp.Select(f => f.Name).OrderBy(n => n))}");
        return sb.ToString();
    }

    private const string RankineTemplate = @"
{ Steam Rankine Power Cycle (IAPWS-IF97) }
$UnitSystem SI C kPa kJ mass

P_boiler = 8000 [kPa]
T_boiler = 500 [C]
P_cond = 10 [kPa]
eta_turb = 0.88
eta_pump = 0.85

h_1 = Enthalpy(Water, P=P_cond, x=0)
v_1 = Volume(Water, P=P_cond, x=0)
w_pump = v_1 * (P_boiler - P_cond) / eta_pump
h_2 = h_1 + w_pump

h_3 = Enthalpy(Water, T=T_boiler, P=P_boiler)
s_3 = Entropy(Water, T=T_boiler, P=P_boiler)
h_4s = Enthalpy(Water, P=P_cond, s=s_3)
w_turb = eta_turb * (h_3 - h_4s)
h_4 = h_3 - w_turb
x_4 = Quality(Water, P=P_cond, h=h_4)

eta_thermal = (w_turb - w_pump) / (h_3 - h_2)
";

    private const string R134aTemplate = @"
{ R134a Throttling Valve (EES Manual Ch. 1) }
$UnitSystem SI C kPa kJ mass
T1 = 50 [C]; P1 = 700 [kPa]; Vel1 = 15 [m/s]; A1 = 0.0110 [m^2]
P2 = 300 [kPa]; A2 = A1
m1 = A1 * Vel1 / v1; m2 = A2 * Vel2 / v2; m1 = m2
h1 + (Vel1^2 / 2) * CONVERT(m^2/s^2, kJ/kg) = h2 + (Vel2^2 / 2) * CONVERT(m^2/s^2, kJ/kg)
v1 = Volume(R134a, T=T1, P=P1); h1 = Enthalpy(R134a, T=T1, P=P1)
v2 = Volume(R134a, T=T2, P=P2); h2 = Enthalpy(R134a, T=T2, P=P2)
{$GUESS T2=45, Vel2=35}
";

    private const string FinPdeTemplate = @"
{ 1D Fin Heat Conduction PDE via DUPLICATE }
L = 0.1 [m]; k = 200 [W/m-K]; h_c = 50 [W/m^2-K]; P_p = 0.04 [m]; A_c = 0.0001 [m^2]
T_base = 100 [C]; T_inf = 25 [C]
N = 10; dx = L / (N - 1); m2 = h_c * P_p / (k * A_c)
T[1] = T_base
(T[N] - T[N-1]) / dx = 0
DUPLICATE i = 2, N-1
    (T[i-1] - 2*T[i] + T[i+1]) / dx^2 - m2 * (T[i] - T_inf) = 0
END
T_avg = SUM(T[1..N]) / N
";

    private const string LorenzTemplate = @"
{ Lorenz Chaotic Attractor (Coupled RK45 ODE) }
$IntegralAutoStep Vary=1 Min=100 Max=8000 Reduce=1e-5 Increase=1e-7
sigma = 10; rho = 28; beta = 8/3
dx_dt = sigma * (y - x)
dy_dt = x * (rho - z) - y
dz_dt = x * y - beta * z
x = 1 + Integral(dx_dt, t, 0, 20)
y = 1 + Integral(dy_dt, t, 0, 20)
z = 1 + Integral(dz_dt, t, 0, 20)
$IntegralTable t, x, y, z
{$PLOT x, z WITH TITLE ""Lorenz Attractor (X-Z)"" XLABEL ""X"" YLABEL ""Z""}
";

    private const string PsychroTemplate = @"
{ Psychrometrics Moist Air Analysis }
$UnitSystem SI C kPa kJ mass
P_atm = 101.325 [kPa]; T_db = 30 [C]; RH = 0.60
w = HumRat(AirH2O, T=T_db, P=P_atm, R=RH)
T_dp = DewPoint(AirH2O, T=T_db, P=P_atm, R=RH)
T_wb = WetBulb(AirH2O, T=T_db, P=P_atm, R=RH)
h_air = Enthalpy(AirH2O, T=T_db, P=P_atm, R=RH)
";
}
