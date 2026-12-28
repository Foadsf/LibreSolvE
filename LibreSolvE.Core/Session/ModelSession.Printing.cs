using LibreSolvE.Core.Printing;

namespace LibreSolvE.Core.Session;

public sealed partial class ModelSession
{
    /// <summary>What PrintSetup or the Print window chose.</summary>
    public PrinterSettings Printing { get; set; } = new();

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
