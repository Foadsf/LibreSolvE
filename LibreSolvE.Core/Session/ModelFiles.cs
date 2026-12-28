using System.Globalization;
using System.Text;

namespace LibreSolvE.Core.Session;

/// <summary>The text on the clipboard. Without a desktop, a model and its macros still share one of their own.</summary>
public class TextClipboard
{
    public virtual string? Text { get; set; }
    /// <summary>A picture as SVG, which a macro copied.</summary>
    public virtual string? Picture { get; set; }
}

/// <summary>Reading and writing the text files that models and macros exchange data with.</summary>
public static class ModelFiles
{
    public static bool IsClipboard(string name) => name.Trim().Equals("clipboard", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a file named in a model is. Relative names start from the folder of the model. EES models name Windows paths;
    /// on other systems the backslashes are turned. A file on a drive or in a folder that is not there is taken to be next to the model.
    /// </summary>
    public static string Resolve(string name, string? folder)
    {
        name = name.Trim().Trim('\'');
        folder ??= Directory.GetCurrentDirectory();
        if (!OperatingSystem.IsWindows())
        {
            bool onDrive = name.Length > 1 && name[1] == ':' && char.IsAsciiLetter(name[0]);
            name = name.Replace('\\', '/');
            if (onDrive) name = name[(name.LastIndexOf('/') + 1)..].TrimStart(':');
        }
        string path = Path.GetFullPath(Path.Combine(folder, name));
        if (File.Exists(path) || OperatingSystem.IsWindows()) return path;
        // Names that differ only in case are the same file on Windows.
        string? parent = Path.GetDirectoryName(path);
        if (parent == null || !Directory.Exists(parent)) (parent, path) = (Path.GetFullPath(folder), Path.Combine(Path.GetFullPath(folder), Path.GetFileName(path)));
        if (!Directory.Exists(parent)) return path;
        return Directory.EnumerateFiles(parent).FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    private static readonly string[] DataExtensions = { ".csv", ".dat", ".tab", ".txt", ".log", ".var" };

    /// <summary>Writes text for a model. Only data files: a model must not be able to replace a program or a settings file.</summary>
    public static string Write(string name, string? folder, string text, bool append)
    {
        string path = Resolve(name, folder);
        if (!DataExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{Path.GetFileName(path)}' was not written: a model can write {string.Join(", ", DataExtensions)} files.");
        if (append) File.AppendAllText(path, text);
        else File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A lookup table in EES's own format, the one kind of file besides text that a model can write.</summary>
    public static string WriteLookup(string name, string? folder, byte[] content)
    {
        string path = Resolve(name, folder);
        File.WriteAllBytes(path, content);
        return path;
    }

    public static string Number(double value) => value.ToString("G15", CultureInfo.InvariantCulture);

    /// <summary>A number as EES exports it: E5, F2, or A for what the Solution window shows. Eight digits after the point otherwise.</summary>
    public static string Number(double value, string? format)
    {
        int digits = format is { Length: > 1 } && int.TryParse(format.AsSpan(1), out int d) ? Math.Clamp(d, 0, 15) : 8;
        return char.ToUpperInvariant(format is { Length: > 0 } ? format[0] : 'E') switch
        {
            'F' => value.ToString("F" + digits, CultureInfo.InvariantCulture),
            'A' or 'G' => value.ToString("G6", CultureInfo.InvariantCulture),
            _ => value.ToString(digits == 0 ? "0E+00" : "0." + new string('0', digits) + "E+00", CultureInfo.InvariantCulture)
        };
    }

    /// <summary>The numbers and texts of a file, however they are separated.</summary>
    public static List<DataCell> Values(string text, int skipLines = 0)
    {
        var values = new List<DataCell>();
        for (; skipLines > 0; skipLines--)
        {
            int end = text.IndexOf('\n');
            if (end < 0) return values;
            text = text[(end + 1)..];
        }
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c is ',' or ';') { i++; continue; }
            if (c is '\'' or '"')
            {
                int close = text.IndexOf(c, i + 1);
                if (close < 0) close = text.Length;
                values.Add(new DataCell(double.NaN, text[(i + 1)..close]));
                i = close + 1;
                continue;
            }
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or ';')) i++;
            values.Add(Cell(text[start..i]));
        }
        return values;
    }

    public static DataCell Cell(string word)
    {
        word = word.Trim();
        if (word.Length == 0) return DataCell.Empty;
        if (word.Length > 1 && word[0] is '\'' or '"' && word[^1] == word[0]) return new DataCell(double.NaN, word[1..^1]);
        return double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? new DataCell(v) : new DataCell(double.NaN, word);
    }

    /// <summary>Rows and columns as copied from a spreadsheet, or as written in a data file.</summary>
    public static List<DataCell[]> Grid(string text)
    {
        var rows = new List<DataCell[]>();
        foreach (string line in text.TrimEnd('\r', '\n').Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.Contains('\t')) rows.Add(line.Split('\t').Select(Cell).ToArray());
            else if (line.Contains(',')) rows.Add(line.Split(',').Select(Cell).ToArray());
            else rows.Add(Values(line).ToArray());
        }
        return rows;
    }
}
