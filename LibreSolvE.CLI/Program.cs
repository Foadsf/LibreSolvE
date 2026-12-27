// LibreSolvE.CLI/Program.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using Spectre.Console;

namespace LibreSolvE.CLI;

public enum PlotFormat { SVG, PNG, PDF }

internal static class Program
{
    private const string AppVersion = "2.0.0";

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintUsage();
            return 0;
        }
        if (args.Contains("--version") || args.Contains("-v"))
        {
            Console.WriteLine($"LibreSolvE CLI (lse) v{AppVersion} - Canonical EES-Compatible Superset Engine");
            return 0;
        }

        string cmd = args[0].ToLowerInvariant();
        if (cmd == "import-ris") return RunImportRis(args.Skip(1).ToArray());
        if (cmd == "info") return RunInfo(args.Skip(1).ToArray());
        if (cmd == "bench") return RunBenchmark(args.Skip(1).ToArray());
        if (cmd == "pi" || cmd == "buckingham") return RunBuckinghamPi(args.Skip(1).ToArray());
        if (cmd == "prop" || cmd == "props") return RunPropLookup(args.Skip(1).ToArray());
        if (cmd == "fit" || cmd == "curvefit") return RunCurveFit(args.Skip(1).ToArray());

        return RunSolve(args);
    }

    private static int RunSolve(string[] args)
    {
        string? inputFile = null;
        string? plotDir = null;
        string? csvOut = null;
        string? reportHtmlOut = null;
        string? paramSpec = null;
        string? uncSpec = null;
        string? optSpec = null;
        bool optMaximize = false;
        bool quiet = false;
        bool jsonOut = false;
        bool showBlocks = false;
        bool showFormatted = false;
        bool strictUnits = false;
        bool autoUnits = false;
        var solverSettings = new SolverSettings();

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-i" or "--input" when i + 1 < args.Length:
                    inputFile = args[++i]; break;
                case "-q" or "--quiet":
                    quiet = true; break;
                case "--json":
                    jsonOut = true; break;
                case "--blocks":
                    showBlocks = true; break;
                case "--formatted":
                    showFormatted = true; break;
                case "--strict-units":
                    strictUnits = true; break;
                case "--auto-units":
                    autoUnits = true; break;
                case "--plot-dir" when i + 1 < args.Length:
                    plotDir = args[++i]; break;
                case "--export-csv" when i + 1 < args.Length:
                    csvOut = args[++i]; break;
                case "--report" when i + 1 < args.Length:
                    reportHtmlOut = args[++i]; break;
                case "--solver" when i + 1 < args.Length:
                {
                    string s = args[++i].ToLowerInvariant();
                    solverSettings.SolverType = s switch
                    {
                        "neldermead" or "nm" => SolverType.NelderMead,
                        "levenbergmarquardt" or "lm" => SolverType.LevenbergMarquardt,
                        _ => SolverType.HybridNewton
                    };
                    break;
                }
                case "--tol" when i + 1 < args.Length:
                    if (double.TryParse(args[++i], NumberStyles.Any, CultureInfo.InvariantCulture, out double tol))
                        solverSettings.Tolerance = tol;
                    break;
                case "--max-iter" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int mi)) solverSettings.MaxIterations = mi;
                    break;
                case "--guess" when i + 1 < args.Length:
                    foreach (var pair in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = pair.Split('=', 2);
                        if (kv.Length == 2 && double.TryParse(kv[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double gv))
                            solverSettings.SetGuessValue(kv[0].Trim(), gv);
                    }
                    break;
                case "--parametric" when i + 1 < args.Length:
                    paramSpec = args[++i]; break;
                case "--uncertainty" when i + 1 < args.Length:
                    uncSpec = args[++i]; break;
                case "--maximize" when i + 1 < args.Length:
                    optSpec = args[++i]; optMaximize = true; break;
                case "--minimize" when i + 1 < args.Length:
                    optSpec = args[++i]; optMaximize = false; break;
                default:
                    if (!a.StartsWith('-') && inputFile == null)
                        inputFile = a;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(inputFile))
        {
            Console.Error.WriteLine("Error: no input .lse/.ees file specified. Use `lse -i <file>` or `lse <file>`.");
            return 1;
        }
        if (!File.Exists(inputFile))
        {
            Console.Error.WriteLine($"Error: file not found: '{inputFile}'.");
            return 1;
        }

        string source = File.ReadAllText(inputFile);
        if (inputFile.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
        {
            source = RisConverter.ConvertToEes(source);
            if (!quiet && !jsonOut)
                AnsiConsole.MarkupLine("[yellow]Note:[/] Converted EngineeringSuite `.ris` input canonically to EES syntax.");
        }

        var options = new LseRunOptions
        {
            SolverSettings = solverSettings,
            BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(inputFile)),
            FailOnUnitMismatch = strictUnits,
            AutoUnits = autoUnits
        };

        var result = LseEngine.Run(source, options);

        // Optional CLI Parametric Sweep
        ParametricTableResult? cliSweep = null;
        if (!string.IsNullOrEmpty(paramSpec) && result.ParseSucceeded)
        {
            if (TryParseParamSpec(paramSpec, out var spec))
                cliSweep = LseEngine.RunParametricSweep(source, spec, options);
            else
            {
                Console.Error.WriteLine($"Invalid --parametric format '{paramSpec}'. Expected Var=start..end:steps");
                return 2;
            }
        }

        // Optional CLI Uncertainty Propagation
        UncertaintyResult? cliUnc = null;
        if (!string.IsNullOrEmpty(uncSpec) && result.Succeeded)
        {
            var colon = uncSpec.Split(':', 2);
            if (colon.Length == 2)
            {
                var uncs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in colon[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = kv.Split('=', 2);
                    if (p.Length == 2 && double.TryParse(p[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double uv))
                        uncs[p[0].Trim()] = uv;
                }
                cliUnc = LseEngine.RunUncertaintyAnalysis(source, colon[0].Trim(), uncs, options);
            }
        }

        // Optional CLI 1D or Multi-Variable N-D Optimization (`Obj:x=0..10` or `Obj:x=0..10,y=0..5`)
        OptimizationResult? cliOpt = null;
        if (!string.IsNullOrEmpty(optSpec) && result.ParseSucceeded)
        {
            var colon = optSpec.Split(':', 2);
            if (colon.Length == 2)
            {
                var bounds = new List<(string Variable, double Lower, double Upper)>();
                foreach (var part in colon[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (TryParseParamSpec(part.Trim(), out var os))
                        bounds.Add((os.Variable, os.Start, os.End));
                }
                if (bounds.Count == 1)
                    cliOpt = LseEngine.RunOptimization1D(source, colon[0].Trim(), bounds[0].Variable, bounds[0].Lower, bounds[0].Upper, optMaximize, options);
                else if (bounds.Count > 1)
                    cliOpt = LseEngine.RunOptimizationND(source, colon[0].Trim(), bounds, optMaximize, options);
            }
        }

        // Export standalone HTML Engineering Report if requested
        if (!string.IsNullOrEmpty(reportHtmlOut))
        {
            string html = EngineeringReportGenerator.GenerateHtmlReport(Path.GetFileName(inputFile), source, result);
            File.WriteAllText(reportHtmlOut, html);
        }

        // Export SVG plots if requested or if plots were generated with --plot-dir
        if (!string.IsNullOrEmpty(plotDir) && result.Plots.Count > 0)
        {
            Directory.CreateDirectory(plotDir);
            for (int pIdx = 0; pIdx < result.Plots.Count; pIdx++)
            {
                string fname = Path.Combine(plotDir, $"plot_{pIdx + 1}.svg");
                PlotExporter.ExportToFormat(result.Plots[pIdx], fname, PlotFormat.SVG);
            }
        }

        // Export CSV if requested
        if (!string.IsNullOrEmpty(csvOut))
        {
            if (cliSweep != null)
                File.WriteAllText(csvOut, cliSweep.ToCsv());
            else if (result.IntegralTable.Count > 0)
                File.WriteAllText(csvOut, IntegralTableToCsv(result.IntegralTable));
            else if (result.Store != null)
                File.WriteAllText(csvOut, VariablesToCsv(result.Store));
        }

        // JSON machine-readable output
        if (jsonOut)
        {
            var payload = new
            {
                file = Path.GetFileName(inputFile),
                succeeded = result.Succeeded,
                parseSucceeded = result.ParseSucceeded,
                solveSucceeded = result.SolveSucceeded,
                elapsedMs = Math.Round(result.ElapsedMs, 3),
                unitSystem = result.UnitSystem.ToString(),
                failureMessage = result.FailureMessage,
                variables = result.Store?.GetAllVariableNames()
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(k => k, k => new
                    {
                        value = result.Store.GetVariable(k),
                        unit = result.Store.GetUnit(k),
                        source = result.Store.IsUserExplicitlySet(k) ? "Explicit" : "Solved"
                    }),
                blocks = result.SolveReport?.Blocks,
                pdeInfo = result.PdeInfo,
                autoUnitsApplied = result.AutoUnitsApplied,
                buckinghamPi = result.BuckinghamPiResults.Select(pi => new
                {
                    rank = pi.DimensionalRank,
                    repeating = pi.RepeatingVariables,
                    functionalRelation = pi.FunctionalRelation,
                    groups = pi.PiGroups.Select(g => new
                    {
                        g.Symbol,
                        g.RecognizedName,
                        g.Formula,
                        g.UnicodeFormula,
                        g.NumericalValue,
                        g.IsVerifiedDimensionless
                    })
                }),
                maxResidual = result.SolveReport?.MaxResidual ?? 0.0,
                unitCheckConsistent = result.UnitReport?.IsConsistent ?? true,
                unitIssues = result.UnitReport?.Issues,
                integralRows = result.IntegralTable.Values.FirstOrDefault()?.Count ?? 0,
                parametric = cliSweep,
                uncertainty = cliUnc,
                optimization = cliOpt
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return result.Succeeded ? 0 : 1;
        }

        if (quiet)
        {
            if (!result.Succeeded)
                Console.Error.WriteLine($"FAIL: {result.FailureMessage}");
            return result.Succeeded ? 0 : 1;
        }

        RenderRichOutput(inputFile, result, showBlocks, showFormatted, cliSweep, cliUnc, cliOpt, plotDir);
        return result.Succeeded ? 0 : 1;
    }

    private static void RenderRichOutput(
        string filePath,
        LseExecutionResult result,
        bool showBlocks,
        bool showFormatted,
        ParametricTableResult? sweep,
        UncertaintyResult? unc,
        OptimizationResult? opt,
        string? plotDir)
    {
        var rule = new Rule($"[bold cyan]LibreSolvE v{AppVersion}[/] [grey]•[/] [white]{Markup.Escape(Path.GetFileName(filePath))}[/]")
            .LeftJustified().RuleStyle("deepskyblue4");
        AnsiConsole.Write(rule);

        if (!result.Succeeded)
        {
            AnsiConsole.MarkupLine($"[bold red]✗ {(result.ParseSucceeded ? "SOLVE FAILED" : "SYNTAX ERROR")}[/] [grey]({result.ElapsedMs:F2} ms)[/]");
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(result.FailureMessage ?? "Unknown error")}[/]");
            return;
        }

        // KPI Summary Bar
        int blocks = result.SolveReport?.BlockCount ?? 0;
        int maxBlk = result.SolveReport?.MaxBlockSize ?? 0;
        double maxRes = result.SolveReport?.MaxResidual ?? 0.0;
        string unitBadge = result.UnitReport is null || result.UnitReport.IsConsistent
            ? $"[green]Units OK ({result.UnitReport?.EquationsChecked ?? 0} eqns)[/]"
            : $"[yellow]{result.UnitReport.Issues.Count} Unit Warning(s)[/]";

        AnsiConsole.MarkupLine(
            $"[bold green]✓ SOLVED[/] in [cyan]{result.ElapsedMs:F2} ms[/]  [grey]|[/]  " +
            $"Blocks: [white]{blocks}[/] (max {maxBlk})  [grey]|[/]  " +
            $"Max Residual: [white]{maxRes:E2}[/]  [grey]|[/]  " +
            $"System: [white]{Markup.Escape(result.UnitSystem.ToString())}[/]  [grey]|[/]  {unitBadge}");

        if (result.PdeInfo != null)
        {
            string kind = result.PdeInfo.IsTransient ? "Transient MOL (BDF2)" : "Steady Elliptic/BVP";
            string grid = string.Join("x", result.PdeInfo.GridCounts);
            AnsiConsole.MarkupLine(
                $"[bold magenta]PDE[/] {result.PdeInfo.Dimensions}D {kind}  [grey]|[/]  " +
                $"Fields: [white]{Markup.Escape(string.Join(", ", result.PdeInfo.Fields))}[/]  [grey]|[/]  " +
                $"Grid: [white]{grid}[/]  [grey]|[/]  Lowered Eqs: [white]{result.PdeInfo.LoweredEquationCount}[/]");
        }

        if (showFormatted && result.FormattedEquations.Count > 0)
        {
            var fmtPanel = new Panel(Markup.Escape(string.Join("\n", result.FormattedEquations)))
                .Header("[bold cyan]Formatted Equations[/]")
                .Border(BoxBorder.Rounded)
                .BorderColor(Color.DeepSkyBlue4);
            AnsiConsole.Write(fmtPanel);
        }

        // Solution table
        if (result.Store != null)
        {
            var tbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.SlateBlue3);
            tbl.AddColumn("[bold cyan]Variable[/]");
            tbl.AddColumn(new TableColumn("[bold cyan]Value[/]").RightAligned());
            tbl.AddColumn("[bold cyan]Units[/]");
            tbl.AddColumn("[bold cyan]Source[/]");

            foreach (var name in result.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                double val = result.Store.GetVariable(name);
                string unit = result.Store.GetUnit(name);
                string src = result.Store.IsUserExplicitlySet(name) ? "[grey]Explicit[/]" : "[green]Solved[/]";
                tbl.AddRow(
                    Markup.Escape(name),
                    val.ToString("G10", CultureInfo.InvariantCulture),
                    string.IsNullOrEmpty(unit) ? "[grey]-[/]" : $"[cyan][[{Markup.Escape(unit)}]][/]",
                    src);
            }
            foreach (var kvp in result.Store.GetAllStringVariables().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                tbl.AddRow(Markup.Escape(kvp.Key), $"'{Markup.Escape(kvp.Value)}'", "[grey]-[/]", "[blue]String[/]");
            }
            AnsiConsole.Write(tbl);
        }

        // Unit warnings & errors
        if (result.UnitReport != null && !result.UnitReport.IsConsistent)
        {
            var uTbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.Yellow);
            uTbl.AddColumn("[yellow]Line[/]").AddColumn("[yellow]Severity[/]").AddColumn("[yellow]Dimensional Issue[/]");
            foreach (var iss in result.UnitReport.Issues)
                uTbl.AddRow(iss.Line.ToString(), iss.Severity.ToString(), Markup.Escape(iss.Message));
            AnsiConsole.Write(uTbl);
        }

        // Buckingham Pi Dimensional Analysis tables
        foreach (var pi in result.BuckinghamPiResults)
            RenderBuckinghamPi(pi);

        // Tarjan SCC Block Diagnostics
        if (showBlocks && result.SolveReport != null && result.SolveReport.Blocks.Count > 0)
        {
            var bTbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.Cyan3);
            bTbl.AddColumn("#").AddColumn("Size").AddColumn("Method").AddColumn("Iter").AddColumn("Residual").AddColumn("Variables");
            foreach (var b in result.SolveReport.Blocks)
                bTbl.AddRow(b.BlockIndex.ToString(), b.Size.ToString(), b.Method, b.Iterations.ToString(),
                    b.MaxResidual.ToString("E2"), Markup.Escape(string.Join(", ", b.Variables.Take(8))));
            AnsiConsole.Write(bTbl);
        }

        // Integral Table preview
        if (result.IntegralTable.Count > 0)
        {
            int rows = result.IntegralTable.Values.First().Count;
            AnsiConsole.MarkupLine($"[cyan]Integral Table:[/] {rows} points across columns: [white]{string.Join(", ", result.IntegralTable.Keys)}[/]");
        }

        // Parametric Sweep output
        var sweepsToShow = new List<ParametricTableResult>();
        if (sweep != null) sweepsToShow.Add(sweep);
        sweepsToShow.AddRange(result.ParametricTables);
        foreach (var sw in sweepsToShow)
        {
            var pTbl = new Table().Title($"[bold cyan]Parametric Sweep: {Markup.Escape(sw.SweepVariable)} ({sw.ConvergedRuns}/{sw.TotalRuns} converged)[/]")
                .Border(TableBorder.Rounded);
            var cols = sw.Columns.Take(8).ToList();
            foreach (var c in cols) pTbl.AddColumn(Markup.Escape(c));
            foreach (var row in sw.Rows)
                pTbl.AddRow(cols.Select(c => row.TryGetValue(c, out double v) ? v.ToString("G6", CultureInfo.InvariantCulture) : "-").ToArray());
            AnsiConsole.Write(pTbl);
        }

        // Uncertainty output
        if (unc != null)
        {
            AnsiConsole.MarkupLine($"[bold cyan]Uncertainty Propagation:[/] {Markup.Escape(unc.TargetVariable)} = [white]{unc.NominalValue:G8}[/] ± [yellow]{unc.TotalUncertainty:G6}[/]");
            var uTbl = new Table().Border(TableBorder.Rounded);
            uTbl.AddColumn("Input").AddColumn("Nominal").AddColumn("±u").AddColumn("∂y/∂x").AddColumn("Contribution %");
            foreach (var c in unc.Contributions.OrderByDescending(x => x.PercentContribution))
                uTbl.AddRow(Markup.Escape(c.InputVariable), $"{c.NominalValue:G6}", $"{c.Uncertainty:G4}", $"{c.Sensitivity:G5}", $"{c.PercentContribution:F1}%");
            AnsiConsole.Write(uTbl);
        }

        // Optimization output
        if (opt != null)
        {
            string mode = opt.IsMaximize ? "Maximum" : "Minimum";
            string decs = string.Join(", ", opt.OptimalDecisionVariables.Select(k => $"{k.Key} = {k.Value:G8}"));
            AnsiConsole.MarkupLine($"[bold green]{mode} Found[/] ({opt.Evaluations} evals): {Markup.Escape(opt.ObjectiveVariable)} = [cyan]{opt.OptimalObjective:G8}[/] at [white]{Markup.Escape(decs)}[/]");
        }

        if (!string.IsNullOrEmpty(plotDir) && result.Plots.Count > 0)
            AnsiConsole.MarkupLine($"[green]Saved {result.Plots.Count} SVG plot(s) to {Markup.Escape(plotDir)}[/]");
    }

    private static int RunBuckinghamPi(string[] args)
    {
        string? specText = null;
        string? repeating = null;
        bool jsonOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--repeating" || args[i] == "-r") && i + 1 < args.Length)
                repeating = args[++i];
            else if (args[i] == "--json")
                jsonOut = true;
            else if (!args[i].StartsWith('-') && specText == null)
                specText = args[i];
        }

        if (string.IsNullOrWhiteSpace(specText))
        {
            Console.Error.WriteLine("Usage: lse pi \"F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2]\" [--repeating rho,V,D] [--json]");
            return 1;
        }

        try
        {
            var repList = string.IsNullOrWhiteSpace(repeating)
                ? null
                : repeating.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var pi = LibreSolvE.Core.Units.BuckinghamPiEngine.AnalyzeFromSpec(specText, repList);

            if (jsonOut)
            {
                var payload = new
                {
                    variableCount = pi.VariableCount,
                    dimensionalRank = pi.DimensionalRank,
                    piGroupCount = pi.PiGroupCount,
                    activeDimensions = pi.ActiveDimensions,
                    repeatingVariables = pi.RepeatingVariables,
                    functionalRelation = pi.FunctionalRelation,
                    piGroups = pi.PiGroups.Select(g => new
                    {
                        g.Symbol,
                        g.RecognizedName,
                        g.Formula,
                        g.UnicodeFormula,
                        exponents = g.Exponents.ToDictionary(k => k.Key, k => k.Value.ToString()),
                        g.NumericalValue,
                        g.IsVerifiedDimensionless
                    })
                };
                Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            RenderBuckinghamPi(pi);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static void RenderBuckinghamPi(LibreSolvE.Core.Units.BuckinghamPiResult pi)
    {
        AnsiConsole.MarkupLine(
            $"[bold magenta]Buckingham Π Theorem[/]  n={pi.VariableCount} variables, r={pi.DimensionalRank} independent dimensions " +
            $"([cyan]{string.Join(", ", pi.ActiveDimensions)}[/]) => [bold green]p = {pi.PiGroupCount} dimensionless group(s)[/]");
        AnsiConsole.MarkupLine($"  Repeating basis: [white]{Markup.Escape(string.Join(", ", pi.RepeatingVariables))}[/]");
        AnsiConsole.MarkupLine($"  Relation: [bold cyan]{Markup.Escape(pi.FunctionalRelation)}[/]");

        var pTbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.Magenta3);
        pTbl.AddColumn("[bold magenta]Group[/]").AddColumn("[bold cyan]Exact Formula[/]").AddColumn("[bold green]Recognized Number[/]").AddColumn(new TableColumn("[bold yellow]SI Value[/]").RightAligned()).AddColumn("Check");
        foreach (var g in pi.PiGroups)
        {
            pTbl.AddRow(
                Markup.Escape(g.Symbol),
                Markup.Escape(g.UnicodeFormula),
                Markup.Escape(g.RecognizedName ?? "-"),
                g.NumericalValue.HasValue ? g.NumericalValue.Value.ToString("G8", CultureInfo.InvariantCulture) : "-",
                g.IsVerifiedDimensionless ? "[green]dim=1[/]" : "[red]FAIL[/]");
        }
        AnsiConsole.Write(pTbl);
    }

    private static int RunImportRis(string[] args)
    {
        if (args.Length == 0 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: lse import-ris <input.ris> [-o <output.lse>]");
            return 1;
        }
        string converted = RisConverter.ConvertToEes(File.ReadAllText(args[0]));
        int outIdx = Array.IndexOf(args, "-o");
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            File.WriteAllText(args[outIdx + 1], converted);
            Console.WriteLine($"Converted '{args[0]}' -> '{args[outIdx + 1]}'");
        }
        else
        {
            Console.WriteLine(converted);
        }
        return 0;
    }

    private static int RunCurveFit(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: lse fit \"1,2,3,4,5\" \"2.1,3.9,8.2,15.8,25.2\" [linear|poly2|poly3|exp|power|log]");
            return 1;
        }
        try
        {
            var xs = args[0].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var ys = args[1].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            string model = args.Length >= 3 ? args[2] : "poly2";
            var fit = CurveFitter.Fit(xs, ys, model);
            AnsiConsole.MarkupLine($"[bold cyan]Curve Fit ({Markup.Escape(fit.ModelName)})[/]");
            AnsiConsole.MarkupLine($"  Equation : [bold green]{Markup.Escape(fit.Equation)}[/]");
            AnsiConsole.MarkupLine($"  R^2      : [white]{fit.RSquared:F6}[/]  |  RMSE : [white]{fit.Rmse:E4}[/]");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunPropLookup(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: lse prop <Fluid> <Prop1=Val1> [<Prop2=Val2>] [--units \"SI C kPa kJ mass\"] [--json]");
            return 1;
        }

        string fluid = args[0];
        var units = new LibreSolvE.Core.Units.UnitSystemConfig();
        var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        bool jsonOut = false;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--json") { jsonOut = true; continue; }
            if (args[i] == "--units" && i + 1 < args.Length) { units.ApplyDirective("$UnitSystem " + args[++i]); continue; }
            int eq = args[i].IndexOf('=');
            if (eq > 0 && double.TryParse(args[i][(eq + 1)..], NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                named[args[i][..eq].Trim()] = v;
        }

        try
        {
            var snap = ThermophysicalProperties.GetFullStateSnapshot(fluid, named, units);
            if (jsonOut)
            {
                Console.WriteLine(JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            string mBase = units.MassBasis == "molar" ? (units.IsSI ? "kmol" : "lbmol") : (units.IsSI ? "kg" : "lbm");
            string eUnit = units.EnergyUnit;
            string tUnit = units.TemperatureUnit;
            string pUnit = units.PressureUnit;
            string lUnit = units.IsSI ? "m" : "ft";

            AnsiConsole.MarkupLine($"[bold cyan]{Markup.Escape(snap.Fluid)}[/] [grey]({Markup.Escape(snap.Category)})[/]  |  Phase: [bold green]{Markup.Escape(snap.Phase)}[/]  |  System: [white]{units}[/]");
            var tbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.DeepSkyBlue4);
            tbl.AddColumn("[cyan]Property[/]").AddColumn(new TableColumn("[white]Value[/]").RightAligned()).AddColumn("[grey]Unit[/]");
            tbl.AddRow("Temperature (T)", $"{snap.T:G8}", tUnit);
            tbl.AddRow("Pressure (P)", $"{snap.P:G8}", pUnit);
            tbl.AddRow("Specific Volume (v)", $"{snap.V:G8}", $"{lUnit}^3/{mBase}");
            tbl.AddRow("Density (rho)", $"{snap.Density:G8}", $"{mBase}/{lUnit}^3");
            tbl.AddRow("Enthalpy (h)", $"{snap.H:G8}", $"{eUnit}/{mBase}");
            tbl.AddRow("Internal Energy (u)", $"{snap.U:G8}", $"{eUnit}/{mBase}");
            tbl.AddRow("Entropy (s)", $"{snap.S:G8}", $"{eUnit}/{mBase}-{tUnit}");
            tbl.AddRow("Cp / Specheat", $"{snap.Cp:G8}", $"{eUnit}/{mBase}-{tUnit}");
            tbl.AddRow("Cv", $"{snap.Cv:G8}", $"{eUnit}/{mBase}-{tUnit}");
            tbl.AddRow("Isentropic Exp (gamma)", $"{snap.IsentropicExponent:G6}", "-");
            tbl.AddRow("Compressibility (Z)", $"{snap.CompressibilityFactor:G6}", "-");
            tbl.AddRow("Sound Speed (w)", $"{snap.SoundSpeed:G7}", "m/s");
            tbl.AddRow("Dynamic Viscosity (mu)", $"{snap.Viscosity:E4}", "Pa-s");
            tbl.AddRow("Kinematic Viscosity (nu)", $"{snap.KinematicViscosity:E4}", "m^2/s");
            tbl.AddRow("Thermal Cond. (k)", $"{snap.Conductivity:G6}", "W/m-K");
            tbl.AddRow("Thermal Diff. (alpha)", $"{snap.ThermalDiffusivity:E4}", "m^2/s");
            tbl.AddRow("Prandtl Number (Pr)", $"{snap.Prandtl:G6}", "-");
            if (snap.SurfaceTension > 0) tbl.AddRow("Surface Tension (sigma)", $"{snap.SurfaceTension:G6}", "N/m");
            tbl.AddRow("Vol. Expansion (beta)", $"{snap.VolExpCoef:E4}", "1/K");
            tbl.AddRow("Joule-Thomson (mu_JT)", $"{snap.JouleThomson:E4}", "K/Pa");
            AnsiConsole.Write(tbl);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunInfo(string[] args)
    {
        string topic = args.Length > 0 ? args[0].ToLowerInvariant() : "fluids";
        if (topic == "fluids")
        {
            var fTbl = new Table().Title($"[bold cyan]LibreSolvE Pure-Managed Thermophysical Database ({ThermophysicalProperties.SupportedFluids.Count} Substances)[/]")
                .Border(TableBorder.Rounded).BorderColor(Color.DeepSkyBlue4);
            fTbl.AddColumn("[bold cyan]Category[/]").AddColumn("[white]Substances[/]");
            foreach (var kvp in ThermophysicalProperties.FluidCatalog)
                fTbl.AddRow(Markup.Escape(kvp.Key), Markup.Escape(string.Join(", ", kvp.Value)));
            AnsiConsole.Write(fTbl);
            AnsiConsole.MarkupLine($"\n[bold cyan]Supported Property Functions ({ThermophysicalProperties.PropertyFunctionNames.Count + 1}):[/]");
            AnsiConsole.WriteLine(string.Join(", ", ThermophysicalProperties.PropertyFunctionNames.Append("Phase$").OrderBy(n => n)));
            return 0;
        }
        if (topic == "functions")
        {
            var reg = new FunctionRegistry();
            var tbl = new Table().Border(TableBorder.Rounded);
            tbl.AddColumn("Category").AddColumn("Name").AddColumn("Signature");
            foreach (var f in reg.GetAllFunctions().OrderBy(f => f.Category).ThenBy(f => f.Name))
                tbl.AddRow(f.Category, f.Name, f.Signature);
            AnsiConsole.Write(tbl);
            return 0;
        }
        Console.Error.WriteLine("Usage: lse info [fluids|functions]");
        return 1;
    }

    private static int RunBenchmark(string[] args)
    {
        int n = args.Length > 0 && int.TryParse(args[0], out int parsed) ? parsed : 60;
        string pde = $"N = {n}\nT[1] = 100\nT[N] = 0\nDUPLICATE i = 2, N-1\n  T[i-1] - 2*T[i] + T[i+1] = 0\nEND\n";
        // Warmup
        LseEngine.Run(pde);
        var sw = Stopwatch.StartNew();
        var res = LseEngine.Run(pde);
        sw.Stop();
        AnsiConsole.MarkupLine($"[bold cyan]LibreSolvE Benchmark[/] ({n}-node coupled PDE via DUPLICATE + Tarjan/Newton):");
        AnsiConsole.MarkupLine($"  Status: {(res.Succeeded ? "[green]CONVERGED[/]" : "[red]FAILED[/]")}  |  Time: [cyan]{sw.Elapsed.TotalMilliseconds:F2} ms[/]  |  Max Residual: [white]{res.SolveReport?.MaxResidual:E2}[/]");
        return res.Succeeded ? 0 : 1;
    }

    private static bool TryParseParamSpec(string raw, out ParametricSweepSpec spec)
    {
        spec = default!;
        var eq = raw.Split('=', 2);
        if (eq.Length != 2) return false;
        string v = eq[0].Trim();
        var col = eq[1].Split(':', 2);
        var range = col[0].Split("..", 2);
        if (range.Length != 2) return false;
        if (!double.TryParse(range[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double s)) return false;
        if (!double.TryParse(range[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double e)) return false;
        int steps = col.Length == 2 && int.TryParse(col[1], out int st) ? Math.Max(2, st) : 11;
        spec = new ParametricSweepSpec(v, s, e, steps);
        return true;
    }

    private static string IntegralTableToCsv(Dictionary<string, List<double>> table)
    {
        var cols = table.Keys.ToList();
        int rows = table.Values.FirstOrDefault()?.Count ?? 0;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", cols));
        for (int r = 0; r < rows; r++)
            sb.AppendLine(string.Join(",", cols.Select(c => r < table[c].Count ? table[c][r].ToString("G10", CultureInfo.InvariantCulture) : "")));
        return sb.ToString();
    }

    private static string VariablesToCsv(VariableStore store)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Variable,Value,Units,Source");
        foreach (var k in store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"{k},{store.GetVariable(k).ToString("G10", CultureInfo.InvariantCulture)},{store.GetUnit(k)},{(store.IsUserExplicitlySet(k) ? "Explicit" : "Solved")}");
        return sb.ToString();
    }

    private static void PrintUsage()
    {
        AnsiConsole.MarkupLine($"[bold cyan]LibreSolvE CLI (lse) v{AppVersion}[/] - Canonical EES-Compatible Engineering Equation Solver\n");
        Console.WriteLine("Usage:");
        Console.WriteLine("  lse <file.lse|file.ees|file.ris> [options]");
        Console.WriteLine("  lse -i <file> [options]");
        Console.WriteLine("  lse import-ris <file.ris> [-o <output.lse>]   Convert EngineeringSuite .ris to canonical EES");
        Console.WriteLine("  lse info [fluids|functions]                   List built-in thermophysical fluids & functions");
        Console.WriteLine("  lse bench [N]                                 Benchmark Tarjan SCC + Newton solver on N-node PDE");
        Console.WriteLine("\nOptions:");
        Console.WriteLine("  --solver HybridNewton|LevenbergMarquardt|NelderMead");
        Console.WriteLine("  --guess \"x=1.5,y=2.0\"          Provide initial guesses");
        Console.WriteLine("  --blocks                       Show Tarjan SCC block decomposition & residuals");
        Console.WriteLine("  --formatted                    Show Unicode mathematical formatted equations");
        Console.WriteLine("  --strict-units                 Fail with non-zero exit if dimensional check finds mismatches");
        Console.WriteLine("  --parametric \"Var=a..b:N\"      Run N-point parametric sweep");
        Console.WriteLine("  --uncertainty \"Y:x1=u1,x2=u2\"  Run RSS uncertainty propagation");
        Console.WriteLine("  --maximize \"Y:x=lo..hi\"        Find maximum of Y over x in [lo, hi]");
        Console.WriteLine("  --minimize \"Y:x=lo..hi\"        Find minimum of Y over x in [lo, hi]");
        Console.WriteLine("  --plot-dir <dir>               Export {$PLOT ...} figures as SVG");
        Console.WriteLine("  --export-csv <file.csv>        Export solution, integral, or parametric table as CSV");
        Console.WriteLine("  --json                         Machine-readable JSON output");
        Console.WriteLine("  -q, --quiet                    Suppress console output (exit code only)");
    }
}
