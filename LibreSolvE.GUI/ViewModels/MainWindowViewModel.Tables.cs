using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>The Tables menu, the Array Editor, Purge Unused Variables and the Computational Flow window.</summary>
public partial class MainWindowViewModel : ITableHost
{
    /// <summary>Tables were changed since the model was last saved.</summary>
    private bool _tablesChanged;

    // ------------------------------------------------------------------ what a table asks of the model

    public IReadOnlyList<string> VariableNames => ModelScope.NamesIn(EquationsVM.EquationText ?? "", Path.GetDirectoryName(Path.GetFullPath(ModelPath)))
        .Concat(_lastResult?.VariableNames ?? Array.Empty<string>()).Concat(VariableInfoRows.Select(r => r.Name))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, VariableNameOrder.Instance).ToList();

    private Func<IReadOnlyList<string>>? _nameList;
    /// <summary>For the fields that offer the variables: they ask when they are used.</summary>
    public Func<IReadOnlyList<string>> NameList => _nameList ??= () => VariableNames;

    public double Evaluate(string expression) => ModelSession.ScopeOf(_lastResult, _activeLookupTables, Path.GetDirectoryName(Path.GetFullPath(ModelPath))).Number(expression);

    public void TableChanged(GridTable table) => _tablesChanged = true;
    public void Report(string message) => ErrorBanner = message;

    // ------------------------------------------------------------------ Parametric tables

    private GridTable? _parametricGrid, _lookupGrid;
    public GridTable? ParametricGridTable { get => _parametricGrid; private set => SetProperty(ref _parametricGrid, value); }
    public GridTable? LookupGridTable { get => _lookupGrid; private set => SetProperty(ref _lookupGrid, value); }
    public bool HasLookupTable => LookupGridTable != null;

    private string UnitOf(string variable) => VariableInfoRows.FirstOrDefault(r => r.Name.Equals(variable, StringComparison.OrdinalIgnoreCase))?.Units is { Length: > 0 } unit && unit != "-" ? unit : "";

    private string? FormatOf(string variable) => VariableInfoRows.FirstOrDefault(r => r.Name.Equals(variable, StringComparison.OrdinalIgnoreCase))?.DisplayShown;

    private void ShowParametricGrid() => ParametricGridTable = StoredTable is { } table ? new ParametricGrid(table, UnitOf, FormatOf) : null;

    private void ShowLookupGrid()
    {
        LookupGridTable = !string.IsNullOrEmpty(_selectedLookupTableName) && _activeLookupTables.TryGetTable(_selectedLookupTableName, out var table) ? new LookupGrid(table) : null;
        OnPropertyChanged(nameof(HasLookupTable));
    }

    /// <summary>The list of tables again after one was added or deleted.</summary>
    private void ListParametricTables(string? select)
    {
        ParametricTableNames.Clear();
        foreach (var t in _loadedEesDocument?.ParametricTables ?? new()) ParametricTableNames.Add(t.Name);
        ParametricTableNames.Add(VaryOneVariable);
        // The old choice may have the same name, and the list on the screen lost it when it was cleared.
        _selectedParametricTable = "";
        OnPropertyChanged(nameof(SelectedParametricTable));
        SelectedParametricTable = select ?? ParametricTableNames[0];
        OnPropertyChanged(nameof(HasParametricTables));
    }

    public async void NewParametricTable()
    {
        if (_window == null) return;
        var document = _loadedEesDocument ?? EditedDocument(lenient: true);
        string name = ParametricGrid.FreeName(document);
        while (await VariableListDialog.Ask(_window, "New Parametric table", VariableNames, name, 10) is { } given)
        {
            name = given.Name;
            try
            {
                var table = ParametricGrid.New(document, given.Name, given.Variables, given.Runs);
                _loadedEesDocument = document;
                _tablesChanged = true;
                ErrorBanner = "";
                ListParametricTables(table.Name);
                ShowParametricWindowCommand.Execute(null);
                StatusText = $"{table.Name}: enter the values to vary; Solve Table (F3) calculates the empty cells";
                return;
            }
            catch (FormatException wrong) { ErrorBanner = wrong.Message; }
        }
    }

    public async void DeleteParametricTable()
    {
        if (StoredTable is not { } table) { ErrorBanner = "There is no Parametric table to delete."; return; }
        if (await AskAsync("Delete Parametric table", $"Delete '{table.Name}' with its {table.Rows.Count} runs?", "Delete", "Cancel") != 0) return;
        _loadedEesDocument!.ParametricTables.Remove(table);
        _tablesChanged = true;
        ListParametricTables(null);
    }

    private static readonly FilePickerFileType ParametricFile = new("Parametric table (*.txt)") { Patterns = new[] { "*.txt" } };

    public async void StoreParametricTable()
    {
        if (_window == null) return;
        if (StoredTable is not { } table) { ErrorBanner = "There is no Parametric table to store."; return; }
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Store Parametric Table", SuggestedFileName = table.Name + ".txt", DefaultExtension = ".txt", FileTypeChoices = new[] { ParametricFile } });
        if (file?.TryGetLocalPath() is { } path) Try(() => { File.WriteAllText(path, ParametricTableFile.Write(table, EditedDocument(lenient: true)), new System.Text.UTF8Encoding(false)); StatusText = $"Stored {table.Name} in {Path.GetFileName(path)}"; });
    }

    public async void RetrieveParametricTable()
    {
        if (_window == null) return;
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Retrieve Parametric Table", FileTypeFilter = new[] { ParametricFile } });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        Try(() =>
        {
            var document = _loadedEesDocument ?? EditedDocument(lenient: true);
            var known = document.Variables.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var table = new ModelSession(document, ModelPath).RetrieveParametric(path);
            _loadedEesDocument = document;
            foreach (var added in document.Variables.Where(v => !known.Contains(v.Name) && !VariableInfoRows.Any(r => r.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase)))) VariableInfoRows.Add(ToRow(added));
            _tablesChanged = true;
            ListParametricTables(table.Name);
            ShowParametricWindowCommand.Execute(null);
            StatusText = $"Retrieved {table.Name}: {table.Rows.Count} runs, {table.Columns.Count} variables";
        });
    }

    private void Try(Action action)
    {
        try { action(); ErrorBanner = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidOperationException) { ErrorBanner = ex.Message; }
    }

    // ------------------------------------------------------------------ Lookup tables

    public async void NewLookupTable()
    {
        if (_window == null) return;
        string[] entered = { LookupGrid.FreeName(_activeLookupTables), "2", "10" };
        while (await SmallDialog.Ask(_window, "New Lookup table", ("Name", entered[0]), ("Columns", entered[1]), ("Rows", entered[2])) is { } given)
        {
            entered = given;
            try
            {
                if (!int.TryParse(given[1], out int columns) || !int.TryParse(given[2], out int rows)) throw new FormatException("The numbers of columns and rows must be whole numbers.");
                var table = LookupGrid.New(_activeLookupTables, given[0], columns, rows);
                _tablesChanged = true;
                ErrorBanner = "";
                RefreshLookupTableList();
                SelectedLookupTableName = table.Name;
                ShowLookupWindowCommand.Execute(null);
                return;
            }
            catch (FormatException wrong) { ErrorBanner = wrong.Message; }
        }
    }

    public async void DeleteLookupTable()
    {
        if (LookupGridTable is not { } table) { ErrorBanner = "There is no Lookup table to delete."; return; }
        if (await AskAsync("Delete Lookup table", $"Delete '{table.Name}' with its {table.RowCount} rows?", "Delete", "Cancel") != 0) return;
        _activeLookupTables.RemoveTable(table.Name);
        _tablesChanged = true;
        RefreshLookupTableList();
    }

    // ------------------------------------------------------------------ arrays, variables, order of calculation

    public async void EditArray()
    {
        if (_window == null) return;
        var dialog = new ArrayEditorDialog(EquationsVM.EquationText ?? "", this);
        if (await dialog.ShowDialog<bool>(_window)) EquationsVM.EquationText = dialog.Source;
    }

    /// <summary>Which variables are in use is known only from equations without errors, so they are solved first.</summary>
    public void PurgeUnusedVariables() => Solve(async () =>
    {
        if (_lastResult is not { Succeeded: true } solved) return;
        var names = EditedDocument(lenient: true).UnusedVariables(solved).Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int count = names.Count;
        if (count == 0) { await AskAsync("Purge Unused Variables", "Every variable is in use.", "OK"); return; }
        string list = string.Join(", ", names.Take(12)) + (count > 12 ? ", ..." : "");
        if (await AskAsync("Purge Unused Variables", $"Nothing refers to {(count == 1 ? "this variable" : $"these {count} variables")}:\n{list}\n\nForget {(count == 1 ? "it" : "them")}, with guess values, limits and units?", "Purge", "Cancel") != 0) return;
        if (_loadedEesDocument is { } document) document.Purge(document.Variables.Where(v => names.Contains(v.Name)));
        foreach (var row in VariableInfoRows.Where(r => names.Contains(r.Name)).ToList()) VariableInfoRows.Remove(row);
        _tablesChanged = true;
        StatusText = $"Purged {count} variable(s)";
    });

    public void ShowComputationalFlow()
    {
        void Show()
        {
            if (_window == null || _lastResult == null) return;
            new FlowWindow(ComputationalFlow.Of(_lastResult), line => (_window as MainWindow)?.SelectLine(line)).Show(_window);
        }
        if (_lastResult != null) Show(); else Solve(Show);
    }
}
