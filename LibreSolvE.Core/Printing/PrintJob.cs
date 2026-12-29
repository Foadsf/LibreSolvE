using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;

namespace LibreSolvE.Core.Printing;

/// <summary>Where and how to print.</summary>
/// <param name="Printer">The name of a printer, a .pdf file to print into, or null for the usual printer.</param>
public sealed record PrinterSettings(string? Printer = null, bool Landscape = false, int Copies = 1);

/// <summary>Puts the windows of a model on pages, as File/Print and the Print command do.</summary>
public sealed class PrintJob
{
    private const double Margin = 48;
    private readonly ModelSession _session;
    private readonly PdfWriter _pdf = new();
    private readonly double _width, _height;
    private double _y;
    private string _title = "";

    private PrintJob(ModelSession? session, bool landscape)
    {
        _session = session!; // only TextPdf has none, and it adds no part of a model
        (double w, double h) = RegionInfo.CurrentRegion.TwoLetterISORegionName is "US" or "CA" or "MX" ? (612.0, 792.0) : (595.3, 841.9);
        (_width, _height) = landscape ? (h, w) : (w, h);
    }

    public static byte[] PlotPdf(PlotData plot)
    {
        var scene = PlotScene.Build(plot);
        return PdfWriter.Picture(scene.Items, scene.Width, scene.Height, "", scene.Axes);
    }

    /// <summary>What can be printed of a model now, by the names that the Print command has for it.</summary>
    public static IReadOnlyList<(string Name, string Window)> PartsOf(ModelSession session)
    {
        var parts = new List<(string, string)> { ("Equ", "Equations") };
        if (session.Solution is { Succeeded: true } solved)
        {
            parts.Add(("For", "Formatted Equations"));
            parts.Add(("Sol", "Solution"));
            if (TextGrid.Arrays(solved.Store!).Length > 0) parts.Add(("Arr", "Arrays"));
            if (solved.IntegralTable.Count > 0) parts.Add(("Int", "Integral Table"));
            parts.Add(("Res", "Residuals"));
        }
        for (int i = 0; i < session.Document.ParametricTables.Count; i++) parts.Add(($"Par{i + 1}", session.Document.ParametricTables[i].Name));
        var lookups = session.Tables.GetAllTables().Where(t => !t.IsParametric).ToList();
        for (int i = 0; i < lookups.Count; i++) parts.Add(($"Look{i + 1}", lookups[i].Name));
        if (session.Document.Diagram is { } diagram) for (int i = 0; i < diagram.Windows.Count; i++) parts.Add((i == 0 ? "Diag" : $"Diag{i + 1}", diagram.Windows[i].Name));
        for (int i = 0; i < session.Plots.Count; i++) parts.Add(($"Plot{i + 1}", session.Plots[i].Name));
        if (session.HasReport) parts.Add(("Rep", "Report"));
        return parts;
    }

    /// <param name="parts">Such as Diag, Equ, For, Sol, Arr1, Par2, Look3 and Plot1; everything there is when it is empty.</param>
    public static byte[] ToPdf(ModelSession session, IEnumerable<string> parts, bool landscape = false)
    {
        var job = new PrintJob(session, landscape);
        var names = parts.ToList();
        if (names.Count == 0) names = PartsOf(session).Select(p => p.Name).ToList();
        foreach (string part in names) job.Add(part);
        return job._pdf.Save(Path.GetFileName(session.ModelPath));
    }

    /// <summary>The pages with a piece of text, such as the selected equations.</summary>
    public static byte[] TextPdf(string title, string text, bool landscape = false)
    {
        var job = new PrintJob(null, landscape);
        job.Lines(title, text.ReplaceLineEndings("\n").TrimEnd().Split('\n'), "Courier", wrap: true);
        return job._pdf.Save(title);
    }

    /// <summary>What a window shows: lines of text, a picture, or the formatted equations.</summary>
    internal sealed record Shown(string Title, IReadOnlyList<string>? Lines = null, bool Wrap = false, (IReadOnlyList<SceneItem> Items, double Width, double Height, (double, double, double, double)? Axes)? Picture = null, LseExecutionResult? Formulas = null, bool IsReport = false);

    /// <summary>What there is to see of a part such as Equ, Sol, Par2 or Plot1.</summary>
    internal static Shown What(ModelSession session, string part)
    {
        var m = Regex.Match(part.Trim(), @"^([A-Za-z]+?)(\d*)$");
        string kind = m.Groups[1].Value.ToUpperInvariant();
        int number = m.Groups[2].Length > 0 ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
        bool Is(string start) => kind.Length >= 3 && (kind.StartsWith(start) || start.StartsWith(kind));
        LseExecutionResult Solved() => session.Solution is { Succeeded: true } s ? s : throw new InvalidOperationException($"'{part}' cannot be printed: the model is not solved.");
        T At<T>(IReadOnlyList<T> all, string what) => number >= 1 && number <= all.Count ? all[number - 1] : throw new InvalidOperationException($"There is no {what} {number} to print.");

        if (!m.Success) throw new FormatException($"'{part}' is not a window that can be printed.");
        if (Is("EQUATIONS")) return new("Equations", session.Document.EquationsText.ReplaceLineEndings("\n").TrimEnd().Split('\n'), Wrap: true);
        if (Is("FORMATTED")) return new("Formatted Equations", Formulas: Solved());
        if (Is("SOLUTION")) return new("Solution", SolutionLines(Solved()).ToList());
        if (Is("RESIDUALS")) return new("Residuals", Solved().SolveReport?.Residuals.Select(r => $"{Math.Max(0, r.BlockIndex),4}  {r.Residual,9:E1}  {r.Equation}").ToArray() ?? Array.Empty<string>(), Wrap: true);
        if (Is("ARRAYS")) return new("Arrays", TextGrid.Arrays(Solved().Store!).Split('\n'));
        if (Is("INTEGRAL")) return new("Integral Table", TextGrid.Of(Solved().IntegralTable).Split('\n'));
        if (Is("REPORT")) return new("Report", IsReport: true);
        if (Is("PARAMETRIC"))
        {
            var table = At(session.Document.ParametricTables, "Parametric table");
            return new(table.Name, (session.TableResult is { } solved && solved.TableName == table.Name ? TextGrid.Of(solved) : TextGrid.Of(table)).Split('\n'));
        }
        if (Is("LOOKUP"))
        {
            var table = At(session.Tables.GetAllTables().Where(t => !t.IsParametric).ToList(), "Lookup table");
            return new(table.Name, TextGrid.Of(table).Split('\n'));
        }
        if (Is("DIAGRAM"))
        {
            var window = At(session.Diagram.Windows, "Diagram window");
            var scene = session.DrawDiagram(window.Number, withControls: true);
            return new(window.Name, Picture: (scene.Items, scene.Width, scene.Height, null));
        }
        if (Is("PLOT"))
        {
            var plot = At(session.Plots, "plot");
            var scene = PlotScene.Build(plot.Data);
            var (left, top, right, bottom) = scene.Axes;
            return new(plot.Name, Picture: (scene.Items.Select(i => i is ScenePath { Clipped: true } c ? c with { Clipped = false, Within = c.Within ?? new SceneBox(left, top, right, bottom) } : i).ToList(), scene.Width, scene.Height, null));
        }
        throw new FormatException($"'{part}' is not a window that can be printed.");
    }

    private void Add(string part)
    {
        Shown what = What(_session, part);
        if (what.IsReport) Report(_session.ReportText);
        else if (what.Formulas != null) Formulas(what.Title, what.Formulas);
        else if (what.Picture is { } p) Picture(what.Title, p.Items, p.Width, p.Height, p.Axes);
        else Lines(what.Title, what.Lines!, "Courier", what.Wrap);
    }

    /// <summary>The report that was written for the model, page after page.</summary>
    private void Report(string text)
    {
        void Page()
        {
            _pdf.NewPage(_width, _height);
            _pdf.Text(_width / 2 - 3, _height - Margin / 2, $"{_pdf.PageCount}", 9);
            _y = Margin;
        }
        Page();
        var strips = ModelReport.Read(_session, text).Layout(_width - 2 * Margin);
        double bottom = _height - Margin;
        for (int i = 0; i < strips.Count; i++)
        {
            ReportStrip strip = strips[i];
            // A heading stays with what follows it.
            double needs = strip.Height + (strip.KeepsWithNext && i + 1 < strips.Count ? Math.Min(strips[i + 1].Height, bottom - Margin - strip.Height) : 0);
            if (strip.NewPage || _y + needs > bottom && _y > Margin) Page();
            if (strip.Items.Count > 0) _pdf.Scene(strip.Items, strip.Width, strip.Depth, Margin + strip.X, _y, strip.Scale, strip.Axes);
            _y += strip.Height;
        }
    }

    public static byte[] ReportPdf(ModelSession session, string text, bool landscape = false)
    {
        var job = new PrintJob(session, landscape);
        job.Report(text);
        return job._pdf.Save(Path.GetFileName(session.ModelPath));
    }

    private void Formulas(string title, LseExecutionResult result)
    {
        NewPage(title);
        double room = _width - 2 * Margin, start = _y, top = 0;
        foreach (var line in new Formatting.MathLayout().Page(result.Notation(), room, 11))
        {
            if (start + line.Top + line.Height - top > _height - Margin && line.Top > top)
            {
                NewPage(title);
                (start, top) = (_y, line.Top);
            }
            // A formula wider than the paper is made smaller.
            double scale = Math.Min(1, room / line.Width);
            _pdf.Scene(line.Items.Select(i => Formatting.MathLayout.Shifted(i, 0, -line.Top)), Math.Max(room, line.Width) + 4, line.Height, Margin, start + line.Top - top + line.Height * (1 - scale) / 2, scale);
        }
    }

    private static IEnumerable<string> SolutionLines(LseExecutionResult result)
    {
        yield return $"Unit settings: {result.UnitSystem}";
        yield return "";
        foreach (string name in result.Store!.GetAllVariableNames().Where(n => !n.Contains('[')).OrderBy(n => n, Evaluation.VariableNameOrder.Instance))
            yield return $"{name,-24} = {TextGrid.Number(result.Store.GetVariable(name)),-16}{(result.Store.GetUnit(name) is { Length: > 0 } unit && unit != "-" ? $"[{unit}]" : "")}";
        foreach (var (name, text) in result.Store.GetAllStringVariables().OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase)) yield return $"{name,-24} = '{text}'";
        yield return "";
        if (result.SolveReport is { BlockCount: > 0 }) yield return $"{result.SolveReport.BlockCount} blocks, largest residual {result.SolveReport.MaxResidual:E1}";
    }

    private void NewPage(string title)
    {
        _pdf.NewPage(_width, _height);
        _title = title;
        _pdf.Text(Margin, Margin - 14, title, 11, bold: true);
        string file = Path.GetFileName(_session?.ModelPath) ?? "", page = $"{_pdf.PageCount}";
        _pdf.Text(_width - Margin - PdfWriter.Measure(new[] { new TextRun(file, 0, false, false, false) }, 9), Margin - 14, file, 9);
        _pdf.Line(Margin, Margin - 8, _width - Margin, Margin - 8);
        _pdf.Text(_width / 2 - 3, _height - Margin / 2, page, 9);
        _y = Margin + 6;
    }

    private void Picture(string title, IReadOnlyList<SceneItem> items, double width, double height, (double, double, double, double)? axes)
    {
        NewPage(title);
        double scale = Math.Min(0.75, Math.Min((_width - 2 * Margin) / width, (_height - 2 * Margin - 10) / height));
        _pdf.Scene(items, width, height, Margin + (_width - 2 * Margin - scale * width) / 2, _y, scale, axes);
    }

    private void Lines(string title, IEnumerable<string> lines, string family, bool wrap = false, double gap = 1.25)
    {
        var all = lines.Select(l => l.TrimEnd().Replace("\t", "    ")).ToList();
        NewPage(title);
        double room = _width - 2 * Margin, size = 9;
        // Formatted equations have names with subscripts.
        IReadOnlyList<TextRun> Runs(string line) => family == "Times" ? PlotMarkup.Parse(line) : new[] { new TextRun(line, 0, false, false, false) };
        double WidthOf(string line, double at) => PdfWriter.Measure(Runs(line), at, family);
        double widest = all.Count == 0 ? 0 : all.Max(l => WidthOf(l, size));

        // Tables are made smaller to fit, and what is still too wide goes on further pages with the numbers of the rows.
        var sheets = new List<IReadOnlyList<string>> { all };
        if (!wrap && widest > room)
        {
            size = Math.Max(6, size * room / widest);
            int fits = (int)(room / (0.6 * size)), longest = all.Max(l => l.Length);
            if (longest > fits)
            {
                sheets.Clear();
                var cuts = Enumerable.Range(0, longest).Where(c => all.All(l => c >= l.Length || l[c] == ' ')).ToHashSet();
                const int label = 5;
                for (int from = label; from < longest;)
                {
                    int to = Math.Min(longest, from + fits - label);
                    if (to < longest) while (to > from + 1 && !cuts.Contains(to)) to--;
                    if (to <= from + 1) to = Math.Min(longest, from + fits - label);
                    int start = from;
                    sheets.Add(all.ConvertAll(l => l.PadRight(label)[..label] + (l.Length > start ? l[start..Math.Min(l.Length, to)] : "")));
                    from = to;
                }
            }
        }

        for (int s = 0; s < sheets.Count; s++)
        {
            if (s > 0) NewPage(title);
            foreach (string line in sheets[s])
                foreach (string piece in wrap && WidthOf(line, size) > room ? Wrapped(line, l => WidthOf(l, size) <= room) : new[] { line })
                {
                    if (_y + size > _height - Margin) NewPage(_title);
                    _y += size * gap;
                    _pdf.Text(Margin, _y, Runs(piece), size, family);
                }
        }
    }

    private static IEnumerable<string> Wrapped(string line, Func<string, bool> fits)
    {
        string indent = "";
        while (!fits(indent + line))
        {
            int cut = line.Length;
            while (cut > 1 && !fits(indent + line[..cut])) cut--;
            int space = line.LastIndexOf(' ', cut - 1);
            if (space > cut / 2) cut = space;
            yield return indent + line[..cut];
            line = line[cut..].TrimStart();
            indent = "      ";
        }
        yield return indent + line;
    }
}

/// <summary>Hands pages to a printer.</summary>
public static class Printer
{
    /// <summary>The printers of this computer, the usual one first.</summary>
    public static IReadOnlyList<string> Names()
    {
        var names = new List<string>();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var devices = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices");
                using var windows = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Windows");
                names.AddRange(devices?.GetValueNames() ?? Array.Empty<string>());
                if ((windows?.GetValue("Device") as string)?.Split(',')[0] is { } usual && names.Remove(usual)) names.Insert(0, usual);
                return names;
            }
            string Said(string option)
            {
                var start = new ProcessStartInfo("lpstat", option) { RedirectStandardOutput = true, RedirectStandardError = true };
                start.Environment["LC_ALL"] = "C";
                using var lpstat = Process.Start(start)!;
                lpstat.ErrorDataReceived += (_, _) => { };
                lpstat.BeginErrorReadLine();
                string said = lpstat.StandardOutput.ReadToEnd();
                lpstat.WaitForExit();
                return said;
            }
            names.AddRange(Said("-e").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (Said("-d").Split(':') is { Length: 2 } first && names.Remove(first[1].Trim())) names.Insert(0, first[1].Trim());
        }
        catch (System.ComponentModel.Win32Exception) { } // no printing system
        return names;
    }

    /// <summary>Prints a PDF, or writes it when the printer is a .pdf file. Returns what was done.</summary>
    public static string Send(byte[] pdf, string name, PrinterSettings settings, string folder)
    {
        if (settings.Printer?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true)
        {
            string path = ModelFiles.Resolve(settings.Printer, folder);
            File.WriteAllBytes(path, pdf);
            return $"Printed into {path}";
        }
        string file = Path.Combine(Path.GetTempPath(), $"lse-print-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(file, pdf);
        if (OperatingSystem.IsWindows())
        {
            // The program for PDF files prints; it reads the file after this returns, so the file stays in the temporary folder.
            var start = new ProcessStartInfo(file) { UseShellExecute = true, Verb = settings.Printer == null ? "print" : "printto", WindowStyle = ProcessWindowStyle.Hidden };
            if (settings.Printer != null) start.Arguments = $"\"{settings.Printer}\"";
            try { for (int i = 0; i < settings.Copies; i++) Process.Start(start)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception failure) { throw new InvalidOperationException($"No program on this computer prints PDF files ({failure.Message}). The pages are in {file}."); }
            return $"Sent {name} to {settings.Printer ?? "the printer"}";
        }
        try
        {
            var start = new ProcessStartInfo("lp") { RedirectStandardError = true, RedirectStandardOutput = true };
            if (settings.Printer != null) { start.ArgumentList.Add("-d"); start.ArgumentList.Add(settings.Printer); }
            foreach (string word in new[] { "-n", settings.Copies.ToString(CultureInfo.InvariantCulture), "-t", name, "--", file }) start.ArgumentList.Add(word);
            using var lp = Process.Start(start)!;
            string said = lp.StandardOutput.ReadToEnd().Trim(), wrong = lp.StandardError.ReadToEnd().Trim();
            lp.WaitForExit();
            if (lp.ExitCode != 0) throw new InvalidOperationException($"Not printed: {(wrong.Length > 0 ? wrong : $"lp ended with {lp.ExitCode}")}");
            return $"Sent {name} to {settings.Printer ?? "the printer"}{(said.Length > 0 ? $" ({said})" : "")}";
        }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("Not printed: this computer has no 'lp' command (CUPS)."); }
        finally { File.Delete(file); }
    }
}
