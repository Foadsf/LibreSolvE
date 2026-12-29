using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using LibreSolvE.GUI.ViewModels;

namespace LibreSolvE.GUI.Views;

/// <summary>The place of one window of the model in the main window. What is in it can also stand in a window of its own, as in EES.</summary>
public sealed class WindowPane : Decorator
{
    public string Key { get; set; } = "";
}

/// <summary>Takes panes out of the main window, puts them back, and arranges them on the screen.</summary>
public sealed class FloatingPanes
{
    private readonly Window _main;
    private readonly MainWindowViewModel _model;
    private readonly Dictionary<string, WindowPane> _panes;
    private readonly Dictionary<string, Window> _open = new();

    public FloatingPanes(Window main, MainWindowViewModel model, IEnumerable<WindowPane> panes)
    {
        (_main, _model, _panes) = (main, model, panes.ToDictionary(p => p.Key));
        model.RaiseFloating = Raise;
        main.Closed += (_, _) => { foreach (Window window in _open.Values.ToList()) window.Close(); };
    }

    private bool Raise(string key)
    {
        if (!_open.TryGetValue(key, out Window? window)) return false;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        return true;
    }

    public void Float(string key)
    {
        if (Raise(key) || !_panes.TryGetValue(key, out WindowPane? pane) || pane.Child is not { } content) return;
        ModelWindow model = _model.ModelWindows.First(w => w.Key == key);
        pane.Child = null;
        var window = new Window
        {
            Title = $"{model.Name} - {System.IO.Path.GetFileName(_model.WindowTitle)}", Width = 720, Height = 560, MinWidth = 300, MinHeight = 200, Icon = _main.Icon, DataContext = _model,
            Content = new Border { Padding = new Thickness(12), Child = content }, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Bind(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, window.GetResourceObservable("SurfaceBg"));
        foreach (var style in _main.Styles) window.Styles.Add(style is Avalonia.Styling.Style s ? Copy(s) : style);
        window.KeyDown += (sender, e) => { if (!e.Handled && e.Key == Avalonia.Input.Key.Escape) { ((Window)sender!).Close(); e.Handled = true; } };
        if (_main is MainWindow main) window.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, main.OnFloatingKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        window.Closed += (_, _) =>
        {
            ((Border)window.Content!).Child = null;
            pane.Child = content;
            _open.Remove(key);
            model.IsFloating = false;
        };
        _open[key] = window;
        model.IsFloating = true;
        if (_model.ActiveWindow == key) _model.Show(_model.ModelWindows.FirstOrDefault(w => w.Always && !w.IsFloating)?.Key ?? "Debug");
        window.Show(_main);
        if (key == "Formatted") _model.FormulaNotes = _model.FormulaNotes;
    }

    // A style belongs to one owner, so the window gets one with the same setters.
    private static Avalonia.Styling.Style Copy(Avalonia.Styling.Style style)
    {
        var copy = new Avalonia.Styling.Style { Selector = style.Selector };
        foreach (var setter in style.Setters) copy.Setters.Add(setter);
        return copy;
    }

    /// <summary>Lays the windows out side by side on the screen, the main window first.</summary>
    public void Tile()
    {
        // As in EES, where every window is one already: the one in front goes beside the equations.
        if (_open.Count == 0) Float(_model.ActiveWindow);
        if (_open.Count == 0 || _main.Screens.ScreenFromWindow(_main) is not { } screen) return;
        PixelRect room = screen.WorkingArea;
        int count = _open.Count, columns = count > 3 ? 2 : 1, rows = (count + columns - 1) / columns;
        int half = room.Width * (columns == 1 ? 58 : 44) / 100;
        Place(_main, new PixelRect(room.X, room.Y, half, room.Height), screen.Scaling);
        int i = 0, wide = (room.Width - half) / columns, high = room.Height / rows;
        foreach (Window window in _open.Values)
        {
            Place(window, new PixelRect(room.X + half + i % columns * wide, room.Y + i / columns * high, wide, high), screen.Scaling);
            i++;
        }
    }

    public void Cascade()
    {
        if (_open.Count == 0) Float(_model.ActiveWindow);
        if (_main.Screens.ScreenFromWindow(_main) is not { } screen) return;
        PixelRect room = screen.WorkingArea;
        int step = (int)(32 * screen.Scaling), i = 1;
        foreach (Window window in _open.Values)
        {
            Place(window, new PixelRect(room.X + i * step, room.Y + i * step, room.Width / 2, room.Height * 6 / 10), screen.Scaling);
            window.Activate();
            i++;
        }
    }

    private static void Place(Window window, PixelRect to, double scaling)
    {
        window.WindowState = WindowState.Normal;
        double frame = window.FrameSize is { } outer ? Math.Max(0, outer.Height - window.ClientSize.Height) : 30;
        window.Position = to.Position;
        (window.Width, window.Height) = (Math.Max(window.MinWidth, to.Width / scaling - 4), Math.Max(window.MinHeight, to.Height / scaling - frame - 4));
    }
}
