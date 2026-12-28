using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

public enum DiagramRequestKind { None, Solve, SolveTable, MinMax, MinMaxTable, Uncertainty, UncertaintyTable, Update, Reset, Animate, ShowPlot, ShowDiagram, OpenModel, OpenLookup, OpenFile, PlayMacro, SaveInputs, LoadInputs, Print }

/// <summary>What a button on a Diagram window asks for.</summary>
/// <param name="Target">A file, or the parameters of a macro after its name.</param>
/// <param name="Number">A table, plot or Diagram window. Tables and plots count from 1.</param>
public sealed record DiagramRequest(DiagramRequestKind Kind, string Target = "", int Number = 0)
{
    public static DiagramRequest Of(DiagramItem button) => button.Kind switch
    {
        DiagramKind.CalculateButton => new(button.Action switch
        {
            CalculateAction.SolveTable => DiagramRequestKind.SolveTable, CalculateAction.MinMax => DiagramRequestKind.MinMax, CalculateAction.MinMaxTable => DiagramRequestKind.MinMaxTable,
            CalculateAction.Uncertainty => DiagramRequestKind.Uncertainty, CalculateAction.UncertaintyTable => DiagramRequestKind.UncertaintyTable, CalculateAction.Update => DiagramRequestKind.Update,
            CalculateAction.Reset => DiagramRequestKind.Reset, CalculateAction.Animation => DiagramRequestKind.Animate, _ => DiagramRequestKind.Solve
        }, Number: button.Number),
        DiagramKind.PlotButton => new(DiagramRequestKind.ShowPlot, Number: button.Number),
        DiagramKind.SaveButton => new(DiagramRequestKind.SaveInputs, button.Argument),
        DiagramKind.LoadButton => new(DiagramRequestKind.LoadInputs, button.Argument),
        DiagramKind.HelpButton => new(DiagramRequestKind.OpenFile, button.Argument),
        DiagramKind.PrintButton => new(DiagramRequestKind.Print),
        DiagramKind.Movie => new(DiagramRequestKind.OpenFile, button.Caption),
        DiagramKind.LinkButton => button.Target switch
        {
            LinkTarget.EesFile => new(DiagramRequestKind.OpenModel, button.Argument),
            LinkTarget.ChildWindow => new(DiagramRequestKind.ShowDiagram, Number: int.TryParse(button.Argument, out int n) ? n : 0),
            LinkTarget.Macro => new(DiagramRequestKind.PlayMacro, button.Argument),
            LinkTarget.LookupFile => new(DiagramRequestKind.OpenLookup, button.Argument),
            _ => new(DiagramRequestKind.OpenFile, button.Argument)
        },
        _ => new(DiagramRequestKind.None)
    };

    /// <summary>What it is about, for a message.</summary>
    public override string ToString() => Kind switch
    {
        DiagramRequestKind.ShowPlot => $"plot {Number}", DiagramRequestKind.ShowDiagram => $"Diagram window {Number}",
        _ => Target.Length > 0 ? Target : Regex.Replace(Kind.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant()
    };
}

public sealed partial class ModelSession
{
    public Diagram Diagram => Document.Diagram ?? throw new InvalidOperationException("The model has no Diagram window.");

    /// <summary>What the Diagram shows: the last solution, or the values saved in the file.</summary>
    public DiagramValues DiagramValues => DiagramValues.Of(Document, Solution is { Succeeded: true } solved ? solved.Store : null);

    /// <summary>A Diagram window by its name or number; 0 is the main one.</summary>
    public int DiagramWindow(string name) => name.Trim().Length == 0 ? 0
        : Diagram.Windows.FirstOrDefault(w => w.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))?.Number
        ?? (int.TryParse(name, out int number) && number >= 0 && number < Diagram.Windows.Count ? number : throw new KeyNotFoundException($"There is no Diagram window '{name}'. There {(Diagram.Windows.Count == 1 ? "is" : "are")} {string.Join(", ", Diagram.Windows.Select(w => $"'{w.Name}'"))}."));

    /// <summary>A Diagram window as it is now, or as a frame of an animation.</summary>
    public DiagramScene DrawDiagram(int window = 0, DiagramValues? values = null, bool withControls = false, bool showHidden = false) =>
        DiagramScene.Build(Diagram, window, values ?? DiagramValues, number => number >= 1 && number <= Plots.Count ? Plots[number - 1].Data : null, withControls, showHidden);

    /// <summary>A Diagram window as a picture, with its controls.</summary>
    public string DiagramSvg(int window = 0, DiagramValues? values = null)
    {
        var scene = DrawDiagram(window, values, withControls: true);
        return SvgPlotRenderer.RenderToSvg(scene.Items, scene.Width, scene.Height, Diagram.Windows[window].Name);
    }

    /// <summary>The controls and values of a Diagram window, a line for each.</summary>
    public IEnumerable<string> DescribeDiagram(int window)
    {
        var scene = DrawDiagram(window);
        foreach (var control in scene.Controls.OrderBy(c => Math.Round(c.Rect.Top / 12)).ThenBy(c => c.Rect.Left))
            yield return control.Kind switch
            {
                ControlKind.Entry => $"[entry]  {control.Item!.Variable} = {control.Text}{(control.Item.VariableUnits is { Length: > 0 } u ? $" [{u}]" : "")}",
                ControlKind.Slider => $"[slider] {control.Item!.Variable} = {control.Text} ({Diagram.LimitsOf(control.Item).Low:G6} to {Diagram.LimitsOf(control.Item).High:G6})",
                ControlKind.List => $"[list]   {control.Item!.Variable} = {control.Item.Choices[control.Item.Choice]}   ({string.Join(" | ", control.Item.Choices)})",
                ControlKind.CheckBox => $"[{(control.Item!.IsChecked ? "x" : " ")}] {control.Text}",
                ControlKind.RadioGroup => string.Join("  ", control.Item!.Choices.Select((c, i) => $"({(i == control.Item.Choice ? "*" : " ")}) {c}")),
                ControlKind.HotArea => $"[area]   opens {control.Text}",
                _ => $"[button] {PlotMarkup.Plain(control.Text)}"
            };
        foreach (var (item, _) in scene.Places)
            if (item.Kind == DiagramKind.Output && item.Variable is { } name && scene.Controls.All(c => c.Item != item))
                yield return $"{name} = {(item.IsText ? DiagramValues.Text(name) : DiagramValues.Number(name) is { } v ? DiagramScene.Number(v, item.Format) : null) ?? item.Caption}{(DiagramValues.Units(name) is { Length: > 0 } units ? $" [{units}]" : "")}";
    }

    /// <summary>
    /// Sets a control, named by its variable, its name or its caption: a value or an entry of a list, on or off for a check box,
    /// and the number or the text of a button of a group.
    /// </summary>
    public DiagramItem SetControl(string name, string value)
    {
        value = value.Trim();
        DiagramItem item = Diagram.Find(name, DiagramKind.Input, DiagramKind.CheckBox, DiagramKind.RadioGroup);
        if (item.Kind == DiagramKind.CheckBox)
            Diagram.Check(item, value.ToLowerInvariant() switch { "1" or "on" or "yes" or "true" or "check" => true, "0" or "off" or "no" or "false" or "uncheck" => false, _ => throw new ArgumentException($"A check box is on or off, not '{value}'.") });
        else if (item.Kind == DiagramKind.RadioGroup)
        {
            int choice = item.Choices.ToList().FindIndex(c => c.Equals(value, StringComparison.OrdinalIgnoreCase));
            Diagram.Choose(item, choice >= 0 ? choice : int.TryParse(value, out int n) ? n - 1 : throw new ArgumentException($"'{value}' is not one of {string.Join(", ", item.Choices)}."));
        }
        else Diagram.Enter(item, value);
        return item;
    }

    /// <summary>Changes a setting of an item, such as Name.left or Name.hide, until a solution sets it again.</summary>
    public void SetDiagram(string setting, DataCell value)
    {
        if (ModelScope.IsText(setting)) Diagram.TextSettings[setting] = value.Text ?? "";
        else Diagram.Settings[setting] = value.Number;
    }

    /// <summary>
    /// Carries out what a button does. Returns what only a program with windows can do, such as showing a plot, or null.
    /// </summary>
    public DiagramRequest? Press(DiagramItem button)
    {
        var request = DiagramRequest.Of(button);
        switch (request.Kind)
        {
            case DiagramRequestKind.Solve:
                var result = Solve();
                return result.Succeeded ? null : throw new InvalidOperationException(result.FailureMessage ?? "The equations do not solve.");
            case DiagramRequestKind.SolveTable or DiagramRequestKind.Animate when Document.ParametricTables.Count > 0:
                SolveTable(Document.ParametricTables[Math.Clamp(request.Number, 1, Document.ParametricTables.Count) - 1]);
                return request.Kind == DiagramRequestKind.Animate ? request : null;
            case DiagramRequestKind.Reset: Diagram.ResetInputs(); return null;
            case DiagramRequestKind.Update or DiagramRequestKind.None: return null;
            case DiagramRequestKind.SaveInputs: SaveInputs(request.Target.Length > 0 ? request.Target : null); return null;
            case DiagramRequestKind.LoadInputs: LoadInputs(request.Target.Length > 0 ? request.Target : null); return null;
            case DiagramRequestKind.OpenModel: Open(ExistingFile(request.Target)); return null;
            case DiagramRequestKind.OpenLookup: Tables.AddTable(LookupTableStore.LoadFile(ExistingFile(request.Target))); Changed(); return null;
            case DiagramRequestKind.PlayMacro: PlayMacro(request.Target); return null;
            default: return request;
        }
    }

    private string ExistingFile(string file) => ModelFiles.Resolve(file, Folder) is var path && File.Exists(path) ? path : throw new FileNotFoundException($"There is no file '{path}'.");

    /// <summary>A macro file and its parameters, with spaces or commas between them.</summary>
    public void PlayMacro(string fileAndParameters)
    {
        var m = Regex.Match(fileAndParameters, @"^\s*('(?<file>[^']+)'|(?<file>.*?\.emf)|(?<file>\S+))(?=$|[\s,])[\s,]*(?<rest>.*)$", RegexOptions.IgnoreCase);
        if (!m.Success) throw new FormatException("The button does not name a macro file.");
        string[] parameters = Regex.Matches(m.Groups["rest"].Value, @"'[^']*'|[^\s,]+").Select(p => p.Value).ToArray();
        var runner = new MacroRunner(this, parameters);
        bool within = _inMacro;
        _inMacro = true;
        try { runner.RunFile(ExistingFile(m.Groups["file"].Value)); }
        finally { _inMacro = within; }
        if (runner.Error != null) throw new InvalidOperationException(runner.Error);
    }

    // ------------------------------------------------------------------ inputs in files

    public string SaveInputs(string? file = null)
    {
        string path = ModelFiles.Write(file ?? Path.ChangeExtension(ModelPath, ".var"), Folder, Diagram.InputsText(), append: false);
        Messages.Add($"Wrote {path}");
        return path;
    }

    public int LoadInputs(string? file = null)
    {
        string path = ExistingFile(file ?? Path.ChangeExtension(ModelPath, ".var"));
        int count = Diagram.TakeInputs(File.ReadAllText(path));
        return count > 0 ? count : throw new InvalidDataException($"'{Path.GetFileName(path)}' has no values for this Diagram.");
    }

    // ------------------------------------------------------------------ animation

    /// <summary>What the Diagram shows in every run of a table, for an animation. Runs that do not solve are left out.</summary>
    public IReadOnlyList<DiagramValues> DiagramFrames(int table = 1)
    {
        if (TableResult is { } result && result.Runs.OfType<LseExecutionResult>().Where(r => r.Succeeded).ToList() is { Count: > 0 } runs) return runs.ConvertAll(r => DiagramValues.Of(Document, r.Store));
        if (table < 1 || table > Document.ParametricTables.Count) return new[] { DiagramValues };
        var stored = Document.ParametricTables[table - 1];
        DiagramValues now = DiagramValues;
        return Enumerable.Range(0, stored.Rows.Count).Select(r => now.With(stored.Columns.Select((c, i) => (c, stored.Rows[r][i], stored.Text[r][i])))).ToArray();
    }
}
