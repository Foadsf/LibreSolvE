using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A variable information file (.VAR): guesses, limits, units and display formats of variables, for use in other models or as another
/// set of guesses. It has $VarInfo lines, so $Include reads it too.
/// </summary>
public static class VariableFile
{
    /// <summary>The line of a variable; null when there is nothing to say about it.</summary>
    internal static string? Line(EesVariableInfo v)
    {
        var words = new List<string>();
        void Say(string key, string? from, double? value) { if (from != null || value != null) words.Add($"{key}={from ?? ModelFiles.Number(value!.Value)}"); }
        Say("Guess", v.GuessFrom, v.HasNonDefaultGuess ? v.GuessValue : null);
        Say("Lower", v.LowerFrom, v.LowerBound);
        Say("Upper", v.UpperFrom, v.UpperBound);
        if (v.Units.Length > 0) words.Add($"Units='{v.Units}'");
        if (v.Display.Length > 0) words.Add($"Display={v.Display}");
        if (v.KeyOrder > 0) words.Add($"Key='{v.KeyComment.ReplaceLineEndings(" ").Replace('\'', '\u2019')}'");
        return words.Count == 0 ? null : $"$VarInfo {v.Name} {string.Join(' ', words)}";
    }

    /// <summary>The text of a file. Lines of <paramref name="existing"/> about other variables stay as they are, as in EES.</summary>
    /// <exception cref="IOException">What exists is another kind of file.</exception>
    public static string Text(IEnumerable<EesVariableInfo> variables, string? existing = null)
    {
        var all = variables.ToList();
        var lines = all.Select(v => (v.Name, Line: Line(v))).Where(l => l.Line != null).ToList();
        // A variable that has nothing to say any more loses its line.
        var names = all.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = (existing ?? "").ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (old.Count > 0 && !old.Any(l => VariableDirective.Parse(l) != null)) throw new IOException("There is a file of that name that LibreSolvE did not write, perhaps a .VAR file of EES. Choose another name.");
        var kept = old.Where(l => !(VariableDirective.Parse(l) is { } told && names.Contains(told.Name)));
        return string.Concat(kept.Concat(lines.Select(l => l.Line!)).Select(l => l + "\r\n"));
    }

    /// <summary>Gives the variables what the file says about them. Returns how many of them it knows.</summary>
    /// <exception cref="InvalidDataException">The file is not one of these.</exception>
    /// <exception cref="FormatException">A value cannot be read; the message names the variable.</exception>
    public static int Read(string text, IEnumerable<EesVariableInfo> variables)
    {
        var told = text.Split('\n').Select(VariableDirective.Parse).OfType<VariableDirective>().ToList();
        if (told.Count == 0) throw new InvalidDataException("The file has no $VarInfo lines. A .VAR file that EES itself wrote cannot be read yet: open its model in place of it.");
        int known = 0;
        // A file that is refused changes nothing.
        var undo = new List<Action>();
        void Back() { foreach (var action in undo) action(); }
        foreach (var v in variables)
        {
            if (VariableDirective.For(v.Name, told) is not { } said) continue;
            known++;
            static string? Plain(string? text) => VariableDirective.NumberIn(text) is { } number ? number.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : text;
            var now = v.Entries("-inf", "+inf");
            undo.Add(v.Remember());
            try
            {
                v.SetEntries(Plain(said.Guess) ?? now.Guess, Plain(said.Lower) ?? now.Lower, Plain(said.Upper) ?? now.Upper, mindsGuess: said.Guess != null);
                if (said.Display != null) v.Display = said.Display;
                if (said.Key != null) (v.KeyOrder, v.KeyComment) = (v.KeyOrder > 0 ? v.KeyOrder : known, said.Key);
            }
            catch (FormatException wrong) { Back(); throw new FormatException($"{v.Name}: {wrong.Message}", wrong); }
            if (said.Units != null) v.Units = said.Units;
        }
        return known;
    }
}

/// <summary>Uncertainty information (.UNC): which variables are calculated and which are measured, with their uncertainties.</summary>
public static class UncertaintyFile
{
    public static string Text(string calculated, string measured) => $"LibreSolvE uncertainty information\r\nCalculated: {calculated.Trim()}\r\nMeasured: {measured.Trim()}\r\n";

    /// <exception cref="InvalidDataException">The file is not one of these.</exception>
    public static (string Calculated, string Measured) Read(string text)
    {
        string? After(string word) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(word, StringComparison.OrdinalIgnoreCase))?[word.Length..].Trim();
        return After("Calculated:") is { } y && After("Measured:") is { } x ? (y, x) : throw new InvalidDataException("The file has no 'Calculated:' and 'Measured:' lines.");
    }
}
