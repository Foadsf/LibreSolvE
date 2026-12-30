// LibreSolvE.GUI/Views/MainWindow.axaml.cs
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibreSolvE.GUI.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace LibreSolvE.GUI.Views;

public partial class MainWindow : Window
{
    /// <summary>For the designer and the XAML loader, which need a constructor without arguments.</summary>
    public MainWindow() : this(new MainWindowViewModel()) { }

    /// <summary>A view model opens and solves the model of the command line, so there must be only one.</summary>
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _floating = new FloatingPanes(this, viewModel, Panes.Children.OfType<WindowPane>());
        Editor.Names = viewModel.NamesFor;
        Editor.ContextFlyout = EditorCommands(viewModel);
        viewModel.InsertAtCaret = Insert;
        viewModel.TextbookLoaded = FillTextbookMenu;
        // The windows that ask for names have the caret where the first one belongs.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MainWindowViewModel.ActiveWindow) || viewModel.ActiveWindow is not ("MinMax" or "Uncertainty")) return;
            string key = viewModel.ActiveWindow;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Panes.Children.OfType<WindowPane>().First(p => p.Key == key).GetVisualDescendants().OfType<NameBox>().FirstOrDefault() is { IsEffectivelyVisible: true } first && string.IsNullOrEmpty(first.Text)) first.Focus();
            }, Avalonia.Threading.DispatcherPriority.Background);
        };
        viewModel.Show("Solution");

        // Ahead of the focused control: the editor would otherwise keep Ctrl+Y, Ctrl+E and others for itself.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        // In a narrow window the names stand without their pictures, so that they stay in one row.
        WindowTabs.SizeChanged += (_, e) => WindowTabs.Classes.Set("tight", e.NewSize.Width < 780);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, e) => { if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<TableGrid>(true) is { } cells) (_edited, _editedCells) = (null, cells); else if (e.Source is TextBox box) (_edited, _editedCells) = (box, null); }, RoutingStrategies.Bubble);
        Closing += OnClosing;
        Deactivated += (_, _) => _altGr = false;
        if (Program.InitialMacroPath is { } macro) Opened += (_, _) => (DataContext as MainWindowViewModel)?.PlayMacro(macro);
        else Opened += async (_, _) => { if (Program.InitialTextbookPath == null) await viewModel.OfferAutosavedAsync(); };
        Opened += async (_, _) => await viewModel.FindTextbookAsync(Program.InitialTextbookPath);
    }

    private readonly FloatingPanes _floating;
    private bool _mayClose;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_mayClose || DataContext is not MainWindowViewModel vm || !vm.HasUnsavedChanges) return;
        e.Cancel = true;
        if (!await vm.MayDiscardAsync()) return;
        _mayClose = true;
        Close();
    }

    /// <summary>The keys of EES's menus. Keep MainWindow.axaml's gestures and the F1 panel in step.</summary>
    private Action? CommandFor(MainWindowViewModel vm, Key key, KeyModifiers modifiers)
    {
        static Action Run(ICommand command) => () => command.Execute(null);
        const KeyModifiers ctrl = KeyModifiers.Control, ctrlShift = KeyModifiers.Control | KeyModifiers.Shift, ctrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
        return (modifiers, key) switch
        {
            (KeyModifiers.None, Key.F1) => Run(vm.ToggleShortcutsCommand),
            (KeyModifiers.None, Key.F2) => Run(vm.RunCommand),
            (KeyModifiers.None, Key.F3) => Run(vm.SolveTableCommand),
            (KeyModifiers.None, Key.F4) => Run(vm.MinMaxCommand),
            (KeyModifiers.None, Key.F5) => Run(vm.MinMaxTableCommand),
            (KeyModifiers.None, Key.F6) => Run(vm.UncertaintyCommand),
            (KeyModifiers.None, Key.F7) => Run(vm.UncertaintyTableCommand),
            (KeyModifiers.None, Key.F8) => Run(vm.CheckUnitsCommand),
            (KeyModifiers.None, Key.F9) => Run(vm.ShowVariableInfoWindowCommand),
            (KeyModifiers.None, Key.F10) => Run(vm.ShowFormattedWindowCommand),
            (KeyModifiers.None, Key.F11) => Run(vm.ShowBlocksResidualsWindowCommand),
            (KeyModifiers.None, Key.F12) => () => FindNext(vm),
            (KeyModifiers.Shift, Key.F12) => () => FindNext(vm, backwards: true),
            (KeyModifiers.Shift, Key.F3) => Run(vm.SolveSomeRunsCommand),
            (ctrl, Key.N) => Run(vm.NewCommand),
            (ctrl, Key.O) => Run(vm.OpenCommand),
            (ctrl, Key.S) => Run(vm.SaveCommand),
            (ctrlShift, Key.S) => Run(vm.SaveAsCommand),
            (ctrl, Key.P) => Run(vm.PrintCommand),
            (ctrl, Key.Q) => Close,
            (ctrlShift, Key.Z) => () => { if (!Editor.IsReadOnly) Editor.Redo(); },
            (ctrl, Key.F) => () => OpenFind(vm, FindBox),
            (ctrl, Key.R) => () => OpenFind(vm, ReplaceBox),
            (ctrl, Key.OemQuestion) or (ctrlShift, Key.OemOpenBrackets) => () => Editor.Comment('{', '}'),
            (ctrlShift, Key.OemQuotes) => () => Editor.Comment('"', '"'),
            (ctrl, Key.E) => () => Editor.Focus(),
            (ctrl, Key.U) => Run(vm.ShowSolutionWindowCommand),
            (ctrl, Key.Y) => Run(vm.ShowArraysWindowCommand),
            (ctrl, Key.I) => Run(vm.ShowIntegralWindowCommand),
            (ctrl, Key.D1) => Run(vm.ShowParametricWindowCommand),
            (ctrl, Key.T) => () => vm.ShowToolBar = !vm.ShowToolBar,
            (ctrl, Key.F11) => vm.ShowComputationalFlow,
            (ctrlAlt, Key.A) => vm.EditArray,
            (ctrl, Key.D) => Run(vm.ShowDiagramWindowCommand),
            (ctrlAlt, Key.D1) => Run(vm.ShowPlotsWindowCommand),
            (ctrlShift, Key.D1) or (ctrl, Key.L) => Run(vm.ShowLookupWindowCommand),
            (ctrl, Key.M) => Run(vm.MacroWindowCommand),
            (ctrl, Key.W) => () => vm.Show("Warnings"),
            (ctrl, Key.B) => () => vm.Show("Debug"),
            (ctrlShift, Key.C) when !CopiesWithHeadings => Run(vm.ShowCalculatorWindowCommand),
            (ctrlShift, Key.R) => Run(vm.ReportCommand),
            (ctrlShift, Key.V) => () => ShowVariable(vm),
            (ctrlShift, Key.U) => () => InsertUnits(vm),
            (ctrlShift, Key.H) => Editor.Highlight,
            (ctrlShift, Key.P) => () => vm.PrintText(Editor.SelectedText),
            (ctrlShift, Key.W) => () => _floating.Float(vm.ActiveWindow),
            (ctrl, Key.H) => () => (_editedCells ?? ParametricCells).Edit("CopyHeadings"),
            (ctrlAlt, Key.H) => () => ShowHelp(),
            (ctrlAlt, Key.T) => _floating.Tile,
            (ctrlAlt, Key.C) => _floating.Cascade,
            (ctrlAlt, Key.X) => () => vm.PlotCommand("New"),
            (ctrlAlt, Key.B) => () => vm.PlotCommand("NewBars"),
            (ctrlAlt, Key.Z) => () => vm.PlotCommand("NewSurface"),
            (ctrlAlt, Key.P) => () => vm.PlotCommand("NewPolar"),
            (ctrl, Key.G) => Run(vm.UpdateGuessesCommand),
            (ctrl, Key.K) => Run(vm.CheckEquationsCommand),
            (ctrlAlt, Key.F) => Run(vm.ToggleFuncInfoCommand),
            (ctrlAlt, Key.U) or (ctrlAlt, Key.S) => () => UnitSystemButton.Flyout?.ShowAt(UnitSystemButton),
            (ctrl, Key.OemPlus) or (ctrlShift, Key.OemPlus) or (ctrl, Key.Add) => Run(vm.ZoomInCommand),
            (ctrl, Key.OemMinus) or (ctrl, Key.Subtract) => Run(vm.ZoomOutCommand),
            (KeyModifiers.None, Key.Escape) => Dismiss(vm),
            _ => null
        };
    }

    /// <summary>Ctrl+Shift+C copies cells with their headings while a table has the focus.</summary>
    private bool CopiesWithHeadings => (FocusManager?.GetFocusedElement() as Avalonia.Visual)?.FindAncestorOfType<TableGrid>(true) != null;

    private Action? Dismiss(MainWindowViewModel vm)
    {
        if (Editor.IsChoosing) return null; // the list of names closes itself
        if (vm.IsSolving) return () => vm.StopCommand.Execute(null);
        if (vm.ShowFindBar) return () => { vm.ShowFindBar = false; Editor.Focus(); };
        if (vm.ShowShortcutsPanel) return () => vm.ShowShortcutsPanel = false;
        if (vm.ShowFuncInfoBuilder) return () => vm.ShowFuncInfoBuilder = false;
        if (vm.ShowUnitConverter) return () => vm.ShowUnitConverter = false;
        if (vm.ShowContourSetup) return () => vm.ShowContourSetup = false;
        return null;
    }

    /// <summary>
    /// A letter in an open menu belongs to that menu. Avalonia would look for it in the menu bar first, so that S in the File menu opens Search.
    /// </summary>
    private bool RunMenuLetter(KeyEventArgs e)
    {
        if (!MenuBar.IsOpen || e.KeyModifiers != KeyModifiers.None || e.Key is < Key.A or > Key.Z) return false;
        MenuItem? open = null;
        for (var items = MenuBar.Items; items.OfType<MenuItem>().FirstOrDefault(i => i.IsSubMenuOpen) is { } next; items = next.Items) open = next;
        if (open == null) return false;
        char letter = (char)('a' + (e.Key - Key.A));
        static char Of(MenuItem item) => item.Header is string h && h.IndexOf('_') is >= 0 and var at && at + 1 < h.Length ? char.ToLowerInvariant(h[at + 1]) : '\0';
        if (open.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsVisible && i.IsEffectivelyEnabled && Of(i) == letter) is not { } chosen) return true;
        if (chosen.ItemCount > 0)
        {
            open.SelectedItem = chosen;
            chosen.IsSubMenuOpen = true;
            chosen.SelectedIndex = 0;
            return true;
        }
        MenuBar.Close();
        chosen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return true;
    }

    /// <summary>Keys that the focused control knows better than the window: undo and duplicate in a drawing, redo in another text field, and letters typed with AltGr.</summary>
    private bool IsForControl(KeyEventArgs e)
    {
        bool control = e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift);
        var source = e.Source as Avalonia.Visual;
        if (control && e.Key is (Key.Z or Key.Y or Key.D) && source?.FindAncestorOfType<PlotSceneView>(true) is { Edited: not null }) return true;
        if (control && e.Key is (Key.Z or Key.Y) && source?.FindAncestorOfType<DiagramView>(true) is { IsEditing: true }) return true;
        if (e.Source is not TextBox box) return false;
        if (box != Editor && e.Key == Key.Z && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) return true;
        // Windows tells AltGr as Ctrl+Alt.
        return _altGr && OperatingSystem.IsWindows() && e.KeyModifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Alt);
    }

    private bool _altGr;

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.RightAlt) _altGr = true;
        if (IsForControl(e)) return;
        if (RunMenuLetter(e)) { e.Handled = true; return; }
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && FindBox.IsFocused) FindNext(vm);
        else if (CommandFor(vm, e.Key, e.KeyModifiers) is { } command)
        {
            _altWasForCommand = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            command();
        }
        else return;
        e.Handled = true;
    }

    private bool _altWasForCommand;

    /// <summary>Letting go of Alt goes to the menu bar, but not when Alt was part of a key such as Ctrl+Alt+T.</summary>
    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.RightAlt) _altGr = false;
        if (e.Key is not (Key.LeftAlt or Key.RightAlt) || !_altWasForCommand) return;
        _altWasForCommand = false;
        var focused = FocusManager?.GetFocusedElement() as Control;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            MenuBar.Close();
            if (focused is { IsEffectivelyVisible: true } && focused.FindAncestorOfType<Menu>(true) == null) focused.Focus();
        });
    }

    private static void OpenFind(MainWindowViewModel vm, TextBox box)
    {
        vm.ShowFindBar = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
    }

    private void OnFindNext(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) FindNext(vm);
    }

    public void FocusEquations() => Editor.Focus();

    /// <summary>The $Bookmark lines of the model, by name.</summary>
    private void OnSearchMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source != sender) return; // a submenu of it
        BookmarksMenu.Items.Clear();
        foreach (var (name, position, line) in Core.Session.Bookmarks.In(Editor.Text ?? ""))
        {
            var item = new MenuItem { Header = name.Replace("_", "__") };
            item.Click += (_, _) =>
            {
                Editor.Focus();
                Editor.CaretIndex = position;
                Editor.Reveal();
            };
            BookmarksMenu.Items.Add(item);
        }
        BookmarksMenu.IsEnabled = BookmarksMenu.Items.Count > 0;
    }

    private void OnFileMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source != sender || DataContext is not MainWindowViewModel vm) return;
        RecentMenu.Items.Clear();
        foreach (string path in vm.RecentFiles)
        {
            var item = new MenuItem { Header = System.IO.Path.GetFileName(path).Replace("_", "__") };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => vm.OpenRecent(path);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    /// <summary>The field that had the focus before the menu took it: the commands of the Edit menu are for that one.</summary>
    private TextBox? _edited;
    private TableGrid? _editedCells;

    private void OnTables(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        void Cells(TableGrid grid, bool shown, ICommand window, string what, Action run)
        {
            if (vm.IsSolving) return;
            window.Execute(null);
            grid.Commit();
            if (shown) run();
            else vm.Report($"There is no {what} table yet. Create one with New {what} Table in the Tables menu.");
        }
        void Parametric(Action run) => Cells(ParametricCells, vm.IsStoredTable, vm.ShowParametricWindowCommand, "Parametric", run);
        void Lookup(Action run) => Cells(LookupCells, vm.HasLookupTable, vm.ShowLookupWindowCommand, "Lookup", run);
        switch ((sender as Control)?.Tag)
        {
            case "NewParametric": vm.NewParametricTable(); break;
            case "AlterValues" when _editedCells == LookupCells && LookupCells.IsEffectivelyVisible: LookupCells.AlterValues(); break;
            case "AlterValues": Parametric(ParametricCells.AlterValues); break;
            case "RetrieveParametric": vm.RetrieveParametricTable(); break;
            case "StoreParametric": Parametric(vm.StoreParametricTable); break;
            case "InsertRuns": Parametric(ParametricCells.InsertRows); break;
            case "DeleteRuns": Parametric(ParametricCells.DeleteRows); break;
            case "InsertVars": Parametric(ParametricCells.InsertColumns); break;
            case "DeleteVars": Parametric(ParametricCells.DeleteColumns); break;
            case "DeleteParametric": Parametric(vm.DeleteParametricTable); break;
            case "NewLookup": vm.NewLookupTable(); break;
            case "InsertRows": Lookup(LookupCells.InsertRows); break;
            case "DeleteRows": Lookup(LookupCells.DeleteRows); break;
            case "InsertColumns": Lookup(LookupCells.InsertColumns); break;
            case "DeleteColumns": Lookup(LookupCells.DeleteColumns); break;
            case "DeleteLookup": Lookup(vm.DeleteLookupTable); break;
            case "ArrayEditor": vm.EditArray(); break;
            case "Purge": vm.PurgeUnusedVariables(); break;
            case "Flow": vm.ShowComputationalFlow(); break;
        }
    }

    /// <summary>EES's Textbook menu, to the right of Help. Names in it are not commands: an underscore in them is no key.</summary>
    private void FillTextbookMenu(Core.Session.Textbook book)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        TextbookMenu.Items.Clear();
        void Fill(ItemsControl menu, System.Collections.Generic.IReadOnlyList<Core.Session.TextbookEntry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry.IsLine) { menu.Items.Add(new Separator()); continue; }
                var item = new MenuItem { Header = entry.Name.Replace("_", "__") };
                Fill(item, entry.Entries);
                if (entry.File != null) item.Click += (_, _) => vm.OpenProblem(entry);
                menu.Items.Add(item);
                if (entry.Help is not { } help) continue;
                var about = new MenuItem { Header = "    About this problem", FontSize = 11.5 };
                about.Click += async (_, _) => await vm.OpenExplanationAsync(help);
                menu.Items.Add(about);
            }
        }
        Fill(TextbookMenu, book.Entries);
        if (book.About.Length == 0) return;
        TextbookMenu.Items.Add(new Separator());
        TextbookMenu.Items.Add(new MenuItem { Header = new TextBlock { Text = book.About, FontSize = 11.5 }, IsEnabled = false });
    }

    private void OnPlots(object? sender, RoutedEventArgs e) => (DataContext as MainWindowViewModel)?.PlotCommand((sender as Control)?.Tag as string ?? "");

    private static ScottPlotViewModel? PlotOf(object? sender) => (sender as Control)?.DataContext is ScottPlotViewModel { IsWindow: true } plot ? plot : null;

    /// <summary>The commands for one plot: with the right mouse button in EES, and on a button for the keyboard.</summary>
    private MenuFlyout CommandsFor(ScottPlotViewModel plot)
    {
        var menu = new MenuFlyout();
        foreach (var (header, command) in new[] { ("_Modify Plot...", "Modify"), ("Modify _Axes...", "Axes"), ("_Overlay Plot...", "Overlay"), ("Curve _Fit...", "Fit"), (plot.IsEdited ? "Done with _Texts and Drawings" : "Edit _Texts and Drawings", plot.IsEdited ? "Done" : "Items"), ("-", ""), ("_Rename...", "Rename"), ("D_uplicate", "Duplicate"), ("_Save as Picture...", "Save"), ("_Copy", "Copy"), ("Save _Template...", "SaveTemplate"), ("A_pply Template...", "ApplyTemplate"), ("-", ""), ("_Delete...", "DeleteOne") })
        {
            if (header == "-") { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => (DataContext as MainWindowViewModel)?.PlotCommand(command, plot.Window);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void OnPlotMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is Control button && PlotOf(sender) is { } plot) CommandsFor(plot).ShowAt(button);
    }

    /// <summary>A button of the tool bar above a plot whose items are edited.</summary>
    private void OnPlotItem(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command } button || PlotOf(sender) is not { } plot) return;
        if (command == "Done") { (DataContext as MainWindowViewModel)?.PlotCommand("Done", plot.Window); return; }
        button.FindAncestorOfType<DockPanel>()?.GetVisualDescendants().OfType<PlotSceneView>().FirstOrDefault()?.Command(command);
    }

    private void OnPlotContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control view || PlotOf(sender) is not { IsEdited: false } plot) return;
        CommandsFor(plot).ShowAt(view, true);
        e.Handled = true;
    }

    private void OnPlotDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not PlotSceneView view || PlotOf(sender) is not { IsEdited: false } plot) return;
        var axis = view.AxisAt(e.GetPosition(view));
        (DataContext as MainWindowViewModel)?.PlotCommand(axis == null ? "Modify" : "Axes", plot.Window, axis);
    }

    /// <summary>Brings a line of the equations to the front, selected.</summary>
    public void SelectLine(int line)
    {
        string text = Editor.Text ?? "";
        int start = 0;
        for (int i = 1; i < line && start >= 0; i++) start = text.IndexOf('\n', start) + 1 is > 0 and var next ? next : -1;
        if (start < 0) return;
        int end = text.IndexOf('\n', start);
        Activate();
        Editor.Focus();
        Editor.CaretIndex = start;
        (Editor.SelectionStart, Editor.SelectionEnd) = (start, end < 0 ? text.Length : end);
        Editor.Reveal();
    }

    private void OnEditMenuOpened(object? sender, RoutedEventArgs e)
    {
        var box = _edited ?? Editor;
        foreach (var item in ((MenuItem)sender!).Items.OfType<MenuItem>())
            item.IsEnabled = _editedCells != null ? item.Tag is not ("Undo" or "Redo") && (item.Tag is not "PasteSpecial" || _editedCells.Table is { NamesColumns: true }) : item.Tag switch
            {
                "PasteSpecial" => false,
                "Undo" => box.CanUndo,
                "Redo" => box.CanRedo,
                "Cut" or "Delete" => !box.IsReadOnly && box.SelectionStart != box.SelectionEnd,
                "Copy" => box.SelectionStart != box.SelectionEnd,
                "Paste" => !box.IsReadOnly,
                _ => true
            };
    }

    private void OnEditMenu(object? sender, RoutedEventArgs e)
    {
        if (_editedCells != null) { _editedCells.Edit((string)((Control)sender!).Tag!); return; }
        var box = _edited ?? Editor;
        box.Focus();
        switch ((sender as Control)?.Tag)
        {
            case "Undo" when !box.IsReadOnly: box.Undo(); break;
            case "Redo" when !box.IsReadOnly: box.Redo(); break;
            case "Cut": box.Cut(); break;
            case "Copy": box.Copy(); break;
            case "Paste": box.Paste(); break;
            case "Delete": box.SelectedText = ""; break;
            case "SelectAll": box.SelectAll(); break;
        }
    }

    private void OnShowUnitSystem(object? sender, RoutedEventArgs e) => UnitSystemButton.Flyout?.ShowAt(UnitSystemButton);

    private void OnShowConstants(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        new ConstantsWindow(vm.IsSI) { Insert = Insert }.Show(this);
    }

    private void OnShowEquations(object? sender, RoutedEventArgs e) => Editor.Focus();

    private void OnFindMenu(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) OpenFind(vm, FindBox);
    }

    /// <summary>Selects the next or the previous occurrence, starting again at the other end.</summary>
    private void FindNext(MainWindowViewModel vm, bool backwards = false)
    {
        if (string.IsNullOrEmpty(vm.FindText)) { OpenFind(vm, FindBox); return; }
        string text = Editor.Text ?? "";
        int start = Math.Min(Editor.SelectionStart, Editor.SelectionEnd), end = Math.Max(Editor.SelectionStart, Editor.SelectionEnd);
        int at = vm.Search.Around(text, Math.Clamp(start, 0, text.Length), Math.Clamp(end, 0, text.Length), backwards);
        if (at < 0) return;
        Editor.Focus();
        Editor.CaretIndex = at + vm.FindText.Length;
        Editor.SelectionStart = at;
        Editor.SelectionEnd = at + vm.FindText.Length;
        Editor.Reveal();
    }

    private void OnFindPrevious(object? sender, RoutedEventArgs e) { if (DataContext is MainWindowViewModel vm) FindNext(vm, backwards: true); }

    private void OnReplaceNext(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.MayEditEquations()) return;
        int start = Math.Min(Editor.SelectionStart, Editor.SelectionEnd), end = Math.Max(Editor.SelectionStart, Editor.SelectionEnd);
        if (vm.Search.IsAt(Editor.Text ?? "", start, end))
        {
            Editor.SelectedText = vm.ReplaceText ?? "";
            (Editor.SelectionStart, Editor.SelectionEnd) = (Editor.CaretIndex, Editor.CaretIndex);
        }
        FindNext(vm);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm)
            vm.SetWindow(this);
    }

    // ----- the equations -----

    /// <summary>The commands that EES has for the right mouse button in the Equations window.</summary>
    private MenuFlyout EditorCommands(MainWindowViewModel vm)
    {
        var menu = new MenuFlyout();
        var needSelection = new System.Collections.Generic.List<MenuItem>();
        MenuItem Add(string header, string keys, Action run, bool selection = false)
        {
            var item = new MenuItem { Header = header, InputGesture = keys.Length > 0 ? KeyGesture.Parse(keys) : null };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
            if (selection) needSelection.Add(item);
            return item;
        }
        Add("Comment { }", "Ctrl+Shift+OemOpenBrackets", () => Editor.Comment('{', '}'));
        Add("Comment \" \"", "Ctrl+Shift+OemQuotes", () => Editor.Comment('"', '"'));
        menu.Items.Add(new Separator());
        Add("Cut", "Ctrl+X", Editor.Cut, true);
        Add("Copy", "Ctrl+C", Editor.Copy, true);
        Add("Paste", "Ctrl+V", Editor.Paste);
        menu.Items.Add(new Separator());
        Add("Variable Info", "Ctrl+Shift+V", () => ShowVariable(vm));
        Add("Units List...", "Ctrl+Shift+U", () => InsertUnits(vm));
        Add("Function Info", "Ctrl+Alt+F", () => vm.ToggleFuncInfoCommand.Execute(null));
        Add("Show in Formatted Equations", "", () => ShowFormula(vm));
        menu.Items.Add(new Separator());
        Add("Highlight", "Ctrl+Shift+H", Editor.Highlight);
        Add("Remove Highlights", "", Editor.ClearHighlights);
        var guard = Add("Protected", "", () => vm.EquationsProtected = !vm.EquationsProtected);
        guard.ToggleType = MenuItemToggleType.CheckBox;
        menu.Items.Add(new Separator());
        Add("Print Selection...", "Ctrl+Shift+P", () => vm.PrintText(Editor.SelectedText), true);
        menu.Opening += (_, _) =>
        {
            needSelection.ForEach(i => i.IsEnabled = Editor.SelectionStart != Editor.SelectionEnd);
            guard.IsChecked = Editor.IsReadOnly;
        };
        return menu;
    }

    private void OnComment(object? sender, RoutedEventArgs e) => Editor.Comment('{', '}');

    /// <summary>Puts text where the caret is: on a line of its own when it is an equation.</summary>
    private void Insert(string text)
    {
        if (DataContext is MainWindowViewModel model && !model.MayEditEquations()) return;
        string all = Editor.Text ?? "";
        int at = Editor.CaretIndex, start = at == 0 ? 0 : all.LastIndexOf('\n', at - 1) + 1;
        bool equation = text.Contains('=') && !text.StartsWith('(') || text.StartsWith("CALL", StringComparison.OrdinalIgnoreCase) || text.Contains('\n');
        if (equation && all[start..at].Trim().Length > 0)
        {
            at = all.IndexOf('\n', at) is >= 0 and var end ? end : all.Length;
            if (at > 0 && all[at - 1] == '\r') at--;
            text = "\n" + text;
        }
        (Editor.SelectionStart, Editor.SelectionEnd) = (at, at);
        Editor.CaretIndex = at;
        Editor.SelectedText = text;
        Editor.Focus();
    }

    /// <summary>The name that the caret is in or beside.</summary>
    private string NameAtCaret()
    {
        string text = Editor.Text ?? "";
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '|' or '`' or '#';
        int from = Math.Min(Editor.CaretIndex, text.Length), to = from;
        if (from > 0 && text[from - 1] == '(') to = --from; // behind the bracket of a function
        while (from > 0 && Part(text[from - 1])) from--;
        while (to < text.Length && Part(text[to])) to++;
        return text[from..to];
    }

    private void ShowVariable(MainWindowViewModel vm)
    {
        string name = NameAtCaret();
        vm.Show("VariableInfo");
        int row = vm.VariableInfoRows.ToList().FindIndex(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || r.Name.StartsWith(name + "[", StringComparison.OrdinalIgnoreCase));
        if (row >= 0) Avalonia.Threading.Dispatcher.UIThread.Post(() => VariableInfoList.ScrollIntoView(row), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ShowFormula(MainWindowViewModel vm)
    {
        int line = Editor.CaretLine;
        vm.Show("Formatted");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => FormulasView.Choose(line), Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void InsertUnits(MainWindowViewModel vm)
    {
        if (await UnitsDialog.Ask(this) is { } unit) Insert($"[{unit}]");
    }

    private void OnGoToError(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { ErrorLine: > 0 } vm) SelectLine(vm.ErrorLine);
    }

    private void OnWarning(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is WarningRowItem { Line: > 0 } row) SelectLine(row.Line);
    }

    private void OnResidual(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ResidualRowItem { Line: > 0 } row) SelectLine(row.Line);
    }

    private static MenuItem Command(string header, Action run)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => run();
        return item;
    }

    private void Copy(string text) => _ = Clipboard?.SetTextAsync(text);

    /// <summary>The menu of a variable in the Solution window: its format and units, as a click on it has in EES.</summary>
    private void OnSolutionMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: VariableResultItem item } at || DataContext is not MainWindowViewModel vm) return;
        e.Handled = true;
        var row = vm.VariableInfoRows.FirstOrDefault(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        var items = new List<object>();
        if (row != null) items.Add(Command("Variable Info...", () => ShowRow(vm, row)));
        if (row is { DisplayIsTold: false } && item.Source != "String") items.Add(new MenuItem { Header = "Format", ItemsSource = TableGrid.Formats(row.DisplayShown, f => row.Display = f).ToList() });
        if (row != null && item.IsKey && (row.KeyIsTold || row.KeyOrder > 0))
        {
            if (row.KeyIsTold) items.Add(new MenuItem { Header = "Key Variable (set by $VarInfo)", IsEnabled = false });
            else
            {
                items.Add(Command("Comment...", async () => { if (await SmallDialog.Ask(this, $"Comment on {row.Name}", ("Comment", row.KeyComment)) is { } said) row.KeyComment = said[0].Trim(); }));
                items.Add(Command("Move Up", () => vm.MoveKey(row, -1)));
                items.Add(Command("Move Down", () => vm.MoveKey(row, 1)));
                items.Add(Command("Remove from Key Variables", () => vm.SetKey(row, false)));
            }
        }
        else if (row != null) items.Add(Command("Add to Key Variables", () => vm.SetKey(row, true)));
        if (vm.SolutionVM.HiddenCount > 0) items.Add(Command($"Show Hidden Variables ({vm.SolutionVM.HiddenCount})", vm.ShowHiddenVariables));
        if (items.Count > 0) items.Add(new Separator());
        items.Add(Command("Find in Equations", () => { OpenFind(vm, FindBox); vm.FindText = item.Name; FindNext(vm); }));
        items.Add(Command("Copy", () => Copy($"{item.Name} = {item.ValueFormatted}{(item.Units == "-" ? "" : " " + item.Units)}")));
        items.Add(Command("Copy Value", () => Copy(item.Source == "String" ? item.ValueFormatted.Trim('\'') : item.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
        items.Add(Command("Copy All as CSV", () => vm.CopySolutionCsvCommand.Execute(null)));
        new ContextMenu { ItemsSource = items }.Open(at);
    }

    private void ShowRow(MainWindowViewModel vm, VariableInfoRowItem row)
    {
        vm.Show("VariableInfo");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => VariableInfoList.ScrollIntoView(vm.VariableInfoRows.IndexOf(row)), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnFormatMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: VariableInfoRowItem row } at) new ContextMenu { ItemsSource = TableGrid.Formats(row.DisplayShown, f => row.Display = f).ToList() }.Open(at);
    }

    /// <summary>Puts $CheckUnits lines around an equation, or takes them away, and solves again.</summary>
    private void CheckUnitsOf(MainWindowViewModel vm, int line, bool on)
    {
        string text = Editor.Text ?? "", changed = Core.Session.UnitCheckLines.Set(text, line, on);
        if (!vm.MayEditEquations()) return;
        if (changed == text || text.Contains("$Include", StringComparison.OrdinalIgnoreCase)) { vm.StatusText = "Put $CheckUnits Off and $CheckUnits On around the equation"; return; }
        Editor.Replace(changed);
        vm.CheckUnitsCommand.Execute(null);
    }

    private void OnResidualMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: ResidualRowItem row } at || DataContext is not MainWindowViewModel vm) return;
        e.Handled = true;
        var go = Command("Jump to Equation", () => SelectLine(row.Line));
        go.IsEnabled = row.Line > 0;
        var units = Command(row.Units == "X" ? "Enable Unit Checking" : "Disable Unit Checking", () => CheckUnitsOf(vm, row.Line, row.Units == "X"));
        units.IsEnabled = row.Line > 0 && row.Units.Length > 0;
        new ContextMenu
        {
            ItemsSource = new object[]
            {
                go, Command("Check Units", () => vm.CheckUnitsCommand.Execute(null)), units, new Separator(),
                Command("Copy Equation", () => Copy(row.Equation)),
                Command("Copy All", () => Copy("Line\tBlock\tResidual\tRelative\tEquation\n" + string.Join('\n', vm.ResidualRows.Select(r => $"{r.Line}\t{r.BlockLabel}\t{r.Residual}\t{r.RelResidual}\t{r.Equation}"))))
            }
        }.Open(at);
    }

    /// <summary>A line of the Debug window that names a line of the equations goes there.</summary>
    private void OnDebugDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not TextBox { Text: { } text } box) return;
        int at = Math.Min(box.CaretIndex, text.Length), start = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1, end = text.IndexOf('\n', at) is >= 0 and var next ? next : text.Length;
        if (System.Text.RegularExpressions.Regex.Match(text[start..end], @"\bline\s+(\d+)") is { Success: true } m) SelectLine(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    // ----- Formatted Equations -----

    private void OnFormulas(object? sender, RoutedEventArgs e) => FormulaCommand((sender as Control)?.Tag as string ?? "", FormulasView.Chosen);

    private async void FormulaCommand(string command, Core.Formatting.MathLine? line)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        switch (command)
        {
            case "Jump" when line != null: SelectLine(line.Line); break;
            case "Latex": await vm.CopyLatexAsync(line?.Entry.Formula); break;
            case "Picture": await vm.SaveFormulasAsync(FormulasView, line); break;
        }
    }

    private void OnFormulaDoubleTapped(object? sender, TappedEventArgs e) => FormulaCommand("Jump", FormulasView.LineAt(e.GetPosition(FormulasView)));

    private void OnFormulaContext(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var line = e.TryGetPosition(FormulasView, out var place) ? FormulasView.LineAt(place) : FormulasView.Chosen;
        var menu = new MenuFlyout();
        void Add(string header, Action run, bool on = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = on };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add("Jump to Equation Window", () => FormulaCommand("Jump", line), line != null);
        menu.Items.Add(new Separator());
        Add(vm.FormulaNotes ? "Hide Comments" : "Display Comments", () => vm.FormulaNotes = !vm.FormulaNotes);
        Add(vm.FormulaUnits ? "Hide Units of Constants" : "Display Units of Constants", () => vm.FormulaUnits = !vm.FormulaUnits);
        menu.Items.Add(new Separator());
        Add("Copy Equation as LaTeX", () => FormulaCommand("Latex", line), line?.Entry.Formula != null);
        Add("Copy All as LaTeX", () => FormulaCommand("Latex", null));
        Add("Save Equation as Picture...", () => FormulaCommand("Picture", line), line != null);
        Add("Save All as Picture...", () => FormulaCommand("Picture", null));
        menu.ShowAt(FormulasView, true);
        e.Handled = true;
    }

    // ----- windows -----

    private void OnFloat(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) _floating.Float(vm.ActiveWindow);
    }

    private void OnTile(object? sender, RoutedEventArgs e) => _floating.Tile();
    private void OnCascade(object? sender, RoutedEventArgs e) => _floating.Cascade();
    private void OnHelp(object? sender, RoutedEventArgs e) => ShowHelp();
    private void OnLibraryHelp(object? sender, RoutedEventArgs e) => ShowHelp(LibreSolvE.Core.Session.HelpTopics.ExternalLibraries);
    private void OnWeb(object? sender, RoutedEventArgs e) { if (sender is Control { Tag: string page }) HelpWindow.Open(page); }
    private void OnAbout(object? sender, RoutedEventArgs e) => HelpWindow.About(this);

    private HelpWindow? _help;
    private void ShowHelp(string? word = null)
    {
        if (_help == null)
        {
            _help = new HelpWindow { Icon = Icon };
            _help.Closed += (_, _) => _help = null;
            _help.Insert = text => { Activate(); Insert(text); };
            _help.Show(this);
        }
        _help.Load((DataContext as MainWindowViewModel)?.ModelFolder);
        _help.Search(word ?? NameAtCaret());
        _help.Activate();
    }

    /// <summary>The keys of the menus work in a window that stands on its own as well.</summary>
    internal void OnFloatingKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || e.Key == Key.Escape || e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && e.Key is < Key.F1 or > Key.F12) return;
        if (CommandFor(vm, e.Key, e.KeyModifiers) is not { } command) return;
        command();
        e.Handled = true;
    }
}
