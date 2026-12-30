using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Formatting;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;

namespace LibreSolvE.Core.Printing;

/// <summary>A piece of a report that stays on one page. It is drawn at X, made smaller or larger by Scale.</summary>
/// <param name="Height">What it takes on the page.</param>
/// <param name="Depth">Of the items, before they are scaled.</param>
public sealed record ReportStrip(double Height, IReadOnlyList<SceneItem> Items, double Width = 0, double Depth = 0, double X = 0, double Scale = 1,
    (double Left, double Top, double Right, double Bottom)? Axes = null, bool KeepsWithNext = false, bool NewPage = false);

/// <summary>
/// A report that is written by hand, as in the Report window of EES. The text has headings (#), lists (-), **bold** and
/// *italic*. {T_1} shows a value with its units, {T_1:name}, {T_1:value} and {T_1:units} a part of it, and a window by
/// itself on a line, such as {Plot 1} or {Formatted Equations}, shows that window. All of it follows the solution.
/// </summary>
public sealed class ModelReport
{
    private abstract record Block;
    /// <param name="Level">1 to 3 for a heading, 0 for a paragraph, -1 for a point of a list.</param>
    private sealed record Words(IReadOnlyList<TextRun> Runs, int Level) : Block;
    private sealed record Window(PrintJob.Shown What) : Block;
    private sealed record Break : Block;

    private readonly List<Block> _blocks = new();
    private readonly List<string> _missing = new();

    /// <summary>What the text asks for and the model does not have.</summary>
    public IReadOnlyList<string> Missing => _missing;

    private ModelReport() { }

    /// <summary>The names that a line of its own can have between braces.</summary>
    public static IReadOnlyList<string> Windows(ModelSession session)
        => PrintJob.PartsOf(session).Where(p => p.Name != "Rep").Select(p => p.Window).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A report to begin with: the title, the results that matter, the equations and the plots.</summary>
    public static string First(ModelSession session)
    {
        var text = new StringBuilder($"# {Path.GetFileNameWithoutExtension(session.ModelPath)}\n\n## Results\n\n");
        var keys = session.Document.Variables.Where(v => v.KeyOrder > 0).OrderBy(v => v.KeyOrder).ToList();
        if (session.Solution?.Store is { } store && keys.Any(k => store.HasVariable(k.Name)))
            foreach (var key in keys.Where(k => store.HasVariable(k.Name))) text.Append($"- {(string.IsNullOrWhiteSpace(key.KeyComment) ? "" : key.KeyComment.Trim() + ": ")}{{{key.Name}:name}} = {{{key.Name}}}\n");
        else text.Append("{Solution}\n");
        text.Append("\n## Equations\n\n{Formatted Equations}\n");
        if (session.Plots.Count > 0) text.Append("\n## Plots\n");
        foreach (var plot in session.Plots) text.Append($"\n{{{plot.Name}}}\n");
        return text.ToString();
    }

    public static ModelReport Read(ModelSession session, string text)
    {
        var report = new ModelReport();
        var parts = PrintJob.PartsOf(session);
        var look = session.Solution is { Succeeded: true } solved ? VariableLook.In(solved, session.Document) : null;
        var paragraph = new List<string>();
        void End()
        {
            if (paragraph.Count > 0) report._blocks.Add(new Words(report.Runs(string.Join(' ', paragraph), session, look), 0));
            paragraph.Clear();
        }
        foreach (string raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) { End(); continue; }
            if (Regex.Match(line, @"^(#{1,3})\s+(.*)$") is { Success: true } heading)
            {
                End();
                report._blocks.Add(new Words(report.Runs(heading.Groups[2].Value, session, look), heading.Groups[1].Length));
            }
            else if (Regex.Match(line, @"^[-*]\s+(.*)$") is { Success: true } point)
            {
                End();
                report._blocks.Add(new Words(report.Runs(point.Groups[1].Value, session, look), -1));
            }
            else if (line.Equals("{New Page}", StringComparison.OrdinalIgnoreCase)) { End(); report._blocks.Add(new Break()); }
            else if (line.Length > 2 && line[0] == '{' && line.IndexOf('}') == line.Length - 1 && line[1..^1].Trim() is var name
                && parts.FirstOrDefault(p => p.Window.Equals(name, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) is { Name: { } part and not "Rep" })
            {
                End();
                report._blocks.Add(new Window(PrintJob.What(session, part)));
            }
            else paragraph.Add(line);
        }
        End();
        return report;
    }

    private List<TextRun> Runs(string text, ModelSession session, Func<string, VariableLook>? look)
    {
        var runs = new List<TextRun>();
        bool bold = false, italic = false;
        void Add(string piece) { if (piece.Length > 0) runs.Add(new TextRun(piece, 0, bold, italic, false)); }
        int from = 0;
        foreach (Match m in Regex.Matches(text, @"\*\*|\*(?=\S)|(?<=\S)\*|\{([^{}]+)\}"))
        {
            if (m.Value == "*" && !italic && text.IndexOf('*', m.Index + 1) < 0) continue; // a star by itself, such as 2*3
            Add(text[from..m.Index]);
            from = m.Index + m.Length;
            if (m.Value == "**") bold = !bold;
            else if (m.Value == "*") italic = !italic;
            else Insert(m.Groups[1].Value.Trim());
        }
        Add(text[from..]);
        return runs;

        void Insert(string asked)
        {
            int colon = asked.LastIndexOf(':');
            string name = colon < 0 ? asked : asked[..colon].Trim(), what = colon < 0 ? "" : asked[(colon + 1)..].Trim().ToLowerInvariant();
            if (what == "name")
            {
                runs.AddRange(PlotMarkup.Parse(name).Select(r => r with { Bold = r.Bold || bold, Italic = true }));
                return;
            }
            if (session.Solution is { Succeeded: true, Store: { } store })
            {
                if (store.HasVariable(name))
                {
                    string value = look?.Invoke(name).Value ?? store.GetVariable(name).ToString("G5", System.Globalization.CultureInfo.InvariantCulture), unit = store.GetUnit(name) is { Length: > 0 } u && u != "-" ? u : "";
                    Add(what switch { "value" => value, "unit" or "units" => unit, _ => unit.Length > 0 ? $"{value} {unit}" : value });
                    return;
                }
                if (store.GetAllStringVariables().FirstOrDefault(s => s.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: { } } written) { Add(written.Value); return; }
            }
            _missing.Add(asked);
            Add($"[{asked}?]");
        }
    }

    // ------------------------------------------------------------------ pages

    /// <summary>The report in strips below each other, in points of 1/72 inch.</summary>
    public IReadOnlyList<ReportStrip> Layout(double width)
    {
        var strips = new List<ReportStrip>();
        void Gap(double height) { if (strips.Count > 0 && !strips[^1].NewPage) strips.Add(new ReportStrip(height, Array.Empty<SceneItem>())); }
        foreach (Block block in _blocks)
            switch (block)
            {
                case Break: strips.Add(new ReportStrip(0, Array.Empty<SceneItem>(), NewPage: true)); break;
                case Words words:
                    double size = words.Level switch { 1 => 20, 2 => 15, 3 => 12.5, _ => 11 }, left = words.Level < 0 ? 16 : 0;
                    Gap(words.Level switch { 1 or 2 => 12, 3 => 8, 0 => 7, _ => 3 });
                    int first = strips.Count;
                    foreach (var line in Wrapped(words.Level > 0 ? words.Runs.Select(r => r with { Bold = true }) : words.Runs, size, width - left))
                    {
                        var items = new List<SceneItem> { new SceneText(left, size, line, size) { Length = PdfWriter.Measure(line, size) } };
                        if (words.Level < 0 && strips.Count == first) items.Add(new SceneText(4, size, new[] { new TextRun("\u2022", 0, false, false, false) }, size));
                        strips.Add(new ReportStrip(size * 1.4, items, width, size * 1.4, KeepsWithNext: words.Level > 0));
                    }
                    break;
                case Window { What: { Formulas: { } solved } }:
                    Gap(8);
                    foreach (var line in new MathLayout().Page(solved.Notation(), width, 11))
                    {
                        double small = Math.Min(1, width / Math.Max(1, line.Width));
                        strips.Add(new ReportStrip(line.Height * small, line.Items.Select(i => MathSvg.Fixed(MathLayout.Shifted(i, 0, -line.Top))).ToList(), Math.Max(width, line.Width) + 4, line.Height, Scale: small));
                    }
                    break;
                case Window { What: { Picture: { } p } }:
                    Gap(8);
                    double scale = Math.Min(0.6, Math.Min(width / p.Width, 560 / p.Height));
                    strips.Add(new ReportStrip(p.Height * scale + 4, p.Items, p.Width, p.Height, (width - p.Width * scale) / 2, scale, p.Axes));
                    break;
                case Window { What: { Lines: { } lines } }:
                    Gap(8);
                    var rows = lines.Select(l => l.TrimEnd().Replace("\t", "    ")).ToList();
                    while (rows.Count > 0 && rows[^1].Length == 0) rows.RemoveAt(rows.Count - 1);
                    double letters = Math.Min(9, width / (0.6 * Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Length))));
                    foreach (string row in rows)
                        strips.Add(new ReportStrip(letters * 1.25, row.Length == 0 ? Array.Empty<SceneItem>() : new SceneItem[] { new SceneText(0, letters, new[] { new TextRun(row, 0, false, false, false) }, letters) { Font = "Courier New", Length = 0.6 * letters * row.Length } }, width, letters * 1.25));
                    break;
            }
        return strips;
    }

    private static IEnumerable<IReadOnlyList<TextRun>> Wrapped(IEnumerable<TextRun> runs, double size, double width)
    {
        // A word may consist of several runs, such as a name with a subscript, and stays together.
        var words = new List<List<TextRun>> { new() };
        foreach (TextRun run in runs)
            foreach (string piece in Regex.Split(run.Text, @"(?<= )"))
            {
                if (piece.Length == 0) continue;
                words[^1].Add(run with { Text = piece });
                if (piece[^1] == ' ') words.Add(new());
            }
        var line = new List<TextRun>();
        foreach (var word in words.Where(w => w.Count > 0))
        {
            if (line.Count > 0 && PdfWriter.Measure(line.Concat(word), size) > width) { yield return line; line = new(); }
            line.AddRange(word);
        }
        if (line.Count > 0) yield return line;
    }

    // ------------------------------------------------------------------ web page

    /// <summary>The report as a web page, which word processors open too.</summary>
    public string ToHtml(string title)
    {
        var html = new StringBuilder($"<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)}</title>\n<style>body{{max-width:820px;margin:32px auto;padding:0 20px;font:16px/1.55 system-ui,'Segoe UI',Arial,sans-serif;color:#1a2230}}pre{{overflow-x:auto;font-size:13px}}svg{{max-width:100%;height:auto}}</style></head><body>\n");
        bool list = false;
        foreach (Block block in _blocks)
        {
            bool point = block is Words { Level: < 0 };
            if (point != list) html.Append(point ? "<ul>\n" : "</ul>\n");
            list = point;
            switch (block)
            {
                case Break: html.Append("<div style=\"break-after:page\"></div>\n"); break;
                case Words words:
                    string tag = words.Level switch { > 0 => $"h{words.Level}", < 0 => "li", _ => "p" };
                    html.Append($"<{tag}>{string.Concat(words.Runs.Select(Html))}</{tag}>\n");
                    break;
                case Window { What: { Formulas: { } solved } }: html.Append(MathSvg.Of(new MathLayout().Page(solved.Notation(), 780, 16))).Append('\n'); break;
                case Window { What: { Picture: { } p } what }: html.Append(SvgPlotRenderer.RenderToSvg(p.Items, p.Width, p.Height, what.Title, withDeclaration: false)).Append('\n'); break;
                case Window { What: { Lines: { } lines } }: html.Append($"<pre>{WebUtility.HtmlEncode(string.Join('\n', lines).TrimEnd())}</pre>\n"); break;
            }
        }
        if (list) html.Append("</ul>\n");
        return html.Append("</body></html>\n").ToString();
    }

    private static string Html(TextRun run)
    {
        string text = Regex.Replace(WebUtility.HtmlEncode(run.Text), @"https?://[^\s<]+[^\s<.,;)]", "<a href=\"$0\">$0</a>");
        if (run.Level != 0) text = run.Level > 0 ? $"<sup>{text}</sup>" : $"<sub>{text}</sub>";
        if (run.Bold) text = $"<b>{text}</b>";
        return run.Italic ? $"<i>{text}</i>" : text;
    }
}
