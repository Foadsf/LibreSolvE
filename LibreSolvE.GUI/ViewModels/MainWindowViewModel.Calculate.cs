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

    /// <summary>The equations as edited with the Variable Info, unit system and tables shown, ready for the engine.</summary>
    private (EesDocument Doc, LseRunOptions Options) CurrentModel(CancellationToken cancel)
    {
        var doc = _loadedEesDocument != null ? EditedDocument() : new EesDocument { EquationsText = EquationsVM.EquationText ?? "" };
        var options = new LseRunOptions
        {
            SolverSettings = BuildActiveSolverSettings(),
            LookupTables = _activeLookupTables.HasTables ? _activeLookupTables.ShallowCopy() : null,
            AutoUnits = AutoUnitsEnabled,
            InitialUnitSystem = BuildCustomUnitSystem(),
            VariableUnits = VariableInfoRows.Where(r => !string.IsNullOrWhiteSpace(r.Units) && r.Units != "-").GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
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
        IsSolving = false;
        KpiSummary = StatusText = "Stopped";
    }

    private void RunFile() => Solve(null);

    private void Solve(Action? afterwards)
    {
        if (string.IsNullOrWhiteSpace(EquationsVM.EquationText))
        {
            KpiSummary = StatusText = "No equations to solve.";
            return;
        }
        var settings = BuildActiveSolverSettings();
        InBackground("Solving", (doc, path, options) => LseEngine.RunDocument(doc, path, options), res => { ShowSolution(res, settings); afterwards?.Invoke(); });
    }

    private void CheckUnits() => Solve(() =>
    {
        ShowSolutionWindowCommand.Execute(null);
        if (_lastResult is { Succeeded: true, UnitReport: { } report })
            KpiSummary = StatusText = report.IsConsistent ? $"No unit problems in {report.EquationsChecked} equations" : $"{report.Issues.Count} unit problem(s) in {report.EquationsChecked} equations, listed in the Solution window";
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
            if (StoredTable is { } table) ParametricSummaryText = $"{table.Name}, as saved in the file. Solve Table (F3) calculates it.\n\n{TextGrid.Of(table)}";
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
        SelectedParametricTable = VaryOneVariable;
        ParametricTableNames.Clear();
        foreach (var t in _loadedEesDocument?.ParametricTables ?? new()) ParametricTableNames.Add(t.Name);
        ParametricTableNames.Add(VaryOneVariable);
        SelectedParametricTable = ParametricTableNames[0];
        ForEachRun = false;
        _lastSweepPlot = null;
        // Names belong to the model that was open before.
        SweepVariable = SweepPlotY = SweepStart = SweepEnd = OptObjective = OptDecision = OptLower = OptUpper = UncTarget = UncInputs = "";
        ContourXVar = ContourYVar = ContourZVar = ContourXRange = ContourYRange = "";
        AnalysisOutputText = "Results appear here.";
        OnPropertyChanged(nameof(SelectedParametricTable));
        OnPropertyChanged(nameof(HasParametricTables));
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
            InBackground($"Solving {table.Name}", (doc, path, options) => ParametricTableSolver.Solve(doc, path, table, options), result =>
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
        ParametricSummaryText = $"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved\n\n{TextGrid.Of(result)}";
        _lastSweepPlot = (result, yColumn);
        RebuildPlots(_lastResult, _lastSweepPlot);
        KpiSummary = StatusText = $"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved";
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
                : new List<(string, double, double)> { (decision, Parse(OptLower, "Lower"), Parse(OptUpper, "Upper")) };
            if (OptObjective.Trim().Length == 0 || decision.Length == 0) throw new FormatException("Name the variable to optimize and the variable to vary.");
            spec = new OptimizationSpec(OptObjective.Trim(), bounds, OptMaximize, GetSelectedOptAlgo());
        }
        catch (FormatException ex) { ErrorBanner = ex.Message; return; }

        string goal = $"{(spec.Maximize ? "Maximum" : "Minimum")} of {spec.ObjectiveVariable}";
        if (ForEachRun && StoredTable is { } table)
            InBackground("Min/Max Table", (doc, path, options) => LseEngine.RunMinMaxTable(doc, path, table, spec, options), result =>
            {
                ShowTable(goal, result, spec.ObjectiveVariable);
                AnalysisOutputText = ParametricSummaryText;
            });
        else
            InBackground("Min/Max", (doc, path, options) => { var (source, full) = LseEngine.PrepareDocument(doc, path, options); return LseEngine.RunOptimization(source, spec, full); }, best =>
            {
                if (!best.Converged) { ErrorBanner = best.FailureMessage ?? "No optimum found."; KpiSummary = StatusText = "Min/Max failed"; return; }
                if (best.Solution != null) ShowSolution(best.Solution, BuildActiveSolverSettings());
                AnalysisOutputText = $"{goal} = {TextGrid.Number(best.OptimalObjective)}\n" + string.Concat(best.OptimalDecisionVariables.Select(d => $"  at {d.Key} = {TextGrid.Number(d.Value)}\n")) + $"\n{best.Evaluations} solutions, {best.AlgorithmUsed}";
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

        if (ForEachRun && StoredTable is { } table)
            InBackground("Uncertainty Table", (doc, path, options) => LseEngine.RunUncertaintyTable(doc, path, table, targets, inputs, options), result =>
            {
                ShowTable("Uncertainty", result, "U_" + targets[0]);
                AnalysisOutputText = ParametricSummaryText;
            });
        else
            InBackground("Uncertainty Propagation", (doc, path, options) => { var (source, full) = LseEngine.PrepareDocument(doc, path, options); return LseEngine.RunUncertaintyAnalysis(source, targets, inputs, full); }, results =>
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
                AnalysisOutputText = sb.ToString();
                KpiSummary = StatusText = string.Join("; ", results.Select(u => $"{u.TargetVariable} = {TextGrid.Number(u.NominalValue)} ± {u.TotalUncertainty:G4}"));
            });
    }

    // ----- Unsaved changes -----

    private string _savedText = "";
    public bool HasUnsavedChanges => (EquationsVM.EquationText ?? "").ReplaceLineEndings("\n") != _savedText;

    private void MarkSaved() => _savedText = (EquationsVM.EquationText ?? "").ReplaceLineEndings("\n");

    /// <summary>False when the user wants to go on editing. Asks only when equations would be lost.</summary>
    public async Task<bool> MayDiscardAsync()
    {
        if (_window == null || !HasUnsavedChanges || string.IsNullOrWhiteSpace(EquationsVM.EquationText)) return true;
        int choice = await AskAsync("Unsaved changes", $"Save the changes to {(string.IsNullOrEmpty(_filePath) ? "this model" : Path.GetFileName(_filePath))}?", "Save", "Don't save", "Cancel");
        if (choice == 0) { await SaveFileAsync(); return !HasUnsavedChanges; }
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
