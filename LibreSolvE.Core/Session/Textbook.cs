using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>An entry of a textbook menu: a problem, a menu with more entries, or a line between entries (its name is "-").</summary>
/// <param name="File">The model; null for a menu.</param>
/// <param name="Help">A file that explains the problem; null without one.</param>
public sealed record TextbookEntry(string Name, string? File, string? Help, IReadOnlyList<TextbookEntry> Entries)
{
    public bool IsLine => Name == "-";
}

/// <summary>EES's textbook index file (.TXB): a menu of models that belong together.</summary>
public sealed record Textbook(string Title, string About, IReadOnlyList<TextbookEntry> Entries)
{
    /// <exception cref="InvalidDataException">The file is no textbook index.</exception>
    public static Textbook Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string[] lines = EesBinaryCodec.DecodeTextFile(bytes).Split('\n').Select(l => l.Trim()).ToArray();
        // The title, a version, three lines about the book and a reserved one come before the menus.
        if (bytes.Contains((byte)0) || lines.Length < 7 || lines[0].Length == 0 || !Array.Exists(lines, l => l.Contains('|'))) throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a textbook index.");
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;

        var root = new List<TextbookEntry>();
        List<TextbookEntry> menu = root, sub = root;
        foreach (string line in lines.Skip(6))
        {
            if (line.Length == 0) continue;
            if (line.StartsWith(">>")) menu.Add(new(line[2..].Trim(), null, null, sub = new()));
            else if (line == ">-") root.Add(new("-", null, null, Array.Empty<TextbookEntry>()));
            else if (line[0] == '>') { root.Add(new(line[1..].Trim(), null, null, menu = new())); sub = menu; }
            else if (line.Split('|') is { Length: >= 2 } parts)
            {
                string? Named(int at) => parts.Length > at && parts[at].Trim() is { Length: > 0 } name && !Path.GetFileNameWithoutExtension(name).Equals("NO", StringComparison.OrdinalIgnoreCase) ? Find(name, folder) : null;
                sub.Add(new(parts[0].Trim(), Find(parts[1].Trim(), folder), Named(2), Array.Empty<TextbookEntry>()));
            }
        }
        return new(lines[0], string.Join("\n", lines.Skip(2).Take(3).Where(l => l.Length > 0)), root);
    }

    /// <summary>A name that starts with ..\ counts from the folder of the program; an index inside a Userlib folder also finds it from there.</summary>
    private static string Find(string name, string folder)
    {
        if (!name.StartsWith("..\\", StringComparison.Ordinal)) return ModelFiles.Resolve(name, folder);
        string path = ModelFiles.Resolve(name[3..], AppContext.BaseDirectory);
        if (File.Exists(path)) return path;
        for (var up = new DirectoryInfo(folder); up != null; up = up.Parent)
            if (up.Name.Equals("Userlib", StringComparison.OrdinalIgnoreCase) && up.Parent is { } program && ModelFiles.Resolve(name[3..], program.FullName) is var found && File.Exists(found)) return found;
        return ModelFiles.Resolve(name[(name.LastIndexOf('\\') + 1)..], folder);
    }

    /// <summary>The text of an index with one menu, for models in the folder of the index.</summary>
    public static string Text(string title, string about, IEnumerable<(string Name, string File)> problems) =>
        string.Concat(new[] { title, "1", about, "", "", "Reserved", ">Problems" }.Concat(problems.Select(p => $"{p.Name.Replace('|', '/')}|{p.File}|NO.HLP|NO.bmp")).Select(l => l + "\r\n"));

    /// <summary>The index that EES would load at the start: the first one in the library folders.</summary>
    public static Textbook? InLibraries(string? modelFolder)
    {
        foreach (string path in UserlibLoader.Files(modelFolder).Where(f => Path.GetExtension(f).Equals(".txb", StringComparison.OrdinalIgnoreCase)))
            try { return Read(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }
}
