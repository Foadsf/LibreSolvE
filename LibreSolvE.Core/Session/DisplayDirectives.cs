using System.Text.RegularExpressions;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>What a model says about how its solution is shown: $ShowWindow, $HideWindow, $SumRow and $Arrays.</summary>
/// <param name="Window">The window to bring to the front: Equations, Formatted, Plot, Diagram, Solution, Arrays, Parametric, Lookup, Residuals, Integral, Report or None; null when the model does not say.</param>
/// <param name="Tab">The name or number of the table, plot or diagram in it.</param>
/// <param name="Hidden">The windows that are not to appear.</param>
/// <param name="SumRow">Whether a Parametric table ends with a row of sums.</param>
/// <param name="ArraysInSolution">True when arrays belong in the Solution window, false when in the Arrays window only, null when the model does not say.</param>
public sealed record DisplayDirectives(string? Window, string? Tab, IReadOnlySet<string> Hidden, bool SumRow, bool? ArraysInSolution)
{
    private static readonly string[] Windows = { "Equations", "Warnings", "Formatted", "Plot", "Diagram", "Solution", "Arrays", "Parametric", "Lookup", "Residuals", "Integral", "Report", "None" };

    public static DisplayDirectives Of(LseExecutionResult result)
    {
        string? window = null, tab = null;
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool sum = false;
        bool? arrays = null;
        foreach (string line in result.DataDirectives)
        {
            var words = line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            string first = words.Length > 1 ? words[1].Trim('\'', ',') : "";
            bool off = first.Equals("Off", StringComparison.OrdinalIgnoreCase);
            switch (words[0].ToUpperInvariant())
            {
                case "$SHOWWINDOW" when WindowOf(first) is { } name:
                    window = name;
                    string rest = words.Length > 2 ? words[2].Trim() : "";
                    tab = rest.EndsWith('$') && result.Store?.HasStringVariable(rest) == true ? result.Store.GetStringVariable(rest) : rest.Trim('\'');
                    if (tab?.Length == 0) tab = null;
                    break;
                case "$HIDEWINDOW" when WindowOf(first) is { } name: hidden.Add(name); break;
                case "$SUMROW": sum = !off; break;
                case "$ARRAYS": arrays = off; break;
            }
        }
        return new(window, tab, hidden, sum, arrays);
    }

    private static string? WindowOf(string word) => word.Length < 3 ? null : Windows.FirstOrDefault(w => w.StartsWith(word, StringComparison.OrdinalIgnoreCase) || word.StartsWith(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The place in a list that <see cref="Tab"/> names, by name or by number from 1; -1 when there is none.</summary>
    public int IndexIn(IReadOnlyList<string> names)
    {
        if (Tab == null) return -1;
        for (int i = 0; i < names.Count; i++) if (names[i].Trim().Equals(Tab.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
        return int.TryParse(Tab, out int number) && number >= 1 && number <= names.Count ? number - 1 : -1;
    }
}

/// <summary>$Bookmark lines, which the Search menu lists by name.</summary>
public static partial class Bookmarks
{
    [GeneratedRegex(@"^[ \t]*\$Bookmark[ \t]+([^\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Line();

    /// <summary>The names in alphabetical order, with the place of each line in the text and its number from 0.</summary>
    public static IReadOnlyList<(string Name, int Position, int Line)> In(string text)
        => Line().Matches(text).Select(m => (EesPreprocessor.WithoutLineComments(m.Groups[1].Value).Trim(), m.Index, text.AsSpan(0, m.Index).Count('\n')))
            .Where(b => b.Item1.Length > 0).OrderBy(b => b.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
}
