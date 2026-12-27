using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Analysis;

/// <summary>
/// The file keeps the options of a drop-down list on the Diagram window, but not in a known place which one was chosen. The solution
/// saved with the file tells: this takes the option that reproduces it. Without a clear winner the input stays missing.
/// </summary>
internal static class DiagramTextInference
{
    public static void Apply(EesDocument doc, string path)
    {
        if (doc.DiagramTextsChecked) return;
        doc.DiagramTextsChecked = true;
        if (!doc.IsBinarySource || doc.DiagramTextOptions.Count < 2) return;

        string source = doc.EquationsText;
        bool diagramOnly = Regex.IsMatch(source, @"^\s*\$(If|IfNot|ElseIf)\b[^\r\n]*\bDiagram", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        var open = doc.Variables.Where(v => v.IsFixedInput && v.IsStringVariable && !doc.DiagramStringDefaults.ContainsKey(v.Name)).Select(v => v.Name)
            .Where(n => Regex.IsMatch(source, @"(?<![A-Za-z0-9_])" + Regex.Escape(n), RegexOptions.IgnoreCase))
            .Where(n => !Regex.IsMatch(source, @"(?<![A-Za-z0-9_])" + Regex.Escape(n) + (diagramOnly ? @"\s*=\s*[^'\s]" : @"\s*="), RegexOptions.IgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (open.Count != 1) return;

        var scores = new List<(string Option, double Error)>();
        foreach (string option in doc.DiagramTextOptions)
        {
            doc.DiagramStringDefaults[open[0]] = option;
            var run = LseEngine.RunDocument(doc, path, new LseRunOptions { PreprocessContext = new EesPreprocessContext { InDiagramWindow = diagramOnly } });
            var result = EesStoredSolutionComparer.Compare(Path.GetFileName(path), doc, run, 1e-6);
            if (run.SolveSucceeded && result.Compared > 0) scores.Add((option, result.Deviations.Sum(d => Math.Min(1, d.RelativeError)) / result.Compared));
        }
        doc.DiagramStringDefaults.Remove(open[0]);
        var best = scores.OrderBy(s => s.Error).Take(2).ToList();
        if (best.Count == 0 || best[0].Error > 0.02 || best.Count == 2 && best[0].Error > 0.5 * best[1].Error) return;
        doc.DiagramStringDefaults[open[0]] = best[0].Option;
        doc.InferredDiagramTexts.Add(open[0]);
    }
}
