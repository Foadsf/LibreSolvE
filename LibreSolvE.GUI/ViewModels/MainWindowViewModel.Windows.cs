using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Formatting;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>One of the windows of a model. They have the names they have in EES.</summary>
/// <param name="always">False for the tools, which are in the strip only while they are used.</param>
public sealed class ModelWindow(string key, string title, string icon, string tip, bool always) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = title;
    public string Icon { get; } = icon;
    public string Tip { get; } = tip;
    public bool Always { get; } = always;
    private string _title = title;
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    private bool _isActive, _isFloating;
    public bool IsActive { get => _isActive; set { if (SetProperty(ref _isActive, value)) OnPropertyChanged(nameof(IsListed)); } }
    /// <summary>Shown in a window of its own.</summary>
    public bool IsFloating { get => _isFloating; set { if (SetProperty(ref _isFloating, value)) OnPropertyChanged(nameof(IsListed)); } }
    public bool IsListed => Always || IsActive || IsFloating;
}

public sealed record WarningRowItem(int Line, string Where, string Message, string Equation);

/// <summary>Which window of the model is in front, and the windows about the state of the model.</summary>
public partial class MainWindowViewModel
{
    public IReadOnlyList<ModelWindow> ModelWindows { get; } = new ModelWindow[]
    {
        new("Solution", "Solution", "solution", "Solution (Ctrl+U)", true),
        new("Arrays", "Arrays", "arrays", "Arrays (Ctrl+Y)", true),
        new("Residuals", "Residuals", "residuals", "Residuals and solution blocks (F11)", true),
        new("Formatted", "Formatted", "formatted", "Formatted Equations (F10)", true),
        new("Parametric", "Parametric", "table", "Parametric Table (Ctrl+1)", true),
        new("Lookup", "Lookup", "lookup", "Lookup Tables (Ctrl+L)", true),
        new("Plots", "Plots", "plot", "Plot windows (Ctrl+Alt+1)", true),
        new("Diagram", "Diagram", "diagram", "Diagram (Ctrl+D)", true),
        new("Integral", "Integral", "integral", "Integral Table (Ctrl+I)", true),
        new("Warnings", "Warnings", "warning", "Warnings of the last calculation (Ctrl+W)", false),
        new("Debug", "Debug", "debug", "What is missing in the equations, or too many (Ctrl+B)", false),
        new("VariableInfo", "Variable Info", "varinfo", "Guesses, limits and units (F9)", false),
        new("MinMax", "Min/Max", "minmax", "Minimize or maximize a variable (F4)", false),
        new("Uncertainty", "Uncertainty", "uncertainty", "Uncertainty Propagation (F6)", false),
        new("CurveFit", "Curve Fit", "fit", "Fit a curve to numbers", false),
        new("Fluids", "Fluid Properties", "property", "Properties of a fluid at one state", false),
        new("Pi", "Buckingham Π", "pi", "Dimensionless groups", false),
        new("Sliders", "Sliders", "sliders", "Change inputs and watch the solution", false),
        new("Calculator", "Calculator", "calculator", "Calculator (Ctrl+Shift+C)", false)
    };

    private string _activeWindow = "Solution";
    public string ActiveWindow => _activeWindow;

    /// <summary>Brings a window that stands on its own to the front. False when it does not.</summary>
    internal Func<string, bool>? RaiseFloating { get; set; }
    /// <summary>Puts text at the caret of the equations.</summary>
    internal Action<string>? InsertAtCaret { get; set; }

    private ICommand? _showWindowCommand;
    public ICommand ShowWindowCommand => _showWindowCommand ??= new RelayCommand<string>(key => Show(key!));

    public void Show(string key)
    {
        if (RaiseFloating?.Invoke(key) == true) return;
        _activeWindow = key;
        foreach (ModelWindow window in ModelWindows) window.IsActive = window.Key == key;
        OnPropertyChanged(nameof(ActiveWindow));
        foreach (string name in Flags) OnPropertyChanged(name);
        if (key == "Formatted") ShowFormulas();
    }

    private static readonly string[] Flags = typeof(MainWindowViewModel).GetProperties().Where(p => p.Name.StartsWith("In", StringComparison.Ordinal) && p.Name.EndsWith("Window", StringComparison.Ordinal) && p.PropertyType == typeof(bool)).Select(p => p.Name).ToArray();
    public bool InSolutionWindow => _activeWindow == "Solution";
    public bool InArraysWindow => _activeWindow == "Arrays";
    public bool InResidualsWindow => _activeWindow == "Residuals";
    public bool InFormattedWindow => _activeWindow == "Formatted";
    public bool InParametricWindow => _activeWindow == "Parametric";
    public bool InLookupWindow => _activeWindow == "Lookup";
    public bool InPlotsWindow => _activeWindow == "Plots";
    public bool InDiagramWindow => _activeWindow == "Diagram";
    public bool InIntegralWindow => _activeWindow == "Integral";
    public bool InWarningsWindow => _activeWindow == "Warnings";
    public bool InDebugWindow => _activeWindow == "Debug";
    public bool InVariableInfoWindow => _activeWindow == "VariableInfo";
    public bool InMinMaxWindow => _activeWindow == "MinMax";
    public bool InUncertaintyWindow => _activeWindow == "Uncertainty";
    public bool InCurveFitWindow => _activeWindow == "CurveFit";
    public bool InFluidsWindow => _activeWindow == "Fluids";
    public bool InPiWindow => _activeWindow == "Pi";
    public bool InSlidersWindow => _activeWindow == "Sliders";
    public bool InCalculatorWindow => _activeWindow == "Calculator";

    private ModelWindow WindowOf(string key) => ModelWindows.First(w => w.Key == key);

    // ----- tool bar -----

    public bool ShowToolBar
    {
        get => !_preferences.HideToolBar;
        set { _preferences.HideToolBar = !value; KeepPreferences(); OnPropertyChanged(); }
    }

    private bool _smallPlots;
    /// <summary>Plots side by side in a small size, as EES's Plot Thumbnails.</summary>
    public bool SmallPlots { get => _smallPlots; set { if (SetProperty(ref _smallPlots, value)) { OnPropertyChanged(nameof(PlotWidth)); OnPropertyChanged(nameof(PlotHeight)); } } }
    public double PlotWidth => SmallPlots ? 270 : double.NaN;
    public double PlotHeight => SmallPlots ? 180 : 400;

    // ----- Formatted Equations -----

    private IReadOnlyList<MathNotation.Entry>? _formulas;
    public IReadOnlyList<MathNotation.Entry>? Formulas { get => _formulas; private set { if (SetProperty(ref _formulas, value)) OnPropertyChanged(nameof(HasNoFormulas)); } }
    public bool HasNoFormulas => _formulas == null || _formulas.Count == 0;
    private bool _formulaNotes = true, _formulaUnits = true;
    public bool FormulaNotes { get => _formulaNotes; set { if (SetProperty(ref _formulaNotes, value)) ShowFormulas(); } }
    public bool FormulaUnits { get => _formulaUnits; set { if (SetProperty(ref _formulaUnits, value)) ShowFormulas(); } }

    private void ShowFormulas() => Formulas = InFormattedWindow || WindowOf("Formatted").IsFloating ? (_lastChecked ?? _lastResult)?.Notation(FormulaNotes, FormulaUnits) : null;

    /// <summary>Puts one formula, or all, on the clipboard as LaTeX.</summary>
    internal async Task CopyLatexAsync(MathNode? one)
    {
        if (_window?.Clipboard is not { } clipboard || Formulas is not { Count: > 0 } all) return;
        await clipboard.SetTextAsync(one != null ? MathNotation.Latex(one) : "\\begin{align*}\n" + string.Join(" \\\\\n", all.Where(e => e.Formula != null).Select(e => "  " + MathNotation.LatexAligned(e.Formula!, e.Indent))) + "\n\\end{align*}");
        KpiSummary = StatusText = one != null ? "The equation is on the clipboard as LaTeX" : "The equations are on the clipboard as LaTeX";
    }

    internal async Task SaveFormulasAsync(Views.FormattedEquationsView view, MathLine? one)
    {
        if (_window == null || HasNoFormulas) return;
        var file = await _window.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = one != null ? "Save Equation as Picture" : "Save Equations as Picture", SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + (one != null ? $" line {one.Line}" : " equations") + ".png", DefaultExtension = "png",
            FileTypeChoices = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.ImagePng, new Avalonia.Platform.Storage.FilePickerFileType("SVG drawing") { Patterns = new[] { "*.svg" } } }
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(path, MathSvg.Of(one != null ? new[] { one } : new MathLayout().Page(Formulas!, 700, 16)));
            else using (var picture = view.Picture(one)) picture.Save(path);
            KpiSummary = StatusText = $"Saved {Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorBanner = ex.Message; }
    }

    /// <summary>Prints a piece of text, such as the selected equations.</summary>
    internal async void PrintText(string? text)
    {
        if (_window == null || string.IsNullOrWhiteSpace(text)) { StatusText = "Select the equations to print first."; return; }
        var printers = await Task.Run(Core.Printing.Printer.Names);
        var dialog = new Views.PrintDialog(new[] { ("Selection", "Selected equations") }, "Selection", _printing, printers);
        await dialog.ShowDialog(_window);
        if (dialog.Parts is not { Count: > 0 }) return;
        var settings = _printing = dialog.Settings;
        if (dialog.ToFile)
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { Title = "Print into a PDF file", SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + ".pdf", DefaultExtension = "pdf", FileTypeChoices = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.Pdf } });
            if (file?.TryGetLocalPath() is not { } path) return;
            settings = settings with { Printer = path };
        }
        string name = Path.GetFileName(ModelPath), folder = Path.GetDirectoryName(ModelPath) ?? "";
        try { KpiSummary = StatusText = await Task.Run(() => Core.Printing.Printer.Send(Core.Printing.PrintJob.TextPdf(name, text, settings.Landscape), name, settings, folder)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { ErrorBanner = ex.Message; }
    }

    // ----- errors, Warnings, Debug -----

    private int _errorLine;
    /// <summary>The line of the equations that the message is about, or 0.</summary>
    public int ErrorLine { get => _errorLine; private set { SetProperty(ref _errorLine, value); OnPropertyChanged(nameof(HasErrorLine)); OnPropertyChanged(nameof(ErrorLineLabel)); } }
    public bool HasErrorLine => _errorLine > 0;
    public string ErrorLineLabel => $"Go to line {_errorLine}";

    [GeneratedRegex(@"\bline (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex LinePattern();
    private static int LineIn(string message) => LinePattern().Match(message) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int line) ? line : 0;

    public ObservableCollection<WarningRowItem> WarningRows { get; } = new();
    public bool HasWarnings => WarningRows.Count > 0;
    public string WarningsLabel => WarningRows.Count == 1 ? "1 warning" : $"{WarningRows.Count} warnings";

    private void CountWarnings()
    {
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsLabel));
        WindowOf("Warnings").Title = WarningRows.Count > 0 ? $"Warnings ({WarningRows.Count})" : "Warnings";
    }

    private string _debugText = "";
    public string DebugText { get => _debugText; set => SetProperty(ref _debugText, value); }

    private void ShowChecks(LseExecutionResult result)
    {
        WarningRows.Clear();
        foreach (var issue in result.UnitReport?.Issues ?? new()) WarningRows.Add(new WarningRowItem(issue.Line, issue.Line > 0 ? $"line {issue.Line}" : "", issue.Message, issue.Equation));
        bool silent = Core.Session.DisplayDirectives.Of(result).Hidden.Contains("Warnings");
        foreach (string remark in result.Succeeded && !silent ? result.Remarks : Array.Empty<string>())
            WarningRows.Add(new WarningRowItem(LineIn(remark), LineIn(remark) is > 0 and var line ? $"line {line}" : "", remark, ""));
        CountWarnings();
        DebugText = DebugReport(result);
    }

    /// <summary>In words, what the count of the equations says.</summary>
    private static string DebugReport(LseExecutionResult result)
    {
        var text = new StringBuilder();
        ModelCheck? check = result.ParseSucceeded ? ModelCheck.Of(result) : null;
        bool counted = check is { Open.Count: > 0 } or { Surplus.Count: > 0 };
        // The count below says the same as the message, with the lines.
        if (!result.Succeeded && !counted && !string.IsNullOrWhiteSpace(result.FailureMessage)) text.AppendLine(result.FailureMessage).AppendLine();
        if (check == null) return text.ToString().TrimEnd();
        text.AppendLine($"{check.Equations} equations, {check.Variables} variables" + (check.Open.Count == 0 && check.Surplus.Count == 0 ? ": every variable has an equation." : "."));
        if (check.Open.Count > 0)
        {
            text.AppendLine().AppendLine("Not determined by the equations. Give a value or an equation for one of these:");
            foreach (var row in check.Open.Chunk(6).Take(20)) text.AppendLine("   " + string.Join(", ", row));
        }
        if (check.Surplus.Count > 0)
        {
            text.AppendLine().AppendLine("Too many equations for the same variables. One of these has to go, or a variable in them has to be left open:");
            foreach (var (line, equation) in check.Surplus.Take(40)) text.AppendLine($"   line {line,4}   {equation}");
        }
        if (check.Once.Count > 0)
        {
            text.AppendLine().AppendLine("In one equation only, which may be a typing error:");
            foreach (var (name, line, similar) in check.Once.Take(40)) text.AppendLine($"   line {line,4}   {name}" + (similar == null ? "" : $"   (did you mean {similar}?)"));
        }
        if (result.SolveReport is { Residuals.Count: > 0 } report && !result.Succeeded && !counted)
        {
            text.AppendLine().AppendLine("Equations that are furthest from being satisfied:");
            foreach (var r in report.Residuals.OrderByDescending(r => double.IsFinite(r.RelativeResidual) ? r.RelativeResidual : double.MaxValue).Take(10)) text.AppendLine($"   line {r.Line,4}   {r.Equation}   ({r.RelativeResidual.ToString("G3", CultureInfo.InvariantCulture)})");
        }
        return text.ToString().TrimEnd();
    }

    // ----- names to choose from while typing -----

    private List<(string Name, string What)>? _known;
    private static readonly string[] Directives = Core.IO.EesPreprocessor.Directives.Select(d => "$" + d).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
    private static readonly string[] Statements = { "FUNCTION", "PROCEDURE", "SUBPROGRAM", "MODULE", "DUPLICATE", "REPEAT", "UNTIL", "CALL", "END", "IF", "THEN", "ELSE", "ENDIF", "RETURN" };

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9_|`]*\$?")]
    private static partial Regex NamePattern();

    /// <summary>The names that begin with a word: first the variables of the model, then functions and substances.</summary>
    internal IEnumerable<(string Name, string What)> NamesFor(string word, string text)
    {
        if (_known == null)
        {
            var fluids = AllFluids.Select(f => f.Split(' ')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _known = _allFunctionRefs.Where(f => !f.Category.StartsWith("Database", StringComparison.Ordinal) && !f.Name.EndsWith('_'))
                .Select(f => (f.Name, f.Category.StartsWith("Constant", StringComparison.Ordinal) ? "constant " + f.Category[8..].Trim() : "function" + (f.Category.Length > 0 ? " · " + f.Category : "")))
                .Concat(fluids.Select(f => (f, "substance"))).Concat(Statements.Select(s => (s, "statement"))).DistinctBy(n => n.Item1, StringComparer.OrdinalIgnoreCase).OrderBy(n => n.Item1, StringComparer.OrdinalIgnoreCase).ToList();
        }
        bool Begins(string name) => name.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        if (word[0] == '$') return Directives.Where(Begins).Select(d => (d, "directive"));
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hidden = EquationColors.Of(text).Where(p => p.Part is not (EquationPart.Number or EquationPart.Directive)).ToList();
        int skip = 0;
        foreach (Match m in NamePattern().Matches(text))
        {
            while (skip < hidden.Count && hidden[skip].End <= m.Index) skip++;
            if (skip < hidden.Count && hidden[skip].Start <= m.Index || !Begins(m.Value)) continue;
            used[m.Value] = used.GetValueOrDefault(m.Value) + 1;
        }
        // The word itself, as it is being typed, is not a choice.
        if (used.GetValueOrDefault(word) == 1) used.Remove(word);
        var names = _known.Where(k => Begins(k.Name)).ToList();
        return used.Keys.Where(u => !names.Any(k => k.Name.Equals(u, StringComparison.OrdinalIgnoreCase))).OrderBy(u => u, StringComparer.OrdinalIgnoreCase)
            .Select(u => (u, "variable" + (_lastResult is { Succeeded: true, Store: { } store } && store.HasVariable(u) ? $" = {store.GetVariable(u).ToString("G5", CultureInfo.InvariantCulture)}" : ""))).Concat(names);
    }
}
