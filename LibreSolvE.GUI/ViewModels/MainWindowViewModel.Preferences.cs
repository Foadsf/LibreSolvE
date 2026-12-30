using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>Preferences, Default Info, Load Library, the macro window and autosave.</summary>
public partial class MainWindowViewModel
{
    private readonly Preferences _preferences = Program.Preferences;

    private ICommand? _preferencesCommand, _defaultInfoCommand, _loadLibraryCommand, _macroWindowCommand;
    public ICommand PreferencesCommand => _preferencesCommand ??= new AsyncRelayCommand(EditPreferencesAsync);
    public ICommand DefaultInfoCommand => _defaultInfoCommand ??= new AsyncRelayCommand(EditDefaultInfoAsync);
    public ICommand LoadLibraryCommand => _loadLibraryCommand ??= new AsyncRelayCommand(LoadLibraryAsync);
    public ICommand MacroWindowCommand => _macroWindowCommand ??= new RelayCommand(ShowMacroWindow);

    private bool KeepPreferences()
    {
        _preferences.Apply();
        try { _preferences.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = $"The preferences cannot be saved: {ex.Message}"; return false; }
    }

    /// <summary>At the start, before anything is drawn.</summary>
    private void TakePreferences()
    {
        EditorFontSize = _preferences.FontSize;
        if (!_preferences.DarkTheme) return;
        SetTheme(true);
    }

    private void SetTheme(bool dark)
    {
        _isDarkTheme = dark;
        if (Application.Current != null) Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ThemeButtonLabel = dark ? "Light" : "Dark";
    }

    private void Zoom(double by)
    {
        EditorFontSize += by;
        _preferences.FontSize = EditorFontSize;
        KeepPreferences();
    }

    private async Task EditPreferencesAsync()
    {
        if (_window == null) return;
        TextBox folders = new() { Text = string.Join("\n", _preferences.LibraryFolders), AcceptsReturn = true, Height = 76, Watermark = "One folder on each line" };
        TextBox units = new() { Text = _preferences.UnitSystem, Watermark = "SI C kPa kJ mass deg" }, minutes = new() { Text = _preferences.AutosaveMinutes.ToString(CultureInfo.InvariantCulture) }, font = new() { Text = _preferences.FontSize.ToString("G4", CultureInfo.InvariantCulture) };
        CheckBox dark = new() { Content = "Dark theme", IsChecked = _isDarkTheme };
        var add = new Button { Content = "Add folder..." };
        add.Click += async (_, _) => { if (await PickFolderAsync("Library Folder") is { } more) folders.Text = ((folders.Text ?? "").TrimEnd() + "\n" + more).Trim(); };
        AutomationProperties.SetName(folders, "Library folders");
        var libraries = new StackPanel { Spacing = 6, Children = { folders, add } };
        var dialog = SmallDialog.Build("Preferences", 520, new (string, Control)[]
        {
            ("Library folders", libraries), ("", Note("Every model can use the .LIB, .LKT, .MHE and DLL files in these folders. An EES installation's Userlib folder works as it is.")),
            ("Unit system", units), ("", Note("New models start with a $UnitSystem line that says this.")), ("Autosave (minutes)", minutes), ("", Note("0 for no autosave. The copy lies next to the model with ~ before its name.")),
            ("Font size", font), ("", dark)
        }, () =>
        {
            var given = (folders.Text ?? "").Split('\n').Select(f => f.Trim()).Where(f => f.Length > 0).Distinct().ToList();
            if (given.FirstOrDefault(f => !Directory.Exists(f)) is { } missing) throw new FormatException($"There is no folder {missing}.");
            string system = Preferences.CheckedUnitSystem(units.Text ?? "");
            double every = SmallDialog.Number(minutes.Text, "Autosave", null), size = SmallDialog.Number(font.Text, "Font size", null);
            if (every is < 0 or > 600 || every % 1 != 0) throw new FormatException("Autosave needs a whole number of minutes from 0 to 600.");
            if (size is < 9.5 or > 22) throw new FormatException("The font size has to be between 9.5 and 22.");
            (_preferences.LibraryFolders, _preferences.UnitSystem, _preferences.AutosaveMinutes, _preferences.FontSize, _preferences.DarkTheme) = (given, system, (int)every, size, dark.IsChecked == true);
        });
        if (!await dialog.ShowDialog<bool>(_window)) return;
        EditorFontSize = _preferences.FontSize;
        if (_isDarkTheme != _preferences.DarkTheme) { SetTheme(_preferences.DarkTheme); RebuildPlots(_lastResult, _lastSweepPlot); }
        if (KeepPreferences()) StatusText = "Preferences saved";
    }

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };

    /// <summary>EES's Default Info: a line for every letter. What changed also goes to the variables that the model has already.</summary>
    private async Task EditDefaultInfoAsync()
    {
        if (_window == null) return;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,*,*,*"), Margin = new Thickness(0, 0, 14, 0) };
        void Put(Control control, int row, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            control.Margin = new Thickness(0, 0, 4, 2);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            grid.Children.Add(control);
        }
        string[] heads = { "Guess", "Lower", "Upper", "Units" };
        for (int c = 0; c < 4; c++) Put(new TextBlock { Text = heads[c], FontWeight = FontWeight.SemiBold }, 0, c + 1);
        var boxes = new Dictionary<char, TextBox[]>();
        static string N(double? v) => v?.ToString("G10", CultureInfo.InvariantCulture) ?? "";
        for (char letter = 'A'; letter <= 'Z'; letter++)
        {
            var now = _preferences.Letters.GetValueOrDefault(letter) ?? new LetterDefault();
            Put(new TextBlock { Text = letter.ToString(), VerticalAlignment = VerticalAlignment.Center }, letter - 'A' + 1, 0);
            boxes[letter] = new[] { N(now.Guess), N(now.Lower), N(now.Upper), now.Units }.Select((text, c) =>
            {
                var box = new TextBox { Text = text, MinHeight = 0, Padding = new Thickness(6, 3) };
                AutomationProperties.SetName(box, $"{heads[c]} of {letter}");
                Put(box, letter - 'A' + 1, c + 1);
                return box;
            }).ToArray();
        }
        var changed = new List<char>();
        var dialog = SmallDialog.Build("Default Info", 520, new (string, Control)[]
        {
            ("", Note("What a variable has as long as nothing else is said about it, by its first letter. An empty field leaves the choice to LibreSolvE.")),
            ("", new ScrollViewer { Height = 380, Content = grid })
        }, () =>
        {
            string text = string.Join("\n", boxes.Select(b => b.Key + string.Concat(new[] { "guess", "lower", "upper", "units" }.Zip(b.Value, (key, box) => string.IsNullOrWhiteSpace(box.Text) ? "" : $" {key}={box.Text.Replace(" ", "")}"))));
            var letters = Preferences.ParseLetters(text);
            changed.AddRange(boxes.Keys.Where(l => letters.GetValueOrDefault(l) != _preferences.Letters.GetValueOrDefault(l)));
            _preferences.Letters = letters;
        });
        if (!await dialog.ShowDialog<bool>(_window)) return;
        foreach (var row in VariableInfoRows)
        {
            if (row.Name.Length == 0 || !changed.Contains(char.ToUpperInvariant(row.Name[0])) || !_preferences.Letters.TryGetValue(char.ToUpperInvariant(row.Name[0]), out var start)) continue;
            if (start.Guess != null) row.GuessText = N(start.Guess);
            if (start.Lower != null) row.LowerText = N(start.Lower);
            if (start.Upper != null) row.UpperText = N(start.Upper);
            if (start.Units.Length > 0 && !row.UnitsAreTold) row.Units = start.Units;
        }
        if (KeepPreferences()) StatusText = "Default Info saved. It counts for new variables, and what you changed for those of this model.";
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var picked = await _window!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count == 1 ? picked[0].TryGetLocalPath() : null;
    }

    private async Task LoadLibraryAsync()
    {
        if (_window == null || await PickFolderAsync("Load Library: the folder with .LIB, .LKT or DLL files") is not { } folder) return;
        try
        {
            var (names, others) = await Task.Run(() => UserlibLoader.LoadFolder(folder));
            string found = (names.Count == 1 ? "1 function or procedure" : $"{names.Count} functions and procedures") + (others > 0 ? $" and {others} tables, fluids and DLLs" : "");
            if (!_preferences.LibraryFolders.Contains(folder)
                && await AskAsync("Load Library", $"Loaded {found}.\nUse this folder every time LibreSolvE starts?", "Every time", "Only now") == 0)
            {
                _preferences.LibraryFolders.Add(folder);
                KeepPreferences();
            }
            StatusText = $"Loaded {found} from {folder}";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { ErrorBanner = StatusText = ex.Message; }
    }

    // ----- The macro window -----

    private static readonly FilePickerFileType MacroFiles = new("EES macros (*.emf)") { Patterns = new[] { "*.emf", "*.EMF" } };
    private const string EditorFonts = "Cascadia Code,Consolas,Monospace";
    private string? _macroPath;
    private string _savedMacro = "";
    private Window? _macroWindow;
    private readonly TextBox _macroText = new() { AcceptsReturn = true, FontFamily = EditorFonts, FontSize = 12, Watermark = "Commands of EES macros, one on each line. For example:\nSolve\nSolveTable 'Table 1'" };
    private readonly TextBox _macroLog = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = EditorFonts, FontSize = 12 };

    private ICommand? _playMacroCommand;
    public ICommand PlayMacroCommand => _playMacroCommand ??= new AsyncRelayCommand(ChooseMacroAsync);

    private async Task<string?> PickMacroAsync(string title)
    {
        var files = await _window!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = new[] { MacroFiles, FilePickerFileTypes.All } });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    private async Task ChooseMacroAsync()
    {
        if (_window != null && await MayDiscardMacroAsync() && await PickMacroAsync("Play Macro") is { } path) PlayMacro(path);
    }

    private bool MacroIsSaved => (_macroText.Text ?? "").ReplaceLineEndings("\n") == _savedMacro;

    private async Task<bool> MayDiscardMacroAsync()
    {
        if (MacroIsSaved) return true;
        int choice = await AskAsync("Macro", $"Save the changes to {(_macroPath == null ? "the macro" : Path.GetFileName(_macroPath))}?", "Save", "Don't save", "Cancel");
        return choice == 0 ? await SaveMacroAsync(_macroPath) : choice == 1;
    }

    private void SetMacro(string? path, string text)
    {
        _macroPath = path;
        _macroText.Text = text;
        _savedMacro = text.ReplaceLineEndings("\n");
        if (_macroWindow != null) _macroWindow.Title = path == null ? "Macro" : $"Macro: {Path.GetFileName(path)}";
    }

    private async Task<bool> SaveMacroAsync(string? path)
    {
        if (path == null)
        {
            var file = await (_macroWindow ?? _window!).StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save Macro", SuggestedFileName = Path.GetFileName(_macroPath) ?? "macro.emf", DefaultExtension = ".emf", FileTypeChoices = new[] { MacroFiles } });
            if ((path = file?.TryGetLocalPath()) == null) return false;
        }
        string text = _macroText.Text ?? "";
        try { MacroRunner.WriteFile(path, text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _macroLog.Text = ex.Message; return false; }
        SetMacro(path, text);
        return true;
    }

    private async Task OpenMacroAsync()
    {
        if (!await MayDiscardMacroAsync() || await PickMacroAsync("Open Macro") is not { } path) return;
        try { SetMacro(path, MacroRunner.ReadFile(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { _macroLog.Text = ex.Message; }
    }

    private void ShowMacroWindow()
    {
        if (_macroWindow == null)
        {
            Button Does(string text, Func<Task> action)
            {
                var button = new Button { Content = text };
                button.Click += async (_, _) => await action();
                return button;
            }
            var play = Does("_Play", () => { PlayMacroText(); return Task.CompletedTask; });
            play.HotKey = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F2);
            ToolTip.SetTip(play, "F2");
            var buttons = new WrapPanel
            {
                Children = { play, new Button { Content = "S_top", Command = StopCommand }, Does("_New", async () => { if (await MayDiscardMacroAsync()) SetMacro(null, ""); }), Does("_Open...", OpenMacroAsync), Does("_Save", () => SaveMacroAsync(_macroPath)), Does("Save _As...", () => SaveMacroAsync(null)) }
            };
            buttons.Children.Add(_recordBox);
            ToolTip.SetTip(_recordBox, "Write down what you solve, open and save");
            if (!_recorderReady) _recordBox.IsCheckedChanged += (_, _) => { if (IsRecording) StartRecording(); };
            _recorderReady = true;
            foreach (var button in buttons.Children) button.Margin = new Thickness(0, 0, 8, 8);
            AutomationProperties.SetName(_macroText, "Macro commands");
            AutomationProperties.SetName(_macroLog, "What the macro did");
            var layout = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,6,*"), Children = { buttons, _macroText, new GridSplitter { ResizeDirection = GridResizeDirection.Rows }, _macroLog } };
            for (int i = 0; i < 4; i++) Grid.SetRow(layout.Children[i], i);
            _macroWindow = new Window { Width = 640, Height = 480, Content = layout };
            bool mayClose = false;
            _macroWindow.Closing += async (_, e) =>
            {
                if (mayClose || MacroIsSaved || e.CloseReason != WindowCloseReason.WindowClosing) return;
                e.Cancel = true;
                if (!await MayDiscardMacroAsync()) return;
                mayClose = true;
                _savedMacro = (_macroText.Text ?? "").ReplaceLineEndings("\n");
                _macroWindow.Close();
            };
            _macroWindow.Closed += (_, _) =>
            {
                _recordBox.IsChecked = false;
                buttons.Children.Clear();
                layout.Children.Clear();
                _macroWindow = null;
            };
            if (_window != null) _macroWindow.Show(_window); else _macroWindow.Show();
            _macroText.Focus();
        }
        else _macroWindow.Activate();
        _macroWindow.Title = _macroPath == null ? "Macro" : $"Macro: {Path.GetFileName(_macroPath)}";
    }

    /// <summary>Plays an EES macro on the open model and shows each command as it is carried out.</summary>
    public void PlayMacro(string path)
    {
        ShowMacroWindow();
        try { SetMacro(path, MacroRunner.ReadFile(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { _macroLog.Text = ErrorBanner = ex.Message; return; }
        PlayMacroText();
    }

    private void PlayMacroText()
    {
        if (IsSolving) return;
        string text = _macroText.Text ?? "", name = _macroPath == null ? "Macro" : Path.GetFileName(_macroPath);
        _macroLog.Text = "";
        // A macro can log thousands of lines; the window follows a few times a second.
        var pending = new System.Text.StringBuilder();
        var follow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        void Flush()
        {
            string more;
            lock (pending) { more = pending.ToString(); pending.Clear(); }
            if (more.Length == 0) return;
            _macroLog.Text += more;
            _macroLog.CaretIndex = _macroLog.Text!.Length;
        }
        follow.Tick += (_, _) => { Flush(); if (!IsSolving) follow.Stop(); };
        string before = "";
        WithSession($"Playing {name}", session =>
        {
            before = session.Contents();
            session.MayChangeFiles = true;
            var runner = new MacroRunner(session) { Logged = line => { lock (pending) pending.AppendLine(line); } };
            try { return runner.Run(text) ? null : runner.Error; }
            finally { session.MayChangeFiles = false; }
        }, error =>
        {
            Flush();
            TakeOver(_session!, before);
            ErrorBanner = error == null ? "" : $"{name} stopped at {error}";
            KpiSummary = StatusText = error == null ? $"Played {name}" : $"{name} stopped";
        });
        follow.Start();
    }

    // ----- Autosave -----

    private string? _autosaved;
    private bool _hasAutosave;
    private string _autosavedText = "";
    private int _autosavedDiagram;
    private DateTime _autosaveDue = DateTime.MaxValue;

    private void StartAutosave()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => AutosaveIfDue(DateTime.UtcNow);
        timer.Start();
    }

    /// <summary>Counts from the first change that is not saved.</summary>
    internal void AutosaveIfDue(DateTime now)
    {
        if (_preferences.AutosaveMinutes == 0 || !HasUnsavedChanges || string.IsNullOrWhiteSpace(EquationsVM.EquationText)) { _autosaveDue = DateTime.MaxValue; return; }
        if (_autosaveDue == DateTime.MaxValue) _autosaveDue = now.AddMinutes(_preferences.AutosaveMinutes);
        if (now < _autosaveDue || IsSolving) return;
        _autosaveDue = now.AddMinutes(_preferences.AutosaveMinutes);
        string text = EquationsVM.EquationText!;
        if (_hasAutosave && text == _autosavedText && (Diagram?.Version ?? 0) == _autosavedDiagram && !_tablesChanged && !_variablesChanged) return;
        if (_hasAutosave && _autosaved != _filePath) DropAutosave();
        if (!Autosave.Write(BuildCurrentEesDocument(lenient: true), _filePath)) return;
        (_autosaved, _hasAutosave, _autosavedText, _autosavedDiagram) = (_filePath, true, text, Diagram?.Version ?? 0);
        StatusText = $"Autosaved {DateTime.Now:t}";
    }

    /// <summary>The model is saved, or the user does not want its changes.</summary>
    private void DropAutosave()
    {
        if (_hasAutosave) Autosave.Discard(_autosaved);
        (_hasAutosave, _autosaveDue) = (false, DateTime.MaxValue);
    }

    /// <summary>Asks whether to go on with the copy that an app left behind when it stopped.</summary>
    public async Task OfferAutosavedAsync()
    {
        string path = _filePath;
        if (_window == null || Autosave.LeftBy(path) is not { } copy) return;
        string stopped = path.Length == 0 ? "while a new model was not saved" : $"before {Path.GetFileName(path)} was saved";
        int choice = await AskAsync("Autosave", $"LibreSolvE stopped {stopped}. There is a copy of {File.GetLastWriteTime(copy):g}.", "Open the copy", path.Length == 0 ? "Delete it" : "Keep the saved file", "Decide later");
        if (choice == 2) return;
        if (choice == 0)
        {
            try { LoadDocument(EesBinaryCodec.ReadFile(copy), path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { ErrorBanner = $"The copy cannot be read: {ex.Message}"; return; }
            WindowTitle = $"{(path.Length == 0 ? "Untitled" : Path.GetFileName(path))} (recovered) - LibreSolvE";
            // Nothing of it is in the file yet. This app keeps a copy of its own until it is.
            _savedText = "\0";
            if (!Autosave.Write(EditedDocument(lenient: true), path)) return;
            (_autosaved, _hasAutosave, _autosavedText, _autosavedDiagram) = (path, true, EquationsVM.EquationText ?? "", Diagram?.Version ?? 0);
        }
        try { File.Delete(copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
