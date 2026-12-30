using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>EES's Plots menu.</summary>
public partial class MainWindowViewModel
{
    /// <param name="plot">For which plot window, from 0; null for the one that the user then chooses.</param>
    /// <param name="axis">The axis next to which the mouse was.</param>
    private SessionPlot? _editedPlot;
    private int _changesBefore, _changesPlaced;

    public void PlotCommand(string command, int? plot = null, PlotAxisName? axis = null)
    {
        if (_window == null || IsSolving) return;
        bool needsTable = command.StartsWith("New", StringComparison.Ordinal) || command is "Overlay" or "Regression";
        // A model that was only opened has no arrays or tables of results yet.
        if (needsTable && _session?.Solution is not { Succeeded: true } && !string.IsNullOrWhiteSpace(EquationsVM.EquationText)) Solve(() => Open(command, plot, axis));
        else Open(command, plot, axis);
    }

    private void Open(string command, int? plot, PlotAxisName? axis)
    {
        var said = (KpiSummary, StatusText);
        WithSession("Plots", session => { session.RefreshPlots(); return session.PlottableTables().Count; }, async tables =>
        {
            (KpiSummary, StatusText) = said;
            try { await Show(_session!, command, plot, axis, tables); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or System.Collections.Generic.KeyNotFoundException or InvalidDataException) { ErrorBanner = ex.Message; }
        });
    }

    private async Task Show(ModelSession session, string command, int? plot, PlotAxisName? axis, int tables)
    {
        if (_window == null) return;
        if (command.StartsWith("New", StringComparison.Ordinal) || command is "Overlay" or "Regression")
        {
            if (tables == 0) { ErrorBanner = "There is no table with values yet. Solve a Parametric Table, fill a Lookup table, or use array variables such as T[1]."; return; }
        }
        if (command is not ("New" or "NewBars" or "NewPolar" or "NewSurface" or "Property" or "Regression") && session.Plots.Count == 0) { ErrorBanner = "There is no plot window yet. Make one with New Plot Window or Property Plot in the Plots menu."; return; }
        int at = Math.Clamp(plot ?? session.Plots.Count - 1, 0, Math.Max(0, session.Plots.Count - 1));
        void Applied() => PlotsChanged(session);
        Window? dialog = command switch
        {
            "New" => PlotDialogs.NewPlot(session, NewPlotKind.Curves, null, Applied),
            "NewBars" => PlotDialogs.NewPlot(session, NewPlotKind.Bars, null, Applied),
            "NewPolar" => PlotDialogs.NewPlot(session, NewPlotKind.Polar, null, Applied),
            "NewSurface" => PlotDialogs.NewSurface(session, Applied),
            "Overlay" => PlotDialogs.NewPlot(session, NewPlotKind.Curves, at, Applied),
            "Property" => PlotDialogs.NewPropertyPlot(session, AllFluids, Core.Properties.PropertyChart.FluidOf(EquationsVM.EquationText) ?? SelectedFluid, Applied),
            "Modify" => PlotDialogs.ModifyPlot(session, at, Applied, _window.Clipboard),
            "Axes" => PlotDialogs.ModifyAxes(session, at, axis, Applied),
            "Delete" => PlotDialogs.DeletePlots(session, Applied),
            "Fit" => PlotDialogs.CurveFit(session, at, Applied, _window.Clipboard),
            "Regression" => PlotDialogs.LinearRegression(session, _window.Clipboard),
            _ => null
        };
        if (dialog != null) { await dialog.ShowDialog(_window); return; }
        SessionPlot chosen = session.Plots[at];
        switch (command)
        {
            case "Rename":
                if (await SmallDialog.Ask(_window, "Rename plot", ("Tab name", chosen.Name)) is not { } given || string.IsNullOrWhiteSpace(given[0]) || given[0].Trim() == chosen.Name) return;
                chosen.Name = session.NewPlotName(given[0]);
                break;
            case "Duplicate": session.Plots.Insert(at + 1, chosen.Copy(session.NewPlotName(chosen.Name))); break;
            case "DeleteOne":
                if (await AskAsync("Delete plot", $"Delete '{chosen.Name}'?", "Delete", "Cancel") != 0) return;
                session.Plots.Remove(chosen);
                break;
            case "Items":
                if (!chosen.HasItems) { ErrorBanner = "The texts of a plot in three dimensions stand where its axes are."; return; }
                (_editedPlot, _changesBefore) = (chosen, chosen.Changes);
                chosen.PlaceItems();
                _changesPlaced = chosen.Changes;
                RebuildPlots(_lastResult, _lastSweepPlot);
                StatusText = "Drag items, double-click them for their properties, and use the right mouse button for their order";
                return;
            case "Done":
                // A plot that was only looked at stays as it was, with the layout that LibreSolvE gives it.
                if (_editedPlot is { } done && done.Changes == _changesPlaced) while (done.Undo(_changesBefore)) { }
                _editedPlot = null;
                RebuildPlots(_lastResult, _lastSweepPlot);
                StatusText = "";
                return;
            case "SaveTemplate": await PlotTemplateAsync(chosen, save: true); return;
            case "ApplyTemplate": await PlotTemplateAsync(chosen, save: false); return;
            case "Copy": session.Clipboard.Picture = new Core.Plotting.SvgPlotRenderer().RenderToSvg(chosen.Data); StatusText = $"Copied '{chosen.Name}' as an SVG drawing"; return;
            case "Save":
                var types = new[] { ("PNG picture", "*.png"), ("SVG drawing", "*.svg"), ("PDF document", "*.pdf") };
                var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save plot", SuggestedFileName = string.Concat(chosen.Name.Split(Path.GetInvalidFileNameChars())) + ".png", DefaultExtension = ".png", FileTypeChoices = types.Select(t => new FilePickerFileType(t.Item1) { Patterns = new[] { t.Item2 } }).ToArray() });
                if (file?.TryGetLocalPath() is not { } path) return;
                if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) new Core.Plotting.SvgPlotRenderer().SaveToFile(chosen.Data, path);
                else if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) File.WriteAllBytes(path, Core.Printing.PrintJob.PlotPdf(chosen.Data));
                else PlotSceneView.SavePng(chosen.Data, path);
                StatusText = $"Saved {Path.GetFileName(path)}";
                return;
        }
        Applied();
    }

    private void PlotsChanged(ModelSession session)
    {
        _tablesChanged = true;
        ErrorBanner = "";
        if (!_activeLookupTables.GetAllTables().Where(t => !t.IsParametric).Select(t => t.Name).SequenceEqual(LookupTableNames)) RefreshLookupTableList();
        RebuildPlots(_lastResult, _lastSweepPlot);
        ShowPlotsWindowCommand.Execute(null);
        StatusText = session.Plots.Count == 1 ? "1 plot window" : $"{session.Plots.Count} plot windows";
    }
}
