namespace LibreSolvE.Core.Session;

/// <summary>The models opened or saved last, newest first, shared by the graphical and the terminal app.</summary>
public static class RecentFiles
{
    private const int Most = 10;
    private static string ListFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LibreSolvE", "recent.txt");

    /// <summary>Those that still exist.</summary>
    public static IReadOnlyList<string> All()
    {
        try { return File.ReadAllLines(ListFile).Where(File.Exists).Take(Most).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>A list that cannot be written is no reason to disturb the user.</summary>
    public static void Add(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            var files = All().Where(f => f != path).Prepend(path).Take(Most).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(ListFile)!);
            File.WriteAllLines(ListFile, files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
}
