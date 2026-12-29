using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Printing;

namespace LibreSolvE.Core.Formatting;

/// <summary>The colours of formulas, for a light or a dark page.</summary>
public sealed record MathInk(string Text = "#000000", string Unit = "#5B6B7F", string Note = "#1D4ED8", string Heading = "#C2185B", string Keyword = "#1F5F99");

/// <summary>A formula set in type: lines and texts around a baseline at y = 0, starting at x = 0.</summary>
public sealed record MathBox(double Width, double Up, double Down, IReadOnlyList<SceneItem> Items)
{
    public double Height => Up + Down;
    public IEnumerable<SceneItem> At(double x, double y) => Items.Select(i => MathLayout.Shifted(i, x, y));
}

/// <summary>One line of the Formatted Equations window with its place on the page.</summary>
public sealed record MathLine(int Line, double Top, double Height, double Width, IReadOnlyList<SceneItem> Items, MathNotation.Entry Entry);

public sealed class MathLayout
{
    public const string Family = "Times New Roman";
    /// <summary>How wide a text is: text, size, bold, italic.</summary>
    public delegate double Measure(string text, double size, bool bold, bool italic);

    private readonly Measure _measure;
    private readonly MathInk _ink;

    /// <param name="measure">Of the font the texts are drawn in; the font of the printer when it is left out.</param>
    public MathLayout(MathInk? ink = null, Measure? measure = null)
    {
        _ink = ink ?? new MathInk();
        _measure = measure ?? ((text, size, bold, italic) => PdfWriter.Measure(new[] { new TextRun(text, 0, bold, italic, false) }, size, Family));
    }

    public static SceneItem Shifted(SceneItem item, double x, double y) => item switch
    {
        SceneText t => t with { X = t.X + x, Y = t.Y + y },
        ScenePath p => p with { Points = p.Points.Select(q => new ScenePoint(q.X + x, q.Y + y)).ToList() },
        _ => item
    };

    private MathBox Text(string text, double size, MathFont font)
    {
        if (text.Length == 0) return new MathBox(0, 0, 0, Array.Empty<SceneItem>());
        bool bold = font is MathFont.Keyword or MathFont.Heading, italic = font == MathFont.Italic;
        string color = font switch { MathFont.Unit => _ink.Unit, MathFont.Note => _ink.Note, MathFont.Heading => _ink.Heading, MathFont.Keyword => _ink.Keyword, _ => _ink.Text };
        // Spaces at the ends are room, not letters: a file or a font may leave them out.
        string shown = text.Trim(' ');
        double before = 0.25 * size * (text.Length - text.TrimStart(' ').Length);
        if (shown.Length == 0) return new MathBox(before, 0.72 * size, 0.22 * size, Array.Empty<SceneItem>());
        double after = 0.25 * size * (text.Length - text.TrimEnd(' ').Length);
        var item = new SceneText(before, 0, new[] { new TextRun(shown, 0, bold, italic, false) }, size, Color: color) { Font = Family };
        return new MathBox(before + _measure(shown, size, bold, italic) + after, 0.72 * size, 0.22 * size, new[] { item });
    }

    private ScenePath Stroke(double width, params (double X, double Y)[] points) => new(points.Select(p => new ScenePoint(p.X, p.Y)).ToList(), _ink.Text, width);

    public MathBox Set(MathNode node, double size)
    {
        switch (node)
        {
            case MathText t:
                return Text(t.Text, size, t.Font);
            case MathSpace s:
                return new MathBox(s.Width * size, 0, 0, Array.Empty<SceneItem>());
            case MathRow r:
            {
                var items = new List<SceneItem>();
                double x = 0, up = 0, down = 0;
                foreach (MathNode part in r.Parts)
                {
                    MathBox box = Set(part, size);
                    items.AddRange(box.At(x, 0));
                    x += box.Width;
                    (up, down) = (Math.Max(up, box.Up), Math.Max(down, box.Down));
                }
                return new MathBox(x, up, down, items);
            }
            case MathFraction f:
            {
                double inner = Math.Max(size * 0.88, 8.5);
                MathBox above = Set(f.Above, inner), below = Set(f.Below, inner);
                double wide = Math.Max(above.Width, below.Width) + 0.3 * size, bar = -0.27 * size, gap = 0.16 * size, side = 0.08 * size;
                var items = new List<SceneItem>();
                items.AddRange(above.At(side + (wide - above.Width) / 2, bar - gap - above.Down));
                items.AddRange(below.At(side + (wide - below.Width) / 2, bar + gap + below.Up));
                items.Add(Stroke(Math.Max(0.6, 0.055 * size), (side, bar), (side + wide, bar)));
                return new MathBox(wide + 2 * side, -bar + gap + above.Height, bar + gap + below.Height, items);
            }
            case MathScript s:
            {
                MathBox body = Set(s.Base, size);
                double small = Math.Max(size * 0.7, 7);
                var items = new List<SceneItem>(body.Items);
                double x = body.Width + 0.04 * size, wide = 0, up = body.Up, down = body.Down;
                if (s.Below != null)
                {
                    MathBox low = Set(s.Below, small);
                    double drop = Math.Max(0.2 * size, body.Down > 0.3 * size ? body.Down - 0.1 * size : 0) + Math.Max(0, low.Up - 0.72 * small);
                    items.AddRange(low.At(x, drop));
                    wide = low.Width;
                    down = Math.Max(down, drop + low.Down);
                }
                if (s.Above != null)
                {
                    MathBox high = Set(s.Above, small);
                    double lift = Math.Max(0.4 * size, body.Up - 0.32 * size) + 0.7 * (high.Down - 0.22 * small);
                    items.AddRange(high.At(x + (s.Base is MathText { Font: MathFont.Italic } ? 0.05 * size : 0), -lift));
                    wide = Math.Max(wide, high.Width + 0.05 * size);
                    up = Math.Max(up, lift + high.Up);
                }
                return new MathBox(x + wide + 0.03 * size, up, down, items);
            }
            case MathRoot r:
            {
                MathBox inner = Set(r.Inner, size);
                double top = -inner.Up - 0.14 * size, foot = inner.Down, hook = 0.55 * size, line = Math.Max(0.6, 0.055 * size);
                var items = new List<SceneItem>(inner.At(hook + 0.1 * size, 0))
                {
                    Stroke(line, (0.02 * size, foot - 0.42 * inner.Height), (0.14 * size, foot - 0.5 * inner.Height), (0.3 * size, foot), (hook, top), (hook + inner.Width + 0.2 * size, top))
                };
                return new MathBox(hook + inner.Width + 0.24 * size, -top + 0.08 * size, inner.Down + 0.03 * size, items);
            }
            case MathFence f:
            {
                MathBox inner = Set(f.Inner, size);
                bool tall = inner.Height > 1.35 * size;
                double up = Math.Max(inner.Up, 0.72 * size) + 0.04 * size, down = Math.Max(inner.Down, 0.2 * size) + 0.02 * size;
                if (f.Bracket == '|')
                {
                    double line = Math.Max(0.6, 0.055 * size), side = 0.16 * size;
                    return new MathBox(inner.Width + 2 * side, up, down, inner.At(side, 0).Append(Stroke(line, (side / 2, -up), (side / 2, down))).Append(Stroke(line, (side * 1.5 + inner.Width, -up), (side * 1.5 + inner.Width, down))).ToList());
                }
                (string open, string close) = f.Bracket == '[' ? ("[", "]") : ("(", ")");
                if (!tall)
                {
                    MathBox left = Text(open, size, MathFont.Upright), right = Text(close, size, MathFont.Upright);
                    return new MathBox(left.Width + inner.Width + right.Width, Math.Max(up, left.Up), Math.Max(down, left.Down), left.Items.Concat(inner.At(left.Width, 0)).Concat(right.At(left.Width + inner.Width, 0)).ToList());
                }
                // A bracket as high as what it holds, thicker in the middle as in print.
                double bend = Math.Min(0.36 * size, 0.2 * size + 0.03 * inner.Height), room = bend + 0.12 * size;
                ScenePath Arc(double x, int way)
                {
                    var points = new List<ScenePoint>();
                    for (int i = 0; i <= 16; i++) points.Add(new ScenePoint(x + way * bend * Math.Sin(Math.PI * i / 16), -up + (up + down) * i / 16));
                    for (int i = 16; i >= 0; i--) points.Add(new ScenePoint(x + way * (bend - 0.075 * size) * Math.Sin(Math.PI * i / 16), -up + (up + down) * i / 16));
                    return new ScenePath(points, _ink.Text, 0.3, _ink.Text, true);
                }
                return new MathBox(inner.Width + 2 * room, up, down, inner.At(room, 0).Append(Arc(room - 0.03 * size, -1)).Append(Arc(room + inner.Width + 0.03 * size, 1)).ToList());
            }
            case MathOperator o:
            {
                double big = size * 1.7;
                MathBox sign = Text(o.Sign, big, MathFont.Upright);
                double small = Math.Max(size * 0.68, 7), low = 0.3 * big, top = 0.82 * big - low;
                var from = o.From == null ? null : Set(o.From, small);
                var to = o.To == null ? null : Set(o.To, small);
                bool beside = o.Sign == "∫";
                var items = new List<SceneItem>();
                if (beside)
                {
                    items.AddRange(sign.At(0, low * 0.75));
                    if (to != null) items.AddRange(to.At(sign.Width + 0.05 * size, -top - 0.02 * size));
                    if (from != null) items.AddRange(from.At(sign.Width * 0.72, low * 0.75 + 0.3 * big));
                    double right = Math.Max(sign.Width + (to?.Width ?? 0) + 0.05 * size, sign.Width * 0.72 + (from?.Width ?? 0));
                    return new MathBox(right + 0.16 * size, Math.Max(top + 0.3 * size, to == null ? 0 : top + to.Up), Math.Max(low, from == null ? 0 : low * 0.75 + 0.3 * big + from.Down), items);
                }
                double wide = Math.Max(sign.Width, Math.Max(from?.Width ?? 0, to?.Width ?? 0)), upper = 0.95 * big - low, lower = low + 0.24 * big;
                items.AddRange(sign.At((wide - sign.Width) / 2, low * 0.6));
                if (to != null) items.AddRange(to.At((wide - to.Width) / 2, -upper - to.Down + 0.08 * size));
                if (from != null) items.AddRange(from.At((wide - from.Width) / 2, lower + from.Up - 0.12 * size));
                return new MathBox(wide + 0.16 * size, upper + (to?.Height ?? 0), lower + (from?.Height ?? 0) - 0.1 * size, items);
            }
            case MathAccent a:
            {
                MathBox inner = Set(a.Inner, size);
                bool lowLetter = a.Inner is MathText { Text.Length: > 0 } letter && letter.Text.All(c => "acegmnopqrsuvwxyzαγεηικμνοπρστυφχψω".Contains(c));
                double y = -(lowLetter ? 0.46 : 0.7) * size - 0.12 * size, middle = inner.Width / 2 + 0.04 * size, r = 0.055 * size;
                ScenePath Dot(double x) => new(Enumerable.Range(0, 10).Select(i => new ScenePoint(x + r * Math.Cos(i * Math.PI / 5), y + r * Math.Sin(i * Math.PI / 5))).ToList(), null, 0, _ink.Text, true);
                double line = Math.Max(0.6, 0.055 * size), half = Math.Max(0.16 * size, inner.Width * 0.38);
                var marks = a.Mark switch
                {
                    "dot" => new[] { Dot(middle) },
                    "ddot" => new[] { Dot(middle - 0.13 * size), Dot(middle + 0.13 * size) },
                    "hat" => new[] { Stroke(line, (middle - 0.16 * size, y + 0.04 * size), (middle, y - 0.09 * size), (middle + 0.16 * size, y + 0.04 * size)) },
                    "tilde" => new[] { new ScenePath(Enumerable.Range(0, 13).Select(i => new ScenePoint(middle + (i / 12.0 - 0.5) * 0.4 * size, y - 0.05 * size * Math.Sin(i * Math.PI / 6))).ToList(), _ink.Text, line) },
                    _ => new[] { Stroke(line, (middle - half, y), (middle + half, y)) }
                };
                return new MathBox(inner.Width, Math.Max(inner.Up, -y + 0.14 * size), inner.Down, inner.Items.Concat(marks).ToList());
            }
            default:
                return new MathBox(0, 0, 0, Array.Empty<SceneItem>());
        }
    }

    /// <summary>All entries one below the other. Comments longer than the page go on in the next line.</summary>
    /// <param name="width">Of the page.</param>
    public List<MathLine> Page(IEnumerable<MathNotation.Entry> entries, double width, double size = 16, double left = 0)
    {
        var lines = new List<MathLine>();
        double y = 0;
        MathLine? last = null;
        foreach (MathNotation.Entry entry in entries)
        {
            double x = left + entry.Indent * 1.6 * size;
            if (entry.Formula != null)
            {
                MathBox box = Set(entry.Formula, size);
                double up = Math.Max(box.Up, 0.75 * size), height = up + Math.Max(box.Down, 0.25 * size) + 0.55 * size;
                lines.Add(last = new MathLine(entry.Line, y, height, x + box.Width, box.At(x, y + up + 0.2 * size).ToList(), entry));
                y += height;
                continue;
            }
            var font = entry.Heading ? MathFont.Heading : MathFont.Note;
            double small = size * 0.88;
            // A comment behind an equation stays there when there is room for it.
            if (last != null && last.Line == entry.Line && last.Entry.Formula != null && !entry.Note!.Contains('\n') && last.Width + 1.5 * size + _measure(entry.Note, small, entry.Heading, false) < width)
            {
                double baseline = last.Items.OfType<SceneText>().Select(t => t.Y).DefaultIfEmpty(last.Top + 0.95 * size).First();
                double up = Math.Max(Set(last.Entry.Formula, size).Up, 0.75 * size);
                baseline = last.Top + up + 0.2 * size;
                MathBox note = Text(entry.Note, small, font);
                double from = last.Width + 1.5 * size;
                lines[^1] = last = last with { Items = last.Items.Concat(note.At(from, baseline)).ToList(), Width = from + note.Width };
                continue;
            }
            foreach (string row in Wrapped(entry.Note!, small, entry.Heading, Math.Max(80, width - x)))
            {
                MathBox note = Text(row, small, font);
                double height = 1.35 * size;
                lines.Add(new MathLine(entry.Line, y, height, x + note.Width, note.At(x, y + size).ToList(), entry));
                y += height;
            }
            last = null;
        }
        return lines;
    }

    private IEnumerable<string> Wrapped(string text, double size, bool bold, double width)
    {
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string row = "";
            foreach (string word in line.Trim().Split(' '))
            {
                string longer = row.Length == 0 ? word : row + " " + word;
                if (row.Length > 0 && _measure(longer, size, bold, false) > width) { yield return row; row = word; }
                else row = longer;
            }
            if (row.Length > 0) yield return row;
        }
    }

    /// <summary>A formula as a scene of its own, for a picture.</summary>
    public (IReadOnlyList<SceneItem> Items, double Width, double Height) Picture(MathNode formula, double size = 20)
    {
        MathBox box = Set(formula, size);
        return (box.At(4, box.Up + 4).ToList(), box.Width + 8, box.Height + 8);
    }
}
