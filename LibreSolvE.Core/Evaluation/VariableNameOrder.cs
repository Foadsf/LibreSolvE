namespace LibreSolvE.Core.Evaluation;

/// <summary>Alphabetical, but numbers by their value: T[2] comes before T[10].</summary>
public sealed class VariableNameOrder : IComparer<string>
{
    public static readonly VariableNameOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x == null || y == null) return x == y ? 0 : x == null ? -1 : 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                ReadOnlySpan<char> a = Number(x, ref i), b = Number(y, ref j);
                int order = a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
                if (order != 0) return order;
                continue;
            }
            char c = char.ToUpperInvariant(x[i++]), d = char.ToUpperInvariant(y[j++]);
            if (c != d) return c.CompareTo(d);
        }
        int rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }

    private static ReadOnlySpan<char> Number(string s, ref int at)
    {
        while (at < s.Length - 1 && s[at] == '0' && char.IsAsciiDigit(s[at + 1])) at++;
        int start = at;
        while (at < s.Length && char.IsAsciiDigit(s[at])) at++;
        return s.AsSpan(start, at - start);
    }
}
