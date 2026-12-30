using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>What goes from one model to another or to other people: .VAR, .UNC, .EPT and .TXB files, libraries, recorded macros and distributable programs.</summary>
public partial class MainWindowViewModel
{
    private static FilePickerFileType Kind(string name, string extension) => new(name) { Patterns = new[] { "*" + extension, "*" + extension.ToUpperInvariant() } };

    private async Task<string?> PickOpenAsync(string title, FilePickerFileType kind)
    {
        if (_window == null) return null;
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = new[] { kind, FilePickerFileTypes.All } });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickSaveAsync(string title, FilePickerFileType kind, string extension)
    {
        if (_window == null) return null;
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + extension, DefaultExtension = extension, FileTypeChoices = new[] { kind }, ShowOverwritePrompt = extension != ".var" });
        return file?.TryGetLocalPath();
    }

    /// <summary>A command on files: what goes wrong is shown, and the app goes on.</summary>
    private AsyncRelayCommand OnFiles(Func<Task> action) => new(() => { ErrorBanner = ""; return ShowFailure(action); });

    private async Task ShowFailure(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or InvalidOperationException or ArgumentException or NotSupportedException) { ErrorBanner = StatusText = ex.Message; }
    }

    // ----- Variable information (.VAR) -----

    private ICommand? _openVariablesCommand, _saveVariablesCommand;
    public ICommand OpenVariablesCommand => _openVariablesCommand ??= OnFiles(async () =>
    {
        if (await PickOpenAsync("Open Variable Information", Kind("Variable information", ".var")) is not { } path) return;
        var variables = VariableInfoRows.Select(r => Taken(r, r.GuessText)).ToList();
        int known = VariableFile.Read(File.ReadAllText(path), variables);
        foreach (var (row, v) in VariableInfoRows.Zip(variables))
        {
            var (guess, lower, upper) = v.Entries("-inf", "+inf");
            (row.GuessText, row.LowerText, row.UpperText, row.Display) = (guess, lower, upper, v.Display);
            if (!row.UnitsAreTold) row.Units = v.Units;
            (row.KeyOrder, row.KeyComment) = (v.KeyOrder, v.KeyComment);
        }
        StatusText = known == 0 ? $"{Path.GetFileName(path)} has none of the variables of this model" : $"Took {known} variables from {Path.GetFileName(path)}";
    });

    public ICommand SaveVariablesCommand => _saveVariablesCommand ??= OnFiles(async () =>
    {
        // A guess that nobody chose says nothing about the variable.
        var variables = VariableInfoRows.Select(r => Taken(r, r.GuessText)).ToList();
        if (await PickSaveAsync("Save Variable Information", Kind("Variable information", ".var"), ".var") is not { } path) return;
        File.WriteAllText(path, VariableFile.Text(variables, File.Exists(path) ? File.ReadAllText(path) : null));
        StatusText = $"Saved {Path.GetFileName(path)}";
    });

    private static EesVariableInfo Taken(VariableInfoRowItem row, string guess)
    {
        var v = new EesVariableInfo { Name = row.Name, Units = row.Units == "-" ? "" : row.Units };
        EntriesOf(row, guess).GiveTo(v, lenient: false);
        return v;
    }

    /// <summary>Gives the variables that are hidden the automatic format again.</summary>
    public void ShowHiddenVariables()
    {
        foreach (var row in VariableInfoRows.Where(r => r.Display.Trim().Equals("H", StringComparison.OrdinalIgnoreCase)).ToList()) row.Display = "";
    }

    /// <summary>Makes a variable the last of the key variables, or an ordinary one again.</summary>
    public void SetKey(VariableInfoRowItem row, bool on)
    {
        int was = row.KeyOrder;
        if (on == was > 0) return;
        row.KeyOrder = on ? VariableInfoRows.Max(r => r.KeyOrder) + 1 : 0;
        if (!on) foreach (var other in VariableInfoRows.Where(r => r.KeyOrder > was).ToList()) other.KeyOrder--;
    }

    /// <summary>Changes the places of a key variable and of the one before or after it.</summary>
    public void MoveKey(VariableInfoRowItem row, int by)
    {
        var keys = VariableInfoRows.Where(r => r.KeyOrder > 0).OrderBy(r => r.KeyOrder).ToList();
        int at = keys.IndexOf(row), to = at + by;
        if (at < 0 || to < 0 || to >= keys.Count) return;
        (row.KeyOrder, keys[to].KeyOrder) = (keys[to].KeyOrder, row.KeyOrder);
    }

    /// <summary>Shows the solution in the formats of Variable Info.</summary>
    private void ShowValues(LseExecutionResult result)
    {
        var formats = VariableInfoRows.Where(r => !string.IsNullOrWhiteSpace(r.Display)).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Display, StringComparer.OrdinalIgnoreCase);
        var keys = VariableInfoRows.Where(r => r.KeyOrder > 0).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => ((int, string)?)(g.First().KeyOrder, g.First().KeyComment), StringComparer.OrdinalIgnoreCase);
        SolutionVM.UpdateResults(result.Succeeded ? result.Store : null, withArrays: DisplayDirectives.Of(result).ArraysInSolution != false, VariableLook.WithFormats(result, name => formats.GetValueOrDefault(name), name => keys.GetValueOrDefault(name)), !result.Succeeded);
    }

    // ----- Uncertainty information (.UNC) -----

    private ICommand? _openUncertaintyCommand, _saveUncertaintyCommand;
    public ICommand OpenUncertaintyCommand => _openUncertaintyCommand ??= OnFiles(async () =>
    {
        if (await PickOpenAsync("Open Uncertainty Information", Kind("Uncertainty information", ".unc")) is not { } path) return;
        (UncTarget, UncInputs) = UncertaintyFile.Read(File.ReadAllText(path));
        StatusText = $"Opened {Path.GetFileName(path)}";
    });

    public ICommand SaveUncertaintyCommand => _saveUncertaintyCommand ??= OnFiles(async () =>
    {
        if (await PickSaveAsync("Save Uncertainty Information", Kind("Uncertainty information", ".unc"), ".unc") is not { } path) return;
        File.WriteAllText(path, UncertaintyFile.Text(UncTarget, UncInputs));
        StatusText = $"Saved {Path.GetFileName(path)}";
    });

    // ----- Textbook (.TXB) -----

    private Textbook? _textbook;
    public string TextbookTitle => (_textbook?.Title ?? "").Replace("_", "__");
    public bool HasTextbook => _textbook != null;
    private ICommand? _loadTextbookCommand;
    public ICommand LoadTextbookCommand => _loadTextbookCommand ??= OnFiles(async () =>
    {
        if (await PickOpenAsync("Load Textbook", Kind("Textbook index", ".txb")) is not { } path) return;
        SetTextbook(Textbook.Read(path));
        StatusText = $"The menu {_textbook!.Title} has the problems";
    });

    private void SetTextbook(Textbook book)
    {
        _textbook = book;
        OnPropertyChanged(nameof(TextbookTitle));
        OnPropertyChanged(nameof(HasTextbook));
        TextbookLoaded?.Invoke(book);
    }

    internal Action<Textbook>? TextbookLoaded { get; set; }

    /// <summary>At the start: the index that was named, or else the one in the library folders, as in EES.</summary>
    internal async Task FindTextbookAsync(string? named)
    {
        try
        {
            if (named != null)
            {
                SetTextbook(Textbook.Read(named));
                if (FirstProblem(_textbook!.Entries) is { } first) OpenRecent(first);
            }
            else if (await Task.Run(() => Textbook.InLibraries(null)) is { } found && _textbook == null) SetTextbook(found);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ErrorBanner = ex.Message; }
        static string? FirstProblem(IEnumerable<TextbookEntry> entries) => entries.Select(e => e.File != null && File.Exists(e.File) ? e.File : FirstProblem(e.Entries)).FirstOrDefault(f => f != null);
    }

    internal void OpenProblem(TextbookEntry entry)
    {
        if (entry.File is not { } file) return;
        if (!File.Exists(file)) { ErrorBanner = $"{Path.GetFileName(file)} is not in {Path.GetDirectoryName(file)}."; return; }
        OpenRecent(file);
    }

    /// <summary>The explanation of a problem: a text or a page that the computer's own reader shows.</summary>
    internal async Task OpenExplanationAsync(string path)
    {
        string kind = Path.GetExtension(path).ToLowerInvariant();
        // An index comes from someone else: it may show a document, not start a program.
        if (!File.Exists(path) || kind is not (".txt" or ".htm" or ".html" or ".pdf")) { ErrorBanner = $"{Path.GetFileName(path)} cannot be shown."; return; }
        if (_window == null || !await _window.Launcher.LaunchFileInfoAsync(new FileInfo(path))) ErrorBanner = $"No program shows {path}.";
    }

    // ----- Library Manager -----

    private ICommand? _libraryManagerCommand;
    public ICommand LibraryManagerCommand => _libraryManagerCommand ??= OnFiles(async () =>
    {
        if (_window == null) return;
        string? folder = string.IsNullOrEmpty(_filePath) ? null : Path.GetDirectoryName(Path.GetFullPath(_filePath));
        var files = await Task.Run(() => UserlibLoader.AllFiles(folder));
        if (files.Count == 0)
        {
            if (await AskAsync("Library Manager", "There are no library files yet. Files in a Userlib folder next to the model or the program, and in the folders that you load, are listed here.", "Load Library...", "Close") == 0) LoadLibraryCommand.Execute(null);
            return;
        }
        var boxes = new List<(string Path, CheckBox Box)>();
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var group in files.GroupBy(f => Path.GetDirectoryName(f.Path)))
        {
            list.Children.Add(new TextBlock { Text = group.Key, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 2), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            foreach (var (path, defines, used) in group.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                var row = new StackPanel { Children = { new TextBlock { Text = Path.GetFileName(path) } } };
                if (defines.Length > 0) row.Children.Add(new TextBlock { Text = defines, FontSize = 11, Opacity = 0.75, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, MaxWidth = 430, HorizontalAlignment = HorizontalAlignment.Left });
                var box = new CheckBox { Content = row, IsChecked = used };
                Avalonia.Automation.AutomationProperties.SetName(box, Path.GetFileName(path));
                if (defines.Length > 60) ToolTip.SetTip(box, defines);
                boxes.Add((path, box));
                list.Children.Add(box);
            }
        }
        Button all = new() { Content = "All" }, none = new() { Content = "None" };
        all.Tag = () => boxes.ForEach(b => b.Box.IsChecked = true);
        none.Tag = () => boxes.ForEach(b => b.Box.IsChecked = false);
        var dialog = SmallDialog.Build("Library Manager", 540, new (string, Control)[]
        {
            ("", Note("Models can use the files that are ticked, now and every time LibreSolvE starts.")), ("", new ScrollViewer { Content = list, MaxHeight = 420 })
        }, () =>
        {
            var listed = boxes.Select(b => b.Path).ToHashSet();
            // Files of folders that are not here now keep their state.
            _preferences.SkippedLibraries = _preferences.SkippedLibraries.Where(f => !listed.Contains(f)).Concat(boxes.Where(b => b.Box.IsChecked != true).Select(b => b.Path)).ToList();
        }, all, none);
        if (await dialog.ShowDialog<bool>(_window) && KeepPreferences()) StatusText = $"{boxes.Count(b => b.Box.IsChecked == true)} of {boxes.Count} library files in use";
    });

    // ----- Recording a macro -----

    private readonly CheckBox _recordBox = new() { Content = "Record", VerticalAlignment = VerticalAlignment.Center };
    private string _recordedText = "";
    private bool _recorderReady;

    private bool IsRecording => _recordBox.IsChecked == true;

    /// <summary>Adds what the user did to the macro, while it is recorded.</summary>
    private void Record(string command)
    {
        if (!IsRecording) return;
        string text = (_macroText.Text ?? "").TrimEnd('\n', '\r');
        string equations = EquationsVM.EquationText ?? "";
        // A macro works on a model that is saved, so changed equations are a remark in it.
        if (equations != _recordedText && _recordedText.Length > 0 && !command.StartsWith("Open ", StringComparison.Ordinal)) command = "{The equations were changed here.}\n" + command;
        _recordedText = equations;
        _macroText.Text = (text.Length == 0 ? "" : text + "\n") + command + "\n";
        _macroText.CaretIndex = _macroText.Text.Length;
    }

    private void StartRecording()
    {
        _recordedText = EquationsVM.EquationText ?? "";
        if (string.IsNullOrWhiteSpace(_macroText.Text) && File.Exists(_filePath)) Record(MacroText.Open(Path.GetFullPath(_filePath)));
        StatusText = "Recording: what you solve, open and save becomes a macro";
    }

    // ----- Plot templates (.EPT) -----

    private async Task PlotTemplateAsync(SessionPlot plot, bool save)
    {
        var kind = Kind("Plot template", ".ept");
        if (save)
        {
            if (await PickSaveAsync("Save Plot Template", kind, ".ept") is not { } path) return;
            File.WriteAllText(path, PlotTemplate.Text(plot));
            StatusText = $"Saved {Path.GetFileName(path)}";
        }
        else if (await PickOpenAsync("Apply Plot Template", kind) is { } path)
        {
            PlotTemplate.Apply(File.ReadAllText(path), plot);
            PlotsChanged(_session!);
        }
    }

    // ----- Make Distributable Program -----

    private ICommand? _distributeCommand;
    public ICommand DistributeCommand => _distributeCommand ??= OnFiles(async () =>
    {
        if (_window == null) return;
        if (HasUnsavedChanges && !string.IsNullOrWhiteSpace(EquationsVM.EquationText)) { await SaveFileAsync(); if (HasUnsavedChanges) return; }
        var models = new ObservableCollection<string>(File.Exists(_filePath) ? new[] { Path.GetFullPath(_filePath) } : Array.Empty<string>());
        var list = new ListBox { ItemsSource = models, Height = 130 };
        Avalonia.Automation.AutomationProperties.SetName(list, "Models");
        TextBox title = new() { Text = File.Exists(_filePath) ? Path.GetFileNameWithoutExtension(_filePath) : "Models" }, target = new() { Watermark = "A new folder" };
        var with = new CheckBox { Content = $"With LibreSolvE for {(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux")}, for people who do not have it", IsChecked = true };
        Button add = new() { Content = "Add models..." }, remove = new() { Content = "Remove" }, browse = new() { Content = "Browse..." };
        remove.Click += (_, _) => { if (list.SelectedItem is string chosen) models.Remove(chosen); };
        var into = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { target, browse } };
        Grid.SetColumn(browse, 1);
        browse.Margin = new Thickness(6, 0, 0, 0);
        string start = "";
        var dialog = SmallDialog.Build("Make Distributable Program", 560, "Make", new (string, Control)[]
        {
            ("", Note("Puts models in a folder that other people can copy and start. The files that the models name go with them.")),
            ("Title of the menu", title), ("", list), ("", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, remove } }), ("Folder", into), ("", with)
        }, () =>
        {
            if (string.IsNullOrWhiteSpace(target.Text)) throw new FormatException("Name a folder.");
            if (string.IsNullOrWhiteSpace(title.Text)) throw new FormatException("Give the menu a title.");
            try { start = Distribution.Make(target.Text.Trim(), title.Text.Trim(), models.ToList(), with.IsChecked == true ? ProgramFile() : null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { throw new FormatException(ex.Message, ex); }
        });
        add.Click += async (_, _) =>
        {
            var picked = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Models", AllowMultiple = true, FileTypeFilter = new[] { new FilePickerFileType("Models") { Patterns = new[] { "*.ees", "*.EES", "*.lse" } } } });
            foreach (string path in picked.Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => !models.Contains(p))) models.Add(path);
        };
        browse.Click += async (_, _) => { if (await PickFolderAsync("Folder for the program") is { } folder) target.Text = Path.Combine(folder, title.Text is { Length: > 0 } name ? name : "Models"); };
        if (await dialog.ShowDialog<bool>(_window)) StatusText = $"Made {start}";
    });

    /// <summary>The program that runs; one that is started through dotnet has a starter beside its library.</summary>
    private static string ProgramFile()
    {
        string running = Process.GetCurrentProcess().MainModule?.FileName ?? Environment.ProcessPath ?? "";
        if (!Path.GetFileNameWithoutExtension(running).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return running;
        string beside = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "lse-gui.exe" : "lse-gui");
        return File.Exists(beside) ? beside : throw new InvalidOperationException("The program file of LibreSolvE was not found.");
    }
}
