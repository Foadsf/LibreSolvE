using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Session;

/// <summary>Switches the unit check of single equations off and on, with the $CheckUnits lines that EES has for it.</summary>
public static partial class UnitCheckLines
{
    [GeneratedRegex(@"^\s*\$CheckUnits\s+(On|Off)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Directive();

    /// <summary>What a $CheckUnits line says about the equations after it; null for other lines, and for AutoOn and AutoOff.</summary>
    internal static bool? Says(string line) => line.AsSpan().TrimStart() is ['$', 'c' or 'C', ..] && Directive().Match(line) is { Success: true } said ? said.Groups[1].Value.Length == 2 : null;

    /// <summary>Tells of a line whether its equation is left out of the unit check.</summary>
    internal static Func<int, bool>? Unchecked(IEnumerable<DirectiveNode> directives)
    {
        var turns = directives.Select(d => (d.Line, On: Says(d.Text))).Where(t => t.On != null).OrderBy(t => t.Line).ToList();
        return turns.Count == 0 ? null : line => turns.FindLastIndex(t => t.Line < line) is >= 0 and var i && turns[i].On == false;
    }

    /// <summary>The text with the unit check of one equation on or off. The text stays as it is when the line has no equation.</summary>
    /// <param name="line">The line of the equation, from 1.</param>
    public static string Set(string text, int line, bool on)
    {
        string ends = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split(ends).ToList();
        int first = line - 1, last = first;
        if (first < 0 || first >= lines.Count || !lines[first].Contains('=') || lines[first].TrimStart().StartsWith('$')) return text;
        while (last + 1 < lines.Count && lines[last].TrimEnd().EndsWith('&')) last++;
        if (first > 0 && last + 1 < lines.Count && Says(lines[first - 1]) == !on && Says(lines[last + 1]) == on)
        {
            lines.RemoveAt(last + 1);
            lines.RemoveAt(first - 1);
        }
        else
        {
            lines.Insert(last + 1, "$CheckUnits " + (on ? "Off" : "On"));
            lines.Insert(first, "$CheckUnits " + (on ? "On" : "Off"));
        }
        return string.Join(ends, lines);
    }
}
