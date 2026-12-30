using System.Globalization;
using System.Text;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Session;

/// <summary>
/// The constants that a user keeps for all models, in a file like EES's Constants.txt: name, description, value and units in SI, value and
/// units in English units, with tabs between them. That file of EES can be put in its place as it is.
/// </summary>
public static class UserConstants
{
    public static string DefaultPath => Path.Combine(Preferences.DataFolder, "Constants.txt");

    /// <summary>The constants of a file; none when it is not there. Lines that are no constant are passed over.</summary>
    public static IReadOnlyList<ConstantInfo> Read(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path)) return Array.Empty<ConstantInfo>();
        try { return Known(Lines(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<ConstantInfo>(); }
    }

    private static List<ConstantInfo> Known(IEnumerable<string> lines) => lines.Select(ReadLine).OfType<ConstantInfo>().GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();

    private static List<string> Lines(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string text;
        // EES writes the letters of Windows, other editors UTF-8.
        try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static ConstantInfo? ReadLine(string line)
    {
        if (line.StartsWith("//", StringComparison.Ordinal)) return null;
        string[] parts = line.Split('\t');
        string Part(int i) => i < parts.Length ? parts[i].Trim() : "";
        string name = Part(0);
        if (!IsName(name)) return null;
        if (name.EndsWith('$')) return new ConstantInfo(name, Part(1), double.NaN, "", double.NaN, "", Part(2).Trim('\''));
        if (!Number(Part(2), out double si)) return null;
        // Some lines of EES have no English value: it is the same then.
        return Number(Part(4), out double english) ? new ConstantInfo(name, Part(1), si, Part(3), english, Part(5)) : new ConstantInfo(name, Part(1), si, Part(3), si, Part(3));
    }

    private static bool Number(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>Whether a constant can have this name: a letter first, and # or #$ at the end.</summary>
    public static bool IsName(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z][A-Za-z0-9_\\]*#\$?$");

    /// <exception cref="FormatException">It cannot be a constant.</exception>
    public static void Check(ConstantInfo constant)
    {
        if (!IsName(constant.Name)) throw new FormatException("The name of a constant begins with a letter and ends with #, or with #$ for a text.");
        if (VariableStore.IsStandardConstant(constant.Name)) throw new FormatException($"LibreSolvE has a constant {constant.Name} already.");
        if (constant.Text == null != (constant.Name[^1] != '$')) throw new FormatException("Only the name of a text ends with #$.");
        if (constant.Text == null && !(double.IsFinite(constant.SiValue) && double.IsFinite(constant.EngValue))) throw new FormatException("The constant needs a value.");
        if ($"{constant.Description}{constant.SiUnit}{constant.EngUnit}{constant.Text}".IndexOfAny(new[] { '\t', '\n', '\r', '[', ']' }) >= 0) throw new FormatException("A constant takes no tabs, lines or square brackets.");
    }

    /// <summary>Adds a constant to the file, or changes it there, and makes it known in this process.</summary>
    /// <exception cref="FormatException">It cannot be a constant.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public static void Add(ConstantInfo constant, string? path = null)
    {
        Check(constant);
        Change(constant.Name, constant.Text != null ? $"{constant.Name}\t{constant.Description}\t{constant.Text}"
            : $"{constant.Name}\t{constant.Description}\t{ModelFiles.Number(constant.SiValue)}\t{constant.SiUnit}\t{ModelFiles.Number(constant.EngValue)}\t{constant.EngUnit}", path);
    }

    /// <exception cref="IOException">The file cannot be read or written.</exception>
    public static void Remove(string name, string? path = null) => Change(name, null, path);

    /// <summary>Changes the line of one constant. Everything else in the file stays: remarks, and lines that LibreSolvE cannot read.</summary>
    private static void Change(string name, string? line, string? path)
    {
        path ??= DefaultPath;
        // A file that is there but cannot be read must not be replaced by a new one.
        var lines = File.Exists(path) ? Lines(path) : new List<string>();
        if (lines.Count == 0) lines.Add("//Name [tab] Description [tab] SIValue [tab] SIUnits [tab] EngValue [tab] EngUnits");
        bool Has(string l) => l.Split('\t')[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase);
        int at = lines.FindIndex(Has);
        lines.RemoveAll(Has);
        if (line != null) lines.Insert(at < 0 ? lines.Count : at, line);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string half = path + ".new";
        File.WriteAllText(half, string.Concat(lines.Select(l => l + "\r\n")));
        File.Move(half, path, overwrite: true);
        VariableStore.UserConstants = Known(lines);
    }

    /// <summary>The line that gives one model the constant, so that it also solves where the file is not.</summary>
    public static string Directive(ConstantInfo c)
    {
        static string With(double value, string unit) => ModelFiles.Number(value) + (unit.Length > 0 ? $" [{unit}]" : "");
        return $"$Constant {c.Name} = " + (c.Text != null ? $"'{c.Text}'" : With(c.SiValue, c.SiUnit) + (c.EngValue != c.SiValue || c.EngUnit != c.SiUnit ? " " + With(c.EngValue, c.EngUnit) : ""));
    }
}
