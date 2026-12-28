using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Diagram windows: what they show, what their controls do to the model, and what of it is in the .EES file afterwards.</summary>
public sealed class DiagramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-diagram-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Model = """
        $IfNot DiagramWindow
        x = 1 [m]
        k = 2
        $EndIf
        y = k*x
        name$ = 'water'
        """;

    /// <summary>A model with a Diagram that has one control of every kind.</summary>
    private ModelSession Drawn(string equations = Model)
    {
        var doc = new EesDocument { EquationsText = equations };
        doc.Variables.Add(new EesVariableInfo { Name = "x", Units = "m", LowerBound = 0, UpperBound = 100 });
        foreach (string name in new[] { "k", "y", "name$" }) doc.Variables.Add(new EesVariableInfo { Name = name });
        Diagram diagram = doc.StartDiagram();
        EesVariableInfo Of(string name) => doc.Variables.First(v => v.Name == name);
        diagram.Set(diagram.Add(DiagramKind.Text, 0, 10, 10), caption: "Area A_1");
        diagram.Set(diagram.Add(DiagramKind.Output, 0, 10, 160), variable: Of("name$"));
        diagram.Set(diagram.Add(DiagramKind.Input, 0, 10, 40), variable: Of("x"));
        diagram.Set(diagram.Add(DiagramKind.Output, 0, 10, 80), variable: Of("y"));
        diagram.Set(diagram.Add(DiagramKind.RadioGroup, 0, 200, 40), options: new[] { "Double//k = 2", "Triple//k = 3" });
        diagram.Set(diagram.Add(DiagramKind.CheckBox, 0, 200, 120), caption: "Show box", whenOff: "frame.hide", whenOn: "frame.show");
        diagram.Add(DiagramKind.Box, 0, 300, 200);
        diagram.Add(DiagramKind.Line, 0, 300, 300);
        diagram.Add(DiagramKind.Ellipse, 0, 420, 200);
        diagram.Add(DiagramKind.CalculateButton, 0, 10, 120);
        diagram.IsShown = true;
        return new ModelSession(doc, Path.Combine(_folder, "model.ees")) { MayChangeFiles = true };
    }

    private static double Value(ModelSession session, string name) => session.Solution!.Store!.GetVariable(name);

    [Fact]
    public void Controls_give_their_values_to_the_model()
    {
        var session = Drawn();
        session.SetControl("x", "4");
        session.SetControl("Double", "Triple");
        Assert.True(session.Solve().Succeeded, session.Solution?.FailureMessage);
        Assert.Equal(12, Value(session, "y"), 9);

        // With the window closed the equations stand on their own, as in EES.
        session.Diagram.IsShown = false;
        Assert.True(session.Solve().Succeeded, session.Solution?.FailureMessage);
        Assert.Equal(2, Value(session, "y"), 9);
    }

    [Fact]
    public void A_diagram_made_here_is_in_the_file()
    {
        var session = Drawn();
        session.SetControl("x", "7.5");
        session.SetControl("Double", "2");
        Assert.True(session.Solve().Succeeded, session.Solution?.FailureMessage);
        string path = Path.Combine(_folder, "made.ees");
        session.StoreIn(session.Document);
        session.Document.SetSolution(session.Solution!.Store!, session.Solution.IntegralTable);
        EesBinaryCodec.WriteFile(session.Document, path);

        var doc = EesBinaryCodec.ReadFile(path);
        Assert.NotNull(doc.Sections); // read to the last byte
        var again = new ModelSession(doc, path);
        Assert.Contains(again.DescribeDiagram(0), line => line.Contains("x = 7.5 [m]"));
        Assert.Equal(new[] { "Double//k = 2", "Triple//k = 3" }, Diagram.OptionsOf(again.Diagram.Find("Double", DiagramKind.RadioGroup)));
        Assert.True(again.Solve().Succeeded, again.Solution?.FailureMessage);
        Assert.Equal(22.5, Value(again, "y"), 9);
        Assert.Equal(session.DescribeDiagram(0), again.DescribeDiagram(0));
    }

    [Fact]
    public void Items_can_be_changed_moved_and_removed()
    {
        var session = Drawn();
        var diagram = session.Diagram;
        var box = diagram.Items.Single(i => i.Kind == DiagramKind.Box);
        diagram.Move(box, new(5, 6, 70, 80));
        diagram.Set(box, textColor: 0x0000FF, backColor: 0x00FF00, filled: true);
        int count = diagram.Items.Count, version = diagram.Version;
        diagram.Remove(diagram.Items.Single(i => i.Kind == DiagramKind.Ellipse));
        Assert.Equal(count - 1, diagram.Items.Count);
        Assert.True(diagram.Version > version);
        Assert.Equal("#FF0000", box.Ink, ignoreCase: true);
        Assert.Equal("#00FF00", box.Paper, ignoreCase: true);

        string path = Path.Combine(_folder, "moved.ees");
        EesBinaryCodec.WriteFile(session.Document, path);
        var back = EesBinaryCodec.ReadFile(path).Diagram!;
        Assert.Equal(new DiagramRect(5, 6, 70, 80), back.Items.Single(i => i.Kind == DiagramKind.Box).Rect);
        Assert.DoesNotContain(back.Items, i => i.Kind == DiagramKind.Ellipse);
    }

    [Fact]
    public void What_does_not_fit_a_control_is_refused()
    {
        var session = Drawn();
        Assert.Throws<ArgumentException>(() => session.SetControl("x", "abc"));
        Assert.Throws<ArgumentException>(() => session.SetControl("x", "101")); // above the limit of x
        Assert.Throws<ArgumentException>(() => session.SetControl("Double", "Fourfold"));
        Assert.Throws<ArgumentException>(() => session.SetControl("Show box", "maybe"));
        Assert.ThrowsAny<Exception>(() => session.SetControl("nothing", "1"));
        Assert.Contains("x = 1", string.Join("\n", session.DescribeDiagram(0)));
    }

    [Fact]
    public void The_picture_shows_values_units_and_drawn_items()
    {
        var session = Drawn();
        session.SetControl("x", "4");
        Assert.True(session.Solve().Succeeded);
        var scene = session.DrawDiagram();
        string texts = string.Join("|", scene.Items.OfType<SceneText>().Select(t => string.Concat(t.Runs.Select(r => r.Text))));
        Assert.Contains("water", texts);
        Assert.Contains("8", texts); // y = 2*4
        Assert.Contains(scene.Controls, c => c.Kind == ControlKind.Entry && c.Text == "4");
        Assert.Contains(scene.Controls, c => c.Kind == ControlKind.RadioGroup && DiagramScene.Buttons(c).Count() == 2);
        XDocument.Parse(session.DiagramSvg());
    }

    [Fact]
    public void Macros_operate_the_diagram()
    {
        var session = Drawn();
        var runner = new MacroRunner(session);
        Assert.True(runner.Run("""
            RadioButton 'Double' 2
            CheckBox 'Show box' Check
            Solve
            Copy Diagram
            """), runner.Error + "\n" + string.Join("\n", runner.Log));
        Assert.Equal(3, Value(session, "y"), 9);
        Assert.StartsWith("<", session.Clipboard.Picture!.TrimStart());
        XDocument.Parse(session.Clipboard.Picture!);
    }

    [Fact]
    public void An_equation_that_overrules_an_input_box_is_reported()
    {
        var session = Drawn("x = 3\nk = 2\nname$ = 'n'\ny = k*x");
        session.SetControl("x", "7");
        Assert.True(session.Solve().Succeeded, session.Solution?.FailureMessage);
        Assert.StartsWith("The Diagram window has 7 for x, but the equations set it to 3.", session.Solution!.DiagramConflict);
        session.SetControl("x", "3");
        Assert.True(session.Solve().Succeeded, session.Solution?.FailureMessage);
        Assert.Null(session.Solution!.DiagramConflict);
    }

    [Fact]
    public void Inputs_are_saved_and_loaded()
    {
        var session = Drawn();
        session.SetControl("x", "42");
        string file = session.SaveInputs();
        session.Diagram.ResetInputs();
        Assert.Contains("x = 1", string.Join("\n", session.DescribeDiagram(0)));
        session.LoadInputs(file);
        Assert.Contains("x = 42", string.Join("\n", session.DescribeDiagram(0)));
    }

    // ------------------------------------------------------------------ files that come with EES

    private static IEnumerable<string> Files()
    {
        string root = CorpusFactAttribute.Folder!;
        return Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".ees", StringComparison.OrdinalIgnoreCase));
    }

    [CorpusFact]
    public void All_diagrams_of_the_examples_are_drawn()
    {
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string>();
        int drawn = 0, controls = 0;
        Parallel.ForEach(Files(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            try
            {
                var doc = EesBinaryCodec.ReadFile(file);
                if (doc.Diagram is not { } diagram) return;
                var session = new ModelSession(doc, file);
                foreach (var window in diagram.Windows)
                {
                    var scene = session.DrawDiagram(window.Number);
                    System.Threading.Interlocked.Add(ref controls, scene.Controls.Count);
                    XDocument.Parse(session.DiagramSvg(window.Number));
                }
                System.Threading.Interlocked.Increment(ref drawn);
            }
            catch (Exception failure) { wrong.Add($"{Path.GetFileName(file)}: {failure.GetType().Name} {failure.Message}"); }
        });
        Assert.Empty(wrong);
        Assert.True(drawn >= 60 && controls >= 100, $"{drawn} diagrams, {controls} controls");
    }

    [CorpusFact]
    public void An_input_changed_in_an_example_changes_nothing_else_in_its_file()
    {
        string path = Path.Combine(_folder, "t.ees");
        File.Copy(Files().First(f => Path.GetFileName(f).Equals("Throttle.EES", StringComparison.OrdinalIgnoreCase)), path);
        byte[] before = File.ReadAllBytes(path);
        var doc = EesBinaryCodec.ReadFile(path);
        var session = new ModelSession(doc, path);
        session.SetControl("P[1]", "1001"); // as long as the 1000 that is there
        EesBinaryCodec.WriteFile(doc, path);
        byte[] after = File.ReadAllBytes(path);
        Assert.Equal(before.Length, after.Length);
        Assert.InRange(before.Zip(after).Count(p => p.First != p.Second), 1, 20);
        Assert.Contains("P[1] = 1001", string.Join("\n", new ModelSession(EesBinaryCodec.ReadFile(path), path).DescribeDiagram(0)));
    }

    [Theory]
    [InlineData("y = a-(b-c)", "(b")]
    [InlineData("y = a/(b*c)", "(b")]
    [InlineData("y = (a+b)^2", "(a")]
    [InlineData("y = (-a)^2", "(-a")]
    [InlineData("y = a*(-b)", "(-b")]
    public void Formatted_equations_keep_the_brackets_they_need(string equation, string bracket)
    {
        var root = LibreSolvE.Core.LseEngine.ParseToAst(equation);
        Assert.Contains(bracket, LibreSolvE.Core.Analysis.FormattedEquationRenderer.RenderUnicode(root).Single().Replace(" ", ""));
    }

    [Theory]
    [InlineData("T_1 [C]", "T1 [C]")]
    [InlineData("P_in[1] [kPa]", "Pin,1 [kPa]")]
    public void A_unit_in_brackets_after_a_subscript_keeps_its_bracket(string marked, string plain) => Assert.Equal(plain, PlotMarkup.Plain(marked).Replace("_", ""));
}
