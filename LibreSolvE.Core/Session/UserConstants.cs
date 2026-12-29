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
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string text;
            // EES writes the letters of Windows, other editors UTF-8.
            try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
            return text.Split('\n').Select(l => ReadLine(l.TrimEnd('\r'))).OfType<ConstantInfo>().GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<ConstantInfo>(); }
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
        Write(Read(path).Where(c => !c.Name.Equals(constant.Name, StringComparison.OrdinalIgnoreCase)).Append(constant), path);
    }

    public static void Remove(string name, string? path = null) => Write(Read(path).Where(c => !c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), path);

    private static void Write(IEnumerable<ConstantInfo> constants, string? path)
    {
        path ??= DefaultPath;
        var all = constants.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var text = new StringBuilder("//Name [tab] Description [tab] SIValue [tab] SIUnits [tab] EngValue [tab] EngUnits\r\n");
        foreach (var c in all)
            text.Append(c.Text != null ? $"{c.Name}\t{c.Description}\t{c.Text}\r\n" : $"{c.Name}\t{c.Description}\t{ModelFiles.Number(c.SiValue)}\t{c.SiUnit}\t{ModelFiles.Number(c.EngValue)}\t{c.EngUnit}\r\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string half = path + ".new";
        File.WriteAllText(half, text.ToString());
        File.Move(half, path, overwrite: true);
        VariableStore.UserConstants = all;
    }

    /// <summary>The line that gives one model the constant, so that it also solves where the file is not.</summary>
    public static string Directive(ConstantInfo c)
    {
        static string With(double value, string unit) => ModelFiles.Number(value) + (unit.Length > 0 ? $" [{unit}]" : "");
        return $"$Constant {c.Name} = " + (c.Text != null ? $"'{c.Text}'" : With(c.SiValue, c.SiUnit) + (c.EngValue != c.SiValue || c.EngUnit != c.SiUnit ? " " + With(c.EngValue, c.EngUnit) : ""));
    }
}
