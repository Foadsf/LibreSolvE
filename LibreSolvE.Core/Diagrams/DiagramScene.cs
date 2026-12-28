using System.Globalization;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Diagrams;

public enum ControlKind { Entry, List, Slider, Button, CheckBox, RadioGroup, HotArea, Home, Up }

/// <summary>Something on a Diagram window that the user operates. A program puts its own control in this place.</summary>
public sealed record DiagramControl(ControlKind Kind, DiagramRect Rect, DiagramItem? Item, string Text)
{
    public double FontSize { get; init; } = 13;
    public string? Font { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public string TextColor { get; init; } = "#000000";
    /// <summary>Null for the usual colour.</summary>
    public string? BackColor { get; init; }
    /// <summary>The window that a hot area or a home button opens.</summary>
    public int Window { get; init; }
}

/// <summary>A Diagram window as lines, texts and pictures, in pixels, and the controls on it.</summary>
public sealed class DiagramScene
{
    public double Width { get; private set; }
    public double Height { get; private set; }
    public List<SceneItem> Items { get; } = new();
    public List<DiagramControl> Controls { get; } = new();
    /// <summary>Where every item that is shown stands, for moving it.</summary>
    public List<(DiagramItem Item, DiagramRect Rect)> Places { get; } = new();

    private readonly Diagram _diagram;
    private readonly DiagramValues _values;
    private readonly Func<int, PlotData?>? _plot;
    private IReadOnlyDictionary<string, bool> _hidden = new Dictionary<string, bool>();
    private HashSet<string> _asked = new();
    private bool _showHidden;

    private DiagramScene(Diagram diagram, DiagramValues values, Func<int, PlotData?>? plot) => (_diagram, _values, _plot) = (diagram, values, plot);

    /// <param name="plot">Gives a plot window by its number, from 1.</param>
    /// <param name="withControls">Draws the controls as well, for a picture on paper.</param>
    /// <param name="showHidden">Shows hidden items too, for changing the Diagram.</param>
    public static DiagramScene Build(Diagram diagram, int window, DiagramValues values, Func<int, PlotData?>? plot = null, bool withControls = false, bool showHidden = false)
    {
        var scene = new DiagramScene(diagram, values, plot) { _hidden = diagram.HiddenByControls, _asked = diagram.Inputs(values).Asked, _showHidden = showHidden };
        DiagramWindow where = diagram.Windows[window];
        if (where.Background is { } background) scene.Items.AddRange(Metafile.Read(background)?.Place(where.BackgroundPlace.Left, where.BackgroundPlace.Top, where.BackgroundPlace.Width, where.BackgroundPlace.Height) ?? Array.Empty<SceneItem>());
        foreach (DiagramItem item in diagram.Items.Where(i => i.Window == window)) scene.Add(item);

        double right = where.Background != null ? where.BackgroundPlace.Right : 0, bottom = where.Background != null ? where.BackgroundPlace.Bottom : 0;
        foreach (var (_, r) in scene.Places) (right, bottom) = (Math.Max(right, Math.Max(r.Left, r.Right)), Math.Max(bottom, Math.Max(r.Top, r.Bottom)));
        foreach (DiagramWindow child in diagram.Windows.Where(w => w.Number > 0 && w.Parent == window && w.HotArea is { Width: > 2, Height: > 2 }))
        {
            scene.Controls.Insert(0, new DiagramControl(ControlKind.HotArea, child.HotArea, null, child.Name) { Window = child.Number });
            (right, bottom) = (Math.Max(right, child.HotArea.Right), Math.Max(bottom, child.HotArea.Bottom));
        }
        (scene.Width, scene.Height) = (Math.Clamp(right + 12, 160, 6000), Math.Clamp(bottom + 12, 90, 6000));
        if (window > 0)
        {
            // The buttons that lead back, at the lower right as in EES.
            scene.Height += 26;
            scene.Width = Math.Max(scene.Width, 240);
            if (where.Parent != 0) scene.Controls.Add(new DiagramControl(ControlKind.Up, new(scene.Width - 146, scene.Height - 26, 68, 22), null, "◀ Back") { Window = where.Parent });
            scene.Controls.Add(new DiagramControl(ControlKind.Home, new(scene.Width - 74, scene.Height - 26, 68, 22), null, "Home") { Window = 0 });
        }
        if (withControls) foreach (DiagramControl control in scene.Controls) scene.DrawControl(control);
        return scene;
    }

    private static string Color(double bgr) => Metafile.Color((uint)Math.Clamp(bgr, 0, 0xFFFFFF));
    private const double Points = 96.0 / 72;

    private double Setting(DiagramItem item, string name, int at, double otherwise) => _diagram.SettingOf(item, name, at, _values) ?? otherwise;

    private void Add(DiagramItem item)
    {
        if (!_showHidden && _diagram.IsHidden(item, _values, _hidden)) return;
        if (item.Text != null) { AddText(item); return; }
        DiagramRect r = item.Rect;
        if (item.Kind == DiagramKind.Line)
        {
            double x1 = Setting(item, "x1", 0x53, r.Left), y1 = Setting(item, "y1", 0x55, r.Top), x2 = Setting(item, "x2", 0x57, r.Right), y2 = Setting(item, "y2", 0x59, r.Bottom);
            Places.Add((item, new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1))));
            AddLine(item, new(x1, y1), new(x2, y2));
            return;
        }
        var now = new DiagramRect(Setting(item, "left", 0x53, r.Left), Setting(item, "top", 0x55, r.Top), Setting(item, "width", 0x57, r.Width), Setting(item, "height", 0x59, r.Height));
        Places.Add((item, now));
        double angle = item.Kind is DiagramKind.CheckBox or DiagramKind.RadioGroup or DiagramKind.FormattedText ? 0 : Setting(item, "angle", 0x1B, item.I16(0x19));
        switch (item.Kind)
        {
            case DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon: AddArea(item, now, angle); break;
            case DiagramKind.Picture: AddPicture(item, now, angle); break;
            case DiagramKind.FormattedText: AddFormatted(item, now); break;
            case DiagramKind.CheckBox: Controls.Add(Control(item, ControlKind.CheckBox, now with { Width = Math.Max(now.Width, 20 + TextWidth.Of(item.Caption, item.FontSize * Points)), Height = Math.Max(now.Height, 16) }, item.Caption)); break;
            case DiagramKind.RadioGroup: Controls.Add(Control(item, ControlKind.RadioGroup, now, item.Caption)); break;
            case DiagramKind.Group:
                int first = Items.Count, places = Places.Count;
                foreach (DiagramItem part in item.Parts) Add(part);
                Places.RemoveRange(places, Places.Count - places);
                Transform(first, r, now, angle);
                break;
        }
    }

    /// <summary>Takes the items from one rectangle to another and turns them around its middle.</summary>
    private void Transform(int first, DiagramRect from, DiagramRect to, double angle)
    {
        if (from == to && angle == 0) return;
        var part = Items.GetRange(first, Items.Count - first);
        Items.RemoveRange(first, Items.Count - first);
        double sx = from.Width == 0 ? 1 : to.Width / from.Width, sy = from.Height == 0 ? 1 : to.Height / from.Height;
        Items.AddRange(SceneTransform.Apply(part, p => Turn(new(to.Left + (p.X - from.Left) * sx, to.Top + (p.Y - from.Top) * sy), to, angle), 1, Math.Abs(sy), Math.Abs(sx), angle));
    }

    private static ScenePoint Turn(ScenePoint p, DiagramRect around, double angle)
    {
        if (angle == 0) return p;
        double cx = around.Left + around.Width / 2, cy = around.Top + around.Height / 2, turn = -angle * Math.PI / 180, dx = p.X - cx, dy = p.Y - cy;
        return new(cx + dx * Math.Cos(turn) - dy * Math.Sin(turn), cy + dx * Math.Sin(turn) + dy * Math.Cos(turn));
    }

    // ------------------------------------------------------------------ drawings

    private static (string? Dash, double Width) LineOf(double type) => (int)Math.Round(type) switch { 2 => ("solid", 2.5), 3 => ("dotted", 1), 4 => ("dashed", 1), 5 => ("dotted", 2.5), 6 => ("dashed", 2.5), 7 => ("dashdot", 1), 8 => ("dashdot", 2.5), _ => ("solid", 1) };

    private void AddLine(DiagramItem item, ScenePoint a, ScenePoint b)
    {
        string color = Color(Setting(item, "color", 0x15, item.TextColor));
        var (dash, width) = LineOf(Setting(item, "linetype", 0x25, item.I16(1)));
        int head = item.Record[0x35];
        double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (length == 0) return;
        double ux = (b.X - a.X) / length, uy = (b.Y - a.Y) / length;
        double size = Math.Min(4 + 3.0 * Math.Clamp(item.I16(0x3B), 1, 20) + width, length);
        ScenePoint from = a, to = b;
        // A filled head ends in the point, so the line stops before it.
        if (head is 1 or 3) { to = new(b.X - ux * size * 0.8, b.Y - uy * size * 0.8); if (item.Record[0x38] == 0) from = new(a.X + ux * size * 0.8, a.Y + uy * size * 0.8); }
        Items.Add(new ScenePath(new[] { from, to }, color, width, Dash: dash!));
        if (head == 0) return;
        void Head(ScenePoint tip, double dx, double dy)
        {
            ScenePoint Wing(double side) => new(tip.X - dx * size + dy * side * size * 0.36, tip.Y - dy * size - dx * side * size * 0.36);
            if (head is 1 or 3) Items.Add(new ScenePath(new[] { Wing(1), tip, Wing(-1) }, color, 1, color, true));
            else if (head == 2) Items.Add(new ScenePath(new[] { Wing(1), tip, Wing(-1) }, color, 1, "#FFFFFF", true));
            else Items.Add(new ScenePath(new[] { Wing(1), tip, Wing(-1) }, color, width));
        }
        Head(b, ux, uy);
        if (item.Record[0x38] == 0) Head(a, -ux, -uy);
    }

    private void AddArea(DiagramItem item, DiagramRect r, double angle)
    {
        int type = (int)Math.Round(Setting(item, "linetype", 0x25, item.I16(1)));
        // Of areas, type 3 is dotted and 4 has no line; -1 looks raised.
        string line = Color(Setting(item, "linecolor", 0x15, item.TextColor));
        string? ink = type == 4 ? null : line;
        var (dash, width) = type == 3 ? ("dotted", 1.0) : type == 2 ? ("solid", 2.5) : ("solid", 1.0);
        int style = (int)Math.Round(Setting(item, "filltype", 0x3F, item.I16(0x41)));
        string color = Color(Setting(item, "color", 0x17, item.BackColor));
        bool clear = Setting(item, "transparent", 0x27, item.Record[0x4D]) != 0;

        List<ScenePoint> outline;
        if (item.Kind == DiagramKind.Polygon)
        {
            // The points stand in the file as they were drawn; the rectangle around them tells how they were moved since.
            byte[] data = item.Shape!.Data ?? Array.Empty<byte>();
            var points = Enumerable.Range(0, Math.Min(item.I16(0x1D), data.Length / 8)).Select(i => new ScenePoint(BitConverter.ToInt32(data, 8 * i), BitConverter.ToInt32(data, 8 * i + 4))).ToList();
            if (points.Count < 2) return;
            SceneBox was = SceneTransform.Around(points);
            double sx = was.Right > was.Left ? r.Width / (was.Right - was.Left) : 1, sy = was.Bottom > was.Top ? r.Height / (was.Bottom - was.Top) : 1;
            outline = points.ConvertAll(p => new ScenePoint(r.Left + (p.X - was.Left) * sx, r.Top + (p.Y - was.Top) * sy));
        }
        else if (item.Kind == DiagramKind.Ellipse) outline = Arc(r.Left + r.Width / 2, r.Top + r.Height / 2, r.Width / 2, r.Height / 2, 0, 360, 60);
        else
        {
            double corner = Math.Clamp(item.I16(0x3B), 0, Math.Min(Math.Abs(r.Width), Math.Abs(r.Height)) / 2);
            outline = corner < 1 ? new() { new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom) }
                : Arc(r.Right - corner, r.Top + corner, corner, corner, 90, -90, 8).Concat(Arc(r.Right - corner, r.Bottom - corner, corner, corner, 0, -90, 8)).Concat(Arc(r.Left + corner, r.Bottom - corner, corner, corner, -90, -90, 8)).Concat(Arc(r.Left + corner, r.Top + corner, corner, corner, 180, -90, 8)).ToList();
        }
        outline = outline.ConvertAll(p => Turn(p, r, angle));

        if (type == -1)
        {
            Items.Add(new ScenePath(outline, null, 0, style == 0 || clear ? "#D8D8D8" : color, true));
            if (outline.Count == 4)
            {
                Items.Add(new ScenePath(new[] { outline[3], outline[0], outline[1] }, "#FFFFFF", 2));
                Items.Add(new ScenePath(new[] { outline[1], outline[2], outline[3] }, "#707070", 2));
            }
            else Items.Add(new ScenePath(outline, "#707070", 1.5, null, true));
            return;
        }
        Items.Add(new ScenePath(outline, style > 1 ? null : ink, width, style == 1 && !clear ? color : null, true, dash));
        if (style <= 1) return;
        foreach (double direction in style switch { 2 => new[] { 45.0 }, 3 => new[] { -45.0 }, 4 => new[] { 0.0, 90 }, 5 => new[] { 45.0, -45 }, 6 => new[] { 90.0 }, _ => new[] { 0.0 } })
            Items.AddRange(Hatch(outline, direction, 8).Select(l => new ScenePath(new[] { l.From, l.To }, color, 1)));
        Items.Add(new ScenePath(outline, ink, width, null, true, dash));
    }

    private static List<ScenePoint> Arc(double x, double y, double rx, double ry, double from, double sweep, int steps) =>
        Enumerable.Range(0, steps + (Math.Abs(sweep) < 360 ? 1 : 0)).Select(i => (from + sweep * i / steps) * Math.PI / 180).Select(a => new ScenePoint(x + rx * Math.Cos(a), y - ry * Math.Sin(a))).ToList();

    /// <summary>Parallel lines inside an outline.</summary>
    private static IEnumerable<(ScenePoint From, ScenePoint To)> Hatch(List<ScenePoint> outline, double angle, double step)
    {
        double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        double Along(ScenePoint p) => p.X * cos - p.Y * sin;
        double Across(ScenePoint p) => p.X * sin + p.Y * cos;
        double low = outline.Min(Across), high = outline.Max(Across);
        for (double c = Math.Ceiling(low / step) * step + 0.01; c < high; c += step)
        {
            var cuts = new List<double>();
            for (int i = 0; i < outline.Count; i++)
            {
                ScenePoint a = outline[i], b = outline[(i + 1) % outline.Count];
                double p = Across(a), q = Across(b);
                if (p < c != q < c) cuts.Add(Along(a) + (c - p) / (q - p) * (Along(b) - Along(a)));
            }
            cuts.Sort();
            for (int i = 0; i + 1 < cuts.Count; i += 2) yield return (new(cuts[i] * cos + c * sin, -cuts[i] * sin + c * cos), new(cuts[i + 1] * cos + c * sin, -cuts[i + 1] * sin + c * cos));
        }
    }

    private void AddPicture(DiagramItem item, DiagramRect r, double angle)
    {
        // A picture of a plot window is that plot as it is now.
        if (item.I16(0x33) is > 0 and < 1000 and var number && _plot?.Invoke(number) is { } plot)
        {
            double scale = Math.Clamp(r.Width / 640, 0.35, 1);
            var scene = PlotScene.Build(plot, r.Width / scale, r.Height / scale);
            // A plot from a file has a size of its own.
            double sx = r.Width / scene.Width, sy = r.Height / scene.Height, both = Math.Min(sx, sy);
            Items.AddRange(SceneTransform.Apply(scene.Items.Select(i => i is ScenePath { Clipped: true } p ? p with { Within = new(scene.Axes.Left, scene.Axes.Top, scene.Axes.Right, scene.Axes.Bottom) } : i),
                p => new(r.Left + p.X * sx, r.Top + p.Y * sy), both, both, sx, 0));
            return;
        }
        bool right = item.Record[0x29] != 0, down = item.Record[0x2A] != 0;
        if (item.Shape!.Data is { Length: > 0 } data)
        {
            if (Metafile.Read(data) is { } picture) Items.AddRange(picture.Place(r.Left, r.Top, r.Width, r.Height, angle, right, down));
            else Items.Add(new ScenePath(new ScenePoint[] { new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom) }, "#B0B0B0", 1, null, true, "dashed"));
            return;
        }
        int first = Items.Count, places = Places.Count;
        foreach (DiagramItem part in item.Parts) Add(part);
        Places.RemoveRange(places, Places.Count - places);
        Transform(first, item.Rect, r, angle);
    }

    private void AddFormatted(DiagramItem item, DiagramRect r)
    {
        string? Value(int form, string name)
        {
            bool isText = name.EndsWith('$');
            string? value = isText ? _values.Text(name) : _values.Number(name) is { } v ? Number(v, _diagram.FormatOf(name)) : null;
            string units = UnitsOf(name, "") is { Length: > 0 } u ? $"[{u}]" : "";
            return value == null && form != 4 ? null : form switch { 1 => value, 2 => $"{value} {units}".TrimEnd(), 3 => $"{name} = {value} {units}".TrimEnd(), _ => units };
        }
        double y = r.Top + 1;
        foreach (RichLine line in RichText.Read(EesBinaryCodec.DecodeText(item.Shape!.Data)))
        {
            if (line.Cells is not { } cells) { y = Paragraph(RichText.Fill(line.Runs, Value), line.Alignment, r.Left + line.Indent + 1, r.Right - 1, y); continue; }
            double left = r.Left, bottom = y;
            foreach (RichCell cell in cells)
            {
                bottom = Math.Max(bottom, Paragraph(RichText.Fill(cell.Runs, Value), cell.Alignment, left + 2, r.Left + cell.Right, y));
                left = r.Left + cell.Right;
            }
            y = bottom;
        }
    }

    /// <summary>Writes a paragraph from y on, with the next line where the frame ends, and says where it ends.</summary>
    private double Paragraph(IReadOnlyList<RichRun> runs, int alignment, double left, double right, double y)
    {
        double height = (runs.Count == 0 ? 10 : runs.Max(x => x.Size)) * Points, room = Math.Max(40, right - left), width = 0;
        var row = new List<RichRun>();
        void EndRow()
        {
            y += height * 1.15;
            double x = left + alignment switch { 1 => Math.Max(0, room - width) / 2, 2 => Math.Max(0, room - width), _ => 0 };
            foreach (var same in Joined(row))
            {
                double size = same.Size * Points;
                Items.Add(new SceneText(x, y - 0.24 * height, new[] { new TextRun(same.Text, same.Level, same.Bold, same.Italic, same.Underlined) }, size, Color: same.Color) { Font = FontOf(same.Font) });
                x += TextWidth.Of(same.Text, same.Level == 0 ? size : 0.7 * size, same.Bold);
            }
            row.Clear();
            width = 0;
        }
        foreach (RichRun word in runs.SelectMany(run => System.Text.RegularExpressions.Regex.Matches(run.Text, @"\s*\S+|\s+$").Select(m => run with { Text = m.Value })))
        {
            double w = TextWidth.Of(word.Text, (word.Level == 0 ? 1 : 0.7) * word.Size * Points, word.Bold);
            RichRun next = word;
            if (width + w > room && row.Count > 0 && word.Text.Trim().Length > 0) { EndRow(); next = word with { Text = word.Text.TrimStart() }; w = TextWidth.Of(next.Text, next.Size * Points, next.Bold); }
            row.Add(next);
            width += w;
        }
        EndRow();
        return y;
    }

    /// <summary>The units of a variable. EES lets a text variable hold them, such as TUnits$.</summary>
    private string UnitsOf(string variable, string saved)
    {
        string units = _values.Units(variable) is { Length: > 0 } solved ? solved : saved;
        return units.EndsWith('$') ? _values.Text(units) ?? "" : units;
    }

    private static IEnumerable<RichRun> Joined(List<RichRun> row)
    {
        RichRun? open = null;
        foreach (RichRun run in row)
        {
            if (open != null && open with { Text = "" } == run with { Text = "" }) open = open with { Text = open.Text + run.Text };
            else { if (open != null) yield return open; open = run; }
        }
        if (open != null) yield return open;
    }

    private static string? FontOf(string? name) => name == null || name.StartsWith("Arial", StringComparison.OrdinalIgnoreCase) || name.StartsWith("MS Sans", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Tahoma", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Segoe", StringComparison.OrdinalIgnoreCase) ? null : name;

    // ------------------------------------------------------------------ texts and controls

    private DiagramControl Control(DiagramItem item, ControlKind kind, DiagramRect r, string text) => new(kind, r, item, text)
    {
        FontSize = item.Text != null ? item.FontSize : item.FontSize * Points, Font = item.FontName, Bold = item.Bold, Italic = item.Italic,
        TextColor = item.Text != null ? Color(item.TextColor) : Color(Setting(item, "fontcolor", 0x15, item.TextColor)),
        BackColor = (item.Text != null ? item.BackColor : Setting(item, "color", 0x17, item.BackColor)) is var back && back != 0xFFFFFF && !item.IsButton ? Color(back) : null
    };

    private void AddText(DiagramItem item)
    {
        DiagramRect r = item.Rect;
        double left = Setting(item, "left", 0x23, r.Left), top = Setting(item, "top", 0x25, r.Top), size = item.FontSize; // pixels here, points in the other items
        string color = Color(Setting(item, "color", 0x27, item.TextColor));
        if (item.IsButton)
        {
            r = new(left, top, Math.Max(r.Width, 24), Math.Max(r.Height, 18));
            Places.Add((item, r));
            Controls.Add(Control(item, ControlKind.Button, r, item.Caption) with { FontSize = 13 });
            return;
        }
        if (item.Kind == DiagramKind.Movie)
        {
            r = new(left, top, Math.Max(r.Width, 60), Math.Max(r.Height, 20));
            Places.Add((item, r));
            Items.Add(new ScenePath(new ScenePoint[] { new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom) }, "#808080", 1, "#F0F0F0", true));
            Items.Add(new SceneText(r.Left + 5, r.Top + 15, new[] { new TextRun("▶ " + item.Caption, 0, false, false, false) }, 12));
            return;
        }

        List<TextRun> Styled(IEnumerable<TextRun> runs) => runs.Select(x => x with { Bold = x.Bold ^ item.Bold, Italic = x.Italic ^ item.Italic, Underlined = x.Underlined || item.Underlined, Text = item.FontName == "Symbol" ? PlotMarkup.FromSymbolFont(x.Text) : x.Text }).ToList();
        string? font = item.FontName == "Symbol" ? null : item.FontName;
        bool isInput = item.Kind == DiagramKind.Input || item.Kind == DiagramKind.Output && item.Variable is { } asked && _asked.Contains(asked);
        double line = size * 1.2, x = left, baseline = top + size * 0.95;
        void Put(IEnumerable<TextRun> runs, double keep = 0)
        {
            var styled = Styled(runs);
            if (styled.Sum(s => s.Text.Length) > 0) Items.Add(new SceneText(x, baseline, styled, size, Color: color) { Font = font });
            x += Math.Max(keep, TextWidth.Of(styled, size));
        }
        static TextRun[] Plain(string text) => new[] { new TextRun(text, 0, false, false, false) };

        if (item.Kind == DiagramKind.Text)
        {
            string text = _diagram.TextOf(item, _values) ?? item.Caption;
            var rows = PlotMarkup.Lines(text).Select(t => Styled(PlotMarkup.Parse(t))).ToList();
            double width = Math.Max(r.Width, rows.Max(row => TextWidth.Of(row, size)));
            Places.Add((item, r = new(left, top, width, Math.Max(r.Height, rows.Count * line))));
            Behind(item, r);
            foreach (var row in rows)
            {
                if (row.Count > 0) Items.Add(new SceneText(left, baseline, row, size, Color: color) { Font = font });
                baseline += line;
            }
            return;
        }

        string variable = item.Variable ?? "";
        string units = item.WithUnits && !item.IsText ? UnitsOf(variable, item.VariableUnits) : "";
        int background = Items.Count;
        if (item.WithName) Put(PlotMarkup.Name(variable).Append(new TextRun(" = ", 0, false, false, false)), item.NameWidth);
        if (!isInput)
        {
            string value = item.IsText ? _values.Text(variable) ?? item.Caption : _values.Number(variable) is { } v ? Number(v, item.Format) : item.Caption;
            Put(Plain(value));
        }
        else
        {
            string entered = item.Kind == DiagramKind.Input ? item.Entered : item.Caption;
            double wide = item.HasChoices ? Math.Max(r.Width - (x - left), item.Choices.Max(c => TextWidth.Of(c, size, item.Bold)) + 26) : item.IsSlider ? item.SliderWidth : Math.Max(r.Width - (x - left) - (units.Length > 0 ? item.UnitsWidth : 0), TextWidth.Of(entered, size, item.Bold) + 12);
            ControlKind kind = item.HasChoices ? ControlKind.List : item.IsSlider ? ControlKind.Slider : ControlKind.Entry;
            if (kind == ControlKind.Slider && item.Record[0x33] != 0)
                Items.Add(new SceneText(x + wide / 2, top - 3, Styled(Plain(Number(item.Value, item.Format))), size, SceneAnchor.Middle, Color: color) { Font = font });
            Controls.Add(Control(item, kind, new(x, top - 2, Math.Max(wide, item.IsText ? 60 : 34), Math.Max(r.Height, line) + 4), entered));
            x += Math.Max(wide, item.IsText ? 60 : 34) + 2;
        }
        if (units.Length > 0) Put(PlotMarkup.Parse($" \\[{UnitText(units)}\\]"));
        Places.Add((item, r = new(left, top, Math.Max(r.Width, x - left), Math.Max(r.Height, line))));
        if (!isInput) Behind(item, r, background);
    }

    private static string UnitText(string units) => System.Text.RegularExpressions.Regex.Replace(units.Replace("[", "").Replace("]", ""), @"\^(-?[\d.]+)", @"\u$1\n");

    private void Behind(DiagramItem item, DiagramRect r, int at = -1)
    {
        string? fill = item.Opaque && item.BackColor != 0xFFFFFF ? Color(item.BackColor) : null;
        if (fill == null && !item.Framed) return;
        Items.Insert(at < 0 ? Items.Count : at, new ScenePath(new ScenePoint[] { new(r.Left - 2, r.Top - 1), new(r.Right + 2, r.Top - 1), new(r.Right + 2, r.Bottom + 1), new(r.Left - 2, r.Bottom + 1) }, item.Framed ? "#000000" : null, 1, fill, true));
    }

    /// <summary>A number in the format of its variable. The automatic format shows one figure more than its number, as EES does.</summary>
    internal static string Number(double value, (byte Style, byte Digits) format)
    {
        int digits = Math.Clamp((int)format.Digits, 0, 12);
        if (format.Style == 1) return value.ToString("F" + digits, CultureInfo.InvariantCulture);
        if (format.Style == 2) return value.ToString("0." + new string('0', digits) + "E+00", CultureInfo.InvariantCulture);
        double size = Math.Abs(value);
        if (value == Math.Round(value) && size < 1e6) return value.ToString("0", CultureInfo.InvariantCulture);
        if (size is >= 1e6 or < 1e-4) return value.ToString("0." + new string('0', Math.Max(2, digits)) + "E+00", CultureInfo.InvariantCulture);
        int decimals = Math.Clamp(digits - (int)Math.Floor(Math.Log10(size)), 0, 10);
        return value.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ controls on paper

    private void DrawControl(DiagramControl c)
    {
        DiagramRect r = c.Rect;
        void Frame(string? ink, string? fill, double corner = 0) => Items.Add(new ScenePath(corner == 0
            ? new ScenePoint[] { new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom) }
            : Arc(r.Right - corner, r.Top + corner, corner, corner, 90, -90, 5).Concat(Arc(r.Right - corner, r.Bottom - corner, corner, corner, 0, -90, 5)).Concat(Arc(r.Left + corner, r.Bottom - corner, corner, corner, -90, -90, 5)).Concat(Arc(r.Left + corner, r.Top + corner, corner, corner, 180, -90, 5)).ToArray(), ink, 1, fill, true));
        void Say(string text, double x, double y, SceneAnchor anchor = SceneAnchor.Start) => Items.Add(new SceneText(x, y, new[] { new TextRun(text, 0, c.Bold, c.Italic, false) }, c.FontSize, anchor, Color: c.TextColor) { Font = c.Font == "Symbol" ? null : c.Font });
        double middle = r.Top + r.Height / 2 + 0.35 * c.FontSize;
        switch (c.Kind)
        {
            case ControlKind.Entry:
                Frame("#8A8A8A", c.BackColor ?? "#FFFFFF");
                Say(c.Text, r.Left + 4, middle);
                break;
            case ControlKind.List:
                Frame("#8A8A8A", c.BackColor ?? "#FFFFFF");
                Say(c.Item!.Choices[c.Item.Choice], r.Left + 4, middle);
                Items.Add(new ScenePath(new ScenePoint[] { new(r.Right - 14, r.Top + r.Height / 2 - 2), new(r.Right - 6, r.Top + r.Height / 2 - 2), new(r.Right - 10, r.Top + r.Height / 2 + 3) }, null, 0, "#404040", true));
                break;
            case ControlKind.Slider:
                var (low, high) = _diagram.LimitsOf(c.Item!, _values);
                double at = r.Left + 6 + (r.Width - 12) * Math.Clamp((c.Item!.Value - low) / (high - low), 0, 1), line = r.Top + r.Height / 2;
                Items.Add(new ScenePath(new ScenePoint[] { new(r.Left, line), new(r.Right, line) }, "#8A8A8A", 3));
                Items.Add(new ScenePath(new ScenePoint[] { new(at - 4, line - 8), new(at + 4, line - 8), new(at + 4, line + 8), new(at - 4, line + 8) }, "#5A5A5A", 1, "#E6E6E6", true));
                break;
            case ControlKind.Button or ControlKind.Home or ControlKind.Up:
                Frame("#8A8A8A", "#EDEDED", 3);
                Say(PlotMarkup.Plain(c.Text), r.Left + r.Width / 2, middle, SceneAnchor.Middle);
                break;
            case ControlKind.CheckBox:
                Tick(r.Left + 2, r.Top + r.Height / 2 - 6, c.Item!.IsChecked);
                Say(c.Text, r.Left + 19, middle);
                break;
            case ControlKind.RadioGroup:
                Frame("#B4B4B4", c.BackColor);
                if (c.Text.Length > 0) Say(c.Text, r.Left + 8, r.Top + c.FontSize);
                foreach (var (choice, place) in Buttons(c))
                {
                    double cx = place.Left + 7, cy = place.Top + place.Height / 2;
                    Items.Add(new ScenePath(Arc(cx, cy, 5.5, 5.5, 0, 360, 24), "#606060", 1, "#FFFFFF", true));
                    if (choice == c.Item!.Choice) Items.Add(new ScenePath(Arc(cx, cy, 2.8, 2.8, 0, 360, 16), null, 0, "#202020", true));
                    Say(c.Item.Choices[choice], place.Left + 18, cy + 0.35 * c.FontSize);
                }
                break;
        }
    }

    private void Tick(double x, double y, bool on)
    {
        Items.Add(new ScenePath(new ScenePoint[] { new(x, y), new(x + 12, y), new(x + 12, y + 12), new(x, y + 12) }, "#606060", 1, "#FFFFFF", true));
        if (on) Items.Add(new ScenePath(new ScenePoint[] { new(x + 2.5, y + 6), new(x + 5, y + 9), new(x + 9.8, y + 3) }, "#202020", 1.8));
    }

    /// <summary>Where the buttons of a group stand, column by column.</summary>
    public static IEnumerable<(int Choice, DiagramRect Place)> Buttons(DiagramControl group)
    {
        int count = group.Item!.Choices.Count, columns = Math.Min(group.Item.Columns, count), rows = (count + columns - 1) / columns;
        double top = group.Text.Length > 0 ? 1.3 * group.FontSize : 3, height = (group.Rect.Height - top - 3) / rows, width = (group.Rect.Width - 10) / columns;
        for (int i = 0; i < count; i++) yield return (i, new(group.Rect.Left + 8 + i / rows * width, group.Rect.Top + top + i % rows * height, width, height));
    }
}
