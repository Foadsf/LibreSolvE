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

public sealed partial class EesPreprocessContext
{
    public bool InParametricTable { get; set; }
    public bool InMinMax { get; set; }
    public bool InUncertainty { get; set; }
    public bool InDiagramWindow { get; set; }
    public bool InMacro { get; set; }
    public bool ComplexMode { get; set; }
    public UnitSystemConfig? InitialUnitSystem { get; set; }
    public string? BaseDirectory { get; set; }
    /// <summary>String variables set outside the equations (table cells, Diagram inputs) that $IF may test.</summary>
    public Dictionary<string, string> StringVariables { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed partial class EesPreprocessResult
{
    public string ExpandedSource { get; set; } = string.Empty;
    public string? DoLastSource { get; set; }
    /// <summary>Variables that $Input or $Import 'clipboard' take from outside the model.</summary>
    public List<string> RequestedInputs { get; } = new();
    /// <summary>The variables of $Input directives, with the text that asks for each.</summary>
    public List<(string Name, string Prompt)> InputPrompts { get; } = new();
    /// <summary>Commands to carry out after the calculation, from $RunMacroAfter.</summary>
    public string? MacroAfterSource { get; set; }
    /// <summary>$RunMacroAfter /A: after every run of a Parametric Table instead of after the last.</summary>
    public bool MacroAfterEveryRun { get; set; }
    /// <summary>The directives of the main program that exchange data with files, tables and plots, in their order.</summary>
    public List<string> DataDirectives { get; } = new();
    public bool ComplexModeRequested { get; set; }
    /// <summary>i or j when the main program calculates with complex numbers.</summary>
    public string? ComplexUnit { get; set; }
    /// <summary>What the user should know about the text: directives that LibreSolvE does not know or cannot carry out.</summary>
    public List<string> Remarks { get; } = new();
    public bool CheckUnitsEnabled { get; set; } = true;
    public bool WarningsEnabled { get; set; } = true;
}

public static partial class EesPreprocessor
{
    [GeneratedRegex(@"^\s*\$Include\b\s*(?:'(?<file>[^']+)'|(?<file>[^'""{\s](?:[^'""{]*[^'""{\s])?))?(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex IncludeRegexPattern();
    private static readonly Regex IncludeRegex = IncludeRegexPattern();
    [GeneratedRegex(@"^\s*(?:;|""[^""]*""|\{[^}]*\}|\s)*(?://.*)?$")]
    private static partial Regex OnlyCommentsRegexPattern();
    private static readonly Regex OnlyCommentsRegex = OnlyCommentsRegexPattern();
    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9_]*\$)\s*=\s*'([^']*)'\s*;?\s*(?:""[^""]*""|\{[^}]*\})?\s*$")]
    private static partial Regex StringAssignRegexPattern();
    private static readonly Regex StringAssignRegex = StringAssignRegexPattern();
    [GeneratedRegex(@"^(\s*END)\s+(?!IF\b|CASE\b)[^""{}]*$", RegexOptions.IgnoreCase)]
    private static partial Regex EndWithTrailerRegexPattern();
    private static readonly Regex EndWithTrailerRegex = EndWithTrailerRegexPattern();
    /// <summary>AND and END used as variable names, as in EES's view factor library ("AND=a/b"): they stand where an operand is expected.</summary>
    [GeneratedRegex(@"('[^']*'|""[^""]*"")|^(\s*)(AND|END)(?=\s*:?=)|(?<=[=+\-*/^(,<>]\s*)(AND|END)\b", RegexOptions.IgnoreCase)]
    private static partial Regex KeywordAsNameRegexPattern();
    private static readonly Regex KeywordAsNameRegex = KeywordAsNameRegexPattern();
    [GeneratedRegex(@"^\s*(?:FUNCTION|PROCEDURE|SUBPROGRAM|MODULE)\s+[A-Z]", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderRegexPattern();
    private static readonly Regex HeaderRegex = HeaderRegexPattern();
    [GeneratedRegex(@",(?:\s*,)+")]
    private static partial Regex DoubledCommaRegexPattern();
    private static readonly Regex DoubledCommaRegex = DoubledCommaRegexPattern();
    [GeneratedRegex(@"^(\s*(?:FUNCTION|PROCEDURE|SUBPROGRAM))(?=[A-Z][A-Z0-9_$]*\s*\([^=]*$)", RegexOptions.IgnoreCase)]
    private static partial Regex GluedHeaderRegexPattern();
    private static readonly Regex GluedHeaderRegex = GluedHeaderRegexPattern();
    [GeneratedRegex(@"^(.*\bCALL\s+(?:ERROR|WARNING)\s*\(\s*')(.*)('\s*[,)].*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorMessageRegexPattern();
    private static readonly Regex ErrorMessageRegex = ErrorMessageRegexPattern();
    [GeneratedRegex(@"^(\s*IF\b.+\bTHEN\s+)(.+?)(\s*(?:""[^""]*""|\{[^}]*\})?\s*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SingleLineIfRegexPattern();
    private static readonly Regex SingleLineIfRegex = SingleLineIfRegexPattern();
    [GeneratedRegex(@"^\s*\$Input\s+([A-Za-z][A-Za-z0-9_]*\$?)(?:\\(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex InputDirectiveRegexPattern();
    private static readonly Regex InputDirectiveRegex = InputDirectiveRegexPattern();
    [GeneratedRegex(@"^\s*\$Import\s+(?:/[A-Za-z]\s+)*'clipboard'\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ImportClipboardRegexPattern();
    private static readonly Regex ImportClipboardRegex = ImportClipboardRegexPattern();
    [GeneratedRegex(@"^\$RunMacroAfter\b(\s*/A\b)?\s*((?:[^{""/]|/(?!/))*)", RegexOptions.IgnoreCase)]
    private static partial Regex RunMacroAfterRegexPattern();
    private static readonly Regex RunMacroAfterRegex = RunMacroAfterRegexPattern();
    [GeneratedRegex(@"^\$(Export|ExportText|ExportPlot|Import|ImportText|SaveTable|SaveLookup|SaveVarInfo|CopyToLookup|ClearLookup|ClearParametric|UpdateGuesses|StopCrit(eria)?|Trace|ShowWindow|HideWindow|SumRow|Arrays)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DataDirectiveRegexPattern();
    private static readonly Regex DataDirectiveRegex = DataDirectiveRegexPattern();

    /// <summary>The line up to a comment: "..." , {...} or //, unless inside single quotes.</summary>
    internal static string WithoutLineComments(string line)
    {
        var kept = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'') quoted = !quoted;
            if (!quoted)
            {
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
                if (c is '"' or '{')
                {
                    int end = line.IndexOf(c == '{' ? '}' : '"', i + 1);
                    if (end < 0) break;
                    kept.Append(' ');
                    i = end;
                    continue;
                }
            }
            kept.Append(c);
        }
        return kept.ToString().Trim();
    }
    [GeneratedRegex(@"UnitSystem\s*\(\s*'([^']+)'\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex UnitSystemCheckRegexPattern();
    private static readonly Regex UnitSystemCheckRegex = UnitSystemCheckRegexPattern();
    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9_]*\$)\s*(=|<>)\s*'([^']*)'\s*$")]
    private static partial Regex StringCompareRegexPattern();
    private static readonly Regex StringCompareRegex = StringCompareRegexPattern();

    // Nearly every line is an equation. These tests are cheap and spare it the regular expressions, which took longer than reading the equations.
    private static bool Has(string line, string word) => line.Contains(word, StringComparison.OrdinalIgnoreCase);
    private static bool MayBeHeader(string trimmed) => trimmed.Length > 0 && trimmed[0] is 'F' or 'f' or 'P' or 'p' or 'S' or 's' or 'M' or 'm';
    private static bool IsHeader(string trimmed) => MayBeHeader(trimmed) && HeaderRegex.IsMatch(trimmed);

    public static EesPreprocessResult Process(string sourceText, EesPreprocessContext? ctx = null)
    {
        ctx ??= new EesPreprocessContext();
        var result = new EesPreprocessResult { ComplexModeRequested = ctx.ComplexMode };

        // Step 1: Recursive $Include expansion (supports both text and binary .EES includes)
        string withIncludes = ExpandIncludes(sourceText ?? string.Empty, ctx.BaseDirectory, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        // Step 2: Pre-scan active UnitSystem and top-level string constants for $IF evaluation
        var unitSys = CloneUnitSystem(ctx.InitialUnitSystem);
        var stringVars = new Dictionary<string, string>(ctx.StringVariables, StringComparer.OrdinalIgnoreCase);
        var rawLines = withIncludes.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

        rawLines = WithEuropeanSeparators(rawLines);

        int conditionals = 0;
        bool inBody = false, macro = false;
        foreach (var raw in rawLines)
        {
            string trimmed = raw.Trim();
            bool command = trimmed.StartsWith('$');
            if (IsHeader(trimmed)) inBody = true;
            else if (inBody && Regex.IsMatch(trimmed, @"^END\b(?!\s*(IF|CASE))", RegexOptions.IgnoreCase)) inBody = false;
            if (macro) { macro = !trimmed.StartsWith("$EndMacro", StringComparison.OrdinalIgnoreCase); continue; }
            macro = command && RunMacroAfterRegex.Match(trimmed) is { Success: true } starts && starts.Groups[2].Value.Trim().Length == 0;
            if (command && Regex.Match(trimmed, @"^\$([A-Za-z_]+)") is { Success: true } directive) Remark(directive.Groups[1].Value, result);
            if (command && Regex.IsMatch(trimmed, @"^\$IF(NOT)?\b", RegexOptions.IgnoreCase)) conditionals++;
            else if (command && Regex.IsMatch(trimmed, @"^\$ENDIF\b", RegexOptions.IgnoreCase)) conditionals--;
            if (trimmed.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase))
                unitSys.ApplyDirective(trimmed);
            else if (trimmed.StartsWith("$Complex", StringComparison.OrdinalIgnoreCase))
            {
                string unit = ComplexUnitOf(trimmed)!;
                if (unit.Length > 0) result.ComplexModeRequested = true;
                if (!inBody) result.ComplexUnit = unit.Length > 0 ? unit : null;
            }
            else if (trimmed.StartsWith("$CheckUnits", StringComparison.OrdinalIgnoreCase))
                result.CheckUnitsEnabled = !trimmed.Contains("Off", StringComparison.OrdinalIgnoreCase);
            else if (trimmed.StartsWith("$Warnings", StringComparison.OrdinalIgnoreCase))
                result.WarningsEnabled = !trimmed.Contains("Off", StringComparison.OrdinalIgnoreCase);
            else if (conditionals <= 0 && trimmed.Contains('\'') && StringAssignRegex.Match(trimmed) is { Success: true } sm)
                stringVars[sm.Groups[1].Value] = sm.Groups[2].Value;
        }

        // Step 3: Process $IF/$IFNOT/$ELSEIF/$ELSE/$ENDIF, $DoLast/$EndDoLast, $RunMacroAfter/$EndMacro
        var outLines = new List<string>(rawLines.Length);
        var doLastLines = new List<string>();
        var macroLines = new List<string>();

        // Stack entry: (parentActive, branchTaken, currentlyActive)
        var ifStack = new Stack<(bool ParentActive, bool BranchTaken, bool Active)>();
        bool inDoLast = false;
        bool inMacro = false, macroWanted = false;
        int subprogramDepth = 0;

        foreach (var line in rawLines)
        {
            string trimmed = line.Trim();
            bool parentActive = ifStack.Count == 0 || ifStack.Peek().Active;
            bool command = trimmed.StartsWith('$');

            // Handle $RunMacroAfter ... $EndMacro, and $RunMacroAfter file.emf
            if (command && !inMacro && RunMacroAfterRegex.Match(trimmed) is { Success: true } runMacro)
            {
                bool wanted = parentActive;
                if (wanted) result.MacroAfterEveryRun = runMacro.Groups[1].Success;
                string macroFile = runMacro.Groups[2].Value.Trim().Trim('\'');
                if (macroFile.Length > 0)
                {
                    if (wanted) result.DataDirectives.Add("$RunMacroAfter " + macroFile);
                    outLines.Add("{ $RunMacroAfter }");
                    continue;
                }
                (inMacro, macroWanted) = (true, wanted);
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
                    if (macroWanted) macroLines.Add(line);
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
            if (command && Regex.IsMatch(trimmed, @"^\$IFNOT\b", RegexOptions.IgnoreCase))
            {
                string cond = trimmed.Length > 6 ? trimmed[6..].Trim() : string.Empty;
                bool eval = !EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested);
                bool active = parentActive && eval;
                ifStack.Push((parentActive, active, active));
                outLines.Add("{ $IFNOT }");
                continue;
            }
            if (command && Regex.IsMatch(trimmed, @"^\$IF\b", RegexOptions.IgnoreCase))
            {
                string cond = trimmed.Length > 3 ? trimmed[3..].Trim() : string.Empty;
                bool eval = EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested);
                bool active = parentActive && eval;
                ifStack.Push((parentActive, active, active));
                outLines.Add("{ $IF }");
                continue;
            }
            if (command && Regex.IsMatch(trimmed, @"^\$ELSEIF\b", RegexOptions.IgnoreCase))
            {
                if (ifStack.Count > 0)
                {
                    var top = ifStack.Pop();
                    string cond = trimmed.Length > 7 ? trimmed[7..].Trim() : string.Empty;
                    bool eval = !top.BranchTaken && (WithoutComments(cond).Length == 0 || EvaluateCondition(cond, ctx, unitSys, stringVars, result.ComplexModeRequested)); // a bare $ElseIf means $Else
                    bool active = top.ParentActive && eval;
                    ifStack.Push((top.ParentActive, top.BranchTaken || active, active));
                }
                outLines.Add("{ $ELSEIF }");
                continue;
            }
            if (command && Regex.IsMatch(trimmed, @"^\$ELSE\b", RegexOptions.IgnoreCase))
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
            if (command && Regex.IsMatch(trimmed, @"^\$ENDIF\b", RegexOptions.IgnoreCase))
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
            // A text set inside $IF counts for the conditions after it, and only when its branch is taken.
            if (ifStack.Count > 0 && StringAssignRegex.Match(trimmed) is { Success: true } assigned)
                stringVars[assigned.Groups[1].Value] = assigned.Groups[2].Value;

            // $Reference may name its fluid through a string variable: $REFERENCE R$ IIR
            if (trimmed.StartsWith("$Reference", StringComparison.OrdinalIgnoreCase))
            {
                var words = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length >= 3 && stringVars.TryGetValue(words[1], out string? fluid))
                {
                    outLines.Add($"$Reference {fluid} {words[2]}");
                    continue;
                }
            }

            if (inDoLast)
            {
                doLastLines.Add(line);
                outLines.Add("{ dolast }");
            }
            else
            {
                // $Input and $Import 'clipboard' name values that come from outside. They stay undefined unless the caller supplies them.
                var inpMatch = command ? InputDirectiveRegex.Match(trimmed) : Match.Empty;
                var impMatch = command ? ImportClipboardRegex.Match(trimmed) : Match.Empty;
                if (inpMatch.Success || impMatch.Success)
                {
                    string names = inpMatch.Success ? inpMatch.Groups[1].Value : Regex.Replace(impMatch.Groups[1].Value, @"""[^""]*""|\{[^}]*\}", "");
                    result.RequestedInputs.AddRange(names.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                    if (inpMatch.Success) result.InputPrompts.Add((names, inpMatch.Groups[2].Value.Trim() is { Length: > 0 } prompt ? prompt : $"Enter a value for {names}"));
                    if (impMatch.Success && subprogramDepth == 0) result.DataDirectives.Add(WithoutLineComments(trimmed));
                    outLines.Add("{ external input }");
                    continue;
                }

                // A lone END closes a subprogram: IF, REPEAT and DUPLICATE have endings of their own or appear in the main program only.
                if (IsHeader(trimmed)) subprogramDepth = 1;
                else if (subprogramDepth > 0 && Regex.IsMatch(trimmed, @"^END\b(?!\s*(IF|CASE))", RegexOptions.IgnoreCase)) subprogramDepth = 0;
                if (command && subprogramDepth == 0 && DataDirectiveRegex.IsMatch(trimmed)) result.DataDirectives.Add(WithoutLineComments(trimmed));

                string emitLine = line;

                // EES ignores what follows END on its line: "End Kelvin_ber(x)", "end thermal conductivity".
                bool ends = Has(emitLine, "END");
                if (ends || Has(emitLine, "AND")) emitLine = KeywordAsNameRegex.Replace(emitLine, m => m.Groups[1].Success ? m.Value : m.Groups[2].Value + m.Groups[3].Value + m.Groups[4].Value + "_");
                if (ends && EndWithTrailerRegex.Match(emitLine) is { Success: true } endLine) emitLine = endLine.Groups[1].Value;

                if (MayBeHeader(trimmed)) emitLine = GluedHeaderRegex.Replace(emitLine, "$1 ");      // "FunctionF3D_32(w,h,d)" is accepted by EES
                if (IsHeader(emitLine.TrimStart())) emitLine = DoubledCommaRegex.Replace(emitLine, ",");     // "function F3D_69(r_c, r_1,r_2,,r_3)", also EES's

                // In the text of Call Error and Call Warning, EES lets a quoted name stand unescaped: 'The number of sides 'N' must be ...'
                var message = Has(emitLine, "CALL") ? ErrorMessageRegex.Match(emitLine) : Match.Empty;
                if (message.Success && !Regex.IsMatch(message.Groups[2].Value, @"'\s*,|''"))
                    emitLine = message.Groups[1].Value + message.Groups[2].Value.Replace("'", "''") + message.Groups[3].Value;

                // Normalize single-line procedural IF cond THEN stmt -> append ENDIF so ANTLR never steals an enclosing ENDIF
                if (!command && Has(emitLine, "THEN") && !trimmed.StartsWith("\"") && !trimmed.StartsWith("{"))
                {
                    var slm = SingleLineIfRegex.Match(emitLine);
                    if (slm.Success)
                    {
                        string body = slm.Groups[2].Value.Trim();
                        // Strip inline comments from body check
                        string bodyNoCmt = Regex.Replace(body, @"""[^""]*""|\{[^}]*\}", "").Trim();
                        if (!string.IsNullOrEmpty(bodyNoCmt) &&
                            !Regex.IsMatch(bodyNoCmt, @"\bENDIF\b|\bELSE$", RegexOptions.IgnoreCase) &&     // "then x=1 else" goes on in the next line
                            !Regex.IsMatch(bodyNoCmt, @"\bTHEN\b", RegexOptions.IgnoreCase))
                        {
                            emitLine = slm.Groups[1].Value + body + " ; ENDIF" + slm.Groups[3].Value;
                        }
                    }
                }

                // A time of day in hours: start = 9:30:10
                if (emitLine.Contains(':')) emitLine = TimeRegex.Replace(emitLine, m => m.Groups[1].Value + (int.Parse(m.Groups[2].Value) + int.Parse(m.Groups[3].Value) / 60.0 + (m.Groups[4].Success ? int.Parse(m.Groups[4].Value) / 3600.0 : 0)).ToString("R", System.Globalization.CultureInfo.InvariantCulture));

                // The polar form of a complex number: 1.663<45deg, V<(-99deg), 3.6 < 0.98rad, and an angle with its unit in cis(56.31deg)
                if (result.ComplexModeRequested && !Regex.IsMatch(trimmed, @"^(IF|ELSEIF|UNTIL)\b|\bIF\s*\(", RegexOptions.IgnoreCase))
                {
                    if (emitLine.Contains('<')) emitLine = PolarRegex.Replace(emitLine, m => $"({m.Groups[1].Value}*{CisFor(m.Groups[3].Value)}({m.Groups[2].Value.Replace(" ", "")}))");
                    emitLine = CisRegex.Replace(emitLine, m => $"{CisFor(m.Groups[2].Value)}({m.Groups[1].Value})");
                }
                outLines.Add(emitLine);
            }
        }

        // Balance any stray/unclosed brace comments (e.g., F-Chart psych.EES line 226/229)
        string joined = SanitizeUnbalancedBraces(string.Join("\n", outLines));
        result.ExpandedSource = joined;
        if (doLastLines.Count > 0)
            result.DoLastSource = string.Join("\n", doLastLines);
        if (macroLines.Count > 0)
            result.MacroAfterSource = string.Join("\n", macroLines);
        return result;
    }

    [GeneratedRegex(@"(^\s*[A-Za-z][\w#]*(?:\[[^\]]*\])?\s*:?=\s*)([01]?\d|2[0-3]):([0-5]\d)(?::([0-5]\d))?(?=\s*(?:$|;|""|\{|//|\[))")]
    private static partial Regex TimeRegexPattern();
    private static readonly Regex TimeRegex = TimeRegexPattern();

    private const string AngleNumber = @"[+\-]?\s*(?:\d+\.?\d*|\.\d+)(?:[eE][+\-]?\d+)?";
    [GeneratedRegex(@"((?:\d+\.?\d*|\.\d+)(?:[eE][+\-]?\d+)?(?:\s*\[[^\]]*\])?|[A-Za-z][\w#]*(?:\[[^\]]*\])?)\s*<\s*(?![=>])(?:\(\s*(?=" + AngleNumber + @"\s*(?:deg|rad)?\s*\)))?(" + AngleNumber + @"|[A-Za-z][\w#]*)\s*?(deg\b|rad\b)?(?:(?<=\(\s*" + AngleNumber + @"\s*(?:deg|rad)?\s*)\s*\))?", RegexOptions.IgnoreCase)]
    private static partial Regex PolarRegexPattern();
    private static readonly Regex PolarRegex = PolarRegexPattern();
    [GeneratedRegex(@"\bCIS\s*\(\s*(" + AngleNumber + @")\s*(deg|rad)\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex CisRegexPattern();
    private static readonly Regex CisRegex = CisRegexPattern();
    private static string CisFor(string unit) => unit.ToLowerInvariant() switch { "deg" => "CisDeg", "rad" => "CisRad", _ => "Cis" };

    /// <summary>For a $Complex directive the letter of the imaginary unit, or nothing when it says Off; null for another line.</summary>
    internal static string? ComplexUnitOf(string line)
    {
        string text = WithoutLineComments(line);
        if (!Regex.IsMatch(text, @"^\$Complex\b", RegexOptions.IgnoreCase)) return null;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        return words.Contains("Off", StringComparer.OrdinalIgnoreCase) ? "" : words.Contains("j", StringComparer.OrdinalIgnoreCase) ? "j" : "i";
    }

    /// <summary>Directives that are carried out, or that need nothing done because LibreSolvE always works that way.</summary>
    public static IReadOnlyCollection<string> Directives => KnownDirectives;
    private static readonly HashSet<string> KnownDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow", "Arrays", "Attributes", "AutoSetUnits", "AutoUnits", "Bookmark", "CheckUnits", "ClearLookup", "ClearParametric", "Common", "Complex", "Constant", "ConvertEESREFPROPUnits", "CopyToLookup",
        "DefaultArraySize", "DiagramUpdate", "DoLast", "Else", "ElseIf", "EndDoLast", "EndIf", "EndMacro", "Export", "ExportPlot", "ExportText", "HideWindow", "If", "IfNot", "Import", "ImportText", "Include", "Input",
        "IntegralAutoStep", "IntegralTable", "Keyboard", "Load", "Local", "MaxCalls", "OpenLookup", "Private", "Python", "Real", "Recompile", "Reference", "RequiredOutputs", "RunMacroAfter", "SaveLookup", "SaveTable", "SaveVarInfo",
        "ShowWindow", "StopCrit", "StopCriteria", "SumRow", "Syntax", "TabStops", "TabWidth", "Trace", "UnitSystem", "UpdateGuesses", "VarInfo", "Warnings", "Warning",
        "Plot", "PropPlot", "Pde", "Pi", "Buckingham", "Bounds", "Guess", "Solver", "Ode", "Units", "Parametric"
    };

    private static void Remark(string directive, EesPreprocessResult result)
    {
        string? remark = directive.ToUpperInvariant() switch
        {
            "CONVERTEESREFPROPUNITS" => "$ConvertEESREFPROPUnits has no effect: LibreSolvE has fluid data of its own and does not use the REFPROP interface.",
            _ => KnownDirectives.Contains(directive) ? null : $"LibreSolvE does not know the directive ${directive}; the line has no effect."
        };
        if (remark != null && !result.Remarks.Contains(remark)) result.Remarks.Add(remark);
    }

    /// <summary>
    /// After $Keyboard EU a comma is the decimal separator and a semicolon separates the items of a list, until $Keyboard US. The lines are
    /// turned into the other notation, except their texts and comments.
    /// </summary>
    private static string[] WithEuropeanSeparators(string[] lines)
    {
        bool european = false;
        int braces = 0;
        bool comment = false;
        if (!lines.Any(l => KeyboardRegex.IsMatch(l))) return lines;
        var result = new string[lines.Length];
        for (int k = 0; k < lines.Length; k++)
        {
            string line = result[k] = lines[k];
            if (braces == 0 && !comment && KeyboardRegex.Match(line) is { Success: true } keyboard) { european = keyboard.Groups[1].Value.Equals("EU", StringComparison.OrdinalIgnoreCase); continue; }
            var text = new StringBuilder(line.Length);
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (comment) comment = c != '"';
                else if (quoted) quoted = c != '\'';
                else if (c == '{') braces++;
                else if (c == '}') braces = Math.Max(0, braces - 1);
                else if (braces > 0) { }
                else if (c == '"') comment = true;
                else if (c == '\'') quoted = true;
                else if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') { text.Append(line, i, line.Length - i); break; }
                else if (european && c == ',' && i + 1 < line.Length && char.IsAsciiDigit(line[i + 1])) c = '.';
                else if (european && c == ';') c = ',';
                text.Append(c);
            }
            result[k] = text.ToString();
        }
        return result;
    }

    [GeneratedRegex(@"^\s*\$Keyboard\s+(US|EU)\b", RegexOptions.IgnoreCase)]
    private static partial Regex KeyboardRegexPattern();
    private static readonly Regex KeyboardRegex = KeyboardRegexPattern();

    private static string SanitizeUnbalancedBraces(string text)
    {
        // First handle single-line orphan closing brace (e.g. F-Chart psych.EES `Value1=0.5}` where `{` was omitted)
        var lines = text.Split('\n');
        int runningDepth = 0;
        for (int li = 0; li < lines.Length; li++)
        {
            string ln = lines[li];
            int lineDepth = runningDepth;
            bool inS = false, inD = false, hadUnmatchedClose = false;
            for (int i = 0; i < ln.Length; i++)
            {
                char c = ln[i];
                if (lineDepth == 0)
                {
                    if (c == '\'' && !inD) { inS = !inS; continue; }
                    if (c == '"' && !inS) { inD = !inD; continue; }
                }
                if (!inS && !inD)
                {
                    if (c == '{') lineDepth++;
                    else if (c == '}')
                    {
                        if (lineDepth > 0) lineDepth--;
                        else hadUnmatchedClose = true;
                    }
                }
            }
            if (hadUnmatchedClose && runningDepth == 0)
            {
                lines[li] = "{ " + ln.Replace("{", "").Replace("}", "") + " }";
                runningDepth = 0;
            }
            else
            {
                runningDepth = lineDepth;
            }
        }
        text = string.Join("\n", lines);

        var sb = new StringBuilder(text.Length);
        int depth = 0;
        bool inStr = false;
        bool inDbl = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (depth == 0)
            {
                if (c == '\'' && !inDbl) { inStr = !inStr; sb.Append(c); continue; }
                if (c == '"' && !inStr) { inDbl = !inDbl; sb.Append(c); continue; }
            }
            if (!inStr && !inDbl)
            {
                if (c == '{') { depth++; sb.Append(c); continue; }
                if (c == '}')
                {
                    if (depth > 0) { depth--; sb.Append(c); }
                    else sb.Append(' ');
                    continue;
                }
            }
            sb.Append(c);
        }
        while (depth > 0) { sb.Append('}'); depth--; }
        return sb.ToString();
    }

    private static string WithoutComments(string text) => Regex.Replace(text, @"""[^""]*""|\{[^}]*\}", "").Trim();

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

    /// <summary>The path of an included file. Names come from Windows: either slash separates folders and capitals make no difference.</summary>
    private static string FindIncluded(string name, string baseDir, int line)
    {
        const string library = "$USERLIB";
        var roots = new List<string> { baseDir };
        string relative = name.Replace('\\', '/');
        if (relative.StartsWith(library, StringComparison.OrdinalIgnoreCase))
        {
            relative = relative[library.Length..].TrimStart('/');
            roots = UserlibLoader.GetSearchDirectories(baseDir).ToList();
        }
        foreach (string root in roots)
        {
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (File.Exists(full)) return full;
            string? folder = Path.GetDirectoryName(full);
            if (folder != null && Directory.Exists(folder)
                && Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(full), StringComparison.OrdinalIgnoreCase)) is { } other) return other;
        }
        throw new FileNotFoundException($"Line {line}: the $Include file '{name}' was not found{(roots.Count == 0 ? "; " + UserlibLoader.Hint : " in " + string.Join(", ", roots) + ".")}");
    }

    /// <summary>
    /// Puts the equations of $Include files in place: text, .EES, .EEZ and .LIB files, with or without quotes around the name.
    /// Macro files (.EMF) hold no equations and are passed over.
    /// </summary>
    private static string ExpandIncludes(string sourceText, string? baseDir, HashSet<string> visited)
    {
        if (string.IsNullOrEmpty(baseDir)) baseDir = Directory.GetCurrentDirectory();
        var lines = sourceText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var sb = new StringBuilder(sourceText.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            var m = IncludeRegex.Match(lines[i]);
            if (!m.Success)
            {
                if (i < lines.Length - 1) sb.AppendLine(lines[i]);
                else sb.Append(lines[i]);
                continue;
            }
            string name = m.Groups["file"].Value;
            if (name.Length == 0 || !OnlyCommentsRegex.IsMatch(m.Groups["rest"].Value))
                throw new InvalidDataException($"Line {i + 1}: $Include needs the name of one file: {lines[i].Trim()}");
            string extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension == ".emf") { sb.AppendLine(); continue; }
            if (extension is ".lkt" or ".csv") throw new InvalidDataException($"Line {i + 1}: '{name}' is a lookup table. Open it with $OpenLookup.");

            string full = FindIncluded(name, baseDir, i + 1);
            if (!visited.Add(full))
            {
                sb.AppendLine($"{{ '{Path.GetFileName(full)}' is included already }}");
                continue;
            }
            if (External.ExternalRoutine.IsLibrary(full))
            {
                if (External.ExternalRoutine.In(full).Count == 0) throw new InvalidDataException($"Line {i + 1}: '{name}' is not a Windows DLL with functions or procedures for EES.");
                sb.AppendLine($"$Include '{full}'"); // UserlibLoader takes the routines from it
                continue;
            }
            string text = extension == ".lib" ? EesLibraryFiles.ReadLibrary(full) : EesBinaryCodec.ReadFile(full).EquationsText;
            sb.AppendLine(Parsing.SourceLines.Begin(Path.GetFileName(full)));
            if (extension == ".lib") text = $"$Include '{full}'\n" + text; // UserlibLoader looks beside it for the DLLs and tables that it uses
            sb.AppendLine(ExpandIncludes(text, Path.GetDirectoryName(full), visited));
            sb.AppendLine(Parsing.SourceLines.End);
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
