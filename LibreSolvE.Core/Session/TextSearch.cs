namespace LibreSolvE.Core.Session;

/// <summary>What EES's Find and Replace windows look for in the equations.</summary>
/// <param name="WholeWord">T is then not found in T_1 or in COS_T; an array element such as T[1] is a T.</param>
public sealed record TextSearch(string What, bool MatchCase = false, bool WholeWord = false)
{
    private StringComparison How => MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static bool OfName(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

    private bool Counts(string text, int at)
        => !WholeWord || !(at > 0 && OfName(text[at - 1]) && OfName(What[0])) && !(at + What.Length < text.Length && OfName(text[at + What.Length]) && OfName(What[^1]));

    /// <summary>Where it stands at or after a place, or -1.</summary>
    public int Next(string text, int from)
    {
        if (What.Length == 0) return -1;
        for (int at = Math.Clamp(from, 0, text.Length); (at = text.IndexOf(What, at, How)) >= 0; at++) if (Counts(text, at)) return at;
        return -1;
    }

    /// <summary>Where the last one that ends at or before a place stands, or -1.</summary>
    public int Last(string text, int before)
    {
        int found = -1;
        for (int at = Next(text, 0); at >= 0 && at + What.Length <= before; at = Next(text, at + What.Length)) found = at;
        return found;
    }

    /// <summary>The next or the previous one, starting again at the other end of the text.</summary>
    public int Around(string text, int start, int end, bool backwards)
        => backwards ? Last(text, start) is >= 0 and var before ? before : Last(text, text.Length) : Next(text, end) is >= 0 and var after ? after : Next(text, 0);

    public int Count(string text)
    {
        int count = 0;
        for (int at = Next(text, 0); at >= 0; at = Next(text, at + What.Length)) count++;
        return count;
    }

    public bool IsAt(string text, int start, int end) => end - start == What.Length && What.Length > 0 && Next(text, start) == start;

    public string ReplaceAll(string text, string with)
    {
        var result = new System.Text.StringBuilder();
        int from = 0;
        for (int at = Next(text, 0); at >= 0; at = Next(text, from)) { result.Append(text, from, at - from).Append(with); from = at + What.Length; }
        return result.Append(text, from, text.Length - from).ToString();
    }
}
