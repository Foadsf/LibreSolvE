using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Copying, ordering, turning and grouping on a Diagram window, and that all of it is in the .EES file afterwards.</summary>
public sealed class DiagramArrangeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-arrange-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private readonly EesDocument _doc = new() { EquationsText = "x = 1\r\ny = 2*x\r\n" };
    private Diagram Diagram => _doc.Diagram!;

    public DiagramArrangeTests()
    {
        _doc.Variables.Add(new EesVariableInfo { Name = "x" });
        _doc.Variables.Add(new EesVariableInfo { Name = "y" });
        _doc.StartDiagram();
    }

    private Diagram Reread()
    {
        string file = Path.Combine(_folder, "d.ees");
        new ModelSession(_doc, file) { MayChangeFiles = true }.Save(file);
        return EesBinaryCodec.ReadFile(file).Diagram!;
    }

    private DiagramItem Add(DiagramKind kind, double left, double top) => Diagram.Add(kind, 0, left, top);
    private static readonly DiagramValues Nothing = new(_ => null, _ => null, _ => null);
    private static DiagramScene Scene(Diagram d) => DiagramScene.Build(d, 0, Nothing);

    [Fact]
    public void The_order_of_items_is_kept_in_the_file()
    {
        DiagramItem a = Add(DiagramKind.Box, 10, 10), b = Add(DiagramKind.Ellipse, 20, 20), c = Add(DiagramKind.Line, 30, 30), t = Add(DiagramKind.Text, 5, 5);
        Diagram.Arrange(new[] { a }, DiagramOrder.ToFront);
        Assert.Equal(new[] { b, c, a, t }, Diagram.Items);
        Diagram.Arrange(new[] { a }, DiagramOrder.Backward);
        Assert.Equal(new[] { b, a, c, t }, Diagram.Items);
        Diagram.Arrange(new[] { b, a }, DiagramOrder.Forward);
        Assert.Equal(new[] { c, b, a, t }, Diagram.Items);
        Diagram.Arrange(new[] { a }, DiagramOrder.ToBack);
        Assert.Equal(new[] { a, c, b, t }, Diagram.Items);
        Assert.Equal(new[] { DiagramKind.Box, DiagramKind.Line, DiagramKind.Ellipse, DiagramKind.Text }, Reread().Items.Select(i => i.Kind));
    }

    [Fact]
    public void Copies_are_items_of_their_own()
    {
        DiagramItem box = Add(DiagramKind.Box, 10, 10), shown = Add(DiagramKind.Output, 10, 100);
        Diagram.Set(shown, variable: _doc.Variables[1]);
        var made = Diagram.Paste(Diagram.Copy(new[] { box, shown }), 0);
        Diagram.Set(made[0], textColor: 0xFF);
        Assert.Equal("#000000", box.Ink);
        Assert.Equal(26, made[0].Rect.Left);
        Assert.Equal("y", made[1].Variable);
        var again = Reread();
        Assert.Equal(4, again.Items.Count);
        Assert.Equal(2, again.Items.Count(i => i.Variable == "y"));
    }

    [Fact]
    public void Every_change_can_be_taken_back_and_done_again()
    {
        DiagramItem box = Add(DiagramKind.Box, 10, 10), text = Add(DiagramKind.Text, 40, 40), polygon = Add(DiagramKind.Polygon, 200, 10);
        Diagram.ForgetChanges();
        var before = Reread();
        var steps = new Action[]
        {
            () => Diagram.Move(box, new(50, 60, 100, 70)), () => Diagram.Set(text, caption: "Other", bold: true), () => Diagram.Turn(box, 30), () => Diagram.MoveCorner(polygon, 0, 190, 100),
            () => Diagram.Arrange(new[] { box }, DiagramOrder.ToFront), () => Diagram.Group(new[] { box, text }), () => Diagram.Remove(polygon)
        };
        foreach (var step in steps) { Diagram.BeginChange(); step(); }
        Diagram.BeginChange(); // nothing changes after this one
        string after = SvgOf(Diagram);
        for (int i = 0; i < steps.Length; i++) Assert.True(Diagram.Undo(), $"step {i}");
        Assert.False(Diagram.CanUndo);
        Assert.Equal(new[] { box, polygon, text }, Diagram.Items);
        Assert.Equal((new DiagramRect(10, 10, 100, 70), "Text", 0.0), (box.Rect, text.Caption, Diagram.AngleOf(box)));
        Assert.Equal(SvgOf(before), SvgOf(Reread()));
        while (Diagram.Redo()) { }
        Assert.Equal(after, SvgOf(Diagram));
    }

    private static string SvgOf(Diagram d) => string.Join("\n", Scene(d).Items.Select(i => i switch
    {
        ScenePath p => $"path {string.Join(" ", p.Points.Select(q => $"{q.X:F1},{q.Y:F1}"))} {p.Stroke} {p.Fill}",
        SceneFigures f => $"figures {string.Join("|", f.Figures.Select(g => string.Join(" ", g.Points.Select(q => $"{q.X:F1},{q.Y:F1}"))))} {f.Stroke} {f.Fill}",
        SceneText t => $"text {t.X:F1},{t.Y:F1} {string.Concat(t.Runs.Select(r => r.Text))}",
        _ => i.GetType().Name
    }));

    [Fact]
    public void Turning_and_flipping_do_what_they_say()
    {
        DiagramItem line = Add(DiagramKind.Line, 100, 100), polygon = Add(DiagramKind.Polygon, 200, 100), box = Add(DiagramKind.Box, 10, 10);
        Diagram.Turn(line, 90); // the end that was on the right is on top now
        Assert.Equal(new DiagramRect(160, 160, 0, -120), line.Rect);
        Diagram.Flip(line, horizontally: false);
        Assert.Equal(new DiagramRect(160, 40, 0, 120), line.Rect);
        Diagram.Flip(polygon, horizontally: false);
        Assert.Equal(new[] { (200.0, 100.0), (250.0, 170.0), (300.0, 100.0) }, Diagram.CornersOf(polygon).Select(p => (p.X, p.Y)));
        Diagram.Turn(box, 90);
        Diagram.Turn(box, 135);
        Assert.Equal(-135, Diagram.AngleOf(box));
        var again = Reread();
        Assert.Equal(-135, Diagram.AngleOf(again.Items.Single(i => i.Kind == DiagramKind.Box)));
        Assert.Throws<ArgumentException>(() => Diagram.Turn(Add(DiagramKind.Text, 0, 0), 90));
    }

    [Fact]
    public void Corners_of_a_polygon_are_added_moved_and_removed()
    {
        DiagramItem polygon = Add(DiagramKind.Polygon, 200, 100);
        Assert.Equal(1, Diagram.AddCorner(polygon, 220, 130)); // on the left side
        Assert.Equal(4, Diagram.CornersOf(polygon).Count);
        Diagram.MoveCorner(polygon, 1, 180, 90);
        Assert.Equal(new DiagramRect(180, 90, 120, 80), polygon.Rect);
        Assert.Contains(new ScenePoint(180, 90), Diagram.CornersOf(Reread().Items.Single()));
        Diagram.RemoveCorner(polygon, 181, 91);
        Assert.Equal(new DiagramRect(200, 100, 100, 70), polygon.Rect);
        Assert.Throws<ArgumentException>(() => Diagram.RemoveCorner(polygon, 200, 170));
    }

    [Fact]
    public void Items_are_lined_up()
    {
        DiagramItem a = Add(DiagramKind.Box, 10, 10), b = Add(DiagramKind.Box, 60, 200), c = Add(DiagramKind.Line, 300, 90);
        Diagram.Set(b, null);
        Diagram.Move(b, new(60, 200, 40, 40));
        Diagram.Align(new[] { a, b, c }, DiagramSide.Right, i => i.Rect);
        Assert.Equal((320.0, 380.0, 300.0), (a.Rect.Left, b.Rect.Left, c.Rect.Left));
        Diagram.Align(new[] { a, b, c }, DiagramSide.Middle, i => i.Rect);
        Assert.Equal((90.0, 105.0, 125.0), (a.Rect.Top, b.Rect.Top, c.Rect.Top));
    }

    [Fact]
    public void A_group_looks_like_its_parts_and_comes_apart_again()
    {
        DiagramItem box = Add(DiagramKind.Box, 100, 100), line = Add(DiagramKind.Line, 120, 135), text = Add(DiagramKind.Text, 130, 110);
        Diagram.Set(text, caption: @"T\d1\n in");
        Diagram.Set(box, textColor: 0x0000FF, backColor: 0x00FFFF, filled: true);
        var group = Diagram.Group(new[] { box, line, text });
        Assert.Same(group, Assert.Single(Diagram.Items));
        Assert.Equal(98, group.Rect.Left);

        var again = Reread();
        var read = Assert.Single(again.Items);
        Assert.True(Diagram.IsGroup(read));
        Assert.Equal(new[] { DiagramKind.Box, DiagramKind.Line, DiagramKind.Text }, read.Parts.Select(p => p.Kind));
        var drawn = Scene(again).Items;
        var frame = drawn.OfType<SceneFigures>().First();
        Assert.Equal(("#FF0000", "#FFFF00"), (frame.Stroke, frame.Fill));
        var around = SceneTransform.Around(frame.Figures[0].Points.ToArray());
        Assert.Equal(new[] { 100.0, 100, 200, 170 }, new[] { around.Left, around.Top, around.Right, around.Bottom }.Select(v => Math.Round(v, 1)));
        Assert.Contains(drawn.OfType<SceneText>(), t => t.Runs[0].Text == "T" && Math.Abs(t.X - 130) < 0.2);

        // Where the group is now, its parts are afterwards.
        again.Move(read, read.Rect with { Left = 198, Top = 98 });
        var parts = again.Ungroup(read);
        Assert.Equal(new[] { new DiagramRect(200, 100, 100, 70), new DiagramRect(220, 135, 120, 0) }, parts.Take(2).Select(p => p.Rect));
        Assert.Equal((230.0, 110.0, @"T\d1\n in"), (parts[2].Rect.Left, parts[2].Rect.Top, parts[2].Caption));
        Assert.Equal(3, again.Items.Count);
    }

    [Fact]
    public void A_group_in_a_group_is_a_group_again_after_saving()
    {
        DiagramItem box = Add(DiagramKind.Box, 100, 100), line = Add(DiagramKind.Line, 120, 135), other = Add(DiagramKind.Ellipse, 300, 200);
        Diagram.Group(new[] { Diagram.Group(new[] { box, line }), other });
        var again = Reread();
        var outer = Assert.Single(again.Items);
        var parts = again.Ungroup(outer);
        var inner = Assert.Single(parts, Diagram.IsGroup);
        Assert.Equal(new[] { DiagramKind.Box, DiagramKind.Line }, again.Ungroup(inner).Select(p => p.Kind));
        Assert.Contains(again.Items, i => i.Kind == DiagramKind.Box && Math.Abs(i.Rect.Left - 100) <= 1 && Math.Abs(i.Rect.Top - 100) <= 1);
        Assert.Equal(3, again.Items.Count);
    }

    [Fact]
    public void A_turned_and_mirrored_group_comes_apart_as_it_is_seen()
    {
        DiagramItem box = Add(DiagramKind.Box, 100, 100), line = Add(DiagramKind.Line, 100, 100);
        Diagram.Move(line, new(100, 100, 60, 30));
        var group = Diagram.Group(new[] { box, line });
        Diagram.Flip(group, horizontally: true);
        Diagram.Turn(group, 90);
        var shown = Ends(Scene(Diagram));
        Diagram.Ungroup(group);
        var apart = Ends(Scene(Diagram));
        Assert.Equal(shown.Count, apart.Count);
        foreach (var (p, q) in shown.Zip(apart)) Assert.True(Math.Abs(p.X - q.X) <= 1.5 && Math.Abs(p.Y - q.Y) <= 1.5, $"{p} {q}");

        static List<ScenePoint> Ends(DiagramScene scene) => scene.Items.SelectMany(i => i switch { ScenePath p => p.Points, SceneFigures f => f.Figures.SelectMany(g => g.Points), _ => Enumerable.Empty<ScenePoint>() })
            .Select(p => new ScenePoint(Math.Round(p.X), Math.Round(p.Y))).Distinct().OrderBy(p => Math.Round(p.X / 5)).ThenBy(p => p.Y).ToList();
    }

    [Fact]
    public void Controls_cannot_be_grouped()
    {
        DiagramItem box = Add(DiagramKind.Box, 100, 100), input = Add(DiagramKind.Input, 10, 10);
        Diagram.Set(input, variable: _doc.Variables[0]);
        Assert.Contains("input", Assert.Throws<ArgumentException>(() => Diagram.Group(new[] { box, input })).Message);
        Assert.Equal(2, Diagram.Items.Count);
    }

    [Fact]
    public void A_picture_of_pixels_is_in_the_file()
    {
        var pixels = new int[3, 2] { { 0xFF0000, 0x00FF00 }, { 0x0000FF, 0x102030 }, { 0xFFFFFF, 0 } };
        Diagram.AddPicture(pixels, 0, 10, 20);
        var image = Scene(Reread()).Items.OfType<SceneImage>().Single();
        Assert.Equal(pixels, image.Pixels);
        Assert.Equal((10.0, 20.0), (Math.Round(image.X, 1), Math.Round(image.Y, 1)));
        Assert.Throws<ArgumentException>(() => Diagram.AddPicture(new byte[200], 0, 0, 0));
    }

    [Fact]
    public void Lines_have_a_type_and_arrows()
    {
        DiagramItem line = Add(DiagramKind.Line, 10, 10);
        Diagram.Set(line, lineType: 4, arrow: 1, bothEnds: true);
        var read = Reread().Items.Single();
        Assert.Equal((4, 1, true), (read.LineType, read.Arrow, read.HasBothArrows));
        Assert.Equal(3, Scene(Diagram).Items.Count); // the line and two heads
    }

    [Fact]
    public void Groups_that_EES_made_come_apart()
    {
        if (Environment.GetEnvironmentVariable("EES_CORPUS_DIR") is not { Length: > 0 } folder) return;
        int groups = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*engine.EES", SearchOption.AllDirectories))
        {
            var diagram = EesBinaryCodec.ReadFile(file).Diagram!;
            foreach (var group in diagram.Items.Where(Diagram.IsGroup).ToArray())
            {
                var place = group.Rect;
                var parts = diagram.Ungroup(group);
                Assert.True(parts.Count >= 2);
                Assert.All(parts, p => Assert.True(p.Rect.Left >= place.Left - 2 && Math.Max(p.Rect.Right, p.Rect.Left) <= place.Right + 2 && p.Rect.Top >= place.Top - 2 && p.Rect.Bottom <= place.Bottom + 2, $"{p.Rect} {place}"));
                groups++;
            }
        }
        Assert.True(groups >= 3, $"{groups}");
    }
}
