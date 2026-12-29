// LibreSolvE.Core/Session/Preferences.cs
using System.Globalization;
using System.Text.Json;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>
/// What the user wants in every model: EES's Preferences and Default Info. The graphical, the terminal and the command line
/// app share them. The engine never reads them by itself; an app calls <see cref="Load"/> and <see cref="Apply"/>.
/// </summary>
public sealed class Preferences
{
    /// <summary>Folders with .LIB, .LKT and DLL files that every model can use, besides Userlib and LSE_USERLIB_DIR.</summary>
    public List<string> LibraryFolders { get; set; } = new();
    /// <summary>Files in those folders that models do not use; the Library Manager keeps the list.</summary>
    public List<string> SkippedLibraries { get; set; } = new();
    /// <summary>What a new model says after $UnitSystem; empty for no line.</summary>
    public string UnitSystem { get; set; } = "";
    /// <summary>0 for no autosave.</summary>
    public int AutosaveMinutes { get; set; } = 5;
    public double FontSize { get; set; } = 13;
    public bool DarkTheme { get; set; }
    public bool HideToolBar { get; set; }
    /// <summary>Default Info: guess, limits and units by the first letter of a variable.</summary>
    public SortedDictionary<char, LetterDefault> Letters { get; set; } = new();

    public static string DefaultPath => Path.Combine(DataFolder, "preferences.json");
    internal static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LibreSolvE");

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    /// <summary>The saved preferences, or those of a new installation when there are none or the file is damaged.</summary>
    public static Preferences Load(string? path = null)
    {
        path ??= DefaultPath;
        // Reading a file that is not there costs more time than all of the rest: the exception.
        if (!File.Exists(path)) return new();
        try
        {
            var read = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path), Format) ?? new();
            read.LibraryFolders ??= new();
            read.SkippedLibraries ??= new();
            read.UnitSystem ??= "";
            read.Letters = new(read.Letters?.Where(l => l.Value != null).ToDictionary(l => char.ToUpperInvariant(l.Key), l => l.Value) ?? new());
            (read.AutosaveMinutes, read.FontSize) = (Math.Clamp(read.AutosaveMinutes, 0, 600), Math.Clamp(read.FontSize, 8, 40));
            return read;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return new(); }
    }

    /// <exception cref="IOException">The file cannot be written.</exception>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // A crash while writing must not cost the old file.
        string half = path + ".new";
        File.WriteAllText(half, JsonSerializer.Serialize(this, Format));
        File.Move(half, path, overwrite: true);
    }

    /// <summary>Makes the libraries, Default Info and the user's own constants count in this process.</summary>
    public void Apply()
    {
        VariableStore.UserConstants = UserConstants.Read();
        UserlibLoader.PreferredFolders = LibraryFolders.ToList();
        UserlibLoader.SkippedFiles = SkippedLibraries.ToList();
        SolverSettings.PreferredDefaults = Letters.Count == 0 ? null : new Dictionary<char, LetterDefault>(Letters);
    }

    /// <summary>The equations a new model starts with. The unit system is written out, so that the model means the same on another computer.</summary>
    public string NewModelText() => UnitSystem.Trim().Length == 0 ? "" : $"$UnitSystem {UnitSystem.Trim()}\n\n";

    /// <summary>The words as they belong after $UnitSystem.</summary>
    /// <exception cref="FormatException">A word is no unit.</exception>
    public static string CheckedUnitSystem(string words)
    {
        words = string.Join(' ', words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.StartsWith("$UnitSystem", StringComparison.OrdinalIgnoreCase)) words = words[11..].Trim();
        string[] known = { "SI", "ENG", "MASS", "MOLAR", "MOLE", "C", "K", "F", "R", "PA", "KPA", "BAR", "MPA", "PSIA", "ATM", "J", "KJ", "MJ", "BTU", "DEG", "RAD", "DEGREES", "RADIANS" };
        if (words.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => !known.Contains(w.ToUpperInvariant())) is { } wrong)
            throw new FormatException($"'{wrong}' is not part of a unit system. An example is: SI C kPa kJ mass deg");
        return words;
    }

    /// <summary>A line such as "T guess=300 lower=0 units=K" for every letter that has something set.</summary>
    public string LettersText() => string.Join("\n", Letters.Select(l => $"{l.Key} {l.Value}"));

    /// <exception cref="FormatException">A line cannot be read; the message tells which.</exception>
    public static SortedDictionary<char, LetterDefault> ParseLetters(string text)
    {
        var letters = new SortedDictionary<char, LetterDefault>();
        foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            string[] words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words[0].TrimEnd('*').Length != 1 || !char.IsLetter(words[0][0])) throw new FormatException($"'{line}' has to start with one letter, as in: T guess=300 units=K");
            double? guess = null, lower = null, upper = null;
            string units = "";
            foreach (string word in words.Skip(1))
            {
                int at = word.IndexOf('=');
                string key = at < 0 ? word : word[..at].ToLowerInvariant(), value = at < 0 ? "" : word[(at + 1)..].Trim('\'', '"', '[', ']');
                double Number() => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) ? v : throw new FormatException($"'{word}' in '{line}' needs a number.");
                switch (key)
                {
                    case "guess": guess = Number(); break;
                    case "lower": lower = Number(); break;
                    case "upper": upper = Number(); break;
                    case "units" when at > 0: units = value; break;
                    default: throw new FormatException($"'{word}' is none of guess=, lower=, upper=, units=.");
                }
            }
            if (lower > upper) throw new FormatException($"'{line}': the lower limit is above the upper one.");
            if (guess < lower || guess > upper) throw new FormatException($"'{line}': the guess is outside the limits.");
            var given = new LetterDefault(guess, lower, upper, units);
            if (!given.IsEmpty) letters[char.ToUpperInvariant(words[0][0])] = given;
        }
        return letters;
    }
}
