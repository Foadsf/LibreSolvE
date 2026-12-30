using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>
/// EES's Make Distributable Program: a folder with models and the program that runs them, for someone who has not installed anything.
/// The program offers the models in a menu of their own.
/// </summary>
public static partial class Distribution
{
    [GeneratedRegex(@"'([^'\r\n]+\.[A-Za-z0-9]{1,5})'")]
    private static partial Regex FileName();

    /// <param name="folder">A folder that is empty or does not exist.</param>
    /// <param name="models">Models from any folder; the files that they name go with them.</param>
    /// <param name="program">The running program; null for the models alone, which any LibreSolvE opens.</param>
    /// <returns>The file that starts it.</returns>
    /// <exception cref="IOException">The folder has something in it, or cannot be written.</exception>
    public static string Make(string folder, string title, IReadOnlyList<string> models, string? program)
    {
        if (models.Count == 0) throw new InvalidOperationException("Choose at least one model.");
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException($"The folder {folder} is not empty. Choose a new one.");
        string problems = Path.Combine(folder, "models");
        Directory.CreateDirectory(problems);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string, string)>();
        foreach (string model in models.Select(Path.GetFullPath).Distinct())
        {
            string source = Path.GetDirectoryName(model)!, own = Path.GetFileNameWithoutExtension(model);
            var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            AddNamed(EesBinaryCodec.ReadFile(model).EquationsText, source, parts);
            if (Directory.Exists(Path.Combine(source, "Userlib")))
                foreach (string path in Directory.EnumerateFiles(Path.Combine(source, "Userlib"), "*", SearchOption.AllDirectories)) parts[Path.GetRelativePath(source, path)] = path;
            // Another model may have a file of the same name with something else in it. This one gets a folder of its own then.
            string to = problems;
            bool Differs(string inside, string path) => File.Exists(Path.Combine(problems, inside)) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(problems, inside)));
            if (parts.Any(p => Differs(p.Key, p.Value)))
            {
                string alone = own;
                for (int n = 2; !folders.Add(alone) || Directory.Exists(Path.Combine(problems, alone)); n++) alone = $"{own} {n}";
                Directory.CreateDirectory(to = Path.Combine(problems, alone));
            }
            string name = Path.GetFileName(model);
            for (int n = 2; File.Exists(Path.Combine(to, name)) || parts.ContainsKey(name) || entries.Any(e => e.Item1.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase)); n++) name = $"{own} {n}{Path.GetExtension(model)}";
            File.Copy(model, Path.Combine(to, name));
            entries.Add((Path.GetFileNameWithoutExtension(name), Path.GetRelativePath(problems, Path.Combine(to, name)).Replace('/', '\\')));
            foreach (var (inside, path) in parts)
            {
                string copy = Path.Combine(to, inside);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                if (!File.Exists(copy)) File.Copy(path, copy);
            }
        }
        string index = Path.Combine(problems, "models.txb");
        File.WriteAllBytes(index, new UTF8Encoding(false).GetBytes(Textbook.Text(title, "", entries)));
        if (program == null) return index;

        string home = Path.GetDirectoryName(Path.GetFullPath(program))!, target = Path.Combine(folder, "program"), exe = Path.GetFileName(program);
        // A released program is one file; one that was built here has its parts beside it.
        if (File.Exists(Path.Combine(home, "LibreSolvE.Core.dll"))) CopyFolder(home, target);
        else
        {
            Directory.CreateDirectory(target);
            File.Copy(program, Path.Combine(target, exe));
        }
        string start = Path.Combine(folder, OperatingSystem.IsWindows() ? "Start.cmd" : "start.sh");
        File.WriteAllText(start, OperatingSystem.IsWindows() ? $"@start \"\" \"%~dp0program\\{exe}\" \"%~dp0models\\models.txb\"\r\n" : $"#!/bin/sh\ncd \"$(dirname \"$0\")\" && exec \"./program/{exe}\" models/models.txb\n", new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(start, File.GetUnixFileMode(start) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        return start;
    }

    /// <summary>Finds the files next to a model that its equations name, and those that included equations name in turn.</summary>
    private static void AddNamed(string equations, string from, Dictionary<string, string> parts)
    {
        foreach (string name in FileName().Matches(equations).Select(m => m.Groups[1].Value))
        {
            string path = ModelFiles.Resolve(name, from), inside = Path.GetRelativePath(from, path);
            // Only what is beside the model: a path to elsewhere on this computer means nothing on another one.
            if (!File.Exists(path) || inside.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(inside) || !parts.TryAdd(inside, path)) continue;
            if (Path.GetExtension(path).ToLowerInvariant() is ".ees" or ".lse" or ".txt") AddNamed(EesBinaryCodec.ReadFile(path).EquationsText, from, parts);
        }
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (string path in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(to, Path.GetRelativePath(from, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            if (!File.Exists(copy)) File.Copy(path, copy);
        }
    }
}
