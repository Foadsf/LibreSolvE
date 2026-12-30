// LibreSolvE.CLI/Program.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using Spectre.Console;

namespace LibreSolvE.CLI;

public enum PlotFormat { SVG, PNG, PDF }

internal static class Program
{
    private static readonly string AppVersion = LseEngine.Version;

    [STAThread] // for the window app on Windows
    public static int Main(string[] args)
    {
        Start start = Starter.Find();
        Face face;
        try { (face, args) = StartChoice.Choose(args, start, File.Exists); }
        catch (ArgumentException ex) { Console.Error.WriteLine($"Error: {ex.Message}"); return 2; }
        if (face == Face.TerminalApp) return OpenTerminalApp(args);
        if (face == Face.WindowApp) return OpenWindowApp(args, start);

        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            PrintUsage();
            return 0;
        }
        if (args.Contains("--version") || args.Contains("-v"))
        {
            Console.WriteLine($"LibreSolvE (lse) v{AppVersion} - Canonical EES-Compatible Superset Engine");
            return 0;
        }

        // The libraries and Default Info of the Preferences count here too. A comparison with EES has to be the same on every computer.
        bool ownPreferences = !args.Contains("--no-preferences");
        args = args.Where(a => a != "--no-preferences").ToArray();
        var libraries = new List<string>();
        while (Array.IndexOf(args, "--library") is >= 0 and var at)
        {
            if (at + 1 == args.Length || args[at + 1].Trim().Length == 0) { Console.Error.WriteLine("Error: --library needs a folder."); return 2; }
            libraries.Add(args[at + 1]);
            args = args.Where((_, i) => i != at && i != at + 1).ToArray();
        }
        if (args.Length == 0) { PrintUsage(); return 0; }
        if (ownPreferences && args[0].ToLowerInvariant() is not ("verify-ees" or "bench")) Preferences.Load().Apply();
        foreach (string folder in libraries)
        {
            try { UserlibLoader.LoadFolder(folder); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Console.Error.WriteLine($"Error: {ex.Message}"); return 2; }
        }

        string cmd = args[0].ToLowerInvariant();
        if (cmd == "import-ris") return RunImportRis(args.Skip(1).ToArray());
        if (cmd == "macro") return RunMacro(args.Skip(1).ToArray());
        if (cmd.EndsWith(".emf", StringComparison.Ordinal)) return RunMacro(args);
        if (cmd == "diagram") return DiagramCommand.Run(args.Skip(1).ToArray());
        if (cmd == "dll") return DllCommand.Run(args.Skip(1).ToArray());
        if (cmd == "print") return PrintCommand.Run(args.Skip(1).ToArray());
        if (cmd == "plots") return RunPlots(args.Skip(1).ToArray());
        if (cmd == "patch-ees") return RunPatchEes(args.Skip(1).ToArray());
        if (cmd is "convert-ees" or "import-ees" or "extract-ees") return RunConvertEes(args.Skip(1).ToArray());
        if (cmd == "export-ees") return RunExportEes(args.Skip(1).ToArray());
        if (cmd == "info") return RunInfo(args.Skip(1).ToArray());
        if (cmd == "bench") return RunBenchmark(args.Skip(1).ToArray());
        if (cmd == "pi" || cmd == "buckingham") return RunBuckinghamPi(args.Skip(1).ToArray());
        if (cmd == "prop" || cmd == "props") return RunPropLookup(args.Skip(1).ToArray());
        if (cmd == "fit" || cmd == "curvefit") return RunCurveFit(args.Skip(1).ToArray());
        if (cmd == "verify-ees") return VerifyEesCommand.Run(args.Skip(1).ToArray());
        if (cmd == "serve") return RunServe();

        return RunSolve(args);
    }

    // Each app is a method of its own that is not inlined, so that solving a file does not load the libraries of the apps.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int OpenTerminalApp(string[] args)
    {
        Starter.NeedConsole();
        if (!args.Contains("--smoke-check") && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine($"Error: the terminal app needs a terminal. {StartChoice.Window} opens the window app, and `lse <file>` solves a file.");
            return 2;
        }
        return TUI.Program.Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int OpenWindowApp(string[] args, Start start)
    {
        if (!args.Contains("--smoke-check"))
        {
            if (Starter.NoWindow() is { } reason) { Console.Error.WriteLine($"Error: {reason}"); return 2; }
            if (args.All(File.Exists) && Starter.LeaveConsole(args, start)) return 0;
        }
        try { return GUI.Program.Run(args); }
        catch (Exception ex) when ((ex as TypeInitializationException)?.InnerException is DllNotFoundException || ex is DllNotFoundException)
        {
            Console.Error.WriteLine($"Error: the window app misses a library of the system: {(ex.InnerException ?? ex).Message.Split('\n')[0]}\n{StartChoice.Terminal} opens the terminal app.");
            return 2;
        }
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
        var optAlgo = OptimizationAlgorithm.Auto;
        bool quiet = false;
        bool jsonOut = false;
        bool showBlocks = false;
        bool showFormatted = false;
        bool strictUnits = false;
        bool autoUnits = false;
        var solverSettings = new SolverSettings();
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool solveTable = false, actions = true;
        string? tableName = null;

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
                case "--set" when i + 1 < args.Length:
                    foreach (var pair in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = pair.Split('=', 2);
                        if (kv.Length != 2) { Console.Error.WriteLine($"Error: --set expects Name=value, not '{pair}'."); return 2; }
                        string name = kv[0].Trim(), text = kv[1].Trim();
                        if (name.EndsWith('$')) overrides[name] = $"'{text.Trim('\'')}'";
                        else if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double sv)) overrides[name] = sv.ToString("G17", CultureInfo.InvariantCulture);
                        else { Console.Error.WriteLine($"Error: --set {name}: '{text}' is not a number."); return 2; }
                    }
                    break;
                case "--no-files":
                    actions = false; break;
                case "--solve-table":
                    solveTable = true;
                    // The name is optional, so a following argument is one only when the input file is already known or follows.
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !File.Exists(args[i + 1])) tableName = args[++i];
                    break;
                case "--parametric" when i + 1 < args.Length:
                    paramSpec = args[++i]; break;
                case "--uncertainty" when i + 1 < args.Length:
                    uncSpec = args[++i]; break;
                case "--maximize" when i + 1 < args.Length:
                    optSpec = args[++i]; optMaximize = true; break;
                case "--minimize" when i + 1 < args.Length:
                    optSpec = args[++i]; optMaximize = false; break;
                case "--opt-algo" when i + 1 < args.Length:
                    optAlgo = args[++i].ToLowerInvariant() switch
                    {
                        "golden" or "goldensection" => OptimizationAlgorithm.GoldenSection,
                        "quadratic" or "brent" => OptimizationAlgorithm.Quadratic,
                        "direct" => OptimizationAlgorithm.Direct,
                        "neldermead" or "nm" or "simplex" => OptimizationAlgorithm.NelderMead,
                        "bfgs" or "variablemetric" or "vm" => OptimizationAlgorithm.VariableMetricBfgs,
                        "genetic" or "ga" => OptimizationAlgorithm.Genetic,
                        _ => OptimizationAlgorithm.Auto
                    };
                    break;
                case "--ode-method" when i + 1 < args.Length:
                    solverSettings.OdeMethod = args[++i].ToLowerInvariant() switch
                    {
                        "rk45" => OdeIntegrationMethod.Rk45,
                        "rk4" => OdeIntegrationMethod.Rk4,
                        "stiff" or "sdirk4" or "bdf2" => OdeIntegrationMethod.Stiff,
                        "trap" or "trapezoidal" or "richardson" => OdeIntegrationMethod.TrapezoidalRichardson,
                        _ => OdeIntegrationMethod.Auto
                    };
                    break;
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

        var loadedDoc = EesBinaryCodec.ReadFile(inputFile);
        string source = loadedDoc.IsBinarySource ? loadedDoc.ToLseSource(includeMetadataDirectives: true) : loadedDoc.EquationsText;
        if (loadedDoc.IsBinarySource && !quiet && !jsonOut)
            AnsiConsole.MarkupLine($"[cyan]Note:[/] Loaded native binary EES file (`{loadedDoc.VersionTag}`, {loadedDoc.Variables.Count} variable info record(s){(loadedDoc.WasRtfEncoded ? ", RTF decoded" : "")}).");
        else if (inputFile.EndsWith(".ris", StringComparison.OrdinalIgnoreCase) && !quiet && !jsonOut)
            AnsiConsole.MarkupLine("[yellow]Note:[/] Converted EngineeringSuite `.ris` input canonically to EES syntax.");
        // $Input asks at the terminal; without one the values come from --set.
        if (!Console.IsInputRedirected && !quiet && !jsonOut && loadedDoc.EquationsText.Contains("$Input", StringComparison.OrdinalIgnoreCase))
            foreach (var (name, prompt) in EesPreprocessor.Process(loadedDoc.EquationsText, new EesPreprocessContext { BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(inputFile)) }).InputPrompts)
                while (!overrides.ContainsKey(name))
                {
                    Console.Error.Write($"{prompt} ({name}): ");
                    if (Console.ReadLine() is not { } answer) return 1;
                    if (name.EndsWith('$')) overrides[name] = $"'{answer.Trim().Trim('\'')}'";
                    else if (double.TryParse(answer, NumberStyles.Float, CultureInfo.InvariantCulture, out double entered)) overrides[name] = entered.ToString("G17", CultureInfo.InvariantCulture);
                    else Console.Error.WriteLine($"'{answer}' is not a number.");
                }
        if (solveTable)
        {
            if (overrides.Count > 0) loadedDoc.EquationsText = ApplyVariableOverrides(loadedDoc.EquationsText, overrides);
            try
            {
                return RunSolveTable(loadedDoc, inputFile, tableName, new LseRunOptions { SolverSettings = solverSettings },
                    optSpec == null ? null : ParseOptimization(optSpec, optMaximize, optAlgo), uncSpec, csvOut, jsonOut, quiet, actions);
            }
            catch (Exception failure) when (failure is InvalidOperationException or FormatException)
            {
                Console.Error.WriteLine($"Error: {failure.Message}");
                return 1;
            }
        }

        LseRunOptions options;
        if (overrides.Count > 0) loadedDoc.EquationsText = ApplyVariableOverrides(loadedDoc.EquationsText, overrides);
        (source, options) = LseEngine.PrepareDocument(loadedDoc, inputFile, new LseRunOptions { SolverSettings = solverSettings, FailOnUnitMismatch = strictUnits, AutoUnits = autoUnits });

        // Min/Max comes first: until it has fixed the varied variables, such a model has more unknowns than equations.
        OptimizationResult? cliOpt = null;
        if (optSpec != null)
        {
            try { cliOpt = LseEngine.RunOptimization(source, ParseOptimization(optSpec, optMaximize, optAlgo), options); }
            catch (Exception failure) when (failure is InvalidOperationException or FormatException)
            {
                Console.Error.WriteLine($"Error: {failure.Message}");
                return 1;
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                var plain = LseEngine.Run(source, options);     // a syntax error is reported best by an ordinary run
                Console.Error.WriteLine($"Error: {(plain.ParseSucceeded ? failure.Message : plain.FailureMessage)}");
                return 1;
            }
            if (!cliOpt.Converged)
            {
                Console.Error.WriteLine($"Error: {cliOpt.FailureMessage}");
                return 1;
            }
        }
        var result = cliOpt?.Solution ?? LseEngine.Run(source, options);

        // What the model asks for after a solution: $Export, $SaveTable, $RunMacroAfter ...
        var session = new ModelSession(loadedDoc, inputFile, options);
        if (actions)
        {
            session.Finish(result);
            result = session.Solution!;
        }

        // Optional CLI Parametric Sweep
        ParametricTableResult? cliSweep = null;
        if (!string.IsNullOrEmpty(paramSpec) && result.ParseSucceeded)
        {
            if (TryParseParamSpec(paramSpec, out var spec))
            {
                try { cliSweep = LseEngine.RunParametricSweep(source, spec, options); }
                catch (InvalidOperationException wrong) { Console.Error.WriteLine(wrong.Message); return 2; }
            }
            else
            {
                Console.Error.WriteLine($"Invalid --parametric format '{paramSpec}'. Expected Var=start..end:steps");
                return 2;
            }
        }

        IReadOnlyList<UncertaintyResult>? cliUnc = null;
        try
        {
            if (uncSpec != null && result.Succeeded)
            {
                var (targets, inputs) = ParseUncertainty(uncSpec);
                cliUnc = LseEngine.RunUncertaintyAnalysis(source, targets, inputs, options);
            }
        }
        catch (Exception failure) when (failure is InvalidOperationException or FormatException)
        {
            Console.Error.WriteLine($"Error: {failure.Message}");
            return 1;
        }

        // A model that needs the swept variable has a table for a result, but no single solution.
        if (cliSweep is { ConvergedRuns: > 0 } && result is { ParseSucceeded: true, Succeeded: false })
        {
            if (!string.IsNullOrEmpty(csvOut)) File.WriteAllText(csvOut, cliSweep.ToCsv());
            if (jsonOut)
                Console.WriteLine(JsonSerializer.Serialize(new { file = Path.GetFileName(inputFile), succeeded = cliSweep.ConvergedRuns == cliSweep.TotalRuns, parametric = new { cliSweep.SweepVariable, cliSweep.Columns, cliSweep.Rows, cliSweep.ConvergedRuns, cliSweep.TotalRuns } },
                    new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
            else if (!quiet) RenderSweep(cliSweep);
            return cliSweep.ConvergedRuns == cliSweep.TotalRuns ? 0 : 1;
        }

        // Export standalone HTML Engineering Report if requested
        if (!string.IsNullOrEmpty(reportHtmlOut))
        {
            string html = EngineeringReportGenerator.GenerateHtmlReport(Path.GetFileName(inputFile), source, result);
            File.WriteAllText(reportHtmlOut, html);
        }

        // Export SVG plots if requested or if plots were generated with --plot-dir
        if (!string.IsNullOrEmpty(plotDir))
        {
            // The plot windows saved in an .EES file, with the new solution, those that the equations ask for, and the fields of a PDE.
            result.Plots.InsertRange(0, cliSweep != null || !actions ? loadedDoc.CurrentPlots(result, cliSweep) : session.Plots.Select(p => p.Data));
            result.Plots.AddRange(LibreSolvE.Core.Pde.PdePlots.Of(result));
            SavePlots(result.Plots, plotDir);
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
                boundInputs = result.BoundInputs.Select(b => new { b.Name, Value = b.Text ?? (object)b.Value, b.Source }),
                notes = result.Notes,
                messages = session.Messages,
                stringVariables = result.Store?.GetAllStringVariables().ToDictionary(k => k.Key, k => k.Value),
                variables = result.Store?.GetAllVariableNames()
                    .OrderBy(k => k, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance)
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
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            }));
            return result.Succeeded ? 0 : 1;
        }

        if (quiet)
        {
            if (!result.Succeeded)
                Console.Error.WriteLine($"FAIL: {result.FailureMessage}");
            return result.Succeeded ? 0 : 1;
        }

        RenderRichOutput(inputFile, result, showBlocks, showFormatted, cliSweep, cliUnc, cliOpt, plotDir);
        foreach (string message in session.Messages) Console.WriteLine(message);
        return result.Succeeded ? 0 : 1;
    }

    /// <summary>lse macro file.emf [model] [--arg value]... [--allow-run] [--plot-dir dir] [-q]</summary>
    private static int RunMacro(string[] args)
    {
        var files = new List<string>();
        var values = new List<string>();
        bool quiet = false, mayRun = false;
        string? plotDir = null;
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "-q" or "--quiet": quiet = true; break;
                case "--allow-run": mayRun = true; break;
                case "--arg" when i + 1 < args.Length: values.Add(args[++i]); break;
                case "--plot-dir" when i + 1 < args.Length: plotDir = args[++i]; break;
                case var a when a.StartsWith('-') || files.Count == 2: Console.Error.WriteLine($"Error: '{a}' is not understood. Use: lse macro <file.emf> [model] [--arg value]... [--allow-run] [--plot-dir <dir>] [-q]"); return 2;
                case var a: files.Add(a); break;
            }
        if (files.Count == 0) { Console.Error.WriteLine("Error: lse macro needs an .emf file."); return 2; }
        foreach (string file in files) if (!File.Exists(file)) { Console.Error.WriteLine($"Error: file not found: '{file}'."); return 1; }

        using var session = files.Count == 2 ? new ModelSession(files[1])
            : new ModelSession(new EesDocument(), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(files[0]))!, "untitled.lse"));
        (session.MayChangeFiles, session.MayRunPrograms) = (true, mayRun);
        var runner = new MacroRunner(session, values);
        if (!quiet) runner.Logged = Console.WriteLine;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        session.Cancellation = stop.Token;
        bool ok;
        try { ok = runner.RunFile(files[0]); }
        catch (Exception failure) when (failure is OperationCanceledException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"Error: {failure.Message}");
            return 1;
        }
        if (plotDir != null) SavePlots(session.Plots.Select(p => p.Data).ToList(), plotDir);
        if (!quiet) foreach (string message in session.Messages) Console.WriteLine(message);
        if (!ok) Console.Error.WriteLine($"Error: the macro stopped at {runner.Error}");
        return ok ? 0 : 1;
    }

    /// <summary>Reads "Y1,Y2:x1=0.5,x2=2%".</summary>
    private static (IReadOnlyList<string> Targets, IReadOnlyList<InputUncertainty> Inputs) ParseUncertainty(string text)
    {
        var sides = text.Split(':', 2);
        if (sides.Length != 2) throw new FormatException($"--uncertainty expects \"Y:x1=u1,x2=2%\", not \"{text}\".");
        return (sides[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), InputUncertainty.ParseList(sides[1]));
    }

    /// <summary>Reads "Y:x=0..10,z=1..5".</summary>
    private static OptimizationSpec ParseOptimization(string text, bool maximize, OptimizationAlgorithm algorithm)
    {
        var sides = text.Split(':', 2);
        var bounds = new List<(string, double, double)>();
        if (sides.Length == 2)
            foreach (string part in sides[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (TryParseParamSpec(part.Trim(), out var range)) bounds.Add((range.Variable, range.Start, range.End));
        if (bounds.Count == 0) throw new FormatException($"--{(maximize ? "maximize" : "minimize")} expects \"Y:x=low..high\", not \"{text}\".");
        return new OptimizationSpec(sides[0].Trim(), bounds, maximize, algorithm);
    }

    /// <summary>EES's Solve Table command (F3), or with an optimization or uncertainties its Min/Max Table (F5) or Uncertainty Table (F7).</summary>
    private static int RunSolveTable(EesDocument doc, string path, string? name, LseRunOptions options, OptimizationSpec? optimize, string? uncertainty, string? csvOut, bool json, bool quiet, bool actions)
    {
        var table = name == null ? doc.ParametricTables.FirstOrDefault() : doc.ParametricTables.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (table == null)
        {
            Console.Error.WriteLine(doc.ParametricTables.Count == 0 ? $"Error: '{Path.GetFileName(path)}' has no Parametric Table."
                : $"Error: no Parametric Table is named '{name}'. The file has: {string.Join(", ", doc.ParametricTables.Select(t => $"'{t.Name}'"))}.");
            return 2;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ParametricTableResult result;
        var messages = new List<string>();
        if (optimize != null) result = LseEngine.RunMinMaxTable(doc, path, table, optimize, options);
        else if (uncertainty != null)
        {
            var (targets, inputs) = ParseUncertainty(uncertainty);
            result = LseEngine.RunUncertaintyTable(doc, path, table, targets, inputs, options);
        }
        else if (actions)
        {
            var session = new ModelSession(doc, path, options);
            result = session.SolveTable(table);
            messages = session.Messages;
        }
        else result = ParametricTableSolver.Solve(doc, path, table, options);
        double ms = clock.Elapsed.TotalMilliseconds;
        bool ok = result.ConvergedRuns == result.TotalRuns;
        if (csvOut != null) File.WriteAllText(csvOut, result.ToCsv());

        if (json)
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                file = Path.GetFileName(path), table = table.Name, succeeded = ok, elapsedMs = Math.Round(ms, 3), runs = result.TotalRuns, converged = result.ConvergedRuns,
                inputs = table.InputColumns, columns = result.Columns,
                rows = result.Rows.Select((row, r) => result.Columns.ToDictionary(c => c, c => row.TryGetValue(c, out double v) ? v : (object?)result.Text.GetValueOrDefault((r, c)))),
                failures = result.Failures.ToDictionary(f => f.Key + 1, f => f.Value), notes = result.Notes, messages
            }, new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        else if (!quiet)
        {
            var view = new Table().Border(TableBorder.Rounded).Title($"[bold cyan]{Markup.Escape(table.Name)}[/] [grey]({result.ConvergedRuns}/{result.TotalRuns} runs solved, {ms:F0} ms)[/]");
            view.AddColumn("Run");
            foreach (string c in result.Columns) view.AddColumn(Markup.Escape(c) + (table.InputColumns.Contains(c) ? " [grey](input)[/]" : ""));
            for (int r = 0; r < result.Rows.Count; r++)
                view.AddRow(result.Columns.Select(c => result.Rows[r].TryGetValue(c, out double v) ? v.ToString("G6", CultureInfo.InvariantCulture) : Markup.Escape(result.Text.GetValueOrDefault((r, c), "-"))).Prepend((r + 1).ToString()).ToArray());
            AnsiConsole.Write(view);
            RenderNotes(result.Notes);
            foreach (string message in messages) Console.WriteLine(message);
        }
        if (!json)
            foreach (var (row, why) in result.Failures) Console.Error.WriteLine($"Run {row + 1} failed: {why}");
        return ok ? 0 : 1;
    }

    private static void RenderNotes(IReadOnlyList<string> notes)
    {
        foreach (string note in notes) AnsiConsole.MarkupLine($"[yellow]Note:[/] {Markup.Escape(note)}");
    }

    private static void RenderRichOutput(
        string filePath,
        LseExecutionResult result,
        bool showBlocks,
        bool showFormatted,
        ParametricTableResult? sweep,
        IReadOnlyList<UncertaintyResult>? uncertainties,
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
            if (showBlocks && result.SolveReport != null && result.SolveReport.Blocks.Count > 0)
            {
                var bTbl = new Table().Border(TableBorder.Rounded).BorderColor(Color.Red);
                bTbl.AddColumn("#").AddColumn("Size").AddColumn("Method").AddColumn("Iter").AddColumn("Residual").AddColumn("Conv").AddColumn("Variables");
                foreach (var b in result.SolveReport.Blocks)
                    bTbl.AddRow(b.BlockIndex.ToString(), b.Size.ToString(), b.Method, b.Iterations.ToString(),
                        b.MaxResidual.ToString("E2"), b.Converged ? "OK" : "FAIL", Markup.Escape(string.Join(", ", b.Variables.Take(8))));
                AnsiConsole.Write(bTbl);
            }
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
            string kind = result.PdeInfo.IsTransient ? "Transient, method of lines" : "Steady Elliptic/BVP";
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
            var rows = new List<(string Name, string Value, string Units, string Source)>();

            var bound = result.BoundInputs.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            const int LongArray = 200;
            var arrays = result.Store.GetAllVariableNames().Where(n => n.EndsWith(']')).GroupBy(n => n[..n.IndexOf('[')], StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > LongArray).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var (array, names) in arrays.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
            {
                var values = names.Select(result.Store.GetVariable).ToList();
                string unit = result.Store.GetUnit(names[0]);
                rows.Add((Markup.Escape(array + "[...]"),
                    string.Create(CultureInfo.InvariantCulture, $"{values.Min():G6} to {values.Max():G6}"),
                    string.IsNullOrEmpty(unit) ? "[grey]-[/]" : $"[cyan][[{Markup.Escape(unit)}]][/]", $"[grey]{names.Count} values[/]"));
            }
            var looks = LibreSolvE.Core.Session.VariableLook.In(result, null);
            foreach (var name in result.Store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
            {
                if (name.EndsWith(']') && arrays.ContainsKey(name[..name.IndexOf('[')])) continue;
                var look = looks(name);
                if (look.Hidden) continue;
                double val = result.Store.GetVariable(name);
                string unit = result.Store.GetUnit(name);
                string src = bound.Contains(name) ? "[yellow]Input[/]" : result.Store.IsUserExplicitlySet(name) ? "[grey]Explicit[/]" : "[green]Solved[/]";
                rows.Add((
                    Markup.Escape(name),
                    look.Value ?? val.ToString("G10", CultureInfo.InvariantCulture),
                    (string.IsNullOrEmpty(unit) ? "[grey]-[/]" : $"[cyan][[{Markup.Escape(unit)}]][/]") + (look.Alternate is { } other ? $" [grey]= {Markup.Escape(other)}[/]" : ""),
                    src));
            }
            foreach (var kvp in result.Store.GetAllStringVariables().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                rows.Add((Markup.Escape(kvp.Key), $"'{Markup.Escape(kvp.Value)}'", "[grey]-[/]", "[blue]String[/]"));
            }
            WriteSolution(rows);
        }

        foreach (var b in result.BoundInputs)
            AnsiConsole.MarkupLine($"[yellow]Input not in the equations:[/] {Markup.Escape(b.Name)} = [white]{Markup.Escape(b.Display)}[/] [grey]({Markup.Escape(b.Source)})[/]");
        RenderNotes(result.Notes);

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
            AnsiConsole.MarkupLine($"[cyan]Integral Table:[/] {rows} points across columns: [white]{Markup.Escape(Shorten(result.IntegralTable.Keys))}[/]");
        }

        // Parametric Sweep output
        if (sweep != null) RenderSweep(sweep);
        foreach (var table in result.ParametricTables) RenderSweep(table);

        // Uncertainty output
        foreach (var unc in uncertainties ?? Array.Empty<UncertaintyResult>())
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

    /// <summary>The table of the variables. A long one is written as plain text: drawing it in colour takes longer than solving the model.</summary>
    private static void WriteSolution(List<(string Name, string Value, string Units, string Source)> rows)
    {
        if (rows.Count <= 1000)
        {
            var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.SlateBlue3);
            table.AddColumn("[bold cyan]Variable[/]").AddColumn(new TableColumn("[bold cyan]Value[/]").RightAligned()).AddColumn("[bold cyan]Units[/]").AddColumn("[bold cyan]Source[/]");
            foreach (var row in rows) table.AddRow(row.Name, row.Value, row.Units, row.Source);
            AnsiConsole.Write(table);
            return;
        }
        rows = rows.ConvertAll(r => (Plain(r.Name), Plain(r.Value), Plain(r.Units), Plain(r.Source)));
        int name = Math.Max(8, rows.Max(r => r.Name.Length)), value = Math.Max(5, rows.Max(r => r.Value.Length)), units = Math.Max(5, rows.Max(r => r.Units.Length)), source = Math.Max(6, rows.Max(r => r.Source.Length));
        var text = new System.Text.StringBuilder((name + value + units + source + 14) * (rows.Count + 4));
        string Line(char left, char middle, char right) => $"{left}{string.Join(middle, new[] { name, value, units, source }.Select(w => new string('─', w + 2)))}{right}";
        void Row((string Name, string Value, string Units, string Source) r)
            => text.Append("│ ").Append(r.Name.PadRight(name)).Append(" │ ").Append(r.Value.PadLeft(value)).Append(" │ ").Append(r.Units.PadRight(units)).Append(" │ ").Append(r.Source.PadRight(source)).AppendLine(" │");
        text.AppendLine(Line('╭', '┬', '╮'));
        Row(("Variable", "Value", "Units", "Source"));
        text.AppendLine(Line('├', '┼', '┤'));
        foreach (var row in rows) Row(row);
        text.AppendLine(Line('╰', '┴', '╯'));
        Console.Write(text);

        static string Plain(string markup) => markup.Contains('[') || markup.Contains(']') ? Markup.Remove(markup) : markup;
    }

    private static void RenderSweep(ParametricTableResult sw)
    {
        var table = new Table().Title($"[bold cyan]Parametric Sweep: {Markup.Escape(sw.SweepVariable)} ({sw.ConvergedRuns}/{sw.TotalRuns} converged)[/]").Border(TableBorder.Rounded);
        var cols = sw.Columns.Take(8).ToList();
        foreach (string c in cols) table.AddColumn(Markup.Escape(c));
        for (int r = 0; r < sw.Rows.Count; r++)
            table.AddRow(cols.Select(c => sw.Rows[r].TryGetValue(c, out double v) ? v.ToString("G6", CultureInfo.InvariantCulture) : Markup.Escape(sw.Text.GetValueOrDefault((r, c), "-"))).ToArray());
        AnsiConsole.Write(table);
        foreach (var (row, why) in sw.Failures.Take(3)) AnsiConsole.MarkupLine($"[red]Run {row + 1}: {Markup.Escape(why)}[/]");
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
                Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            }));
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

    private static int RunConvertEes(string[] args)
    {
        if (args.Length == 0 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: lse convert-ees <input.ees> [-o <output.lse>]");
            return 1;
        }
        var doc = EesBinaryCodec.ReadFile(args[0]);
        string lse = doc.ToLseSource(includeMetadataDirectives: true);
        int outIdx = Array.IndexOf(args, "-o");
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            File.WriteAllText(args[outIdx + 1], lse);
            Console.WriteLine($"Converted '{args[0]}' ({doc.VersionTag}, {doc.Variables.Count} vars) -> '{args[outIdx + 1]}'");
        }
        else
        {
            Console.Write(lse);
        }
        return 0;
    }

    private static int RunExportEes(string[] args)
    {
        if (args.Length == 0 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: lse export-ees <input.lse> -o <output.ees>");
            return 1;
        }
        int outIdx = Array.IndexOf(args, "-o");
        string outPath = (outIdx >= 0 && outIdx + 1 < args.Length)
            ? args[outIdx + 1]
            : Path.ChangeExtension(args[0], ".ees");

        var doc = EesBinaryCodec.ReadFile(args[0]);
        var res = LseEngine.Run(doc.EquationsText, new LseRunOptions { BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(args[0])) });
        doc.UnitSystem = res.UnitSystem;
        if (res.Succeeded) doc.SetSolution(res.Store!, res.IntegralTable);
        else Console.Error.WriteLine($"Warning: exported without a solution, the model does not solve: {res.FailureMessage}");
        EesBinaryCodec.WriteFile(doc, outPath);
        Console.WriteLine($"Exported native EES file '{outPath}' ({new FileInfo(outPath).Length} bytes, {doc.Variables.Count} variables).");
        return 0;
    }

    private static void SavePlots(IReadOnlyList<PlotData> plots, string directory)
    {
        Directory.CreateDirectory(directory);
        for (int i = 0; i < plots.Count; i++)
            PlotExporter.ExportToFormat(plots[i], Path.Combine(directory, $"plot_{i + 1}.svg"), PlotFormat.SVG);
    }

    private static int RunPlots(string[] args)
    {
        if (args.Length == 0 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: lse plots <file.ees|.eez> [-o <directory>]");
            return 1;
        }
        IReadOnlyList<PlotData> plots = EesBinaryCodec.ReadFile(args[0]).CurrentPlots();
        for (int i = 0; i < plots.Count; i++)
            Console.WriteLine($"plot_{i + 1}: {plots[i].Settings.Title} ({plots[i].Settings.YLabel} against {plots[i].Settings.XLabel})");
        if (plots.Count == 0) Console.WriteLine("No plots are saved in this file.");
        int at = Array.IndexOf(args, "-o");
        if (at >= 0 && at + 1 < args.Length && plots.Count > 0)
        {
            SavePlots(plots, args[at + 1]);
            Console.WriteLine($"Saved {plots.Count} SVG plot(s) to {args[at + 1]}");
        }
        return 0;
    }

    private static int RunPatchEes(string[] args)
    {
        if (args.Length < 2 || !File.Exists(args[0]) || !File.Exists(args[1]))
        {
            Console.Error.WriteLine("Usage: lse patch-ees <existing.ees|.eez> <new_equations.lse> [-o <output.ees|.eez>]");
            return 1;
        }
        int outIdx = Array.IndexOf(args, "-o");
        string outPath = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : args[0];
        var doc = EesBinaryCodec.ReadFile(args[0]);
        doc.EquationsText = EesBinaryCodec.ReadFile(args[1]).EquationsText;
        EesBinaryCodec.WriteFile(doc, outPath);
        Console.WriteLine($"Replaced the equations of '{args[0]}' -> '{outPath}' (tables, plots and Diagram window kept).");
        return 0;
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

    private static string ApplyVariableOverrides(string source, Dictionary<string, string> overrides)
    {
        if (overrides.Count == 0) return source;
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>(lines.Length + overrides.Count);

        foreach (var rawLine in lines)
        {
            string trimmed = rawLine.TrimStart();
            bool replaced = false;
            if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith('{') && !trimmed.StartsWith('"') && !trimmed.StartsWith('$'))
            {
                int eq = rawLine.IndexOf('=');
                if (eq > 0 && (eq + 1 >= rawLine.Length || rawLine[eq + 1] != '=') && rawLine[eq - 1] != ':' && rawLine[eq - 1] != '<' && rawLine[eq - 1] != '>' && rawLine[eq - 1] != '!')
                {
                    string lhs = rawLine[..eq].Trim();
                    if (overrides.TryGetValue(lhs, out string? val))
                    {
                        string rhs = rawLine[(eq + 1)..];
                        string suffix = "";
                        var mUnit = System.Text.RegularExpressions.Regex.Match(rhs, @"\[[^\]]+\]");
                        if (mUnit.Success) suffix = " " + mUnit.Value;
                        outLines.Add($"{lhs} = {val}{suffix}");
                        applied.Add(lhs);
                        replaced = true;
                    }
                }
            }
            if (!replaced) outLines.Add(rawLine);
        }

        foreach (var kvp in overrides)
        {
            if (!applied.Contains(kvp.Key))
                outLines.Add($"{kvp.Key} = {kvp.Value}");
        }
        return string.Join("\n", outLines);
    }

    private static int RunServe()
    {
        // Persistent line-delimited JSON stdio server for low-latency embedding (OctaLink / OctaLab).
        var jsonOpts = new JsonSerializerOptions { WriteIndented = false };
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            line = line.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                string op = root.TryGetProperty("op", out var opEl) ? (opEl.GetString() ?? "solve").ToLowerInvariant() : "solve";

                if (op == "quit" || op == "exit")
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { ok = true, op = "quit" }, jsonOpts));
                    Console.Out.Flush();
                    return 0;
                }
                if (op == "ping")
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { ok = true, version = AppVersion }, jsonOpts));
                    Console.Out.Flush();
                    continue;
                }
                if (op == "prop")
                {
                    string fluid = root.GetProperty("fluid").GetString() ?? "";
                    var units = new LibreSolvE.Core.Units.UnitSystemConfig();
                    if (root.TryGetProperty("unitSystem", out var usEl) && usEl.ValueKind == JsonValueKind.String)
                    {
                        string? usStr = usEl.GetString();
                        if (!string.IsNullOrWhiteSpace(usStr)) units.ApplyDirective("$UnitSystem " + usStr);
                    }
                    var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    if (root.TryGetProperty("inputs", out var inEl) && inEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in inEl.EnumerateObject())
                            named[prop.Name] = prop.Value.GetDouble();
                    }
                    var snap = ThermophysicalProperties.GetFullStateSnapshot(fluid, named, units);
                    Console.WriteLine(JsonSerializer.Serialize(new { ok = true, unitSystem = units.ToString(), properties = snap }, jsonOpts));
                    Console.Out.Flush();
                    continue;
                }
                if (op == "pi")
                {
                    string spec = root.GetProperty("spec").GetString() ?? "";
                    string[]? rep = null;
                    if (root.TryGetProperty("repeating", out var repEl) && repEl.ValueKind == JsonValueKind.Array)
                        rep = repEl.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
                    var piRes = LibreSolvE.Core.Units.BuckinghamPiEngine.AnalyzeFromSpec(spec, rep);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok = true,
                        variableCount = piRes.VariableCount,
                        dimensionalRank = piRes.DimensionalRank,
                        piGroupCount = piRes.PiGroupCount,
                        activeDimensions = piRes.ActiveDimensions,
                        repeatingVariables = piRes.RepeatingVariables,
                        functionalRelation = piRes.FunctionalRelation,
                        piGroups = piRes.PiGroups.Select(g => new
                        {
                            g.Symbol,
                            g.RecognizedName,
                            g.Formula,
                            g.UnicodeFormula,
                            exponents = g.Exponents.ToDictionary(k => k.Key, k => k.Value.ToString()),
                            g.NumericalValue,
                            g.IsVerifiedDimensionless
                        })
                    }, jsonOpts));
                    Console.Out.Flush();
                    continue;
                }
                if (op == "fit")
                {
                    var xs = root.GetProperty("x").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    var ys = root.GetProperty("y").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    string model = root.TryGetProperty("model", out var mEl) ? (mEl.GetString() ?? "poly2") : "poly2";
                    var fit = CurveFitter.Fit(xs, ys, model);
                    Console.WriteLine(JsonSerializer.Serialize(new { ok = true, fit }, jsonOpts));
                    Console.Out.Flush();
                    continue;
                }

                // Default op: "solve"
                string source = root.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.String
                    ? (srcEl.GetString() ?? "")
                    : "";
                string? file = root.TryGetProperty("file", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
                EesDocument? serveDoc = null;
                if (string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    serveDoc = EesBinaryCodec.ReadFile(file);
                    source = serveDoc.EquationsText;
                }

                var overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("overrides", out var ovEl) && ovEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in ovEl.EnumerateObject())
                        overrides[prop.Name] = prop.Value.GetDouble();
                }
                if (overrides.Count > 0)
                    source = ApplyVariableOverrides(source, overrides.ToDictionary(o => o.Key, o => o.Value.ToString("G17", CultureInfo.InvariantCulture), StringComparer.OrdinalIgnoreCase));

                var solverSettings = new SolverSettings();
                if (root.TryGetProperty("guesses", out var gEl) && gEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in gEl.EnumerateObject())
                        solverSettings.SetGuessValue(prop.Name, prop.Value.GetDouble());
                }

                bool autoUnits = root.TryGetProperty("autoUnits", out var auEl) && auEl.ValueKind == JsonValueKind.True;
                bool strictUnits = root.TryGetProperty("strictUnits", out var suEl) && suEl.ValueKind == JsonValueKind.True;
                string? baseDir = root.TryGetProperty("baseDir", out var bdEl) && bdEl.ValueKind == JsonValueKind.String
                    ? bdEl.GetString()
                    : (!string.IsNullOrEmpty(file) ? Path.GetDirectoryName(Path.GetFullPath(file)) : null);

                var serveOpts = new LseRunOptions
                {
                    SolverSettings = solverSettings,
                    BaseDirectory = baseDir,
                    AutoUnits = autoUnits,
                    FailOnUnitMismatch = strictUnits
                };
                if (serveDoc != null) serveDoc.EquationsText = source;
                var res = serveDoc != null ? LseEngine.RunDocument(serveDoc, file!, serveOpts) : LseEngine.Run(source, serveOpts);

                if (!res.Succeeded || res.Store == null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = res.FailureMessage ?? "LibreSolvE failed to solve equations.",
                        parseSucceeded = res.ParseSucceeded,
                        solveSucceeded = res.SolveSucceeded
                    }, jsonOpts));
                    Console.Out.Flush();
                    continue;
                }

                // Optional projection to requested output ports for ultra-fast block-diagram steps
                if (root.TryGetProperty("outputs", out var outEl) && outEl.ValueKind == JsonValueKind.Array)
                {
                    var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var missing = new List<string>();
                    foreach (var item in outEl.EnumerateArray())
                    {
                        string name = item.GetString() ?? "";
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (res.Store.HasVariable(name))
                            values[name] = res.Store.GetVariable(name);
                        else
                            missing.Add(name);
                    }
                    if (missing.Count > 0)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            ok = false,
                            error = $"Requested output variable(s) not found in solved model: {string.Join(", ", missing)}"
                        }, jsonOpts));
                    }
                    else
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            ok = true,
                            values,
                            elapsedMs = res.ElapsedMs,
                            unitSystem = res.UnitSystem.ToString()
                        }, jsonOpts));
                    }
                    Console.Out.Flush();
                    continue;
                }

                var varsOut = new Dictionary<string, object>();
                foreach (var name in res.Store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
                {
                    varsOut[name] = new
                    {
                        value = res.Store.GetVariable(name),
                        unit = string.IsNullOrEmpty(res.Store.GetUnit(name)) ? "-" : res.Store.GetUnit(name),
                        source = res.Store.IsUserExplicitlySet(name) ? "Explicit" : "Solved"
                    };
                }
                var strVars = res.Store.GetAllStringVariables().ToDictionary(k => k.Key, k => k.Value);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = true,
                    elapsedMs = res.ElapsedMs,
                    unitSystem = res.UnitSystem.ToString(),
                    autoUnitsApplied = res.AutoUnitsApplied,
                    unitsConsistent = res.UnitReport?.IsConsistent ?? true,
                    unitIssues = res.UnitReport?.Issues.Select(iss => new { iss.Line, iss.Message, iss.Equation }) ?? Enumerable.Empty<object>(),
                    variables = varsOut,
                    stringVariables = strVars,
                    piGroups = res.BuckinghamPiResults.Select(p => new
                    {
                        p.VariableCount,
                        p.DimensionalRank,
                        p.PiGroupCount,
                        p.FunctionalRelation,
                        groups = p.PiGroups.Select(g => new { g.Symbol, g.Formula, g.UnicodeFormula, g.RecognizedName, g.NumericalValue })
                    })
                }, jsonOpts));
                Console.Out.Flush();
            }
            catch (Exception ex)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }, jsonOpts));
                Console.Out.Flush();
            }
        }
        return 0;
    }

    private static int RunCurveFit(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: lse fit \"1,2,3,4,5\" \"2.1,3.9,8.2,15.8,25.2\" [--model linear|poly2|poly3|exp|power|log] [--json]");
            return 1;
        }
        try
        {
            var xs = args[0].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var ys = args[1].Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            string model = "poly2";
            bool jsonOut = false;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--json") jsonOut = true;
                else if (args[i] == "--model" && i + 1 < args.Length) model = args[++i];
                else if (!args[i].StartsWith('-')) model = args[i];
            }
            var fit = CurveFitter.Fit(xs, ys, model);
            if (jsonOut)
            {
                Console.WriteLine(JsonSerializer.Serialize(fit, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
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
            var fTbl = new Table().Title($"[bold cyan]LibreSolvE Pure-Managed Thermophysical Database ({ThermophysicalProperties.SupportedFluids.Count} Fluids/Solids + {NasaCeaDatabase.SpeciesCount} NASA CEA Species = {ThermophysicalProperties.TotalSubstanceCount} Total)[/]")
                .Border(TableBorder.Rounded).BorderColor(Color.DeepSkyBlue4);
            fTbl.AddColumn("[bold cyan]Category[/]").AddColumn("[white]Substances[/]");
            foreach (var kvp in ThermophysicalProperties.FluidCatalog)
                fTbl.AddRow(Markup.Escape(kvp.Key), Markup.Escape(string.Join(", ", kvp.Value)));
            AnsiConsole.Write(fTbl);
            AnsiConsole.MarkupLine($"\n[bold cyan]Supported Property Functions ({ThermophysicalProperties.PropertyFunctionNames.Count + 1}):[/]");
            AnsiConsole.WriteLine(string.Join(", ", ThermophysicalProperties.PropertyFunctionNames.Append("Phase$").OrderBy(n => n)));
            return 0;
        }
        if (topic == "nasa")
        {
            string query = args.Length > 1 ? args[1] : "";
            var matches = NasaCeaDatabase.SearchSpecies(query, 60).ToList();
            var nTbl = new Table().Title($"[bold cyan]NASA Glenn CEA Thermochemical Database ({NasaCeaDatabase.SpeciesCount} species; showing {matches.Count} for '{Markup.Escape(query)}')[/]")
                .Border(TableBorder.Rounded).BorderColor(Color.DeepSkyBlue4);
            nTbl.AddColumn("Species").AddColumn("Molar Mass (g/mol)").AddColumn("Hf298 (kJ/mol)").AddColumn("T Range (K)");
            foreach (var name in matches)
            {
                if (NasaCeaDatabase.TryGetSpecies(name, out var sp))
                    nTbl.AddRow(Markup.Escape(sp.Name), sp.MolarMass.ToString("G6", CultureInfo.InvariantCulture),
                                (sp.Hf298JPerMol / 1000.0).ToString("F2", CultureInfo.InvariantCulture),
                                $"{sp.Intervals[0].TLow:F0}..{sp.Intervals[^1].THigh:F0}");
            }
            AnsiConsole.Write(nTbl);
            return 0;
        }
        if (topic == "functions")
        {
            var reg = new FunctionRegistry();
            var tbl = new Table().Border(TableBorder.Rounded);
            tbl.AddColumn("Category").AddColumn("Name").AddColumn("Signature");
            foreach (var f in reg.GetAllFunctions().OrderBy(f => f.Category).ThenBy(f => f.Name))
                tbl.AddRow(Markup.Escape(f.Category), Markup.Escape(f.Name), Markup.Escape(f.Signature));
            AnsiConsole.Write(tbl);
            return 0;
        }
        if (topic == "constants" || topic == "const")
        {
            var tbl = new Table().Title($"[bold cyan]LibreSolvE Built-In Constants ({VariableStore.AllConstants().Count} SI/Eng Constants)[/]")
                .Border(TableBorder.Rounded).BorderColor(Color.DeepSkyBlue4);
            tbl.AddColumn("[bold cyan]Constant[/]").AddColumn("[green]SI Value[/]").AddColumn("SI Units")
               .AddColumn("[yellow]Eng Value[/]").AddColumn("Eng Units").AddColumn("Description");
            foreach (var c in VariableStore.AllConstants())
                tbl.AddRow(Markup.Escape(c.Name), c.SiValue.ToString("G7", CultureInfo.InvariantCulture), Markup.Escape(c.SiUnit),
                           c.EngValue.ToString("G7", CultureInfo.InvariantCulture), Markup.Escape(c.EngUnit), Markup.Escape(c.Description));
            AnsiConsole.Write(tbl);
            return 0;
        }
        Console.Error.WriteLine("Usage: lse info [fluids|nasa [query]|functions|constants]");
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

    /// <summary>The names, and only the first of them when there are many, such as one for every node of a grid.</summary>
    private static string Shorten(ICollection<string> names) =>
        names.Count <= 40 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(20))} and {names.Count - 20} more";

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
        foreach (var k in store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
            sb.AppendLine($"{k},{store.GetVariable(k).ToString("G10", CultureInfo.InvariantCulture)},{store.GetUnit(k)},{(store.IsUserExplicitlySet(k) ? "Explicit" : "Solved")}");
        return sb.ToString();
    }

    private static void PrintUsage()
    {
        AnsiConsole.MarkupLine($"[bold cyan]LibreSolvE (lse) v{AppVersion}[/] - Canonical EES-Compatible Engineering Equation Solver\n");
        Console.WriteLine("Usage:");
        Console.WriteLine("  lse                                           Open the terminal app; from a file manager, the window app");
        Console.WriteLine("  lse --gui [file] [macro.emf]                  Open the window app");
        Console.WriteLine("  lse --tui [file] [macro.emf]                  Open the terminal app");
        Console.WriteLine("  lse <file.lse|file.ees|file.ris> [options]    Solve a file and print the solution");
        Console.WriteLine("  lse -i <file> [options]");
        Console.WriteLine("  lse import-ris <file.ris> [-o <output.lse>]   Convert EngineeringSuite .ris to canonical EES");
        Console.WriteLine("  lse convert-ees <file.ees> [-o <output.lse>]  Decode native binary .EES to canonical .lse");
        Console.WriteLine("  lse export-ees <file.lse> [-o <output.ees>]   Export .lse to native F-Chart binary .EES or .EEZ");
        Console.WriteLine("  lse patch-ees <file.ees> <new.lse> [-o <out>] Replace the equations, keep tables, plots & diagram");
        Console.WriteLine("  lse plots <file.ees> [-o <dir>]               List the plots saved in an .EES file, save them as SVG");
        Console.WriteLine("  lse macro <file.emf> [model] [--arg value]    Play an EES macro (--allow-run lets it start programs)");
        Console.WriteLine("  lse diagram <file.ees> [--set X=1] [--press Calculate] [--svg <file>]  Show, operate or draw Diagram windows");
        Console.WriteLine("  lse print <file.ees> [Equ Sol Plot1 ...] [-o <file.pdf>]  Print windows on paper or into a PDF file (--list names them)");
        Console.WriteLine("  lse dll <file.dll|.dlf|.dlp|.fdl>             List the external functions and procedures in a DLL for EES");
        Console.WriteLine("  lse verify-ees <file.ees|dir> [--verbose]     Compare the solution with the one EES saved in the file");
        Console.WriteLine("  lse info [fluids|functions|constants]         List thermophysical fluids, functions & constants");
        Console.WriteLine("  lse bench [N]                                 Benchmark Tarjan SCC + Newton solver on N-node PDE");
        Console.WriteLine("\nOptions:");
        Console.WriteLine("  --solver HybridNewton|LevenbergMarquardt|NelderMead");
        Console.WriteLine("  --ode-method auto|rk45|rk4|stiff|trap         ODE integrator (stiff = implicit SDIRK4, trap = EES Richardson)");
        Console.WriteLine("  --opt-algo auto|golden|quadratic|direct|neldermead|bfgs|genetic");
        Console.WriteLine("  --guess \"x=1.5,y=2.0\"          Provide initial guesses");
        Console.WriteLine("  --blocks                       Show Tarjan SCC block decomposition & residuals");
        Console.WriteLine("  --formatted                    Show Unicode mathematical formatted equations");
        Console.WriteLine("  --strict-units                 Fail with non-zero exit if dimensional check finds mismatches");
        Console.WriteLine("  --parametric \"Var=a..b:N\"      Run N-point parametric sweep");
        Console.WriteLine("  --solve-table [\"name\"]        Solve a Parametric Table stored in an .EES file (F3 in EES)");
        Console.WriteLine("                                 With --maximize/--minimize: Min/Max Table (F5); with --uncertainty: Uncertainty Table (F7)");
        Console.WriteLine("  --uncertainty \"Y:x1=u1,x2=2%\"  Propagate input uncertainties, absolute or in per cent");
        Console.WriteLine("  --maximize \"Y:x=lo..hi\"        Find maximum of Y over x in [lo, hi]");
        Console.WriteLine("  --minimize \"Y:x=lo..hi\"        Find minimum of Y over x in [lo, hi]");
        Console.WriteLine("  --plot-dir <dir>               Save the plots of the file and of {$PLOT ...} as SVG");
        Console.WriteLine("  --export-csv <file.csv>        Export solution, integral, or parametric table as CSV");
        Console.WriteLine("  --no-files                     Do not carry out $Export, $SaveTable, $RunMacroAfter ... after solving");
        Console.WriteLine("  --library <folder>             Use the .LIB, .LKT and DLL files in a folder; may be given more than once");
        Console.WriteLine("  --no-preferences               Leave out the libraries and Default Info that the apps keep in their Preferences");
        Console.WriteLine("  --json                         Machine-readable JSON output");
        Console.WriteLine("  -q, --quiet                    Suppress console output (exit code only)");
    }
}
