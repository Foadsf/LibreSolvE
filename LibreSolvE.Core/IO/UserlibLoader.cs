// LibreSolvE.Core/IO/UserlibLoader.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;

using LibreSolvE.Core.External;

namespace LibreSolvE.Core.IO;

/// <summary>
/// The user library: folders with .LIB files (native EES or plain text), .lse files and lookup tables (.LKT, .csv). They are the
/// folders in LSE_USERLIB_DIR (an EES installation's Userlib folder works as it is), Userlib next to the model and Userlib next to
/// the program. As in EES, a library function takes precedence over a built-in one of the same name, and a definition in the model
/// over both. Only what a model refers to is read and parsed.
/// </summary>
public static partial class UserlibLoader
{
    /// <summary>How to make EES's libraries available; the end of a sentence in error messages.</summary>
    public const string Hint = "point LSE_USERLIB_DIR at the folder with the .LIB or .DLL file, or put it in a Userlib folder next to the model.";

    [GeneratedRegex(@"^[ \t]*(FUNCTION|PROCEDURE|SUBPROGRAM|MODULE)\s*([A-Z][A-Z0-9_$]*)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex DefinitionRegexPattern();
    private static readonly Regex DefinitionRegex = DefinitionRegexPattern();
    [GeneratedRegex(@"([A-Z][A-Z0-9_$]*)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex CallRegexPattern();
    private static readonly Regex CallRegex = CallRegexPattern();
    [GeneratedRegex(@"\{[^{}]*\}|""[^""]*""")]
    private static partial Regex CommentRegexPattern();
    private static readonly Regex CommentRegex = CommentRegexPattern();

    private sealed record Library(string Path, string Source, HashSet<string> Public, HashSet<string> Calls)
    {
        /// <summary>Parsed on first use; a file that cannot be parsed keeps the reason.</summary>
        public Lazy<(EesFileNode? Ast, string? Error)> Parsed { get; init; } = null!;
    }

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, Library? Library)> Libraries = new();
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, LookupTable Table)> Tables = new();

    public static IReadOnlyList<string> GetSearchDirectories(string? modelFolder)
    {
        var folders = (Environment.GetEnvironmentVariable("LSE_USERLIB_DIR") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!string.IsNullOrWhiteSpace(modelFolder)) folders.Add(Path.Combine(modelFolder, "Userlib"));
        folders.Add(Path.Combine(AppContext.BaseDirectory, "Userlib"));
        return folders.Where(Directory.Exists).Select(Path.GetFullPath).Distinct().ToList();
    }

    /// <summary>Adds the library definitions that the model needs to its AST, and lets its tables fall back on the library's.</summary>
    /// <exception cref="InvalidDataException">A library file the model needs cannot be read.</exception>
    public static void LoadInto(EesFileNode model, string source, string? modelFolder, LookupTableStore tables, Func<string, EesFileNode> parser)
    {
        var folders = GetSearchDirectories(modelFolder);
        var inclusions = Included.Matches(source).Select(m => m.Groups[1].Value).ToLookup(ExternalRoutine.IsLibrary);
        var included = inclusions[true].SelectMany(ExternalRoutine.In).ToList();
        if (folders.Count == 0 && !inclusions.Any()) return;
        var files = inclusions[false].Select(f => Path.GetDirectoryName(f)!).Distinct().SelectMany(Directory.EnumerateFiles).Where(f => Path.GetExtension(f).ToLowerInvariant() is not (".lib" or ".lse"))
            .Concat(folders.SelectMany(f => Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories))).Distinct().ToList();

        Properties.UserFluids.Load(files);
        var lookups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".lkt" or ".csv")) lookups.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        if (lookups.Count > 0)
        {
            // EES also writes a salt with its percentages: 'Salt (45% NaNO3, 55% KNO3)' is the file Salt(45NaNO3_55KNO3).lkt.
            static string Plain(string name) => name.Replace(" ", "").Replace("%", "").Replace(',', '_');
            var plain = new Lazy<Dictionary<string, string>>(() => lookups.DistinctBy(f => Plain(f.Key), StringComparer.OrdinalIgnoreCase).ToDictionary(f => Plain(f.Key), f => f.Value, StringComparer.OrdinalIgnoreCase));
            tables.Fallback = name => lookups.TryGetValue(Path.GetFileNameWithoutExtension(name.Replace('\\', '/')), out string? path)
                || name.Contains('(') && plain.Value.TryGetValue(Plain(name), out path) ? ReadTable(path) : null;
        }

        var definedIn = new Dictionary<string, Library>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".lib" or ".lse"))
            if (ReadLibrary(f, parser) is { } library)
                foreach (string name in library.Public) definedIn.TryAdd(name, library);
        var dlls = files.Where(ExternalRoutine.IsLibrary).ToList();
        if (definedIn.Count == 0 && dlls.Count == 0 && included.Count == 0) return;

        var own = model.Functions.Select(f => f.Name).Concat(model.Procedures.Select(p => p.Name)).Concat(model.Subprograms.Select(p => p.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = new HashSet<Library>();
        var queue = new Queue<string>(CallsIn(source));
        var seen = new HashSet<string>(queue, StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out string? name))
        {
            if (own.Contains(name)) continue;
            // A DLL that the model includes comes before everything; one in the library folders only gives what LSE does not have itself.
            if (included.Find(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } wanted) { model.Externals[name] = wanted; continue; }
            if (!definedIn.TryGetValue(name, out var library))
            {
                if (dlls.Count > 0 && !Evaluation.ExpressionEvaluatorVisitor.IsBuiltIn(name)
                    && dlls.SelectMany(ExternalRoutine.In).FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found) model.Externals[name] = found;
                continue;
            }
            if (!loaded.Add(library)) continue;
            var (ast, error) = library.Parsed.Value;
            if (ast == null) throw new InvalidDataException($"'{name}' is defined in the library file '{library.Path}', which could not be read: {error}");
            model.Functions.AddRange(ast.Functions.Where(f => own.Add(f.Name)));
            model.Procedures.AddRange(ast.Procedures.Where(p => own.Add(p.Name)));
            model.Subprograms.AddRange(ast.Subprograms.Where(p => own.Add(p.Name)));
            foreach (string call in library.Calls) if (seen.Add(call)) queue.Enqueue(call);
        }
    }

    [GeneratedRegex(@"^\s*\$Include '(.+\.(?:(?:dlf|dlp|fdl|dll)(?:64)?|lib))'\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IncludedPattern();
    private static readonly Regex Included = IncludedPattern();

    private static HashSet<string> CallsIn(string source)
        => CallRegex.Matches(CommentRegex.Replace(source, " ")).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Library? ReadLibrary(string path, Func<string, EesFileNode> parser)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Libraries.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Library;
        Library? library = null;
        try { library = Index(path, EesLibraryFiles.ReadLibrary(path), parser); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { }     // not a library; a call to something it should define fails by name
        Libraries[path] = (stamp, library);
        return library;
    }

    private static Library Index(string path, string source, Func<string, EesFileNode> parser)
    {
        // $Private hides a definition from everything outside its file. Libraries use the same names for their private helpers,
        // so each gets a name of its own.
        var definitions = DefinitionRegex.Matches(CommentRegex.Replace(source, m => Regex.Replace(m.Value, @"[^\r\n]", " ")));
        var publicNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var privateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < definitions.Count; i++)
        {
            int end = i + 1 < definitions.Count ? definitions[i + 1].Index : source.Length;
            bool hidden = Regex.IsMatch(source[definitions[i].Index..end], @"^\s*\$Private\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            (hidden ? privateNames : publicNames).Add(definitions[i].Groups[2].Value);
        }
        string suffix = "_in_" + Regex.Replace(Path.GetFileNameWithoutExtension(path), @"\W", "_");
        foreach (string name in privateNames.Except(publicNames, StringComparer.OrdinalIgnoreCase))
            source = Regex.Replace(source, $@"(?<![\w$\\]){Regex.Escape(name)}(?![\w$\\])", m => m.Value.EndsWith('$') ? m.Value[..^1] + suffix + "$" : m.Value + suffix, RegexOptions.IgnoreCase);

        string text = source;
        return new Library(path, text, publicNames, CallsIn(text))
        {
            Parsed = new(() =>
            {
                try { return (parser(EesPreprocessor.Process(text, new EesPreprocessContext()).ExpandedSource), null); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return (null, ex.Message); }
            })
        };
    }

    private static LookupTable ReadTable(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Tables.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Table;
        var table = LookupTableStore.LoadFile(path);
        Tables[path] = (stamp, table);
        return table;
    }
}
