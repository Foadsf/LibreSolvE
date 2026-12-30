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
    /// <summary>For Check/Format: reads the model, counts its equations and checks its units, but does not solve it.</summary>
    public bool CheckOnly { get; set; }
    public bool AutoUnits { get; set; }
    public Dictionary<string, double>? Overrides { get; set; }
    /// <summary>Text variables that are given outside the equations.</summary>
    public Dictionary<string, string>? TextOverrides { get; set; }
    /// <summary>Where $Import 'clipboard' reads. Without one, or when it is empty, the values must come from elsewhere.</summary>
    public Session.TextClipboard? Clipboard { get; set; }
    public UnitSystemConfig? InitialUnitSystem { get; set; }
    public EesPreprocessContext? PreprocessContext { get; set; }
    public Dictionary<string, string>? VariableUnits { get; set; }
    public EesDocument? SourceEesDocument { get; set; }
    /// <summary>What was entered on the Diagram window of the model.</summary>
    public Diagrams.DiagramInputs? DiagramInputs { get; set; }
    /// <summary>The last solution, which tells what variables such as Name.hide are; without it the values saved in the file.</summary>
    public Diagrams.DiagramValues? DiagramValues { get; set; }

    public LseRunOptions Clone()
    {
        var copy = (LseRunOptions)MemberwiseClone();
        copy.SolverSettings = SolverSettings.Clone();
        return copy;
    }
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
    /// <summary>Set when an equation gives another value than an input box of the Diagram window.</summary>
    public string? DiagramConflict => Notes.FirstOrDefault(n => n.StartsWith(OverruledInput, StringComparison.Ordinal));
    internal const string OverruledInput = "The Diagram window has ";

    /// <summary>What a user must know to judge the solution: values that did not come from the equations, then <see cref="Notes"/>.</summary>
    public IEnumerable<string> Remarks => BoundInputs.GroupBy(b => b.Source)
        .Select(g => $"Not set by the equations: {string.Join(", ", g.Select(b => $"{b.Name} = {b.Display}"))} ({g.Key})").Concat(Notes);
    /// <summary>State of table-based Integral(f, x) calls, carried from one Parametric Table run to the next.</summary>
    internal IReadOnlyList<StatementExecutor.TableIntegral> TableIntegrals { get; set; } = Array.Empty<StatementExecutor.TableIntegral>();
    /// <summary>The executor of this run, to evaluate its equations at other values.</summary>
    internal StatementExecutor? Executor { get; set; }
    /// <summary>The variables of the equations, also when these have no solution.</summary>
    public IReadOnlyList<string> VariableNames => (Store?.GetAllVariableNames() ?? Enumerable.Empty<string>()).Concat(Executor?.NamedVariables ?? Enumerable.Empty<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, VariableNameOrder.Instance).ToList();
    /// <summary>What the model asks a program to do with the solution: $Export, $SaveTable, $RunMacroAfter ... See <see cref="Session.ModelSession"/>.</summary>
    public IReadOnlyList<string> DataDirectives { get; set; } = Array.Empty<string>();
    /// <summary>The commands between $RunMacroAfter and $EndMacro.</summary>
    public string? MacroAfter { get; set; }
    public bool MacroAfterEveryRun { get; set; }
    public bool ParseSucceeded { get; set; }
    public bool SolveSucceeded { get; set; }
    public bool Succeeded => ParseSucceeded && SolveSucceeded;
    public string? FailureMessage { get; set; }
    /// <summary>The Parametric Table that supplies what is missing for a solution; null when it is not that.</summary>
    public string? NeedsTable { get; set; }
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
    private List<string>? _formattedEquations;
    /// <summary>The equations as in a book, made when someone looks at them.</summary>
    public List<string> FormattedEquations => Ast == null ? new() : _formattedEquations ??= FormattedEquationRenderer.RenderUnicode(Ast).ToList();
    internal string SourceText { get; set; } = "";
    internal string ExpandedText { get; set; } = "";
    /// <summary>The equations in mathematical notation with the comments between them, as the Formatted Equations window shows them.</summary>
    public List<Formatting.MathNotation.Entry> Notation(bool withNotes = true, bool withUnits = true)
        => Ast == null ? new() : Formatting.MathNotation.Of(Ast, SourceText, ExpandedText, withNotes, withUnits);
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
    /// <summary>Values given outside the equations or read by $Import.</summary>
    internal Dictionary<string, double> GivenNumbers { get; init; } = new();
    internal Dictionary<string, string> GivenTexts { get; init; } = new();
    internal IReadOnlyList<string> DataDirectives { get; init; } = Array.Empty<string>();
    /// <summary>i or j with $Complex On.</summary>
    internal string? ComplexUnit { get; init; }
    /// <summary>What reading the text gave rise to say.</summary>
    internal IReadOnlyList<string> Remarks { get; init; } = Array.Empty<string>();
    internal string? MacroAfter { get; init; }
    internal bool MacroAfterEveryRun { get; init; }
    internal UnitSystemConfig? InitialUnitSystem { get; init; }
    internal LookupTableStore? LookupTables { get; init; }
    internal bool FailOnUnitMismatch { get; init; }
    internal string? BaseDirectory { get; init; }
    internal string? ModelPath { get; init; }
    internal EesDocument? SourceEesDocument { get; init; }
    internal Diagrams.DiagramInputs? DiagramInputs { get; init; }
    /// <summary>Text variables set outside the equations.</summary>
    internal IReadOnlyDictionary<string, string>? Texts { get; set; }

    /// <summary>The unit check of the first table run; the runs of a table differ in values, not in units.</summary>
    internal Tuple<int, UnitCheckReport>? TableUnitCheck { get; set; }

    /// <summary>The equations with their loops written out, from the first run.</summary>
    internal ExpandedStatements? Expansion { get; set; }
}

/// <summary>
/// Unified high-level entry point for LibreSolvE.Core used by CLI, TUI, GUI,
/// and Conformance tests so every frontend executes the exact same pipeline.
/// </summary>
public static partial class LseEngine
{
    // .NET keeps 15 patterns by default and would build most of ours anew for every solve.
    static LseEngine() => Regex.CacheSize = Math.Max(Regex.CacheSize, 512);

    public static EesFileNode ParseToAst(string sourceText)
    {
        var lines = SourceLines.Of(sourceText);
        var reader = new EquationReader(sourceText, lines);
        var file = new EesFileNode();
        AntlrInputStream? characters = null;
        (int Index, int Line)? before = null;
        while (!reader.AtEnd)
        {
            var place = reader.Place;
            if (!reader.AtDefinition && reader.Next() is { } statement) { file.Statements.Add(statement); before = place; continue; }
            characters ??= new AntlrInputStream(sourceText);
            if (reader.AtDefinition && Definition(characters, place, lines, file) is { } next)
            {
                if (next < 0) break;
                before = null;
                if (reader.ContinueAt(next)) continue;
                place = reader.Place;
            }
            // From the statement before, because the words of a message depend on what a mistake comes after.
            if (before != null) file.Statements.RemoveAt(file.Statements.Count - 1);
            Add(ParseByGrammar(characters, before ?? place, lines), file);
            break;
        }
        return file;
    }

    /// <summary>What the grammar files alone make of a text. <see cref="ParseToAst"/> gives the same, faster.</summary>
    internal static EesFileNode ParseByGrammar(string sourceText) => ParseByGrammar(new AntlrInputStream(sourceText), (0, 1), SourceLines.Of(sourceText));

    /// <summary>
    /// Two-stage parsing: the fast SLL prediction accepts nearly every valid text, and whatever it accepts is what full LL
    /// prediction gives. Only a text it rejects is parsed again, with full prediction and error reporting.
    /// </summary>
    private static EesFileNode ParseByGrammar(AntlrInputStream characters, (int Index, int Line) from, SourceLines? lines)
    {
        var errorListener = new BetterErrorListener(lines);
        var parser = FastParser(characters, from, errorListener);
        var tokens = (CommonTokenStream)parser.TokenStream;
        EesParser.EesFileContext tree;
        try { tree = parser.eesFile(); }
        catch (Antlr4.Runtime.Misc.ParseCanceledException)
        {
            tokens.Seek(0);
            parser.Reset();
            parser.AddErrorListener(errorListener);
            parser.ErrorHandler = new DefaultErrorStrategy();
            parser.Interpreter.PredictionMode = Antlr4.Runtime.Atn.PredictionMode.LL;
            tree = parser.eesFile();
        }
        UseOwnLines(tokens, lines);
        return (EesFileNode)new AstBuilderVisitor().VisitEesFile(tree);
    }

    private static EesParser FastParser(AntlrInputStream characters, (int Index, int Line) from, BetterErrorListener errorListener)
    {
        characters.Seek(from.Index);
        int column = 0;
        while (column < from.Index && characters.LA(-1 - column) != '\n') column++;
        var lexer = new EesLexer(characters) { Line = from.Line, Column = column };
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errorListener);
        var parser = new EesParser(new CommonTokenStream(lexer)) { ErrorHandler = new BailErrorStrategy() };
        parser.RemoveErrorListeners();
        parser.Interpreter.PredictionMode = Antlr4.Runtime.Atn.PredictionMode.SLL;
        return parser;
    }

    /// <summary>
    /// Reads one function, procedure or subprogram and tells where the text goes on, -1 for its end. Null when that is not certain: with a
    /// mistake, or when more follows on the line of its END.
    /// </summary>
    private static int? Definition(AntlrInputStream characters, (int Index, int Line) from, SourceLines? lines, EesFileNode file)
    {
        try
        {
            var parser = FastParser(characters, from, new BetterErrorListener(lines));
            var tokens = (CommonTokenStream)parser.TokenStream;
            var item = parser.topLevelItem();
            var next = tokens.LT(1);
            if (next.Type != TokenConstants.EOF && tokens.LT(-1).Type != EesLexer.SEMI) return null;
            UseOwnLines(tokens, lines);
            switch (new AstBuilderVisitor().Visit(item))
            {
                case FunctionDefNode function: file.Functions.Add(function); break;
                case ProcedureDefNode procedure: file.Procedures.Add(procedure); break;
                case SubprogramDefNode subprogram: file.Subprograms.Add(subprogram); break;
                default: return null;
            }
            return next.Type == TokenConstants.EOF ? -1 : next.StartIndex;
        }
        catch (Exception mistake) when (mistake is Antlr4.Runtime.Misc.ParseCanceledException or ParsingException) { return null; }
    }

    private static void UseOwnLines(CommonTokenStream tokens, SourceLines? lines)
    {
        if (lines != null) foreach (var token in tokens.GetTokens().OfType<CommonToken>()) token.Line = lines.Own(token.Line);
    }

    private static void Add(EesFileNode part, EesFileNode whole)
    {
        whole.Functions.AddRange(part.Functions);
        whole.Procedures.AddRange(part.Procedures);
        whole.Subprograms.AddRange(part.Subprograms);
        whole.Statements.AddRange(part.Statements);
    }

    /// <summary>The version of LibreSolvE, as every frontend shows it.</summary>
    public static string Version { get; } = typeof(LseEngine).Assembly.GetName().Version!.ToString(3);

    public static EesDocument LoadFile(string path) => EesBinaryCodec.ReadFile(path);

    /// <summary>Opens and solves a binary .EES, compressed .EEZ, text .ees/.lse/.txt or EngineeringSuite .ris file.</summary>
    public static LseExecutionResult RunFile(string path, LseRunOptions? options = null)
        => RunDocument(EesBinaryCodec.ReadFile(path), path, options);

    /// <summary>Evaluates the equations once at the solution and keeps what the property functions have to say about it.</summary>
    private static IReadOnlyList<string> NotesOf(StatementExecutor executor, VariableStore store)
        => Properties.PropertyNotes.Collect(() => executor.EvaluateAt(store.GetAllVariableNames().ToDictionary(n => n, store.GetVariable, StringComparer.OrdinalIgnoreCase)))
            .Concat(executor.DiagramInputs is not { } boxes || executor.InTableRun ? Array.Empty<string>()
                : boxes.Numbers.Where(b => store.TryGetVariable(b.Key, out double used) && Math.Abs(used - b.Value) > 1e-6 * Math.Max(Math.Abs(used), Math.Abs(b.Value)))
                    .Select(b => FormattableString.Invariant($"{LseExecutionResult.OverruledInput}{b.Value:G6} for {b.Key}, but the equations set it to {store.GetVariable(b.Key):G6}. Remove that equation, or put it between {{ }}, to use the input box."))).ToList();

    /// <summary>Solves a loaded document. <paramref name="path"/> resolves its relative $Include and lookup files.</summary>
    public static LseExecutionResult RunDocument(EesDocument doc, string path, LseRunOptions? options = null)
    {
        var (source, opts) = PrepareDocument(doc, path, options);
        var res = Run(source, opts);
        if (res.SolveReport is { Underspecified: true } rep && doc.ParametricTables.FirstOrDefault(t => t.InputColumns.Any(c => rep.FreeVariables.Contains(c, StringComparer.OrdinalIgnoreCase))) is { } table)
        {
            res.NeedsTable = table.Name;
            res.FailureMessage += $" Parametric Table '{table.Name}' supplies {string.Join(", ", table.InputColumns)}: solve the table instead (F3, or --solve-table).";
        }
        return res;
    }

    /// <summary>The source text and run options for a document, with everything stored outside its Equations window.</summary>
    public static (string Source, LseRunOptions Options) PrepareDocument(EesDocument doc, string path, LseRunOptions? options)
    {
        var opts = new LseRunOptions
        {
            SolverSettings = options?.SolverSettings.Clone() ?? new SolverSettings(),
            BaseDirectory = options?.BaseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(path)),
            ModelPath = options?.ModelPath ?? Path.GetFullPath(path),
            LookupTables = options?.LookupTables ?? doc.EmbeddedLookupTables,
            FailOnUnitMismatch = options?.FailOnUnitMismatch ?? false,
            AutoUnits = options?.AutoUnits ?? false,
            Overrides = options?.Overrides,
            TextOverrides = options?.TextOverrides,
            Clipboard = options?.Clipboard,
            InitialUnitSystem = options?.InitialUnitSystem ?? (doc.IsBinarySource ? doc.UnitSystem : null),
            PreprocessContext = options?.PreprocessContext,
            VariableUnits = options?.VariableUnits,
            DiagramValues = options?.DiagramValues,
            SourceEesDocument = doc.IsBinarySource || doc.Diagram != null ? doc : options?.SourceEesDocument
        };
        string source = doc.EquationsText;
        if (doc.IsBinarySource)
        {
            doc.ApplyToOptions(opts);
            source = doc.ToLseSource(includeMetadataDirectives: true);
        }
        if (doc.Diagram is { IsShown: true } diagram)
        {
            var inputs = opts.DiagramInputs = diagram.Inputs(options?.DiagramValues ?? Diagrams.DiagramValues.Of(doc, null));
            opts.PreprocessContext ??= new EesPreprocessContext { BaseDirectory = opts.BaseDirectory, InitialUnitSystem = opts.InitialUnitSystem, InDiagramWindow = true };
            foreach (var (name, text) in inputs.Texts) opts.PreprocessContext.StringVariables.TryAdd(name, text);
            foreach (Match m in Regex.Matches(inputs.Statements, @"(?<![\w.])([A-Za-z]\w*\$)\s*=\s*'([^'\r\n]*)'")) opts.PreprocessContext.StringVariables.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
            string statements = inputs.Statements;
            if (Regex.Match(statements, @"(?im)(^|;)[ \t]*(\$UnitSystem[^;\r\n]*)") is { Success: true } units && !Regex.IsMatch(doc.EquationsText, @"(?mi)^\s*\$UnitSystem\b"))
            {
                source = new Regex(@"(?m)^\$UnitSystem [^\r\n]*").Replace(source, _ => units.Groups[2].Value.Trim(), 1);
                statements = statements.Remove(units.Groups[2].Index, units.Groups[2].Length);
            }
            if (statements.Trim().Length > 0) source += "\r\n" + statements;
        }
        return (source, opts);
    }

    /// <summary>Names the $Input and $Import values nobody supplied; they are never made up.</summary>
    private static string MissingInputs(IReadOnlyList<string> requested, VariableStore store)
    {
        var missing = requested.Where(v => v.EndsWith('$') ? !store.HasStringVariable(v) : !store.IsUserExplicitlySet(v)).ToList();
        return missing.Count == 0 ? "" : $" The model reads {string.Join(", ", missing)} from outside ($Input or $Import); supply a value, for example with --set {missing[0]}=...";
    }

    /// <summary>The Diagram window texts a model read because its equations use those string variables without defining them.</summary>
    private static IEnumerable<InputBinding> DiagramTextInputs(EesDocument? doc, Diagrams.DiagramInputs? inputs, EesFileNode ast, VariableStore store)
    {
        if (doc == null || inputs == null) yield break;
        var assigned = new HashSet<string>(ast.Statements.OfType<EquationNode>().Select(e => e.LeftHandSide).OfType<VariableNode>().Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, text) in inputs.Texts)
            if (!assigned.Contains(name) && store.GetStringVariable(name) == text && Regex.IsMatch(doc.EquationsText, @"(?<![A-Za-z0-9_])" + Regex.Escape(name), RegexOptions.IgnoreCase))
                yield return new InputBinding(name, double.NaN, Diagrams.DiagramInputs.Source) { Text = text };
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

            foreach (var (name, text) in options.TextOverrides ?? new()) ppCtx.StringVariables[name] = text;

            var pp = EesPreprocessor.Process(sourceText, ppCtx);
            (result.DataDirectives, result.MacroAfter, result.MacroAfterEveryRun) = (pp.DataDirectives, pp.MacroAfterSource, pp.MacroAfterEveryRun);
            string expandedSource = pp.ExpandedSource;
            // A long text is read while its directives and units are looked up.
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
            (result.SourceText, result.ExpandedText) = (sourceText, expandedSource);

            var activeLookupTables = options.LookupTables ?? new LookupTableStore();
            var (givenNumbers, givenTexts) = Session.InputDirectives.Read(pp.DataDirectives, fileNode, options, activeLookupTables);

            // Canonical Continuum PDE lowering (if {$PDE ...} directives are present)
            var (execAst, pdeInfo) = PdeDiscretizer.TryLower(fileNode, expandedSource, ParseToAst, givenNumbers);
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
                foreach (var info in VariableDirective.In(execAst).Where(i => i.Units != null))
                    foreach (string name in info.IsWholeArray ? autoDisplayUnits.Keys.Where(info.Names).Append(info.Name).ToList() : info.Targets()) autoDisplayUnits[name] = info.Units!;
                execAst = ConvertAstLiteralsToCoherentSI(execAst, autoDisplayUnits);
            }

            var settings = options.SolverSettings.Clone();
            settings.LooksForFreeVariables = options.Overrides == null;
            if (superset.RequestedSolver.HasValue) settings.SolverType = superset.RequestedSolver.Value;
            if (pdeInfo?.RequestedOdeMethod.HasValue == true) settings.OdeMethod = pdeInfo.RequestedOdeMethod.Value;
            if (superset.RequestedOdeMethod.HasValue) settings.OdeMethod = superset.RequestedOdeMethod.Value;
            if (superset.RequestedTolerance.HasValue) settings.Tolerance = superset.RequestedTolerance.Value;
            if (superset.RequestedMaxIterations.HasValue) settings.MaxIterations = superset.RequestedMaxIterations.Value;
            Session.InputDirectives.ApplyStopCriteria(pp.DataDirectives, settings);
            foreach (var kvp in superset.Guesses) settings.SetGuessValue(kvp.Key, kvp.Value);
            foreach (var kvp in superset.Bounds) settings.SetBounds(kvp.Key, kvp.Value.Min, kvp.Value.Max);
            foreach (var (name, guess, lower, upper) in superset.Sources) settings.SetSources(name, guess, lower, upper);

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

            foreach (var (name, value) in givenNumbers) store.SetVariable(name, value);
            foreach (var (name, text) in givenTexts) store.SetStringVariable(name, text);

            var executor = new StatementExecutor(store, registry, settings)
            {
                BaseDirectory = options.BaseDirectory,
                ModelPath = options.ModelPath,
                SourceEesDocument = options.SourceEesDocument,
                DiagramInputs = options.DiagramInputs,
                ComplexUnit = pp.ComplexUnit,
                GivenToComplex = givenNumbers,
                CheckOnly = options.CheckOnly
            };
            if (options.DiagramInputs != null)
            {
                foreach (var kvp in options.DiagramInputs.Texts)
                    if (!store.HasStringVariable(kvp.Key))
                        store.SetStringVariable(kvp.Key, kvp.Value);
            }
            UserlibLoader.LoadInto(execAst, expandedSource, options.BaseDirectory, activeLookupTables, ParseToAst);
            executor.LookupTables = activeLookupTables;

            if (SolverTrace.From(pp.DataDirectives, settings) is { } trace) settings.Trace = trace;
            executor.Execute(execAst, superset.PlotCommands);
            bool solved = !options.CheckOnly && executor.SolveRemainingAlgebraicEquations();
            bool ok = solved && !executor.HasErrors;
            settings.Trace?.WriteTo(activeLookupTables);
            if (ok) executor.CombineComplex();

            // Execute post-solve $DoLast ... $EndDoLast block if present and primary solve converged
            if (ok && !string.IsNullOrWhiteSpace(pp.DoLastSource))
            {
                var doLastAst = ParseToAst(pp.DoLastSource);
                var doLastExec = new StatementExecutor(store, registry, settings) { ComplexUnit = pp.ComplexUnit };
                if (options.LookupTables != null) doLastExec.LookupTables = options.LookupTables;
                doLastExec.Execute(doLastAst, null);
                doLastExec.SolveRemainingAlgebraicEquations();
                doLastExec.CombineComplex();
            }

            if (ok) Session.InputDirectives.CopyToLookups(pp.DataDirectives, store, activeLookupTables, options.BaseDirectory);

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
            result.BoundInputs = executor.BoundInputs.Concat(DiagramTextInputs(options.SourceEesDocument, options.DiagramInputs, execAst, store)).ToList();
            if (ok) result.Notes = pp.Remarks.Concat(NotesOf(executor, store)).Concat(executor.LastSolveReport?.Remarks ?? new()).ToList();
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
            else if (options.CheckOnly)
                result.FailureMessage = executor.HasErrors ? string.Join("; ", executor.ExecutionErrors) : null;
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
            result.FailureMessage = $"{ex.GetType().Name}: {Evaluation.CallTrace.Describe(ex)}";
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
        foreach (var (name, text) in options.TextOverrides ?? new()) ppCtx.StringVariables[name] = text;

        var pp = EesPreprocessor.Process(sourceText, ppCtx);
        string expandedSource = pp.ExpandedSource;
        var superset = SupersetDirectiveParser.Extract(expandedSource);
        var unitsDict = UnitParser.ExtractUnitsFromSource(expandedSource);
        foreach (var (name, unit) in options.VariableUnits ?? new())
            if (!string.IsNullOrWhiteSpace(unit)) unitsDict[name] = unit;
        var fileNode = ParseToAst(expandedSource);
        var preparedTables = options.LookupTables ?? new LookupTableStore();
        var (givenNumbers, givenTexts) = Session.InputDirectives.Read(pp.DataDirectives, fileNode, options, preparedTables);
        var (execAst, pdeInfo) = PdeDiscretizer.TryLower(fileNode, expandedSource, ParseToAst, givenNumbers);

        bool autoUnits = options.AutoUnits || superset.AutoUnits ||
            Regex.IsMatch(expandedSource, @"(?mi)^\s*\$AutoUnits\b");
        Dictionary<string, string>? autoDisplayUnits = null;
        if (autoUnits)
        {
            autoDisplayUnits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in unitsDict) autoDisplayUnits[kvp.Key] = kvp.Value;
            foreach (var kvp in superset.DisplayUnits) autoDisplayUnits[kvp.Key] = kvp.Value;
            foreach (var info in VariableDirective.In(execAst).Where(i => i.Units != null))
                foreach (string name in info.IsWholeArray ? autoDisplayUnits.Keys.Where(info.Names).Append(info.Name).ToList() : info.Targets()) autoDisplayUnits[name] = info.Units!;
            execAst = ConvertAstLiteralsToCoherentSI(execAst, autoDisplayUnits);
        }

        var settings = options.SolverSettings.Clone();
        if (superset.RequestedSolver.HasValue) settings.SolverType = superset.RequestedSolver.Value;
        if (pdeInfo?.RequestedOdeMethod.HasValue == true) settings.OdeMethod = pdeInfo.RequestedOdeMethod.Value;
        if (superset.RequestedOdeMethod.HasValue) settings.OdeMethod = superset.RequestedOdeMethod.Value;
        if (superset.RequestedTolerance.HasValue) settings.Tolerance = superset.RequestedTolerance.Value;
        if (superset.RequestedMaxIterations.HasValue) settings.MaxIterations = superset.RequestedMaxIterations.Value;
        Session.InputDirectives.ApplyStopCriteria(pp.DataDirectives, settings);
        foreach (var kvp in superset.Guesses) settings.SetGuessValue(kvp.Key, kvp.Value);
        foreach (var kvp in superset.Bounds) settings.SetBounds(kvp.Key, kvp.Value.Min, kvp.Value.Max);
        foreach (var (name, guess, lower, upper) in superset.Sources) settings.SetSources(name, guess, lower, upper);

        EesFileNode? doLastAst = !string.IsNullOrWhiteSpace(pp.DoLastSource) ? ParseToAst(pp.DoLastSource) : null;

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
            GivenNumbers = givenNumbers,
            GivenTexts = givenTexts,
            DataDirectives = pp.DataDirectives,
            ComplexUnit = pp.ComplexUnit,
            Remarks = pp.Remarks,
            MacroAfter = pp.MacroAfterSource,
            MacroAfterEveryRun = pp.MacroAfterEveryRun,
            InitialUnitSystem = options.InitialUnitSystem,
            LookupTables = preparedTables,
            FailOnUnitMismatch = options.FailOnUnitMismatch,
            BaseDirectory = options.BaseDirectory,
            ModelPath = options.ModelPath,
            SourceEesDocument = options.SourceEesDocument,
            DiagramInputs = options.DiagramInputs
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
        => RunPrepared(model, overrides, settingsOverride, stringOverrides, inTableRun, previousTableIntegrals, null);

    internal static LseExecutionResult RunPrepared(PreparedLseModel model, IReadOnlyDictionary<string, double>? overrides, SolverSettings? settingsOverride, IReadOnlyDictionary<string, string>? stringOverrides,
        bool inTableRun, IReadOnlyList<StatementExecutor.TableIntegral>? previousTableIntegrals, IReadOnlyList<UncertaintyResult>? uncertainties)
    {
        var sw = Stopwatch.StartNew();
        var result = new LseExecutionResult { ParseSucceeded = true, Ast = model.ExecAst, AutoUnitsApplied = model.AutoUnits, DataDirectives = model.DataDirectives, MacroAfter = model.MacroAfter, MacroAfterEveryRun = model.MacroAfterEveryRun };
        try
        {
            var settings = settingsOverride ?? model.BaseSettings.Clone();
            var store = new VariableStore();
            var registry = new FunctionRegistry { Uncertainties = uncertainties };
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

            foreach (var (name, value) in model.GivenNumbers) store.SetVariable(name, value);
            foreach (var (name, text) in model.GivenTexts) store.SetStringVariable(name, text);
            if (overrides != null)
                foreach (var kvp in overrides)
                    store.SetVariable(kvp.Key, kvp.Value);

            stringOverrides ??= model.Texts;
            if (stringOverrides != null)
                foreach (var kvp in stringOverrides)
                    store.SetStringVariable(kvp.Key, kvp.Value);
            if (model.DiagramInputs != null)
                foreach (var kvp in model.DiagramInputs.Texts)
                    if (!store.HasStringVariable(kvp.Key))
                        store.SetStringVariable(kvp.Key, kvp.Value);

            var executor = new StatementExecutor(store, registry, settings) { BaseDirectory = model.BaseDirectory, ModelPath = model.ModelPath, SourceEesDocument = model.SourceEesDocument, DiagramInputs = model.DiagramInputs, InTableRun = inTableRun, PreviousTableIntegrals = previousTableIntegrals ?? Array.Empty<StatementExecutor.TableIntegral>(),
                ComplexUnit = model.ComplexUnit, GivenToComplex = model.ComplexUnit == null || overrides == null ? model.GivenNumbers : new Dictionary<string, double>(model.GivenNumbers.Where(g => !overrides.ContainsKey(g.Key)).Concat(overrides), StringComparer.OrdinalIgnoreCase) };
            if (model.LookupTables != null) executor.LookupTables = model.LookupTables;
            if (inTableRun) executor.EarlierUnitCheck = model.TableUnitCheck;
            executor.Expansion = model.Expansion;

            executor.Execute(model.ExecAst, null);
            model.Expansion ??= executor.Expansion;
            if (inTableRun && executor.LastUnitReport != null) model.TableUnitCheck ??= Tuple.Create(executor.ExpandedEquationCount, executor.LastUnitReport);
            bool solved = executor.SolveRemainingAlgebraicEquations();
            bool ok = solved && !executor.HasErrors;
            if (ok) executor.CombineComplex();

            if (ok && model.DoLastAst != null)
            {
                var doLastExec = new StatementExecutor(store, registry, settings) { ComplexUnit = model.ComplexUnit };
                if (model.LookupTables != null) doLastExec.LookupTables = model.LookupTables;
                doLastExec.Execute(model.DoLastAst, null);
                doLastExec.SolveRemainingAlgebraicEquations();
                doLastExec.CombineComplex();
            }

            if (model.AutoUnits && ok && model.AutoDisplayUnits != null)
                ApplyAutoUnitsDisplayConversion(store, executor.LastUnitReport, model.AutoDisplayUnits);

            result.Store = store;
            result.IntegralTable = executor.GetIntegralTableData();
            if (ok && inTableRun) result.TableIntegrals = executor.CompletedTableIntegrals();
            result.Executor = executor;
            result.BoundInputs = executor.BoundInputs.Concat(DiagramTextInputs(model.SourceEesDocument, model.DiagramInputs, model.ExecAst, store)).ToList();
            if (ok && !(inTableRun && store.GetVariable("TableRun#") > 1)) result.Notes = model.Remarks.Concat(NotesOf(executor, store)).ToList();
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
            result.FailureMessage = $"{ex.GetType().Name}: {Evaluation.CallTrace.Describe(ex)}";
        }
        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        return result;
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
                    return new DirectiveNode(VariableDirective.InSI(dir.Text)) { Line = dir.Line };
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

            if (!displayUnits.TryGetValue(varName, out string? targetUnit) && varName.EndsWith(']')) displayUnits.TryGetValue(varName[..varName.IndexOf('[')] + "[]", out targetUnit);
            if (targetUnit?.EndsWith('$') == true && store.HasStringVariable(targetUnit)) targetUnit = store.GetStringVariable(targetUnit);
            if (targetUnit != null && DimensionalUnits.TryParse(targetUnit, out var targetDv))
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
