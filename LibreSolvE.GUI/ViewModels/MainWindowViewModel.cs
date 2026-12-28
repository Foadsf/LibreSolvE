// LibreSolvE.GUI/ViewModels/MainWindowViewModel.cs
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Solver;
using LibreSolvE.Core.Units;
using ScottPlot;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;

namespace LibreSolvE.GUI.ViewModels;

public class ScottPlotViewModel : ViewModelBase
{
    private Plot _plot = new();
    public Plot Plot { get => _plot; set => SetProperty(ref _plot, value); }

    /// <summary>A plot that is drawn as EES draws it, in place of <see cref="Plot"/>.</summary>
    public LibreSolvE.Core.Plotting.PlotData? Drawing { get; init; }
    public bool IsInteractive => Drawing == null;
    /// <summary>Which plot window of the model it is, from 0; -1 for one that is drawn from the solution by itself.</summary>
    public int Window { get; init; } = -1;
    public bool IsWindow => Window >= 0;
    /// <summary>The name on its tab in EES.</summary>
    public string Name { get; init; } = "";

    private string _title = "Plot";
    public string Title { get => _title; set => SetProperty(ref _title, value); }
}

public sealed record ExampleItem(string Name, string Category, string? FilePath, string? EmbeddedCode);

public sealed record BlockRowItem(int Index, int Size, string Method, int Iterations, string MaxResidual, string Variables, string FlowMeta = "");
public sealed record ResidualRowItem(int Line, string BlockLabel, string Residual, string RelResidual, string Equation);
public sealed record UnitIssueRowItem(int Line, string Message, string Equation);
public sealed record FunctionRefItem(string Name, string Category, string Signature);

public sealed class ParameterSliderItem : ViewModelBase
{
    public string Name { get; set; } = "";
    public string Units { get; set; } = "";
    public double Min { get; set; }
    public double Max { get; set; }
    private double _value;
    public Action<string, double>? OnChanged { get; set; }
    public double Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                OnPropertyChanged(nameof(ValueText));
                OnChanged?.Invoke(Name, value);
            }
        }
    }
    public string ValueText => $"{_value:G6}" + (string.IsNullOrEmpty(Units) ? "" : $" [{Units}]");
}

public sealed class VariableInfoRowItem : ViewModelBase
{
    public string Name { get; set; } = "";
    private string _guessText = "1";
    public string GuessText { get => _guessText; set { if (SetProperty(ref _guessText, value)) OnPropertyChanged(nameof(GuessShown)); } }
    public bool GuessIsTold => _directive?.Guess != null;
    public string GuessShown { get => _directive?.Guess ?? _guessText; set { if (!GuessIsTold) GuessText = value; } }
    /// <summary>The guess first shown; the solver gets a guess only when it was changed or came from the file.</summary>
    public string InitialGuessText { get; init; } = "";
    private string _lowerText = "-inf";
    public string LowerText { get => _lowerText; set { if (SetProperty(ref _lowerText, value)) OnPropertyChanged(nameof(LowerShown)); } }
    public bool LowerIsTold => _directive?.Lower != null;
    public string LowerShown { get => _directive?.Lower ?? _lowerText; set { if (!LowerIsTold) LowerText = value; } }
    private string _upperText = "+inf";
    public string UpperText { get => _upperText; set { if (SetProperty(ref _upperText, value)) OnPropertyChanged(nameof(UpperShown)); } }
    public bool UpperIsTold => _directive?.Upper != null;
    public string UpperShown { get => _directive?.Upper ?? _upperText; set { if (!UpperIsTold) UpperText = value; } }
    private string _units = "";
    public string Units { get => _units; set => SetProperty(ref _units, value); }
    public bool UnitsAreTold => _directive?.Units != null;

    private LibreSolvE.Core.Evaluation.VariableDirective? _directive;
    /// <summary>What $VarInfo lines in the equations say about the variable. That counts, and is changed there; what was entered here stays for when the line is gone.</summary>
    public LibreSolvE.Core.Evaluation.VariableDirective? Directive
    {
        get => _directive;
        set
        {
            if (_directive == value) return;
            _directive = value;
            foreach (string name in new[] { nameof(Hint), nameof(GuessIsTold), nameof(LowerIsTold), nameof(UpperIsTold), nameof(UnitsAreTold), nameof(GuessShown), nameof(LowerShown), nameof(UpperShown) }) OnPropertyChanged(name);
        }
    }
    public string? Hint => _directive == null ? null : "A $VarInfo line in the equations sets " + string.Join(", ", new[] { GuessIsTold ? "the guess" : null, LowerIsTold ? "the lower limit" : null, UpperIsTold ? "the upper limit" : null, UnitsAreTold ? "the units" : null }.OfType<string>().DefaultIfEmpty("the display")) + ".";
    private string _valueFormatted = "";
    public string ValueFormatted { get => _valueFormatted; set => SetProperty(ref _valueFormatted, value); }
}

public partial class MainWindowViewModel : ViewModelBase
{
    private Window? _window;
    private string _filePath = "";
    private bool _isDarkTheme = false;
    private LseExecutionResult? _lastResult;

    private string _statusText = "Ready";
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    private string _windowTitle = "LibreSolvE Studio";
    public string WindowTitle { get => _windowTitle; set => SetProperty(ref _windowTitle, value); }

    private bool _showShortcutsPanel;
    public bool ShowShortcutsPanel { get => _showShortcutsPanel; set => SetProperty(ref _showShortcutsPanel, value); }

    private bool _hasNoBlocks;
    public bool HasNoBlocks { get => _hasNoBlocks; set => SetProperty(ref _hasNoBlocks, value); }

    // EES Signature Function Info Builder (Ctrl+I)
    private bool _showFuncInfoBuilder;
    public bool ShowFuncInfoBuilder { get => _showFuncInfoBuilder; set => SetProperty(ref _showFuncInfoBuilder, value); }

    public ObservableCollection<string> BuilderProperties { get; } = new()
    {
        "Enthalpy", "Entropy", "Temperature", "Pressure", "Volume", "Density",
        "Quality", "Cp", "Cv", "Viscosity", "Conductivity", "Prandtl",
        "SoundSpeed", "Exergy", "Phase$", "HX"
    };
    public ObservableCollection<string> BuilderInputPairs { get; } = new()
    {
        "T, P", "P, x", "T, x", "P, h", "P, s", "T, s", "h, s", "T (Ideal Gas)"
    };
    private string _builderProperty = "Enthalpy";
    public string BuilderProperty { get => _builderProperty; set { if (SetProperty(ref _builderProperty, value)) UpdateFuncInfoPreview(); } }
    private string _builderFluid = "Water";
    public string BuilderFluid { get => _builderFluid; set { if (SetProperty(ref _builderFluid, value)) UpdateFuncInfoPreview(); } }
    private string _builderInputPair = "T, P";
    public string BuilderInputPair { get => _builderInputPair; set { if (SetProperty(ref _builderInputPair, value)) UpdateFuncInfoPreview(); } }
    private string _builderPreview = "h_1 = Enthalpy(Water, T=T_1, P=P_1)";
    public string BuilderPreview { get => _builderPreview; set => SetProperty(ref _builderPreview, value); }

    // EES Unit Conversion Info Dialog (Ctrl+U, TConvertInfoDlg parity)
    private bool _showUnitConverter;
    public bool ShowUnitConverter { get => _showUnitConverter; set => SetProperty(ref _showUnitConverter, value); }
    private string _convFromUnit = "kPa";
    public string ConvFromUnit { get => _convFromUnit; set { if (SetProperty(ref _convFromUnit, value)) UpdateUnitConversionPreview(); } }
    private string _convToUnit = "psia";
    public string ConvToUnit { get => _convToUnit; set { if (SetProperty(ref _convToUnit, value)) UpdateUnitConversionPreview(); } }
    private string _convInputValue = "101.325";
    public string ConvInputValue { get => _convInputValue; set { if (SetProperty(ref _convInputValue, value)) UpdateUnitConversionPreview(); } }
    private string _convResultText = "101.325 kPa = 14.69595 psia  (factor = 0.1450377)";
    public string ConvResultText { get => _convResultText; set => SetProperty(ref _convResultText, value); }
    private string _convFormulaPreview = "CONVERT('kPa', 'psia')";
    public string ConvFormulaPreview { get => _convFormulaPreview; set => SetProperty(ref _convFormulaPreview, value); }

    // Parametric Sweep Log Spacing (TAlterValuesDlg parity)
    private bool _sweepLogSpaced;
    public bool SweepLogSpaced { get => _sweepLogSpaced; set => SetProperty(ref _sweepLogSpaced, value); }

    // 2D Contour / Heatmap Plot Setup (TContourSetup parity)
    private bool _showContourSetup;
    public bool ShowContourSetup { get => _showContourSetup; set => SetProperty(ref _showContourSetup, value); }
    private string _contourXVar = "";
    public string ContourXVar { get => _contourXVar; set => SetProperty(ref _contourXVar, value); }
    private string _contourXRange = "";
    public string ContourXRange { get => _contourXRange; set => SetProperty(ref _contourXRange, value); }
    private string _contourYVar = "";
    public string ContourYVar { get => _contourYVar; set => SetProperty(ref _contourYVar, value); }
    private string _contourYRange = "";
    public string ContourYRange { get => _contourYRange; set => SetProperty(ref _contourYRange, value); }
    private string _contourZVar = "";
    public string ContourZVar { get => _contourZVar; set => SetProperty(ref _contourZVar, value); }
    private string _contourGridN = "10";
    public string ContourGridN { get => _contourGridN; set => SetProperty(ref _contourGridN, value); }

    // Interactive Plots Toolbar Options (Grid + Log-Y + PNG/SVG Export)
    private bool _plotShowGrid = true;
    public bool PlotShowGrid
    {
        get => _plotShowGrid;
        set { if (SetProperty(ref _plotShowGrid, value)) RebuildPlots(_lastResult, _lastSweepPlot); }
    }
    private bool _plotLogY;
    public bool PlotLogY
    {
        get => _plotLogY;
        set { if (SetProperty(ref _plotLogY, value)) RebuildPlots(_lastResult, _lastSweepPlot); }
    }
    private (ParametricTableResult Sweep, string YCol)? _lastSweepPlot;

    private bool _isSolving;
    public bool IsSolving
    {
        get => _isSolving;
        set { if (SetProperty(ref _isSolving, value)) OnPropertyChanged(nameof(SolveButtonLabel)); }
    }
    public string SolveButtonLabel => IsSolving ? "■ Stop" : "▶ Solve";

    private bool _isSidebarVisible = true;
    public bool IsSidebarVisible { get => _isSidebarVisible; set => SetProperty(ref _isSidebarVisible, value); }

    private int _selectedTabIndex;
    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }

    public string PlotsTabHeader => PlotViewModels.Count > 0 ? $"Plots ({PlotViewModels.Count})" : "Plots";

    private EesDocument? _loadedEesDocument;
    private LookupTableStore _activeLookupTables = new();

    // Find & Replace Bar + Editor Font Zoom
    private bool _showFindBar;
    public bool ShowFindBar { get => _showFindBar; set => SetProperty(ref _showFindBar, value); }
    private string _findText = "";
    public string FindText { get => _findText; set { if (SetProperty(ref _findText, value)) UpdateFindCount(); } }
    private string _replaceText = "";
    public string ReplaceText { get => _replaceText; set => SetProperty(ref _replaceText, value); }
    private string _findCountText = "";
    public string FindCountText { get => _findCountText; set => SetProperty(ref _findCountText, value); }
    private double _editorFontSize = 13.0;
    public double EditorFontSize { get => _editorFontSize; set => SetProperty(ref _editorFontSize, Math.Clamp(value, 9.5, 22.0)); }

    // Reference Category Filter
    public ObservableCollection<string> ReferenceCategories { get; } = new()
    {
        "All", "Math", "Trig", "Thermo Property", "Solid/Liquid Prop",
        "Fluid Mechanics", "Heat Transfer", "Gas Dynamics", "Complex", "Constant", "Database"
    };
    private string _selectedRefCategory = "All";
    public string SelectedRefCategory
    {
        get => _selectedRefCategory;
        set { if (SetProperty(ref _selectedRefCategory, value)) ApplyFunctionFilter(); }
    }

    // Live Parameter Sliders (Interactive Diagram Controls)
    public ObservableCollection<ParameterSliderItem> ParameterSliders { get; } = new();
    private bool _suppressSliderSolve;

    // Lookup Tables Viewer / Importer
    public ObservableCollection<string> LookupTableNames { get; } = new();
    private string? _selectedLookupTableName;
    public string? SelectedLookupTableName
    {
        get => _selectedLookupTableName;
        set { if (SetProperty(ref _selectedLookupTableName, value)) RefreshLookupTableText(); }
    }
    private string _lookupTableText = "No Lookup Tables loaded yet. Open a binary .EES file containing embedded Lookup Tables (e.g., Copper.ees, drag.ees) or click 'Import CSV/LKT'.";
    public string LookupTableText { get => _lookupTableText; set => SetProperty(ref _lookupTableText, value); }

    // Clean segmented sub-views (eliminates tab bloat while covering all EES windows)
    private bool _showSolutionTable = true;
    public bool ShowSolutionTable { get => _showSolutionTable; set => SetProperty(ref _showSolutionTable, value); }
    private bool _showVariableInfo;
    public bool ShowVariableInfo { get => _showVariableInfo; set => SetProperty(ref _showVariableInfo, value); }
    private bool _showArraysTable;
    public bool ShowArraysTable { get => _showArraysTable; set => SetProperty(ref _showArraysTable, value); }
    private bool _showLiveSliders;
    public bool ShowLiveSliders { get => _showLiveSliders; set => SetProperty(ref _showLiveSliders, value); }
    private bool _showLookupAnalyze;
    public bool ShowLookupAnalyze { get => _showLookupAnalyze; set => SetProperty(ref _showLookupAnalyze, value); }

    private string _arraysTableText = "Solve a model containing array variables to fill the Arrays window.";
    public string ArraysTableText { get => _arraysTableText; set => SetProperty(ref _arraysTableText, value); }

    private bool _showFormattedMath = true;
    public bool ShowFormattedMath { get => _showFormattedMath; set => SetProperty(ref _showFormattedMath, value); }
    private bool _showBlocksMath;
    public bool ShowBlocksMath { get => _showBlocksMath; set => SetProperty(ref _showBlocksMath, value); }
    private bool _showIntegralMath;
    public bool ShowIntegralMath { get => _showIntegralMath; set => SetProperty(ref _showIntegralMath, value); }
    private bool _showCalculatorMath;
    public bool ShowCalculatorMath { get => _showCalculatorMath; set => SetProperty(ref _showCalculatorMath, value); }

    private bool _showSweepAnalyze = true;
    public bool ShowSweepAnalyze { get => _showSweepAnalyze; set => SetProperty(ref _showSweepAnalyze, value); }
    private bool _showOptAnalyze;
    public bool ShowOptAnalyze { get => _showOptAnalyze; set => SetProperty(ref _showOptAnalyze, value); }
    private bool _showCurveFitAnalyze;
    public bool ShowCurveFitAnalyze { get => _showCurveFitAnalyze; set => SetProperty(ref _showCurveFitAnalyze, value); }
    private bool _showUncAnalyze;
    public bool ShowUncAnalyze { get => _showUncAnalyze; set => SetProperty(ref _showUncAnalyze, value); }

    private bool _showThermoFluid = true;
    public bool ShowThermoFluid { get => _showThermoFluid; set => SetProperty(ref _showThermoFluid, value); }
    private bool _showThermoPi;
    public bool ShowThermoPi { get => _showThermoPi; set => SetProperty(ref _showThermoPi, value); }

    private string _piSummaryText = "";
    public string PiSummaryText
    {
        get => _piSummaryText;
        set { if (SetProperty(ref _piSummaryText, value)) OnPropertyChanged(nameof(HasPiSummary)); }
    }
    public bool HasPiSummary => !string.IsNullOrWhiteSpace(_piSummaryText);

    private string _exampleSearchText = "";
    public string ExampleSearchText
    {
        get => _exampleSearchText;
        set { if (SetProperty(ref _exampleSearchText, value)) ApplyExampleFilter(); }
    }
    public ObservableCollection<ExampleItem> FilteredExamples { get; } = new();

    private string _kpiSummary = "Ready to solve";
    public string KpiSummary { get => _kpiSummary; set => SetProperty(ref _kpiSummary, value); }

    private string _unitSystemSummary = "SI mass C kPa kJ Rad";
    public string UnitSystemSummary { get => _unitSystemSummary; set => SetProperty(ref _unitSystemSummary, value); }

    private string _remarksText = "";
    /// <summary>Values that did not come from the equations, and notes on the property data.</summary>
    public string RemarksText { get => _remarksText; set { if (SetProperty(ref _remarksText, value)) OnPropertyChanged(nameof(HasRemarks)); } }
    public bool HasRemarks => _remarksText.Length > 0;

    private string _errorBanner = "";
    public string ErrorBanner { get => _errorBanner; set { SetProperty(ref _errorBanner, value ?? ""); OnPropertyChanged(nameof(HasErrorBanner)); } }
    public bool HasErrorBanner => !string.IsNullOrWhiteSpace(_errorBanner);

    private string _formattedEquationsText = "";
    public string FormattedEquationsText { get => _formattedEquationsText; set => SetProperty(ref _formattedEquationsText, value); }

    private string _parametricSummaryText = "Configure a variable range above and click 'Run Sweep'\nto populate the Parametric Table and Plot.";
    public string ParametricSummaryText { get => _parametricSummaryText; set => SetProperty(ref _parametricSummaryText, value); }

    private string _analysisOutputText = "Results appear here.";
    public string AnalysisOutputText { get => _analysisOutputText; set => SetProperty(ref _analysisOutputText, value); }

    private string _outputText = "";
    public string OutputText { get => _outputText; set => SetProperty(ref _outputText, value); }

    private string _themeButtonLabel = "Dark";
    public string ThemeButtonLabel { get => _themeButtonLabel; set => SetProperty(ref _themeButtonLabel, value); }

    // Solver & Stop Criteria Settings (EES StopCriteria + UnitSystem dialog parity)
    public ObservableCollection<string> AvailableSolvers { get; } = new() { "Hybrid Newton", "Levenberg-Marquardt", "Nelder-Mead" };
    private string _selectedSolver = "Hybrid Newton";
    public string SelectedSolver { get => _selectedSolver; set => SetProperty(ref _selectedSolver, value); }

    public ObservableCollection<string> AvailableOdeMethods { get; } = new() { "Auto", "RK45", "RK4", "Stiff", "Trap-Richardson" };
    private string _selectedOdeMethod = "Auto";
    public string SelectedOdeMethod { get => _selectedOdeMethod; set => SetProperty(ref _selectedOdeMethod, value); }

    private string _stopResidTol = "1e-9";
    public string StopResidTol { get => _stopResidTol; set => SetProperty(ref _stopResidTol, value); }
    private string _stopChangeTol = "1e-9";
    public string StopChangeTol { get => _stopChangeTol; set => SetProperty(ref _stopChangeTol, value); }
    private string _stopMaxIter = "1000";
    public string StopMaxIter { get => _stopMaxIter; set => SetProperty(ref _stopMaxIter, value); }
    private bool _enableBroyden = true;
    public bool EnableBroyden { get => _enableBroyden; set => SetProperty(ref _enableBroyden, value); }

    // Interactive Unit System Config (TSelUnitsDlg parity)
    public ObservableCollection<string> UnitSystemsList { get; } = new() { "SI", "Eng" };
    public ObservableCollection<string> MassBasisList { get; } = new() { "mass", "molar" };
    public ObservableCollection<string> TempUnitsList { get; } = new() { "C", "K", "F", "R" };
    public ObservableCollection<string> PressureUnitsList { get; } = new() { "kPa", "bar", "Pa", "MPa", "psia", "atm" };
    public ObservableCollection<string> EnergyUnitsList { get; } = new() { "kJ", "J", "MJ", "Btu" };
    public ObservableCollection<string> TrigUnitsList { get; } = new() { "Rad", "Deg" };

    private string _cfgSystem = "SI";
    public string CfgSystem { get => _cfgSystem; set => SetProperty(ref _cfgSystem, value); }
    private string _cfgBasis = "mass";
    public string CfgBasis { get => _cfgBasis; set => SetProperty(ref _cfgBasis, value); }
    private string _cfgTemp = "C";
    public string CfgTemp { get => _cfgTemp; set => SetProperty(ref _cfgTemp, value); }
    private string _cfgPress = "kPa";
    public string CfgPress { get => _cfgPress; set => SetProperty(ref _cfgPress, value); }
    private string _cfgEnergy = "kJ";
    public string CfgEnergy { get => _cfgEnergy; set => SetProperty(ref _cfgEnergy, value); }
    private string _cfgTrig = "Rad";
    public string CfgTrig { get => _cfgTrig; set => SetProperty(ref _cfgTrig, value); }
    private bool _useCustomUnitConfig;

    // Optimization Algorithm Picker (all 6 EES Minmaxu algorithms)
    public ObservableCollection<string> AvailableOptAlgos { get; } = new()
    {
        "Auto", "Quadratic (1D)", "Golden Section (1D)", "DIRECT (Global)", "Nelder-Mead", "Variable Metric (BFGS)", "Genetic"
    };
    private string _selectedOptAlgo = "Auto";
    public string SelectedOptAlgo { get => _selectedOptAlgo; set => SetProperty(ref _selectedOptAlgo, value); }

    // Curve Fit & Linear Regression Inputs (TCurveFitDlg parity)
    public ObservableCollection<string> AvailableFitModels { get; } = new() { "linear", "poly2", "poly3", "poly4", "exp", "power", "log" };
    private string _selectedFitModel = "poly2";
    public string SelectedFitModel { get => _selectedFitModel; set => SetProperty(ref _selectedFitModel, value); }
    private string _fitXInput = "1, 2, 3, 4, 5, 6";
    public string FitXInput { get => _fitXInput; set => SetProperty(ref _fitXInput, value); }
    private string _fitYInput = "2.1, 5.9, 11.8, 20.2, 30.1, 42.3";
    public string FitYInput { get => _fitYInput; set => SetProperty(ref _fitYInput, value); }
    private string _curveFitOutput = "Enter X and Y data arrays above and click Fit & Plot.";
    public string CurveFitOutput { get => _curveFitOutput; set => SetProperty(ref _curveFitOutput, value); }

    // Interactive Calculator Scratchpad (TCalculator parity)
    private string _calcExpression = "Enthalpy(Water, T=500, P=8000)";
    public string CalcExpression { get => _calcExpression; set => SetProperty(ref _calcExpression, value); }
    private string _calcOutput = "Evaluate any EES expression against the current solved variables (e.g. w_net / q_in, SIN(pi/6), Enthalpy(Water, T=500, P=8000)).";
    public string CalcOutput { get => _calcOutput; set => SetProperty(ref _calcOutput, value); }

    // Function & Constant Reference Browser (TFuncInfoDlg / TConstantDlg parity)
    private string _funcSearchText = "";
    public string FuncSearchText
    {
        get => _funcSearchText;
        set { if (SetProperty(ref _funcSearchText, value)) ApplyFunctionFilter(); }
    }
    private readonly List<FunctionRefItem> _allFunctionRefs = new();
    public ObservableCollection<FunctionRefItem> FilteredFunctionRefs { get; } = new();
    public ObservableCollection<VariableInfoRowItem> VariableInfoRows { get; } = new();

    // Parametric Sweep Inputs
    private string _sweepVariable = "";
    public string SweepVariable { get => _sweepVariable; set => SetProperty(ref _sweepVariable, value); }
    private string _sweepStart = "";
    public string SweepStart { get => _sweepStart; set => SetProperty(ref _sweepStart, value); }
    private string _sweepEnd = "";
    public string SweepEnd { get => _sweepEnd; set => SetProperty(ref _sweepEnd, value); }
    private string _sweepSteps = "13";
    public string SweepSteps { get => _sweepSteps; set => SetProperty(ref _sweepSteps, value); }
    private string _sweepPlotY = "";
    public string SweepPlotY { get => _sweepPlotY; set => SetProperty(ref _sweepPlotY, value); }

    // Optimization & Uncertainty Inputs
    private string _optObjective = "";
    public string OptObjective { get => _optObjective; set => SetProperty(ref _optObjective, value); }
    private string _optDecision = "";
    public string OptDecision { get => _optDecision; set => SetProperty(ref _optDecision, value); }
    private string _optLower = "";
    public string OptLower { get => _optLower; set => SetProperty(ref _optLower, value); }
    private string _optUpper = "";
    public string OptUpper { get => _optUpper; set => SetProperty(ref _optUpper, value); }
    private bool _optMaximize = true;
    public bool OptMaximize { get => _optMaximize; set => SetProperty(ref _optMaximize, value); }

    private string _uncTarget = "";
    public string UncTarget { get => _uncTarget; set => SetProperty(ref _uncTarget, value); }
    private string _uncInputs = "";
    public string UncInputs { get => _uncInputs; set => SetProperty(ref _uncInputs, value); }

    private bool _autoUnitsEnabled;
    public bool AutoUnitsEnabled
    {
        get => _autoUnitsEnabled;
        set { if (SetProperty(ref _autoUnitsEnabled, value)) RunFile(); }
    }

    // Interactive Thermo Property Explorer & Buckingham Pi Lab
    public IReadOnlyList<string> AllFluids => LibreSolvE.Core.Properties.ThermophysicalProperties.SupportedFluids;
    private string _selectedFluid = "Water";
    public string SelectedFluid { get => _selectedFluid; set => SetProperty(ref _selectedFluid, value); }
    private string _thermoArg1 = "T=500";
    public string ThermoArg1 { get => _thermoArg1; set => SetProperty(ref _thermoArg1, value); }
    private string _thermoArg2 = "P=8000";
    public string ThermoArg2 { get => _thermoArg2; set => SetProperty(ref _thermoArg2, value); }
    private string _piVariablesInput = "F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2], sigma[N/m]";
    public string PiVariablesInput { get => _piVariablesInput; set => SetProperty(ref _piVariablesInput, value); }
    private string _piRepeatingInput = "rho, V, D";
    public string PiRepeatingInput { get => _piRepeatingInput; set => SetProperty(ref _piRepeatingInput, value); }
    private string _thermoLabOutput = "Select a substance and click Lookup / Plot T-s / Plot P-h,\nor compute exact Buckingham Pi groups above.";
    public string ThermoLabOutput { get => _thermoLabOutput; set => SetProperty(ref _thermoLabOutput, value); }

    // Child ViewModels & Collections
    public EquationsViewModel EquationsVM { get; } = new();
    public SolutionViewModel SolutionVM { get; } = new();
    public IntegralTableViewModel IntegralTableVM { get; } = new();
    public DebugLogViewModel DebugLogVM { get; } = new();
    public ObservableCollection<ScottPlotViewModel> PlotViewModels { get; } = new();
    public ObservableCollection<ExampleItem> Examples { get; } = new();
    public ObservableCollection<BlockRowItem> BlockRows { get; } = new();
    public ObservableCollection<ResidualRowItem> ResidualRows { get; } = new();
    public ObservableCollection<UnitIssueRowItem> UnitIssueRows { get; } = new();
    public ObservableCollection<string> QuickSnippets { get; } = new()
    {
        "Enthalpy(Water, T=500, P=8000)",
        "Entropy(Water, P=10, x=0)",
        "Volume(R134a, T=50, P=700)",
        "HumRat(AirH2O, T=25, P=101.325, R=0.5)",
        "CONVERT(ft^2/s^2, Btu/lbm)",
        "CONVERTTEMP(C, K, 25)",
        "DUPLICATE i = 1, 10\n  X[i] = i^2\nEND",
        "$UnitSystem SI C kPa kJ mass",
        "PD(u, t) + u * PD(u, x) = nu * PD(u, x, 2)",
        "DIV_GRAD(k, T) = eps * sigma * (T^4 - T_inf^4)",
        "-LAP(u) + u^2 - v = f1",
        "{$UNITS auto}",
        "{$PI F_D, rho, V, D, mu, g repeating=[rho, V, D]}"
    };

    private ExampleItem? _selectedExample;
    public ExampleItem? SelectedExample
    {
        get => _selectedExample;
        set
        {
            var previous = _selectedExample;
            if (!SetProperty(ref _selectedExample, value) || value == null) return;
            if (HasUnsavedChanges) _ = AskThenLoadAsync(value, previous);
            else LoadExample(value);
        }
    }

    private async Task AskThenLoadAsync(ExampleItem chosen, ExampleItem? previous)
    {
        if (await MayDiscardAsync()) { LoadExample(chosen); return; }
        _selectedExample = previous;
        OnPropertyChanged(nameof(SelectedExample));
    }

    // Commands
    public ICommand NewCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand ImportRisCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand SolveOrStopCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand SolveTableCommand { get; }
    public ICommand MinMaxCommand { get; }
    public ICommand MinMaxTableCommand { get; }
    public ICommand UncertaintyCommand { get; }
    public ICommand UncertaintyTableCommand { get; }
    public ICommand CheckUnitsCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ToggleSidebarCommand { get; }
    public ICommand RunParametricCommand { get; }
    public ICommand RunOptimizeCommand { get; }
    public ICommand RunUncertaintyCommand { get; }
    public ICommand CopySolutionCsvCommand { get; }
    public ICommand ExportHtmlReportCommand { get; }
    public ICommand ExportLatexReportCommand { get; }
    public ICommand ToggleUnitConverterCommand { get; }
    public ICommand PasteUnitConvCommand { get; }
    public ICommand ToggleContourSetupCommand { get; }
    public ICommand RunContourPlotCommand { get; }
    public ICommand LookupFluidCommand { get; }
    public ICommand PlotFluidDomeCommand { get; }
    public ICommand ComputeBuckinghamPiCommand { get; }
    public ICommand InsertSnippetCommand { get; }
    public ICommand UpdateGuessesCommand { get; }
    public ICommand ResetGuessesCommand { get; }
    public ICommand ResetLimitsCommand { get; }
    public ICommand ApplyUnitConfigCommand { get; }
    public ICommand RunCurveFitCommand { get; }
    public ICommand EvaluateCalculatorCommand { get; }
    public ICommand ShowSolutionWindowCommand { get; }
    public ICommand ShowVariableInfoWindowCommand { get; }
    public ICommand ShowArraysWindowCommand { get; }
    public ICommand ShowFormattedWindowCommand { get; }
    public ICommand ShowBlocksResidualsWindowCommand { get; }
    public ICommand ShowIntegralWindowCommand { get; }
    public ICommand ShowCalculatorWindowCommand { get; }
    public ICommand ShowPlotsWindowCommand { get; }
    public ICommand ShowParametricWindowCommand { get; }
    public ICommand ShowOptimizeWindowCommand { get; }
    public ICommand ShowCurveFitWindowCommand { get; }
    public ICommand ShowUncertaintyWindowCommand { get; }
    public ICommand ShowThermoWindowCommand { get; }
    public ICommand ShowPiWindowCommand { get; }
    public ICommand ShowLookupWindowCommand { get; }
    public ICommand ShowLiveSlidersCommand { get; }
    public ICommand ToggleFindBarCommand { get; }
    public ICommand ReplaceAllCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ImportLookupCsvCommand { get; }
    public ICommand PlotLookupTableCommand { get; }
    public ICommand CopyArraysCsvCommand { get; }
    public ICommand ToggleShortcutsCommand { get; }
    public ICommand ToggleCommentCommand { get; }
    public ICommand ToggleFuncInfoCommand { get; }
    public ICommand PasteFuncInfoCommand { get; }
    public ICommand CheckEquationsCommand { get; }
    public ICommand ExportPlotPngCommand { get; }
    public ICommand ExportPlotSvgCommand { get; }
    public ICommand ExportSweepCsvCommand { get; }
    public ICommand ExportLookupCsvCommand { get; }
    public ICommand ExitCommand { get; }

    public MainWindowViewModel()
    {
        NewCommand = new AsyncRelayCommand(NewFileAsync);
        OpenCommand = new AsyncRelayCommand(OpenFileAsync);
        SaveCommand = new AsyncRelayCommand(SaveFileAsync);
        SaveAsCommand = new AsyncRelayCommand(() => SaveFileAsAsync());
        ImportRisCommand = new AsyncRelayCommand(ImportRisAsync);
        RunCommand = new RelayCommand(RunFile);
        SolveOrStopCommand = new RelayCommand(() => { if (IsSolving) Stop(); else RunFile(); });
        StopCommand = new RelayCommand(Stop);
        SolveTableCommand = new RelayCommand(SolveTableKey);
        MinMaxTableCommand = new RelayCommand(() => OpenForEachRun(ShowOptimizeWindowCommand!));
        UncertaintyTableCommand = new RelayCommand(() => OpenForEachRun(ShowUncertaintyWindowCommand!));
        MinMaxCommand = new RelayCommand(() => { ForEachRun = false; ShowOptimizeWindowCommand!.Execute(null); });
        UncertaintyCommand = new RelayCommand(() => { ForEachRun = false; ShowUncertaintyWindowCommand!.Execute(null); });
        CheckUnitsCommand = new RelayCommand(CheckUnits);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarVisible = !IsSidebarVisible);
        RunParametricCommand = new RelayCommand(RunParametric);
        RunOptimizeCommand = new RelayCommand(RunOptimize);
        RunUncertaintyCommand = new RelayCommand(RunUncertainty);
        CopySolutionCsvCommand = new AsyncRelayCommand(CopySolutionCsvAsync);
        ExportHtmlReportCommand = new AsyncRelayCommand(ExportHtmlReportAsync);
        ExportLatexReportCommand = new AsyncRelayCommand(ExportLatexReportAsync);
        ToggleUnitConverterCommand = new RelayCommand(() => { ShowUnitConverter = !ShowUnitConverter; UpdateUnitConversionPreview(); });
        PasteUnitConvCommand = new RelayCommand(() => { InsertSnippet(ConvFormulaPreview); ShowUnitConverter = false; StatusText = $"Inserted: {ConvFormulaPreview}"; });
        ToggleContourSetupCommand = new RelayCommand(() => { SelectedTabIndex = 1; ShowContourSetup = !ShowContourSetup; });
        RunContourPlotCommand = new RelayCommand(RunContourPlot);
        LookupFluidCommand = new RelayCommand(RunFluidLookup);
        PlotFluidDomeCommand = new RelayCommand<string>(RunPlotFluidDome);
        ComputeBuckinghamPiCommand = new RelayCommand(RunInteractiveBuckinghamPi);
        InsertSnippetCommand = new RelayCommand<string>(InsertSnippet);
        UpdateGuessesCommand = new RelayCommand(UpdateGuessesFromSolution);
        ResetGuessesCommand = new RelayCommand(ResetAllGuesses);
        ResetLimitsCommand = new RelayCommand(ResetAllLimits);
        ApplyUnitConfigCommand = new RelayCommand(ApplyUnitConfigAndSolve);
        RunCurveFitCommand = new RelayCommand(RunCurveFit);
        EvaluateCalculatorCommand = new RelayCommand(EvaluateCalculator);
        ShowSolutionWindowCommand = new RelayCommand(() => { SelectedTabIndex = 0; ShowSolutionTable = true; ShowVariableInfo = false; ShowArraysTable = false; ShowLiveSliders = false; });
        ShowVariableInfoWindowCommand = new RelayCommand(() => { SelectedTabIndex = 0; ShowSolutionTable = false; ShowVariableInfo = true; ShowArraysTable = false; ShowLiveSliders = false; });
        ShowArraysWindowCommand = new RelayCommand(() => { SelectedTabIndex = 0; ShowSolutionTable = false; ShowVariableInfo = false; ShowArraysTable = true; ShowLiveSliders = false; });
        ShowLiveSlidersCommand = new RelayCommand(() => { SelectedTabIndex = 0; ShowSolutionTable = false; ShowVariableInfo = false; ShowArraysTable = false; ShowLiveSliders = true; });
        ShowPlotsWindowCommand = new RelayCommand(() => { SelectedTabIndex = 1; });
        ShowFormattedWindowCommand = new RelayCommand(() => { SelectedTabIndex = 2; ShowFormattedMath = true; ShowBlocksMath = false; ShowIntegralMath = false; ShowCalculatorMath = false; });
        ShowBlocksResidualsWindowCommand = new RelayCommand(() => { SelectedTabIndex = 2; ShowFormattedMath = false; ShowBlocksMath = true; ShowIntegralMath = false; ShowCalculatorMath = false; });
        ShowIntegralWindowCommand = new RelayCommand(() => { SelectedTabIndex = 2; ShowFormattedMath = false; ShowBlocksMath = false; ShowIntegralMath = true; ShowCalculatorMath = false; });
        ShowCalculatorWindowCommand = new RelayCommand(() => { SelectedTabIndex = 2; ShowFormattedMath = false; ShowBlocksMath = false; ShowIntegralMath = false; ShowCalculatorMath = true; });
        ShowParametricWindowCommand = new RelayCommand(() => { SelectedTabIndex = 3; ShowSweepAnalyze = true; ShowOptAnalyze = false; ShowCurveFitAnalyze = false; ShowUncAnalyze = false; ShowLookupAnalyze = false; });
        ShowOptimizeWindowCommand = new RelayCommand(() => { SelectedTabIndex = 3; ShowSweepAnalyze = false; ShowOptAnalyze = true; ShowCurveFitAnalyze = false; ShowUncAnalyze = false; ShowLookupAnalyze = false; });
        ShowCurveFitWindowCommand = new RelayCommand(() => { SelectedTabIndex = 3; ShowSweepAnalyze = false; ShowOptAnalyze = false; ShowCurveFitAnalyze = true; ShowUncAnalyze = false; ShowLookupAnalyze = false; });
        ShowUncertaintyWindowCommand = new RelayCommand(() => { SelectedTabIndex = 3; ShowSweepAnalyze = false; ShowOptAnalyze = false; ShowCurveFitAnalyze = false; ShowUncAnalyze = true; ShowLookupAnalyze = false; });
        ShowLookupWindowCommand = new RelayCommand(() => { SelectedTabIndex = 3; ShowSweepAnalyze = false; ShowOptAnalyze = false; ShowCurveFitAnalyze = false; ShowUncAnalyze = false; ShowLookupAnalyze = true; });
        ShowThermoWindowCommand = new RelayCommand(() => { SelectedTabIndex = 4; ShowThermoFluid = true; ShowThermoPi = false; });
        ShowPiWindowCommand = new RelayCommand(() => { SelectedTabIndex = 4; ShowThermoFluid = false; ShowThermoPi = true; });
        ToggleFindBarCommand = new RelayCommand(() => { ShowFindBar = !ShowFindBar; if (ShowFindBar) UpdateFindCount(); });
        ReplaceAllCommand = new RelayCommand(ExecuteReplaceAll);
        ZoomInCommand = new RelayCommand(() => Zoom(1));
        ZoomOutCommand = new RelayCommand(() => Zoom(-1));
        ImportLookupCsvCommand = new AsyncRelayCommand(ImportLookupCsvAsync);
        PlotLookupTableCommand = new RelayCommand(PlotSelectedLookupTable);
        CopyArraysCsvCommand = new AsyncRelayCommand(CopyArraysCsvAsync);
        ToggleShortcutsCommand = new RelayCommand(() => ShowShortcutsPanel = !ShowShortcutsPanel);
        ToggleCommentCommand = new RelayCommand(ToggleCommentEquations);
        ToggleFuncInfoCommand = new RelayCommand(() => { ShowFuncInfoBuilder = !ShowFuncInfoBuilder; UpdateFuncInfoPreview(); });
        PasteFuncInfoCommand = new RelayCommand(() => { InsertSnippet(BuilderPreview); ShowFuncInfoBuilder = false; StatusText = $"Inserted: {BuilderPreview}"; });
        CheckEquationsCommand = new RelayCommand(RunCheckEquations);
        ExportPlotPngCommand = new AsyncRelayCommand(() => ExportCurrentPlotAsync(asSvg: false));
        ExportPlotSvgCommand = new AsyncRelayCommand(() => ExportCurrentPlotAsync(asSvg: true));
        ExportSweepCsvCommand = new AsyncRelayCommand(ExportSweepCsvAsync);
        ExportLookupCsvCommand = new AsyncRelayCommand(ExportLookupCsvAsync);
        ExitCommand = new RelayCommand(() => _window?.Close());

        PopulateFunctionRefs();
        PopulateExamples();
        TakePreferences();

        if (!string.IsNullOrEmpty(Program.InitialFilePath) && File.Exists(Program.InitialFilePath))
        {
            LoadModelFromDisk(Program.InitialFilePath);
        }
        else if (Examples.Count > 0 && Program.InitialMacroPath == null)
        {
            SelectedExample = Examples[0];
        }
    }

    public void SetWindow(Window window)
    {
        _window = window;
        StartDiagramTimers();
        StartAutosave();
    }

    private void PopulateExamples()
    {
        // Always include embedded flagship models so portable single-file exe works standalone anywhere
        Examples.Add(new ExampleItem("Steam Rankine Cycle (+ T-s Plot)", "Thermo", null, RankineCode));
        Examples.Add(new ExampleItem("R134a Vapor-Compression (+ P-h Plot)", "Thermo", null, VcrCycleCode));
        Examples.Add(new ExampleItem("CH4 Adiabatic Flame (JANAF Molar)", "Combustion", null, CombustionCode));
        Examples.Add(new ExampleItem("R134a Throttling Valve (EES Ch.1)", "Thermo", null, R134aCode));
        Examples.Add(new ExampleItem("1D Fin PDE (DUPLICATE Arrays)", "PDE / Arrays", null, FinPdeCode));
        Examples.Add(new ExampleItem("Burgers Nonlinear PDE (Cole-Hopf)", "Nonlinear PDE", null, BurgersPdeCode));
        Examples.Add(new ExampleItem("2D Coupled Nonlinear Elliptic PDE", "2D PDE System", null, Coupled2DPdeCode));
        Examples.Add(new ExampleItem("Buckingham Pi: Pipe Flow & Drag", "Dimensional", null, BuckinghamPiCode));
        Examples.Add(new ExampleItem("Auto-Units: Mixed SI / Imperial", "Auto Units", null, AutoUnitsCode));
        Examples.Add(new ExampleItem("Lorenz Chaotic Attractor", "Coupled ODE", null, LorenzCode));
        Examples.Add(new ExampleItem("Psychrometrics HVAC Coil", "AirH2O", null, PsychroCode));
        Examples.Add(new ExampleItem("Heat Exchanger LMTD", "Heat Transfer", null, HxCode));

        // Also scan local examples/ folder if present
        string[] candidateDirs =
        {
            Path.Combine(Directory.GetCurrentDirectory(), "examples"),
            Path.Combine(AppContext.BaseDirectory, "examples")
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.lse").OrderBy(Path.GetFileName))
            {
                string fn = Path.GetFileName(f);
                if (seen.Add(fn))
                    Examples.Add(new ExampleItem(Path.GetFileNameWithoutExtension(f), "Library", f, null));
            }
        }
        ApplyExampleFilter();
    }

    private void ApplyExampleFilter()
    {
        FilteredExamples.Clear();
        string q = (_exampleSearchText ?? "").Trim();
        foreach (var ex in Examples)
        {
            if (string.IsNullOrEmpty(q)
                || ex.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || ex.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredExamples.Add(ex);
            }
        }
    }

    private void LoadExample(ExampleItem ex)
    {
        _loadedEesDocument = null;
        _useCustomUnitConfig = false;
        _activeLookupTables = new LookupTableStore();
        RefreshLookupTableList();
        RefreshParametricTables();
        ClearSolution();
        if (ex.FilePath != null && File.Exists(ex.FilePath))
        {
            _filePath = ex.FilePath;
            EquationsVM.EquationText = File.ReadAllText(ex.FilePath);
            WindowTitle = $"{Path.GetFileName(ex.FilePath)} - LibreSolvE";
        }
        else if (ex.EmbeddedCode != null)
        {
            _filePath = "";
            EquationsVM.EquationText = ex.EmbeddedCode.Trim();
            WindowTitle = $"{ex.Name} - LibreSolvE";
        }
        StatusText = $"Loaded: {ex.Name}";
        MarkSaved();
        RunFile();
    }

    /// <summary>The solution shown belongs to the model that was open before.</summary>
    private void ClearSolution()
    {
        DropSession();
        _lastResult = null;
        VariableInfoRows.Clear();
        ParameterSliders.Clear();
        SolutionVM.UpdateResults(null);
        BlockRows.Clear();
        ResidualRows.Clear();
        UnitIssueRows.Clear();
        IntegralTableVM.UpdateFromIntegralTable(new Dictionary<string, List<double>>());
        RemarksText = PiSummaryText = FormattedEquationsText = "";
        ArraysTableText = "The model is not solved.";
        RebuildPlots(null, null);
    }

    private async Task NewFileAsync()
    {
        if (!await MayDiscardAsync()) return;
        Stop();
        _filePath = "";
        _loadedEesDocument = null;
        _useCustomUnitConfig = false;
        _activeLookupTables = new LookupTableStore();
        RefreshLookupTableList();
        RefreshParametricTables();
        ClearSolution();
        WindowTitle = "Untitled - LibreSolvE";
        EquationsVM.EquationText = _preferences.NewModelText();
        MarkSaved();
        ErrorBanner = "";
        OpenDiagram(false);
        KpiSummary = StatusText = "New model";
    }

    private void ToggleCommentEquations()
    {
        string text = EquationsVM.EquationText ?? "";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string t = lines[i].Trim();
            if (string.IsNullOrEmpty(t) || t.StartsWith("$")) continue;
            if (t.StartsWith("{") && t.EndsWith("}"))
                lines[i] = t.Length >= 2 ? t[1..^1].Trim() : t;
            else
                lines[i] = "{ " + lines[i] + " }";
            break;
        }
        EquationsVM.EquationText = string.Join(Environment.NewLine, lines);
    }

    private void InsertSnippet(string? snippet)
    {
        if (string.IsNullOrEmpty(snippet)) return;
        EquationsVM.EquationText = (EquationsVM.EquationText ?? "").TrimEnd() + Environment.NewLine + snippet + Environment.NewLine;
    }

    private void ToggleTheme()
    {
        SetTheme(!_isDarkTheme);
        _preferences.DarkTheme = _isDarkTheme;
        KeepPreferences();
        RebuildPlots(_lastResult, _lastSweepPlot);
    }

    private SolverType GetSelectedSolverType() => SelectedSolver switch
    {
        "Levenberg-Marquardt" => SolverType.LevenbergMarquardt,
        "Nelder-Mead" => SolverType.NelderMead,
        _ => SolverType.HybridNewton
    };

    private OdeIntegrationMethod GetSelectedOdeMethod() => SelectedOdeMethod switch
    {
        "RK45" => OdeIntegrationMethod.Rk45,
        "RK4" => OdeIntegrationMethod.Rk4,
        "Stiff" => OdeIntegrationMethod.Stiff,
        "Trap-Richardson" => OdeIntegrationMethod.TrapezoidalRichardson,
        _ => OdeIntegrationMethod.Auto
    };

    /// <param name="lenient">Leaves out wrong entries in Variable Info in place of a FormatException.</param>
    private SolverSettings BuildActiveSolverSettings(bool lenient = false)
    {
        var ss = new SolverSettings
        {
            SolverType = GetSelectedSolverType(),
            OdeMethod = GetSelectedOdeMethod(),
            EnableBroydenUpdates = EnableBroyden
        };
        if (double.TryParse(StopResidTol, NumberStyles.Any, CultureInfo.InvariantCulture, out double rtol) && rtol > 0)
            ss.Tolerance = rtol;
        if (double.TryParse(StopChangeTol, NumberStyles.Any, CultureInfo.InvariantCulture, out double ctol) && ctol > 0)
            ss.ChangeTolerance = ctol;
        if (int.TryParse(StopMaxIter, out int mi) && mi >= 10)
            ss.MaxIterations = mi;

        foreach (var row in VariableInfoRows)
        {
            if (string.IsNullOrWhiteSpace(row.Name)) continue;
            var entered = new EesVariableInfo { Name = row.Name };
            TakeEntries(entered, row, row.GuessText == row.InitialGuessText ? entered.Entries("", "").Guess : row.GuessText, lenient);
            if (entered.HasNonDefaultGuess && entered.GuessFrom == null) ss.SetGuessValue(row.Name, entered.GuessValue);
            ss.SetBounds(row.Name, entered.LowerBound, entered.UpperBound);
            ss.SetSources(row.Name, entered.GuessFrom, entered.LowerFrom, entered.UpperFrom);
        }
        return ss;
    }

    private UnitSystemConfig? BuildCustomUnitSystem()
    {
        if (!_useCustomUnitConfig) return null;
        return new UnitSystemConfig
        {
            IsSI = CfgSystem == "SI",
            MassBasis = CfgBasis,
            TemperatureUnit = CfgTemp,
            PressureUnit = CfgPress,
            EnergyUnit = CfgEnergy,
            TrigInDegrees = CfgTrig == "Deg"
        };
    }

    private void ShowUnitSystem(UnitSystemConfig units)
    {
        CfgSystem = units.IsSI ? "SI" : "Eng";
        CfgBasis = units.MassBasis;
        CfgTemp = units.TemperatureUnit;
        CfgPress = units.PressureUnit;
        CfgEnergy = units.EnergyUnit;
        CfgTrig = units.TrigInDegrees ? "Deg" : "Rad";
    }

    private void ShowSolution(LseExecutionResult res, SolverSettings settings)
    {
        _lastResult = res;
        UnitSystemSummary = res.UnitSystem.ToString();
        ShowUnitSystem(res.UnitSystem);

        FormattedEquationsText = res.FormattedEquations.Count > 0
            ? string.Join(Environment.NewLine, res.FormattedEquations.Select((l, i) => $"{i + 1,2}.   {l}"))
            : "(No equations parsed)";

        UnitIssueRows.Clear();
        if (res.UnitReport != null)
        {
            foreach (var iss in res.UnitReport.Issues)
                UnitIssueRows.Add(new UnitIssueRowItem(iss.Line, iss.Message, iss.Equation));
        }

        BlockRows.Clear();
        ResidualRows.Clear();
        if (res.SolveReport != null)
        {
            foreach (var b in res.SolveReport.Blocks)
            {
                var metaParts = new List<string>();
                if (b.DependsOnBlocks != null && b.DependsOnBlocks.Count > 0)
                    metaParts.Add($"<- Blk {string.Join(",", b.DependsOnBlocks.Select(x => "#" + x))}");
                if (b.ConditionLog10 > 0.1)
                    metaParts.Add($"log10κ={b.ConditionLog10:F1}");
                if (b.RetriedWithFallback) metaParts.Add("retried");
                if (b.IsIllConditioned) metaParts.Add("ILL-COND");
                BlockRows.Add(new BlockRowItem(b.BlockIndex, b.Size, b.Method, b.Iterations, b.MaxResidual.ToString("E2"),
                    string.Join(", ", b.Variables.Take(10)), string.Join(" · ", metaParts)));
            }
            foreach (var er in res.SolveReport.Residuals)
            {
                string blkLbl = er.BlockIndex >= 0 ? $"#{er.BlockIndex}" : "Exp";
                ResidualRows.Add(new ResidualRowItem(er.Line, blkLbl, er.Residual.ToString("E2"), er.RelativeResidual.ToString("E1"), er.Equation));
            }
        }
        HasNoBlocks = BlockRows.Count == 0;
        var display = LibreSolvE.Core.Session.DisplayDirectives.Of(res);
        RemarksText = string.Join("\n", res.Succeeded && !display.Hidden.Contains("Warnings") ? res.Remarks : Array.Empty<string>());

        // After a failure the store holds guesses and half-finished values, which are not a solution.
        SyncVariableInfoRows(res.Store, settings, res.Succeeded);
        ShowParametricGrid(); // units may be new
        SolutionVM.UpdateResults(res.Succeeded ? res.Store : null, withArrays: display.ArraysInSolution != false, LibreSolvE.Core.Session.VariableLook.In(res, _loadedEesDocument));
        IntegralTableVM.UpdateFromIntegralTable(res.IntegralTable);
        RebuildPlots(res, null);

        if (res.Succeeded)
        {
            ErrorBanner = res.DiagramConflict ?? "";
            int blk = res.SolveReport?.BlockCount ?? 0;
            double maxR = res.SolveReport?.MaxResidual ?? 0.0;
            string uStr = res.UnitReport?.IsConsistent == false ? $" · {res.UnitReport.Issues.Count} unit warning(s)" : " · Units OK";
            KpiSummary = $"Solved in {res.ElapsedMs:F2} ms · {blk} block(s) · Res {maxR:E2}{uStr}";
            StatusText = KpiSummary;
            var outSb = new StringBuilder();
            var piSb = new StringBuilder();
            outSb.AppendLine($"[SOLVED in {res.ElapsedMs:F2} ms]" + (res.AutoUnitsApplied ? "  [AUTO-UNITS SI]" : ""));
            outSb.AppendLine($"Unit System: {res.UnitSystem}");
            outSb.AppendLine($"Variables: {res.Store?.GetAllVariableNames().Count() ?? 0} | Tarjan Blocks: {blk} | Max Residual: {maxR:E3} | Integral Rows: {res.IntegralTable.Values.FirstOrDefault()?.Count ?? 0}");
            foreach (var pi in res.BuckinghamPiResults)
            {
                string hdr = $"Buckingham Π (n={pi.VariableCount}, r={pi.DimensionalRank} => p={pi.PiGroupCount}) · {pi.FunctionalRelation}";
                outSb.AppendLine($"\n{hdr}");
                piSb.AppendLine(hdr);
                foreach (var g in pi.PiGroups)
                {
                    string tag = g.RecognizedName != null ? $"  [{g.RecognizedName}]" : "";
                    string val = g.NumericalValue.HasValue ? $" = {g.NumericalValue.Value:G8}" : "";
                    string line = $"  {g.Symbol} = {g.UnicodeFormula}{val}{tag}";
                    outSb.AppendLine(line);
                    piSb.AppendLine(line);
                }
            }
            PiSummaryText = piSb.ToString().Trim();
            OutputText = outSb.ToString();
        }
        else
        {
            ErrorBanner = res.FailureMessage ?? "Execution failed.";
            KpiSummary = res.ParseSucceeded ? "Not solved" : "Syntax error";
            StatusText = KpiSummary;
            PiSummaryText = "";
            OutputText = $"[ERROR]\n{res.FailureMessage}";
        }
    }

    private OptimizationAlgorithm GetSelectedOptAlgo() => SelectedOptAlgo switch
    {
        "Quadratic (1D)" => OptimizationAlgorithm.Quadratic,
        "Golden Section (1D)" => OptimizationAlgorithm.GoldenSection,
        "DIRECT (Global)" => OptimizationAlgorithm.Direct,
        "Nelder-Mead" => OptimizationAlgorithm.NelderMead,
        "Variable Metric (BFGS)" => OptimizationAlgorithm.VariableMetricBfgs,
        "Genetic" => OptimizationAlgorithm.Genetic,
        _ => OptimizationAlgorithm.Auto
    };

    private void RunCurveFit()
    {
        try
        {
            var xs = CurveFitEngine.ParseNumberList(FitXInput);
            var ys = CurveFitEngine.ParseNumberList(FitYInput);
            var fit = CurveFitEngine.Fit(xs, ys, SelectedFitModel);
            var sb = new StringBuilder();
            sb.AppendLine($"=== Curve Fit ({fit.Model}) ===");
            sb.AppendLine($"Equation : {fit.Equation}");
            sb.AppendLine($"R^2      : {fit.RSquared:F8}");
            sb.AppendLine($"RMSE     : {fit.Rmse:G6}");
            sb.AppendLine($"Points   : {xs.Length}");
            sb.AppendLine($"Coeffs   : [{string.Join(", ", fit.Coefficients.Select(c => c.ToString("G8", CultureInfo.InvariantCulture)))}]");
            CurveFitOutput = sb.ToString();

            var plt = new Plot();
            var palette = GetPlotPalette();
            var scData = plt.Add.Scatter(xs, ys);
            scData.LegendText = "Data";
            scData.LineWidth = 0f;
            scData.MarkerSize = 7f;
            scData.Color = palette[2];

            var scCurve = plt.Add.Scatter(fit.CurveX, fit.CurveY);
            scCurve.LegendText = $"{fit.Model} (R²={fit.RSquared:F4})";
            scCurve.LineWidth = 2.4f;
            scCurve.MarkerSize = 0f;
            scCurve.Color = palette[0];

            StylePlot(plt, $"Curve Fit: {fit.Equation}", "X", "Y");
            plt.Axes.AutoScale();
            PlotViewModels.Insert(0, new ScottPlotViewModel { Plot = plt, Title = $"Curve Fit ({fit.Model})" });
            OnPropertyChanged(nameof(PlotsTabHeader));
            StatusText = $"Curve fit ({fit.Model}): R² = {fit.RSquared:F6}, RMSE = {fit.Rmse:G4}. Check Plots tab!";
        }
        catch (Exception ex)
        {
            CurveFitOutput = $"Curve Fit Error: {ex.Message}";
        }
    }

    private void EvaluateCalculator()
    {
        try
        {
            string expr = (CalcExpression ?? "").Trim();
            if (string.IsNullOrEmpty(expr)) return;
            var ast = LseEngine.ParseToAst($"__calc_res = {expr}\n");
            var eq = ast.Statements.OfType<LibreSolvE.Core.Ast.EquationNode>().FirstOrDefault();
            if (eq == null) { CalcOutput = "Could not parse expression."; return; }

            var store = _lastResult?.Store?.Clone() ?? new VariableStore();
            var reg = new FunctionRegistry();
            if (_lastResult?.UnitSystem != null)
            {
                reg.UnitSystem.IsSI = _lastResult.UnitSystem.IsSI;
                reg.UnitSystem.TemperatureUnit = _lastResult.UnitSystem.TemperatureUnit;
                reg.UnitSystem.PressureUnit = _lastResult.UnitSystem.PressureUnit;
                reg.UnitSystem.EnergyUnit = _lastResult.UnitSystem.EnergyUnit;
                reg.UnitSystem.MassBasis = _lastResult.UnitSystem.MassBasis;
                reg.UnitSystem.TrigInDegrees = _lastResult.UnitSystem.TrigInDegrees;
            }
            var ev = new ExpressionEvaluatorVisitor(store, reg, null);
            double val = ev.Evaluate(eq.RightHandSide);
            string entry = $"> {expr}\n  = {val.ToString("G12", CultureInfo.InvariantCulture)}";
            CalcOutput = CalcOutput.StartsWith("Evaluate any") ? entry : entry + "\n\n" + CalcOutput;
        }
        catch (Exception ex)
        {
            CalcOutput = $"> {CalcExpression}\n  [Error] {ex.Message}\n\n" + CalcOutput;
        }
    }

    private void SyncVariableInfoRows(VariableStore? store, SolverSettings settings, bool solved)
    {
        if (store == null) return;
        var existing = VariableInfoRows.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var directives = LibreSolvE.Core.Evaluation.VariableDirective.In(_lastResult?.Ast);
        foreach (var name in store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
        {
            string value = solved ? store.GetVariable(name).ToString("G8", CultureInfo.InvariantCulture) : "";
            string unit = store.GetUnit(name);
            if (!existing.TryGetValue(name, out var row))
            {
                var vs = settings.GetVariableSettings(name);
                row = new VariableInfoRowItem
                {
                    Name = name,
                    GuessText = vs.GuessFrom ?? FormatGuess(vs.HasGuessValue ? vs.GuessValue : store.GetGuessValue(name, 1.0)),
                    InitialGuessText = vs.GuessFrom ?? FormatGuess(vs.HasGuessValue ? vs.GuessValue : store.GetGuessValue(name, 1.0)),
                    LowerText = vs.LowerFrom != null ? vs.LowerFrom : vs.HasLowerBound ? vs.LowerBound.ToString("G6", CultureInfo.InvariantCulture) : "-inf",
                    UpperText = vs.UpperFrom != null ? vs.UpperFrom : vs.HasUpperBound ? vs.UpperBound.ToString("G6", CultureInfo.InvariantCulture) : "+inf",
                    Units = unit,
                    ValueFormatted = value
                };
                VariableInfoRows.Add(row);
            }
            else
            {
                row.ValueFormatted = value;
                if (row.UnitsAreTold || string.IsNullOrWhiteSpace(row.Units) && !string.IsNullOrWhiteSpace(unit))
                    row.Units = unit;
            }
            row.Directive = LibreSolvE.Core.Evaluation.VariableDirective.For(name, directives);
        }
        for (int i = VariableInfoRows.Count - 1; i >= 0; i--)
            if (!store.HasVariable(VariableInfoRows[i].Name)) VariableInfoRows.RemoveAt(i);
        ArraysTableText = !solved ? "The model is not solved." : TextGrid.Arrays(store) is { Length: > 0 } arrays ? arrays : "This model has no arrays.";
        SyncParameterSliders(store);
    }

    private void SyncParameterSliders(VariableStore store)
    {
        if (_suppressSliderSolve) return;
        // Discover direct scalar constant assignments `Var = number` in the current Equations text
        var src = EquationsVM.EquationText ?? "";
        var rx = new System.Text.RegularExpressions.Regex(@"(?m)^\s*([A-Za-z][A-Za-z0-9_]*)\s*=\s*([+\-]?\d+(?:\.\d+)?(?:[eE][+\-]?\d+)?)\s*(?:\[[^\]]+\])?\s*(?:""[^""]*""|\{[^}]*\})?\s*;?\s*$");
        var matches = rx.Matches(src);
        var existing = ParameterSliders.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        _suppressSliderSolve = true;
        try
        {
            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                string name = m.Groups[1].Value;
                if (!seen.Add(name)) continue;
                if (!double.TryParse(m.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double val)) continue;
                string unit = store.GetUnit(name);
                double lo = Math.Abs(val) < 1e-9 ? -10.0 : (val > 0 ? val * 0.2 : val * 2.0);
                double hi = Math.Abs(val) < 1e-9 ? 10.0 : (val > 0 ? val * 2.0 : val * 0.2);
                if (lo > hi) (lo, hi) = (hi, lo);

                if (existing.TryGetValue(name, out var item))
                {
                    item.Units = unit;
                    if (Math.Abs(item.Value - val) > 1e-9) item.Value = val;
                }
                else if (ParameterSliders.Count < 16)
                {
                    ParameterSliders.Add(new ParameterSliderItem
                    {
                        Name = name,
                        Units = unit,
                        Min = lo,
                        Max = hi,
                        Value = val,
                        OnChanged = OnParameterSliderChanged
                    });
                }
            }
            for (int i = ParameterSliders.Count - 1; i >= 0; i--)
                if (!seen.Contains(ParameterSliders[i].Name)) ParameterSliders.RemoveAt(i);
        }
        finally
        {
            _suppressSliderSolve = false;
        }
    }

    private void OnParameterSliderChanged(string varName, double newVal)
    {
        if (_suppressSliderSolve) return;
        string src = EquationsVM.EquationText ?? "";
        var rx = new System.Text.RegularExpressions.Regex($@"(?m)^(\s*{System.Text.RegularExpressions.Regex.Escape(varName)}\s*=\s*)([+\-]?\d+(?:\.\d+)?(?:[eE][+\-]?\d+)?)");
        string updated = rx.Replace(src, $"$1{newVal.ToString("G6", CultureInfo.InvariantCulture)}", 1);
        if (updated != src)
        {
            _suppressSliderSolve = true;
            try
            {
                EquationsVM.EquationText = updated;
                RunFile();
            }
            finally
            {
                _suppressSliderSolve = false;
            }
        }
    }

    private void UpdateFindCount()
    {
        string q = _findText ?? "";
        if (string.IsNullOrEmpty(q)) { FindCountText = ""; return; }
        string src = EquationsVM.EquationText ?? "";
        int count = 0, idx = 0;
        while ((idx = src.IndexOf(q, idx, StringComparison.OrdinalIgnoreCase)) >= 0) { count++; idx += q.Length; }
        FindCountText = count == 0 ? "0 matches" : $"{count} match(es)";
    }

    private void ExecuteReplaceAll()
    {
        string q = _findText ?? "";
        if (string.IsNullOrEmpty(q)) return;
        string src = EquationsVM.EquationText ?? "";
        string updated = System.Text.RegularExpressions.Regex.Replace(
            src, System.Text.RegularExpressions.Regex.Escape(q), _replaceText ?? "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (updated != src)
        {
            EquationsVM.EquationText = updated;
            UpdateFindCount();
            StatusText = $"Replaced all occurrences of '{q}'.";
        }
    }

    private void RefreshLookupTableList()
    {
        LookupTableNames.Clear();
        foreach (var t in _activeLookupTables.GetAllTables())
            LookupTableNames.Add(t.Name);
        SelectedLookupTableName = LookupTableNames.FirstOrDefault();
        RefreshLookupTableText();
    }

    private void RefreshLookupTableText()
    {
        if (string.IsNullOrEmpty(_selectedLookupTableName) || !_activeLookupTables.TryGetTable(_selectedLookupTableName, out var tbl))
        {
            LookupTableText = "No Lookup Tables loaded yet. Open a binary .EES file containing embedded Lookup Tables (e.g., Copper.ees, drag.ees) or click 'Import CSV/LKT'.";
            ShowLookupGrid();
            return;
        }
        LookupTableText = $"{tbl.Name}: {tbl.Rows.Count} rows, {tbl.Columns.Count} columns";
        ShowLookupGrid();
    }

    private async Task ImportLookupCsvAsync()
    {
        if (_window == null) return;
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Lookup Table (CSV / TSV / EES LKT)",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Lookup Table (*.csv, *.lkt, *.txt)") { Patterns = new[] { "*.csv", "*.lkt", "*.txt", "*.tsv" } }
            }
        });
        if (files.Count == 0) return;
        string? path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        LookupTable tbl;
        try { tbl = LookupTableStore.LoadFile(path); }
        catch (Exception ex) when (ex is IOException or FormatException or InvalidDataException or UnauthorizedAccessException) { ErrorBanner = $"{Path.GetFileName(path)}: {ex.Message}"; return; }
        _activeLookupTables.AddTable(tbl);
        _tablesChanged = true;
        RefreshLookupTableList();
        SelectedLookupTableName = tbl.Name;
        StatusText = $"Imported Lookup Table '{tbl.Name}' ({tbl.Rows.Count} rows x {tbl.Columns.Count} cols).";
    }

    private void PlotSelectedLookupTable()
    {
        if (string.IsNullOrEmpty(_selectedLookupTableName) || !_activeLookupTables.TryGetTable(_selectedLookupTableName, out var tbl)) return;
        if (tbl.Columns.Count < 2 || tbl.Rows.Count == 0) return;
        double[] xs = tbl.Rows.Select(r => r[0]).ToArray();
        double[] ys = tbl.Rows.Select(r => r[1]).ToArray();
        var plt = new Plot();
        var sp = plt.Add.Scatter(xs, ys);
        sp.Color = ScottPlot.Color.FromHex("#2563EB");
        sp.LineWidth = 2.0f;
        sp.MarkerSize = 5.5f;
        plt.Title($"Lookup Table: {tbl.Name}");
        plt.XLabel(tbl.Columns[0]);
        plt.YLabel(tbl.Columns[1]);
        PlotViewModels.Insert(0, new ScottPlotViewModel { Title = tbl.Name, Plot = plt });
        OnPropertyChanged(nameof(PlotsTabHeader));
        SelectedTabIndex = 1;
    }

    private void UpdateGuessesFromSolution()
    {
        if (_lastResult?.Store == null) return;
        int updated = 0;
        foreach (var row in VariableInfoRows)
        {
            // A guess that is the name of a variable stays: it follows that variable.
            if (_lastResult.Store.TryGetVariable(row.Name, out double v) && double.IsFinite(v) && (row.GuessText.Length == 0 || !char.IsLetter(row.GuessText[0])))
            {
                row.GuessText = v.ToString("G8", CultureInfo.InvariantCulture);
                updated++;
            }
        }
        StatusText = $"Updated {updated} variable guess value(s) from current solution.";
    }

    private void ResetAllGuesses()
    {
        foreach (var row in VariableInfoRows) row.GuessText = "1";
        StatusText = "Reset all variable guesses to 1.0.";
    }

    private void ResetAllLimits()
    {
        foreach (var row in VariableInfoRows) { row.LowerText = "-inf"; row.UpperText = "+inf"; }
        StatusText = "Reset all variable lower/upper bounds to (-inf, +inf).";
    }

    private void ApplyUnitConfigAndSolve()
    {
        _useCustomUnitConfig = true;
        // A $UnitSystem line would win from the choice made here, and a text file has no other place to keep it.
        var units = BuildCustomUnitSystem()!;
        if (UnitSystemConfig.IsChosenIn(EquationsVM.EquationText) || _loadedEesDocument == null && units.ToString() != (_lastResult?.UnitSystem ?? new UnitSystemConfig()).ToString())
            EquationsVM.EquationText = units.WriteInto(EquationsVM.EquationText);
        RunFile();
    }

    private void PopulateFunctionRefs()
    {
        var reg = new FunctionRegistry();
        foreach (var f in reg.GetAllFunctions().OrderBy(x => x.Category).ThenBy(x => x.Name))
            _allFunctionRefs.Add(new FunctionRefItem(f.Name, f.Category, f.Signature));
        foreach (var p in ThermophysicalProperties.PropertyFunctionNames.OrderBy(x => x))
            _allFunctionRefs.Add(new FunctionRefItem(p, "Thermo Property", $"{p}(Water, T=100, P=101.325)"));
        foreach (var sl in new[] { "rho_", "cp_", "k_", "mu_", "alpha_", "beta_", "Pr_", "v_", "h_", "s_" })
            _allFunctionRefs.Add(new FunctionRefItem(sl, "Solid/Liquid Prop", $"{sl}('Copper', 25 [C])"));
        foreach (var c in VariableStore.GetAllBuiltInConstants())
            _allFunctionRefs.Add(new FunctionRefItem(c.Name, $"Constant ({c.SiUnit})", $"{c.Name}  {{ {c.SiValue:G6} {c.SiUnit} | {c.EngValue:G6} {c.EngUnit} - {c.Description} }}"));
        foreach (var cat in ThermophysicalProperties.FluidCatalog)
            foreach (var fl in cat.Value)
                _allFunctionRefs.Add(new FunctionRefItem(fl.Split(' ')[0], $"Database: {cat.Key}", fl.Split(' ')[0]));
        ApplyFunctionFilter();
    }

    private void ApplyFunctionFilter()
    {
        FilteredFunctionRefs.Clear();
        string q = (_funcSearchText ?? "").Trim();
        string cat = _selectedRefCategory ?? "All";
        foreach (var item in _allFunctionRefs)
        {
            bool catOk = cat == "All" || item.Category.Contains(cat, StringComparison.OrdinalIgnoreCase);
            bool qOk = string.IsNullOrEmpty(q)
                || item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Signature.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (catOk && qOk)
            {
                FilteredFunctionRefs.Add(item);
                if (FilteredFunctionRefs.Count >= 150) break;
            }
        }
        // Also search all 2,041 embedded NASA Glenn CEA thermochemical species dynamically
        if (!string.IsNullOrEmpty(q) && (cat == "All" || cat.Contains("Database", StringComparison.OrdinalIgnoreCase) || cat.Contains("NASA", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var spName in NasaCeaDatabase.SearchSpecies(q, 30))
            {
                if (FilteredFunctionRefs.Count >= 180) break;
                FilteredFunctionRefs.Add(new FunctionRefItem(spName, "NASA CEA (2,041 species)", $"CALL NASA('{spName}', 1000 : cp, h, s)"));
            }
        }
    }

    private void LoadModelFromDisk(string path) => LoadDocument(EesBinaryCodec.ReadFile(path), path);

    public IReadOnlyList<string> RecentFiles => Core.Session.RecentFiles.All();

    public async void OpenRecent(string path)
    {
        if (!await MayDiscardAsync()) return;
        try { DropSession(); LoadModelFromDisk(path); await OfferAutosavedAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { StatusText = $"{Path.GetFileName(path)}: {ex.Message}"; }
    }

    /// <summary>The constants of EES and LibreSolvE, with their values in the units of the model.</summary>
    public string ConstantsText()
    {
        bool si = (_lastResult?.UnitSystem ?? BuildCustomUnitSystem())?.IsSI ?? true;
        return VariableStore.ListConstants(si);
    }

    private void LoadDocument(EesDocument doc, string path, bool solve = true)
    {
        if (File.Exists(path)) Core.Session.RecentFiles.Add(path);
        _filePath = path;
        _loadedEesDocument = doc.IsBinarySource ? doc : null;
        _activeLookupTables = new LookupTableStore();
        foreach (var tbl in doc.EmbeddedLookupTables.GetAllTables())
            _activeLookupTables.AddTable(tbl);
        RefreshLookupTableList();
        RefreshParametricTables();
        ClearSolution();
        if (doc.IsBinarySource)
        {
            _useCustomUnitConfig = true;
            ShowUnitSystem(doc.UnitSystem);
            StopResidTol = doc.ResidualTolerance.ToString("G4", CultureInfo.InvariantCulture);
            StopChangeTol = doc.ChangeTolerance.ToString("G4", CultureInfo.InvariantCulture);
            StopMaxIter = doc.MaxIterations.ToString(CultureInfo.InvariantCulture);
            foreach (var v in doc.Variables)
            {
                VariableInfoRows.Add(ToRow(v));
            }
            // Guesses, limits and units stay in the Variable Info window, as in EES.
            EquationsVM.EquationText = doc.EquationsText;
            WindowTitle = $"{Path.GetFileName(path)} ({doc.VersionTag}) - LibreSolvE";
            StatusText = $"Opened native binary EES ({doc.VersionTag}, {doc.Variables.Count} vars): {Path.GetFileName(path)}";
        }
        else
        {
            _useCustomUnitConfig = false;
            EquationsVM.EquationText = doc.EquationsText;
            WindowTitle = $"{Path.GetFileName(path)} - LibreSolvE";
            StatusText = $"Opened: {Path.GetFileName(path)}";
        }
        MarkSaved();
        OpenDiagram(solve);
        if (solve) RunFile();
    }

    private void StylePlot(Plot plt, string title, string xLbl, string yLbl)
    {
        plt.Title(title);
        plt.XLabel(xLbl);
        plt.YLabel(PlotLogY ? $"log10({yLbl})" : yLbl);
        plt.ShowLegend(Alignment.UpperRight);
        plt.Grid.IsVisible = PlotShowGrid;
        if (_isDarkTheme)
        {
            plt.FigureBackground.Color = ScottPlot.Color.FromHex("#0F172A");
            plt.DataBackground.Color = ScottPlot.Color.FromHex("#1E293B");
            plt.Axes.Color(ScottPlot.Color.FromHex("#CBD5E1"));
            plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#334155");
            plt.Legend.BackgroundColor = ScottPlot.Color.FromHex("#1E293B");
            plt.Legend.FontColor = ScottPlot.Color.FromHex("#F8FAFC");
            plt.Legend.OutlineColor = ScottPlot.Color.FromHex("#475569");
        }
        else
        {
            plt.FigureBackground.Color = ScottPlot.Color.FromHex("#FFFFFF");
            plt.DataBackground.Color = ScottPlot.Color.FromHex("#FAFBFD");
            plt.Axes.Color(ScottPlot.Color.FromHex("#1E293B"));
            plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#E2E8F0");
            plt.Legend.BackgroundColor = ScottPlot.Color.FromHex("#FFFFFF");
            plt.Legend.FontColor = ScottPlot.Color.FromHex("#0F172A");
            plt.Legend.OutlineColor = ScottPlot.Color.FromHex("#CBD5E1");
        }
    }

    private ScottPlot.Color[] GetPlotPalette() => _isDarkTheme
        ? new[]
        {
            ScottPlot.Color.FromHex("#38BDF8"),
            ScottPlot.Color.FromHex("#34D399"),
            ScottPlot.Color.FromHex("#F59E0B"),
            ScottPlot.Color.FromHex("#F472B6"),
            ScottPlot.Color.FromHex("#A78BFA")
        }
        : new[]
        {
            ScottPlot.Color.FromHex("#123A63"),
            ScottPlot.Color.FromHex("#0C7A6B"),
            ScottPlot.Color.FromHex("#B86E18"),
            ScottPlot.Color.FromHex("#2F5D8A"),
            ScottPlot.Color.FromHex("#6D28D9")
        };

    private void RebuildPlots(LseExecutionResult? res, (ParametricTableResult Sweep, string YCol)? sweepPlot)
    {
        PlotViewModels.Clear();
        var palette = GetPlotPalette();

        // The plot windows that were saved in the .EES file, brought up to date, and those that a macro made.
        var stored = _session != null ? _session.Plots.Select(p => (p.Name, p.Data)) : (_loadedEesDocument?.CurrentPlots(res, sweepPlot?.Sweep) ?? new()).Select(p => (Name: "", Data: p));
        int window = 0;
        foreach (var (name, drawing) in stored)
        {
            string title = LibreSolvE.Core.Plotting.PlotMarkup.Plain(drawing.Settings.Title), shown = name.Length > 0 ? name : title.Length > 0 ? title : $"Plot {window + 1}";
            PlotViewModels.Add(new ScottPlotViewModel { Drawing = drawing, Title = title.Length > 0 ? title : shown, Name = shown, Window = window++ });
        }

        if (sweepPlot.HasValue && sweepPlot.Value.Sweep.Rows.Count >= 2)
        {
            var sw = sweepPlot.Value.Sweep;
            string xCol = sw.Columns[0];
            string yCol = sw.Columns.Contains(sweepPlot.Value.YCol, StringComparer.OrdinalIgnoreCase)
                ? sw.Columns.First(c => string.Equals(c, sweepPlot.Value.YCol, StringComparison.OrdinalIgnoreCase))
                : sw.Columns.FirstOrDefault(c => !string.Equals(c, xCol, StringComparison.OrdinalIgnoreCase)) ?? xCol;

            var xs = sw.Rows.Select(r => r.GetValueOrDefault(xCol, double.NaN)).ToArray();
            var ys = ApplyLogYIfEnabled(sw.Rows.Select(r => r.GetValueOrDefault(yCol, double.NaN)).ToArray());
            var plt = new Plot();
            var sc = plt.Add.Scatter(xs, ys);
            sc.LegendText = yCol;
            sc.Color = palette[0];
            sc.LineWidth = 2.5f;
            sc.MarkerSize = 6f;
            StylePlot(plt, $"{yCol} vs {xCol}", xCol, yCol);
            plt.Axes.AutoScale();
            PlotViewModels.Add(new ScottPlotViewModel { Plot = plt, Title = $"{yCol} vs {xCol}" });
        }

        if (res != null && res.PdeInfo != null && res.Store != null)
        {
            if (res.PdeInfo.Dimensions == 1)
            {
                int nx = res.PdeInfo.GridCounts[0];
                string ax = res.PdeInfo.Axes[0];
                var xs = Enumerable.Range(1, nx).Select(i => res.Store.GetVariable($"{ax}[{i}]")).ToArray();
                var plt = new Plot();
                int idx = 0;
                foreach (var field in res.PdeInfo.Fields)
                {
                    var ys = Enumerable.Range(1, nx).Select(i => res.Store.GetVariable($"{field}[{i}]")).ToArray();
                    var sc = plt.Add.Scatter(xs, ys);
                    sc.LegendText = field;
                    sc.Color = palette[idx++ % palette.Length];
                    sc.LineWidth = 2.4f;
                    sc.MarkerSize = 4f;
                }
                StylePlot(plt, $"1D PDE Spatial Solution ({string.Join(", ", res.PdeInfo.Fields)})", ax, "Field Value");
                plt.Axes.AutoScale();
                PlotViewModels.Add(new ScottPlotViewModel { Plot = plt, Title = "1D PDE Spatial Profile" });
            }
            else
                foreach (var field in LibreSolvE.Core.Pde.PdePlots.Of(res))
                    PlotViewModels.Add(new ScottPlotViewModel { Drawing = field, Title = field.Settings.Title });
        }

        if (res != null && res.Plots.Count > 0)
        {
            foreach (var pd in res.Plots)
            {
                if (pd.IsThreeDimensional || pd.Grid != null || pd.Settings.IsPolar)
                {
                    PlotViewModels.Add(new ScottPlotViewModel { Drawing = pd, Title = pd.Settings.Title });
                    continue;
                }
                var plt = new Plot();
                int idx = 0;
                foreach (var s in pd.Series)
                {
                    var pts = s.XValues.Zip(s.YValues, (x, y) => (x, y))
                        .Where(p => double.IsFinite(p.x) && double.IsFinite(p.y)).ToList();
                    if (pts.Count == 0) continue;
                    var ys = ApplyLogYIfEnabled(pts.Select(p => p.y).ToArray());
                    var sc = plt.Add.Scatter(pts.Select(p => p.x).ToArray(), ys);
                    sc.LegendText = s.Name;
                    sc.Color = palette[idx++ % palette.Length];
                    sc.LineWidth = 2.2f;
                    sc.MarkerSize = 0f;
                }
                StylePlot(plt, pd.Settings.Title, pd.Settings.XLabel, pd.Settings.YLabel);
                plt.Axes.AutoScale();
                PlotViewModels.Add(new ScottPlotViewModel { Plot = plt, Title = pd.Settings.Title });
            }
        }
        else if (res != null && res.IntegralTable.Count >= 2)
        {
            var keys = res.IntegralTable.Keys.ToList();
            var xs = res.IntegralTable[keys[0]].ToArray();
            var plt = new Plot();
            int idx = 0;
            foreach (var col in keys.Skip(1).Take(4))
            {
                var sc = plt.Add.Scatter(xs, res.IntegralTable[col].ToArray());
                sc.LegendText = col;
                sc.Color = palette[idx++ % palette.Length];
                sc.LineWidth = 2.2f;
                sc.MarkerSize = 0f;
            }
            StylePlot(plt, $"ODE Trajectory vs {keys[0]}", keys[0], string.Join(", ", keys.Skip(1).Take(4)));
            plt.Axes.AutoScale();
            PlotViewModels.Add(new ScottPlotViewModel { Plot = plt, Title = "ODE Trajectory" });
        }
        OnPropertyChanged(nameof(PlotsTabHeader));
        DrawDiagram();
    }

    private async Task OpenFileAsync()
    {
        if (_window == null || !await MayDiscardAsync()) return;
        var res = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open EES / LibreSolvE / EngineeringSuite File",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Equation Models (*.ees, *.eez, *.lse, *.ris)") { Patterns = new[] { "*.lse", "*.ees", "*.EES", "*.eez", "*.EEZ", "*.ris" } },
                FilePickerFileTypes.All
            }
        });
        if (res?.Count > 0)
        {
            string? localPath = res[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
            {
                LoadModelFromDisk(localPath);
                await OfferAutosavedAsync();
            }
            else
            {
                await using var stream = await res[0].OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                LoadDocument(EesBinaryCodec.ReadBytes(ms.ToArray(), res[0].Name), res[0].Name);
            }
        }
    }

    private async Task ImportRisAsync() => await OpenFileAsync();

    private static string FormatGuess(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

    private static VariableInfoRowItem ToRow(EesVariableInfo v) => new()
    {
        Name = v.Name,
        GuessText = v.Entries("-inf", "+inf").Guess,
        InitialGuessText = v.Entries("-inf", "+inf").Guess,
        LowerText = v.Entries("-inf", "+inf").Lower,
        UpperText = v.Entries("-inf", "+inf").Upper,
        Units = v.Units,
        ValueFormatted = v.SolvedValue.HasValue ? v.SolvedValue.Value.ToString("G8", CultureInfo.InvariantCulture) : ""
    };

    /// <summary>
    /// The document to save. An opened .EES keeps its variable order (tables refer to variables by index) and full
    /// precision: the grid shows rounded text, so a field is written back only when the user changed that text.
    /// </summary>
    /// <param name="lenient">For a copy that is made without the user: a wrong entry in Variable Info is left out in place of a FormatException.</param>
    private EesDocument BuildCurrentEesDocument(bool lenient = false)
    {
        var doc = EditedDocument(lenient);
        doc.UnitSystem = _lastResult?.UnitSystem ?? BuildCustomUnitSystem() ?? doc.UnitSystem;
        if (_session != null) _session.StoreIn(doc);
        else doc.SetLookupTables(_activeLookupTables);
        if (_lastResult is { Succeeded: true, Store: not null }) doc.SetSolution(_lastResult.Store, _lastResult.IntegralTable);
        return doc;
    }

    /// <summary>The document with the edited equations and Variable Info, but without a new solution.</summary>
    private EesDocument EditedDocument(bool lenient = false)
    {
        var doc = _loadedEesDocument?.CloneForEditing() ?? new EesDocument();
        doc.EquationsText = EquationsVM.EquationText ?? "";
        static bool Num(string t, out double v) => double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
        if (Num(StopResidTol, out double rt) && StopResidTol != doc.ResidualTolerance.ToString("G4", CultureInfo.InvariantCulture)) doc.ResidualTolerance = rt;
        if (Num(StopChangeTol, out double ct) && StopChangeTol != doc.ChangeTolerance.ToString("G4", CultureInfo.InvariantCulture)) doc.ChangeTolerance = ct;
        if (int.TryParse(StopMaxIter, out int mi)) doc.MaxIterations = mi;

        var byName = doc.Variables.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var row in VariableInfoRows)
        {
            if (!byName.TryGetValue(row.Name, out var v))
                doc.Variables.Add(v = new EesVariableInfo { Name = row.Name });
            TakeEntries(v, row, row.GuessText, lenient);
            v.Units = row.Units;
        }
        return doc;
    }

    /// <summary>Gives a variable what the user typed for it. A lenient one takes each entry by itself and leaves out the wrong ones.</summary>
    /// <exception cref="FormatException">An entry is wrong; the message names the variable.</exception>
    private static void TakeEntries(EesVariableInfo to, VariableInfoRowItem row, string guess, bool lenient)
    {
        try { to.SetEntries(guess, row.LowerText, row.UpperText); }
        catch (FormatException wrong)
        {
            if (!lenient) throw new FormatException($"Variable Info of {row.Name}: {wrong.Message}", wrong);
            void Try(string g, string l, string u) { try { to.SetEntries(g, l, u); } catch (FormatException) { } }
            Try(to.Entries("", "").Guess, row.LowerText, to.Entries("", "").Upper);
            Try(to.Entries("", "").Guess, to.Entries("", "").Lower, row.UpperText);
            Try(guess, to.Entries("", "").Lower, to.Entries("", "").Upper);
        }
    }

    /// <summary>Writes the model as .EES. False, with the reason on the screen, when an entry is wrong or the file cannot be written.</summary>
    private bool WriteEes(string path, out string note)
    {
        note = "";
        try
        {
            var document = BuildCurrentEesDocument();
            EesBinaryCodec.WriteFile(document, path);
            note = NoteOf(document);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            ErrorBanner = StatusText = $"Not saved. {ex.Message}";
            return false;
        }
    }

    private static bool IsEesPath(string path) =>
        path.EndsWith(".ees", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".eez", StringComparison.OrdinalIgnoreCase);

    private static string NoteOf(EesDocument saved) => saved.SavingNote == null ? "" : ". " + saved.SavingNote;

    private async Task SaveFileAsync()
    {
        // An EngineeringSuite .ris was converted on opening, so it cannot be written back.
        if (string.IsNullOrEmpty(_filePath) || _filePath.EndsWith(".ris", StringComparison.OrdinalIgnoreCase)) { await SaveFileAsAsync(); return; }
        if (IsEesPath(_filePath))
        {
            if (!WriteEes(_filePath, out string note)) return;
            StatusText = $"Saved native binary EES: {Path.GetFileName(_filePath)}{note}";
        }
        else
        {
            if (!await MaySaveTextAsync()) return;
            await File.WriteAllTextAsync(_filePath, EquationsVM.EquationText);
            StatusText = $"Saved: {Path.GetFileName(_filePath)}{(HasDiagram || HasParametricTables || _activeLookupTables.HasTables ? $"; its {(HasDiagram ? "Diagram window" : "tables")} can only be saved in an .ees file" : "")}";
        }
        MarkSaved();
    }

    /// <summary>A text file holds only equations. False when the user saves changed tables or a changed Diagram as .ees instead, or not at all.</summary>
    private async Task<bool> MaySaveTextAsync()
    {
        bool diagram = _loadedEesDocument != null && (Diagram?.Version ?? 0) != _savedDiagram;
        if (_window == null || !_tablesChanged && !diagram) return true;
        int choice = await AskAsync("Save", $"A text file holds only the equations, not the {(diagram ? _tablesChanged ? "tables and the Diagram window" : "Diagram window" : "tables")}.\nAn .ees file holds everything.", "Save as .ees...", "Equations only", "Cancel");
        if (choice == 0) await SaveFileAsAsync(asEes: true);
        return choice == 1;
    }

    private async Task SaveFileAsAsync(bool asEes = false)
    {
        if (_window == null) return;
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save LibreSolvE (.lse) or Native EES (.ees) Model",
            SuggestedFileName = asEes && !string.IsNullOrEmpty(_filePath) ? Path.GetFileNameWithoutExtension(_filePath) + ".ees" : string.IsNullOrEmpty(_filePath) ? HasDiagram || HasParametricTables || _activeLookupTables.HasTables ? "model.ees" : "model.lse" : _filePath.EndsWith(".ris", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(_filePath) + ".lse" : Path.GetFileName(_filePath),
            DefaultExtension = asEes ? ".ees" : ".lse",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("LibreSolvE Model (*.lse)") { Patterns = new[] { "*.lse" } },
                new FilePickerFileType("EES Binary (*.ees, *.eez)") { Patterns = new[] { "*.ees", "*.eez" } }
            }
        });
        if (file != null)
        {
            string? local = file.TryGetLocalPath();
            if (!IsEesPath(local ?? file.Name) && !await MaySaveTextAsync()) return;
            string note = "";
            bool asBinary = local != null && IsEesPath(local);
            if (asBinary && !WriteEes(local!, out note)) return;
            _filePath = local ?? file.Name;
            if (local != null) Core.Session.RecentFiles.Add(local);
            if (!asBinary)
            {
                await using var s = await file.OpenWriteAsync();
                using var w = new StreamWriter(s);
                await w.WriteAsync(EquationsVM.EquationText);
            }
            StatusText = $"Saved as: {Path.GetFileName(_filePath)}{note}";
            WindowTitle = $"{Path.GetFileName(_filePath)} - LibreSolvE";
            MarkSaved();
        }
    }

    private async Task CopySolutionCsvAsync()
    {
        if (_window?.Clipboard != null)
        {
            await _window.Clipboard.SetTextAsync(SolutionVM.ExportCsv());
            StatusText = "Copied Solution CSV to clipboard.";
        }
    }

    private async Task CopyArraysCsvAsync()
    {
        if (_window?.Clipboard != null && !string.IsNullOrWhiteSpace(ArraysTableText))
        {
            await _window.Clipboard.SetTextAsync(ArraysTableText);
            StatusText = "Copied Arrays Table to clipboard.";
        }
    }

    private void UpdateFuncInfoPreview()
    {
        if (BuilderProperty == "HX")
        {
            BuilderPreview = "epsilon = HX('crossflow_both_unmixed', NTU, C_dot_1, C_dot_2, 'epsilon')";
            return;
        }
        string lhs = BuilderProperty switch
        {
            "Enthalpy" => "h_1",
            "Entropy" => "s_1",
            "Temperature" => "T_1",
            "Pressure" => "P_1",
            "Volume" => "v_1",
            "Density" => "rho_1",
            "Quality" => "x_1",
            "Cp" => "cp_1",
            "Cv" => "cv_1",
            "Viscosity" => "mu_1",
            "Conductivity" => "k_1",
            "Prandtl" => "Pr_1",
            "SoundSpeed" => "c_1",
            "Exergy" => "psi_1",
            "Phase$" => "Phase1$",
            _ => "prop_1"
        };
        string args = BuilderInputPair switch
        {
            "P, x" => "P=P_1, x=x_1",
            "T, x" => "T=T_1, x=x_1",
            "P, h" => "P=P_1, h=h_1",
            "P, s" => "P=P_1, s=s_1",
            "T, s" => "T=T_1, s=s_1",
            "h, s" => "h=h_1, s=s_1",
            "T (Ideal Gas)" => "T=T_1",
            _ => "T=T_1, P=P_1"
        };
        if (BuilderProperty == "Exergy") args += ", T_0=T_0, P_0=P_0";
        BuilderPreview = $"{lhs} = {BuilderProperty}({BuilderFluid}, {args})";
    }

    private void RunCheckEquations()
    {
        string source = EquationsVM.EquationText ?? "";
        if (string.IsNullOrWhiteSpace(source))
        {
            StatusText = "Check Equations: empty model.";
            return;
        }
        try
        {
            var pp = LibreSolvE.Core.IO.EesPreprocessor.Process(source, new LibreSolvE.Core.IO.EesPreprocessContext
            {
                BaseDirectory = string.IsNullOrEmpty(_filePath) ? Directory.GetCurrentDirectory() : Path.GetDirectoryName(_filePath)
            });
            var ast = LseEngine.ParseToAst(pp.ExpandedSource);
            int eqCount = ast.Statements.Count(s => s is LibreSolvE.Core.Ast.EquationNode);
            int dupCount = ast.Statements.Count(s => s is LibreSolvE.Core.Ast.DuplicateNode);
            int callCount = ast.Statements.Count(s => s is LibreSolvE.Core.Ast.CallStatementNode);
            int fnCount = ast.Functions.Count + ast.Procedures.Count + ast.Subprograms.Count;
            ErrorBanner = "";
            KpiSummary = $"Check OK · {eqCount} eqns, {dupCount} DUPLICATE, {callCount} CALL, {fnCount} sub/fn · 0 syntax errors";
            StatusText = KpiSummary;
        }
        catch (Exception ex)
        {
            ErrorBanner = $"Check Equations Syntax Error: {ex.Message}";
            KpiSummary = "Check Failed (Syntax Error)";
            StatusText = KpiSummary;
        }
    }

    private double[] ApplyLogYIfEnabled(double[] ys)
    {
        if (!PlotLogY) return ys;
        return ys.Select(v => v > 0 && double.IsFinite(v) ? Math.Log10(v) : double.NaN).ToArray();
    }

    private async Task ExportCurrentPlotAsync(bool asSvg)
    {
        if (_window == null || PlotViewModels.Count == 0)
        {
            StatusText = "No plot available to export.";
            return;
        }
        string ext = asSvg ? ".svg" : ".png";
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = asSvg ? "Export Plot as SVG" : "Export Plot as PNG",
            SuggestedFileName = $"LibreSolvE_Plot{ext}",
            DefaultExtension = ext
        });
        if (file == null) return;
        string? path = file.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        var plt = PlotViewModels[0].Plot;
        if (PlotViewModels[0].Drawing is { } drawing)
        {
            if (asSvg) new LibreSolvE.Core.Plotting.SvgPlotRenderer().SaveToFile(drawing, path);
            else Views.PlotSceneView.SavePng(drawing, path);
        }
        else if (asSvg) plt.SaveSvg(path, 960, 540);
        else plt.SavePng(path, 1280, 720);
        StatusText = $"Exported plot: {Path.GetFileName(path)}";
    }

    private async Task ExportSweepCsvAsync()
    {
        if (_window == null || !_lastSweepPlot.HasValue)
        {
            StatusText = "Run a Parametric Sweep first to export CSV.";
            return;
        }
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Parametric Table CSV",
            SuggestedFileName = "ParametricTable.csv",
            DefaultExtension = ".csv"
        });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        using var w = new StreamWriter(stream);
        await w.WriteAsync(_lastSweepPlot.Value.Sweep.ToCsv());
        StatusText = $"Exported Parametric CSV: {file.Name}";
    }

    private async Task ExportLookupCsvAsync()
    {
        if (_window == null || string.IsNullOrEmpty(SelectedLookupTableName)) return;
        if (!_activeLookupTables.TryGetTable(SelectedLookupTableName, out var tbl) || tbl == null) return;
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Lookup Table",
            SuggestedFileName = SelectedLookupTableName.Replace(' ', '_'),
            DefaultExtension = ".csv",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("Comma-separated values (*.csv)") { Patterns = new[] { "*.csv" } },
                new FilePickerFileType("EES lookup file (*.lkt)") { Patterns = new[] { "*.lkt" } }
            }
        });
        if (file == null) return;
        try
        {
            var table = DataTable.Of(tbl);
            var withoutUnits = new List<string>();
            byte[] content = Path.GetExtension(file.Name).Equals(".lkt", StringComparison.OrdinalIgnoreCase)
                ? EesLibraryFiles.WriteLookup(table, out withoutUnits)
                : Encoding.UTF8.GetBytes(table.ToText(',', header: true));
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await stream.WriteAsync(content);
            StatusText = $"Saved {file.Name}" + (withoutUnits.Count > 0 ? $", without the units of {string.Join(", ", withoutUnits)}, for which it has no room" : "");
        }
        catch (InvalidOperationException reason) { StatusText = reason.Message; }
    }

    private async Task ExportLatexReportAsync()
    {
        if (_lastResult == null)
        {
            StatusText = "Solve a model first before exporting LaTeX.";
            return;
        }
        string title = string.IsNullOrEmpty(_filePath) ? (SelectedExample?.Name ?? "Model") : Path.GetFileName(_filePath);
        string latex = EngineeringReportGenerator.GenerateLatexSummary(title, _lastResult);

        if (_window != null)
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export LaTeX Engineering Summary (.tex)",
                SuggestedFileName = "LibreSolvE_Summary.tex",
                DefaultExtension = ".tex"
            });
            if (file != null)
            {
                await using var s = await file.OpenWriteAsync();
                using var w = new StreamWriter(s);
                await w.WriteAsync(latex);
                StatusText = $"Exported LaTeX report: {file.Name}";
                return;
            }
            if (_window.Clipboard != null)
            {
                await _window.Clipboard.SetTextAsync(latex);
                StatusText = "Copied LaTeX summary to clipboard.";
            }
        }
    }

    private void UpdateUnitConversionPreview()
    {
        string f = (ConvFromUnit ?? "").Trim();
        string t = (ConvToUnit ?? "").Trim();
        if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(t))
        {
            ConvResultText = "Enter both From and To units.";
            return;
        }
        double val = double.TryParse(ConvInputValue, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 1.0;
        bool isTemp = f.ToUpperInvariant() is "C" or "F" or "K" or "R" && t.ToUpperInvariant() is "C" or "F" or "K" or "R";
        try
        {
            if (isTemp)
            {
                double res = LibreSolvE.Core.Units.DimensionalUnits.ConvertTemperature(f, t, val);
                ConvFormulaPreview = $"CONVERTTEMP('{f}', '{t}', {val.ToString("G6", CultureInfo.InvariantCulture)})";
                ConvResultText = $"{val:G6} {f} = {res:G8} {t}";
            }
            else
            {
                double factor = LibreSolvE.Core.Units.DimensionalUnits.ConvertFactor(f, t);
                double res = val * factor;
                ConvFormulaPreview = $"CONVERT('{f}', '{t}')";
                ConvResultText = $"{val:G6} {f} = {res:G8} {t}   (factor = {factor:G7})";
            }
        }
        catch (Exception ex)
        {
            ConvResultText = $"Unit error: {ex.Message}";
        }
    }

    private void RunContourPlot()
    {
        var xParts = (ContourXRange ?? "").Split("..", 2);
        var yParts = (ContourYRange ?? "").Split("..", 2);
        if (xParts.Length != 2 || yParts.Length != 2
            || !double.TryParse(xParts[0].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double xMin)
            || !double.TryParse(xParts[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double xMax)
            || !double.TryParse(yParts[0].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double yMin)
            || !double.TryParse(yParts[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double yMax)
            || !int.TryParse(ContourGridN, out int gridN))
        {
            ErrorBanner = "Enter contour ranges as 'min..max' and integer grid N.";
            return;
        }

        string xv = ContourXVar.Trim(), yv = ContourYVar.Trim(), zv = ContourZVar.Trim();
        int n = Math.Clamp(gridN, 4, 40);

        InBackground("Contour plot", (doc, path, options) => { var (source, full) = LseEngine.PrepareDocument(doc, path, options); return LseEngine.RunContourGrid(source, xv, xMin, xMax, yv, yMin, yMax, zv, n, n, full); }, grid =>
        {
            var plt = new Plot();
            // ScottPlot Heatmap row 0 is top; flip Y rows so yMin is at bottom
            int ny = grid.YValues.Length, nx = grid.XValues.Length;
            var flipped = new double[ny, nx];
            for (int r = 0; r < ny; r++)
                for (int c = 0; c < nx; c++)
                    flipped[ny - 1 - r, c] = grid.ZMatrix[r, c];

            var hm = plt.Add.Heatmap(flipped);
            hm.Extent = new ScottPlot.CoordinateRect(xMin, xMax, yMin, yMax);
            hm.Colormap = new ScottPlot.Colormaps.Viridis();
            hm.Smooth = true;
            plt.Add.ColorBar(hm);
            StylePlot(plt, $"2D Contour: {zv} vs ({xv}, {yv})", xv, yv);
            plt.HideLegend();
            plt.Axes.AutoScale();

            PlotViewModels.Insert(0, new ScottPlotViewModel { Plot = plt });
            OnPropertyChanged(nameof(PlotsTabHeader));
            SelectedTabIndex = 1;
            KpiSummary = StatusText = $"Contour of {zv}: {grid.ConvergedCells} of {grid.TotalCells} points solved";
        });
    }

    private async Task ExportHtmlReportAsync()
    {
        if (_window == null || _lastResult == null) return;
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Standalone Engineering Report (HTML)",
            SuggestedFileName = "LibreSolvE_Report.html",
            DefaultExtension = ".html"
        });
        if (file != null)
        {
            string title = string.IsNullOrEmpty(_filePath) ? (SelectedExample?.Name ?? "Model") : Path.GetFileName(_filePath);
            string html = EngineeringReportGenerator.GenerateHtmlReport(title, EquationsVM.EquationText ?? "", _lastResult);
            await using var s = await file.OpenWriteAsync();
            using var w = new StreamWriter(s);
            await w.WriteAsync(html);
            StatusText = $"Exported HTML Engineering Report: {file.Name}";
        }
    }

    private void RunFluidLookup()
    {
        try
        {
            var us = _lastResult?.UnitSystem ?? new LibreSolvE.Core.Units.UnitSystemConfig();
            var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in new[] { ThermoArg1, ThermoArg2 })
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0 && double.TryParse(part[(eq + 1)..].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                        named[part[..eq].Trim()] = v;
                }
            }
            var snap = LibreSolvE.Core.Properties.ThermophysicalProperties.GetFullStateSnapshot(SelectedFluid, named, us);
            var sb = new StringBuilder();
            sb.AppendLine($"=== {snap.Fluid} ({snap.Category}) | Phase: {snap.Phase} | {us} ===");
            sb.AppendLine($"  T = {snap.T:G8} {us.TemperatureUnit,-4} | P   = {snap.P:G8} {us.PressureUnit}");
            sb.AppendLine($"  v = {snap.V:G8}      | rho = {snap.Density:G8}");
            sb.AppendLine($"  h = {snap.H:G8}      | u   = {snap.U:G8} | s = {snap.S:G8}");
            sb.AppendLine($"  Cp = {snap.Cp:G7}     | Cv  = {snap.Cv:G7} | gamma = {snap.IsentropicExponent:G6} | Z = {snap.CompressibilityFactor:G6}");
            sb.AppendLine($"  w  = {snap.SoundSpeed:G7} m/s | mu = {snap.Viscosity:E4} Pa-s | k = {snap.Conductivity:G6} W/m-K | Pr = {snap.Prandtl:G5}");
            if (snap.SurfaceTension > 0) sb.AppendLine($"  sigma = {snap.SurfaceTension:G6} N/m | beta = {snap.VolExpCoef:E4} 1/K | mu_JT = {snap.JouleThomson:E4} K/Pa");
            ThermoLabOutput = sb.ToString();
        }
        catch (Exception ex)
        {
            ThermoLabOutput = $"Property Lookup Error: {ex.Message}";
        }
    }

    private void RunPlotFluidDome(string? diagType)
    {
        try
        {
            string diag = string.IsNullOrWhiteSpace(diagType) ? "T-s" : diagType;
            var us = _lastResult?.UnitSystem ?? new LibreSolvE.Core.Units.UnitSystemConfig();
            var pd = LibreSolvE.Core.Properties.ThermodynamicPlotGenerator.Generate(
                new LibreSolvE.Core.Properties.PropertyPlotDirectiveSpec(diag, SelectedFluid, new List<string>(), $"{SelectedFluid} {diag} Saturation Dome", null),
                _lastResult?.Store ?? new VariableStore(), us);
            var plt = new Plot();
            var palette = GetPlotPalette();
            int idx = 0;
            foreach (var s in pd.Series)
            {
                var sc = plt.Add.Scatter(s.XValues.ToArray(), s.YValues.ToArray());
                sc.LegendText = s.Name;
                sc.Color = palette[idx++ % palette.Length];
                sc.LineWidth = 2.4f;
                sc.MarkerSize = 0f;
            }
            StylePlot(plt, pd.Settings.Title, pd.Settings.XLabel, pd.Settings.YLabel);
            plt.Axes.AutoScale();
            PlotViewModels.Insert(0, new ScottPlotViewModel { Plot = plt, Title = $"{SelectedFluid} {diag}" });
            OnPropertyChanged(nameof(PlotsTabHeader));
            SelectedTabIndex = 1;
            StatusText = $"Generated {SelectedFluid} {diag} Property Diagram.";
        }
        catch (Exception ex)
        {
            ThermoLabOutput = $"Diagram Error: {ex.Message}";
        }
    }

    private void RunInteractiveBuckinghamPi()
    {
        try
        {
            var rep = string.IsNullOrWhiteSpace(PiRepeatingInput)
                ? null
                : PiRepeatingInput.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var pi = LibreSolvE.Core.Units.BuckinghamPiEngine.AnalyzeFromSpec(PiVariablesInput, rep);
            var sb = new StringBuilder();
            sb.AppendLine($"=== BUCKINGHAM Π THEOREM (n={pi.VariableCount}, r={pi.DimensionalRank} => p={pi.PiGroupCount}) ===");
            sb.AppendLine($"Active Dimensions : {string.Join(", ", pi.ActiveDimensions)}");
            sb.AppendLine($"Repeating Basis   : {string.Join(", ", pi.RepeatingVariables)}");
            sb.AppendLine($"Functional Form   : {pi.FunctionalRelation}");
            foreach (var g in pi.PiGroups)
            {
                string tag = g.RecognizedName != null ? $"  [{g.RecognizedName}]" : "";
                string val = g.NumericalValue.HasValue ? $" = {g.NumericalValue.Value:G8}" : "";
                sb.AppendLine($"  {g.Symbol} = {g.UnicodeFormula}{val}{tag}  (dim=1: {g.IsVerifiedDimensionless})");
            }
            ThermoLabOutput = sb.ToString();
        }
        catch (Exception ex)
        {
            ThermoLabOutput = $"Buckingham Pi Error: {ex.Message}";
        }
    }

    private const string RankineCode = @"
{ Steam Rankine Power Cycle (IAPWS-95 water) }
$UnitSystem SI C kPa kJ mass

P_boiler = 8000 [kPa]      ""Boiler pressure""
T_boiler = 500 [C]         ""Turbine inlet temperature""
P_cond = 10 [kPa]          ""Condenser pressure""
eta_turb = 0.88            ""Turbine isentropic efficiency""
eta_pump = 0.85            ""Pump isentropic efficiency""
m_dot = 15 [kg/s]          ""Steam mass flow rate""

{ Condenser exit (sat liquid) }
T_1 = Temperature(Water, P=P_cond, x=0)
h_1 = Enthalpy(Water, P=P_cond, x=0)
v_1 = Volume(Water, P=P_cond, x=0)

{ Pump exit }
w_pump = v_1 * (P_boiler - P_cond) / eta_pump
h_2 = h_1 + w_pump

{ Turbine inlet (superheated) }
h_3 = Enthalpy(Water, T=T_boiler, P=P_boiler)
s_3 = Entropy(Water, T=T_boiler, P=P_boiler)

{ Turbine exit }
h_4s = Enthalpy(Water, P=P_cond, s=s_3)
w_turb = eta_turb * (h_3 - h_4s)
h_4 = h_3 - w_turb
x_4 = Quality(Water, P=P_cond, h=h_4)

{ Cycle performance }
q_in = h_3 - h_2
w_net = w_turb - w_pump
eta_thermal = w_net / q_in
W_dot_net = m_dot * w_net
";

    private const string R134aCode = @"
{ EES Manual Chapter 1: R134a Throttling Valve with Kinetic Energy }
$UnitSystem SI C kPa kJ mass

T1 = 50 [C]; P1 = 700 [kPa]; Vel1 = 15 [m/s]; A1 = 0.0110 [m^2]
P2 = 300 [kPa]; A2 = A1

m1 = A1 * Vel1 / v1
m2 = A2 * Vel2 / v2
m1 = m2

h1 + (Vel1^2 / 2) * CONVERT(m^2/s^2, kJ/kg) = h2 + (Vel2^2 / 2) * CONVERT(m^2/s^2, kJ/kg)

v1 = Volume(R134a, T=T1, P=P1)
h1 = Enthalpy(R134a, T=T1, P=P1)
v2 = Volume(R134a, T=T2, P=P2)
h2 = Enthalpy(R134a, T=T2, P=P2)

{$GUESS T2=45, Vel2=35}
";

    private const string FinPdeCode = @"
{ 1D Fin Heat Conduction PDE via Pure EES DUPLICATE & Arrays }
$UnitSystem SI C kPa kJ mass

L = 0.10 [m]; k = 200 [W/m-K]; h_c = 50 [W/m^2-K]
P_p = 0.04 [m]; A_c = 0.0001 [m^2]
T_base = 100 [C]; T_inf = 25 [C]

N = 10; dx = L / (N - 1); m2 = h_c * P_p / (k * A_c)
T[1] = T_base
(T[N] - T[N-1]) / dx = 0

DUPLICATE i = 2, N-1
    (T[i-1] - 2*T[i] + T[i+1]) / dx^2 - m2 * (T[i] - T_inf) = 0
END

T_tip_analytical = T_inf + (T_base - T_inf) / COSH(SQRT(m2) * L)
T_avg = SUM(T[1..N]) / N
";

    private const string LorenzCode = @"
{ Lorenz Chaotic Attractor - Coupled Adaptive RK45 ODE }
$IntegralAutoStep Vary=1 Min=100 Max=8000 Reduce=1e-5 Increase=1e-7

sigma = 10; rho = 28; beta = 8/3
dx_dt = sigma * (y - x)
dy_dt = x * (rho - z) - y
dz_dt = x * y - beta * z

x = 1 + Integral(dx_dt, t, 0, 25)
y = 1 + Integral(dy_dt, t, 0, 25)
z = 1 + Integral(dz_dt, t, 0, 25)

$IntegralTable t, x, y, z
{$PLOT x, z WITH TITLE ""Lorenz Chaotic Attractor (X-Z Phase Portrait)"" XLABEL ""X"" YLABEL ""Z""}
{$PLOT t, x, y, z WITH TITLE ""Lorenz Time Series"" XLABEL ""Time (t)"" YLABEL ""State""}
";

    private const string PsychroCode = @"
{ HVAC Cooling & Dehumidification Coil (AirH2O Psychrometrics) }
$UnitSystem SI C kPa kJ mass

P_atm = 101.325 [kPa]
T_db = 30 [C]; RH = 0.60
w_in = HumRat(AirH2O, T=T_db, P=P_atm, R=RH)
T_dp = DewPoint(AirH2O, T=T_db, P=P_atm, R=RH)
T_wb = WetBulb(AirH2O, T=T_db, P=P_atm, R=RH)
h_in = Enthalpy(AirH2O, T=T_db, P=P_atm, R=RH)

T_out = 14 [C]; RH_out = 1.0
w_out = HumRat(AirH2O, T=T_out, P=P_atm, R=RH_out)
h_out = Enthalpy(AirH2O, T=T_out, P=P_atm, R=RH_out)

m_dot = 2.0 [kg/s]
Q_dot_cool = m_dot * (h_in - h_out)
m_dot_cond = m_dot * (w_in - w_out)
";

    private const string HxCode = @"
{ Counter-Flow Heat Exchanger LMTD (Migrated from EngineeringSuite) }
$UnitSystem SI K kPa kJ mass

m_dot_h = 0.5 [kg/s]; Cp_h = 2.0 [kJ/kg-K]; T_in_h = 373.15 [K]
m_dot_c = 0.8 [kg/s]; Cp_c = 4.18 [kJ/kg-K]; T_in_c = 293.15 [K]
UA = 1.5 [kW/K]

Q = m_dot_h * Cp_h * (T_in_h - T_out_h)
Q = m_dot_c * Cp_c * (T_out_c - T_in_c)
DeltaT1 = T_in_h - T_out_c
DeltaT2 = T_out_h - T_in_c
LMTD = (DeltaT1 - DeltaT2) / LN(DeltaT1 / DeltaT2)
Q = UA * LMTD

{$GUESS T_out_h=330, T_out_c=306, Q=40, DeltaT1=67, DeltaT2=37, LMTD=50}
";

    private const string BurgersPdeCode = @"
{ 1D Viscous Burgers Nonlinear PDE (Cole-Hopf Travelling Shock, method of lines) }
{$PDE domain x=[0, 1] N=41}
{$PDE time t=[0, 0.5] dt=0.05 method=stiff}

nu = 0.05; x0 = 0.25
PD(u, t) + u * PD(u, x) = nu * PD(u, x, 2)

{$IC t=0: u = 1 / (1 + exp((x - x0) / (2 * nu)))}
{$BC x=0: u = 1 / (1 + exp((0 - 0.5 * t - x0) / (2 * nu)))}
{$BC x=1: u = 1 / (1 + exp((1 - 0.5 * t - x0) / (2 * nu)))}
";

    private const string Coupled2DPdeCode = @"
{ 2D Coupled Nonlinear Elliptic PDE System (450 Coupled Unknowns, SparseNewton-RCM) }
{$PDE domain x=[0, 1] Nx=15, y=[0, 1] Ny=15}
{$GUESS u=1.2, v=1.1}

u_ex = 1 + sin(pi * x) * sin(pi * y)
v_ex = 1 + 0.5 * sin(pi * x) * sin(pi * y)

f1 = 2 * pi^2 * sin(pi * x) * sin(pi * y) + u_ex^2 - v_ex
f2 = pi^2 * sin(pi * x) * sin(pi * y) + u_ex * v_ex

-LAP(u) + u^2 - v = f1
-LAP(v) + u * v = f2

{$BC boundary: u = 1, v = 1}
";

    private const string BuckinghamPiCode = @"
{ Buckingham Pi Dimensional Analysis: Pipe Flow & Sphere Drag }
DeltaP = 2500 [Pa]
L = 10 [m]
D = 0.05 [m]
rho = 998 [kg/m^3]
V = 2.5 [m/s]
mu = 0.001 [Pa-s]
eps = 0.00015 [m]

{$BUCKINGHAM DeltaP, L, D, rho, V, mu, eps repeating=[rho, V, D]}
";

    private const string AutoUnitsCode = @"
{ Automatic Coherent-SI Unit Conversion: Mixed SI + Imperial + Celsius }
{$UNITS auto}

m = 10 [lbm]
v = 60 [mph]
h = 50 [ft]
g = 9.80665 [m/s^2]

KE = 0.5 * m * v^2
PE = m * g * h
E_tot = KE + PE

P = 2 [bar]
Vol = 50 [L]
T = 25 [C]
R_air = 287.05 [J/kg-K]
P * Vol = m_air * R_air * T

$VarInfo E_tot units='kJ'
$VarInfo m_air units='g'
";

    private const string VcrCycleCode = @"
{ Vapor-Compression Refrigeration Cycle (R134a) + P-h Property Diagram }
$UnitSystem SI C kPa kJ mass

T_evap = -10 [C]; T_cond = 40 [C]; eta_comp = 0.80
P_1 = P_sat(R134a, T=T_evap); h_1 = Enthalpy(R134a, T=T_evap, x=1); s_1 = Entropy(R134a, T=T_evap, x=1)
P_2 = P_sat(R134a, T=T_cond); h_2s = Enthalpy(R134a, P=P_2, s=s_1)
h_2 = h_1 + (h_2s - h_1) / eta_comp; T_2 = Temperature(R134a, P=P_2, h=h_2)
P_3 = P_2; h_3 = Enthalpy(R134a, T=T_cond, x=0); T_3 = T_cond
P_4 = P_1; h_4 = h_3; x_4 = Quality(R134a, P=P_4, h=h_4); T_4 = T_evap
q_L = h_1 - h_4; w_c = h_2 - h_1; COP = q_L / w_c

{$PROPPLOT P-h R134a states=[1, 2, 3, 4] title=""R134a Vapor-Compression P-h Diagram""}
";

    private const string CombustionCode = @"
{ Stoichiometric Methane Adiabatic Flame Temperature (JANAF Molar Basis) }
$UnitSystem SI K kPa kJ molar

T_in = 298.15 [K]
{ CH4 + 2*(O2 + 3.76*N2) -> CO2 + 2*H2O + 7.52*N2 }
H_react = Enthalpy_JANAF(CH4, T=T_in) + 2*Enthalpy_JANAF(O2, T=T_in) + 7.52*Enthalpy_JANAF(N2, T=T_in)
H_prod = Enthalpy_JANAF(CO2, T=T_ad) + 2*Enthalpy_JANAF(H2O, T=T_ad) + 7.52*Enthalpy_JANAF(N2, T=T_ad)
H_react = H_prod
{$GUESS T_ad=2200}
{$BOUNDS T_ad=[500, 4000]}
";
}
