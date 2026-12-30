using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core.Printing;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>The Report window, whose text follows the solution of the model.</summary>
public partial class MainWindowViewModel
{
    private ReportWindow? _report;
    private ICommand? _reportCommand;
    public ICommand ReportCommand => _reportCommand ??= new RelayCommand(ShowReport);

    private void ShowReport()
    {
        if (_report != null) { _report.Activate(); return; }
        var before = (KpiSummary, StatusText);
        WithSession("Preparing the report", session => session, session => { (KpiSummary, StatusText) = before; ShowReport(session); });
    }

    /// <summary>The file of the text in the Report window.</summary>
    private string _reportOf = "";

    /// <summary>After Save As the report belongs to the new file.</summary>
    private void MoveReport(string before)
    {
        static string Of(string model) => Path.ChangeExtension(Path.GetFullPath(model), ".report.md");
        if (_report == null || _reportOf != Of(before)) return;
        _reportOf = Of(ModelPath);
        _report.Title = $"Report: {Path.GetFileName(ModelPath)}";
        _report.Changed = true;
    }

    private void ShowReport(ModelSession session)
    {
        if (_window == null || _report != null) return;
        var window = _report = new ReportWindow { Icon = _window.Icon, Title = $"Report: {Path.GetFileName(ModelPath)}" };
        _reportOf = session.ReportPath;
        window.Draw = text => DrawReport(window, _reportOf, text);
        window.Asked += async what => await ReportAsync(window, _reportOf, what);
        bool mayClose = false;
        window.Closing += async (_, e) =>
        {
            if (mayClose || !window.Changed) return;
            e.Cancel = true;
            int answer = await AskReportAsync(window);
            if (answer == 2 || answer == 0 && !SaveReport(window, _reportOf)) return;
            mayClose = true;
            window.Close();
        };
        window.Closed += (_, _) => _report = null;
        window.Show(_window);
        window.Show(session.ReportText, VariablesFor(session), ModelReport.Windows(session));
    }

    private static string[] VariablesFor(ModelSession session)
        => session.Solution is { Succeeded: true, Store: { } store }
            ? store.GetAllVariableNames().OrderBy(n => n, Core.Evaluation.VariableNameOrder.Instance).Concat(store.GetAllStringVariables().Select(s => s.Key)).ToArray() : Array.Empty<string>();

    /// <summary>0 to save, 1 not to, 2 to go on writing.</summary>
    private static async Task<int> AskReportAsync(ReportWindow window)
    {
        var dialog = new Avalonia.Controls.Window { Title = "Report", SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        int answer = 2;
        Avalonia.Controls.Button Gives(string text, int number)
        {
            var button = new Avalonia.Controls.Button { Content = text, IsDefault = number == 0, IsCancel = number == 2 };
            button.Click += (_, _) => { answer = number; dialog.Close(); };
            return button;
        }
        dialog.Content = new Avalonia.Controls.StackPanel
        {
            Margin = new Avalonia.Thickness(20), Spacing = 14,
            Children =
            {
                new Avalonia.Controls.TextBlock { Text = "Save the report beside the model?" },
                new Avalonia.Controls.StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { Gives("Save", 0), Gives("Do Not Save", 1), Gives("Cancel", 2) } }
            }
        };
        await dialog.ShowDialog(window);
        return answer;
    }

    private (System.Collections.Generic.IReadOnlyList<ReportStrip>, string) DrawReport(ReportWindow window, string from, string text)
    {
        if (_session is not { } session || IsSolving) return (Array.Empty<ReportStrip>(), "The model is being solved. Press Update when it is ready.");
        if (session.ReportPath != from) return (Array.Empty<ReportStrip>(), $"Another model is open. This is the text of {Path.GetFileName(from)}.");
        window.Offer(VariablesFor(session), ModelReport.Windows(session));
        try
        {
            var report = ModelReport.Read(session, text);
            string note = report.Missing.Count > 0 ? $"Not in the solution: {string.Join(", ", report.Missing.Distinct().Take(8))}"
                : session.Solution is { Succeeded: true } ? "Values, equations and plots follow the solution." : "The model is not solved: press F2 in the main window, then Update.";
            return (report.Layout(ReportView.TextWidth), note);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or InvalidDataException) { return (Array.Empty<ReportStrip>(), ex.Message); }
    }

    private bool SaveReport(ReportWindow window, string path)
    {
        if (string.IsNullOrEmpty(_filePath)) { ErrorBanner = "Save the model first: its report is kept in a file beside it."; return false; }
        try { File.WriteAllText(path, window.Text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorBanner = ex.Message; return false; }
        window.Changed = false;
        StatusText = $"Saved {Path.GetFileName(path)}";
        return true;
    }

    private async Task ReportAsync(ReportWindow window, string path, string what)
    {
        if (what == "Save") { SaveReport(window, path); return; }
        if (_session is not { } session || IsSolving || session.ReportPath != path) return;
        session.ReportText = window.Text;
        if (what == "Print") { Print("Rep"); return; }
        string kind = what == "Pdf" ? ".pdf" : ".html";
        try
        {
            if (await PickSaveAsync("Save Report", Kind(what == "Pdf" ? "PDF" : "Web page", kind), kind) is not { } to) return;
            if (what == "Pdf") await File.WriteAllBytesAsync(to, PrintJob.ReportPdf(session, window.Text));
            else await File.WriteAllTextAsync(to, ModelReport.Read(session, window.Text).ToHtml(Path.GetFileNameWithoutExtension(session.ModelPath)));
            StatusText = $"Saved {Path.GetFileName(to)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { ErrorBanner = ex.Message; }
    }
}
