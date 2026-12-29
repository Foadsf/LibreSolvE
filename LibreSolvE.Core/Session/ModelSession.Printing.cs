using LibreSolvE.Core.Printing;

namespace LibreSolvE.Core.Session;

public sealed partial class ModelSession
{
    /// <summary>What PrintSetup or the Print window chose.</summary>
    public PrinterSettings Printing { get; set; } = new();

    private (string Path, string Text)? _report;

    /// <summary>The report of a model lies beside it: Rankine.ees has Rankine.report.md.</summary>
    public string ReportPath => Path.ChangeExtension(ModelPath, ".report.md");
    public bool HasReport => (_report is { } own && own.Path == ReportPath && own.Text.Length > 0) || File.Exists(ReportPath);

    /// <summary>The text of the report with the places of values and windows; a first one is made up when there is none.</summary>
    public string ReportText
    {
        get => _report is { } own && own.Path == ReportPath ? own.Text : File.Exists(ReportPath) ? File.ReadAllText(ReportPath) : ModelReport.First(this);
        set => _report = (ReportPath, value);
    }

    /// <summary>Prints windows of the model, such as Diag, Equ, For, Sol, Arr1, Par2, Look3 and Plot1. Returns what was done.</summary>
    public string Print(IReadOnlyList<string> parts)
    {
        // A model that is only opened may not use up paper.
        if (!MayChangeFiles && Ask?.Invoke(new[] { "Print", "Do not print" }, "The model wants to print. Allow it?") != 1)
            throw new UnauthorizedAccessException("A macro inside a model may not print. Play it as a macro file to allow that.");
        string done = Printer.Send(PrintJob.ToPdf(this, parts, Printing.Landscape), Path.GetFileName(ModelPath), Printing, Folder);
        Messages.Add(done);
        return done;
    }
}
