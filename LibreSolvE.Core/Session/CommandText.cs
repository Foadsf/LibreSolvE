using System.Text;
using System.Text.RegularExpressions;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A directive or macro command split into words: <c>$SaveTable 'Lookup 1' f$ /N /R2..5</c> has two arguments and the options N and R.
/// Quotes stay on the words, so that 'x' (a text) and x (a variable) differ.
/// </summary>
public sealed partial class CommandText
{
    public string Name { get; private init; } = "";
    public List<string> Arguments { get; } = new();
    private readonly List<string> _options = new();

    [GeneratedRegex(@"^/([A-Za-z][A-Za-z0-9]*(\$(\[.*\])?)?(\.\..*)?|[A-Za-z]'.*'|[A-Za-z]+=.*)$")]
    private static partial Regex OptionPattern();

    public static CommandText Parse(string line)
    {
        var words = Words(line);
        var command = new CommandText { Name = words.Count > 0 ? words[0] : "" };
        foreach (string word in words.Skip(1))
            if (OptionPattern().IsMatch(word)) command._options.Add(word[1..]);
            else command.Arguments.Add(word);
        return command;
    }

    /// <summary>Splits at spaces, commas and semicolons outside quotes and brackets. "Rows = 5" is one word.</summary>
    public static List<string> Words(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false;
        int depth = 0;
        void End()
        {
            if (word.Length > 0) words.Add(word.ToString());
            word.Clear();
        }
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'') quoted = !quoted;
            if (!quoted)
            {
                if (c is '(' or '[') depth++;
                if (c is ')' or ']') depth = Math.Max(0, depth - 1);
                if (c == '=' && depth == 0)
                {
                    if (word.Length == 0 && words.Count > 0) { word.Append(words[^1]); words.RemoveAt(words.Count - 1); }
                    word.Append(c);
                    while (i + 1 < line.Length && char.IsWhiteSpace(line[i + 1])) i++;
                    continue;
                }
                if (depth == 0 && (char.IsWhiteSpace(c) || c is ',' or ';')) { End(); continue; }
                if (char.IsWhiteSpace(c)) continue;
                if (c == '/' && depth == 0 && word.Length > 1 && word[0] == '/') End(); // /H/Q
            }
            word.Append(c);
        }
        End();
        return words;
    }

    /// <summary>Null when the option is absent, "" for /N, "2..5" for /R2..5 and /Rows=2..5.</summary>
    public string? Option(string name)
    {
        foreach (string option in _options)
        {
            if (option.Equals(name, StringComparison.OrdinalIgnoreCase)) return "";
            if (option.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) return option[(name.Length + 1)..];
            if (name.Length == 1 && option.Length > 1 && option.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (char.IsDigit(option[1]) || option[1] == '\'' || option.Contains('$'))) return option[1..];
        }
        return null;
    }

    public bool Has(string option) => Option(option) != null;

    /// <summary>The value of a word such as Rows=1..10, which it also takes out of the arguments.</summary>
    public string? Take(string key)
    {
        int i = Arguments.FindIndex(a => a.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
        if (i < 0) return Option(key);
        string value = Arguments[i][(key.Length + 1)..];
        Arguments.RemoveAt(i);
        return value;
    }

    /// <summary>The value of a word with its unit, which is a word of its own: Width=12 cm. The unit is null when none of <paramref name="units"/> follows.</summary>
    public (string Value, string? Unit)? TakeWithUnit(string key, params string[] units)
    {
        int i = Arguments.FindIndex(a => a.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
        if (Take(key) is not { } value) return null;
        if (i < 0 || i >= Arguments.Count || Array.Find(units, u => u.Equals(Arguments[i], StringComparison.OrdinalIgnoreCase)) is not { } unit) return (value, null);
        Arguments.RemoveAt(i);
        return (value, unit);
    }

    /// <summary>Whether a single word such as Legend is among the arguments, which it also takes out of them.</summary>
    public bool TakeWord(string word)
    {
        int i = Arguments.FindIndex(a => a.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) Arguments.RemoveAt(i);
        return i >= 0;
    }

    public string Need(int index, string what) => index < Arguments.Count ? Arguments[index] : throw new FormatException($"{Name} needs {what}.");
}
