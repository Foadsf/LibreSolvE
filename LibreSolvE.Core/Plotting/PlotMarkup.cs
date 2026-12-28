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
        ['¥'] = '∞', ['£'] = '≤', ['³'] = '≥', ['´'] = '×', ['¹'] = '≠', ['»'] = '≈', ['¶'] = '∂', ['Ñ'] = '∇', ['Ö'] = '√', ['ò'] = '∫', ['å'] = '∑', ['®'] = '→', ['·'] = '•', ['¸'] = '÷'
    };

    public static List<TextRun> Parse(string text)
    {
        var runs = new List<TextRun>();
        var piece = new StringBuilder();
        bool bold = false, italic = false, underlined = false, symbol = false;
        int level = 0;
        bool nameSubscript = false; // begun by _ or [, so it ends with the name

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
            if (c == '[' && afterName && text.IndexOf(']', i) > i && !symbol) { if (level == 0) Level(-1, true); else piece.Append(','); continue; }
            if (c == ']' && nameSubscript) { Level(0); continue; }
            if (nameSubscript && !char.IsLetterOrDigit(c) && c is not (',' or '.' or '`')) Level(0);
            if (c == '`') c = '′';
            if (symbol) c = SymbolKeys.IndexOf(c) is >= 0 and var k ? SymbolText[k] : OtherSymbols.GetValueOrDefault(c, c);
            piece.Append(c);
        }
        Flush();
        return runs;
    }

    /// <summary>The text without styles, for terminals and window titles.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (TextRun run in Parse(text))
            plain.Append(run.Level < 0 && plain.Length > 0 ? "_" : run.Level > 0 ? "^" : "").Append(run.Text);
        return plain.ToString().Normalize(NormalizationForm.FormC).Trim();
    }
}
