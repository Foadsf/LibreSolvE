using System.Globalization;
using System.Text;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Diagrams;

public sealed record RichRun(string Text, string? Font, double Size, bool Bold, bool Italic, bool Underlined, int Level, string Color);

/// <summary>A paragraph. Alignment: 0 left, 1 middle, 2 right.</summary>
public sealed record RichLine(IReadOnlyList<RichRun> Runs, int Alignment, double Indent)
{
    /// <summary>The cells when the line is a row of a table; Runs is empty then.</summary>
    public IReadOnlyList<RichCell>? Cells { get; init; }
}

/// <summary>A cell of a table, with its right edge in pixels.</summary>
public sealed record RichCell(IReadOnlyList<RichRun> Runs, double Right, int Alignment);

/// <summary>Formatted text of a Diagram window: the part of the Rich Text Format that its editor writes.</summary>
public static class RichText
{
    private sealed record State(string? Font, double Size, bool Bold, bool Italic, bool Underlined, int Level, int Color, int Alignment, double Indent, bool Skip);

    public static List<RichLine> Read(string rtf)
    {
        var lines = new List<RichLine>();
        var runs = new List<RichRun>();
        var text = new StringBuilder();
        var fonts = new Dictionary<int, string>();
        var colors = new List<string>();
        var saved = new Stack<State>();
        var s = new State(null, 12, false, false, false, 0, 0, 0, 0, false);
        int font = 0;
        string? table = null;
        int red = 0, green = 0, blue = 0;
        var edges = new List<double>();
        var cells = new List<RichCell>();

        void Flush()
        {
            if (text.Length > 0) runs.Add(new RichRun(text.ToString(), s.Font, s.Size, s.Bold, s.Italic, s.Underlined, s.Level, s.Color > 0 && s.Color < colors.Count ? colors[s.Color] : "#000000"));
            text.Clear();
        }
        void EndLine() { Flush(); lines.Add(new RichLine(runs.ToArray(), s.Alignment, s.Indent)); runs.Clear(); }

        void EndCell() { Flush(); cells.Add(new RichCell(runs.ToArray(), cells.Count < edges.Count ? edges[cells.Count] : (cells.Count + 1) * 80, s.Alignment)); runs.Clear(); }

        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c is '\r' or '\n' or '\0') continue;
            if (c == '{') { Flush(); saved.Push(s); continue; }
            if (c == '}')
            {
                if (table == "fonts" && text.Length > 0) { fonts[font] = text.ToString().TrimEnd(';'); text.Clear(); }
                Flush();
                if (saved.Count > 0) s = saved.Pop();
                if (saved.Count <= 1) table = null;
                continue;
            }
            if (c != '\\')
            {
                if (table == "fonts") { if (c == ';') { fonts[font] = text.ToString(); text.Clear(); } else text.Append(c); }
                else if (table == "colors") { if (c == ';') { colors.Add($"#{red:X2}{green:X2}{blue:X2}"); (red, green, blue) = (0, 0, 0); } }
                else if (!s.Skip) text.Append(c);
                continue;
            }
            if (++i >= rtf.Length) break;
            c = rtf[i];
            if (c is '\\' or '{' or '}') { if (!s.Skip) text.Append(c); continue; }
            if (c == '~') { if (!s.Skip) text.Append('\u00A0'); continue; }
            if (c == '*') { s = s with { Skip = true }; continue; }
            if (c == '\'' && i + 2 < rtf.Length && int.TryParse(rtf.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
            {
                if (!s.Skip) text.Append(EesBinaryCodec.DecodeText(new[] { (byte)code }));
                i += 2;
                continue;
            }
            int from = i;
            while (i < rtf.Length && char.IsAsciiLetter(rtf[i])) i++;
            string word = rtf[from..i];
            int number = i;
            if (i < rtf.Length && rtf[i] == '-') i++;
            while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
            int? value = int.TryParse(rtf.AsSpan(number, i - number), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : null;
            if (i >= rtf.Length || rtf[i] != ' ') i--;

            switch (word)
            {
                case "fonttbl": table = "fonts"; break;
                case "colortbl": table = "colors"; break;
                case "stylesheet" or "info" or "pict" or "object" or "header" or "footer": s = s with { Skip = true }; break;
                case "red": red = value ?? 0; break;
                case "green": green = value ?? 0; break;
                case "blue": blue = value ?? 0; break;
                case "f": font = value ?? 0; if (table == null) { Flush(); s = s with { Font = fonts.GetValueOrDefault(font) }; } break;
                case "fs": Flush(); s = s with { Size = (value ?? 24) / 2.0 }; break;
                case "b": Flush(); s = s with { Bold = value != 0 }; break;
                case "i": Flush(); s = s with { Italic = value != 0 }; break;
                case "ul": Flush(); s = s with { Underlined = value != 0 }; break;
                case "ulnone": Flush(); s = s with { Underlined = false }; break;
                case "cf": Flush(); s = s with { Color = value ?? 0 }; break;
                case "super": Flush(); s = s with { Level = value == 0 ? 0 : 1 }; break;
                case "sub": Flush(); s = s with { Level = value == 0 ? 0 : -1 }; break;
                case "nosupersub": Flush(); s = s with { Level = 0 }; break;
                case "plain": Flush(); s = s with { Bold = false, Italic = false, Underlined = false, Level = 0, Color = 0 }; break;
                case "pard": s = s with { Alignment = 0, Indent = 0 }; break;
                case "ql": s = s with { Alignment = 0 }; break;
                case "qc": s = s with { Alignment = 1 }; break;
                case "qr": s = s with { Alignment = 2 }; break;
                case "li": s = s with { Indent = (value ?? 0) / 15.0 }; break; // twentieths of a point to pixels
                case "tab": if (!s.Skip) text.Append("    "); break;
                case "bullet": if (!s.Skip) text.Append('•'); break;
                case "line" or "par": if (!s.Skip && table == null) EndLine(); break;
                case "trowd": edges.Clear(); break;
                case "cellx": edges.Add((value ?? 0) / 15.0); break;
                case "cell": if (!s.Skip) EndCell(); break;
                case "row": if (cells.Count > 0) lines.Add(new RichLine(Array.Empty<RichRun>(), 0, 0) { Cells = cells.ToArray() }); cells.Clear(); break;
                case "u" when value != null:
                    if (!s.Skip) text.Append((char)(ushort)value.Value);
                    if (i + 1 < rtf.Length && rtf[i + 1] == '?') i++;
                    break;
            }
        }
        if (text.Length > 0 || runs.Count > 0) EndLine();
        while (lines.Count > 0 && lines[^1].Cells == null && lines[^1].Runs.All(r => string.IsNullOrWhiteSpace(r.Text))) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static readonly System.Text.RegularExpressions.Regex Embedded = new(@"#([1-4])([A-Za-z][\w]*\$?(?:\[[^\]\s]+\])?)");

    /// <summary>
    /// Puts values in place of the codes for variables: #1x is the value, #2x the value with units, #3x the name as well, and #4x only the units.
    /// A code may go over several runs; the value looks as its # does.
    /// </summary>
    public static IReadOnlyList<RichRun> Fill(IReadOnlyList<RichRun> runs, Func<int, string, string?> value)
    {
        string all = string.Concat(runs.Select(r => r.Text));
        if (!all.Contains('#')) return runs;
        var filled = new List<RichRun>();
        int at = 0, run = 0, start = 0;
        void Copy(int to)
        {
            while (at < to)
            {
                while (at >= start + runs[run].Text.Length) start += runs[run++].Text.Length;
                int end = Math.Min(to, start + runs[run].Text.Length);
                filled.Add(runs[run] with { Text = all[at..end] });
                at = end;
            }
        }
        foreach (System.Text.RegularExpressions.Match m in Embedded.Matches(all))
        {
            if (value(m.Groups[1].Value[0] - '0', m.Groups[2].Value) is not { } text) continue;
            Copy(m.Index);
            while (at >= start + runs[run].Text.Length) start += runs[run++].Text.Length;
            filled.Add(runs[run] with { Text = text });
            at = m.Index + m.Length;
        }
        Copy(all.Length);
        return filled;
    }
}
