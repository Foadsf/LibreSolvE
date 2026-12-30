using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>The Calculate menu: every command solves the same model, in the background, and can be stopped.</summary>
public partial class MainWindowViewModel
{
    private CancellationTokenSource? _running;

    private string ModelPath => string.IsNullOrEmpty(_filePath) ? Path.Combine(Directory.GetCurrentDirectory(), "model.lse") : _filePath;

    /// <summary>The folder of the model; null while it has no file.</summary>
    public string? ModelFolder => string.IsNullOrEmpty(_filePath) ? null : Path.GetDirectoryName(Path.GetFullPath(_filePath));

    /// <summary>The equations as edited with the Variable Info, unit system and tables shown, ready for the engine.</summary>
    private (EesDocument Doc, LseRunOptions Options) CurrentModel(CancellationToken cancel)
    {
        var doc = _loadedEesDocument != null ? EditedDocument() : new EesDocument { EquationsText = EquationsVM.EquationText ?? "" };
        var options = new LseRunOptions
        {
            // What the user typed was checked with the document just now; what else is odd in it came with the file.
            SolverSettings = BuildActiveSolverSettings(lenient: _loadedEesDocument != null),
            LookupTables = _activeLookupTables.HasTables ? _activeLookupTables.ShallowCopy() : null,
            AutoUnits = AutoUnitsEnabled,
            InitialUnitSystem = BuildCustomUnitSystem(),
            VariableUnits = VariableInfoRows.Where(r => !r.UnitsAreTold && !string.IsNullOrWhiteSpace(r.Units) && r.Units != "-").GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Units, StringComparer.OrdinalIgnoreCase)
        };
        options.SolverSettings.Cancellation = cancel;
        return (doc, options);
    }

    /// <summary>Runs <paramref name="work"/> on the current model in the background; a new calculation replaces one still running.</summary>
    private void InBackground<T>(string what, Func<EesDocument, string, LseRunOptions, T> work, Action<T> show)
    {
        _running?.Cancel();
        var stop = _running = new CancellationTokenSource();
        string path = ModelPath;
        EesDocument doc;
        LseRunOptions options;
        try { (doc, options) = CurrentModel(stop.Token); }
        catch (FormatException ex) { _running = null; IsSolving = false; ErrorBanner = ex.Message; return; }
        IsSolving = true;
        ErrorBanner = "";
        KpiSummary = StatusText = what + "...";
        Task.Run(() =>
        {
            T? result = default;
            string? failure = null;
            try { result = work(doc, path, options); }
            catch (Exception ex) { failure = ex.Message; }
            Dispatcher.UIThread.Post(() =>
            {
                if (_running != stop) return;
                _running = null;
                IsSolving = false;
                if (failure != null)
                {
                    ErrorBanner = failure;
                    KpiSummary = StatusText = what + " failed";
                }
                else show(result!);
            });
        });
    }

    private void Stop()
    {
        if (_running == null) return;
        _running.Cancel();
        _running = null;
        LeaveSession();
        IsSolving = false;
        KpiSummary = StatusText = "Stopped";
    }

    private void RunFile()
    {
        Record("Solve");
        Solve(null);
    }

    private void Solve(Action? afterwards)
    {
        if (string.IsNullOrWhiteSpace(EquationsVM.EquationText))
        {
            KpiSummary = StatusText = "No equations to solve.";
            return;
        }
        var settings = BuildActiveSolverSettings(lenient: true); // a wrong entry is reported when the calculation starts
        WithSession("Solving", session => session.Solve(), res => { ShowSolution(res, settings); if (afterwards != null) afterwards(); else ShowRequestedWindow(res); });
    }

    /// <summary>Solves a model that was just opened. One that waits for its table is not wrong, so it gets a hint instead of an error.</summary>
    private void SolveOpened()
    {
        Record("Solve");
        Solve(() =>
        {
            if (_lastResult is not { NeedsTable: { } table } waiting) { ShowRequestedWindow(_lastResult!); return; }
            ErrorBanner = "";
            if (ParametricTableNames.Contains(table)) SelectedParametricTable = table;
            SolutionVM.WaitsFor = table;
            KpiSummary = "Opened";
            StatusText = $"This model is solved with its table {table}: press F3.";
            ShowRequestedWindow(waiting);
        });
    }

    private void CheckUnits() => Solve(() =>
    {
        Show(_lastResult is { UnitReport.IsConsistent: false } ? "Warnings" : "Solution");
        if (_lastResult is { Succeeded: true, UnitReport: { } report })
            KpiSummary = StatusText = report.IsConsistent ? $"No unit problems in {report.EquationsChecked} equations" : $"{report.Issues.Count} unit problem(s) in {report.EquationsChecked} equations";
    });

    // ----- Parametric Table, Min/Max, uncertainty -----

    public const string VaryOneVariable = "Vary one variable";
    public ObservableCollection<string> ParametricTableNames { get; } = new() { VaryOneVariable };
    private string _selectedParametricTable = VaryOneVariable;
    public string SelectedParametricTable
    {
        get => _selectedParametricTable;
        set
        {
            if (!SetProperty(ref _selectedParametricTable, value ?? VaryOneVariable)) return;
            OnPropertyChanged(nameof(IsStoredTable));
            OnPropertyChanged(nameof(IsSweep));
            ShowParametricGrid();
            if (StoredTable != null) ParametricSummaryText = "Values in bold are given, empty cells are calculated by Solve Table (F3).";
        }
    }
    private EesParametricTable? StoredTable => _loadedEesDocument?.ParametricTables.FirstOrDefault(t => t.Name == _selectedParametricTable);
    public bool IsStoredTable => StoredTable != null;
    public bool IsSweep => StoredTable == null;
    public bool HasParametricTables => _loadedEesDocument?.ParametricTables.Count > 0;

    private bool _forEachRun;
    /// <summary>Optimize or propagate uncertainty for every run of the selected Parametric Table.</summary>
    public bool ForEachRun { get => _forEachRun; set => SetProperty(ref _forEachRun, value); }

    private void RefreshParametricTables()
    {
        ListParametricTables(null);
        ForEachRun = false;
        _lastSweepPlot = null;
        // Names belong to the model that was open before.
        SweepVariable = SweepPlotY = SweepStart = SweepEnd = OptObjective = OptDecision = OptLower = OptUpper = UncTarget = UncInputs = "";
        ContourXVar = ContourYVar = ContourZVar = ContourXRange = ContourYRange = "";
        AnalysisOutputText = "Results appear here.";
        if (IsSweep) ParametricSummaryText = "Name a variable, its range and the number of runs, then Solve Table.";
    }

    /// <summary>F3, F5 and F7: opens the window and, where nothing remains to be entered, calculates.</summary>
    private void SolveTableKey()
    {
        ShowParametricWindowCommand.Execute(null);
        if (IsStoredTable) RunParametric();
    }

    private void OpenForEachRun(System.Windows.Input.ICommand window)
    {
        window.Execute(null);
        if (HasParametricTables) ForEachRun = true;
        else ErrorBanner = "This model has no Parametric Table; the calculation applies to the model as it is.";
    }

    private static double Parse(string text, string what)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : throw new FormatException($"{what}: '{text}' is not a number.");

    private void RunParametric()
    {
        string yColumn = SweepPlotY.Trim();
        if (StoredTable is { } table)
        {
            Record(Core.Session.MacroText.SolveTable(table.Name));
            WithSession($"Solving {table.Name}", session => session.SolveTable(table), result =>
                ShowTable(table.Name, result, result.Columns.Contains(yColumn, StringComparer.OrdinalIgnoreCase) ? yColumn : table.ComputedColumns.FirstOrDefault() ?? ""));
            return;
        }
        try
        {
            if (string.IsNullOrWhiteSpace(SweepVariable)) throw new FormatException("Name the variable to vary.");
            var sweep = new ParametricSweepSpec(SweepVariable.Trim(), Parse(SweepStart, "Start"), Parse(SweepEnd, "End"), (int)Math.Clamp(Parse(SweepSteps, "Runs"), 2, 100000), SweepLogSpaced);
            InBackground($"Varying {sweep.Variable}", (doc, path, options) => { var (source, full) = LseEngine.PrepareDocument(doc, path, options); return LseEngine.RunParametricSweep(source, sweep, full); },
                result => ShowTable($"{sweep.Variable} varied", result, yColumn));
        }
        catch (FormatException ex) { ErrorBanner = ex.Message; }
    }

    private void ShowTable(string title, ParametricTableResult result, string yColumn)
    {
        ShowTableResult(title, result);
        _lastSweepPlot = (result, yColumn);
        RebuildPlots(_lastResult, _lastSweepPlot);
        KpiSummary = StatusText = $"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved";
        ShowRequestedWindow(result.Runs.LastOrDefault(r => r is { Succeeded: true }));
    }

    private string _tableResultText = "";

    private void ShowTableResult(string title, ParametricTableResult result)
    {
        string solved = $"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved";
        // The table itself has the results where there is one.
        ParametricSummaryText = StoredTable == null ? $"{solved}\n\n{TextGrid.Of(result)}" : string.Join("\n", result.Notes.Select(n => "! " + n).Prepend(solved).Concat(result.Failures.Select(f => $"Run {f.Key + 1}: {f.Value}")));
        ShowParametricGrid();
        _tableResultText = TextGrid.Of(result);
    }

    private void RunOptimize()
    {
        OptimizationSpec spec;
        try
        {
            string decision = OptDecision.Trim();
            var bounds = decision.Contains("..")
                ? decision.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(part =>
                {
                    var sides = part.Split('=', 2);
                    var range = sides.Length == 2 ? sides[1].Split("..", 2) : Array.Empty<string>();
                    if (range.Length != 2) throw new FormatException("Give each varied variable its limits, for example x=0..10, y=1..5.");
                    return (sides[0].Trim(), Parse(range[0].Trim(), sides[0].Trim()), Parse(range[1].Trim(), sides[0].Trim()));
                }).ToList()
                : OptLower.Trim().Length + OptUpper.Trim().Length > 0 ? new List<(string, double, double)> { (decision, Parse(OptLower, "Lower"), Parse(OptUpper, "Upper")) }
                : decision.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(name =>
                {
                    var row = VariableInfoRows.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    double Limit(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : throw new FormatException($"{name} needs limits: fill in Lower and Upper here or in Variable Info (F9).");
                    return (name, Limit(row?.LowerShown), Limit(row?.UpperShown));
                }).ToList();
            if (OptObjective.Trim().Length == 0 || decision.Length == 0) throw new FormatException("Name the variable to optimize and the variable to vary.");
            spec = new OptimizationSpec(OptObjective.Trim(), bounds, OptMaximize, GetSelectedOptAlgo(), SensitivityPercent: OptSensitivity.Trim().Length == 0 ? 0 : Parse(OptSensitivity.Trim().TrimEnd('%'), "Sensitivity"), Tolerance: _optLimits.Tolerance, GeneticPopulation: _optLimits.GeneticPopulation, GeneticGenerations: _optLimits.GeneticGenerations, GeneticMutationRate: _optLimits.GeneticMutationRate, MaxCalls: _optLimits.MaxCalls);
            if (spec.SensitivityPercent is < 0 or > 100) throw new FormatException("The sensitivity is a part of the range from 0 to 100 percent.");
        }
        catch (FormatException ex) { ErrorBanner = ex.Message; return; }

        Record(Core.Session.MacroText.Optimize(spec, ForEachRun ? StoredTable?.Name : null));
        string goal = $"{(spec.Maximize ? "Maximum" : "Minimum")} of {spec.ObjectiveVariable}";
        if (ForEachRun && StoredTable is { } table)
            WithSession("Min/Max Table", session => session.OptimizeTable(table, spec, 1, int.MaxValue), result =>
            {
                ShowTable(goal, result, spec.ObjectiveVariable);
                AnalysisOutputText = StoredTable == null ? ParametricSummaryText : $"{ParametricSummaryText}\n\n{_tableResultText}";
            });
        else
            WithSession("Min/Max", session => session.Optimize(spec), best =>
            {
                if (best.Solution != null) ShowSolution(best.Solution, BuildActiveSolverSettings(lenient: true));
                AnalysisOutputText = $"{goal} = {TextGrid.Number(best.OptimalObjective)}\n" + string.Concat(best.OptimalDecisionVariables.Select(d => $"  at {d.Key} = {TextGrid.Number(d.Value)}\n")) + $"\n{best.Evaluations} solutions, {best.AlgorithmUsed}"
                    + (best.Sensitivity.Count == 0 ? "" : $"\n\nEach variable moved by {spec.SensitivityPercent:0.##} % of its range, the others at the optimum:\n\n{best.SensitivityText()}");
                KpiSummary = StatusText = $"{goal} = {TextGrid.Number(best.OptimalObjective)}";
            });
    }

    private void RunUncertainty()
    {
        var targets = UncTarget.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyList<InputUncertainty> inputs;
        try
        {
            inputs = InputUncertainty.ParseList(UncInputs);
            if (targets.Length == 0 || inputs.Count == 0) throw new FormatException("Name the calculated variables and the uncertain inputs, for example T=0.5, P=2%.");
        }
        catch (FormatException ex) { ErrorBanner = ex.Message; return; }

        Record(Core.Session.MacroText.Uncertainty(targets, inputs, ForEachRun ? StoredTable?.Name : null));
        if (ForEachRun && StoredTable is { } table)
            WithSession("Uncertainty Table", session => session.PropagateTable(table, targets, inputs, 1, int.MaxValue), result =>
            {
                ShowTable("Uncertainty", result, "U_" + targets[0]);
                AnalysisOutputText = StoredTable == null ? ParametricSummaryText : $"{ParametricSummaryText}\n\n{_tableResultText}";
            });
        else
            WithSession("Uncertainty Propagation", session => session.Propagate(targets, inputs), results =>
            {
                var sb = new StringBuilder();
                foreach (var u in results)
                {
                    sb.AppendLine($"{u.TargetVariable} = {TextGrid.Number(u.NominalValue)} ± {u.TotalUncertainty:G4}\n");
                    sb.AppendLine($"  {"Input",-16} {"Value",12} {"±",10} {"Derivative",12} {"Share",8}");
                    foreach (var c in u.Contributions.OrderByDescending(x => x.PercentContribution))
                        sb.AppendLine($"  {c.InputVariable,-16} {TextGrid.Number(c.NominalValue),12} {c.Uncertainty,10:G4} {c.Sensitivity,12:G5} {c.PercentContribution,6:F1} %");
                    sb.AppendLine();
                }
                if (_session?.Solution is { } solved) ShowSolution(solved, BuildActiveSolverSettings(lenient: true));
                AnalysisOutputText = sb.ToString();
                KpiSummary = StatusText = string.Join("; ", results.Select(u => $"{u.TargetVariable} = {TextGrid.Number(u.NominalValue)} ± {u.TotalUncertainty:G4}"));
            });
    }

    // ----- Unsaved changes -----

    private string _savedText = "";
    public bool HasUnsavedChanges => (EquationsVM.EquationText ?? "").ReplaceLineEndings("\n") != _savedText || _tablesChanged || _variablesChanged || _loadedEesDocument != null && (Diagram?.Version ?? 0) != _savedDiagram;
    private int _savedDiagram;
    /// <summary>Something was entered in Variable Info since the model was saved.</summary>
    private bool _variablesChanged;
    /// <summary>LibreSolvE itself is filling in Variable Info.</summary>
    private bool _fillsVariables;

    private void WatchVariableInfo() => VariableInfoRows.CollectionChanged += (_, e) =>
    {
        if (e.NewItems != null) foreach (VariableInfoRowItem row in e.NewItems) row.PropertyChanged += (_, p) =>
        {
            if (!_fillsVariables && p.PropertyName is (nameof(row.GuessText) or nameof(row.LowerText) or nameof(row.UpperText) or nameof(row.Units) or nameof(row.Display) or nameof(row.KeyOrder) or nameof(row.KeyComment))) _variablesChanged = true;
        };
    };

    private void MarkSaved()
    {
        (_savedText, _savedDiagram, _tablesChanged, _variablesChanged) = ((EquationsVM.EquationText ?? "").ReplaceLineEndings("\n"), Diagram?.Version ?? 0, false, false);
        DropAutosave();
    }

    /// <summary>False when the user wants to go on editing. Asks only when equations would be lost.</summary>
    public async Task<bool> MayDiscardAsync()
    {
        if (_window == null || !HasUnsavedChanges || string.IsNullOrWhiteSpace(EquationsVM.EquationText)) return true;
        int choice = await AskAsync("Unsaved changes", $"Save the changes to {(string.IsNullOrEmpty(_filePath) ? "this model" : Path.GetFileName(_filePath))}?", "Save", "Don't save", "Cancel");
        if (choice == 0) { await SaveFileAsync(); return !HasUnsavedChanges; }
        if (choice == 1) DropAutosave();
        return choice == 1;
    }

    private async Task<int> AskAsync(string title, string question, params string[] answers)
    {
        var dialog = new Window { Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        int answer = answers.Length - 1;
        for (int i = 0; i < answers.Length; i++)
        {
            int mine = i;
            var button = new Button { Content = answers[i], IsDefault = i == 0, IsCancel = i == answers.Length - 1 };
            button.Click += (_, _) => { answer = mine; dialog.Close(); };
            buttons.Children.Add(button);
        }
        dialog.Content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 18, Children = { new TextBlock { Text = question, MaxWidth = 420, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, buttons } };
        dialog.Opened += (_, _) => buttons.Children[0].Focus();
        await dialog.ShowDialog(_window!);
        return answer;
    }
}
