using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.GUI.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace LibreSolvE.GUI.ViewModels;

/// <summary>The Diagram windows of the model.</summary>
public partial class MainWindowViewModel : IDiagramUser
{

    private Diagram? Diagram => _loadedEesDocument?.Diagram;
    public bool HasDiagram => Diagram != null;
    public bool HasNoDiagram => Diagram == null;
    public IDiagramUser DiagramUser => this;

    private DiagramScene? _diagramScene;
    public DiagramScene? DiagramScene { get => _diagramScene; private set => SetProperty(ref _diagramScene, value); }

    public ObservableCollection<string> DiagramWindowNames { get; } = new();
    public bool HasChildDiagrams => DiagramWindowNames.Count > 1;
    private int _diagramWindow;
    public int SelectedDiagramWindow
    {
        get => _diagramWindow;
        set { if (value >= 0 && SetProperty(ref _diagramWindow, value)) DrawDiagram(); }
    }

    public IReadOnlyList<string> DiagramZooms { get; } = new[] { "Fit", "75%", "100%", "150%", "200%" };
    private string _selectedDiagramZoom = "Fit";
    public string SelectedDiagramZoom
    {
        get => _selectedDiagramZoom;
        set { if (SetProperty(ref _selectedDiagramZoom, value ?? "Fit")) OnPropertyChanged(nameof(DiagramZoom)); }
    }
    public double DiagramZoom => double.TryParse(_selectedDiagramZoom.TrimEnd('%'), out double percent) ? percent / 100 : 0;

    private bool _isEditingDiagram, _solvesOnInput;
    /// <summary>Items can be moved, changed and added; EES calls this development mode.</summary>
    public bool IsEditingDiagram { get => _isEditingDiagram; set { if (SetProperty(ref _isEditingDiagram, value)) { StopAnimation(); Diagram?.ForgetChanges(); DrawDiagram(); } } }
    /// <summary>Solves whenever a control changes, without the Calculate button.</summary>
    public bool SolvesOnInput { get => _solvesOnInput; set => SetProperty(ref _solvesOnInput, value); }

    private ICommand? _showDiagram, _startDiagram, _saveDiagram, _resetDiagram, _play;
    public ICommand ShowDiagramWindowCommand => _showDiagram ??= new RelayCommand(() => ShowDiagram(0));
    public ICommand StartDiagramCommand => _startDiagram ??= new RelayCommand(() =>
    {
        _loadedEesDocument ??= EditedDocument(lenient: true);
        _loadedEesDocument.StartDiagram().IsShown = true;
        OpenDiagram(false);
        Show("Diagram");
        IsEditingDiagram = true;
    });
    public ICommand SaveDiagramCommand => _saveDiagram ??= new AsyncRelayCommand(() => ShowFailure(SaveDiagramAsync));
    public ICommand ResetDiagramInputsCommand => _resetDiagram ??= new RelayCommand(() => { Diagram?.ResetInputs(); DrawDiagram(); });
    public ICommand PlayDiagramCommand => _play ??= new RelayCommand(() => { if (_frames.IsEnabled) StopAnimation(); else Animate(1); });

    /// <summary>A model was opened: shows its Diagram, in front when it was in front in EES.</summary>
    private void OpenDiagram(bool front)
    {
        StopAnimation();
        (_isEditingDiagram, _diagramWindow, _diagramValues) = (false, 0, null);
        DiagramWindowNames.Clear();
        foreach (var window in Diagram?.Windows ?? Array.Empty<DiagramWindow>()) DiagramWindowNames.Add(window.Name);
        foreach (string property in new[] { nameof(HasDiagram), nameof(HasNoDiagram), nameof(HasChildDiagrams), nameof(SelectedDiagramWindow), nameof(IsEditingDiagram), nameof(CanAnimate) }) OnPropertyChanged(property);
        DrawDiagram();
        if (front && Diagram is { IsInFront: true }) Show("Diagram");
        else if (Diagram == null && ActiveWindow == "Diagram") Show("Solution");
    }

    private DiagramValues? _diagramValues;

    private void DrawDiagram()
    {
        if (Diagram is not { } diagram) { DiagramScene = null; return; }
        var values = _diagramValues ?? DiagramValues.Of(_loadedEesDocument!, _lastResult is { Succeeded: true } solved ? solved.Store : null);
        int window = Math.Clamp(_diagramWindow, 0, diagram.Windows.Count - 1);
        var plots = PlotViewModels.Where(p => p.Drawing != null).Select(p => p.Drawing).ToList();
        DiagramScene = Core.Diagrams.DiagramScene.Build(diagram, window, values, n => n >= 1 && n <= plots.Count ? plots[n - 1] : null, showHidden: IsEditingDiagram);
    }

    private void ShowDiagram(int window)
    {
        Show("Diagram");
        if (Diagram is not { } diagram) return;
        // EES reads the controls only while the window is open; opening it here has the same effect.
        diagram.IsShown = true;
        if (window < diagram.Windows.Count) SelectedDiagramWindow = window;
    }

    // ------------------------------------------------------------------ controls

    private void Change(Action change)
    {
        try { change(); }
        catch (ArgumentException wrong) { ErrorBanner = wrong.Message; DrawDiagram(); return; }
        ErrorBanner = "";
        _diagramValues = null;
        if (Diagram != null) Diagram.IsShown = true;
        // The control that raised the event is replaced by the new drawing, so it has to be done with the event first.
        Dispatcher.UIThread.Post(() => { DrawDiagram(); if (SolvesOnInput) RunFile(); });
    }

    void IDiagramUser.Entered(DiagramItem item, string text)
    {
        if (item.IsSlider)
        {
            // The slider stays as it is while it is pulled.
            try { Diagram!.Enter(item, text); } catch (ArgumentException) { return; }
            _sliderPause.Stop();
            _sliderPause.Start();
            return;
        }
        Change(() => Diagram!.Enter(item, text));
    }

    private readonly DispatcherTimer _sliderPause = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _frames = new() { Interval = TimeSpan.FromMilliseconds(60) };

    /// <summary>Called once, when the window is there.</summary>
    private void StartDiagramTimers()
    {
        _sliderPause.Tick += (_, _) => { _sliderPause.Stop(); Change(() => { }); };
        _frames.Tick += (_, _) => NextFrame();
    }

    void IDiagramUser.Chosen(DiagramItem item, int choice) => Change(() => Diagram!.Choose(item, choice));
    void IDiagramUser.Checked(DiagramItem item, bool on) => Change(() => Diagram!.Check(item, on));
    void IDiagramUser.OpenWindow(int number) => ShowDiagram(number);
    (double Low, double High) IDiagramUser.LimitsOf(DiagramItem item) => Diagram!.LimitsOf(item, _diagramValues);

    async void IDiagramUser.PickFile(DiagramItem item)
    {
        if (await ChooseFileAsync("Choose a file", FilePickerFileTypes.All) is { } path) Change(() => Diagram!.Enter(item, path));
    }

    private async Task<string?> ChooseFileAsync(string title, params FilePickerFileType[] types)
    {
        if (_window == null) return null;
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = types });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    private static readonly FilePickerFileType InputFiles = new("Diagram inputs (*.var)") { Patterns = new[] { "*.var", "*.VAR" } };

    async void IDiagramUser.Pressed(DiagramItem button)
    {
        StopAnimation();
        var request = DiagramRequest.Of(button);
        string folder = Path.GetDirectoryName(ModelPath)!;
        string Local() => ModelFiles.Resolve(request.Target, folder);
        try
        {
            switch (request.Kind)
            {
                case DiagramRequestKind.Solve: RunFile(); break;
                case DiagramRequestKind.SolveTable:
                    if (_loadedEesDocument is { ParametricTables.Count: > 0 } doc) SelectedParametricTable = doc.ParametricTables[Math.Clamp(request.Number, 1, doc.ParametricTables.Count) - 1].Name;
                    RunParametric();
                    break;
                case DiagramRequestKind.MinMax: MinMaxCommand.Execute(null); break;
                case DiagramRequestKind.MinMaxTable: MinMaxTableCommand.Execute(null); break;
                case DiagramRequestKind.Uncertainty: UncertaintyCommand.Execute(null); break;
                case DiagramRequestKind.UncertaintyTable: UncertaintyTableCommand.Execute(null); break;
                case DiagramRequestKind.Update: DrawDiagram(); break;
                case DiagramRequestKind.Reset: Diagram!.ResetInputs(); DrawDiagram(); break;
                case DiagramRequestKind.Animate: Animate(request.Number); break;
                case DiagramRequestKind.ShowPlot: ShowPlotsWindowCommand.Execute(null); break;
                case DiagramRequestKind.ShowDiagram: ShowDiagram(request.Number); break;
                case DiagramRequestKind.PlayMacro: PlayMacro(request.Target); break;
                case DiagramRequestKind.OpenLookup:
                    _activeLookupTables.AddTable(LookupTableStore.LoadFile(Local()));
                    RefreshLookupTableList();
                    StatusText = $"Opened table {Path.GetFileName(request.Target)}";
                    break;
                case DiagramRequestKind.OpenModel:
                    string? model = request.Target.Contains('*') ? await ChooseFileAsync("Open", new FilePickerFileType("EES files (*.ees)") { Patterns = new[] { "*.ees", "*.EES" } }) : Local();
                    if (model != null && await MayDiscardAsync()) { DropSession(); LoadModelFromDisk(model); }
                    break;
                case DiagramRequestKind.SaveInputs:
                    if (_window == null) break;
                    var to = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save Inputs", SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + ".var", DefaultExtension = "var", FileTypeChoices = new[] { InputFiles } });
                    if (to?.TryGetLocalPath() is { } file) { await File.WriteAllTextAsync(file, Diagram!.InputsText()); StatusText = $"Saved inputs: {Path.GetFileName(file)}"; }
                    break;
                case DiagramRequestKind.LoadInputs:
                    if (await ChooseFileAsync("Load Inputs", InputFiles) is { } from)
                    {
                        string text = await File.ReadAllTextAsync(from);
                        Change(() => StatusText = $"{Diagram!.TakeInputs(text)} inputs from {Path.GetFileName(from)}");
                    }
                    break;
                case DiagramRequestKind.OpenFile:
                    string target = request.Target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? request.Target : Local();
                    if (!target.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !File.Exists(target)) throw new FileNotFoundException($"'{request.Target}' is not on this computer.");
                    if (await AskAsync("Link", $"Open {target}?", "Open", "Cancel") == 0) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    break;
                case DiagramRequestKind.Print: Print(_diagramWindow == 0 ? "Diag" : $"Diag{_diagramWindow + 1}"); break;
            }
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or ArgumentException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { ErrorBanner = failure.Message; }
    }

    private async Task SaveDiagramAsync()
    {
        if (_window == null || _loadedEesDocument == null || Diagram == null) return;
        var to = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save Diagram", SuggestedFileName = Path.GetFileNameWithoutExtension(ModelPath) + "-diagram.svg", DefaultExtension = "svg", FileTypeChoices = new[] { new FilePickerFileType("SVG picture") { Patterns = new[] { "*.svg" } } } });
        if (to?.TryGetLocalPath() is not { } path) return;
        var session = new ModelSession(_loadedEesDocument, ModelPath);
        await File.WriteAllTextAsync(path, session.DiagramSvg(_diagramWindow, _diagramValues ?? DiagramValues.Of(_loadedEesDocument, _lastResult?.Store)));
        StatusText = $"Saved: {Path.GetFileName(path)}";
    }

    // ------------------------------------------------------------------ animation

    private IReadOnlyList<DiagramValues> _run = Array.Empty<DiagramValues>();
    private int _frame;
    public bool CanAnimate => Diagram != null && _loadedEesDocument?.ParametricTables.Any(t => t.Rows.Count > 1) == true;
    public string PlayLabel => _frames.IsEnabled ? "■ Stop" : "▶ Animate";

    /// <summary>Shows the runs of a table one after the other. A table that was not solved yet is solved first.</summary>
    private void Animate(int table)
    {
        if (_loadedEesDocument is not { ParametricTables.Count: > 0 } doc) { ErrorBanner = "An animation shows the runs of a Parametric table, and this model has none."; return; }
        table = Math.Clamp(table, 1, doc.ParametricTables.Count);
        var chosen = doc.ParametricTables[table - 1];
        WithSession($"Solving {chosen.Name}", session =>
        {
            if (session.TableResult?.TableName != chosen.Name) session.SolveTable(session.Document.ParametricTables[table - 1]);
            return session.DiagramFrames(table);
        }, frames =>
        {
            if (frames.Count == 0) { ErrorBanner = $"No run of {chosen.Name} solved."; return; }
            (_run, _frame) = (frames, 0);
            KpiSummary = StatusText = $"{frames.Count} runs of {chosen.Name}";
            _frames.Start();
            OnPropertyChanged(nameof(PlayLabel));
        });
    }

    private void NextFrame()
    {
        if (_frame >= _run.Count) { StopAnimation(); return; }
        _diagramValues = _run[_frame++];
        DrawDiagram();
    }

    private void StopAnimation()
    {
        if (!_frames.IsEnabled) return;
        _frames.Stop();
        OnPropertyChanged(nameof(PlayLabel));
    }

    // ------------------------------------------------------------------ editing

    IReadOnlyList<DiagramItem>? IDiagramUser.Arrange(Func<Diagram, IReadOnlyList<DiagramItem>?> change, bool begins)
    {
        if (Diagram is not { } diagram) return null;
        if (begins) { diagram.BeginChange(); ErrorBanner = ""; }
        try { return change(diagram); }
        catch (Exception wrong) when (wrong is ArgumentException or InvalidOperationException) { StatusText = wrong.Message; return null; }
        finally { DrawDiagram(); }
    }

    void IDiagramUser.TakeBack(bool again)
    {
        if (Diagram is not { } diagram) return;
        StatusText = (again ? diagram.Redo() : diagram.Undo()) ? again ? "Done again" : "Taken back" : again ? "Nothing to do again" : "Nothing to take back";
        DrawDiagram();
    }

    private ICommand? _undoDiagram;
    public ICommand UndoDiagramCommand => _undoDiagram ??= new RelayCommand(() => ((IDiagramUser)this).TakeBack(false));

    void IDiagramUser.Edit(DiagramItem item) => EditItem(item, isNew: false);

    private async void EditItem(DiagramItem item, bool isNew)
    {
        if (_window == null) return;
        if (!isNew) Diagram!.BeginChange();
        var known = _loadedEesDocument!.Variables.Concat(VariableInfoRows.Select(r => new EesVariableInfo { Name = r.Name, Units = r.Units })).Concat((_lastResult?.VariableNames ?? Array.Empty<string>()).Select(n => new EesVariableInfo { Name = n })).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).OrderBy(v => v.Name, VariableNameOrder.Instance).ToList();
        if (!await new DiagramItemDialog(Diagram!, item, known).ShowDialog<bool>(_window) && isNew) Diagram!.Remove(item);
        // A new input box starts at the value that the variable has now.
        else if (isNew && item is { Kind: DiagramKind.Input, IsText: false, Variable: { } name } && DiagramValues.Of(_loadedEesDocument, _lastResult?.Store).Number(name) is { } now)
            Diagram!.Enter(item, now.ToString("G10", CultureInfo.InvariantCulture));
        DrawDiagram();
    }

    private async void AddPicture(double top)
    {
        var kinds = new FilePickerFileType("Pictures") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp", "*.emf", "*.wmf", "*.PNG", "*.JPG", "*.BMP", "*.EMF", "*.WMF" } };
        if (await ChooseFileAsync("Add a picture", kinds) is not { } path || Diagram is not { } diagram) return;
        try
        {
            if (Path.GetExtension(path).ToLowerInvariant() is ".emf" or ".wmf") diagram.AddPicture(await File.ReadAllBytesAsync(path), _diagramWindow, 24, top);
            else diagram.AddPicture(PixelsOf(path), _diagramWindow, 24, top);
            DrawDiagram();
        }
        catch (Exception wrong) when (wrong is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) { ErrorBanner = $"{Path.GetFileName(path)} cannot be used as a picture: {wrong.Message}"; }
    }

    /// <summary>The pixels as an .EES file has them, on white: it knows no half transparent ones. Large photos become smaller.</summary>
    private static int[,] PixelsOf(string path)
    {
        const int most = 1600;
        using var read = new Bitmap(path);
        double fit = Math.Min(1, (double)most / Math.Max(read.PixelSize.Width, read.PixelSize.Height));
        var size = new Avalonia.PixelSize(Math.Max(1, (int)(read.PixelSize.Width * fit)), Math.Max(1, (int)(read.PixelSize.Height * fit)));
        using var drawn = new RenderTargetBitmap(size);
        using (var context = drawn.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.White, new Avalonia.Rect(size.ToSize(1)));
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality })) context.DrawImage(read, new Avalonia.Rect(size.ToSize(1)));
        }
        var bytes = new byte[4 * size.Width * size.Height];
        var held = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { drawn.CopyPixels(new Avalonia.PixelRect(size), held.AddrOfPinnedObject(), bytes.Length, 4 * size.Width); }
        finally { held.Free(); }
        int red = drawn.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 2;
        var pixels = new int[size.Width, size.Height];
        for (int y = 0; y < size.Height; y++)
            for (int x = 0; x < size.Width; x++)
            {
                int at = 4 * (y * size.Width + x);
                pixels[x, y] = bytes[at + red] << 16 | bytes[at + 1] << 8 | bytes[at + 2 - red];
            }
        return pixels;
    }

    public IReadOnlyList<string> NewDiagramItems { get; } = new[] { "Add…", "Text", "Input variable", "Output variable", "Line", "Box", "Ellipse", "Calculate button", "Check box", "Radio buttons", "Polygon", "Picture from a file" };
    private int _newDiagramItem;
    public int NewDiagramItem
    {
        get => _newDiagramItem;
        set
        {
            if (value <= 0 || Diagram is not { } diagram) return;
            var kind = value switch { 1 => DiagramKind.Text, 2 => DiagramKind.Input, 3 => DiagramKind.Output, 4 => DiagramKind.Line, 5 => DiagramKind.Box, 6 => DiagramKind.Ellipse, 7 => DiagramKind.CalculateButton, 8 => DiagramKind.CheckBox, 9 => DiagramKind.RadioGroup, _ => DiagramKind.Polygon };
            // Below what is there already.
            double top = 24;
            while (diagram.Items.Any(i => i.Window == _diagramWindow && Math.Abs(i.Rect.Top - top) < 24 && i.Rect.Left < 200)) top += 32;
            diagram.BeginChange();
            if (value == NewDiagramItems.Count - 1) AddPicture(top);
            else
            {
                var item = diagram.Add(kind, _diagramWindow, 24, top);
                DrawDiagram();
                if (kind != DiagramKind.Polygon) EditItem(item, isNew: true);
            }
            // Back to "Add…", after the list is done with the choice.
            Dispatcher.UIThread.Post(() => { _newDiagramItem = -1; OnPropertyChanged(nameof(NewDiagramItem)); _newDiagramItem = 0; OnPropertyChanged(nameof(NewDiagramItem)); });
        }
    }
}
