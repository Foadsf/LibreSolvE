using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>What goes from one model to another: .VAR, .UNC and .TXB files and libraries. Also the Help Index and the count of the equations.</summary>
internal sealed partial class WorkbenchWindow
{
    private string? AskToOpen(string title, string message)
    {
        var dialog = new OpenDialog(title, message) { DirectoryPath = _currentDir };
        Application.Run(dialog);
        return !dialog.Canceled && dialog.FilePath?.ToString() is { } path && File.Exists(path) ? path : null;
    }

    private string? AskToSave(string title, string message, string extension)
    {
        var dialog = new SaveDialog(title, message) { DirectoryPath = _currentDir, FilePath = Path.ChangeExtension(ModelPath, extension) };
        Application.Run(dialog);
        if (dialog.Canceled || dialog.FilePath?.ToString() is not { Length: > 0 } path) return null;
        return Path.HasExtension(path) ? path : path + extension;
    }

    private static void Files(string title, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { MessageBox.ErrorQuery(title, Wrap(ex.Message, 60), "OK"); }
    }

    // ----- .VAR and .UNC -----

    private void OpenVariables(IReadOnlyList<string> names) => Files("Variable Information", () =>
    {
        if (AskToOpen("Open Variable Information", "Guesses, limits, units and formats in a .VAR file") is not { } path) return;
        int known = VariableFile.Read(File.ReadAllText(path), names.Select(InfoOf).ToList());
        Banner(known == 0 ? $"{Path.GetFileName(path)} has none of the variables of this model." : $"Took {known} variables from {Path.GetFileName(path)}.");
    });

    private void SaveVariables(IReadOnlyList<string> names) => Files("Variable Information", () =>
    {
        if (AskToSave("Save Variable Information", "A .VAR file that other models can open", ".var") is not { } path) return;
        // What the file says about other variables stays in it.
        File.WriteAllText(path, VariableFile.Text(names.Select(InfoOf).ToList(), File.Exists(path) ? File.ReadAllText(path) : null));
        Banner($"Saved {Path.GetFileName(path)}.");
    });

    private string[] _uncertain = { "", "" };

    private void OpenUncertainty() => Files("Uncertainty", () =>
    {
        if (AskToOpen("Open Uncertainty Information", "Calculated and measured variables in a .UNC file") is not { } path) return;
        var (calculated, measured) = UncertaintyFile.Read(File.ReadAllText(path));
        _uncertain = new[] { calculated, measured };
        Uncertainty(inTable: false);
    });

    private void SaveUncertainty() => Files("Uncertainty", () =>
    {
        if (_uncertain.All(t => t.Length == 0)) { Banner("Uncertainty Propagation (F6) first says which variables they are."); return; }
        if (AskToSave("Save Uncertainty Information", "A .UNC file that other models can open", ".unc") is not { } path) return;
        File.WriteAllText(path, UncertaintyFile.Text(_uncertain[0], _uncertain[1]));
        Banner($"Saved {Path.GetFileName(path)}.");
    });

    // ----- Textbook -----

    private Textbook? _textbook;

    private void LoadTextbook() => Files("Load Textbook", () =>
    {
        if (AskToOpen("Load Textbook", "A textbook index (.txb)") is not { } path) return;
        _textbook = Textbook.Read(path);
        ShowTextbook();
    });

    private void ShowTextbook()
    {
        if ((_textbook ??= Textbook.InLibraries(null)) is not { } book) { Banner("No textbook yet: File, Load Textbook opens an index (.txb)."); return; }
        var lines = new List<(string Text, string? File)>();
        void Add(IEnumerable<TextbookEntry> entries, int depth)
        {
            foreach (var entry in entries.Where(e => !e.IsLine))
            {
                lines.Add((new string(' ', 3 * depth) + entry.Name, entry.File));
                Add(entry.Entries, depth + 1);
            }
        }
        Add(book.Entries, 0);
        if (Choose(book.Title, lines.Select(l => l.Text).ToList()) is not { } chosen) return;
        if (lines[chosen].File is not { } file) ShowTextbook(); // the name of a chapter
        else if (File.Exists(file)) LoadFile(file);
        else MessageBox.ErrorQuery(book.Title, Wrap($"{Path.GetFileName(file)} is not in {Path.GetDirectoryName(file)}.", 60), "OK");
    }

    /// <summary>A list of which Enter takes one line.</summary>
    private static int? Choose(string title, List<string> lines)
    {
        int? chosen = null;
        var dialog = new Dialog(title, Math.Clamp(lines.Max(l => l.Length) + 6, 44, 90), Math.Clamp(lines.Count + 5, 8, 22));
        var list = new ListView(lines) { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(1) };
        list.OpenSelectedItem += e => { chosen = e.Item; Application.RequestStop(); };
        dialog.Add(list);
        var close = new Button("Close");
        close.Clicked += () => Application.RequestStop();
        dialog.AddButton(close);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
        return chosen;
    }

    // ----- Library Manager -----

    private void ManageLibraries()
    {
        var files = UserlibLoader.AllFiles(_currentFile == null ? null : Path.GetDirectoryName(Path.GetFullPath(_currentFile)));
        if (files.Count == 0) { MessageBox.Query("Library Manager", Wrap("There are no library files yet. Files in a Userlib folder next to the model or the program, and in the folders of File, Load Library, are listed here.", 60), "OK"); return; }
        var dialog = new Dialog("Library Manager", 84, 22);
        dialog.Add(new Label("Space ticks the files that models can use") { X = 1, Y = 0 });
        var list = new ListView(files.Select(f => $"{Path.GetFileName(f.Path),-24} {f.Defines}").ToList()) { X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(2), AllowsMarking = true, AllowsMultipleSelection = true };
        for (int i = 0; i < files.Count; i++) list.Source.SetMark(i, files[i].Used);
        dialog.Add(list);
        var ok = new Button("OK", true);
        ok.Clicked += () =>
        {
            var listed = files.Select(f => f.Path).ToHashSet();
            // Files of folders that are not here now keep their state.
            _preferences.SkippedLibraries = _preferences.SkippedLibraries.Where(f => !listed.Contains(f)).Concat(files.Where((_, i) => !list.Source.IsMarked(i)).Select(f => f.Path)).ToList();
            if (KeepPreferences()) Banner($"{files.Where((_, i) => list.Source.IsMarked(i)).Count()} of {files.Count} library files in use.");
            Application.RequestStop();
        };
        var cancel = new Button("Cancel");
        cancel.Clicked += () => Application.RequestStop();
        dialog.AddButton(ok);
        dialog.AddButton(cancel);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
    }

    // ----- Help Index -----

    private void ShowHelpIndex() => ShowHelpIndex("");

    private void ShowHelpIndex(string find)
    {
        var all = HelpTopics.All(_currentFile != null ? Path.GetDirectoryName(Path.GetFullPath(_currentFile)) : null);
        if (!HelpTopics.Find(all, find).Any()) find = "Libraries";
        var shown = HelpTopics.Find(all, find).ToList();
        var dialog = new Dialog("Help Index", Math.Min(100, Application.Driver.Cols - 2), Math.Min(30, Application.Driver.Rows - 2));
        var word = new TextField(find) { X = 1, Y = 0, Width = 28 };
        var list = new ListView(shown.Select(t => t.Name).ToList()) { X = 1, Y = 2, Width = 28, Height = Dim.Fill(1) };
        var text = new TextView { X = 31, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(1), ReadOnly = true, WordWrap = true };
        void Tell() => text.Text = list.SelectedItem is >= 0 and var i && i < shown.Count ? $"{shown[i].Name}  ({shown[i].Group})\n\n{shown[i].Usage}\n\n{shown[i].Text}".Replace("\r", "") : "Nothing has this word.";
        word.TextChanged += _ =>
        {
            shown = HelpTopics.Find(all, word.Text.ToString() ?? "").ToList();
            list.SetSource(shown.Select(t => t.Name).ToList());
            Tell();
        };
        word.KeyPress += e => { if (e.KeyEvent.Key is Key.CursorDown or Key.Enter) { list.SetFocus(); e.Handled = true; } };
        list.SelectedItemChanged += _ => Tell();
        dialog.Add(word, list, text);
        var close = new Button("Close");
        close.Clicked += () => Application.RequestStop();
        dialog.AddButton(close);
        dialog.Loaded += () => { word.SetFocus(); Tell(); };
        Application.Run(dialog);
    }

    // ----- Check/Format -----

    private void CheckEquations() => InBackground("Checking", (doc, options) =>
    {
        options.CheckOnly = true;
        return LseEngine.RunDocument(doc, ModelPath, options);
    }, result =>
    {
        _debugView.Text = ModelCheck.Report(result);
        if (result.Ast is { } model) _formattedView.Text = string.Join("\n", FormattedEquationRenderer.RenderUnicode(model).Select((l, i) => $"{i + 1,3}.  {l}"));
        if (!result.ParseSucceeded) { Banner("Syntax error."); MessageBox.ErrorQuery("Check/Format", Wrap(result.FailureMessage ?? "", 70), "OK"); return; }
        var check = ModelCheck.Of(result);
        if (result.FailureMessage is { Length: > 0 } || check is { Open.Count: > 0 } or { Surplus.Count: > 0 }) { Banner("The equations cannot be solved as they are."); ShowTab(_debugView); }
        else Banner("No syntax errors." + (check == null ? "" : $" {check.Equations} equations, {check.Variables} variables."));
    });
}
