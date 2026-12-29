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

    private void Add(string part)
    {
        var m = Regex.Match(part.Trim(), @"^([A-Za-z]+?)(\d*)$");
        string kind = m.Groups[1].Value.ToUpperInvariant();
        int number = m.Groups[2].Length > 0 ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
        bool Is(string start) => kind.Length >= 3 && (kind.StartsWith(start) || start.StartsWith(kind));
        LseExecutionResult Solved() => _session.Solution is { Succeeded: true } s ? s : throw new InvalidOperationException($"'{part}' cannot be printed: the model is not solved.");
        T At<T>(IReadOnlyList<T> all, string what) => number >= 1 && number <= all.Count ? all[number - 1] : throw new InvalidOperationException($"There is no {what} {number} to print.");

        if (!m.Success) throw new FormatException($"'{part}' is not a window that can be printed.");
        if (Is("EQUATIONS")) Lines("Equations", _session.Document.EquationsText.ReplaceLineEndings("\n").TrimEnd().Split('\n'), "Courier", wrap: true);
        else if (Is("FORMATTED")) Formulas("Formatted Equations", Solved());
        else if (Is("SOLUTION")) Lines("Solution", SolutionLines(Solved()), "Courier");
        else if (Is("RESIDUALS")) Lines("Residuals", Solved().SolveReport?.Residuals.Select(r => $"{Math.Max(0, r.BlockIndex),4}  {r.Residual,9:E1}  {r.Equation}") ?? Array.Empty<string>(), "Courier", wrap: true);
        else if (Is("ARRAYS")) Lines("Arrays", TextGrid.Arrays(Solved().Store!).Split('\n'), "Courier");
        else if (Is("INTEGRAL")) Lines("Integral Table", TextGrid.Of(Solved().IntegralTable).Split('\n'), "Courier");
        else if (Is("PARAMETRIC"))
        {
            var table = At(_session.Document.ParametricTables, "Parametric table");
            Lines(table.Name, (_session.TableResult is { } solved && solved.TableName == table.Name ? TextGrid.Of(solved) : TextGrid.Of(table)).Split('\n'), "Courier");
        }
        else if (Is("LOOKUP"))
        {
            var table = At(_session.Tables.GetAllTables().Where(t => !t.IsParametric).ToList(), "Lookup table");
            Lines(table.Name, TextGrid.Of(table).Split('\n'), "Courier");
        }
        else if (Is("DIAGRAM"))
        {
            var window = At(_session.Diagram.Windows, "Diagram window");
            var scene = _session.DrawDiagram(window.Number, withControls: true);
            Picture(window.Name, scene.Items, scene.Width, scene.Height, null);
        }
        else if (Is("PLOT"))
        {
            var plot = At(_session.Plots, "plot");
            var scene = PlotScene.Build(plot.Data);
            Picture(plot.Name, scene.Items, scene.Width, scene.Height, scene.Axes);
        }
        else throw new FormatException($"'{part}' is not a window that can be printed.");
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
