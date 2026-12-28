using System.Text;

namespace LibreSolvE.Core.Plotting;

/// <summary>A piece of text in one style. Level 1 is a superscript, -1 a subscript.</summary>
public readonly record struct TextRun(string Text, int Level, bool Bold, bool Italic, bool Underlined);

/// <summary>
/// The codes EES embeds in plot texts: \b bold, \i italic, \- underlined, \s Greek, \u superscript, \d subscript,
/// \n back to normal, \. dot over the letter before; _ and [ ] make a subscript in the name of a variable.
/// </summary>
public static class PlotMarkup
{
    // The Symbol font, for the characters that have a letter key.
    private const string SymbolKeys = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string SymbolText = "αβχδεφγηιϕκλμνοπθρστυϖωξψζΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ";

    private static readonly Dictionary<char, char> OtherSymbols = new()
    {
        ['¥'] = '∞', ['£'] = '≤', ['³'] = '≥', ['´'] = '×', ['¹'] = '≠', ['»'] = '≈', ['¶'] = '∂', ['Ñ'] = '∇', ['Ö'] = '√', ['ò'] = '∫', ['å'] = '∑', ['®'] = '→', ['·'] = '•', ['¸'] = '÷',
        ['¢'] = '′', ['¬'] = '←', ['µ'] = '∝', ['º'] = '≡', ['×'] = '⋅', ['Õ'] = '∏', ['Þ'] = '⇒', ['Î'] = '∈', ['"'] = '∀', ['¼'] = '…'
    };

    /// <summary>The letter key of a character in the Symbol font, or null when that font does not have it.</summary>
    internal static char? SymbolKey(char c)
    {
        if (c is '−' or '∆' or 'µ') return c switch { '−' => '-', '∆' => 'D', _ => 'm' };
        if (SymbolText.IndexOf(c) is >= 0 and var letter) return SymbolKeys[letter];
        foreach (var (key, symbol) in OtherSymbols) if (symbol == c) return key;
        return null;
    }

    public static List<TextRun> Parse(string text)
    {
        var runs = new List<TextRun>();
        var piece = new StringBuilder();
        bool bold = false, italic = false, underlined = false, symbol = false;
        int level = 0;
        bool nameSubscript = false, bracket = false; // begun by _ or [, so it ends with the name

        void Flush()
        {
            if (piece.Length > 0) runs.Add(new TextRun(piece.ToString(), level, bold, italic, underlined));
            piece.Clear();
        }
        void Level(int to, bool byName = false) { Flush(); level = to; nameSubscript = byName; }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                char code = i + 1 < text.Length ? text[i + 1] : '\0';
                switch (code)
                {
                    case 'b': Flush(); bold = !bold; i++; break;
                    case 'i': Flush(); italic = !italic; i++; break;
                    case '-': Flush(); underlined = !underlined; i++; break;
                    case 's': symbol = true; i++; break;
                    case 'u': Level(1); i++; break;
                    case 'd': Level(-1); i++; break;
                    case 'n': Level(0); symbol = false; i++; break;
                    case 'm': Level(0); piece.Append(' '); i++; break;
                    case '.': piece.Append('\u0307'); i++; break;
                    case '[' or ']' or '_' or '|': if (nameSubscript) Level(0); piece.Append(code); i++; break;
                    case 'f' when i + 2 < text.Length && text[i + 2] is 's' or 'n' or 'c':
                        i += 2;
                        for (int digits = 0; digits < 2 && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]); digits++) i++;
                        break;
                    default: Level(0); symbol = false; break; // a single \ ends a super- or subscript
                }
                continue;
            }
            bool afterName = i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '`' or '.' or '\\');
            if (c == '_' && afterName && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])) { if (level == 0) Level(-1, true); else piece.Append(','); continue; }
            if (c == '[' && afterName && text.IndexOf(']', i) > i && !symbol) { bracket = true; if (level == 0) Level(-1, true); else piece.Append(','); continue; }
            if (c == ']' && nameSubscript) { Level(0); if (bracket) { bracket = false; continue; } }
            if (nameSubscript && !char.IsLetterOrDigit(c) && c is not (',' or '.' or '`')) Level(0);
            if (c == '`') c = '′';
            if (symbol) c = Symbol(c);
            piece.Append(c);
        }
        Flush();
        return runs;
    }

    /// <summary>The texts of the lines that \m separates.</summary>
    public static IEnumerable<string> Lines(string text) => text.Replace("\\m", "\n").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static readonly System.Text.RegularExpressions.Regex Greek = new(@"(?<![A-Za-z])(ALPHA|BETA|GAMMA|DELTA|EPSILON|ZETA|ETA|THETA|IOTA|KAPPA|LAMBDA|MU|NU|XI|PI|RHO|SIGMA|TAU|UPSILON|PHI|CHI|PSI|OMEGA|INFINITY)(?![a-z]{2})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private const string GreekSmall = "αβγδεζηθικλμνξπρστυφχψω∞", GreekLarge = "ΑΒΓΔΕΖΗΘΙΚΛΜΝΞΠΡΣΤΥΦΧΨΩ∞";
    private static readonly string[] GreekNames = "alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi pi rho sigma tau upsilon phi chi psi omega infinity".Split(' ');

    /// <summary>The name of a variable as EES shows it: m_dot with a dot, T_1 with a subscript, eta as a Greek letter.</summary>
    public static List<TextRun> Name(string variable)
    {
        string name = variable;
        foreach (var (word, mark) in new[] { ("_dot", '\u0307'), ("_bar", '\u0304'), ("_hat", '\u0302') })
            if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) is > 0 and var at && (at + 4 == name.Length || !char.IsLetterOrDigit(name[at + 4])))
            {
                int start = at;
                while (start > 0 && char.IsLetter(name[start - 1])) start--;
                string letters = GreekLetters(name[start..at]);
                name = name[..start] + letters + mark + name[(at + 4)..];
            }
        // A mark is no letter, so what follows it would not be read as the rest of a name.
        var runs = new List<TextRun>();
        int end = name.IndexOfAny(new[] { '_', '[' });
        string first = end < 0 ? name : name[..end];
        runs.Add(new TextRun(GreekLetters(first), 0, false, false, false));
        if (end >= 0) runs.Add(new TextRun(GreekLetters(name[(end + 1)..].Replace("[", ",").Replace("]", "").Replace('_', ',')), -1, false, false, false));
        return runs;
    }

    private static string GreekLetters(string text) => Greek.Replace(text, m =>
        Array.IndexOf(GreekNames, m.Value.ToLowerInvariant()) is >= 0 and var i ? (m.Value.All(char.IsUpper) ? GreekLarge : GreekSmall)[i].ToString() : m.Value);

    private static char Symbol(char key) => SymbolKeys.IndexOf(key) is >= 0 and var k ? SymbolText[k] : OtherSymbols.GetValueOrDefault(key, key);

    /// <summary>What the Symbol font shows for these characters; pictures store them also as U+F000 and up.</summary>
    public static string FromSymbolFont(string text) => string.Concat(text.Select(c => Symbol(c is >= '\uF000' and <= '\uF0FF' ? (char)(c - 0xF000) : c)));

    /// <summary>The text without styles, for terminals and window titles.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (TextRun run in Parse(text))
            plain.Append(run.Level < 0 && plain.Length > 0 ? "_" : run.Level > 0 ? "^" : "").Append(run.Text);
        return plain.ToString().Normalize(NormalizationForm.FormC).Trim();
    }
}
