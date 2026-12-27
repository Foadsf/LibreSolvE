// LibreSolvE.Core/IO/EesPreprocessor.cs
// Handles EES compile-time conditional directives ($IF, $IFNOT, $ELSEIF, $ELSE, $ENDIF),
// post-solve $DoLast ... $EndDoLast blocks, $RunMacroAfter ... $EndMacro extraction,
// $Reference directives, and recursive $Include (supporting both plaintext and binary .EES).
// Always preserves 1-based line numbers by substituting skipped lines with empty comments.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.IO;

public sealed class EesPreprocessContext
{
    public bool InParametricTable { get; set; }
    public bool InMinMax { get; set; }
    public bool InUncertainty { get; set; }
    public bool InDiagramWindow { get; set; }
    public bool InMacro { get; set; }
    public bool ComplexMode { get; set; }
    public UnitSystemConfig? InitialUnitSystem { get; set; }
    public string? BaseDirectory { get; set; }
}

public sealed class EesPreprocessResult
{
    public string ExpandedSource { get; set; } = string.Empty;
    public string? DoLastSource { get; set; }
    public string? MacroAfterSource { get; set; }
    public Dictionary<string, string> ReferenceStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool ComplexModeRequested { get; set; }
    public bool CheckUnitsEnabled { get; set; } = true;
    public bool WarningsEnabled { get; set; } = true;
}

public static class EesPreprocessor
{
    private static readonly Regex IncludeRegex =
        new(@"^\s*\$Include\s+'([^']+)'\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StringAssignRegex =
        new(@"^\s*([A-Za-z][A-Za-z0-9_]*\$)\s*=\s*'([^']*)'\s*;?\s*$", RegexOptions.Compiled);
    private static readonly Regex UnitSystemCheckRegex =
        new(@"UnitSystem\s*\(\s*'([^']+)'\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StringCompareRegex =
        new(@"^\s*([A-Za-z][A-Za-z0-9_]*\$)\s*(=|<>)\s*'([^']*)'\s*$", RegexOptions.Compiled);
    private static readonly Regex ReferenceRegex =
        new(@"^\s*\$Reference\s+([A-Za-z0-9_\-\+]+)\s+([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static EesPreprocessResult Process(string sourceText, EesPreprocessContext? ctx = null)
    {
        ctx ??= new EesPreprocessContext();
        var result = new EesPreprocessResult { ComplexModeRequested = ctx.ComplexMode };

        // Step 1: Recursive $Include expansion (supports both text and binary .EES includes)
        string withIncludes = ExpandIncludes(sourceText ?? string.Empty, ctx.BaseDirectory, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        // Step 2: Pre-scan active UnitSystem and top-level string constants for $IF evaluation
        var unitSys = CloneUnitSystem(ctx.InitialUnitSystem);
        var stringVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rawLines = withIncludes.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

        foreach (var raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))
                unitSys.ApplyDirective(trimmed);
            else if (trimmed.StartsWith("$Complex", StringComparison.OrdinalIgnoreCase))
            {
                if (!trimmed.Contains("Off", StringComparison.OrdinalIgnoreCase))
                    result.ComplexModeRequested = true;
            }
            else if (trimmed.StartsWith("$CheckUnits", StringComparison.OrdinalIgnoreCase))
                result.CheckUnitsEnabled = !trimmed.Contains("Off", StringComparison.OrdinalIgnoreCase);
            else if (trimmed.StartsWith("$Warnings", StringComparison.OrdinalIgnoreCase))
                result.WarningsEnabled = !trimmed.Contains("Off", StringComparison.OrdinalIgnoreCase);
            else if (trimmed.StartsWith("$Reference", StringComparison.OrdinalIgnoreCase))
            {
                var rm = ReferenceRegex.Match(trimmed);
                if (rm.Success)
                    result.ReferenceStates[rm.Groups[1].Value] = rm.Groups[2].Value;
            }
            else
            {
                var sm = StringAssignRegex.Match(trimmed);
                if (sm.Success)
                    stringVars[sm.Groups[1].Value] = sm.Groups[2].Value;
            }
        }

        // Step 3: Process $IF/$IFNOT/$ELSEIF/$ELSE/$ENDIF, $DoLast/$EndDoLast, $RunMacroAfter/$EndMacro
        var outLines = new List<string>(rawLines.Length);
        var doLastLines = new List<string>();
        var macroLines = new List<string>();

        // Stack entry: (parentActive, branchTaken, currentlyActive)
        var ifStack = new Stack<(bool ParentActive, bool BranchTaken, bool Active)>();
        bool inDoLast = false;
        bool inMacro = false;

        foreach (var line in rawLines)
        {
            string trimmed = line.Trim();
            bool parentActive = ifStack.Count == 0 || ifStack.Peek().Active;

            // Handle $RunMacroAfter ... $EndMacro
            if (trimmed.StartsWith("$RunMacroAfter", StringComparison.OrdinalIgnoreCase))
            {
                inMacro = true;
                outLines.Add("{ $RunMacroAfter }");
                continue;
            }
            if (inMacro)
            {
                if (trimmed.StartsWith("$EndMacro", StringComparison.OrdinalIgnoreCase))
                {
                    inMacro = false;
                    outLines.Add("{ $EndMacro }");
                }
                else
                {
                    macroLines.Add(line);
                    outLines.Add("{ macro }");
                }
                continue;
            }

            // Handle $DoLast ... $EndDoLast
            if (trimmed.StartsWith("$DoLast", StringComparison.OrdinalIgnoreCase))
            {
                inDoLast = true;
                outLines.Add("{ $DoLast }");
                continue;
            }
            if (trimmed.StartsWith("$EndDoLast", StringComparison.OrdinalIgnoreCase))
            {
                inDoLast = false;
                outLines.Add("{ $EndDoLast }");
                continue;
            }

            // Handle $IF / $IFNOT / $ELSEIF / $ELSE / $ENDIF
            if (Regex.IsMatch(trimmed, @"^\$IFNOT\b", RegexOptions.IgnoreCase))
            {
                string cond = trimmed.Length > 6 ? trimmed[6..].Trim() : string.Empty;
                bool eval = !EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested);
                bool active = parentActive && eval;
                ifStack.Push((parentActive, active, active));
                outLines.Add("{ $IFNOT }");
                continue;
            }
            if (Regex.IsMatch(trimmed, @"^\$IF\b", RegexOptions.IgnoreCase))
            {
                string cond = trimmed.Length > 3 ? trimmed[3..].Trim() : string.Empty;
                bool eval = EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested);
                bool active = parentActive && eval;
                ifStack.Push((parentActive, active, active));
                outLines.Add("{ $IF }");
                continue;
            }
            if (Regex.IsMatch(trimmed, @"^\$ELSEIF\b", RegexOptions.IgnoreCase))
            {
                if (ifStack.Count > 0)
                {
                    var top = ifStack.Pop();
                    string cond = trimmed.Length > 7 ? trimmed[7..].Trim() : string.Empty;
                    bool eval = !top.BranchTaken && EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested);
                    bool active = top.ParentActive && eval;
                    ifStack.Push((top.ParentActive, top.BranchTaken || active, active));
                }
                outLines.Add("{ $ELSEIF }");
                continue;
            }
            if (Regex.IsMatch(trimmed, @"^\$ELSE\b", RegexOptions.IgnoreCase))
            {
                if (ifStack.Count > 0)
                {
                    var top = ifStack.Pop();
                    bool active = top.ParentActive && !top.BranchTaken;
                    ifStack.Push((top.ParentActive, true, active));
                }
                outLines.Add("{ $ELSE }");
                continue;
            }
            if (Regex.IsMatch(trimmed, @"^\$ENDIF\b", RegexOptions.IgnoreCase))
            {
                if (ifStack.Count > 0) ifStack.Pop();
                outLines.Add("{ $ENDIF }");
                continue;
            }

            bool currentActive = ifStack.Count == 0 || ifStack.Peek().Active;
            if (!currentActive)
            {
                outLines.Add("{ skipped }");
                continue;
            }

            if (inDoLast)
            {
                doLastLines.Add(line);
                outLines.Add("{ dolast }");
            }
            else
            {
                string emitLine = line;
                if (result.ComplexModeRequested && emitLine.Contains('<') && !emitLine.Contains("<=") && !emitLine.Contains("<>"))
                {
                    // EES polar complex literal: `1.663<45deg` or `1.663<(-99deg)` -> `1.663*CIS(45)`
                    emitLine = Regex.Replace(emitLine,
                        @"([0-9]+(?:\.[0-9]+)?(?:[eE][+\-]?[0-9]+)?)\s*<\s*\(\s*([+\-]?[0-9]+(?:\.[0-9]+)?)\s*(?:deg|rad)?\s*\)",
                        "$1*CIS($2)", RegexOptions.IgnoreCase);
                    emitLine = Regex.Replace(emitLine,
                        @"([0-9]+(?:\.[0-9]+)?(?:[eE][+\-]?[0-9]+)?)\s*<\s*([+\-]?[0-9]+(?:\.[0-9]+)?)\s*(?:deg|rad)?",
                        "$1*CIS($2)", RegexOptions.IgnoreCase);
                }
                outLines.Add(emitLine);
            }
        }

        result.ExpandedSource = string.Join("\n", outLines);
        if (doLastLines.Count > 0)
            result.DoLastSource = string.Join("\n", doLastLines);
        if (macroLines.Count > 0)
            result.MacroAfterSource = string.Join("\n", macroLines);
        return result;
    }

    private static bool EvaluateCondition(
        string cond,
        EesPreprocessContext ctx,
        UnitSystemConfig unitSys,
        Dictionary<string, string> stringVars,
        bool complexMode)
    {
        if (string.IsNullOrWhiteSpace(cond)) return false;

        // Strip trailing brace or quote comments on the directive line
        int brace = cond.IndexOf('{');
        if (brace >= 0) cond = cond[..brace].Trim();

        // Compound OR / AND
        int orIdx = cond.IndexOf(" OR ", StringComparison.OrdinalIgnoreCase);
        if (orIdx > 0)
            return EvaluateCondition(cond[..orIdx], ctx, unitSys, stringVars, complexMode)
                || EvaluateCondition(cond[(orIdx + 4)..], ctx, unitSys, stringVars, complexMode);

        int andIdx = cond.IndexOf(" AND ", StringComparison.OrdinalIgnoreCase);
        if (andIdx > 0)
            return EvaluateCondition(cond[..andIdx], ctx, unitSys, stringVars, complexMode)
                && EvaluateCondition(cond[(andIdx + 5)..], ctx, unitSys, stringVars, complexMode);

        if (cond.StartsWith("NOT ", StringComparison.OrdinalIgnoreCase))
            return !EvaluateCondition(cond[4..].Trim(), ctx, unitSys, stringVars, complexMode);

        // UnitSystem('SI') etc.
        var um = UnitSystemCheckRegex.Match(cond);
        if (um.Success)
            return unitSys.MatchesQuery(um.Groups[1].Value);

        // String variable equality: Fluid$ = 'Water' or Fluid$ <> 'Air'
        var sm = StringCompareRegex.Match(cond);
        if (sm.Success)
        {
            string lhs = stringVars.TryGetValue(sm.Groups[1].Value, out var v) ? v : string.Empty;
            string op = sm.Groups[2].Value;
            string rhs = sm.Groups[3].Value;
            bool eq = string.Equals(lhs, rhs, StringComparison.OrdinalIgnoreCase);
            return op == "=" ? eq : !eq;
        }

        // Standard EES $IF predicates
        return cond.Trim().ToUpperInvariant() switch
        {
            "PARAMETRICTABLE" or "PARAMETRIC" => ctx.InParametricTable,
            "MINMAX" or "MINMAXTABLE" => ctx.InMinMax,
            "UNCERTAINTY" or "UNCERTAINTYTABLE" => ctx.InUncertainty,
            "DIAGRAMWINDOW" or "DIAGRAM" => ctx.InDiagramWindow,
            "MACRO" => ctx.InMacro,
            "COMPLEX" => complexMode,
            "TRUE" or "1" => true,
            "FALSE" or "0" => false,
            var uq when uq is "SI" or "ENG" or "ENGLISH" or "MASS" or "MOLAR" or "DEG" or "RAD" or "C" or "K" or "F" or "R" or "KPA" or "BAR" or "PA" or "MPA" or "PSIA" or "KJ" or "J" or "BTU"
                => unitSys.MatchesQuery(uq),
            _ => false
        };
    }

    private static string ExpandIncludes(string sourceText, string? baseDir, HashSet<string> visited)
    {
        if (string.IsNullOrEmpty(baseDir)) return sourceText;

        var lines = sourceText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var sb = new StringBuilder(sourceText.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            var m = IncludeRegex.Match(lines[i]);
            if (m.Success)
            {
                string rel = m.Groups[1].Value;
                string full = Path.GetFullPath(Path.IsPathRooted(rel) ? rel : Path.Combine(baseDir, rel));
                if (!File.Exists(full))
                    throw new FileNotFoundException($"$Include file not found: '{rel}' (resolved to '{full}').");
                if (!visited.Add(full))
                {
                    sb.AppendLine($"{{ Skipped cyclic $Include '{rel}' }}");
                    continue;
                }
                var incDoc = EesBinaryCodec.ReadFile(full);
                string expanded = ExpandIncludes(incDoc.EquationsText, Path.GetDirectoryName(full), visited);
                sb.AppendLine(expanded);
            }
            else
            {
                if (i < lines.Length - 1) sb.AppendLine(lines[i]);
                else sb.Append(lines[i]);
            }
        }
        return sb.ToString();
    }

    private static UnitSystemConfig CloneUnitSystem(UnitSystemConfig? src)
    {
        if (src == null) return new UnitSystemConfig();
        return new UnitSystemConfig
        {
            IsSI = src.IsSI,
            TemperatureUnit = src.TemperatureUnit,
            PressureUnit = src.PressureUnit,
            EnergyUnit = src.EnergyUnit,
            MassBasis = src.MassBasis,
            TrigInDegrees = src.TrigInDegrees
        };
    }
}
