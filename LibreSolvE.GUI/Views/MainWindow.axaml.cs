// LibreSolvE.GUI/Views/MainWindow.axaml.cs
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibreSolvE.GUI.ViewModels;
using System;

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

        // Tunnel-route EES function keys (F1-F12) & Escape so focused TextBoxes/RadioButtons
        // never swallow standard EES navigation shortcuts.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.F1: vm.ToggleShortcutsCommand.Execute(null); e.Handled = true; return;
                case Key.F2: vm.RunCommand.Execute(null); e.Handled = true; return;
                case Key.F3: vm.ShowParametricWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F4: vm.ShowOptimizeWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F5:
                case Key.F7: vm.CheckUnitsCommand.Execute(null); e.Handled = true; return;
                case Key.F6: vm.ShowBlocksResidualsWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F8: vm.ShowVariableInfoWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F9: vm.ShowSolutionWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F10: vm.ShowFormattedWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F11: vm.ShowArraysWindowCommand.Execute(null); e.Handled = true; return;
                case Key.F12: vm.ShowPlotsWindowCommand.Execute(null); e.Handled = true; return;
                case Key.Escape:
                    if (vm.ShowFindBar) { vm.ShowFindBar = false; e.Handled = true; return; }
                    if (vm.ShowShortcutsPanel) { vm.ShowShortcutsPanel = false; e.Handled = true; return; }
                    if (vm.ShowFuncInfoBuilder) { vm.ShowFuncInfoBuilder = false; e.Handled = true; return; }
                    if (vm.ShowUnitConverter) { vm.ShowUnitConverter = false; e.Handled = true; return; }
                    if (vm.ShowContourSetup) { vm.ShowContourSetup = false; e.Handled = true; return; }
                    return;
            }
        }
        else if (e.KeyModifiers == KeyModifiers.Control)
        {
            if (e.Key == Key.OemQuestion) // Ctrl+/
            {
                vm.ToggleCommentCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.I)
            {
                vm.ToggleFuncInfoCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.U)
            {
                vm.ToggleUnitConverterCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.K)
            {
                vm.CheckEquationsCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm)
            vm.SetWindow(this);
    }
}
