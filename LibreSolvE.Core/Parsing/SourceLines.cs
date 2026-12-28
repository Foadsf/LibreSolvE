namespace LibreSolvE.Core.Parsing;

/// <summary>
/// Where the lines of a text with $Include files in place come from. Included text stands between two marker comments, so that messages
/// give the line numbers of the user's own text: everything from a file counts as the line of its $Include.
/// </summary>
public sealed class SourceLines
{
    private readonly (int Line, string? File, int LineInFile)[] _lines;

    internal static string Begin(string file) => "{\uE000" + file.Replace('}', ')') + "}";
    internal const string End = "{\uE000/}";

    private SourceLines((int, string?, int)[] lines) => _lines = lines;

    /// <summary>Null when the text has no included files.</summary>
    public static SourceLines? Of(string text)
    {
        if (!text.Contains('\uE000')) return null;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var map = new (int, string?, int)[lines.Length];
        var open = new Stack<(string File, int Line)>();
        int own = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            bool begins = line.StartsWith("{\uE000", StringComparison.Ordinal) && !line.StartsWith(End, StringComparison.Ordinal);
            if (line.StartsWith(End, StringComparison.Ordinal) && open.Count > 0) { open.Pop(); map[i] = (own, null, 0); continue; }
            if (begins)
            {
                // The marker stands for the $Include statement in the text around it.
                Count();
                // The text of a library starts with a line that names it.
                string file = line[2..].TrimEnd().TrimEnd('}');
                open.Push((file, file.EndsWith(".lib", StringComparison.OrdinalIgnoreCase) ? -1 : 0));
                map[i] = (own, null, 0);
                continue;
            }
            Count();
            map[i] = open.TryPeek(out var inner) ? (own, inner.File, inner.Line) : (own, null, 0);
        }
        return new SourceLines(map);

        void Count()
        {
            if (open.TryPop(out var file)) open.Push((file.File, file.Line + 1));
            else own++;
        }
    }

    public int Own(int line) => line >= 1 && line <= _lines.Length ? _lines[line - 1].Line : line;

    /// <summary>"3", or "1 (pumps.lib, line 20)" for a line of an included file.</summary>
    public string Describe(int line)
        => line >= 1 && line <= _lines.Length && _lines[line - 1] is { File: { } file } from ? $"{from.Line} ({file}, line {from.LineInFile})" : Own(line).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
