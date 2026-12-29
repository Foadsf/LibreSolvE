namespace LibreSolvE.Core.Formatting;

/// <summary>What a piece of the equations is. A comment that starts with ! is a <see cref="Heading"/>, which EES shows in another colour.</summary>
public enum EquationPart { Comment, Heading, Hidden, Directive, Keyword, Function, Text, Unit, Number }

public readonly record struct ColoredPiece(int Start, int Length, EquationPart Part)
{
    public int End => Start + Length;
}

/// <summary>Finds the comments, functions, units and numbers in a text of equations, also while it is being typed and does not parse yet.</summary>
public static class EquationColors
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "FUNCTION", "PROCEDURE", "SUBPROGRAM", "MODULE", "END", "CALL", "DUPLICATE", "IF", "THEN", "ELSE", "ENDIF", "REPEAT", "UNTIL", "GOTO", "RETURN", "CASE", "AND", "OR", "NOT", "PRINT"
    };

    public static List<ColoredPiece> Of(string text)
    {
        var pieces = new List<ColoredPiece>();
        bool unitMayFollow = false, lineStart = true;
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (c == '\n') { lineStart = true; unitMayFollow = false; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            int from = i;
            bool first = lineStart;
            lineStart = false;
            switch (c)
            {
                case '"':
                    do i++; while (i < text.Length && (text[i] != '"' || (i + 1 < text.Length && text[i + 1] == '"' && i++ > 0)));
                    i = Math.Min(text.Length, i + 1);
                    Add(from + 1 < text.Length && text[from + 1] == '!' ? EquationPart.Heading : EquationPart.Comment);
                    lineStart = first;
                    continue;
                case '{':
                    for (int depth = 0; i < text.Length; i++)
                    {
                        if (text[i] == '{') depth++;
                        else if (text[i] == '}' && --depth == 0) { i++; break; }
                    }
                    // {$PDE ...} and the like are commands of LibreSolvE, which EES takes for comments.
                    Add(from + 1 < text.Length && text[from + 1] == '$' ? EquationPart.Directive : EquationPart.Hidden);
                    lineStart = first;
                    continue;
                case '/' when i + 1 < text.Length && text[i + 1] == '/':
                    while (i < text.Length && text[i] != '\n') i++;
                    Add(EquationPart.Comment);
                    continue;
                case '$' when first:
                    while (i < text.Length && text[i] is not ('\n' or '"' or '{')) i++;
                    Add(EquationPart.Directive);
                    continue;
                case '\'':
                    do i++; while (i < text.Length && text[i] is not ('\'' or '\n'));
                    if (i < text.Length && text[i] == '\'') i++;
                    Add(EquationPart.Text);
                    unitMayFollow = true;
                    continue;
                case '[' when unitMayFollow:
                    while (i < text.Length && text[i] is not (']' or '\n')) i++;
                    if (i < text.Length && text[i] == ']') i++;
                    Add(EquationPart.Unit);
                    unitMayFollow = false;
                    continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || (text[i] == '.' && !(i + 1 < text.Length && text[i + 1] == '.')))) i++;
                if (i < text.Length && text[i] is 'e' or 'E')
                {
                    int e = i + 1;
                    if (e < text.Length && text[e] is '+' or '-') e++;
                    if (e < text.Length && char.IsAsciiDigit(text[e])) { i = e; while (i < text.Length && char.IsAsciiDigit(text[i])) i++; }
                }
                Add(EquationPart.Number);
                unitMayFollow = true;
                continue;
            }
            if (char.IsLetter(c))
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '|' or '`' or '#' or '$')) i++;
                string name = text[from..i];
                int next = i;
                while (next < text.Length && text[next] is ' ' or '\t') next++;
                if (Keywords.Contains(name)) Add(EquationPart.Keyword);
                else if (next < text.Length && text[next] == '(') Add(EquationPart.Function);
                unitMayFollow = false;
                continue;
            }
            unitMayFollow = false;
            i++;
            continue;

            void Add(EquationPart part) => pieces.Add(new ColoredPiece(from, i - from, part));
        }
        return pieces;
    }

    /// <summary>The word that ends at a place, to complete it, or null inside a comment, a text or a unit.</summary>
    public static (int Start, string Word)? WordBefore(string text, int caret)
    {
        int start = Math.Min(caret, text.Length);
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '$' or '#')) start--;
        if (start == caret || start >= text.Length || !(char.IsLetter(text[start]) || text[start] == '$')) return null;
        foreach (ColoredPiece piece in Of(text[..caret]))
            if (piece.Start < caret && piece.End >= caret && piece.Part is EquationPart.Comment or EquationPart.Heading or EquationPart.Hidden or EquationPart.Text or EquationPart.Unit && piece.Start < start) return null;
        return (start, text[start..caret]);
    }
}
