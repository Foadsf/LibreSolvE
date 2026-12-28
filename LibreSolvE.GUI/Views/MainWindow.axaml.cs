// LibreSolvE.GUI/Views/MainWindow.axaml.cs
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibreSolvE.GUI.ViewModels;
using System;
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
        viewModel.SetWindow(this);

        // Ahead of the focused control: the editor would otherwise keep Ctrl+Y, Ctrl+E and others for itself.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) => { if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<TableGrid>(true) is { } cells) (_edited, _editedCells) = (null, cells); else if (e.Source is TextBox box) (_edited, _editedCells) = (box, null); }, RoutingStrategies.Bubble);
        Closing += OnClosing;
        if (Program.InitialMacroPath is { } macro) Opened += (_, _) => (DataContext as MainWindowViewModel)?.PlayMacro(macro);
        else Opened += async (_, _) => await viewModel.OfferAutosavedAsync();
    }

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
            (ctrl, Key.N) => Run(vm.NewCommand),
            (ctrl, Key.O) => Run(vm.OpenCommand),
            (ctrl, Key.S) => Run(vm.SaveCommand),
            (ctrlShift, Key.S) => Run(vm.SaveAsCommand),
            (ctrl, Key.P) => Run(vm.PrintCommand),
            (ctrl, Key.Q) => Close,
            (ctrlShift, Key.Z) => Editor.Redo,
            (ctrl, Key.F) => () => OpenFind(vm, FindBox),
            (ctrl, Key.R) => () => OpenFind(vm, ReplaceBox),
            (ctrl, Key.OemQuestion) => Run(vm.ToggleCommentCommand),
            (ctrl, Key.E) => () => Editor.Focus(),
            (ctrl, Key.U) => Run(vm.ShowSolutionWindowCommand),
            (ctrl, Key.Y) => Run(vm.ShowArraysWindowCommand),
            (ctrl, Key.I) => Run(vm.ShowIntegralWindowCommand),
            (ctrl, Key.T) => Run(vm.ShowParametricWindowCommand),
            (ctrl, Key.F11) => vm.ShowComputationalFlow,
            (ctrlAlt, Key.A) => vm.EditArray,
            (ctrl, Key.D) => Run(vm.ShowDiagramWindowCommand),
            (ctrl, Key.D1) => Run(vm.ShowPlotsWindowCommand),
            (ctrlShift, Key.D1) => Run(vm.ShowLookupWindowCommand),
            (ctrl, Key.G) => Run(vm.UpdateGuessesCommand),
            (ctrl, Key.K) => Run(vm.CheckEquationsCommand),
            (ctrlAlt, Key.F) => Run(vm.ToggleFuncInfoCommand),
            (ctrlAlt, Key.U) or (ctrlAlt, Key.S) => () => UnitSystemButton.Flyout?.ShowAt(UnitSystemButton),
            (ctrl, Key.OemPlus) or (ctrl, Key.Add) => Run(vm.ZoomInCommand),
            (ctrl, Key.OemMinus) or (ctrl, Key.Subtract) => Run(vm.ZoomOutCommand),
            (KeyModifiers.None, Key.Escape) => Dismiss(vm),
            _ => null
        };
    }

    private Action? Dismiss(MainWindowViewModel vm)
    {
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

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (RunMenuLetter(e)) { e.Handled = true; return; }
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && FindBox.IsFocused) FindNext(vm);
        else if (CommandFor(vm, e.Key, e.KeyModifiers) is { } command) command();
        else return;
        e.Handled = true;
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
                Editor.ScrollToLine(line);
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

    private void OnPlots(object? sender, RoutedEventArgs e) => (DataContext as MainWindowViewModel)?.PlotCommand((sender as Control)?.Tag as string ?? "");

    private static ScottPlotViewModel? PlotOf(object? sender) => (sender as Control)?.DataContext is ScottPlotViewModel { IsWindow: true } plot ? plot : null;

    /// <summary>The commands for one plot: with the right mouse button in EES, and on a button for the keyboard.</summary>
    private MenuFlyout CommandsFor(ScottPlotViewModel plot)
    {
        var menu = new MenuFlyout();
        foreach (var (header, command) in new[] { ("_Modify Plot...", "Modify"), ("Modify _Axes...", "Axes"), ("_Overlay Plot...", "Overlay"), ("Curve _Fit...", "Fit"), ("-", ""), ("_Rename...", "Rename"), ("D_uplicate", "Duplicate"), ("_Save as Picture...", "Save"), ("_Copy", "Copy"), ("-", ""), ("_Delete...", "DeleteOne") })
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

    private void OnPlotContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control view || PlotOf(sender) is not { } plot) return;
        CommandsFor(plot).ShowAt(view, true);
        e.Handled = true;
    }

    private void OnPlotDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not PlotSceneView view || PlotOf(sender) is not { } plot) return;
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
        Editor.ScrollToLine(line - 1);
    }

    private void OnEditMenuOpened(object? sender, RoutedEventArgs e)
    {
        var box = _edited ?? Editor;
        foreach (var item in ((MenuItem)sender!).Items.OfType<MenuItem>())
            item.IsEnabled = _editedCells != null ? item.Tag is not ("Undo" or "Redo") : item.Tag switch
            {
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
        if (_editedCells != null) { _editedCells.Edit((string)((MenuItem)sender!).Tag!); return; }
        var box = _edited ?? Editor;
        box.Focus();
        switch ((sender as MenuItem)?.Tag)
        {
            case "Undo": box.Undo(); break;
            case "Redo": box.Redo(); break;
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
        new Window
        {
            Title = "Constants",
            Width = 860,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox { Text = vm.ConstantsText(), IsReadOnly = true, AcceptsReturn = true, FontFamily = Editor.FontFamily, FontSize = 12, BorderThickness = new Avalonia.Thickness(0) }
        }.Show(this);
    }

    private void OnShowEquations(object? sender, RoutedEventArgs e) => Editor.Focus();

    private void OnFindMenu(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) OpenFind(vm, FindBox);
    }

    /// <summary>Selects the next occurrence after the caret, starting again at the top.</summary>
    private void FindNext(MainWindowViewModel vm)
    {
        if (string.IsNullOrEmpty(vm.FindText)) { OpenFind(vm, FindBox); return; }
        string text = Editor.Text ?? "";
        int from = Math.Clamp(Math.Max(Editor.SelectionStart, Editor.SelectionEnd), 0, text.Length);
        int at = text.IndexOf(vm.FindText, from, StringComparison.OrdinalIgnoreCase);
        if (at < 0) at = text.IndexOf(vm.FindText, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return;
        Editor.Focus();
        Editor.CaretIndex = at + vm.FindText.Length;
        Editor.SelectionStart = at;
        Editor.SelectionEnd = at + vm.FindText.Length;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm)
            vm.SetWindow(this);
    }
}
