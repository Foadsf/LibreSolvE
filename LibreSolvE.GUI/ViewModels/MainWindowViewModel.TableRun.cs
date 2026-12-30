using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Printing;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>Solve Table with a choice of runs, the limits of a Min/Max search, and what Find looks for.</summary>
public partial class MainWindowViewModel
{
    private TableRunOptions _tableRuns = new();
    private ICommand? _solveSomeRunsCommand, _optOptionsCommand;

    /// <summary>EES's Solve Table window. F3 and the button solve all runs of the table on the screen without asking.</summary>
    public ICommand SolveSomeRunsCommand => _solveSomeRunsCommand ??= new RelayCommand(async () =>
    {
        if (_window == null) return;
        ShowParametricWindowCommand.Execute(null);
        var tables = _loadedEesDocument?.ParametricTables ?? new();
        if (tables.Count == 0) { ErrorBanner = "This model has no Parametric Table. Tables > New Parametric Table makes one."; return; }
        int chosen = Math.Max(0, tables.FindIndex(t => t.Name == SelectedParametricTable));
        await TableDialogs.SolveTable(tables.Select(t => (t.Name, t.Rows.Count)).ToList(), chosen, _tableRuns, (names, how) => { _tableRuns = how; SolveRuns(names, how); }).ShowDialog<bool>(_window);
    });

    private void SolveRuns(IReadOnlyList<string> names, TableRunOptions how)
    {
        var tables = _loadedEesDocument!.ParametricTables.Where(t => names.Contains(t.Name)).ToList();
        foreach (var t in tables) Record(MacroText.SolveTable(t.Name, how));
        if (tables.Count == 1) SelectedParametricTable = tables[0].Name;
        WithSession(tables.Count == 1 ? $"Solving {tables[0].Name}" : $"Solving {tables.Count} tables", session => tables.Select(t => session.SolveTable(t, how)).ToList(), results =>
        {
            int shown = Math.Max(0, tables.FindIndex(t => t.Name == SelectedParametricTable));
            string y = SweepPlotY.Trim();
            ShowTable(tables[shown].Name, results[shown], results[shown].Columns.Contains(y, StringComparer.OrdinalIgnoreCase) ? y : tables[shown].ComputedColumns.FirstOrDefault() ?? "");
            int runs = tables.Sum(t => Math.Min(how.LastRow, t.Rows.Count) - how.FirstRow + 1);
            string which = tables.Count > 1 ? $"{tables.Count} tables" : how.FirstRow == 1 && how.LastRow >= tables[0].Rows.Count ? tables[0].Name : $"{tables[0].Name}, runs {how.FirstRow} to {how.LastRow}";
            KpiSummary = StatusText = $"{which}: {results.Sum(r => r.ConvergedRuns)} of {runs} runs solved";
        });
    }

    // ----- Min/Max -----

    private OptimizationSpec _optLimits = new("", Array.Empty<(string, double, double)>(), false);

    /// <summary>What the search ends with, as the Controls of EES's Find Minimum or Maximum window.</summary>
    public ICommand OptOptionsCommand => _optOptionsCommand ??= new RelayCommand(async () =>
    {
        if (_window == null) return;
        static string Say(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
        TextBox calls = new() { Text = _optLimits.MaxCalls > 0 ? $"{_optLimits.MaxCalls}" : "", Watermark = "no limit" }, tolerance = new() { Text = Say(_optLimits.Tolerance) };
        TextBox individuals = new() { Text = $"{_optLimits.GeneticPopulation}" }, generations = new() { Text = $"{_optLimits.GeneticGenerations}" }, mutation = new() { Text = Say(_optLimits.GeneticMutationRate) };
        var dialog = SmallDialog.Build("Min/Max options", 400, new (string, Control)[]
        {
            ("Function calls", calls), ("Rel. tolerance", tolerance), ("", new Separator()), ("", new TextBlock { Text = "Genetic method" }), ("Individuals", individuals), ("Generations", generations), ("Max. mutation rate", mutation)
        }, () =>
        {
            double Number(TextBox box, string what, double least, double most) => SmallDialog.Number(box.Text, what, this) is var v && v >= least && v <= most ? v : throw new FormatException(FormattableString.Invariant($"{what} is a number from {least} to {most}."));
            _optLimits = _optLimits with
            {
                MaxCalls = string.IsNullOrWhiteSpace(calls.Text) ? 0 : (int)Number(calls, "The number of function calls", 5, 1e7),
                Tolerance = Number(tolerance, "The tolerance", 1e-14, 0.1), GeneticPopulation = (int)Number(individuals, "The number of individuals", 4, 1000),
                GeneticGenerations = (int)Number(generations, "The number of generations", 1, 10000), GeneticMutationRate = Number(mutation, "The mutation rate", 0, 1)
            };
        });
        await dialog.ShowDialog<bool>(_window);
    });

    // ----- Find and Replace -----

    private bool _findMatchCase, _findWholeWord;
    public bool FindMatchCase { get => _findMatchCase; set { if (SetProperty(ref _findMatchCase, value)) UpdateFindCount(); } }
    public bool FindWholeWord { get => _findWholeWord; set { if (SetProperty(ref _findWholeWord, value)) UpdateFindCount(); } }
    public TextSearch Search => new(FindText ?? "", FindMatchCase, FindWholeWord);

    private void UpdateFindCount() => FindCountText = string.IsNullOrEmpty(FindText) ? "" : Search.Count(EquationsVM.EquationText ?? "") switch { 0 => "Not found", 1 => "1 match", var n => $"{n} matches" };

    private void ExecuteReplaceAll()
    {
        if (!MayEditEquations() || string.IsNullOrEmpty(FindText)) return;
        string text = EquationsVM.EquationText ?? "";
        int count = Search.Count(text);
        if (count > 0) EquationsVM.EquationText = Search.ReplaceAll(text, ReplaceText ?? "");
        UpdateFindCount();
        StatusText = count == 0 ? $"'{FindText}' is not in the equations." : $"Replaced {count} times.";
    }

    // ----- Print preview -----

    /// <summary>Shows the pages as they will be printed, in the program that this computer has for PDF files.</summary>
    private void PreviewPages(IReadOnlyList<string> parts, bool landscape, Action<string> say)
    {
        var before = (KpiSummary, StatusText);
        WithSession("Preparing the preview", session => ShowPages(session, parts, landscape), done => { (KpiSummary, StatusText) = before; say(done); });
    }

    private static string ShowPages(ModelSession session, IReadOnlyList<string> parts, bool landscape)
    {
        string file = Path.Combine(Path.GetTempPath(), $"LibreSolvE-preview-{Environment.ProcessId}.pdf");
        try { File.WriteAllBytes(file, PrintJob.ToPdf(session, parts, landscape)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or ArgumentException) { return ex.Message; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "This computer has no program for PDF files."; }
        return "The preview is open in the PDF viewer.";
    }
}
