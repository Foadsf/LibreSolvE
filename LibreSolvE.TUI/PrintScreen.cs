using System;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Printing;
using Terminal.Gui;

namespace LibreSolvE.TUI;

internal sealed partial class WorkbenchWindow
{
    private PrinterSettings _printing = new();

    /// <summary>Asks which windows to print and where.</summary>
    private void Print(string? chosen = null) => WithSession("Preparing to print", session => PrintJob.PartsOf(session), parts =>
    {
        var dialog = new Dialog("Print", 66, 22);
        var list = new ListView(parts.Select(p => p.Window).ToList()) { X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(8), AllowsMarking = true, AllowsMultipleSelection = true };
        for (int i = 0; i < parts.Count; i++)
            if (chosen == null ? parts[i].Name is "Equ" or "Sol" : parts[i].Name == chosen) list.Source.SetMark(i, true);
        var printers = Printer.Names();
        string usual = _printing.Printer ?? (printers.Count > 0 ? printers[0] : Path.GetFileNameWithoutExtension(ModelPath) + ".pdf");
        var where = new TextField(usual) { X = 12, Y = Pos.AnchorEnd(7), Width = Dim.Fill(2) };
        var landscape = new CheckBox("Landscape", _printing.Landscape) { X = 12, Y = Pos.AnchorEnd(4) };
        var copies = new TextField(_printing.Copies.ToString()) { X = 38, Y = Pos.AnchorEnd(4), Width = 4 };
        string known = printers.Count == 0 ? "No printer is installed: name a .pdf file." : "Or a .pdf file. Printers: " + string.Join(", ", printers);
        dialog.Add(new Label("Space marks what to print:") { X = 1, Y = 0 }, list,
            new Label("Printer:") { X = 1, Y = Pos.AnchorEnd(7) }, where, new Label(known.Length > 50 ? known[..49] + "…" : known) { X = 12, Y = Pos.AnchorEnd(6) },
            landscape, new Label("Copies:") { X = 29, Y = Pos.AnchorEnd(4) }, copies);
        bool print = false;
        var ok = new Button("Print", true);
        ok.Clicked += () => { print = true; Application.RequestStop(); };
        var cancel = new Button("Cancel");
        cancel.Clicked += () => Application.RequestStop();
        dialog.AddButton(ok);
        dialog.AddButton(cancel);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
        if (!print) return;
        var names = parts.Where((_, i) => list.Source.IsMarked(i)).Select(p => p.Name).ToList();
        if (names.Count == 0) { Banner("Nothing was marked, so nothing is printed."); return; }
        _printing = new PrinterSettings(where.Text.ToString()!.Trim() is { Length: > 0 } to ? to : null, landscape.Checked, int.TryParse(copies.Text.ToString(), out int n) ? Math.Clamp(n, 1, 99) : 1);
        WithSession("Printing", session =>
        {
            (session.Printing, bool may) = (_printing, session.MayChangeFiles);
            session.MayChangeFiles = true;
            try { return session.Print(names); }
            finally { session.MayChangeFiles = may; session.Messages.Clear(); }
        }, Banner);
    });
}
