// LibreSolvE.Core/LseEngine.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Antlr4.Runtime;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Parsing;
using LibreSolvE.Core.Pde;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Solver;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core;

public sealed class LseRunOptions
{
    public SolverSettings SolverSettings { get; set; } = new();
    public string? BaseDirectory { get; set; }
    public LookupTableStore? LookupTables { get; set; }
    public bool FailOnUnitMismatch { get; set; }
    public Dictionary<string, double>? Overrides { get; set; }
}

public sealed class LseExecutionResult
{
    public bool ParseSucceeded { get; set; }
    public bool SolveSucceeded { get; set; }
    public bool Succeeded => ParseSucceeded && SolveSucceeded;
    public string? FailureMessage { get; set; }
    public EesFileNode? Ast { get; set; }
    public EesFileNode? DiscretizedAst { get; set; }
    public PdeDiscretizationInfo? PdeInfo { get; set; }
    public VariableStore? Store { get; set; }
    public SolveReport? SolveReport { get; set; }
    public UnitCheckReport? UnitReport { get; set; }
    public UnitSystemConfig UnitSystem { get; set; } = new();
    public Dictionary<string, List<double>> IntegralTable { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PlotData> Plots { get; } = new();
    public List<string> FormattedEquations { get; } = new();
    public List<ParametricTableResult> ParametricTables { get; } = new();
    public double ElapsedMs { get; set; }
}

/// <summary>
/// Unified high-level entry point for LibreSolvE.Core used by CLI, TUI, GUI,
/// and Conformance tests so every frontend executes the exact same pipeline.
/// </summary>
public static class LseEngine
{
    private static readonly Regex IncludeRegex =
        new(@"(?mi)^\s*\$Include\s+'([^']+)'\s*$", RegexOptions.Compiled);

    public static EesFileNode ParseToAst(string sourceText)
    {
        var inputStream = new AntlrInputStream(sourceText);
        var lexer = new EesLexer(inputStream);
        var tokenStream = new CommonTokenStream(lexer);
        var parser = new EesParser(tokenStream);
        var errorListener = new BetterErrorListener();
        parser.RemoveErrorListeners();
        lexer.RemoveErrorListeners();
        parser.AddErrorListener(errorListener);
        lexer.AddErrorListener(errorListener);

        var parseTree = parser.eesFile();
        var astBuilder = new AstBuilderVisitor();
        var root = astBuilder.VisitEesFile(parseTree);
        if (root is not EesFileNode fileNode)
            throw new InvalidOperationException("AST root was not EesFileNode.");
        return fileNode;
    }

    public static string PreprocessIncludes(string sourceText, string? baseDir, HashSet<string>? visited = null)
    {
        if (string.IsNullOrEmpty(baseDir)) return sourceText;
        visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return IncludeRegex.Replace(sourceText, m =>
        {
            string rel = m.Groups[1].Value;
            string full = Path.GetFullPath(Path.IsPathRooted(rel) ? rel : Path.Combine(baseDir, rel));
            if (!File.Exists(full))
                throw new FileNotFoundException($"$Include file not found: '{rel}' (resolved to '{full}').");
            if (!visited.Add(full)) return $"{{ Skipped cyclic $Include '{rel}' }}";
            string included = File.ReadAllText(full);
            return PreprocessIncludes(included, Path.GetDirectoryName(full), visited);
        });
    }

    public static LseExecutionResult Run(string sourceText, LseRunOptions? options = null)
    {
        var sw = Stopwatch.StartNew();
        options ??= new LseRunOptions();
        var result = new LseExecutionResult();

        try
        {
            string expandedSource = PreprocessIncludes(sourceText, options.BaseDirectory);
            var superset = SupersetDirectiveParser.Extract(expandedSource);
            var unitsDict = UnitParser.ExtractUnitsFromSource(expandedSource);

            var fileNode = ParseToAst(expandedSource);
            result.ParseSucceeded = true;
            result.Ast = fileNode;
            result.FormattedEquations.AddRange(FormattedEquationRenderer.RenderUnicode(fileNode));

            // Canonical Continuum PDE lowering (if {$PDE ...} directives are present)
            var (execAst, pdeInfo) = PdeDiscretizer.TryLower(fileNode, expandedSource, ParseToAst, options.Overrides);
            result.PdeInfo = pdeInfo;
            result.DiscretizedAst = pdeInfo != null ? execAst : null;

            var settings = options.SolverSettings.Clone();
            if (superset.RequestedSolver.HasValue) settings.SolverType = superset.RequestedSolver.Value;
            if (pdeInfo?.RequestedOdeMethod.HasValue == true) settings.OdeMethod = pdeInfo.RequestedOdeMethod.Value;
            if (superset.RequestedOdeMethod.HasValue) settings.OdeMethod = superset.RequestedOdeMethod.Value;
            if (superset.RequestedTolerance.HasValue) settings.Tolerance = superset.RequestedTolerance.Value;
            if (superset.RequestedMaxIterations.HasValue) settings.MaxIterations = superset.RequestedMaxIterations.Value;
            foreach (var kvp in superset.Guesses) settings.SetGuessValue(kvp.Key, kvp.Value);
            foreach (var kvp in superset.Bounds) settings.SetBounds(kvp.Key, kvp.Value.Min, kvp.Value.Max);

            var store = new VariableStore();
            var registry = new FunctionRegistry();
            UnitParser.ApplyUnitsToVariableStore(store, unitsDict);

            if (options.Overrides != null)
                foreach (var kvp in options.Overrides)
                    store.SetVariable(kvp.Key, kvp.Value);

            var executor = new StatementExecutor(store, registry, settings);
            if (options.LookupTables != null) executor.LookupTables = options.LookupTables;

            executor.Execute(execAst, superset.PlotCommands);
            bool solved = executor.SolveRemainingAlgebraicEquations();
            bool ok = solved && !executor.HasErrors;

            result.Store = store;
            result.SolveReport = executor.LastSolveReport;
            result.UnitReport = executor.LastUnitReport;
            result.UnitSystem = registry.UnitSystem;
            result.IntegralTable = executor.GetIntegralTableData();
            result.Plots.AddRange(executor.CreatedPlots);

            if (options.FailOnUnitMismatch && result.UnitReport != null && !result.UnitReport.IsConsistent)
            {
                ok = false;
                result.FailureMessage = string.Join("; ", result.UnitReport.Issues.Select(i => i.Message));
            }
            else if (!ok)
            {
                result.FailureMessage = executor.HasErrors
                    ? string.Join("; ", executor.ExecutionErrors)
                    : (executor.LastSolveReport?.DiagnosticsMessage ?? "Solver did not converge.");
            }

            result.SolveSucceeded = ok;

            // Execute any comment-channel {$PARAMETRIC ...} sweeps
            if (ok && superset.ParametricSweeps.Count > 0 && options.Overrides == null)
            {
                foreach (var sweep in superset.ParametricSweeps)
                    result.ParametricTables.Add(RunParametricSweep(expandedSource, sweep, options));
            }
        }
        catch (ParsingException pEx)
        {
            result.ParseSucceeded = false;
            result.SolveSucceeded = false;
            result.FailureMessage = pEx.Message;
        }
        catch (Exception ex)
        {
            result.SolveSucceeded = false;
            result.FailureMessage = $"{ex.GetType().Name}: {ex.Message}";
        }

        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    public static ParametricTableResult RunParametricSweep(
        string sourceText,
        ParametricSweepSpec sweep,
        LseRunOptions? baseOptions = null)
    {
        var table = new ParametricTableResult { SweepVariable = sweep.Variable };
        // Remove any top-level assignment `sweepVar = ...` from source so override takes effect cleanly
        var stripRegex = new Regex($@"(?mi)^\s*{Regex.Escape(sweep.Variable)}\s*=\s*[^;\r\n]+;?\s*$");
        string template = stripRegex.Replace(sourceText, $"{{ Parametric sweep overrides {sweep.Variable} }}");

        var warmGuesses = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var colSet = new List<string> { sweep.Variable };

        for (int i = 0; i < sweep.Steps; i++)
        {
            double val = sweep.Steps <= 1 ? sweep.Start : sweep.Start + (sweep.End - sweep.Start) * i / (sweep.Steps - 1);
            var runOpts = new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                LookupTables = baseOptions?.LookupTables,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = val }
            };
            foreach (var g in warmGuesses) runOpts.SolverSettings.SetGuessValue(g.Key, g.Value);

            var run = Run(template, runOpts);
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = val };
            if (run.Succeeded && run.Store != null)
            {
                table.ConvergedRuns++;
                foreach (var vName in run.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    double v = run.Store.GetVariable(vName);
                    row[vName] = v;
                    warmGuesses[vName] = v;
                    if (!colSet.Contains(vName, StringComparer.OrdinalIgnoreCase)) colSet.Add(vName);
                }
            }
            table.Rows.Add(row);
        }

        table.Columns.AddRange(colSet);
        return table;
    }

    public static UncertaintyResult RunUncertaintyAnalysis(
        string sourceText,
        string targetVariable,
        IReadOnlyDictionary<string, double> inputUncertainties,
        LseRunOptions? baseOptions = null)
    {
        var baseRun = Run(sourceText, baseOptions);
        if (!baseRun.Succeeded || baseRun.Store == null)
            throw new InvalidOperationException($"Base run failed: {baseRun.FailureMessage}");

        double y0 = baseRun.Store.GetVariable(targetVariable);
        var uRes = new UncertaintyResult { TargetVariable = targetVariable, NominalValue = y0 };

        var partialSq = new List<(string Var, double X0, double Ux, double Sens, double TermSq)>();
        double sumSq = 0.0;

        foreach (var (inVar, ux) in inputUncertainties)
        {
            double x0 = baseRun.Store.GetVariable(inVar);
            double h = Math.Max(1e-6, Math.Min(ux * 0.1, 1e-4 * Math.Max(1.0, Math.Abs(x0))));

            var stripRegex = new Regex($@"(?mi)^\s*{Regex.Escape(inVar)}\s*=\s*[^;\r\n]+;?\s*$");
            string tpl = stripRegex.Replace(sourceText, "");

            var optP = new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [inVar] = x0 + h }
            };
            var optM = new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [inVar] = x0 - h }
            };

            var rP = Run(tpl, optP);
            var rM = Run(tpl, optM);
            double dyDx = (rP.Succeeded && rM.Succeeded && rP.Store != null && rM.Store != null)
                ? (rP.Store.GetVariable(targetVariable) - rM.Store.GetVariable(targetVariable)) / (2.0 * h)
                : 0.0;

            double termSq = (dyDx * ux) * (dyDx * ux);
            sumSq += termSq;
            partialSq.Add((inVar, x0, ux, dyDx, termSq));
        }

        uRes.TotalUncertainty = Math.Sqrt(sumSq);
        foreach (var p in partialSq)
        {
            double pct = sumSq > 1e-30 ? 100.0 * p.TermSq / sumSq : 0.0;
            uRes.Contributions.Add(new UncertaintyContribution(p.Var, p.X0, p.Ux, p.Sens, pct));
        }
        return uRes;
    }

    public static OptimizationResult RunOptimization1D(
        string sourceText,
        string objectiveVar,
        string decisionVar,
        double lowerBound,
        double upperBound,
        bool maximize,
        LseRunOptions? baseOptions = null)
    {
        // Golden-section search over [lowerBound, upperBound]
        var stripRegex = new Regex($@"(?mi)^\s*{Regex.Escape(decisionVar)}\s*=\s*[^;\r\n]+;?\s*$");
        string tpl = stripRegex.Replace(sourceText, "");

        double phi = (Math.Sqrt(5.0) - 1.0) / 2.0;
        double a = lowerBound, b = upperBound;
        double c = b - phi * (b - a);
        double d = a + phi * (b - a);
        int evals = 0;

        double EvalObj(double x)
        {
            evals++;
            var r = Run(tpl, new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [decisionVar] = x }
            });
            if (!r.Succeeded || r.Store == null) return double.PositiveInfinity;
            double v = r.Store.GetVariable(objectiveVar);
            return maximize ? -v : v;
        }

        double fc = EvalObj(c);
        double fd = EvalObj(d);
        for (int iter = 0; iter < 50 && Math.Abs(b - a) > 1e-7 * Math.Max(1.0, Math.Abs(a) + Math.Abs(b)); iter++)
        {
            if (fc < fd)
            {
                b = d; d = c; fd = fc;
                c = b - phi * (b - a);
                fc = EvalObj(c);
            }
            else
            {
                a = c; c = d; fc = fd;
                d = a + phi * (b - a);
                fd = EvalObj(d);
            }
        }

        double xOpt = 0.5 * (a + b);
        double objOpt = EvalObj(xOpt);
        var res = new OptimizationResult
        {
            Converged = double.IsFinite(objOpt),
            IsMaximize = maximize,
            ObjectiveVariable = objectiveVar,
            OptimalObjective = maximize ? -objOpt : objOpt,
            Evaluations = evals
        };
        res.OptimalDecisionVariables[decisionVar] = xOpt;
        return res;
    }
}
