using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>What a model does besides its equations: $Export, $SaveTable, $RunMacroAfter and macro files.</summary>
public partial class MainWindowViewModel
{
    /// <summary>The open model with what macros changed in it. It lives until another model is opened.</summary>
    private ModelSession? _session;

    /// <summary>Closes what macros left open, such as serial ports.</summary>
    private void DropSession()
    {
        if (_session is { } old) Task.Run(old.Dispose);
        _session = _before = null;
    }

    /// <summary>The session as it was before the calculation that is running.</summary>
    private ModelSession? _before;

    /// <summary>A calculation that is being stopped may still be using the session, so the user goes on with the one from before, which has the same plots.</summary>
    private void LeaveSession()
    {
        var before = _before;
        DropSession();
        _session = before;
    }

    private sealed class SystemClipboard(IClipboard clipboard) : TextClipboard
    {
        // Models and macros run in the background; the clipboard belongs to the window.
        public override string? Text
        {
            // Without a clipboard on the desktop a macro still finds what it put there itself.
            get => Dispatcher.UIThread.InvokeAsync(clipboard.GetTextAsync).GetAwaiter().GetResult() ?? base.Text;
            set
            {
                base.Text = value;
                Dispatcher.UIThread.InvokeAsync(() => clipboard.SetTextAsync(value ?? "")).GetAwaiter().GetResult();
            }
        }

        /// <summary>An SVG picture, which drawing and office programs paste as a drawing.</summary>
        public override string? Picture
        {
            get => base.Picture;
            set
            {
                base.Picture = value;
                if (value == null) return;
                var data = new Avalonia.Input.DataObject();
                data.Set("image/svg+xml", Encoding.UTF8.GetBytes(value));
                // The window itself must not wait for work that it has to do.
                if (Dispatcher.UIThread.CheckAccess()) _ = clipboard.SetDataObjectAsync(data);
                else Dispatcher.UIThread.InvokeAsync(() => clipboard.SetDataObjectAsync(data)).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>Runs <paramref name="work"/> on the session of the current model in the background.</summary>
    private void WithSession<T>(string what, Func<ModelSession, T> work, Action<T> show)
    {
        if (_running != null) LeaveSession();
        _before = _session?.Twin();
        ModelSession? session = _session;
        TextClipboard clipboard = _window?.Clipboard is { } system ? new SystemClipboard(system) : new TextClipboard();
        InBackground(what, (doc, path, options) =>
        {
            if (session == null)
                session = new ModelSession(doc, path, options) { Clipboard = clipboard, SavePicture = SavePicture, Ask = AskFromBackground, AskValue = AskValueFromBackground };
            else session.Refresh(doc, options, path);
            session.Cancellation = options.SolverSettings.Cancellation;
            return work(session);
        }, result =>
        {
            (_session, _before) = (session, null);
            _activeLookupTables = session!.Tables;
            if (!_activeLookupTables.GetAllTables().Where(t => !t.IsParametric).Select(t => t.Name).SequenceEqual(LookupTableNames)) RefreshLookupTableList();
            show(result);
            if (session.Messages.Count > 0)
            {
                foreach (string message in session.Messages) WarningRows.Add(new WarningRowItem(0, "", message, ""));
                CountWarnings();
                StatusText = KpiSummary + " · " + (session.Messages.Count == 1 ? session.Messages[0] : $"{session.Messages.Count} messages in the Warnings window");
            }
        });
    }

    private static bool SavePicture(Core.Plotting.PlotData plot, string path)
    {
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
        Dispatcher.UIThread.Invoke(() => Views.PlotSceneView.SavePng(plot, path));
        return true;
    }

    private int AskFromBackground(IReadOnlyList<string> buttons, string question)
        => 1 + Dispatcher.UIThread.InvokeAsync(() => AskAsync("Macro", question, buttons.ToArray())).GetAwaiter().GetResult();

    private string? AskValueFromBackground(string name, string prompt, string last)
        => Dispatcher.UIThread.InvokeAsync(() => AskValueAsync(name, prompt, last)).GetAwaiter().GetResult();

    /// <summary>The dialog of $Input.</summary>
    private async Task<string?> AskValueAsync(string name, string prompt, string last)
    {
        string? answer = null;
        var dialog = new Window { Title = "Input", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var box = new TextBox { Text = last, MinWidth = 220 };
        Avalonia.Automation.AutomationProperties.SetName(box, prompt);
        var ok = new Button { Content = "OK", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => { if (string.IsNullOrWhiteSpace(box.Text)) { box.Focus(); return; } answer = box.Text; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 14,
            Children =
            {
                new TextBlock { Text = prompt, MaxWidth = 420, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = name + " =", VerticalAlignment = VerticalAlignment.Center }, box } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } }
            }
        };
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dialog.ShowDialog(_window!);
        return answer;
    }

    /// <summary>$ShowWindow brings a window to the front after a calculation.</summary>
    private void ShowRequestedWindow(LseExecutionResult? result)
    {
        if (result is not { Succeeded: true }) return;
        var display = DisplayDirectives.Of(result);
        switch (display.Window)
        {
            case "Equations": (_window as Views.MainWindow)?.FocusEquations(); break;
            case "Formatted": ShowFormattedWindowCommand.Execute(null); break;
            case "Solution" or "Warnings": ShowSolutionWindowCommand.Execute(null); break;
            case "Arrays": ShowArraysWindowCommand.Execute(null); break;
            case "Residuals": ShowBlocksResidualsWindowCommand.Execute(null); break;
            case "Integral": ShowIntegralWindowCommand.Execute(null); break;
            case "Plot": ShowPlotsWindowCommand.Execute(null); break;
            case "Diagram":
                if (_session?.Document.Diagram is { } diagram && display.IndexIn(diagram.Windows.Select(w => w.Name).ToList()) is >= 0 and var window) SelectedDiagramWindow = window;
                ShowDiagramWindowCommand.Execute(null);
                break;
            case "Parametric":
                if (display.IndexIn(ParametricTableNames) is >= 0 and var table && ParametricTableNames[table] != SelectedParametricTable) SelectedParametricTable = ParametricTableNames[table];
                ShowParametricWindowCommand.Execute(null);
                break;
            case "Lookup":
                if (display.IndexIn(LookupTableNames) is >= 0 and var lookup) SelectedLookupTableName = LookupTableNames[lookup];
                ShowLookupWindowCommand.Execute(null);
                break;
        }
    }

    // ----- Printing -----

    private Core.Printing.PrinterSettings _printing = new();
    private ICommand? _printCommand;
    public ICommand PrintCommand => _printCommand ??= new CommunityToolkit.Mvvm.Input.RelayCommand(() => Print(null));

    /// <param name="part">The window that is chosen first, such as Diag; null for the equations and the solution.</param>
    private void Print(string? part)
    {
        var before = (KpiSummary, StatusText);
        WithSession("Preparing to print", session => (Core.Printing.PrintJob.PartsOf(session), Core.Printing.Printer.Names()), async found =>
        {
            (KpiSummary, StatusText) = before;
            await PrintAsync(part, found.Item1, found.Item2);
        });
    }

    private async Task PrintAsync(string? part, IReadOnlyList<(string Code, string Name)> windows, IReadOnlyList<string> printers)
    {
        if (_window == null) return;
        var dialog = new Views.PrintDialog(windows, part, _printing, printers) { Preview = PreviewPages };
        await dialog.ShowDialog(_window);
        if (dialog.Parts is not { Count: > 0 } parts) return;
        _printing = dialog.Settings;
        var settings = _printing;
        if (dialog.ToFile)
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Print into a PDF file", SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + ".pdf", DefaultExtension = "pdf", FileTypeChoices = new[] { FilePickerFileTypes.Pdf } });
            if (file?.TryGetLocalPath() is not { } path) return;
            settings = settings with { Printer = path };
        }
        WithSession("Printing", session =>
        {
            (session.Printing, bool may) = (settings, session.MayChangeFiles);
            session.MayChangeFiles = true;
            try { return session.Print(parts); }
            finally { session.MayChangeFiles = may; session.Messages.Clear(); }
        }, done => KpiSummary = StatusText = done);
    }

    /// <summary>Shows the model as a macro left it.</summary>
    /// <param name="before">The tables and plots before the macro, as <see cref="ModelSession.Contents"/> tells them.</param>
    private void TakeOver(ModelSession session, string before)
    {
        bool another = session.ModelPath != Path.GetFullPath(ModelPath);
        var saved = (_savedText, _savedDiagram, _tablesChanged, _variablesChanged);
        // What was not saved before the macro is still not saved, and its copy is still needed.
        var copy = (_hasAutosave, _autosaveDue);
        if (session.Kept == null) _hasAutosave = false;
        LoadDocument(session.Document, another ? File.Exists(session.ModelPath) ? session.ModelPath : "" : _filePath, solve: false);
        if (session.Kept is { } kept) (_savedText, _tablesChanged) = (kept.Text.ReplaceLineEndings("\n"), session.Contents() != kept.Contents);
        else
        {
            (_savedText, _savedDiagram, _tablesChanged, _variablesChanged) = saved;
            (_hasAutosave, _autosaveDue) = copy;
            _tablesChanged |= session.Contents() != before;
        }
        _session = session;
        if (_loadedEesDocument == null && session.Document.ParametricTables.Count > 0)
        {
            _loadedEesDocument = session.Document;
            RefreshParametricTables();
        }
        _activeLookupTables = session.Tables;
        RefreshLookupTableList();
        if (session.Options.InitialUnitSystem is { } units)
        {
            _useCustomUnitConfig = true;
            ShowUnitSystem(units);
        }
        if (session.Solution != null) ShowSolution(session.Solution, session.Options.SolverSettings);
        else RebuildPlots(null, null);
        if (session.TableResult is { } table) ShowTableResult("Parametric table", table);
    }
}
