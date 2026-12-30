// LibreSolvE.TUI/Program.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Pde;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Solver;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>The terminal app: <c>lse</c> in a terminal, or <c>lse --tui</c>.</summary>
public static class Program
{
    public static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // Headless CI smoke verification (verifies Core + BraillePlotter + theme setup without requiring a TTY)
        if (args.Contains("--smoke-check"))
        {
            var r = LseEngine.Run("$UnitSystem SI C kPa kJ mass\nT = 100 [C]\nh = Enthalpy(Water, T=T, P=101.325)\n");
            if (!r.Succeeded) { Console.Error.WriteLine($"SMOKE FAIL: {r.FailureMessage}"); return 1; }
            var samplePlot = new PlotData
            {
                Settings = new PlotSettings { Title = "Smoke", XLabel = "x", YLabel = "y" },
                Series = { new PlotSeries { Name = "y", XValues = new() { 0, 1, 2 }, YValues = new() { 0, 1, 4 } } }
            };
            string rendered = BraillePlotter.Render(samplePlot, 40, 10);
            Console.WriteLine($"SMOKE OK: h={r.Store!.GetVariable("h"):F2} kJ/kg, brailleChars={rendered.Length}");
            return 0;
        }

        var files = args.Where(a => !a.StartsWith('-')).ToList();
        if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing)
        {
            Console.Error.WriteLine($"Error: file not found: '{missing}'.");
            return 2;
        }
        string? macro = files.FirstOrDefault(f => f.EndsWith(".emf", StringComparison.OrdinalIgnoreCase));
        string? initialFile = files.FirstOrDefault(f => f != macro);
        // The files that a macro opens are usually beside it.
        if (macro != null && initialFile == null) Directory.SetCurrentDirectory(Path.GetDirectoryName(macro = Path.GetFullPath(macro))!);

        // Terminal.Gui 1.18's ncurses driver throws when a character arrives right behind a Backspace, which ends the program and loses
        // the model. Its .NET driver reads the same keys correctly and needs no ncurses library.
        Application.UseSystemConsole = !OperatingSystem.IsWindows();
        using var shell = OperatingSystem.IsWindows() ? null : ShellForLibrary.IfMissing();
        Application.Init();
        try
        {
            var preferences = Preferences.Load();
            preferences.Apply();
            var win = new WorkbenchWindow(initialFile, macro, preferences);
            Application.Top.Add(win);
            Application.Run();
        }
        finally
        {
            Application.Shutdown();
        }
        return 0;
    }
}

/// <summary>
/// Terminal.Gui 1.18 runs small commands with bash, one of them at its start, and stops the program where there is none, as on Alpine.
/// Any shell can run them, so a script of that name leads to sh while the app is open.
/// </summary>
internal sealed class ShellForLibrary : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-").FullName;
    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private ShellForLibrary()
    {
        string script = Path.Combine(_folder, "bash");
        File.WriteAllText(script, "#!/bin/sh\nexec /bin/sh \"$@\"\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("PATH", $"{_path}:{_folder}");
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public static ShellForLibrary? IfMissing() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(f => f.Length > 0 && File.Exists(Path.Combine(f, "bash"))) ? null : new();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        try { Directory.Delete(_folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only a small file in the temporary folder
    }
}

internal sealed partial class WorkbenchWindow : Window
{
    private readonly ListView _fileList;
    private readonly TextView _editor;
    private readonly TabView _tabs;
    private readonly TextView _solutionView, _arraysView, _formattedView, _blocksView, _unitsView, _tableView, _plotView, _macroView, _referenceView, _debugView;
    private readonly Label _banner;

    private List<string> _entries = new();
    private string _currentDir = Directory.GetCurrentDirectory();
    private string? _currentFile;
    private EesDocument _doc = new(); // keeps the Variable Info, and everything else a binary .EES holds
    private SolverType _solverType = SolverType.HybridNewton;
    private LseExecutionResult? _lastResult;
    private string _saved = "";
    private CancellationTokenSource? _running;

    // Midnight Navy + Crisp Cyan + Emerald Engineering Palette
    private static readonly ColorScheme StudioBase = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.Gray, Color.Black),
        Focus = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Blue),
        HotNormal = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Black),
        HotFocus = Application.Driver.MakeAttribute(Color.BrightYellow, Color.Blue),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Black)
    };

    private static readonly ColorScheme EditorScheme = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.White, Color.Black),
        Focus = Application.Driver.MakeAttribute(Color.BrightYellow, Color.Black),
        HotNormal = Application.Driver.MakeAttribute(Color.BrightCyan, Color.Black),
        HotFocus = Application.Driver.MakeAttribute(Color.White, Color.Blue),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Black)
    };

    private static readonly ColorScheme BannerScheme = new()
    {
        Normal = Application.Driver.MakeAttribute(Color.Black, Color.Cyan),
        Focus = Application.Driver.MakeAttribute(Color.Black, Color.BrightCyan),
        HotNormal = Application.Driver.MakeAttribute(Color.Blue, Color.Cyan),
        HotFocus = Application.Driver.MakeAttribute(Color.Blue, Color.BrightCyan),
        Disabled = Application.Driver.MakeAttribute(Color.DarkGray, Color.Cyan)
    };

    public WorkbenchWindow(string? initialFile, string? macro, Preferences preferences) : base($" LibreSolvE {LseEngine.Version} ")
    {
        _preferences = preferences;
        X = 0; Y = 0;
        Width = Dim.Fill();
        Height = Dim.Fill();
        ColorScheme = StudioBase;

        _solutionView = MakeReadOnlyView();
        _arraysView = MakeReadOnlyView();
        _formattedView = MakeReadOnlyView();
        _blocksView = MakeReadOnlyView();
        _unitsView = MakeReadOnlyView();
        _debugView = MakeReadOnlyView();
        _tableView = MakeReadOnlyView();
        _plotView = MakeReadOnlyView();
        _macroView = MakeReadOnlyView();
        _referenceView = MakeReadOnlyView();
        _referenceView.Text = BuildReferenceText();

        // The same commands under the same keys as EES. Ctrl+I and Ctrl+M cannot be told from Tab and Enter in a terminal.
        var commands = new (string Menu, string Name, Key Key, string KeyName, Action Run)[]
        {
            ("_File", "_New", Key.CtrlMask | Key.N, "Ctrl+N", NewModel),
            ("_File", "_Open...", Key.CtrlMask | Key.O, "Ctrl+O", OpenFileDialog),
            ("_File", "_Save", Key.CtrlMask | Key.S, "Ctrl+S", () => Save(_currentFile)),
            ("_File", "Save _As...", Key.Null, "", () => Save(null)),
            ("_File", "_Print...", Key.CtrlMask | Key.P, "Ctrl+P", () => Print()),
            ("_File", "_Recent Files...", Key.Null, "", OpenRecent),
            ("_File", "Load Li_brary...", Key.Null, "", LoadLibrary),
            ("_File", "Load _Textbook...", Key.Null, "", LoadTextbook),
            ("_File", "Open or Cr_eate Macro...", Key.Null, "", EditMacro),
            ("_File", "Play _Macro...", Key.Null, "", ChooseMacro),
            ("_File", "Report (_HTML)...", Key.Null, "", () => SaveReport(".html")),
            ("_File", "Report (_LaTeX)...", Key.Null, "", () => SaveReport(".tex")),
            ("_File", "_Quit", Key.CtrlMask | Key.Q, "Ctrl+Q", Quit),
            ("_Edit", "_Undo", Key.Null, "Ctrl+Z", () => EditorKey(Key.CtrlMask | Key.Z)),
            ("_Edit", "_Redo", Key.Null, "", () => EditorKey(Key.CtrlMask | Key.R)),
            ("_Edit", "Cu_t", Key.Null, "Ctrl+X", () => { ShowEquations(); _editor.Cut(); }),
            ("_Edit", "_Copy", Key.Null, "Ctrl+C", () => { ShowEquations(); _editor.Copy(); }),
            ("_Edit", "_Paste", Key.Null, "Ctrl+V", () => { ShowEquations(); _editor.Paste(); }),
            ("_Edit", "Select _All", Key.Null, "", () => { ShowEquations(); _editor.SelectAll(); }),
            ("_Edit", "Array _Editor...", Key.Null, "", EditArray),
            ("_Search", "_Find...", Key.CtrlMask | Key.F, "Ctrl+F", Find),
            ("_Search", "Find _Next", Key.F12, "F12", FindNext),
            ("_Search", "Find _Previous", Key.F12 | Key.ShiftMask, "Shift+F12", () => FindOne(true)),
            ("_Search", "_Replace...", Key.CtrlMask | Key.R, "Ctrl+R", Replace),
            ("_Search", "Go to _Bookmark...", Key.Null, "", GoToBookmark),
            ("_Options", "_Variable Info...", Key.F9, "F9", ShowVariableInfo),
            ("_Options", "Library Mana_ger...", Key.Null, "", ManageLibraries),
            ("_Options", "_Function Info", Key.Null, "", ShowFunctions),
            ("_Options", "_Unit Conversion Info...", Key.Null, "", ConvertUnits),
            ("_Options", "_Constants", Key.Null, "", ShowConstants),
            ("_Options", "_Add New Constant...", Key.Null, "", AddConstant),
            ("_Options", "_Default Info...", Key.Null, "", EditDefaultInfo),
            ("_Options", "Pr_eferences...", Key.Null, "", EditPreferences),
            ("_Options", "_Purge Unused Variables...", Key.Null, "", PurgeUnused),
            ("_Options", "Unit _System...", Key.Null, "", ChooseUnitSystem),
            ("_Options", "S_top Criteria...", Key.Null, "", ChooseStopCriteria),
            ("_Options", "Solver: _Newton (default)", Key.Null, "", () => SetSolver(SolverType.HybridNewton)),
            ("_Options", "Solver: _Levenberg-Marquardt", Key.Null, "", () => SetSolver(SolverType.LevenbergMarquardt)),
            ("_Options", "Solver: Nelder-_Mead", Key.Null, "", () => SetSolver(SolverType.NelderMead)),
            ("_Calculate", "_Check/Format", Key.CtrlMask | Key.K, "Ctrl+K", CheckEquations),
            ("_Calculate", "_Solve", Key.F2, "F2", () => SolveCurrent()),
            ("_Calculate", "Solve _Table...", Key.F3, "F3", SolveTable),
            ("_Calculate", "Solve Table with _Options...", Key.F3 | Key.ShiftMask, "Shift+F3", SolveSomeRuns),
            ("_Calculate", "_Min/Max...", Key.F4, "F4", () => MinMax(inTable: false)),
            ("_Calculate", "Min/Max Ta_ble...", Key.F5, "F5", () => MinMax(inTable: true)),
            ("_Calculate", "_Uncertainty Propagation...", Key.F6, "F6", () => Uncertainty(inTable: false)),
            ("_Calculate", "Uncertaint_y Table...", Key.F7, "F7", () => Uncertainty(inTable: true)),
            ("_Calculate", "Ope_n Uncertainties...", Key.Null, "", OpenUncertainty),
            ("_Calculate", "Sa_ve Uncertainties...", Key.Null, "", SaveUncertainty),
            ("_Calculate", "C_heck Units", Key.F8, "F8", CheckUnits),
            ("_Calculate", "Update _Guesses", Key.CtrlMask | Key.G, "Ctrl+G", UpdateGuesses),
            ("_Calculate", "_Reset Guesses", Key.Null, "", ResetGuesses),
            ("_Calculate", "Reset _Limits", Key.Null, "", ResetLimits),
            ("_Calculate", "Sto_p", Key.Esc, "Esc", Stop),
            ("_Tables", "_New Parametric Table...", Key.Null, "", NewParametric),
            ("_Tables", "_Edit Parametric Table...", Key.CtrlMask | Key.T, "Ctrl+T", () => { if (_doc.ParametricTables.Count == 0) NewParametric(); else OnTable(EditParametric); }),
            ("_Tables", "_Retrieve Parametric Table...", Key.Null, "", RetrieveParametric),
            ("_Tables", "_Store Parametric Table...", Key.Null, "", StoreParametric),
            ("_Tables", "_Delete Parametric Table...", Key.Null, "", DeleteParametric),
            ("_Tables", "New _Lookup Table...", Key.Null, "", NewLookup),
            ("_Tables", "Edit Loo_kup Table...", Key.Null, "", () => OnLookup(EditLookup)),
            ("_Tables", "_Open Lookup Table...", Key.Null, "", OpenLookup),
            ("_Tables", "S_ave Lookup Table...", Key.Null, "", SaveLookup),
            ("_Tables", "Delete Look_up Table...", Key.Null, "", DeleteLookup),
            ("_Tables", "Linear Re_gression...", Key.Null, "", LinearRegression),
            ("_Plots", "New _X-Y Plot...", Key.Null, "", () => NewPlot(NewPlotKind.Curves)),
            ("_Plots", "New _Bar Plot...", Key.Null, "", () => NewPlot(NewPlotKind.Bars)),
            ("_Plots", "New X-Y-_Z Plot...", Key.Null, "", NewSurfacePlot),
            ("_Plots", "New Po_lar Plot...", Key.Null, "", () => NewPlot(NewPlotKind.Polar)),
            ("_Plots", "_Overlay Plot...", Key.Null, "", () => NewPlot(NewPlotKind.Curves, overlay: true)),
            ("_Plots", "_Modify Plot...", Key.Null, "", ModifyPlot),
            ("_Plots", "Modify _Axes...", Key.Null, "", ModifyAxes),
            ("_Plots", "_Exchange X and Y", Key.Null, "", ExchangePlotAxes),
            ("_Plots", "Delete _Curve...", Key.Null, "", DeleteCurve),
            ("_Plots", "_Delete Plot Windows...", Key.Null, "", DeletePlots),
            ("_Plots", "P_roperty Plot...", Key.Null, "", NewPropertyPlot),
            ("_Plots", "Curve _Fit...", Key.Null, "", CurveFit),
            ("_Plots", "_Get Data into a Lookup Table...", Key.Null, "", CurveToLookup),
            ("_Plots", "Re_name Plot...", Key.Null, "", RenamePlot),
            ("_Plots", "D_uplicate Plot", Key.Null, "", DuplicatePlot),
            ("_Plots", "_Save Plot...", Key.Null, "", SavePlot),
            ("_Windows", "_Equations", Key.CtrlMask | Key.E, "Ctrl+E", ShowEquations),
            ("_Windows", "_Formatted Equations", Key.F10, "F10", () => ShowTab(_formattedView)),
            ("_Windows", "_Solution", Key.CtrlMask | Key.U, "Ctrl+U", () => ShowTab(_solutionView)),
            ("_Windows", "_Arrays", Key.CtrlMask | Key.Y, "Ctrl+Y", () => ShowTab(_arraysView)),
            ("_Windows", "_Residuals", Key.F11, "F11", () => ShowTab(_blocksView)),
            ("_Windows", "_Computational Flow", Key.Null, "", ShowFlow),
            ("_Windows", "_Warnings", Key.CtrlMask | Key.W, "Ctrl+W", () => ShowTab(_unitsView)),
            ("_Windows", "De_bug", Key.CtrlMask | Key.B, "Ctrl+B", () => ShowTab(_debugView)),
            ("_Windows", "Textboo_k", Key.Null, "", ShowTextbook),
            ("_Windows", "_Tables", Key.Null, "", () => ShowTab(_tableView)),
            ("_Windows", "_Macro Log", Key.Null, "", () => ShowTab(_macroView)),
            ("_Windows", "_Diagram", Key.CtrlMask | Key.D, "Ctrl+D", () => ShowDiagram(0)),
            ("_Windows", "_Plots Window", Key.CtrlMask | Key.D1, "Ctrl+1", () => ShowTab(_plotView)),
            ("_Windows", "Full _Height", Key.CtrlMask | Key.L, "Ctrl+L", () => { _full = !_full; ArrangePanes(_full); }),
            ("Too_ls", "_Fluid Properties...", Key.Null, "", OpenFluidLookupDialog),
            ("Too_ls", "_Buckingham Pi...", Key.Null, "", OpenBuckinghamPiDialog),
            ("_Help", "_Keys and Syntax", Key.F1, "F1", ShowHelp),
            ("_Help", "Help _Index...", Key.Null, "", ShowHelpIndex),
            ("_Help", "Help for _External Libraries", Key.Null, "", () => ShowHelpIndex(HelpTopics.ExternalLibraries)),
            ("_Help", "_Functions and Fluids", Key.Null, "", ShowFunctions),
        };
        var examples = new MenuBarItem("E_xamples", new[]
        {
            new MenuItem("Steam Rankine cycle", "", () => LoadTemplate(RankineTemplate, "Rankine cycle")),
            new MenuItem("R134a throttling valve", "", () => LoadTemplate(R134aTemplate, "R134a valve")),
            new MenuItem("Fin with DUPLICATE", "", () => LoadTemplate(FinPdeTemplate, "Fin")),
            new MenuItem("Lorenz attractor (ODE)", "", () => LoadTemplate(LorenzTemplate, "Lorenz")),
            new MenuItem("Psychrometrics", "", () => LoadTemplate(PsychroTemplate, "Psychrometrics"))
        });
        var menus = commands.GroupBy(c => c.Menu).Select(g => new MenuBarItem(g.Key, g.Select(c => new MenuItem(c.Name, c.KeyName, c.Run)).ToArray())).ToList();
        menus.Insert(menus.Count - 1, examples);
        var bar = new MenuBar(menus.ToArray());
        Add(bar);
        // Alt and the letter of a menu open that menu. Left to itself the bar runs the first item with that letter, so Alt+O would be Open.
        bool OpenMenu(Key key)
        {
            if ((key & Key.AltMask) == 0) return false;
            char letter = char.ToLowerInvariant((char)(uint)(key & ~Key.AltMask));
            int at = menus.FindIndex(m => { string title = m.Title.ToString()!; return char.ToLowerInvariant(title[title.IndexOf('_') + 1]) == letter; });
            if (at < 0) return false;
            if (bar.IsMenuOpen) bar.CloseMenu();
            bar.OpenMenu();
            for (int i = 0; i < at; i++) Application.Current.MostFocused?.ProcessKey(new KeyEvent(Key.CursorRight, new KeyModifiers()));
            return true;
        }

        // Ahead of the focused view: the editor would otherwise use Ctrl+E, Ctrl+K and others for itself.
        Application.RootKeyEvent = key =>
        {
            if (_screen is { } open && Application.Current == open.Screen) return open.Keys(key.Key);
            if (Application.Current != Application.Top) return false;
            if (OpenMenu(key.Key)) return true;
            if (bar.IsMenuOpen) return false;
            foreach (var c in commands)
                if (c.Key != Key.Null && c.Key == key.Key)
                {
                    if (c.Key == Key.Esc && _running == null) return false;
                    c.Run();
                    return true;
                }
            return false;
        };

        _banner = new Label("") { X = 0, Y = 1, Width = Dim.Fill(), Height = 1, AutoSize = false, ColorScheme = BannerScheme };
        Add(_banner);

        var explorer = _explorerFrame = new FrameView(" Files ") { X = 0, Y = 2, Width = 26, Height = Dim.Fill(1), ColorScheme = StudioBase };
        _fileList = new ListView { Width = Dim.Fill(), Height = Dim.Fill(), ColorScheme = StudioBase };
        _fileList.OpenSelectedItem += OnFileEntryActivated;
        explorer.Add(_fileList);

        var editorFrame = _editorFrame = new FrameView(" Equations ") { X = Pos.Right(explorer), Y = 2, Width = Dim.Fill(), Height = Dim.Percent(46), ColorScheme = StudioBase };
        _editor = new TextView { Width = Dim.Fill(), Height = Dim.Fill(), ColorScheme = EditorScheme };
        editorFrame.Add(_editor);

        var results = _resultsFrame = new FrameView("") { X = Pos.Right(explorer), Y = Pos.Bottom(editorFrame), Width = Dim.Fill(), Height = Dim.Fill(1), ColorScheme = StudioBase };
        _tabs = new TabView { Width = Dim.Fill(), Height = Dim.Fill(), ColorScheme = StudioBase };
        foreach (var (name, view) in new[] { ("Solution", _solutionView), ("Arrays", _arraysView), ("Formatted", _formattedView), ("Residuals", _blocksView), ("Warnings", _unitsView), ("Debug", _debugView), ("Tables", _tableView), ("Plots", _plotView), ("Macro", _macroView), ("Reference", _referenceView) })
            _tabs.AddTab(new TabView.Tab(name, view), view == _solutionView);
        results.Add(_tabs);
        Add(editorFrame, results, explorer);

        Add(new StatusBar(new[]
        {
            new StatusItem(Key.Null, "F1 Help", ShowHelp),
            new StatusItem(Key.Null, "F2 Solve", () => SolveCurrent()),
            new StatusItem(Key.Null, "F3 Table", SolveTable),
            new StatusItem(Key.Null, "F4 Min/Max", () => MinMax(false)),
            new StatusItem(Key.Null, "F6 Uncertainty", () => Uncertainty(false)),
            new StatusItem(Key.Null, "F8 Units", CheckUnits),
            new StatusItem(Key.Null, "F9 VarInfo", ShowVariableInfo),
            new StatusItem(Key.Null, "F10 Formatted", () => ShowTab(_formattedView)),
            new StatusItem(Key.Null, "^S Save", () => Save(_currentFile)),
            new StatusItem(Key.Null, "^Q Quit", Quit)
        }));

        string examplesDir = Path.Combine(_currentDir, "examples");
        if (Directory.Exists(examplesDir)) _currentDir = examplesDir;
        RefreshFileList();
        if (!string.IsNullOrEmpty(initialFile)) LoadFile(initialFile);
        else if (macro == null) LoadTemplate(RankineTemplate, "Rankine cycle");
        else Show(null, "");
        _editor.SetFocus();
        Loaded += () => { StartAutosave(); if (macro != null) { Stop(); PlayMacro(macro); } else OfferAutosaved(); };
    }

    private static TextView MakeReadOnlyView() => new()
    {
        X = 0, Y = 0,
        Width = Dim.Fill(),
        Height = Dim.Fill(),
        ReadOnly = true,
        ColorScheme = EditorScheme
    };

    private void RefreshFileList()
    {
        _entries.Clear();
        _entries.Add("[..]");
        try
        {
            foreach (var d in Directory.GetDirectories(_currentDir).OrderBy(Path.GetFileName))
                _entries.Add($"[{Path.GetFileName(d)}]");
            foreach (var f in Directory.GetFiles(_currentDir)
                .Where(f => f.EndsWith(".lse", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".ees", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".eez", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName))
                _entries.Add(Path.GetFileName(f));
        }
        catch { }
        _fileList.SetSource(_entries);
    }

    private void OnFileEntryActivated(ListViewItemEventArgs e)
    {
        if (e.Item < 0 || e.Item >= _entries.Count) return;
        string item = _entries[e.Item];
        if (item == "[..]")
        {
            var parent = Directory.GetParent(_currentDir);
            if (parent != null) { _currentDir = parent.FullName; RefreshFileList(); }
            return;
        }
        if (item.StartsWith('[') && item.EndsWith(']'))
        {
            _currentDir = Path.Combine(_currentDir, item[1..^1]);
            RefreshFileList();
            return;
        }
        string full = Path.Combine(_currentDir, item);
        LoadFile(full);
    }

    private FrameView _explorerFrame = null!, _editorFrame = null!, _resultsFrame = null!;
    /// <summary>Full Height was chosen, so that the results stay alone on the screen.</summary>
    private bool _full;

    /// <summary>The results alone, or below the equations and next to the files.</summary>
    private void ArrangePanes(bool alone)
    {
        if (_editorFrame.Visible != alone) return;
        _explorerFrame.Visible = _editorFrame.Visible = !alone;
        (_resultsFrame.X, _resultsFrame.Y) = alone ? (0, 2) : (Pos.Right(_explorerFrame), Pos.Bottom(_editorFrame));
        LayoutSubviews();
        SetNeedsDisplay();
        if (alone) _tabs.SelectedTab?.View.SetFocus();
        if (_plotView.Text.Length > 0) RenderPlots(_lastResult, _plottedSweep); // as wide as the pane is now
    }

    private void ShowEquations()
    {
        _full = false;
        if (!_editorFrame.Visible) Banner(Path.GetFileName(ModelPath));
        ArrangePanes(false);
        _editor.SetFocus();
    }

    private void ShowTab(TextView view)
    {
        // A plot needs more lines than half of a usual terminal has. Every other window gets the equations back.
        ArrangePanes(_full || view == _plotView && Application.Driver.Rows < 60);
        _tabs.SelectedTab = _tabs.Tabs.First(t => t.View == view);
        view.SetFocus();
    }

    // ----- Files -----

    private void LoadFile(string path)
    {
        if (!MayDiscard()) return;
        try { _doc = EesBinaryCodec.ReadFile(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            MessageBox.ErrorQuery("Open", $"{Path.GetFileName(path)}: {ex.Message}", "OK");
            return;
        }
        RecentFiles.Add(path);
        Show(path, _doc.EquationsText);
        if (IsCurrentTop) OfferAutosaved();
    }

    private void LoadTemplate(string code, string name)
    {
        if (!MayDiscard()) return;
        _doc = new EesDocument();
        Show(null, code.Trim().ReplaceLineEndings("\n"));
    }

    /// <summary>False when the user wants to go on editing.</summary>
    private bool MayDiscard()
    {
        if (IsSaved) return true;
        int choice = MessageBox.Query("Unsaved changes", $"Save the changes to {(_currentFile == null ? "this model" : Path.GetFileName(_currentFile))}?", "Save", "Don't save", "Cancel");
        if (choice == 0) { Save(_currentFile); return IsSaved; }
        if (choice == 1) DropAutosave();
        return choice == 1;
    }

    private bool IsSaved => Source == _saved && !_tablesChanged && !_variablesChanged && (_doc.Diagram?.Version ?? 0) == _savedDiagram;

    private void Quit() { if (MayDiscard()) Application.RequestStop(); }

    private void NewModel()
    {
        if (!MayDiscard()) return;
        _doc = new EesDocument();
        Show(null, _preferences.NewModelText(), solve: false);
    }

    private void Show(string? path, string equations, bool solve = true)
    {
        Stop();
        _currentFile = path;
        _uncertain = new[] { "", "" };
        _lastResult = null;
        DropSession();
        _editor.Text = equations;
        MarkSaved();
        foreach (var view in new[] { _solutionView, _arraysView, _formattedView, _blocksView, _unitsView, _debugView, _tableView, _plotView }) view.Text = "";
        ShowStoredTables();
        RenderPlots(null, null);
        if (solve && equations.Length > 0) SolveCurrent();
        else Banner("New model. F2 solves, F1 lists the keys.");
    }

    private void OpenFileDialog()
    {
        var dialog = new OpenDialog("Open", ".ees, .eez, .lse or .ris") { DirectoryPath = _currentDir };
        Application.Run(dialog);
        if (!dialog.Canceled && dialog.FilePath?.ToString() is { } path && File.Exists(path)) LoadFile(path);
    }

    private static bool IsEesPath(string path) => path.EndsWith(".ees", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".eez", StringComparison.OrdinalIgnoreCase);

    private void Save(string? path)
    {
        // An EngineeringSuite .ris was converted on opening, so it cannot be written back.
        if (path == null || path.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
        {
            var dialog = new SaveDialog("Save As", "The extension chooses the format: .lse text, .ees or .eez for EES") { DirectoryPath = _currentDir };
            Application.Run(dialog);
            if (dialog.Canceled || string.IsNullOrWhiteSpace(dialog.FileName?.ToString())) return;
            path = dialog.FilePath!.ToString()!;
            if (Path.GetExtension(path).Length == 0) path += ".lse";
            if (!MaySaveText(ref path)) return;
            if (File.Exists(path) && MessageBox.Query("Save As", $"Replace {Path.GetFileName(path)}?", "Replace", "Cancel") != 0) return;
        }
        else
        {
            string given = path;
            if (!MaySaveText(ref path)) return;
            if (path != given && File.Exists(path) && MessageBox.Query("Save", $"Replace {Path.GetFileName(path)}?", "Replace", "Cancel") != 0) return;
        }
        string? note = null;
        try
        {
            if (IsEesPath(path))
            {
                var copy = DocumentToSave();
                EesBinaryCodec.WriteFile(copy, path);
                note = copy.SavingNote;
            }
            else File.WriteAllText(path, Source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.ErrorQuery("Save", ex.Message, "OK");
            return;
        }
        _currentFile = path;
        RecentFiles.Add(path);
        MarkSaved();
        Banner($"Saved {Path.GetFileName(path)}{(note == null ? "" : ". " + note)}");
        RefreshFileList();
    }

    private EesDocument DocumentToSave()
    {
        var copy = _doc.IsBinarySource ? _doc.CloneForEditing() : _doc;
        copy.EquationsText = Source;
        if (_lastResult is { Succeeded: true, Store: not null } solved)
        {
            copy.UnitSystem = solved.UnitSystem;
            copy.SetSolution(solved.Store, solved.IntegralTable);
        }
        _session?.StoreIn(copy);
        return copy;
    }

    /// <summary>A text file holds only equations. Changed tables or a changed Diagram go to an .ees file next to it if the user wants; false after Cancel.</summary>
    private bool MaySaveText(ref string path)
    {
        bool diagram = (_doc.Diagram?.Version ?? 0) != _savedDiagram;
        if (IsEesPath(path) || !_tablesChanged && !diagram && !_variablesChanged) return true;
        string left = string.Join(" and ", new[] { _tablesChanged ? "the tables" : null, diagram ? "the Diagram window" : null, _variablesChanged ? "what was entered in Variable Info" : null }.OfType<string>());
        string ees = Path.ChangeExtension(path, ".ees");
        int choice = MessageBox.Query("Save", $"A text file holds only the equations, not\n{left}.\nAn .ees file holds everything.", "Save as " + Path.GetFileName(ees), "Equations only", "Cancel");
        if (choice == 0) path = ees;
        return choice is 0 or 1;
    }

    // ----- Solving -----

    private string Source => _editor.Text.ToString()!.Replace("\r", "");
    private string ModelPath => _currentFile ?? Path.Combine(_currentDir, "model.lse");

    /// <summary>The equations as edited, with the Variable Info, in the document the engine solves.</summary>
    private (EesDocument Doc, LseRunOptions Options) Model(CancellationToken cancel)
    {
        _doc.EquationsText = Source;
        var options = new LseRunOptions { SolverSettings = new SolverSettings { SolverType = _solverType, Cancellation = cancel } };
        if (!_doc.IsBinarySource)
        {
            options.SolverSettings.Tolerance = Math.Min(options.SolverSettings.Tolerance, _doc.ResidualTolerance);
            options.SolverSettings.ChangeTolerance = _doc.ChangeTolerance;
            options.SolverSettings.MaxIterations = Math.Max(options.SolverSettings.MaxIterations, _doc.MaxIterations);
            options.VariableUnits = _doc.Variables.Where(v => v.Units.Length > 0).ToDictionary(v => v.Name, v => v.Units, StringComparer.OrdinalIgnoreCase);
            _doc.ApplyVariableInfo(options.SolverSettings);
        }
        return (_doc, options);
    }

    /// <summary>Works in the background, so that Esc can stop it, and shows the result when it is there.</summary>
    private void InBackground<T>(string what, Func<EesDocument, LseRunOptions, T> work, Action<T> show)
    {
        if (_running != null) { Banner("Still calculating; Esc stops it."); return; }
        var stop = _running = new CancellationTokenSource();
        var (doc, options) = Model(stop.Token);
        Banner($"{what}...  Esc stops.");
        Task.Run(() =>
        {
            T? result = default;
            string? failure = null;
            try { result = work(doc, options); }
            catch (Exception ex) { failure = ex.Message; }
            Application.MainLoop.Invoke(() =>
            {
                if (_running != stop) return;
                _running = null;
                if (stop.IsCancellationRequested) Banner("Stopped.");
                else if (failure != null)
                {
                    Banner("Failed: " + failure);
                    MessageBox.ErrorQuery(what, Wrap(failure, 70), "OK");
                }
                else show(result!);
            });
        });
    }

    // ----- What a model does besides its equations: $Export, $SaveTable, $RunMacroAfter and macro files -----

    /// <summary>The open model with what macros changed in it. It lives until another model is opened.</summary>
    private ModelSession? _session;

    /// <summary>Closes what macros left open, such as serial ports.</summary>
    private void DropSession()
    {
        if (_session is { } old) System.Threading.Tasks.Task.Run(old.Dispose);
        _session = _before = null;
    }

    /// <summary>The session as it was before the calculation that is running.</summary>
    private ModelSession? _before;

    /// <summary>The clipboard of the desktop where the terminal has one, and otherwise one that this program keeps for itself.</summary>
    private sealed class TerminalClipboard : TextClipboard
    {
        public override string? Text
        {
            get => Clipboard.IsSupported && Clipboard.TryGetClipboardData(out string text) ? text : base.Text;
            set
            {
                base.Text = value;
                if (Clipboard.IsSupported) Clipboard.TrySetClipboardData(value ?? "");
            }
        }
    }

    private void WithSession<T>(string what, Func<ModelSession, T> work, Action<T> show)
    {
        if (_running == null) _before = _session?.Twin();
        ModelSession? session = _session;
        InBackground(what, (doc, options) =>
        {
            if (session == null) session = new ModelSession(doc, ModelPath, options) { Clipboard = new TerminalClipboard(), Ask = AskFromBackground, AskValue = AskValueFromBackground };
            else session.Refresh(doc, options, ModelPath);
            session.Cancellation = options.SolverSettings.Cancellation;
            return work(session);
        }, result =>
        {
            (_session, _before) = (session, null);
            show(result);
            if (session!.Messages.Count == 0) return;
            _solutionView.Text = _solutionView.Text + "\n" + string.Join("\n", session.Messages.Select(m => "> " + Wrap(m, 100)));
            Banner(session.Messages.Count == 1 ? session.Messages[0] : $"{session.Messages.Count} messages at the end of the Solution tab. {session.Messages[^1]}");
        });
    }

    private static int AskFromBackground(IReadOnlyList<string> buttons, string question)
    {
        int answer = -1;
        using var done = new ManualResetEventSlim();
        Application.MainLoop.Invoke(() =>
        {
            answer = MessageBox.Query("Macro", Wrap(question, 60), buttons.Select(b => NStack.ustring.Make(b)).ToArray());
            done.Set();
        });
        done.Wait();
        return answer < 0 ? buttons.Count : answer + 1;
    }

    private static string? AskValueFromBackground(string name, string prompt, string last)
    {
        string? answer = null;
        using var done = new ManualResetEventSlim();
        Application.MainLoop.Invoke(() =>
        {
            Ask(Wrap(prompt, 70), new[] { (name, last) }, v => answer = v[0].Length > 0 ? v[0] : throw new FormatException($"Enter a value for {name}, or choose Cancel."));
            done.Set();
        });
        done.Wait();
        return answer;
    }

    /// <summary>$ShowWindow brings a window to the front after a calculation.</summary>
    private void ShowRequestedWindow(LseExecutionResult? result)
    {
        if (result is not { Succeeded: true }) return;
        var display = DisplayDirectives.Of(result);
        switch (display.Window)
        {
            case "Equations": _editor.SetFocus(); break;
            case "Formatted": ShowTab(_formattedView); break;
            case "Solution": ShowTab(_solutionView); break;
            case "Warnings": ShowTab(_unitsView); break;
            case "Arrays": ShowTab(_arraysView); break;
            case "Residuals": ShowTab(_blocksView); break;
            case "Plot": ShowTab(_plotView); break;
            case "Integral": ShowTab(_tableView); break;
            case "Parametric":
                if (display.IndexIn(_doc.ParametricTables.Select(t => t.Name).ToList()) is >= 0 and var p) _tableView.Text = $"{_doc.ParametricTables[p].Name}\n\n" + TextGrid.Of(_doc.ParametricTables[p]);
                else if (_session?.TableResult == null) ShowStoredTables();
                ShowTab(_tableView);
                break;
            case "Lookup":
                var tables = _session?.Tables.GetAllTables().Where(t => !t.IsParametric).ToList() ?? new();
                int l = display.IndexIn(tables.Select(t => t.Name).ToList());
                if (tables.Count > 0) _tableView.Text = string.Join("\n", (l >= 0 ? tables.GetRange(l, 1) : tables).Select(t => $"{t.Name}\n\n" + TextGrid.Of(t)));
                ShowTab(_tableView);
                break;
            case "Diagram": ShowDiagram(_doc.Diagram == null ? 0 : Math.Max(0, display.IndexIn(_doc.Diagram.Windows.Select(w => w.Name).ToList()))); break;
        }
    }

    private void ChooseMacro()
    {
        if (MayDiscardMacro() && AskForMacro("Play Macro") is { } path) PlayMacro(path);
    }

    private void PlayMacro(string path)
    {
        if (ReadMacro(path)) PlayMacroText(Path.GetFileName(path), _macro);
    }

    private void PlayMacroText(string name, string text)
    {
        var log = new List<string>();
        ShowTab(_macroView);
        string before = "";
        WithSession($"Playing {name}", session =>
        {
            before = session.Contents();
            session.MayChangeFiles = true;
            var runner = new MacroRunner(session) { Logged = line => { lock (log) log.Add(line); } };
            try { return runner.Run(text) ? null : runner.Error; }
            finally { session.MayChangeFiles = false; }
        }, error =>
        {
            var played = _session!;
            if (played.ModelPath != Path.GetFullPath(ModelPath) || !ReferenceEquals(played.Document, _doc))
            {
                (_doc, _currentFile) = (played.Document, File.Exists(played.ModelPath) ? played.ModelPath : null);
                _editor.Text = _doc.EquationsText;
            }
            // What was not saved before the macro is still not saved, unless the macro did that or opened another model.
            if (played.Kept is { } kept)
            {
                MarkSaved();
                (_saved, _tablesChanged) = (kept.Text.Replace("\r", ""), played.Contents() != kept.Contents);
            }
            else _tablesChanged |= played.Contents() != before;
            if (played.Solution != null) ShowResult(played.Solution);
            if (played.TableResult is { } table) ShowTable("Table", table);
            _macroView.Text = string.Join("\n", log);
            ShowTab(_macroView);
            Banner(error == null ? $"Played {name}" : $"{name} stopped at {error}");
        });
    }

    private void Stop()
    {
        if (_running == null) return;
        _running.Cancel();
        _running = null;
        // The calculation may still be using the session, so the user goes on with the one from before, which has the same plots.
        var before = _before;
        DropSession();
        _session = before;
        Banner("Stopped.");
    }

    private void SolveCurrent(Action? afterwards = null)
        => WithSession("Solving", session => session.Solve(), res => { ShowResult(res); if (afterwards != null) afterwards(); else ShowRequestedWindow(res); });

    private void ShowResult(LseExecutionResult res)
    {
        _lastResult = res;
        _formattedView.Text = string.Join("\n", res.FormattedEquations.Select((l, i) => $"{i + 1,3}.  {l}"));
        RenderResiduals(res);
        RenderUnitsReport(res);
        if (!res.Succeeded)
        {
            string state = res.NeedsTable is { } table ? $"This model is solved with its table {table}: press F3" : res.ParseSucceeded ? "Not solved" : "Syntax error";
            Banner(res.NeedsTable != null ? state + "." : $"{state}: {res.FailureMessage}");
            _solutionView.Text = $"{(res.NeedsTable != null ? state + ". Without the table:" : state.ToUpperInvariant())}\n\n{Wrap(res.FailureMessage ?? "", 90)}";
            _arraysView.Text = "";
            ShowTab(_solutionView);
            if (!_full) _editor.SetFocus();
            return;
        }

        string units = res.UnitReport?.IsConsistent == false ? $"{res.UnitReport.Issues.Count} unit problem(s), F8" : "units consistent";
        if (_doc.Diagram != null) units += " | Ctrl+D Diagram";
        Banner($"Solved in {res.ElapsedMs:F0} ms | {res.UnitSystem} | largest residual {res.SolveReport?.MaxResidual ?? 0:E1} | {units}");

        ShowSolution(res);
        _arraysView.Text = TextGrid.Arrays(res.Store) is { Length: > 0 } arrays ? arrays : "This model has no arrays.";

        if (res.IntegralTable.Count > 0)
            _tableView.Text = "Integral Table\n\n" + TextGrid.Of(res.IntegralTable);
        RenderPlots(res, null);
    }

    private static string Wrap(string text, int width)
        => string.Join("\n", text.Split('\n').SelectMany(line => TextFormatter.WordWrap(line, width).Select(w => w.ToString())));

    private void RenderResiduals(LseExecutionResult res)
    {
        var sb = new StringBuilder();
        if (res.SolveReport is { } report)
        {
            sb.AppendLine($"{report.BlockCount} blocks, largest {report.MaxBlockSize}, largest residual {report.MaxResidual:E2}\n");
            foreach (var e in report.Residuals) sb.AppendLine($"block {(e.BlockIndex >= 0 ? e.BlockIndex.ToString() : "0"),4}  residual {e.Residual,9:E1}  relative {e.RelativeResidual,8:E1}  units {res.UnitReport?.StatusOf(e.Line) ?? "",-2}  {e.Equation}");
            if (report.Blocks.Count > 0) sb.AppendLine("\nBlock  Size  Iterations   Residual  Variables");
            foreach (var b in report.Blocks) sb.AppendLine($"{b.BlockIndex,5} {b.Size,5} {b.Iterations,11} {b.MaxResidual,10:E1}  {string.Join(", ", b.Variables.Take(8))}{(b.Variables.Count > 8 ? ", ..." : "")}");
        }
        _blocksView.Text = sb.ToString();
    }

    private void CheckUnits() => SolveCurrent(() =>
    {
        ShowTab(_unitsView);
        if (_lastResult?.UnitReport is { } report)
            MessageBox.Query("Check Units", report.IsConsistent ? $"No unit problems in {report.EquationsChecked} equations." : $"{report.Issues.Count} unit problem(s); see the Units tab.", "OK");
    });

    private void SetSolver(SolverType type)
    {
        _solverType = type;
        Banner($"Solver: {type}");
    }

    private void UpdateGuesses()
    {
        if (_lastResult is not { Succeeded: true, Store: not null } solved) { Banner("Solve the model first (F2)."); return; }
        int count = 0;
        foreach (string name in solved.Store.GetAllVariableNames())
            if (double.IsFinite(solved.Store.GetVariable(name))) { InfoOf(name).SetGuess(solved.Store.GetVariable(name)); count++; }
        Banner($"{count} guess values replaced by the solution.");
    }

    private void ShowSolution(LseExecutionResult res)
    {
        var outside = res.BoundInputs.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        var display = DisplayDirectives.Of(res);
        if (!display.Hidden.Contains("Warnings")) foreach (string remark in res.Remarks) sb.AppendLine("! " + Wrap(remark, 100).Replace("\n", "\n  "));
        if (sb.Length > 0) sb.AppendLine();
        var looks = VariableLook.In(res, _doc);
        var keys = res.Store!.GetAllVariableNames().Select(n => (Name: n, Look: looks(n))).Where(k => k.Look.Key != null).OrderBy(k => k.Look.KeyOrder).ToList();
        foreach (var (name, look) in keys)
            sb.AppendLine($"KEY {name,-18} = {look.Value ?? TextGrid.Number(res.Store.GetVariable(name)),-14} {(res.Store.GetUnit(name) is { Length: > 0 } u ? "[" + u + "]" : ""),-14} {look.Key}");
        if (keys.Count > 0) sb.AppendLine();
        foreach (string v in res.Store.GetAllVariableNames().Where(n => (display.ArraysInSolution == true || !n.Contains('[')) && !looks(n).Hidden).OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
            sb.AppendLine($"{v,-22} = {looks(v).Value ?? TextGrid.Number(res.Store.GetVariable(v)),-14} {(res.Store.GetUnit(v) is { Length: > 0 } u ? "[" + u + "]" : ""),-14}{(looks(v).Alternate is { } other ? " = " + other : "")}{(outside.Contains(v) ? " not set by the equations" : "")}");
        foreach (var (name, text) in res.Store.GetAllStringVariables().OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"{name,-22} = '{text}'{(outside.Contains(name) ? "  not set by the equations" : "")}");
        _solutionView.Text = sb.ToString();
    }

    // ----- Variable Info -----

    private EesVariableInfo InfoOf(string name)
    {
        var info = _doc.Variables.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (info == null) _doc.Variables.Add(info = new EesVariableInfo { Name = name, Units = _lastResult?.Store?.GetUnit(name) ?? "" });
        return info;
    }

    private void ShowVariableInfo()
    {
        var names = (_lastResult?.Store?.GetAllVariableNames() ?? _doc.Variables.Select(v => v.Name)).OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance).ToList();
        if (names.Count == 0) { Banner("No variables yet: solve the model first (F2)."); return; }
        var directives = LibreSolvE.Core.Evaluation.VariableDirective.In(_lastResult?.Ast);
        string Row(string n) => InfoOf(n) is var v && v.Entries("-infinity", "infinity") is var e && LibreSolvE.Core.Evaluation.VariableDirective.For(n, directives) is var told
            ? $"{n,-20} {told?.Guess ?? e.Guess,12} {told?.Lower ?? e.Lower,12} {told?.Upper ?? e.Upper,12}  {(told?.Units != null ? _lastResult?.Store?.GetUnit(n) : v.Units),-10} {told?.Display ?? v.Display,-6}{(told != null ? "  $VarInfo" : "")}" : "";
        var dialog = new Dialog("Variable Information", 84, 22);
        dialog.Add(new Label($"{"Variable",-20} {"Guess",12} {"Lower",12} {"Upper",12}  {"Units",-10} Format") { X = 1, Y = 0 });
        var list = new ListView(names.Select(Row).ToList()) { X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(2) };
        list.OpenSelectedItem += e =>
        {
            var info = InfoOf(names[e.Item]);
            var now = info.Entries("-infinity", "infinity");
            // What a $VarInfo line says counts and is changed in the equations, so it is not offered here.
            var told = LibreSolvE.Core.Evaluation.VariableDirective.For(info.Name, directives);
            const string KeyField = "Key variable: comment, - for none";
            var fields = new[] { ("Guess", now.Guess, told?.Guess), ("Lower", now.Lower, told?.Lower), ("Upper", now.Upper, told?.Upper), ("Units", info.Units, told?.Units), ("Format (F2 N5 E3 G4 T1 D1 H)", info.Display, told?.Display), (KeyField, info.KeyOrder > 0 ? info.KeyComment : "-", told?.Key) };
            var open = fields.Where(f => f.Item3 == null).Select(f => (f.Item1, f.Item2)).ToArray();
            if (open.Length == 0) { MessageBox.Query("Variable Information", $"A $VarInfo line in the equations sets everything about {info.Name}.", "OK"); return; }
            Ask(info.Name, open, values =>
            {
                string Entry(string label, string kept) => Array.FindIndex(open, f => f.Item1 == label) is >= 0 and var i ? values[i] : kept;
                var undo = info.Remember();
                try
                {
                    info.SetEntries(Entry("Guess", now.Guess), Entry("Lower", now.Lower), Entry("Upper", now.Upper));
                    info.Display = Entry("Format (F2 N5 E3 G4 T1 D1 H)", info.Display);
                }
                catch (FormatException) { undo(); throw; }
                info.Units = Entry("Units", info.Units);
                if (told?.Key == null)
                {
                    string key = Entry(KeyField, "").Trim();
                    // The comment stays for when it is a key variable again, as in EES.
                    if (key == "-") info.KeyOrder = 0;
                    else (info.KeyOrder, info.KeyComment) = (info.KeyOrder > 0 ? info.KeyOrder : _doc.Variables.Max(v => v.KeyOrder) + 1, key);
                }
                _variablesChanged = true;
                if (_lastResult is { Succeeded: true } solved) ShowSolution(solved);
            });
            list.SetSource(names.Select(Row).ToList());
            list.SelectedItem = e.Item;
        };
        dialog.Add(list);
        Button open = new("_Open .VAR..."), save = new("_Save .VAR...");
        open.Clicked += () => { OpenVariables(names); list.SetSource(names.Select(Row).ToList()); };
        save.Clicked += () => SaveVariables(names);
        dialog.AddButton(open);
        dialog.AddButton(save);
        var close = new Button("Close", true);
        close.Clicked += () => Application.RequestStop();
        dialog.AddButton(close);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
    }

    private static double Parse(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : throw new FormatException($"'{text}' is not a number.");

    /// <summary>A dialog with one field per line; stays open while <paramref name="accept"/> rejects the entries.</summary>
    private static void Ask(string title, (string Label, string Value)[] fields, Action<string[]> accept)
    {
        int labels = fields.Max(f => f.Label.Length) + 4;
        string[] values = fields.Select(f => f.Value).ToArray();
        while (true)
        {
            // A dialog can run only once, so asking again after a wrong entry needs a new one.
            var dialog = new Dialog(title, 76, fields.Length + 6);
            var inputs = values.Select((v, i) => new TextField(v) { X = labels, Y = i + 1, Width = Dim.Fill(2) }).ToArray();
            for (int i = 0; i < fields.Length; i++) dialog.Add(new Label(fields[i].Label + ":") { X = 2, Y = i + 1 }, inputs[i]);
            foreach (var input in inputs) input.Enter += _ => input.SelectAll(); // typing replaces what is there
            string[]? answer = null;
            var ok = new Button("OK", true);
            ok.Clicked += () => { answer = inputs.Select(f => f.Text.ToString()!.Trim()).ToArray(); Application.RequestStop(); };
            var cancel = new Button("Cancel");
            cancel.Clicked += () => Application.RequestStop();
            dialog.AddButton(ok);
            dialog.AddButton(cancel);
            Application.Run(dialog);
            if (answer == null) return;
            values = answer;
            try { accept(answer); return; }
            catch (FormatException ex) { MessageBox.ErrorQuery(title, Wrap(ex.Message, 60), "OK"); }
        }
    }

    // ----- Tables, Min/Max, uncertainty -----

    private void ShowStoredTables()
    {
        if (_doc.ParametricTables.Count > 0)
            _tableView.Text = string.Join("\n", _doc.ParametricTables.Select(t => $"{t.Name} (F3 solves it, Ctrl+T edits it)\n\n" + TextGrid.Of(t)));
    }

    private void OnTable(Action<EesParametricTable> run)
    {
        var tables = _doc.ParametricTables;
        if (tables.Count == 0) { MessageBox.Query("Parametric Table", "This model has no Parametric Table.\nF3 can still vary one variable.", "OK"); return; }
        int choice = tables.Count == 1 ? 0 : MessageBox.Query("Parametric Table", "Which table?", tables.Select(t => NStack.ustring.Make(t.Name)).ToArray());
        if (choice >= 0) run(tables[choice]);
    }

    private TableRunOptions _tableRuns = new();

    /// <summary>EES's Solve Table window: which runs, and how.</summary>
    private void SolveSomeRuns()
    {
        if (_doc.ParametricTables.Count == 0) { MessageBox.Query("Solve Table", "This model has no Parametric Table.", "OK"); return; }
        OnTable(table =>
        {
            Field first = Field.Typed("First run", "1"), last = Field.Typed("Last run", $"{table.Rows.Count}");
            Field guesses = Field.Tick("Update guess values", _tableRuns.UpdateGuesses), stop = Field.Tick("Stop if an error occurs", _tableRuns.StopAtError), backwards = Field.Tick("Solve in reverse order", _tableRuns.Backwards);
            Form($"Solve {table.Name}", "Solve", new[] { first, last, guesses, stop, backwards }, () =>
            {
                int a = Count(first.Text, "The first run", 1), b = Count(last.Text, "The last run", table.Rows.Count);
                if (a > b || b > table.Rows.Count) throw new FormatException($"The runs go from 1 to {table.Rows.Count}.");
                _tableRuns = new TableRunOptions(a, b, backwards.On, stop.On, guesses.On);
                WithSession($"Solving {table.Name}", session => session.SolveTable(table, _tableRuns), result =>
                {
                    ShowTable(table.Name, result);
                    Banner($"{table.Name}, runs {a} to {b}: {result.ConvergedRuns} of {b - a + 1} runs solved");
                });
                return true;
            });
        });
    }

    private void SolveTable()
    {
        if (_doc.ParametricTables.Count > 0)
            OnTable(table => WithSession($"Solving {table.Name}", session => session.SolveTable(table), result => ShowTable(table.Name, result)));
        else
            Ask("Vary a variable", new[] { ("Variable", ""), ("First value", ""), ("Last value", ""), ("Runs", "10") }, v =>
            {
                var sweep = new ParametricSweepSpec(v[0], Parse(v[1]), Parse(v[2]), (int)Math.Clamp(Parse(v[3]), 2, 10000));
                InBackground($"Varying {sweep.Variable}", (doc, options) => { var (source, full) = LseEngine.PrepareDocument(doc, ModelPath, options); return LseEngine.RunParametricSweep(source, sweep, full); },
                    result => ShowTable($"{sweep.Variable} varied", result));
            });
    }

    private void ShowTable(string title, ParametricTableResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved\n");
        sb.Append(TextGrid.Of(result));
        _tableView.Text = sb.ToString();
        RenderPlots(_lastResult, result);
        ShowTab(_tableView);
        Banner($"{title}: {result.ConvergedRuns} of {result.TotalRuns} runs solved");
        ShowRequestedWindow(result.Runs.LastOrDefault(r => r is { Succeeded: true }));
    }

    private void MinMax(bool inTable)
    {
        void Run(EesParametricTable? table) => Ask(table == null ? "Min/Max" : $"Min/Max Table: {table.Name}", new[] { ("Optimize", ""), ("Max or Min", "max"), ("Vary", ""), ("Sensitivity in %", "") }, v =>
        {
            var bounds = v[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(part =>
            {
                var sides = part.Split('=', 2);
                var range = sides.Length == 2 ? sides[1].Split("..", 2) : Array.Empty<string>();
                return range.Length == 2 ? (sides[0].Trim(), Parse(range[0].Trim()), Parse(range[1].Trim())) : throw new FormatException("Give each varied variable its limits, for example x=0..10, y=1..5.");
            }).ToList();
            if (v[0].Length == 0 || bounds.Count == 0) throw new FormatException("Name the variable to optimize and what to vary, for example x=0..10.");
            var spec = new OptimizationSpec(v[0], bounds, v[1].StartsWith("max", StringComparison.OrdinalIgnoreCase), SensitivityPercent: v[3].Length == 0 ? 0 : Parse(v[3].TrimEnd('%')));
            if (spec.SensitivityPercent is < 0 or > 100) throw new FormatException("The sensitivity is a part of the range from 0 to 100 percent.");
            if (table != null)
                WithSession("Min/Max Table", session => session.OptimizeTable(table, spec, 1, int.MaxValue), result => ShowTable($"{(spec.Maximize ? "Maximum" : "Minimum")} of {spec.ObjectiveVariable}", result));
            else
                WithSession("Min/Max", session => session.Optimize(spec), best =>
                {
                    if (best.Solution != null) ShowResult(best.Solution);
                    Message("Min/Max", best.Converged
                        ? $"{(best.IsMaximize ? "Maximum" : "Minimum")} {best.ObjectiveVariable} = {TextGrid.Number(best.OptimalObjective)}\nat {string.Join(", ", best.OptimalDecisionVariables.Select(d => $"{d.Key} = {TextGrid.Number(d.Value)}"))}\n{best.Evaluations} solutions" + (best.Sensitivity.Count == 0 ? "" : $"\n\nEach variable moved by {spec.SensitivityPercent:0.##} % of its range:\n{best.SensitivityText()}")
                        : Wrap(best.FailureMessage ?? "No optimum found.", 60));
                });
        });
        if (inTable) OnTable(Run);
        else Run(null);
    }

    private void Uncertainty(bool inTable)
    {
        void Run(EesParametricTable? table) => Ask(table == null ? "Uncertainty Propagation" : $"Uncertainty Table: {table.Name}", new[] { ("Calculated", _uncertain[0]), ("Uncertainties", _uncertain[1]) }, v =>
        {
            _uncertain = v;
            var targets = v[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var inputs = InputUncertainty.ParseList(v[1]);
            if (targets.Length == 0 || inputs.Count == 0) throw new FormatException("Name the calculated variables and the uncertain inputs, for example T=0.5, P=2%.");
            if (table != null)
                WithSession("Uncertainty Table", session => session.PropagateTable(table, targets, inputs, 1, int.MaxValue), result => ShowTable("Uncertainty", result));
            else
                WithSession("Uncertainty Propagation", session => session.Propagate(targets, inputs), results =>
                {
                    if (_session?.Solution is { } solved) ShowResult(solved);
                    Message("Uncertainty Propagation", string.Join("\n\n", results.Select(u => $"{u.TargetVariable} = {TextGrid.Number(u.NominalValue)} ± {u.TotalUncertainty:G4}\n" +
                        string.Join("\n", u.Contributions.Select(c => $"{c.InputVariable} = {TextGrid.Number(c.NominalValue)} ± {c.Uncertainty:G4}   derivative {c.Sensitivity:G4}   {c.PercentContribution:F1} %")))));
                });
        });
        if (inTable) OnTable(Run);
        else Run(null);
    }

    // ----- Search -----

    private TextSearch _search = new("");

    private void Find()
    {
        Field text = Field.Typed("Find what", _search.What), match = Field.Tick("Match case", _search.MatchCase), word = Field.Tick("Whole names only", _search.WholeWord);
        Form("Find", "Find Next", new[] { text, match, word }, () =>
        {
            _search = new TextSearch(text.Text, match.On, word.On);
            if (text.Text.Length > 0) FindNext();
            return true;
        });
    }

    private void FindNext() => FindOne(false);

    private void FindOne(bool backwards)
    {
        if (_search.What.Length == 0) { Find(); return; }
        // Places in the text and on its lines: a found text is on one line.
        string source = Source;
        string[] lines = source.Split('\n');
        int here = lines.Take(_editor.CurrentRow).Sum(l => l.Length + 1) + _editor.CurrentColumn;
        int before = Math.Max(0, _editor.SelectedText?.ToString() is { Length: > 0 } chosen && _search.IsAt(source, here - chosen.Length, here) ? here - chosen.Length : here);
        int at = _search.Around(source, Math.Min(before, source.Length), Math.Min(here, source.Length), backwards);
        if (at < 0) { Banner($"'{_search.What}' not found."); return; }
        int row = source.AsSpan(0, at).Count('\n'), column = at - (at == 0 ? 0 : source.LastIndexOf('\n', at - 1) + 1);
        ShowEquations();
        _editor.CursorPosition = new Point(column, row);
        _editor.SelectionStartRow = row;
        _editor.SelectionStartColumn = column;
        _editor.CursorPosition = new Point(column + _search.What.Length, row);
        Banner($"Line {row + 1}, {_search.Count(source)} in all");
    }

    private void GoToBookmark()
    {
        var bookmarks = Bookmarks.In(Source);
        if (bookmarks.Count == 0) { MessageBox.Query("Bookmarks", "The equations have no bookmarks.\nA line $Bookmark Name makes one.", "OK"); return; }
        var list = new ListView(bookmarks.Select(b => b.Name).ToList()) { Width = Dim.Fill(), Height = Dim.Fill(1) };
        var dialog = new Dialog("Go to Bookmark", 50, Math.Min(20, bookmarks.Count + 6));
        list.OpenSelectedItem += _ =>
        {
            Application.RequestStop();
            _editor.CursorPosition = new Point(0, bookmarks[list.SelectedItem].Line);
            _editor.TopRow = bookmarks[list.SelectedItem].Line;
            ShowEquations();
        };
        var cancel = new Button("Cancel");
        cancel.Clicked += () => Application.RequestStop();
        dialog.Add(list);
        dialog.AddButton(cancel);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
    }

    private void Replace()
    {
        Field text = Field.Typed("Find what", _search.What), with = Field.Typed("Replace with"), match = Field.Tick("Match case", _search.MatchCase), word = Field.Tick("Whole names only", _search.WholeWord);
        Form("Replace", "Replace All", new[] { text, with, match, word }, () =>
        {
            if (text.Text.Length == 0) return true;
            _search = new TextSearch(text.Text, match.On, word.On);
            int count = _search.Count(Source);
            if (count > 0) _editor.Text = _search.ReplaceAll(Source, with.Text);
            Banner($"{count} replaced.");
            return true;
        });
    }

    private void RenderUnitsReport(LseExecutionResult res)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Active $UnitSystem: {res.UnitSystem}" + (res.AutoUnitsApplied ? "  [AUTO-UNITS SI MODE]" : ""));
        if (res.UnitReport == null)
        {
            sb.AppendLine("No equations checked.");
        }
        else if (res.UnitReport.IsConsistent)
        {
            sb.AppendLine($"\n✓ PASS - All {res.UnitReport.EquationsChecked} equation(s) are dimensionally & scale consistent.");
        }
        else
        {
            sb.AppendLine($"\n⚠ {res.UnitReport.Issues.Count} dimensional/scale issue(s) found:");
            foreach (var iss in res.UnitReport.Issues)
            {
                sb.AppendLine($"  [{iss.Severity}] Line {iss.Line}: {iss.Message}");
                if (!string.IsNullOrEmpty(iss.Suggestion)) sb.AppendLine($"    Fix: {iss.Suggestion}");
            }
        }

        if (res.BuckinghamPiResults.Count > 0)
        {
            foreach (var pi in res.BuckinghamPiResults)
            {
                sb.AppendLine($"\n=== BUCKINGHAM PI THEOREM (n={pi.VariableCount}, r={pi.DimensionalRank} => p={pi.PiGroupCount}) ===");
                sb.AppendLine($"Active Dimensions : {string.Join(", ", pi.ActiveDimensions)}");
                sb.AppendLine($"Repeating Basis   : {string.Join(", ", pi.RepeatingVariables)}");
                sb.AppendLine($"Functional Form   : {pi.FunctionalRelation}");
                foreach (var g in pi.PiGroups)
                {
                    string name = g.RecognizedName != null ? $" [{g.RecognizedName}]" : "";
                    string val = g.NumericalValue.HasValue ? $" = {g.NumericalValue.Value:G8}" : "";
                    sb.AppendLine($"  {g.Symbol} = {g.UnicodeFormula}{val}{name}  (dim=1: {g.IsVerifiedDimensionless})");
                }
            }
        }
        if (res.Succeeded && res.Remarks.Any()) sb.Append("\nRemarks\n").AppendJoin("\n", res.Remarks.Select(r => "  " + Wrap(r, 100).Replace("\n", "\n  "))).AppendLine();
        _unitsView.Text = sb.ToString();
        _debugView.Text = ModelCheck.Report(res);
    }

    private ParametricTableResult? _plottedSweep;

    private void RenderPlots(LseExecutionResult? res, ParametricTableResult? sweep)
    {
        _plottedSweep = sweep;
        var sb = new StringBuilder();
        int columns = _plotView.Bounds.Width > 40 ? _plotView.Bounds.Width - 2 : 78, rows = Math.Clamp(columns * 3 / 10, 16, 40);
        // The plot windows that were saved in the .EES file, brought up to date.
        // Those that a macro made are among them.
        foreach (var (name, stored) in _session?.Plots.Select(p => (p.Name, p.Data)) ?? _doc.CurrentPlots(res, sweep).Select(p => ("", p)))
            sb.AppendLine(string.Join("  ", new[] { name.Length > 0 ? $"[{name}]" : "", PlotMarkup.Plain(stored.Settings.Title) }.Where(t => t.Length > 0))).AppendLine(BraillePlotter.Render(stored, columns));
        if (sweep != null && sweep.Rows.Count >= 2 && sweep.Columns.Count >= 2)
        {
            string xCol = sweep.SweepVariable;
            string yCol = sweep.Columns.First(c => !string.Equals(c, xCol, StringComparison.OrdinalIgnoreCase));
            var pd = new PlotData
            {
                Settings = new PlotSettings { Title = $"Parametric: {yCol} vs {xCol}", XLabel = xCol, YLabel = yCol },
                Series =
                {
                    new PlotSeries
                    {
                        Name = yCol,
                        XValues = sweep.Rows.Select(r => r.GetValueOrDefault(xCol, double.NaN)).ToList(),
                        YValues = sweep.Rows.Select(r => r.GetValueOrDefault(yCol, double.NaN)).ToList()
                    }
                }
            };
            sb.AppendLine(BraillePlotter.Render(pd, columns, rows));
        }
        if (res != null)
            foreach (PlotData field in PdePlots.Of(res))
                sb.AppendLine(BraillePlotter.Render(field, columns, rows));
        if (res != null && res.Plots.Count > 0)
        {
            foreach (var p in res.Plots)
                sb.AppendLine(BraillePlotter.Render(p, columns, rows));
        }
        else if (res != null && res.IntegralTable.Count >= 2)
        {
            var keys = res.IntegralTable.Keys.ToList();
            var pd = new PlotData
            {
                Settings = new PlotSettings { Title = $"{keys[1]} vs {keys[0]}", XLabel = keys[0], YLabel = keys[1] },
                Series = { new PlotSeries { Name = keys[1], XValues = res.IntegralTable[keys[0]], YValues = res.IntegralTable[keys[1]] } }
            };
            sb.AppendLine(BraillePlotter.Render(pd, columns, rows));
        }

        if (sb.Length == 0)
            sb.AppendLine("There is no plot yet.\nThe Plots menu (Alt+P) makes one from arrays and tables, or a chart of a fluid.\n{$PLOT t, y} among the equations draws one, and so does F3 for a table.");
        _plotView.Text = sb.ToString();
    }

    private void OpenFluidLookupDialog()
    {
        var d = new Dialog(" Fluid Property Lookup (70+ Fluids) ", 58, 13);
        var fField = new TextField("Water") { X = 16, Y = 1, Width = 36 };
        var a1Field = new TextField("T=500") { X = 16, Y = 3, Width = 36 };
        var a2Field = new TextField("P=8000") { X = 16, Y = 5, Width = 36 };
        d.Add(new Label("Fluid:") { X = 2, Y = 1 }, fField,
              new Label("State Arg 1:") { X = 2, Y = 3 }, a1Field,
              new Label("State Arg 2:") { X = 2, Y = 5 }, a2Field);

        var runBtn = new Button("Lookup", true);
        runBtn.Clicked += () =>
        {
            try
            {
                var us = _lastResult?.UnitSystem ?? new LibreSolvE.Core.Units.UnitSystemConfig();
                var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in new[] { a1Field.Text.ToString(), a2Field.Text.ToString() })
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    int eq = raw.IndexOf('=');
                    if (eq > 0 && double.TryParse(raw[(eq + 1)..].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                        named[raw[..eq].Trim()] = v;
                }
                var snap = ThermophysicalProperties.GetFullStateSnapshot(fField.Text.ToString()!.Trim(), named, us);
                string msg = $"{snap.Fluid} ({snap.Phase})\nT={snap.T:G7} {us.TemperatureUnit}, P={snap.P:G7} {us.PressureUnit}\nh={snap.H:G7}, u={snap.U:G7}, s={snap.S:G7}\nv={snap.V:G7}, rho={snap.Density:G7}\nCp={snap.Cp:G6}, Cv={snap.Cv:G6}, gamma={snap.IsentropicExponent:G5}, Z={snap.CompressibilityFactor:G5}\nmu={snap.Viscosity:E3}, k={snap.Conductivity:G5}, Pr={snap.Prandtl:G5}";
                Application.RequestStop();
                MessageBox.Query($" {snap.Fluid} State ", msg, "OK");
            }
            catch (Exception ex) { MessageBox.ErrorQuery("Property Error", ex.Message, "OK"); }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn); d.AddButton(cancelBtn);
        Application.Run(d);
    }

    private void OpenBuckinghamPiDialog()
    {
        var d = new Dialog(" Buckingham Pi Dimensional Analyzer ", 68, 12);
        var vField = new TextField("F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2]") { X = 14, Y = 1, Width = 48 };
        var rField = new TextField("rho, V, D") { X = 14, Y = 3, Width = 48 };
        d.Add(new Label("Variables:") { X = 2, Y = 1 }, vField,
              new Label("Repeating:") { X = 2, Y = 3 }, rField);

        var runBtn = new Button("Compute Pi", true);
        runBtn.Clicked += () =>
        {
            try
            {
                string repRaw = rField.Text.ToString() ?? "";
                var rep = string.IsNullOrWhiteSpace(repRaw) ? null : repRaw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var pi = LibreSolvE.Core.Units.BuckinghamPiEngine.AnalyzeFromSpec(vField.Text.ToString() ?? "", rep);
                var sb = new StringBuilder();
                sb.AppendLine($"n={pi.VariableCount}, r={pi.DimensionalRank} ({string.Join(",", pi.ActiveDimensions)}) => p={pi.PiGroupCount}");
                sb.AppendLine($"Repeating: {string.Join(", ", pi.RepeatingVariables)}");
                sb.AppendLine($"Relation:  {pi.FunctionalRelation}\n");
                foreach (var g in pi.PiGroups)
                    sb.AppendLine($"  {g.Symbol} = {g.UnicodeFormula}  [{g.RecognizedName ?? "-"}]");
                _unitsView.Text = sb.ToString();
                Application.RequestStop();
                MessageBox.Query(" Buckingham Pi Result ", sb.ToString(), "OK");
            }
            catch (Exception ex) { MessageBox.ErrorQuery("Buckingham Pi Error", ex.Message, "OK"); }
        };
        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();
        d.AddButton(runBtn); d.AddButton(cancelBtn);
        Application.Run(d);
    }

    /// <summary>A message with its lines aligned left; message boxes centre each line.</summary>
    private static void Message(string title, string text)
    {
        var lines = text.Split('\n');
        int width = lines.Max(l => l.Length);
        MessageBox.Query(title, string.Join("\n", lines.Select(l => l.PadRight(width))), "OK");
    }

    private void ShowHelp() => Message("LibreSolvE keys (as in EES)",
        "F1  Help                 F2  Solve\n" +
        "F3  Solve Table          F4  Min/Max\n" +
        "F5  Min/Max Table        F6  Uncertainty Propagation\n" +
        "F7  Uncertainty Table    F8  Check Units\n" +
        "F9  Variable Info        F10 Formatted Equations\n" +
        "F11 Residuals            F12 Find Next\n" +
        "Ctrl+E Equations         Ctrl+U Solution\n" +
        "Ctrl+Y Arrays            Ctrl+D Diagram\n" +
        "Ctrl+T Parametric Table  Ctrl+K Check/Format\n" +
        "Ctrl+1 Plots             Ctrl+L Full Height\n" +
        "Ctrl+W Warnings          Ctrl+B Debug (counts equations)\n" +
        "Ctrl+G Update Guesses    Ctrl+F Find, Ctrl+R Replace\n" +
        "Ctrl+N New  Ctrl+O Open  Ctrl+S Save  Ctrl+Q Quit\n" +
        "Esc stops a calculation; Alt opens the menus\n\n" +
        "Comments: { }, \" \" or //    Units: T = 50 [C]\n" +
        "h = Enthalpy(Water, T=T, P=P)");

    private void Banner(string text) => _banner.Text = " " + text.ReplaceLineEndings(" ");

    private static string BuildReferenceText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Pure-Managed Thermophysical Fluids & Materials ===");
        sb.AppendLine(string.Join(", ", ThermophysicalProperties.SupportedFluids));
        sb.AppendLine("\nExample Calls:");
        sb.AppendLine("  h = Enthalpy(Water, T=500, P=8000)");
        sb.AppendLine("  v = Volume(R134a, T=50, P=700)");
        sb.AppendLine("  w = HumRat(AirH2O, T=25, P=101.325, R=0.5)");
        sb.AppendLine("  T_sat = T_sat(Water, P=101.325)");
        sb.AppendLine("\n=== Built-in EES Functions ===");
        var reg = new FunctionRegistry();
        foreach (var grp in reg.GetAllFunctions().GroupBy(f => f.Category).OrderBy(g => g.Key))
            sb.AppendLine($"  {grp.Key,-12}: {string.Join(", ", grp.Select(f => f.Name).OrderBy(n => n))}");
        return sb.ToString();
    }

    private const string RankineTemplate = @"
{ Steam Rankine Power Cycle (IAPWS-95 water) }
$UnitSystem SI C kPa kJ mass

P_boiler = 8000 [kPa]
T_boiler = 500 [C]
P_cond = 10 [kPa]
eta_turb = 0.88
eta_pump = 0.85

h_1 = Enthalpy(Water, P=P_cond, x=0)
v_1 = Volume(Water, P=P_cond, x=0)
w_pump = v_1 * (P_boiler - P_cond) / eta_pump
h_2 = h_1 + w_pump

h_3 = Enthalpy(Water, T=T_boiler, P=P_boiler)
s_3 = Entropy(Water, T=T_boiler, P=P_boiler)
h_4s = Enthalpy(Water, P=P_cond, s=s_3)
w_turb = eta_turb * (h_3 - h_4s)
h_4 = h_3 - w_turb
x_4 = Quality(Water, P=P_cond, h=h_4)

eta_thermal = (w_turb - w_pump) / (h_3 - h_2)
";

    private const string R134aTemplate = @"
{ R134a Throttling Valve (EES Manual Ch. 1) }
$UnitSystem SI C kPa kJ mass
T1 = 50 [C]; P1 = 700 [kPa]; Vel1 = 15 [m/s]; A1 = 0.0110 [m^2]
P2 = 300 [kPa]; A2 = A1
m1 = A1 * Vel1 / v1; m2 = A2 * Vel2 / v2; m1 = m2
h1 + (Vel1^2 / 2) * CONVERT(m^2/s^2, kJ/kg) = h2 + (Vel2^2 / 2) * CONVERT(m^2/s^2, kJ/kg)
v1 = Volume(R134a, T=T1, P=P1); h1 = Enthalpy(R134a, T=T1, P=P1)
v2 = Volume(R134a, T=T2, P=P2); h2 = Enthalpy(R134a, T=T2, P=P2)
{$GUESS T2=45, Vel2=35}
";

    private const string FinPdeTemplate = @"
{ 1D Fin Heat Conduction PDE via DUPLICATE }
L = 0.1 [m]; k = 200 [W/m-K]; h_c = 50 [W/m^2-K]; P_p = 0.04 [m]; A_c = 0.0001 [m^2]
T_base = 100 [C]; T_inf = 25 [C]
N = 10; dx = L / (N - 1); m2 = h_c * P_p / (k * A_c)
T[1] = T_base
(T[N] - T[N-1]) / dx = 0
DUPLICATE i = 2, N-1
    (T[i-1] - 2*T[i] + T[i+1]) / dx^2 - m2 * (T[i] - T_inf) = 0
END
T_avg = SUM(T[1..N]) / N
";

    private const string LorenzTemplate = @"
{ Lorenz Chaotic Attractor (coupled ODEs) }
$IntegralAutoStep Vary=1 Min=100 Max=8000 Reduce=1e-5 Increase=1e-7
sigma = 10; rho = 28; beta = 8/3
dx_dt = sigma * (y - x)
dy_dt = x * (rho - z) - y
dz_dt = x * y - beta * z
x = 1 + Integral(dx_dt, t, 0, 20)
y = 1 + Integral(dy_dt, t, 0, 20)
z = 1 + Integral(dz_dt, t, 0, 20)
$IntegralTable t, x, y, z
{$PLOT x, z WITH TITLE ""Lorenz Attractor (X-Z)"" XLABEL ""X"" YLABEL ""Z""}
";

    private const string PsychroTemplate = @"
{ Psychrometrics Moist Air Analysis }
$UnitSystem SI C kPa kJ mass
P_atm = 101.325 [kPa]; T_db = 30 [C]; RH = 0.60
w = HumRat(AirH2O, T=T_db, P=P_atm, R=RH)
T_dp = DewPoint(AirH2O, T=T_db, P=P_atm, R=RH)
T_wb = WetBulb(AirH2O, T=T_db, P=P_atm, R=RH)
h_air = Enthalpy(AirH2O, T=T_db, P=P_atm, R=RH)
";
}
