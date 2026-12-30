using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>Preferences, Default Info, Load Library, the macro window and autosave.</summary>
internal sealed partial class WorkbenchWindow
{
    private readonly Preferences _preferences;

    private bool KeepPreferences()
    {
        _preferences.Apply();
        try { _preferences.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.ErrorQuery("Preferences", $"They cannot be saved: {ex.Message}", "OK"); return false; }
    }

    private void EditPreferences()
    {
        Field folders = Field.Typed($"Library folders, {Path.PathSeparator} between", string.Join(Path.PathSeparator, _preferences.LibraryFolders)), units = Field.Typed("New models: $UnitSystem", _preferences.UnitSystem),
            minutes = Field.Typed("Autosave minutes, 0 = off", _preferences.AutosaveMinutes.ToString(CultureInfo.InvariantCulture));
        Form("Preferences", "OK", new[] { folders, units, minutes }, () =>
        {
            var given = folders.Text.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (given.FirstOrDefault(f => !Directory.Exists(f)) is { } missing) throw new FormatException($"There is no folder {missing}.");
            string system = Preferences.CheckedUnitSystem(units.Text);
            if (!int.TryParse(minutes.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int every) || every > 600) throw new FormatException("Autosave needs a whole number of minutes from 0 to 600.");
            (_preferences.LibraryFolders, _preferences.UnitSystem, _preferences.AutosaveMinutes) = (given, system, every);
            if (KeepPreferences()) Banner("Preferences saved.");
            return true;
        });
    }

    private void EditDefaultInfo()
    {
        string text = _preferences.LettersText();
        string? wrong = null;
        while (EditText("Default Info", "One line for a first letter, such as: T guess=300 lower=0 upper=2000 units=K", ref text, wrong))
        {
            try
            {
                var letters = Preferences.ParseLetters(text);
                var before = _preferences.Letters;
                _preferences.Letters = letters;
                // As in EES, what was changed also goes to the variables that are there already.
                foreach (var info in _doc.Variables.Where(v => v.Name.Length > 0 && !v.IsStringVariable))
                {
                    char letter = char.ToUpperInvariant(info.Name[0]);
                    if (!letters.TryGetValue(letter, out var start) || start == before.GetValueOrDefault(letter)) continue;
                    _variablesChanged = true;
                    if (start.Guess is { } guess) info.SetGuess(guess);
                    if (start.Lower != null) (info.LowerBound, info.LowerFrom) = (start.Lower, null);
                    if (start.Upper != null) (info.UpperBound, info.UpperFrom) = (start.Upper, null);
                    if (start.Units.Length > 0) info.Units = start.Units;
                }
                if (KeepPreferences()) Banner("Default Info saved.");
                return;
            }
            catch (FormatException ex) { wrong = ex.Message; }
        }
    }

    /// <summary>Several lines of text; false after Cancel.</summary>
    private static bool EditText(string title, string hint, ref string text, string? wrong = null)
    {
        bool taken = false;
        var dialog = new Dialog(title, 78, 20);
        var editor = new TextView { X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(3), Text = text, AllowsTab = false, ColorScheme = EditorScheme };
        dialog.Add(new Label(hint) { X = 1, Y = 0 }, editor, new Label(wrong ?? "") { X = 1, Y = Pos.Bottom(editor), Width = Dim.Fill(1) });
        var ok = new Button("OK");
        ok.Clicked += () => { taken = true; Application.RequestStop(); };
        var cancel = new Button("Cancel");
        cancel.Clicked += () => Application.RequestStop();
        dialog.AddButton(ok);
        dialog.AddButton(cancel);
        dialog.Loaded += editor.SetFocus;
        Application.Run(dialog);
        if (taken) text = editor.Text.ToString()!.Replace("\r", "");
        return taken;
    }

    private void LoadLibrary()
    {
        // A field to type in: the folder list of Terminal.Gui takes neither typed text nor Enter for the folder it shows.
        Field given = Field.Typed("Folder with .LIB, .LKT or DLL files");
        Form("Load Library", "Load", new[] { given }, () =>
        {
            string folder = given.Text.Trim().Trim('"');
            if (folder.Length == 0) throw new FormatException("Which folder?");
            if (folder == "~" || folder.StartsWith("~/", StringComparison.Ordinal)) folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + folder[1..];
            folder = Path.GetFullPath(folder, _currentDir);
            (IReadOnlyList<string> Names, int Others) loaded;
            try { loaded = UserlibLoader.LoadFolder(folder); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { throw new FormatException(ex.Message); }
            string found = (loaded.Names.Count == 1 ? "1 function or procedure" : $"{loaded.Names.Count} functions and procedures") + (loaded.Others > 0 ? $" and {loaded.Others} tables, fluids and DLLs" : "");
            if (!_preferences.LibraryFolders.Contains(folder) && MessageBox.Query("Load Library", $"Loaded {found}.\nUse this folder every time LibreSolvE starts?", "Every time", "Only now") == 0)
            {
                _preferences.LibraryFolders.Add(folder);
                KeepPreferences();
            }
            Banner($"Loaded {found}.");
            return true;
        });
    }

    // ----- The macro window -----

    private string _macro = "", _savedMacro = "";
    private string? _macroPath;

    /// <summary>EES's macro window. What is written in it stays until the app ends, also when it is closed.</summary>
    private void EditMacro()
    {
        string? next = null;
        do
        {
            next = null;
            var dialog = new Dialog(_macroPath == null ? "Macro" : $"Macro: {Path.GetFileName(_macroPath)}", 100, 26);
            var editor = new TextView { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(2), Text = _macro, AllowsTab = false, ColorScheme = EditorScheme };
            dialog.Add(editor);
            foreach (string name in new[] { "_Play", "_New", "_Open", "_Save", "Save _As", "_Close" })
            {
                var button = new Button(name);
                button.Clicked += () => { next = name.Replace("_", ""); Application.RequestStop(); };
                dialog.AddButton(button);
            }
            dialog.Loaded += editor.SetFocus;
            Application.Run(dialog);
            _macro = editor.Text.ToString()!.Replace("\r", "");
            switch (next)
            {
                case "New": if (MayDiscardMacro()) (_macroPath, _macro, _savedMacro) = (null, "", ""); break;
                case "Open":
                    if (MayDiscardMacro() && AskForMacro("Open Macro") is { } path) ReadMacro(path);
                    break;
                case "Save": SaveMacro(_macroPath); break;
                case "Save As": SaveMacro(null); break;
                case "Play": PlayMacroText(_macroPath == null ? "Macro" : Path.GetFileName(_macroPath), _macro); return;
            }
        } while (next is not (null or "Close"));
    }

    private bool MayDiscardMacro()
    {
        if (_macro == _savedMacro) return true;
        int choice = MessageBox.Query("Macro", $"Save the changes to {(_macroPath == null ? "the macro" : Path.GetFileName(_macroPath))}?", "Save", "Don't save", "Cancel");
        return choice == 0 ? SaveMacro(_macroPath) : choice == 1;
    }

    private string? AskForMacro(string title)
    {
        var dialog = new OpenDialog(title, "An EES macro (.emf)") { DirectoryPath = _currentDir };
        Application.Run(dialog);
        return !dialog.Canceled && dialog.FilePath?.ToString() is { } path && File.Exists(path) ? path : null;
    }

    private bool ReadMacro(string path)
    {
        try { _macro = _savedMacro = MacroRunner.ReadFile(path).Replace("\r", ""); _macroPath = path; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { MessageBox.ErrorQuery("Macro", ex.Message, "OK"); return false; }
    }

    private bool SaveMacro(string? path)
    {
        if (path == null)
        {
            var dialog = new SaveDialog("Save Macro", "EES macros end in .emf") { DirectoryPath = _currentDir };
            Application.Run(dialog);
            if (dialog.Canceled || string.IsNullOrWhiteSpace(dialog.FileName?.ToString())) return false;
            path = dialog.FilePath!.ToString()!;
            if (Path.GetExtension(path).Length == 0) path += ".emf";
            if (File.Exists(path) && MessageBox.Query("Save Macro", $"Replace {Path.GetFileName(path)}?", "Replace", "Cancel") != 0) return false;
        }
        try { MacroRunner.WriteFile(path, _macro); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.ErrorQuery("Save Macro", ex.Message, "OK"); return false; }
        (_macroPath, _savedMacro) = (path, _macro);
        return true;
    }

    // ----- Autosave -----

    private string? _autosaved;
    private bool _hasAutosave;
    private string _autosavedText = "";
    private int _autosavedDiagram;
    private DateTime _autosaveDue = DateTime.MaxValue;

    private void StartAutosave() => Application.MainLoop.AddTimeout(TimeSpan.FromSeconds(5), _ => { AutosaveIfDue(DateTime.UtcNow); return true; });

    /// <summary>Counts from the first change that is not saved.</summary>
    private void AutosaveIfDue(DateTime now)
    {
        if (_preferences.AutosaveMinutes == 0 || IsSaved || string.IsNullOrWhiteSpace(Source)) { _autosaveDue = DateTime.MaxValue; return; }
        if (_autosaveDue == DateTime.MaxValue) _autosaveDue = now.AddMinutes(_preferences.AutosaveMinutes);
        if (now < _autosaveDue || _running != null) return;
        _autosaveDue = now.AddMinutes(_preferences.AutosaveMinutes);
        string text = Source;
        if (_hasAutosave && text == _autosavedText && (_doc.Diagram?.Version ?? 0) == _autosavedDiagram && !_tablesChanged && !_variablesChanged) return;
        if (_hasAutosave && _autosaved != _currentFile) DropAutosave();
        if (!Autosave.Write(DocumentToSave(), _currentFile)) return;
        (_autosaved, _hasAutosave, _autosavedText, _autosavedDiagram) = (_currentFile, true, text, _doc.Diagram?.Version ?? 0);
    }

    private void DropAutosave()
    {
        if (_hasAutosave) Autosave.Discard(_autosaved);
        (_hasAutosave, _autosaveDue) = (false, DateTime.MaxValue);
    }

    /// <summary>Asks whether to go on with the copy that an app left behind when it stopped.</summary>
    private void OfferAutosaved()
    {
        string? path = _currentFile;
        if (Autosave.LeftBy(path) is not { } copy) return;
        string stopped = path == null ? "while a new model was not saved" : $"before {Path.GetFileName(path)} was saved";
        int choice = MessageBox.Query("Autosave", $"LibreSolvE stopped {stopped}.\nThere is a copy of {File.GetLastWriteTime(copy):g}.", "Open the copy", path == null ? "Delete it" : "Keep the saved file", "Decide later");
        if (choice is not (0 or 1)) return;
        if (choice == 0)
        {
            try { _doc = EesBinaryCodec.ReadFile(copy); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { MessageBox.ErrorQuery("Autosave", $"The copy cannot be read: {ex.Message}", "OK"); return; }
            Show(path, _doc.EquationsText);
            // Nothing of it is in the file yet. This app keeps a copy of its own until it is.
            _saved = "\0";
            if (!Autosave.Write(DocumentToSave(), path)) return;
            (_autosaved, _hasAutosave, _autosavedText, _autosavedDiagram) = (path, true, Source, _doc.Diagram?.Version ?? 0);
        }
        try { File.Delete(copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
