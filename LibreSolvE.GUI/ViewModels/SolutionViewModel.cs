// LibreSolvE.GUI/ViewModels/SolutionViewModel.cs
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace LibreSolvE.GUI.ViewModels;

public class VariableResultItem : ObservableObject
{
    public string Name { get; set; } = "";
    public double Value { get; set; }
    public string ValueFormatted { get; set; } = "";
    public string Units { get; set; } = "-";
    public string Source { get; set; } = "";
    public LibreSolvE.Core.Session.VariableLook? Look { get; init; }
    public FontWeight Weight => Look?.Bold == true ? FontWeight.Black : FontWeight.SemiBold;
    public FontStyle Style => Look?.Italic == true ? FontStyle.Italic : FontStyle.Normal;
    public Avalonia.Thickness Box => new(Look?.Boxed == true ? 1 : 0);
    /// <summary>The comment of a key variable and the value in the alternate units.</summary>
    public string? More => string.Join("   ", new[] { Look?.Key is { Length: > 0 } key ? key : null, Look?.Alternate is { } other ? "= " + other : null }.OfType<string>()) is { Length: > 0 } text ? text : null;
    public bool HasMore => More != null;
    public bool IsKey => Look?.Key != null;
}

public class SolutionViewModel : ViewModelBase
{
    private List<VariableResultItem> _allVariables = new();

    public ObservableCollection<VariableResultItem> Variables { get; } = new();

    private string _filterText = "";
    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value))
                ApplyFilter();
        }
    }

    public ObservableCollection<string> PrecisionOptions { get; } = new()
    {
        "Auto (G8)", "4 sig figs", "6 sig figs", "8 sig figs", "10 sig figs"
    };

    private string _selectedPrecision = "Auto (G8)";
    public string SelectedPrecision
    {
        get => _selectedPrecision;
        set
        {
            if (SetProperty(ref _selectedPrecision, value))
                ReformatAllValues();
        }
    }

    private string FormatValue(double val)
    {
        string fmt = _selectedPrecision switch
        {
            "4 sig figs" => "G4",
            "6 sig figs" => "G6",
            "8 sig figs" => "G8",
            "10 sig figs" => "G10",
            _ => "G8"
        };
        return val.ToString(fmt, CultureInfo.InvariantCulture);
    }

    private void ReformatAllValues()
    {
        foreach (var item in _allVariables)
        {
            if (item.Source != "String")
                item.ValueFormatted = item.Look?.Value ?? FormatValue(item.Value);
        }
        ApplyFilter();
    }

    /// <summary>How many variables have the format that hides them.</summary>
    public int HiddenCount { get; private set; }

    public void UpdateResults(VariableStore? store, bool withArrays = true, Func<string, LibreSolvE.Core.Session.VariableLook>? looks = null, bool failed = false)
    {
        (_failed, _waitsFor) = (failed, null);
        int hidden = 0;
        var items = new List<VariableResultItem>();
        if (store != null)
        {
            foreach (var name in store.GetAllVariableNames().Where(n => withArrays || !n.EndsWith(']')).OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
            {
                double val = store.GetVariable(name);
                string u = store.GetUnit(name);
                var look = looks?.Invoke(name);
                if (look?.Hidden == true) { hidden++; continue; }
                string src = store.IsUserExplicitlySet(name) ? "Explicit"
                    : store.IsSolvedSet(name) ? "Solved" : "Calculated";
                items.Add(new VariableResultItem
                {
                    Name = name,
                    Value = val,
                    ValueFormatted = look?.Value ?? FormatValue(val),
                    Look = look,
                    Units = string.IsNullOrEmpty(u) ? "-" : $"[{u}]",
                    Source = src
                });
            }
            foreach (var kvp in store.GetAllStringVariables().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(new VariableResultItem
                {
                    Name = kvp.Key,
                    ValueFormatted = $"'{kvp.Value}'",
                    Look = looks?.Invoke(kvp.Key),
                    Units = "-",
                    Source = "String"
                });
            }
        }

        HiddenCount = hidden;
        _allVariables = items.OrderBy(i => !i.IsKey).ThenBy(i => i.Look?.KeyOrder ?? 0).ToList(); // key variables first
        Dispatcher.UIThread.Post(ApplyFilter);
    }

    private void ApplyFilter()
    {
        Variables.Clear();
        string q = (_filterText ?? "").Trim();
        if (KeyCount == 0 && _keysOnly) KeysOnly = false;
        OnPropertyChanged(nameof(KeyCount));
        OnPropertyChanged(nameof(HasKeys));
        OnPropertyChanged(nameof(KeysLabel));
        foreach (var item in _allVariables)
        {
            if (_keysOnly && !item.IsKey) continue;
            if (string.IsNullOrEmpty(q)
                || item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Units.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Source.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                Variables.Add(item);
            }
        }
        OnPropertyChanged(nameof(EmptyNote));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool _keysOnly;
    /// <summary>What the Key Variables tab of the Solution window is in EES: only those, in their order and with their comments.</summary>
    public bool KeysOnly { get => _keysOnly; set { if (SetProperty(ref _keysOnly, value)) ApplyFilter(); } }
    public int KeyCount => _allVariables.Count(v => v.IsKey);
    public bool HasKeys => KeyCount > 0;
    public string KeysLabel => $"Key Variables ({KeyCount})";

    /// <summary>In place of the values when there are none.</summary>
    public string EmptyNote => Variables.Count > 0 ? ""
        : _allVariables.Count > 0 ? "No variable matches the filter."
        : WaitsFor != null ? $"This model is solved with its table {WaitsFor}: press F3."
        : _failed ? "No solution. The message at the top says why; Residuals (F11) shows how far each equation got."
        : "Solve with F2 to see the values here.";
    public bool IsEmpty => Variables.Count == 0;
    private bool _failed;
    private string? _waitsFor;
    /// <summary>The table that a model without a solution of its own is solved with.</summary>
    public string? WaitsFor { get => _waitsFor; set { _waitsFor = value; OnPropertyChanged(nameof(EmptyNote)); } }

    /// <summary>A comma belongs to names of matrices: T[1,2].</summary>
    private static string Cell(string text) => text.AsSpan().IndexOfAny(",\"\n") < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";

    public string ExportCsv()
    {
        var lines = new List<string> { "Variable,Value,Units,Source" };
        foreach (var v in _allVariables)
            lines.Add(string.Join(',', new[] { v.Name, v.ValueFormatted, v.Units, v.Source }.Select(Cell)));
        return string.Join(Environment.NewLine, lines);
    }
}
