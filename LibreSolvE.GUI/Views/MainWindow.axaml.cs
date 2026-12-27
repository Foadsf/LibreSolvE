// LibreSolvE.GUI/Views/MainWindow.axaml.cs
using Avalonia.Controls;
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
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm)
            vm.SetWindow(this);
    }
}
