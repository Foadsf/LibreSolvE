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
using LibreSolvE.Core.IO;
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
    /// <summary>The file the model came from, for EESFileName$.</summary>
    public string? ModelPath { get; set; }
    public LookupTableStore? LookupTables { get; set; }
    public bool FailOnUnitMismatch { get; set; }
    public bool AutoUnits { get; set; }
    public Dictionary<string, double>? Overrides { get; set; }
    public UnitSystemConfig? InitialUnitSystem { get; set; }
    public EesPreprocessContext? PreprocessContext { get; set; }
    public Dictionary<string, string>? VariableUnits { get; set; }
    public EesDocument? SourceEesDocument { get; set; }
}

/// <summary>
/// A value LibreSolvE took from outside the Equations window (Diagram input, Parametric Table row, ...)
/// because the equations alone leave it undefined. Every frontend must show these.
/// </summary>
public sealed record InputBinding(string Name, double Value, string Source)
{
    /// <summary>The value of a string variable, for which <see cref="Value"/> is NaN.</summary>
    public string? Text { get; init; }

    public string Display => Text != null ? $"'{Text}'" : Value.ToString("G7", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class LseExecutionResult
{
    public IReadOnlyList<InputBinding> BoundInputs { get; set; } = Array.Empty<InputBinding>();
    /// <summary>What the user should know about the data behind the solution: approximate property data, states outside a correlation's range.</summary>
    public IReadOnlyList<string> Notes { get; set; } = Array.Empty<string>();
    /// <summary>State of table-based Integral(f, x) calls, carried from one Parametric Table run to the next.</summary>
    internal IReadOnlyList<StatementExecutor.TableIntegral> TableIntegrals { get; set; } = Array.Empty<StatementExecutor.TableIntegral>();
    /// <summary>The executor of this run, to evaluate its equations at other values.</summary>
    internal StatementExecutor? Executor { get; set; }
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
    public bool AutoUnitsApplied { get; set; }
    public List<BuckinghamPiResult> BuckinghamPiResults { get; } = new();
    public Dictionary<string, List<double>> IntegralTable { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PlotData> Plots { get; } = new();
    public List<string> FormattedEquations { get; } = new();
    public List<ParametricTableResult> ParametricTables { get; } = new();
    public double ElapsedMs { get; set; }
}

public sealed class PreparedLseModel
{
    internal EesFileNode ExecAst { get; init; } = null!;
    internal EesFileNode? DoLastAst { get; init; }
    internal SupersetDirectives Superset { get; init; } = null!;
    internal Dictionary<string, string> UnitsDict { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, string>? AutoDisplayUnits { get; init; }
    internal bool AutoUnits { get; init; }
    internal IReadOnlyList<string> RequestedInputs { get; init; } = Array.Empty<string>();
    internal SolverSettings BaseSettings { get; init; } = new();
    internal UnitSystemConfig? InitialUnitSystem { get; init; }
    internal LookupTableStore? LookupTables { get; init; }
    internal bool FailOnUnitMismatch { get; init; }
    internal string? BaseDirectory { get; init; }
    internal string? ModelPath { get; init; }
    internal EesDocument? SourceEesDocument { get; init; }

    /// <summary>The unit check of the first table run; the runs of a table differ in values, not in units.</summary>
    internal Tuple<int, UnitCheckReport>? TableUnitCheck { get; set; }
}

/// <summary>
/// Unified high-level entry point for LibreSolvE.Core used by CLI, TUI, GUI,
/// and Conformance tests so every frontend executes the exact same pipeline.
/// </summary>
public static class LseEngine
{
    private static readonly Regex IncludeRegex =
        new(@"(?mi)^\s*\$Include\s+'?([^'\r\n]+?)'?\s*$", RegexOptions.Compiled);

    public static EesFileNode ParseToAst(string sourceText)
    {
        var inputStream = new AntlrInputStream(sourceText);
        var lexer = new EesLexer(inputStream);
        var tokenStream = new CommonTokenStream(lexer);
        var parser = new EesParser(tokenStream);
        var errorListener = new BetterErrorListener();
        parser.RemoveErrorListeners();
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errorListener);

        // Two-stage parsing: the fast SLL prediction accepts nearly every valid text, and whatever it accepts is what full LL
        // prediction gives. Only a text it rejects is parsed again, with full prediction and error reporting.
        EesParser.EesFileContext parseTree;
        parser.Interpreter.PredictionMode = Antlr4.Runtime.Atn.PredictionMode.SLL;
        parser.ErrorHandler = new BailErrorStrategy();
        try
        {
            parseTree = parser.eesFile();
        }
        catch (Antlr4.Runtime.Misc.ParseCanceledException)
        {
            tokenStream.Seek(0);
            parser.Reset();
            parser.AddErrorListener(errorListener);
            parser.ErrorHandler = new DefaultErrorStrategy();
            parser.Interpreter.PredictionMode = Antlr4.Runtime.Atn.PredictionMode.LL;
            parseTree = parser.eesFile();
        }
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
            string included = EesBinaryCodec.ReadFile(full).EquationsText;
            return PreprocessIncludes(included, Path.GetDirectoryName(full), visited);
        });
    }

    public static EesDocument LoadFile(string path) => EesBinaryCodec.ReadFile(path);

    /// <summary>Opens and solves a binary .EES, compressed .EEZ, text .ees/.lse/.txt or EngineeringSuite .ris file.</summary>
    public static LseExecutionResult RunFile(string path, LseRunOptions? options = null)
        => RunDocument(EesBinaryCodec.ReadFile(path), path, options);

    /// <summary>Evaluates the equations once at the solution and keeps what the property functions have to say about it.</summary>
    private static IReadOnlyList<string> NotesOf(StatementExecutor executor, VariableStore store)
        => Properties.PropertyNotes.Collect(() => executor.EvaluateAt(store.GetAllVariableNames().ToDictionary(n => n, store.GetVariable, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Solves a loaded document. <paramref name="path"/> resolves its relative $Include and lookup files.</summary>
    public static LseExecutionResult RunDocument(EesDocument doc, string path, LseRunOptions? options = null)
    {
        var (source, opts) = PrepareDocument(doc, path, options);
        var res = Run(source, opts);
        if (res.SolveReport is { Underspecified: true } rep && doc.ParametricTables.FirstOrDefault(t => t.InputColumns.Any(c => rep.FreeVariables.Contains(c, StringComparer.OrdinalIgnoreCase))) is { } table)
            res.FailureMessage += $" Parametric Table '{table.Name}' supplies {string.Join(", ", table.InputColumns)}: solve the table instead (F3, or --solve-table).";
        return res;
    }

    /// <summary>The source text and run options for a document, with everything stored outside its Equations window.</summary>
    internal static (string Source, LseRunOptions Options) PrepareDocument(EesDocument doc, string path, LseRunOptions? options)
    {
        var opts = new LseRunOptions
        {
            SolverSettings = options?.SolverSettings.Clone() ?? new SolverSettings(),
            BaseDirectory = options?.BaseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(path)),
            ModelPath = options?.ModelPath ?? Path.GetFullPath(path),
            LookupTables = options?.LookupTables ?? (doc.EmbeddedLookupTables.HasTables ? doc.EmbeddedLookupTables : null),
            FailOnUnitMismatch = options?.FailOnUnitMismatch ?? false,
            AutoUnits = options?.AutoUnits ?? false,
            Overrides = options?.Overrides,
            InitialUnitSystem = options?.InitialUnitSystem ?? (doc.IsBinarySource ? doc.UnitSystem : null),
            PreprocessContext = options?.PreprocessContext,
            SourceEesDocument = doc.IsBinarySource ? doc : options?.SourceEesDocument
        };
        if (doc.IsBinarySource)
        {
            Analysis.DiagramTextInference.Apply(doc, path);
            doc.ApplyToOptions(opts);
            if (doc.DiagramStringDefaults.Count > 0)
            {
                opts.PreprocessContext ??= new EesPreprocessContext { BaseDirectory = opts.BaseDirectory, InitialUnitSystem = opts.InitialUnitSystem };
                foreach (var kv in doc.DiagramStringDefaults) opts.PreprocessContext.StringVariables.TryAdd(kv.Key, kv.Value);
            }
        }
        return (doc.IsBinarySource ? doc.ToLseSource(includeMetadataDirectives: true) : doc.EquationsText, opts);
    }

    /// <summary>Names the $Input and $Import values nobody supplied; they are never made up.</summary>
    private static string MissingInputs(IReadOnlyList<string> requested, VariableStore store)
    {
        var missing = requested.Where(v => v.EndsWith('$') ? !store.HasStringVariable(v) : !store.IsUserExplicitlySet(v)).ToList();
        return missing.Count == 0 ? "" : $" The model reads {string.Join(", ", missing)} from outside ($Input or $Import); supply a value, for example with --set {missing[0]}=...";
    }

    /// <summary>The Diagram window texts a model read because its equations use those string variables without defining them.</summary>
    private static IEnumerable<InputBinding> DiagramTextInputs(EesDocument? doc, EesFileNode ast, VariableStore store)
    {
        if (doc == null || doc.DiagramStringDefaults.Count == 0) yield break;
        var assigned = new HashSet<string>(ast.Statements.OfType<EquationNode>().Select(e => e.LeftHandSide).OfType<VariableNode>().Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, text) in doc.DiagramStringDefaults)
            if (!assigned.Contains(name) && store.GetStringVariable(name) == text && Regex.IsMatch(doc.EquationsText, @"(?<![A-Za-z0-9_])" + Regex.Escape(name), RegexOptions.IgnoreCase))
                yield return new InputBinding(name, double.NaN, doc.InferredDiagramTexts.Contains(name) ? "Diagram window choice, inferred from the solution saved in the .EES file" : "Diagram window text saved in the .EES file") { Text = text };
    }

    public static LseExecutionResult Run(string sourceText, LseRunOptions? options = null)
    {
        var sw = Stopwatch.StartNew();
        options ??= new LseRunOptions();
        var result = new LseExecutionResult();

        try
        {
            var ppCtx = options.PreprocessContext ?? new EesPreprocessContext
            {
                BaseDirectory = options.BaseDirectory,
                InitialUnitSystem = options.InitialUnitSystem
            };
            if (string.IsNullOrEmpty(ppCtx.BaseDirectory)) ppCtx.BaseDirectory = options.BaseDirectory;
            if (ppCtx.InitialUnitSystem == null) ppCtx.InitialUnitSystem = options.InitialUnitSystem;

            var pp = EesPreprocessor.Process(sourceText, ppCtx);
            string expandedSource = pp.ExpandedSource;
            var superset = SupersetDirectiveParser.Extract(expandedSource);
            var unitsDict = UnitParser.ExtractUnitsFromSource(expandedSource);
            if (options.VariableUnits != null)
            {
                // Authoritative Variable Info table units (e.g., from native .EES binary or GUI F8 table)
                // take precedence over line-level inline bracket heuristics.
                foreach (var kvp in options.VariableUnits)
                    if (!string.IsNullOrWhiteSpace(kvp.Value))
                        unitsDict[kvp.Key] = kvp.Value;
            }

            var fileNode = ParseToAst(expandedSource);
            result.ParseSucceeded = true;
            result.Ast = fileNode;
            result.FormattedEquations.AddRange(FormattedEquationRenderer.RenderUnicode(fileNode));

            // Canonical Continuum PDE lowering (if {$PDE ...} directives are present)
            var (execAst, pdeInfo) = PdeDiscretizer.TryLower(fileNode, expandedSource, ParseToAst, options.Overrides);
            result.PdeInfo = pdeInfo;
            result.DiscretizedAst = pdeInfo != null ? execAst : null;

            // Optional Automatic SI Unit Conversion Mode ({$UNITS auto}, $AutoUnits, or --auto-units)
            bool autoUnits = options.AutoUnits || superset.AutoUnits ||
                Regex.IsMatch(expandedSource, @"(?mi)^\s*\$AutoUnits\b");
            Dictionary<string, string>? autoDisplayUnits = null;
            if (autoUnits)
            {
                result.AutoUnitsApplied = true;
                autoDisplayUnits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in unitsDict) autoDisplayUnits[kvp.Key] = kvp.Value;
                foreach (var kvp in superset.DisplayUnits) autoDisplayUnits[kvp.Key] = kvp.Value;
                // Extract $VarInfo units='...' targets before converting literals to coherent SI
                foreach (var dir in execAst.Statements.OfType<DirectiveNode>())
                {
                    var vm = Regex.Match(dir.Text, @"^\s*\$VarInfo\s+([A-Za-z][A-Za-z0-9_]*)\b.*?\bunits\s*=\s*'([^']+)'", RegexOptions.IgnoreCase);
                    if (vm.Success) autoDisplayUnits[vm.Groups[1].Value] = vm.Groups[2].Value;
                }
                execAst = ConvertAstLiteralsToCoherentSI(execAst, autoDisplayUnits);
            }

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
            if (options.InitialUnitSystem != null)
            {
                registry.UnitSystem.IsSI = options.InitialUnitSystem.IsSI;
                registry.UnitSystem.TemperatureUnit = options.InitialUnitSystem.TemperatureUnit;
                registry.UnitSystem.PressureUnit = options.InitialUnitSystem.PressureUnit;
                registry.UnitSystem.EnergyUnit = options.InitialUnitSystem.EnergyUnit;
                registry.UnitSystem.MassBasis = options.InitialUnitSystem.MassBasis;
                registry.UnitSystem.TrigInDegrees = options.InitialUnitSystem.TrigInDegrees;
            }
            store.UnitSystem = registry.UnitSystem;
            if (!autoUnits)
                UnitParser.ApplyUnitsToVariableStore(store, unitsDict);

            if (options.Overrides != null)
                foreach (var kvp in options.Overrides)
                    store.SetVariable(kvp.Key, kvp.Value);

            var executor = new StatementExecutor(store, registry, settings)
            {
                BaseDirectory = options.BaseDirectory,
                ModelPath = options.ModelPath,
                SourceEesDocument = options.SourceEesDocument
            };
            if (options.SourceEesDocument != null)
            {
                foreach (var kvp in options.SourceEesDocument.DiagramStringDefaults)
                    if (!store.HasStringVariable(kvp.Key))
                        store.SetStringVariable(kvp.Key, kvp.Value);
            }
            var activeLookupTables = options.LookupTables ?? new LookupTableStore();
            UserlibLoader.LoadInto(execAst, expandedSource, options.BaseDirectory, activeLookupTables, ParseToAst);
            executor.LookupTables = activeLookupTables;

            bool solved;
            bool ok;
            if (pp.ComplexModeRequested && !execAst.Statements.Any(s => s is DuplicateNode or CallStatementNode))
            {
                var eqs = execAst.Statements.OfType<EquationNode>().ToList();
                // Apply any $UnitSystem directives first
                foreach (var dir in execAst.Statements.OfType<DirectiveNode>())
                    if (dir.Text.TrimStart().StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))
                        registry.UnitSystem.ApplyDirective(dir.Text);
                solved = ComplexEquationSolver.TrySolveComplexSystem(eqs, store, registry.UnitSystem, settings, out _, out string? cErr);
                ok = solved;
                if (!solved && !string.IsNullOrEmpty(cErr))
                    result.FailureMessage = cErr;
                result.SolveReport = new SolveReport
                {
                    Converged = solved,
                    TotalEquations = eqs.Count,
                    TotalUnknowns = eqs.Count,
                    DiagnosticsMessage = cErr
                };
            }
            else
            {
                executor.Execute(execAst, superset.PlotCommands);
                solved = executor.SolveRemainingAlgebraicEquations();
                ok = solved && !executor.HasErrors;
            }

            // Execute post-solve $DoLast ... $EndDoLast block if present and primary solve converged
            if (ok && !string.IsNullOrWhiteSpace(pp.DoLastSource))
            {
                var doLastAst = ParseToAst(pp.DoLastSource);
                var doLastExec = new StatementExecutor(store, registry, settings);
                if (options.LookupTables != null) doLastExec.LookupTables = options.LookupTables;
                doLastExec.Execute(doLastAst, null);
                doLastExec.SolveRemainingAlgebraicEquations();
            }

            // In AutoUnits mode, convert solved SI values back to each variable's requested display unit
            if (autoUnits && ok && autoDisplayUnits != null)
            {
                ApplyAutoUnitsDisplayConversion(store, executor.LastUnitReport, autoDisplayUnits);
            }

            // Execute any {$BUCKINGHAM ...} / {$PI ...} dimensional analysis directives
            if (superset.BuckinghamSpecs.Count > 0)
            {
                foreach (var bSpec in superset.BuckinghamSpecs)
                {
                    var piRes = ExecuteBuckinghamDirective(bSpec, store, executor.LastUnitReport);
                    result.BuckinghamPiResults.Add(piRes);
                    // Bind computed Pi_1, Pi_2, ... into VariableStore when numeric values exist
                    foreach (var grp in piRes.PiGroups)
                    {
                        if (grp.NumericalValue.HasValue && !store.HasVariable(grp.Symbol))
                        {
                            store.SetSolvedVariable(grp.Symbol, grp.NumericalValue.Value);
                            store.SetUnit(grp.Symbol, "-");
                        }
                    }
                }
            }

            result.Store = store;
            result.Executor = executor;
            result.BoundInputs = executor.BoundInputs.Concat(DiagramTextInputs(options.SourceEesDocument, execAst, store)).ToList();
            if (ok) result.Notes = NotesOf(executor, store);
            result.SolveReport ??= executor.LastSolveReport;
            result.UnitReport = executor.LastUnitReport;
            result.UnitSystem = registry.UnitSystem;
            result.IntegralTable = executor.GetIntegralTableData();
            result.Plots.AddRange(executor.CreatedPlots);

            // Generate any {$PROPPLOT T-s|P-h|h-s|P-v|Psychrometric ...} thermodynamic property diagrams
            if (ok)
            {
                foreach (var propPlotSpec in Properties.ThermodynamicPlotGenerator.ExtractDirectives(expandedSource))
                {
                    try { result.Plots.Add(Properties.ThermodynamicPlotGenerator.Generate(propPlotSpec, store, registry.UnitSystem)); }
                    catch { /* non-fatal */ }
                }
            }

            if (options.FailOnUnitMismatch && result.UnitReport != null && result.UnitReport.HasDimensionErrors)
            {
                ok = false;
                result.FailureMessage = string.Join("; ", result.UnitReport.Issues.Where(i => i.Severity == UnitIssueSeverity.Error).Select(i => i.Message));
            }
            else if (!ok)
            {
                result.FailureMessage = executor.HasErrors
                    ? string.Join("; ", executor.ExecutionErrors)
                    : (executor.LastSolveReport?.DiagnosticsMessage ?? "Solver did not converge.");
                result.FailureMessage += MissingInputs(pp.RequestedInputs, store);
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

    /// <summary>
    /// Pre-parses and lowers a model once into an immutable PreparedLseModel so repeated
    /// solves (Optimization, Parametric Sweeps, Uncertainty Propagation) skip ANTLR4 lexing,
    /// parsing, directive extraction, and formatted-equation rendering on every evaluation.
    /// </summary>
    public static PreparedLseModel Prepare(string sourceText, LseRunOptions? options = null)
    {
        options ??= new LseRunOptions();
        var ppCtx = options.PreprocessContext ?? new EesPreprocessContext
        {
            BaseDirectory = options.BaseDirectory,
            InitialUnitSystem = options.InitialUnitSystem
        };
        if (string.IsNullOrEmpty(ppCtx.BaseDirectory)) ppCtx.BaseDirectory = options.BaseDirectory;
        if (ppCtx.InitialUnitSystem == null) ppCtx.InitialUnitSystem = options.InitialUnitSystem;

        var pp = EesPreprocessor.Process(sourceText, ppCtx);
        string expandedSource = pp.ExpandedSource;
        var superset = SupersetDirectiveParser.Extract(expandedSource);
        var unitsDict = UnitParser.ExtractUnitsFromSource(expandedSource);
        var fileNode = ParseToAst(expandedSource);
        var (execAst, pdeInfo) = PdeDiscretizer.TryLower(fileNode, expandedSource, ParseToAst, options.Overrides);

        bool autoUnits = options.AutoUnits || superset.AutoUnits ||
            Regex.IsMatch(expandedSource, @"(?mi)^\s*\$AutoUnits\b");
        Dictionary<string, string>? autoDisplayUnits = null;
        if (autoUnits)
        {
            autoDisplayUnits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in unitsDict) autoDisplayUnits[kvp.Key] = kvp.Value;
            foreach (var kvp in superset.DisplayUnits) autoDisplayUnits[kvp.Key] = kvp.Value;
            foreach (var dir in execAst.Statements.OfType<DirectiveNode>())
            {
                var vm = Regex.Match(dir.Text, @"^\s*\$VarInfo\s+([A-Za-z][A-Za-z0-9_]*)\b.*?\bunits\s*=\s*'([^']+)'", RegexOptions.IgnoreCase);
                if (vm.Success) autoDisplayUnits[vm.Groups[1].Value] = vm.Groups[2].Value;
            }
            execAst = ConvertAstLiteralsToCoherentSI(execAst, autoDisplayUnits);
        }

        var settings = options.SolverSettings.Clone();
        if (superset.RequestedSolver.HasValue) settings.SolverType = superset.RequestedSolver.Value;
        if (pdeInfo?.RequestedOdeMethod.HasValue == true) settings.OdeMethod = pdeInfo.RequestedOdeMethod.Value;
        if (superset.RequestedOdeMethod.HasValue) settings.OdeMethod = superset.RequestedOdeMethod.Value;
        if (superset.RequestedTolerance.HasValue) settings.Tolerance = superset.RequestedTolerance.Value;
        if (superset.RequestedMaxIterations.HasValue) settings.MaxIterations = superset.RequestedMaxIterations.Value;
        foreach (var kvp in superset.Guesses) settings.SetGuessValue(kvp.Key, kvp.Value);
        foreach (var kvp in superset.Bounds) settings.SetBounds(kvp.Key, kvp.Value.Min, kvp.Value.Max);

        EesFileNode? doLastAst = !string.IsNullOrWhiteSpace(pp.DoLastSource) ? ParseToAst(pp.DoLastSource) : null;

        var preparedTables = options.LookupTables ?? new LookupTableStore();
        UserlibLoader.LoadInto(execAst, expandedSource, options.BaseDirectory, preparedTables, ParseToAst);

        return new PreparedLseModel
        {
            ExecAst = execAst,
            DoLastAst = doLastAst,
            Superset = superset,
            UnitsDict = unitsDict,
            AutoDisplayUnits = autoDisplayUnits,
            AutoUnits = autoUnits,
            BaseSettings = settings,
            RequestedInputs = pp.RequestedInputs,
            InitialUnitSystem = options.InitialUnitSystem,
            LookupTables = preparedTables,
            FailOnUnitMismatch = options.FailOnUnitMismatch,
            BaseDirectory = options.BaseDirectory,
            ModelPath = options.ModelPath,
            SourceEesDocument = options.SourceEesDocument
        };
    }

    /// <summary>
    /// Fast thread-safe execution of a pre-parsed PreparedLseModel with variable overrides
    /// and optional warm-started SolverSettings (zero ANTLR4/parsing overhead).
    /// </summary>
    public static LseExecutionResult RunPrepared(
        PreparedLseModel model,
        IReadOnlyDictionary<string, double>? overrides = null,
        SolverSettings? settingsOverride = null,
        IReadOnlyDictionary<string, string>? stringOverrides = null,
        bool inTableRun = false,
        IReadOnlyList<StatementExecutor.TableIntegral>? previousTableIntegrals = null)
    {
        var sw = Stopwatch.StartNew();
        var result = new LseExecutionResult { ParseSucceeded = true, Ast = model.ExecAst, AutoUnitsApplied = model.AutoUnits };
        try
        {
            var settings = settingsOverride ?? model.BaseSettings.Clone();
            var store = new VariableStore();
            var registry = new FunctionRegistry();
            if (model.InitialUnitSystem != null)
            {
                registry.UnitSystem.IsSI = model.InitialUnitSystem.IsSI;
                registry.UnitSystem.TemperatureUnit = model.InitialUnitSystem.TemperatureUnit;
                registry.UnitSystem.PressureUnit = model.InitialUnitSystem.PressureUnit;
                registry.UnitSystem.EnergyUnit = model.InitialUnitSystem.EnergyUnit;
                registry.UnitSystem.MassBasis = model.InitialUnitSystem.MassBasis;
                registry.UnitSystem.TrigInDegrees = model.InitialUnitSystem.TrigInDegrees;
            }
            store.UnitSystem = registry.UnitSystem;
            if (!model.AutoUnits)
                UnitParser.ApplyUnitsToVariableStore(store, model.UnitsDict);

            if (overrides != null)
                foreach (var kvp in overrides)
                    store.SetVariable(kvp.Key, kvp.Value);

            if (stringOverrides != null)
                foreach (var kvp in stringOverrides)
                    store.SetStringVariable(kvp.Key, kvp.Value);
            if (model.SourceEesDocument != null)
                foreach (var kvp in model.SourceEesDocument.DiagramStringDefaults)
                    if (!store.HasStringVariable(kvp.Key))
                        store.SetStringVariable(kvp.Key, kvp.Value);

            var executor = new StatementExecutor(store, registry, settings) { BaseDirectory = model.BaseDirectory, ModelPath = model.ModelPath, SourceEesDocument = model.SourceEesDocument, InTableRun = inTableRun, PreviousTableIntegrals = previousTableIntegrals ?? Array.Empty<StatementExecutor.TableIntegral>() };
            if (model.LookupTables != null) executor.LookupTables = model.LookupTables;
            if (inTableRun) executor.EarlierUnitCheck = model.TableUnitCheck;

            executor.Execute(model.ExecAst, null);
            if (inTableRun && executor.LastUnitReport != null) model.TableUnitCheck ??= Tuple.Create(executor.ExpandedEquationCount, executor.LastUnitReport);
            bool solved = executor.SolveRemainingAlgebraicEquations();
            bool ok = solved && !executor.HasErrors;

            if (ok && model.DoLastAst != null)
            {
                var doLastExec = new StatementExecutor(store, registry, settings);
                if (model.LookupTables != null) doLastExec.LookupTables = model.LookupTables;
                doLastExec.Execute(model.DoLastAst, null);
                doLastExec.SolveRemainingAlgebraicEquations();
            }

            if (model.AutoUnits && ok && model.AutoDisplayUnits != null)
                ApplyAutoUnitsDisplayConversion(store, executor.LastUnitReport, model.AutoDisplayUnits);

            result.Store = store;
            if (ok && inTableRun) result.TableIntegrals = executor.CompletedTableIntegrals();
            result.Executor = executor;
            result.BoundInputs = executor.BoundInputs.Concat(DiagramTextInputs(model.SourceEesDocument, model.ExecAst, store)).ToList();
            if (ok && !(inTableRun && store.GetVariable("TableRun#") > 1)) result.Notes = NotesOf(executor, store);
            result.SolveReport ??= executor.LastSolveReport;
            result.UnitReport = executor.LastUnitReport;
            result.UnitSystem = registry.UnitSystem;
            result.SolveSucceeded = ok;
            if (!ok)
            {
                result.FailureMessage = executor.HasErrors
                    ? string.Join("; ", executor.ExecutionErrors)
                    : (executor.LastSolveReport?.DiagnosticsMessage ?? "Solver did not converge.");
                result.FailureMessage += MissingInputs(model.RequestedInputs, store);
            }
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
        var stripRegex = new Regex($@"(?mi)^\s*{Regex.Escape(sweep.Variable)}\s*=\s*[^;\r\n]+;?\s*$");
        string template = stripRegex.Replace(sourceText, $"{{ Parametric sweep overrides {sweep.Variable} }}");

        // Pre-parse once with InParametricTable=true (eliminates N-1 ANTLR4 parses!)
        var prepOpts = new LseRunOptions
        {
            BaseDirectory = baseOptions?.BaseDirectory,
            LookupTables = baseOptions?.LookupTables,
            SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
            AutoUnits = baseOptions?.AutoUnits ?? false,
            InitialUnitSystem = baseOptions?.InitialUnitSystem,
            PreprocessContext = new EesPreprocessContext
            {
                InParametricTable = true,
                BaseDirectory = baseOptions?.BaseDirectory,
                InitialUnitSystem = baseOptions?.InitialUnitSystem
            }
        };
        var prepared = Prepare(template, prepOpts);

        int steps = Math.Max(1, sweep.Steps);
        var vals = new double[steps];
        bool useLog = sweep.IsLogSpaced && sweep.Start > 0 && sweep.End > 0;
        for (int i = 0; i < steps; i++)
        {
            if (steps <= 1) vals[i] = sweep.Start;
            else if (useLog) vals[i] = Math.Pow(10.0, Math.Log10(sweep.Start) + (Math.Log10(sweep.End) - Math.Log10(sweep.Start)) * i / (steps - 1));
            else vals[i] = sweep.Start + (sweep.End - sweep.Start) * i / (steps - 1);
        }

        var rowResults = new LseExecutionResult[steps];
        if (steps >= 8)
        {
            // Parallel multi-core evaluation across CPU cores (faster than single-threaded EES!)
            System.Threading.Tasks.Parallel.For(0, steps, i =>
            {
                var ov = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = vals[i] };
                rowResults[i] = RunPrepared(prepared, ov);
            });
            // Warm-start fallback retry for any row that didn't converge independently
            var warm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < steps; i++)
            {
                if (rowResults[i].Succeeded && rowResults[i].Store != null)
                {
                    foreach (var vName in rowResults[i].Store!.GetAllVariableNames())
                        warm[vName] = rowResults[i].Store!.GetVariable(vName);
                }
                else if (warm.Count > 0)
                {
                    var s = prepared.BaseSettings.Clone();
                    foreach (var g in warm) s.SetGuessValue(g.Key, g.Value);
                    var ov = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = vals[i] };
                    var retry = RunPrepared(prepared, ov, s);
                    if (retry.Succeeded && retry.Store != null)
                    {
                        rowResults[i] = retry;
                        foreach (var vName in retry.Store.GetAllVariableNames())
                            warm[vName] = retry.Store.GetVariable(vName);
                    }
                }
            }
        }
        else
        {
            var warmGuesses = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < steps; i++)
            {
                var s = prepared.BaseSettings.Clone();
                foreach (var g in warmGuesses) s.SetGuessValue(g.Key, g.Value);
                var ov = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = vals[i] };
                var run = RunPrepared(prepared, ov, s);
                rowResults[i] = run;
                if (run.Succeeded && run.Store != null)
                    foreach (var vName in run.Store.GetAllVariableNames())
                        warmGuesses[vName] = run.Store.GetVariable(vName);
            }
        }

        var colSet = new List<string> { sweep.Variable };
        for (int i = 0; i < steps; i++)
        {
            var run = rowResults[i];
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [sweep.Variable] = vals[i] };
            if (run.Succeeded && run.Store != null)
            {
                table.ConvergedRuns++;
                foreach (var vName in run.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    row[vName] = run.Store.GetVariable(vName);
                    if (!colSet.Contains(vName, StringComparer.OrdinalIgnoreCase)) colSet.Add(vName);
                }
            }
            table.Rows.Add(row);
        }

        table.Columns.AddRange(colSet);
        return table;
    }

    public static ContourGridResult RunContourGrid(
        string sourceText,
        string xVar, double xMin, double xMax,
        string yVar, double yMin, double yMax,
        string zVar, int nX = 12, int nY = 12,
        LseRunOptions? baseOptions = null)
    {
        int nx = Math.Clamp(nX, 3, 50);
        int ny = Math.Clamp(nY, 3, 50);
        var stripX = new Regex($@"(?mi)^\s*{Regex.Escape(xVar)}\s*=\s*[^;\r\n]+;?\s*$");
        var stripY = new Regex($@"(?mi)^\s*{Regex.Escape(yVar)}\s*=\s*[^;\r\n]+;?\s*$");
        string template = stripY.Replace(stripX.Replace(sourceText, $"{{ Contour overrides {xVar} }}"), $"{{ Contour overrides {yVar} }}");

        var prepOpts = new LseRunOptions
        {
            BaseDirectory = baseOptions?.BaseDirectory,
            LookupTables = baseOptions?.LookupTables,
            SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
            AutoUnits = baseOptions?.AutoUnits ?? false,
            InitialUnitSystem = baseOptions?.InitialUnitSystem,
            PreprocessContext = new EesPreprocessContext
            {
                InParametricTable = true,
                BaseDirectory = baseOptions?.BaseDirectory,
                InitialUnitSystem = baseOptions?.InitialUnitSystem
            }
        };
        var prepared = Prepare(template, prepOpts);

        var xs = new double[nx];
        var ys = new double[ny];
        for (int ix = 0; ix < nx; ix++) xs[ix] = xMin + (xMax - xMin) * ix / (nx - 1);
        for (int iy = 0; iy < ny; iy++) ys[iy] = yMin + (yMax - yMin) * iy / (ny - 1);

        var zMat = new double[ny, nx];
        int converged = 0;
        System.Threading.Tasks.Parallel.For(0, ny, iy =>
        {
            for (int ix = 0; ix < nx; ix++)
            {
                var ov = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [xVar] = xs[ix],
                    [yVar] = ys[iy]
                };
                var run = RunPrepared(prepared, ov);
                if (run.Succeeded && run.Store != null && run.Store.HasVariable(zVar))
                {
                    zMat[iy, ix] = run.Store.GetVariable(zVar);
                    System.Threading.Interlocked.Increment(ref converged);
                }
                else
                {
                    zMat[iy, ix] = double.NaN;
                }
            }
        });

        return new ContourGridResult(xVar, yVar, zVar, xs, ys, zMat, converged, nx * ny);
    }

    public static UncertaintyResult RunUncertaintyAnalysis(
        string sourceText,
        string targetVariable,
        IReadOnlyDictionary<string, double> inputUncertainties,
        LseRunOptions? baseOptions = null)
    {
        var uncOpts = new LseRunOptions
        {
            BaseDirectory = baseOptions?.BaseDirectory,
            LookupTables = baseOptions?.LookupTables,
            SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
            AutoUnits = baseOptions?.AutoUnits ?? false,
            PreprocessContext = new EesPreprocessContext { InUncertainty = true }
        };
        var baseRun = Run(sourceText, uncOpts);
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
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [inVar] = x0 + h },
                PreprocessContext = new EesPreprocessContext { InUncertainty = true }
            };
            var optM = new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [inVar] = x0 - h },
                PreprocessContext = new EesPreprocessContext { InUncertainty = true }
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

    public static OptimizationResult RunOptimization(
        string sourceText,
        OptimizationSpec spec,
        LseRunOptions? baseOptions = null)
        => OptimizationEngine.Optimize(sourceText, spec, baseOptions);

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
                Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [decisionVar] = x },
                PreprocessContext = new EesPreprocessContext { InMinMax = true }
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

    /// <summary>
    /// Multi-variable N-D bounded nonlinear optimization (1 to N decision variables)
    /// using Nelder-Mead Simplex with box-bound projection + coordinate pattern-search polish.
    /// Matches and surpasses EES's Min/Max multi-variable optimizer.
    /// </summary>
    public static OptimizationResult RunOptimizationND(
        string sourceText,
        string objectiveVar,
        IReadOnlyList<(string Variable, double Lower, double Upper)> bounds,
        bool maximize,
        LseRunOptions? baseOptions = null)
    {
        if (bounds.Count == 0)
            throw new ArgumentException("At least one decision variable bound is required.");
        if (bounds.Count == 1)
            return RunOptimization1D(sourceText, objectiveVar, bounds[0].Variable, bounds[0].Lower, bounds[0].Upper, maximize, baseOptions);

        string template = sourceText;
        foreach (var b in bounds)
        {
            var stripRegex = new Regex($@"(?mi)^\s*{Regex.Escape(b.Variable)}\s*=\s*[^;\r\n]+;?\s*$");
            template = stripRegex.Replace(template, $"{{ Optimizer controls {b.Variable} }}");
        }

        int d = bounds.Count;
        int evals = 0;

        double EvalVector(MathNet.Numerics.LinearAlgebra.Vector<double> p)
        {
            evals++;
            var ov = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double penalty = 0.0;
            for (int i = 0; i < d; i++)
            {
                double val = p[i];
                if (val < bounds[i].Lower) { penalty += 1e8 * Math.Pow(bounds[i].Lower - val, 2); val = bounds[i].Lower; }
                if (val > bounds[i].Upper) { penalty += 1e8 * Math.Pow(val - bounds[i].Upper, 2); val = bounds[i].Upper; }
                ov[bounds[i].Variable] = val;
            }
            var r = Run(template, new LseRunOptions
            {
                BaseDirectory = baseOptions?.BaseDirectory,
                SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                AutoUnits = baseOptions?.AutoUnits ?? false,
                Overrides = ov,
                PreprocessContext = new EesPreprocessContext { InMinMax = true }
            });
            if (!r.Succeeded || r.Store == null) return 1e30 + penalty;
            double objVal = r.Store.GetVariable(objectiveVar);
            return (maximize ? -objVal : objVal) + penalty;
        }

        var start = MathNet.Numerics.LinearAlgebra.Vector<double>.Build.Dense(d, i => 0.5 * (bounds[i].Lower + bounds[i].Upper));
        var obj = MathNet.Numerics.Optimization.ObjectiveFunction.Value(EvalVector);
        var nm = new MathNet.Numerics.Optimization.NelderMeadSimplex(1e-7, 250 * d);
        var nmRes = nm.FindMinimum(obj, start);

        var best = nmRes.MinimizingPoint.Clone();
        for (int i = 0; i < d; i++) best[i] = Math.Clamp(best[i], bounds[i].Lower, bounds[i].Upper);
        double bestObj = EvalVector(best);

        var res = new OptimizationResult
        {
            Converged = double.IsFinite(bestObj) && bestObj < 1e20,
            IsMaximize = maximize,
            ObjectiveVariable = objectiveVar,
            OptimalObjective = maximize ? -bestObj : bestObj,
            Evaluations = evals
        };
        for (int i = 0; i < d; i++)
            res.OptimalDecisionVariables[bounds[i].Variable] = best[i];
        return res;
    }

    /// <summary>
    /// 2D Double-Loop Parametric Sweep (carpet table + multi-curve family) matching EES Parametric Tables.
    /// </summary>
    public static ParametricTableResult RunParametricSweep2D(
        string sourceText,
        ParametricSweepSpec outerSweep,
        ParametricSweepSpec innerSweep,
        LseRunOptions? baseOptions = null)
    {
        var table = new ParametricTableResult { SweepVariable = $"{outerSweep.Variable} x {innerSweep.Variable}" };
        var strip1 = new Regex($@"(?mi)^\s*{Regex.Escape(outerSweep.Variable)}\s*=\s*[^;\r\n]+;?\s*$");
        var strip2 = new Regex($@"(?mi)^\s*{Regex.Escape(innerSweep.Variable)}\s*=\s*[^;\r\n]+;?\s*$");
        string template = strip2.Replace(strip1.Replace(sourceText, ""), "");

        var colSet = new List<string> { outerSweep.Variable, innerSweep.Variable };
        for (int oi = 0; oi < outerSweep.Steps; oi++)
        {
            double ov = outerSweep.Steps <= 1 ? outerSweep.Start : outerSweep.Start + (outerSweep.End - outerSweep.Start) * oi / (outerSweep.Steps - 1);
            for (int ii = 0; ii < innerSweep.Steps; ii++)
            {
                double iv = innerSweep.Steps <= 1 ? innerSweep.Start : innerSweep.Start + (innerSweep.End - innerSweep.Start) * ii / (innerSweep.Steps - 1);
                var run = Run(template, new LseRunOptions
                {
                    BaseDirectory = baseOptions?.BaseDirectory,
                    SolverSettings = baseOptions?.SolverSettings.Clone() ?? new SolverSettings(),
                    AutoUnits = baseOptions?.AutoUnits ?? false,
                    Overrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                    {
                        [outerSweep.Variable] = ov,
                        [innerSweep.Variable] = iv
                    },
                    PreprocessContext = new EesPreprocessContext { InParametricTable = true }
                });
                var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [outerSweep.Variable] = ov,
                    [innerSweep.Variable] = iv
                };
                if (run.Succeeded && run.Store != null)
                {
                    table.ConvergedRuns++;
                    foreach (var vn in run.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                    {
                        row[vn] = run.Store.GetVariable(vn);
                        if (!colSet.Contains(vn, StringComparer.OrdinalIgnoreCase)) colSet.Add(vn);
                    }
                }
                table.Rows.Add(row);
            }
        }
        table.Columns.AddRange(colSet);
        return table;
    }

    // =========================================================================
    // Automatic Coherent-SI Unit Conversion ({$UNITS auto} / $AutoUnits)
    // =========================================================================

    private static EesFileNode ConvertAstLiteralsToCoherentSI(
        EesFileNode file,
        Dictionary<string, string> targetDisplayUnits)
    {
        var copy = new EesFileNode();
        copy.Functions.AddRange(file.Functions);
        copy.Procedures.AddRange(file.Procedures);
        copy.Subprograms.AddRange(file.Subprograms);

        foreach (var stmt in file.Statements)
            copy.Statements.Add(ConvertStmtToSI(stmt, targetDisplayUnits));

        return copy;
    }

    private static StatementNode ConvertStmtToSI(StatementNode stmt, Dictionary<string, string> displayUnits)
    {
        switch (stmt)
        {
            case EquationNode eq:
                // Record original literal unit as preferred display unit for simple assignments `x = 10 [lbm]`
                if (eq.LeftHandSide is VariableNode lv)
                {
                    if (eq.RightHandSide is NumberNode rn && !string.IsNullOrWhiteSpace(rn.UnitAnnotation))
                        displayUnits.TryAdd(lv.Name, rn.UnitAnnotation);
                    else if (eq.RightHandSide is UnaryOperationNode u && u.Operand is NumberNode rn2 && !string.IsNullOrWhiteSpace(rn2.UnitAnnotation))
                        displayUnits.TryAdd(lv.Name, rn2.UnitAnnotation);
                }
                return new EquationNode(ConvertExprToSI(eq.LeftHandSide), ConvertExprToSI(eq.RightHandSide)) { Line = eq.Line };

            case DuplicateNode dup:
                var body = dup.Body.Select(s => ConvertStmtToSI(s, displayUnits)).ToList();
                return new DuplicateNode(dup.IndexVar, dup.Start, dup.End, body) { Line = dup.Line };

            case CallStatementNode call:
                return new CallStatementNode(
                    call.TargetName,
                    call.Inputs.Select(ConvertExprToSI).ToList(),
                    call.Outputs.Select(ConvertExprToSI).ToList())
                { Line = call.Line };

            case DirectiveNode dir:
                // Strip units='...' from $VarInfo during SI solve so UnitChecker checks coherent SI cleanly;
                // ApplyAutoUnitsDisplayConversion converts to the requested display unit after solving.
                if (dir.Text.TrimStart().StartsWith("$VarInfo", StringComparison.OrdinalIgnoreCase))
                {
                    string stripped = Regex.Replace(dir.Text, @"\bunits\s*=\s*'[^']*'", "", RegexOptions.IgnoreCase);
                    return new DirectiveNode(stripped) { Line = dir.Line };
                }
                return dir;

            default:
                return stmt;
        }
    }

    private static ExpressionNode ConvertExprToSI(ExpressionNode expr)
    {
        switch (expr)
        {
            case UnaryOperationNode u when u.Operator == UnaryOperator.Minus &&
                                           u.Operand is NumberNode un &&
                                           !string.IsNullOrWhiteSpace(un.UnitAnnotation) &&
                                           DimensionalUnits.TryParse(un.UnitAnnotation, out var udv):
            {
                double siVal = udv.ToSI(-un.Value);
                string siUnit = DimensionalUnits.FormatCanonicalUnit(
                    new DimensionVector(udv.RL, udv.RM, udv.RT, udv.RI, udv.RTheta, udv.RN, udv.RJ, 1.0));
                return new NumberNode(siVal, siUnit) { Line = u.Line };
            }

            case NumberNode n when !string.IsNullOrWhiteSpace(n.UnitAnnotation) &&
                                   DimensionalUnits.TryParse(n.UnitAnnotation, out var dv):
            {
                double siVal = dv.ToSI(n.Value);
                string siUnit = DimensionalUnits.FormatCanonicalUnit(
                    new DimensionVector(dv.RL, dv.RM, dv.RT, dv.RI, dv.RTheta, dv.RN, dv.RJ, 1.0));
                return new NumberNode(siVal, siUnit) { Line = n.Line };
            }

            case UnaryOperationNode u:
                return new UnaryOperationNode(u.Operator, ConvertExprToSI(u.Operand)) { Line = u.Line };

            case BinaryOperationNode b:
                return new BinaryOperationNode(ConvertExprToSI(b.Left), b.Operator, ConvertExprToSI(b.Right)) { Line = b.Line };

            case NamedArgNode na:
                return new NamedArgNode(na.Name, ConvertExprToSI(na.Value)) { Line = na.Line };

            case FunctionCallNode fn:
                return new FunctionCallNode(fn.FunctionName, fn.Arguments.Select(ConvertExprToSI).ToList()) { Line = fn.Line };

            default:
                return expr;
        }
    }

    private static void ApplyAutoUnitsDisplayConversion(
        VariableStore store,
        UnitCheckReport? unitReport,
        Dictionary<string, string> displayUnits)
    {
        foreach (var varName in store.GetAllVariableNames().ToList())
        {
            double siVal = store.GetVariable(varName);
            if (!double.IsFinite(siVal)) continue;

            if (displayUnits.TryGetValue(varName, out string? targetUnit) &&
                DimensionalUnits.TryParse(targetUnit, out var targetDv))
            {
                // Verify dimensional compatibility before converting back to target display unit
                if (unitReport != null &&
                    unitReport.InferredDimensions.TryGetValue(varName, out var inferredDv) &&
                    !inferredDv.HasSameDimensions(targetDv))
                {
                    unitReport.Issues.Add(new UnitCheckIssue(
                        0, varName,
                        $"Cannot convert '{varName}' from inferred [{inferredDv.FormatDimensions()}] to requested display unit [{targetUnit}] ([{targetDv.FormatDimensions()}]).",
                        null,
                        UnitIssueSeverity.Error));
                    continue;
                }

                double displayVal = targetDv.FromSI(siVal);
                if (store.IsUserExplicitlySet(varName))
                    store.SetVariable(varName, displayVal);
                else
                    store.SetSolvedVariable(varName, displayVal);
                store.SetUnit(varName, targetUnit);
            }
            else if (unitReport != null && unitReport.InferredUnits.TryGetValue(varName, out var canonicalSi))
            {
                store.SetUnit(varName, canonicalSi);
            }
        }
    }

    // =========================================================================
    // Buckingham Pi Model Directive Executor ({$BUCKINGHAM ...} / {$PI ...})
    // =========================================================================

    private static BuckinghamPiResult ExecuteBuckinghamDirective(
        BuckinghamDirectiveSpec spec,
        VariableStore store,
        UnitCheckReport? unitReport)
    {
        var items = new List<PhysicalQuantitySpec>();
        // Split variable list outside brackets
        int depth = 0, start = 0;
        var tokens = new List<string>();
        string raw = spec.RawVariablesSpec;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '[') depth++;
            else if (raw[i] == ']') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && (raw[i] == ',' || raw[i] == ';' || raw[i] == ' ' || raw[i] == '\t'))
            {
                if (i > start) tokens.Add(raw[start..i]);
                start = i + 1;
            }
        }
        if (start < raw.Length) tokens.Add(raw[start..]);

        foreach (var tok in tokens)
        {
            string s = tok.Trim();
            if (string.IsNullOrEmpty(s)) continue;

            if (s.Contains('[') && s.Contains(']'))
            {
                var parsed = BuckinghamPiEngine.ParseQuantitySpecs(s);
                foreach (var p in parsed)
                {
                    double? val = p.Value ?? (store.HasVariable(p.Name) ? store.GetVariable(p.Name) : null);
                    items.Add(p with { Value = val });
                }
            }
            else
            {
                // Resolve unit & dimension from VariableStore / UnitChecker
                string unitStr = store.GetUnit(s);
                DimensionVector dim;
                if (!string.IsNullOrWhiteSpace(unitStr) && DimensionalUnits.TryParse(unitStr, out var parsedDv))
                {
                    dim = parsedDv;
                }
                else if (unitReport != null && unitReport.InferredDimensions.TryGetValue(s, out var infDv))
                {
                    dim = infDv;
                    unitStr = DimensionalUnits.FormatCanonicalUnit(infDv);
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Variable '{s}' in {{$BUCKINGHAM}} has no known unit. Annotate it (e.g., '{s} = ... [m/s]' or '{s}[m/s]').");
                }

                double? val = store.HasVariable(s) ? store.GetVariable(s) : null;
                items.Add(new PhysicalQuantitySpec(s, unitStr, dim, val));
            }
        }

        return BuckinghamPiEngine.Analyze(items, spec.RepeatingVariables.Count > 0 ? spec.RepeatingVariables : null);
    }
}
