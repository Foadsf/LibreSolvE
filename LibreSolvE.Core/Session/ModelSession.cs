using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A model that is open, with its tables, plots, clipboard and latest solution. The engine only calculates;
/// a session also carries out what the model asks for afterwards: $Export, $SaveTable, $RunMacroAfter and so on.
/// </summary>
public sealed partial class ModelSession
{
    public EesDocument Document { get; private set; }
    public string ModelPath { get; private set; }
    /// <summary>Where relative file names start.</summary>
    public string Folder { get; set; }
    public LseRunOptions Options { get; private set; }
    public LookupTableStore Tables { get; private set; }
    public LseExecutionResult? Solution { get; private set; }
    public ParametricTableResult? TableResult { get; private set; }
    public List<SessionPlot> Plots { get; } = new();
    public IReadOnlyList<UncertaintyResult> Uncertainties { get; private set; } = Array.Empty<UncertaintyResult>();
    public TextClipboard Clipboard { get; set; } = new();
    /// <summary>What was done outside the model, such as files that were written.</summary>
    public List<string> Messages { get; } = new();
    /// <summary>Whether $RunMacroAfter is carried out.</summary>
    public bool RunsMacros { get; set; } = true;
    /// <summary>Lets a macro delete, rename and replace files other than the data files it exports.</summary>
    public bool MayChangeFiles { get; set; }
    /// <summary>Lets a macro start other programs.</summary>
    public bool MayRunPrograms { get; set; }
    /// <summary>Asks the user: the captions of the buttons and the question; returns the number of the button, from 1.</summary>
    public Func<IReadOnlyList<string>, string, int>? Ask { get; set; }
    /// <summary>Saves a plot as a picture in a format that is not SVG. Returns false when it cannot.</summary>
    public Func<PlotData, string, bool>? SavePicture { get; set; }
    public CancellationToken Cancellation { get; set; }
    /// <summary>Asks for the value of an $Input variable: its name, the prompt and the last answer; null when the user cancels.</summary>
    public Func<string, string, string, string?>? AskValue { get; set; }
    private readonly Dictionary<string, string> _answers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Variables that a macro has set.</summary>
    public Dictionary<string, double> Numbers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

    private ModelScope? _scope;
    private bool _inMacro;

    public ModelSession(EesDocument document, string path, LseRunOptions? options = null)
    {
        (Document, ModelPath) = (document, Path.GetFullPath(path));
        Options = options?.Clone() ?? new LseRunOptions();
        Folder = Options.BaseDirectory ?? Path.GetDirectoryName(ModelPath)!;
        Tables = Options.LookupTables ?? document.EmbeddedLookupTables;
        LoadPlots();
    }

    public ModelSession(string path, LseRunOptions? options = null) : this(EesBinaryCodec.ReadFile(path), path, options) { }

    /// <summary>
    /// Takes over the same model after it was edited. The variables, tables and plots that macros made stay.
    /// </summary>
    /// <param name="path">Its file, which is another one after Save As.</param>
    public void Refresh(EesDocument document, LseRunOptions options, string path)
    {
        MoveTo(path);
        Kept = null;
        (Document, Options) = (document, options.Clone());
        Tables = Options.LookupTables ?? document.EmbeddedLookupTables;
        Messages.Clear();
        _scope = null;
    }

    /// <summary>The model has another file now, and takes the text of its report along.</summary>
    public void MoveTo(string path)
    {
        path = Path.GetFullPath(path);
        if (path == ModelPath) return;
        string? report = HasReport ? ReportText : null;
        (ModelPath, Folder) = (path, Path.GetDirectoryName(path)!);
        if (report != null && !File.Exists(ReportPath)) ReportText = report;
    }

    /// <summary>The equations and the <see cref="Contents"/> as a file has them that was opened or saved here since the last <see cref="Refresh"/>.</summary>
    public (string Text, string Contents)? Kept { get; private set; }

    /// <summary>The tables and plots in a form that differs after any change to them. What a table calculated does not count.</summary>
    public string Contents()
    {
        var text = new StringBuilder();
        void Add(GridTable table)
        {
            text.Append(table.Name).Append('\n');
            for (int c = 0; c < table.ColumnCount; c++) text.Append(table.Heading(c)).Append(table.FormatOf(c)).Append('\t');
            for (int r = 0; r < table.RowCount; r++)
                for (int c = 0; c < table.ColumnCount; c++) text.Append(c == 0 ? '\n' : '\t').Append(table.IsEntered(r, c) ? table.EditText(r, c) : "");
        }
        foreach (var table in Document.ParametricTables) Add(new ParametricGrid(table, _ => ""));
        foreach (var table in Tables.GetAllTables()) if (!table.IsParametric) Add(new LookupGrid(table));
        foreach (var plot in Plots) text.Append('\n').Append(plot.Name).Append(plot.Changes);
        return text.ToString();
    }

    /// <summary>
    /// The session as it is now, for when a calculation is stopped: the stopped one may go on for a while and still change what it has.
    /// Connections such as serial ports stay with this one.
    /// </summary>
    public ModelSession Twin()
    {
        var twin = new ModelSession(this);
        twin.Plots.AddRange(Plots.Select(p => p.For(twin)));
        foreach (var (name, value) in Numbers) twin.Numbers[name] = value;
        foreach (var (name, value) in Texts) twin.Texts[name] = value;
        foreach (var (name, value) in _answers) twin._answers[name] = value;
        return twin;
    }

    private ModelSession(ModelSession other)
    {
        (Document, ModelPath, Folder, Options, Tables, Solution, TableResult, Uncertainties) = (other.Document, other.ModelPath, other.Folder, other.Options.Clone(), other.Tables, other.Solution, other.TableResult, other.Uncertainties);
        (Clipboard, RunsMacros, Ask, SavePicture, AskValue, Printing) = (other.Clipboard, other.RunsMacros, other.Ask, other.SavePicture, other.AskValue, other.Printing);
    }

    public void Open(string path)
    {
        Document = EesBinaryCodec.ReadFile(path);
        ModelPath = Path.GetFullPath(path);
        Folder = Path.GetDirectoryName(ModelPath)!;
        Reset();
        Kept = (Document.EquationsText, Contents());
    }

    public void New()
    {
        Document = new EesDocument();
        ModelPath = Path.Combine(Folder, "untitled.lse");
        Reset();
        Kept = ("", Contents());
    }

    private void Reset()
    {
        Tables = Document.EmbeddedLookupTables;
        Options.SolverSettings = new SolverSettings();
        (Options.VariableUnits, Options.InitialUnitSystem, Options.SourceEesDocument, Options.PreprocessContext) = (null, null, null, null);
        (Solution, TableResult, _scope) = (null, null, null);
        LoadPlots();
    }

    private void LoadPlots()
    {
        Plots.Clear();
        for (int i = 0; i < Document.Plots.Count; i++)
        {
            int index = i;
            string title = Document.Plots[i].Title;
            Plots.Add(new SessionPlot(title.Length > 0 ? title : $"Plot {i + 1}", this, s => s!.Document.CurrentPlots(s.Solution, s.TableResult)[index]) { FileIndex = i });
        }
    }

    // ------------------------------------------------------------------ solving

    private LseRunOptions RunOptions()
    {
        var options = Options.Clone();
        options.LookupTables = Tables;
        options.Clipboard = Clipboard;
        options.BaseDirectory = Folder;
        options.SolverSettings.Cancellation = Cancellation;
        options.DiagramValues ??= DiagramValues;
        if (Numbers.Count > 0) options.Overrides = Merged(options.Overrides, Numbers);
        if (Texts.Count > 0) options.TextOverrides = Merged(options.TextOverrides, Texts);
        AskForInputs(options);
        return options;
    }

    /// <summary>$Input: a value that the user enters counts as an equation of the main program.</summary>
    private void AskForInputs(LseRunOptions options)
    {
        if (AskValue == null || !Document.EquationsText.Contains("$Input", StringComparison.OrdinalIgnoreCase)) return;
        foreach (var (name, prompt) in EesPreprocessor.Process(Document.EquationsText, new EesPreprocessContext { BaseDirectory = Folder }).InputPrompts)
        {
            if (options.Overrides?.ContainsKey(name) == true || options.TextOverrides?.ContainsKey(name) == true) continue;
            string question = prompt;
            while (true)
            {
                string answer = AskValue(name, question, _answers.GetValueOrDefault(name, "")) ?? throw new InvalidOperationException($"No value was entered for {name}.");
                if (ModelScope.IsText(name)) options.TextOverrides = Merged(options.TextOverrides, new() { [name] = answer.Trim().Trim('\'') });
                else if (double.TryParse(answer, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) options.Overrides = Merged(options.Overrides, new() { [name] = value });
                else { question = $"'{answer}' is not a number. {prompt}"; continue; }
                _answers[name] = answer;
                break;
            }
        }
    }

    private static Dictionary<string, T> Merged<T>(Dictionary<string, T>? first, Dictionary<string, T> then)
    {
        var all = new Dictionary<string, T>(first ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in then) all[name] = value;
        return all;
    }

    /// <summary>Solves the equations with the variables that were assigned, and does what they ask for afterwards.</summary>
    public LseExecutionResult Solve()
    {
        NeedNoConflict();
        var result = LseEngine.RunDocument(Document, ModelPath, RunOptions());
        Finish(result);
        return result;
    }

    /// <summary>A variable that a macro sets cannot be set by the equations as well.</summary>
    private void NeedNoConflict()
    {
        if (Numbers.Count + Texts.Count == 0) return;
        foreach (Match m in Regex.Matches(EesPreprocessorText(), @"(?m)^[ \t]*([A-Za-z][\w#]*\$?(?:\[\d+(?:,\d+)*\])?)\s*=\s*('[^'\r\n]*'|[-+.\d][\d.eE+-]*)\s*(\[[^\]]*\]\s*)?(;|$)"))
            if (Numbers.ContainsKey(m.Groups[1].Value) || Texts.ContainsKey(m.Groups[1].Value))
                throw new InvalidOperationException($"{m.Groups[1].Value} is set by the macro and by the equations. Remove one of them, or use Reset {m.Groups[1].Value} in the macro.");
    }

    private string EesPreprocessorText() => Regex.Replace(Document.EquationsText, "\"[^\"]*\"|\\{[^}]*\\}|//[^\n]*", "").Replace("\r", "");

    /// <summary>Takes over a solution, also one that was calculated elsewhere, and carries out the directives of the model.</summary>
    public void Finish(LseExecutionResult result)
    {
        Solution = result;
        _scope = null;
        if (!result.Succeeded) return;
        if (result.Store != null) Document.Diagram?.Forget(result.Store);
        UpdatePlots();
        RunDirectives(result, new[] { result });
        if (RunsMacros && !_inMacro) RunMacroAfter(result);
    }

    public ParametricTableResult SolveTable(EesParametricTable table, TableRunOptions? how = null)
    {
        NeedNoConflict();
        how ??= new TableRunOptions();
        // With /A the macro may change the table between runs, so they are solved one at a time.
        if (RunsMacros && !_inMacro && Regex.IsMatch(Document.EquationsText, @"(?mi)^\s*\$RunMacroAfter\s+/A\b"))
        {
            ParametricTableResult? all = null;
            var runs = new LseExecutionResult?[table.Rows.Count];
            for (int r = Math.Max(1, how.FirstRow); r <= Math.Min(how.LastRow, table.Rows.Count); r++)
            {
                var one = ParametricTableSolver.Solve(Document, ModelPath, table, RunOptions(), how with { FirstRow = r, LastRow = r });
                Store(table, one, r, r);
                runs[r - 1] = one.Runs[r - 1];
                if (all != null) foreach (var (row, why) in all.Failures) one.Failures[row] = why;
                one.ConvergedRuns += all?.ConvergedRuns ?? 0;
                all = one;
                if (runs[r - 1] is { Succeeded: true } solved) { Solution = solved; _scope = null; RunMacroAfter(solved); }
                else if (how.StopAtError) break;
            }
            if (all == null) throw new InvalidOperationException($"Table '{table.Name}' has no runs in {how.FirstRow}..{how.LastRow}.");
            all.Runs = runs;
            FinishTable(all);
            return all;
        }
        var result = ParametricTableSolver.Solve(Document, ModelPath, table, RunOptions(), how);
        Store(table, result, how.FirstRow, how.LastRow);
        FinishTable(result);
        if (RunsMacros && !_inMacro && result.Runs.LastOrDefault(r => r is { Succeeded: true }) is { } last) RunMacroAfter(last);
        return result;
    }

    /// <summary>Takes over a solved table and carries out the directives for each of its runs.</summary>
    public void FinishTable(ParametricTableResult result)
    {
        TableResult = result;
        _scope = null;
        var runs = result.Runs.OfType<LseExecutionResult>().Where(r => r.Succeeded).ToList();
        if (runs.Count == 0) return;
        Solution = runs[^1];
        foreach (var run in runs) InputDirectives.CopyToLookups(run.DataDirectives, run.Store!, Tables, Folder);
        UpdatePlots();
        RunDirectives(runs[^1], runs);
    }

    /// <summary>Curves for which "automatic update" is on in the file follow their tables.</summary>
    private void UpdatePlots()
    {
        foreach (var plot in Plots) plot.Update();
    }

    /// <summary>Puts the calculated cells of a result in the table, so that they can be shown, saved and plotted.</summary>
    private static void Store(EesParametricTable table, ParametricTableResult result, int firstRow, int lastRow)
    {
        for (int r = Math.Max(1, firstRow) - 1; r < Math.Min(lastRow, table.Rows.Count); r++)
            for (int c = 0; c < table.Columns.Count; c++)
                if (!table.IsInput[r][c])
                {
                    table.Rows[r][c] = result.Rows[r].TryGetValue(table.Columns[c], out double v) ? v : double.NaN;
                    table.Text[r][c] = result.Text.GetValueOrDefault((r, table.Columns[c]));
                }
    }

    private void RunMacroAfter(LseExecutionResult result)
    {
        var sources = result.DataDirectives.Where(d => d.StartsWith("$RunMacroAfter ", StringComparison.OrdinalIgnoreCase)).Select(d => d["$RunMacroAfter ".Length..].Trim()).ToList();
        if (sources.Count == 0 && string.IsNullOrWhiteSpace(result.MacroAfter)) return;
        _inMacro = true;
        try
        {
            var runner = new MacroRunner(this);
            foreach (string file in sources) runner.RunFile(ModelFiles.Resolve(file, Folder));
            if (!string.IsNullOrWhiteSpace(result.MacroAfter)) runner.Run(result.MacroAfter);
            if (runner.Error != null) Messages.Add($"The macro after the calculation stopped: {runner.Error}");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { Messages.Add($"The macro after the calculation was not run: {failure.Message}"); }
        finally { _inMacro = false; }
    }

    // ------------------------------------------------------------------ variables

    /// <summary>A copy in which every value counts as given.</summary>
    internal static VariableStore Given(VariableStore store)
    {
        var copy = store.NewScope();
        foreach (string name in store.GetAllVariableNames()) copy.SetVariable(name, store.GetVariable(name));
        foreach (var (name, text) in store.GetAllStringVariables()) copy.SetStringVariable(name, text);
        foreach (var (name, unit) in store.GetAllUnits()) copy.SetUnit(name, unit);
        return copy;
    }

    /// <summary>The latest solution together with the variables that were assigned.</summary>
    public ModelScope Scope
    {
        get
        {
            if (_scope != null) return _scope;
            VariableStore store = Solution?.Store is { } solved ? Given(solved) : new VariableStore { UnitSystem = Options.InitialUnitSystem ?? Document.UnitSystem };
            foreach (var (name, value) in Numbers) store.SetVariable(name, value);
            foreach (var (name, text) in Texts) store.SetStringVariable(name, text);
            var known = Tables.ShallowCopy();
            foreach (var table in Document.ParametricTables) if (!known.TryGetTable(table.Name, out _)) known.AddTable(AsLookup(table));
            return _scope = new ModelScope(store, known, Folder, Solution?.Ast);
        }
    }

    /// <summary>For expressions that the user enters next to a model, such as the equation of a table's column: they know the solution, if there is one.</summary>
    public static ModelScope ScopeOf(LseExecutionResult? result, LookupTableStore tables, string? folder)
        => new(result is { Succeeded: true, Store: { } store } ? Given(store) : new VariableStore { UnitSystem = result?.UnitSystem ?? new() }, tables, folder, result?.Ast);

    private static LookupTable AsLookup(EesParametricTable table)
    {
        var lookup = new LookupTable(table.Name, table.Columns) { IsParametric = true };
        lookup.Rows.AddRange(table.Rows);
        for (int r = 0; r < table.Rows.Count; r++) for (int c = 0; c < table.Columns.Count; c++) if (table.Text[r][c] is { Length: > 0 } text) lookup.Text[(r, c)] = text;
        return lookup;
    }

    /// <summary>For changes to tables, which the scope may have a copy of.</summary>
    internal void Changed() => _scope = null;

    public void Assign(string name, DataCell value)
    {
        Scope.Set(name, value);
        if (ModelScope.IsText(name)) Texts[name] = Scope.Store.GetStringVariable(name);
        else Numbers[name] = value.Number;
    }

    public void Unassign(string name)
    {
        Numbers.Remove(name);
        Texts.Remove(name);
        _scope = null;
    }

    private string UnitOf(string variable) => Solution?.Store?.GetUnit(variable) is { Length: > 0 } unit ? unit : Document.Variables.FirstOrDefault(v => v.Name.Equals(variable, StringComparison.OrdinalIgnoreCase))?.Units ?? "";

    /// <summary>Guess, limits and units of a variable; null leaves one as it is.</summary>
    public void SetVariableInfo(string name, double? guess = null, double? lower = null, double? upper = null, string? units = null, string? display = null)
    {
        var info = Document.Variables.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (info == null) Document.Variables.Add(info = new EesVariableInfo { Name = name });
        var settings = Options.SolverSettings.GetVariableSettings(name);
        if (guess is { } g) { info.SetGuess(g); Options.SolverSettings.SetGuessValue(name, g); }
        if (lower != null || upper != null)
        {
            double? lo = lower ?? info.LowerBound ?? (settings.HasLowerBound ? settings.LowerBound : null), hi = upper ?? info.UpperBound ?? (settings.HasUpperBound ? settings.UpperBound : null);
            (info.LowerBound, info.UpperBound) = (lo, hi);
            if (lower != null) info.LowerFrom = null;
            if (upper != null) info.UpperFrom = null;
            Options.SolverSettings.SetBounds(name, lower != null || info.LowerFrom == null ? lo : null, upper != null || info.UpperFrom == null ? hi : null);
        }
        if (display is { Length: > 1 } && "FEA".Contains(char.ToUpperInvariant(display[0]))) info.Display = display;
        if (units != null)
        {
            info.Units = units;
            Options.VariableUnits = new Dictionary<string, string>(Options.VariableUnits ?? new(), StringComparer.OrdinalIgnoreCase) { [name] = units };
        }
    }

    public void UpdateGuesses()
    {
        if (Solution is not { Succeeded: true, Store: { } store }) throw new InvalidOperationException("There is no solution to take the guess values from.");
        foreach (string name in store.GetAllVariableNames()) if (double.IsFinite(store.GetVariable(name)) && Document.Variables.Find(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.GuessFrom == null) SetVariableInfo(name, guess: store.GetVariable(name));
    }

    public void ResetGuesses()
    {
        foreach (var info in Document.Variables) info.ResetGuess();
        var old = Options.SolverSettings;
        var fresh = new SolverSettings { SolverType = old.SolverType, OdeMethod = old.OdeMethod, Tolerance = old.Tolerance, ChangeTolerance = old.ChangeTolerance, MaxIterations = old.MaxIterations, MaxTimeSeconds = old.MaxTimeSeconds, EnableBroydenUpdates = old.EnableBroydenUpdates };
        foreach (var (name, v) in old.AllVariableSettings)
        {
            if (v.HasLowerBound || v.HasUpperBound) fresh.SetBounds(name, v.HasLowerBound ? v.LowerBound : null, v.HasUpperBound ? v.UpperBound : null);
            fresh.SetSources(name, null, v.LowerFrom, v.UpperFrom);
        }
        Options.SolverSettings = fresh;
    }

    public void SetStopCriteria(CommandText command)
    {
        var settings = Options.SolverSettings;
        InputDirectives.ApplyStopCriteria(command, settings, Scope.Number);
        // The document holds criteria of its own, of which the engine takes the strictest.
        (Document.ResidualTolerance, Document.ChangeTolerance, Document.MaxIterations) = (settings.Tolerance, settings.ChangeTolerance, settings.MaxIterations);
    }

    public void SetUnits(string words)
    {
        Options.InitialUnitSystem = (Options.InitialUnitSystem ?? Document.UnitSystem).Copy();
        Options.InitialUnitSystem.ApplyDirective("$UnitSystem " + words);
        Document.UnitSystem = Options.InitialUnitSystem.Copy();
        _scope = null;
    }

    // ------------------------------------------------------------------ analyses

    public OptimizationResult Optimize(OptimizationSpec spec)
    {
        var (source, options) = LseEngine.PrepareDocument(Document, ModelPath, RunOptions());
        var best = LseEngine.RunOptimization(source, spec, options);
        if (!best.Converged) throw new InvalidOperationException(best.FailureMessage ?? "No optimum was found.");
        if (best.Solution != null) Finish(best.Solution);
        return best;
    }

    public (double Lower, double Upper) LimitsOf(string name)
    {
        var info = Document.Variables.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var set = Options.SolverSettings.GetVariableSettings(name);
        var told = VariableDirective.For(name, Document.EquationsText.Split('\n').Select(VariableDirective.Parse).OfType<VariableDirective>());
        double? lower = told?.Lower is { } l ? VariableDirective.NumberIn(l) ?? Scope.Number(l) : info?.LowerBound ?? (set.HasLowerBound ? set.LowerBound : null);
        double? upper = told?.Upper is { } u ? VariableDirective.NumberIn(u) ?? Scope.Number(u) : info?.UpperBound ?? (set.HasUpperBound ? set.UpperBound : null);
        return lower is { } lo && upper is { } hi && double.IsFinite(lo) && double.IsFinite(hi) ? (lo, hi) : throw new InvalidOperationException($"{name} needs a lower and an upper limit; set them with VarInfo {name} Lower=... Upper=...");
    }

    public ParametricTableResult OptimizeTable(EesParametricTable table, OptimizationSpec spec, int first, int last) => ByRun(table, first, last, part => LseEngine.RunMinMaxTable(Document, ModelPath, part, spec, RunOptions()));

    public IReadOnlyList<UncertaintyResult> Propagate(IReadOnlyList<string> targets, IReadOnlyList<InputUncertainty> inputs)
    {
        var (source, options) = LseEngine.PrepareDocument(Document, ModelPath, RunOptions());
        var (results, solution) = LseEngine.PropagateUncertainty(source, targets, inputs, options);
        Finish(solution);
        return Uncertainties = results;
    }

    public ParametricTableResult PropagateTable(EesParametricTable table, IReadOnlyList<string> targets, IReadOnlyList<InputUncertainty> inputs, int first, int last) =>
        ByRun(table, first, last, part => LseEngine.RunUncertaintyTable(Document, ModelPath, part, targets, inputs, RunOptions()));

    private ParametricTableResult ByRun(EesParametricTable table, int first, int last, Func<EesParametricTable, ParametricTableResult> analyse)
    {
        (first, last) = (Math.Max(1, first), Math.Min(last, table.Rows.Count));
        var part = new EesParametricTable { Name = table.Name };
        part.Columns.AddRange(table.Columns);
        for (int r = first - 1; r < last; r++) { part.Rows.Add(table.Rows[r]); part.IsInput.Add(table.IsInput[r]); part.Text.Add(table.Text[r]); }
        var result = analyse(part);
        foreach (string column in result.Columns.Concat(result.Rows.SelectMany(r => r.Keys)).Where(c => c.StartsWith("U_", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            if (!table.Columns.Contains(column, StringComparer.OrdinalIgnoreCase)) ParametricEdit.AddColumn(table, column);
        for (int r = 0; r < result.Rows.Count; r++)
            for (int c = 0; c < table.Columns.Count; c++)
                if (!table.IsInput[first - 1 + r][c]) table.Rows[first - 1 + r][c] = result.Rows[r].TryGetValue(table.Columns[c], out double v) ? v : double.NaN;
        TableResult = result;
        _scope = null;
        UpdatePlots();
        return result;
    }

    // ------------------------------------------------------------------ tables

    public EesParametricTable Parametric(string word) => Numbered(Document.ParametricTables, word, t => t.Name, "Parametric table");

    public LookupTable Lookup(string word)
    {
        string name = Scope.Text(word);
        return Tables.TryGetTable(name, out var table) ? table : Numbered(Tables.GetAllTables().Where(t => !t.IsParametric).ToList(), word, t => t.Name, "Lookup table");
    }

    /// <summary>By name, or by its number from 1.</summary>
    private T Numbered<T>(IReadOnlyList<T> all, string word, Func<T, string> nameOf, string what) where T : class
    {
        string name = Scope.Text(word);
        return all.FirstOrDefault(t => nameOf(t).Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? (int.TryParse(name, out int number) && number >= 1 && number <= all.Count ? all[number - 1] : null)
            ?? throw new KeyNotFoundException($"There is no {what} '{name}'.{(all.Count > 0 ? $" There {(all.Count == 1 ? "is" : "are")} {string.Join(", ", all.Select(t => $"'{nameOf(t)}'"))}." : "")}");
    }

    private static readonly Regex Numbering = new(@"^(PAR|LOOK|ARR|INT)(?:AMETRIC|UP|AYS|EGRAL)?(\d*)$", RegexOptions.IgnoreCase);

    /// <summary>A table by its name or as PAR1, LOOK2, ARR and INT; also as $SaveTable names them: 'Lookup:my table'.</summary>
    public DataTable Table(string word)
    {
        string name = Scope.Text(word).Trim();
        int colon = name.IndexOf(':');
        if (colon > 0 && Numbering.Match(name[..colon]) is { Success: true } kind) return OfKind(kind.Groups[1].Value, "'" + name[(colon + 1)..].Trim() + "'");
        if (Document.ParametricTables.FirstOrDefault(t => t.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) is { } parametric) return DataTable.Of(parametric, UnitOf);
        if (Tables.TryGetTable(name, out var lookup)) return DataTable.Of(lookup);
        if (name.Equals("Main", StringComparison.OrdinalIgnoreCase)) return OfKind("ARR", "1");
        return Numbering.Match(name) is { Success: true } m ? OfKind(m.Groups[1].Value, m.Groups[2].Value is { Length: > 0 } n ? n : "1") : throw new KeyNotFoundException($"There is no table '{name}'.");
    }

    private DataTable OfKind(string kind, string which)
    {
        switch (kind.ToUpperInvariant())
        {
            case "PAR": return DataTable.Of(Parametric(which), UnitOf);
            case "LOOK": return DataTable.Of(Lookup(which));
            case "ARR":
                var arrays = DataTable.OfArrays(Scope.Store);
                return arrays.Rows.Count > 0 ? arrays : throw new InvalidOperationException("The solution has no arrays.");
            default:
                return Solution?.IntegralTable is { Count: > 0 } integral ? DataTable.OfIntegral(integral, UnitOf) : throw new InvalidOperationException("The solution has no Integral table. The $IntegralTable directive makes one.");
        }
    }

    // ------------------------------------------------------------------ files

    private void Write(string file, string text, bool append)
    {
        if (ModelFiles.IsClipboard(file))
        {
            Clipboard.Text = append ? Clipboard.Text + text : text;
            return;
        }
        string path = ModelFiles.Write(file, Folder, text, append);
        Messages.Add($"Wrote {path}");
    }

    private void RunDirectives(LseExecutionResult last, IReadOnlyList<LseExecutionResult> runs)
    {
        foreach (string line in last.DataDirectives)
        {
            var directive = CommandText.Parse(line);
            try
            {
                switch (directive.Name.ToUpperInvariant())
                {
                    case "$EXPORT":
                    case "$EXPORTTEXT":
                        Export(directive, (directive.Has("F") || directive.Has("C") ? new[] { last } : runs).Select(r => new ModelScope(Given(r.Store!), Tables, Folder, r.Ast)).ToList());
                        break;
                    case "$SAVETABLE": SaveTable(directive, directive.Arguments); break;
                    case "$SAVELOOKUP": SaveTable(directive, directive.Arguments.Select((a, i) => i == 0 ? $"'Lookup:{Scope.Text(a)}'" : a).ToList()); break;
                    case "$SAVEVARINFO": SaveVariableInfo(directive.Arguments.Count > 0 ? Scope.Text(directive.Arguments[0]) : Path.ChangeExtension(ModelPath, ".var")); break;
                    case "$EXPORTPLOT": SavePlot(directive.Need(1, "the name of a plot"), Scope.Text(directive.Need(0, "the name of a file"))); break;
                    case "$UPDATEGUESSES": UpdateGuesses(); break;
                    case "$CLEARPARAMETRIC": break; // calculated cells are always cleared before a table is solved
                }
            }
            catch (Exception failure) when (failure is not OperationCanceledException) { Messages.Add($"{directive.Name}: {failure.Message}"); }
        }
    }

    /// <summary>Export and ExportText, once for every scope: the runs of a table, or a single solution.</summary>
    public void Export(CommandText command, IReadOnlyList<ModelScope> scopes)
    {
        bool lines = command.Name.TrimStart('$').Equals("ExportText", StringComparison.OrdinalIgnoreCase);
        string file = scopes[^1].Text(command.Need(0, "the name of a file"));
        bool clipboard = ModelFiles.IsClipboard(file);
        string extension = clipboard ? "" : Path.GetExtension(file).ToLowerInvariant();
        bool lookup = extension == ".txt" && !command.Has("H") && !lines;
        char separator = extension == ".csv" ? ',' : '\t';
        bool quotes = !command.Has("Q") && !lines, names = command.Has("V") && !lookup, units = command.Has("U") && !lookup;
        var text = new StringBuilder();
        List<(string Name, string Format)> columns = new();
        foreach (var scope in scopes)
        {
            columns.Clear();
            var cells = new List<string>();
            foreach (string word in command.Arguments.Skip(1))
            {
                int colon = word.StartsWith('\'') ? -1 : word.LastIndexOf(':');
                string? format = colon > 0 && Regex.IsMatch(word[(colon + 1)..], "^[AEFGaefg][0-9]*$") ? word[(colon + 1)..] : null;
                string item = format == null ? word : word[..colon];
                foreach (string name in ModelScope.IsName(item) ? scope.Names(item) : new[] { item })
                {
                    DataCell cell = scope.Value(name);
                    string shown = cell.Text != null ? quotes ? $"'{cell.Text}'" : cell.Text : ModelFiles.Number(cell.Number, format ?? (command.Has("D") ? "A" : null));
                    if (names) shown = name + "\t" + shown;
                    if (units && ModelScope.IsName(name) && scope.Store.GetUnit(name) is { Length: > 0 } unit) shown += $"\t[{unit}]";
                    cells.Add(shown);
                    columns.Add((ModelScope.IsName(name) ? scope.Store.GetUnit(name) is { Length: > 0 } u ? $"{name} [{u}]" : name : $"COLUMN{columns.Count + 1}", cell.Text != null ? "S" : (format ?? (command.Has("D") ? "A" : "E8")).ToUpperInvariant()));
                }
            }
            bool own = lines || command.Has("N") && !lookup;
            text.Append(string.Join(own ? "\r\n" : separator.ToString(), cells)).Append(command.Has("L") && !own ? separator.ToString() : "\r\n");
        }
        if (!lookup) { Write(file, text.ToString(), command.Has("A")); return; }

        // An EES lookup file begins with its size, which grows when rows are appended.
        int rows = scopes.Count;
        string path = ModelFiles.Resolve(file, Folder), before = "";
        if (command.Has("A") && File.Exists(path) && Regex.Match(File.ReadAllText(path), @"^(\d+)([ \t]+-(\d+)\r?\n)([\s\S]*)$") is { Success: true } old && old.Groups[3].Value == columns.Count.ToString(CultureInfo.InvariantCulture))
        {
            rows += int.Parse(old.Groups[1].Value, CultureInfo.InvariantCulture);
            before = old.Groups[4].Value;
        }
        else before = string.Concat(columns.Select(c => $"{c.Format} {c.Name}\r\n"));
        Write(file, $"{rows}\t-{columns.Count}\r\n{before}{text}", false);
    }

    /// <summary>Store Parametric Table: the entered values with the names, formats and units, in a .TXT file that EES can retrieve.</summary>
    public string StoreParametric(EesParametricTable table, string file)
    {
        NeedText(file);
        string path = ModelFiles.Write(file, Folder, ParametricTableFile.Write(table, Document), append: false);
        Messages.Add($"Wrote {path}");
        return path;
    }

    /// <summary>Retrieve Parametric Table: adds the table of a .TXT file, under the name of the file.</summary>
    public EesParametricTable RetrieveParametric(string file)
    {
        NeedText(file);
        string path = ModelFiles.Resolve(file, Folder), first = Path.GetFileNameWithoutExtension(path), name = first;
        if (!File.Exists(path)) throw new FileNotFoundException($"There is no file '{path}'.", path);
        for (int i = 2; Document.ParametricTables.Any(t => t.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{first} {i}";
        var table = ParametricTableFile.Read(IO.EesBinaryCodec.DecodeTextFile(File.ReadAllBytes(path)), name, Document);
        Document.ParametricTables.Add(table);
        _scope = null;
        return table;
    }

    private static void NeedText(string file)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is ".par" or ".par64") throw new NotSupportedException("The binary .PAR files of EES are not supported. Store Parametric Table writes a .TXT file with the same table when you give it that extension.");
    }

    /// <summary>'Table' 'File' /A /C1..10 /E /N /R2..5 /T /Q</summary>
    public void SaveTable(CommandText command, IReadOnlyList<string> arguments)
    {
        if (arguments.Count < 2) throw new FormatException($"{command.Name} needs the name of a table and of a file.");
        string file = Scope.Text(arguments[1]);
        if (file.StartsWith('?')) throw new NotSupportedException("A file name that is asked for with ? is not supported; write the name of the file.");
        DataTable table = Table(arguments[0]);
        var (row, lastRow) = command.Option("R") is { Length: > 0 } r ? Scope.Range(r) : (1, table.Rows.Count);
        var (column, lastColumn) = command.Option("C") is { Length: > 0 } c ? Scope.Range(c) : (1, table.Columns.Count);
        SaveTable(table.Part(row, column, lastRow, lastColumn), file, command.Has("N"), command.Has("T"), command.Has("E"), !command.Has("Q"), command.Has("A"));
    }

    /// <summary>Save Lookup Table, with names and units: .lkt, .csv, or the .txt that EES opens as a Lookup table.</summary>
    public void SaveLookup(LookupTable table, string file) => SaveTable(DataTable.Of(table), file, names: true, transposed: false, lookup: true, quotes: false, append: false);

    private void SaveTable(DataTable table, string file, bool names, bool transposed, bool lookup, bool quotes, bool append)
    {
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension == ".lkt")
        {
            Messages.Add($"Wrote {ModelFiles.WriteLookup(file, Folder, IO.EesLibraryFiles.WriteLookup(table, out var withoutUnits))}");
            if (withoutUnits.Count > 0) Messages.Add($"The units of {string.Join(", ", withoutUnits)} did not fit in the file, which has room for 30 characters for a name with its units.");
            return;
        }
        if (extension is ".lkt64" or ".par" or ".par64") throw new NotSupportedException($"{extension} files are not supported. {(extension == ".lkt64" ? "A .lkt file holds the same and opens in EES as a Lookup table." : "StoreParametric writes a .txt file that Retrieve Parametric Table of EES reads.")}");
        Write(file, table.ToText(extension == ".csv" ? ',' : '\t', names, transposed, lookup && extension == ".txt", quotes), append);
    }

    /// <summary>The Solution window as text.</summary>
    public string SolutionText()
    {
        if (Solution?.Store is not { } store || !Solution.Succeeded) throw new InvalidOperationException("There is no solution.");
        var text = new StringBuilder($"Unit Settings: {Solution.UnitSystem}\r\n");
        var values = store.GetAllVariableNames().Where(n => n != "TableRun#").ToDictionary(n => n, n => store.GetVariable(n).ToString("G6", CultureInfo.InvariantCulture), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in store.GetAllStringVariables()) if (!name.StartsWith("EESFile", StringComparison.OrdinalIgnoreCase) && name != "TableName$") values[name] = $"'{value}'";
        foreach (var (name, value) in values.OrderBy(v => v.Key, VariableNameOrder.Instance))
            text.Append(name).Append(" = ").Append(value).Append(store.GetUnit(name) is { Length: > 0 } unit ? $" [{unit}]" : "").Append("\r\n");
        return text.ToString();
    }

    public void SaveSolution(string file, bool append) => Write(file, SolutionText(), append);

    private void SaveVariableInfo(string file)
    {
        // Other variables in a file that exists keep their lines, as in EES.
        string path = ModelFiles.Resolve(file, Folder), existing = File.Exists(path) ? File.ReadAllText(path) : "";
        Write(file, VariableFile.Text(Document.Variables, existing), false);
    }

    /// <summary>Puts the solution, the tables and the plots as they are now in a document that is to be saved.</summary>
    public void StoreIn(EesDocument document)
    {
        if (Solution is { Succeeded: true, Store: { } store }) document.SetSolution(store, Solution.IntegralTable);
        document.SetLookupTables(Tables);
        document.SetPlots(Plots.Select(p => new EesPlotState(p.FileIndex, p.Name, p.Data)));
    }

    /// <summary>Saves the model itself.</summary>
    public string Save(string? file = null)
    {
        string path = file == null ? ModelPath : ModelFiles.Resolve(file, Folder);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".ees" or ".eez" or ".lse" or ".txt")) throw new InvalidOperationException($"'{Path.GetFileName(path)}' was not written: a model is saved as .ees, .eez, .lse or .txt.");
        StoreIn(Document);
        EesBinaryCodec.WriteFile(Document, path);
        MoveTo(path);
        Kept = (Document.EquationsText, Contents());
        Messages.Add($"Wrote {path}");
        if (Document.SavingNote is { } note) Messages.Add(note);
        return path;
    }

    // ------------------------------------------------------------------ plots

    /// <summary>By name, by number from 1, or 0 for the one that is in front: the last.</summary>
    public SessionPlot Plot(string word) => Plots.Count > 0 && Scope.Text(word) == "0" ? Plots[^1] : Numbered(Plots, word, p => p.Name, "plot");

    public void SavePlot(string plot, string file)
    {
        PlotData data = Plot(plot).Data;
        string path = ModelFiles.Resolve(file, Folder), extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".svg" or ".pdf" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".gif" or ".emf")) throw new InvalidOperationException($"'{Path.GetFileName(path)}' is not the name of a picture.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (extension == ".pdf") File.WriteAllBytes(path, LibreSolvE.Core.Printing.PrintJob.PlotPdf(data));
        else if (extension != ".svg" && SavePicture?.Invoke(data, path) != true) path = Path.ChangeExtension(path, ".svg");
        if (Path.GetExtension(path) == ".svg") new SvgPlotRenderer().SaveToFile(data, path);
        Messages.Add($"Wrote {path}");
    }
}

/// <summary>Changes to a Parametric table. Rows count from 1.</summary>
internal static class ParametricEdit
{
    public static void AddColumn(EesParametricTable table, string name) => InsertColumn(table, table.Columns.Count, name);

    public static void InsertColumn(EesParametricTable table, int at, string name)
    {
        at = Math.Clamp(at, 0, table.Columns.Count);
        static T[] With<T>(T[] row, int at, T value) => row[..at].Append(value).Concat(row[at..]).ToArray();
        table.Columns.Insert(at, name);
        for (int r = 0; r < table.Rows.Count; r++) (table.Rows[r], table.IsInput[r], table.Text[r]) = (With(table.Rows[r], at, double.NaN), With(table.IsInput[r], at, false), With(table.Text[r], at, null));
    }

    public static void DeleteColumn(EesParametricTable table, int column)
    {
        static T[] Without<T>(T[] row, int at) => row[..at].Concat(row[(at + 1)..]).ToArray();
        table.Look.SetColumn(table.Columns[column], 0);
        table.Columns.RemoveAt(column);
        for (int r = 0; r < table.Rows.Count; r++) (table.Rows[r], table.IsInput[r], table.Text[r]) = (Without(table.Rows[r], column), Without(table.IsInput[r], column), Without(table.Text[r], column));
    }

    public static void InsertRows(EesParametricTable table, int after, int count)
    {
        after = Math.Clamp(after, 0, table.Rows.Count);
        table.Look.InsertRows(after, count);
        int width = table.Columns.Count;
        for (int i = 0; i < count; i++)
        {
            table.Rows.Insert(after, Enumerable.Repeat(double.NaN, width).ToArray());
            table.IsInput.Insert(after, new bool[width]);
            table.Text.Insert(after, new string?[width]);
        }
    }

    public static void DeleteRows(EesParametricTable table, int first, int count)
    {
        count = Math.Min(count, table.Rows.Count - first + 1);
        if (first < 1 || count < 1) return;
        table.Look.DeleteRows(first - 1, count);
        table.Rows.RemoveRange(first - 1, count);
        table.IsInput.RemoveRange(first - 1, count);
        table.Text.RemoveRange(first - 1, count);
    }

    /// <summary>An empty cell is one that the equations calculate.</summary>
    public static void Set(EesParametricTable table, int row, int column, DataCell cell)
    {
        if (row < 1 || row > table.Rows.Count) throw new ArgumentOutOfRangeException(nameof(row), $"Table '{table.Name}' has no run {row}.");
        table.Rows[row - 1][column] = cell.Number;
        table.Text[row - 1][column] = cell.Text;
        table.IsInput[row - 1][column] = !cell.IsEmpty;
    }

    public static int ColumnOf(EesParametricTable table, string column) =>
        table.Columns.FindIndex(c => c.Equals(column, StringComparison.OrdinalIgnoreCase)) is >= 0 and var found ? found
        : int.TryParse(column, out int number) && number >= 1 && number <= table.Columns.Count ? number - 1 : throw new KeyNotFoundException($"Table '{table.Name}' has no column '{column}'.");
}
