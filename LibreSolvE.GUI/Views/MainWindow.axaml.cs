// LibreSolvE.GUI/Views/MainWindow.axaml.cs
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibreSolvE.GUI.ViewModels;
using System;
using System.Windows.Input;

namespace LibreSolvE.GUI.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        if (DataContext == null)
            DataContext = new MainWindowViewModel();
        if (DataContext is MainWindowViewModel vm)
            vm.SetWindow(this);

        // Ahead of the focused control: the editor would otherwise keep Ctrl+Y, Ctrl+E and others for itself.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Closing += OnClosing;
        if (Program.InitialMacroPath is { } macro) Opened += (_, _) => (DataContext as MainWindowViewModel)?.PlayMacro(macro);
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

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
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
