// LibreSolvE.Core/IO/EesPreprocessor.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.IO;

public sealed record EesPreprocessContext(
    bool IsParametricTable = false,
    bool IsMinMax = false,
    bool IsUncertainty = false,
    bool IsDiagramWindow = false,
    bool IsDebug = false,
    bool IsMacro = false,
    bool IsIntegralTable = false);

public sealed record EesPreprocessResult(
    string Source,
    bool? AutoSetUnitsOverride,
    bool? CheckUnitsOverride);

/// <summary>
/// Canonical real-EES preprocessor executed prior to ANTLR4 parsing:
///   1. Evaluates $If / $IfNot / $Else / $EndIf conditional compilation directives
///      (UnitSystem('SI'|'Eng'|...), ParametricTable, IntegralTable, MinMax, Uncertainty, Debug, Macro).
///   2. Recognizes $AutoSetUnits On|Off and $CheckUnits On|Off.
///   3. Expands real-EES array literal list assignments: X[1..N] = [v1, v2, ..., vN] [unit].
/// Preserves exact 1-based line numbers by replacing inactive lines with blank lines.
/// </summary>
public static class EesPreprocessor
{
    private static readonly Regex IfRegex =
        new(@"^\s*\$(IfNot|If)\s+(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ElseRegex =
        new(@"^\s*\$Else\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EndIfRegex =
        new(@"^\s*\$EndIf\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UnitSysDirectiveRegex =
        new(@"^\s*\$UnitSystem\b.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AutoSetUnitsRegex =
        new(@"^\s*\$AutoSetUnits\s+(On|Off)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CheckUnitsRegex =
        new(@"^\s*\$CheckUnits\s+(On|Off)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ArrayLiteralAssignRegex =
        new(@"^(?<indent>\s*)(?<name>[A-Za-z][A-Za-z0-9_\\@%?!]*)\s*\[\s*(?<start>\d+)\s*\.\.\s*(?<end>\d+)\s*\]\s*=\s*\[\s*(?<vals>[^\]]+)\]\s*(?<unit>\[[^\]]+\])?\s*(?<trail>\{.*\}|"".*"")?\s*$",
            RegexOptions.Compiled);

    private sealed class CondFrame
    {
        public bool ParentActive;
        public bool ConditionTrue;
        public bool InElse;
        public bool IsActive => ParentActive && (InElse ? !ConditionTrue : ConditionTrue);
    }

    public static EesPreprocessResult Process(string source, EesPreprocessContext? ctx = null)
    {
        ctx ??= new EesPreprocessContext();
        var unitSystem = new UnitSystemConfig();
        bool hasIntegralTable = ctx.IsIntegralTable ||
            Regex.IsMatch(source, @"(?mi)^\s*\$IntegralTable\b");

        bool? autoSetUnits = null;
        bool? checkUnits = null;

        var lines = source.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>(lines.Length);
        var stack = new Stack<CondFrame>();

        bool CurrentlyActive() => stack.Count == 0 || stack.Peek().IsActive;

        foreach (string rawLine in lines)
        {
            var ifm = IfRegex.Match(rawLine);
            if (ifm.Success)
            {
                bool negate = ifm.Groups[1].Value.Equals("IfNot", StringComparison.OrdinalIgnoreCase);
                string condExpr = ifm.Groups[2].Value.Trim();
                bool eval = EvaluateCondition(condExpr, unitSystem, ctx, hasIntegralTable);
                if (negate) eval = !eval;
                stack.Push(new CondFrame { ParentActive = CurrentlyActive(), ConditionTrue = eval });
                outLines.Add("");
                continue;
            }
            if (ElseRegex.IsMatch(rawLine))
            {
                if (stack.Count > 0) stack.Peek().InElse = true;
                outLines.Add("");
                continue;
            }
            if (EndIfRegex.IsMatch(rawLine))
            {
                if (stack.Count > 0) stack.Pop();
                outLines.Add("");
                continue;
            }

            if (!CurrentlyActive())
            {
                outLines.Add("");
                continue;
            }

            if (UnitSysDirectiveRegex.IsMatch(rawLine))
            {
                unitSystem.ApplyDirective(rawLine.Trim());
                outLines.Add(rawLine);
                continue;
            }

            var auM = AutoSetUnitsRegex.Match(rawLine);
            if (auM.Success)
            {
                autoSetUnits = auM.Groups[1].Value.Equals("On", StringComparison.OrdinalIgnoreCase);
                outLines.Add("");
                continue;
            }

            var cuM = CheckUnitsRegex.Match(rawLine);
            if (cuM.Success)
            {
                checkUnits = cuM.Groups[1].Value.Equals("On", StringComparison.OrdinalIgnoreCase);
                outLines.Add("");
                continue;
            }

            // Expand real-EES array literal list assignment: X[1..4] = [10, 20, 30, 40] [C]
            var arrM = ArrayLiteralAssignRegex.Match(rawLine);
            if (arrM.Success &&
                int.TryParse(arrM.Groups["start"].Value, out int startIdx) &&
                int.TryParse(arrM.Groups["end"].Value, out int endIdx))
            {
                string name = arrM.Groups["name"].Value;
                string unit = arrM.Groups["unit"].Success ? " " + arrM.Groups["unit"].Value : "";
                var vals = SplitCommaOutsideParens(arrM.Groups["vals"].Value);
                if (vals.Count > 0 && vals.Count == (endIdx - startIdx + 1))
                {
                    var expanded = new List<string>(vals.Count);
                    for (int k = 0; k < vals.Count; k++)
                        expanded.Add($"{name}[{startIdx + k}] = {vals[k].Trim()}{unit}");
                    outLines.Add(string.Join("; ", expanded));
                    continue;
                }
            }

            outLines.Add(rawLine);
        }

        return new EesPreprocessResult(string.Join("\n", outLines), autoSetUnits, checkUnits);
    }

    private static bool EvaluateCondition(string expr, UnitSystemConfig us, EesPreprocessContext ctx, bool hasIntegralTable)
    {
        // Strip trailing comments
        int braceIdx = expr.IndexOf('{');
        if (braceIdx >= 0) expr = expr[..braceIdx].Trim();
        int quoteIdx = expr.IndexOf('"');
        if (quoteIdx >= 0) expr = expr[..quoteIdx].Trim();

        // UnitSystem('SI') or UnitSystem(Eng)
        var usM = Regex.Match(expr, @"^UnitSystem\s*\(\s*'?([^'\)]+)'?\s*\)$", RegexOptions.IgnoreCase);
        if (usM.Success)
            return us.MatchesQuery(usM.Groups[1].Value.Trim());

        string key = expr.Trim().Trim('\'').ToLowerInvariant();
        return key switch
        {
            "parametrictable" or "parametric" => ctx.IsParametricTable,
            "minmax" or "minmaxtable" => ctx.IsMinMax,
            "uncertainty" or "uncertaintytable" => ctx.IsUncertainty,
            "integraltable" => hasIntegralTable,
            "diagramwindow" or "diagram" => ctx.IsDiagramWindow,
            "debug" => ctx.IsDebug,
            "macro" => ctx.IsMacro,
            "si" => us.IsSI,
            "eng" => !us.IsSI,
            "mass" => us.MassBasis == "mass",
            "molar" => us.MassBasis == "molar",
            "deg" => us.TrigInDegrees,
            "rad" => !us.TrigInDegrees,
            "true" or "1" => true,
            "false" or "0" => false,
            _ => false
        };
    }

    private static List<string> SplitCommaOutsideParens(string s)
    {
        var list = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth = Math.Max(0, depth - 1);
            else if (c == ',' && depth == 0)
            {
                list.Add(s[start..i]);
                start = i + 1;
            }
        }
        if (start <= s.Length) list.Add(s[start..]);
        return list.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }
}
