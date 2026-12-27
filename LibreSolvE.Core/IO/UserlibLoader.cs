// LibreSolvE.Core/IO/UserlibLoader.cs
// Auto-loads user-supplied engineering libraries (.lse / .lib) and lookup tables (.lkt / .csv)
// from a Userlib/ directory next to the active model, next to the binary, or LSE_USERLIB_DIR.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.IO;

public static class UserlibLoader
{
    public sealed record UserlibLoadSummary(
        int LibraryFilesLoaded,
        int LookupTablesLoaded,
        List<FunctionDefNode> Functions,
        List<ProcedureDefNode> Procedures,
        List<string> LoadedPaths);

    /// <summary>
    /// Discover candidate Userlib directories without ever failing if absent.
    /// </summary>
    public static IReadOnlyList<string> GetSearchDirectories(string? modelBaseDir)
    {
        var dirs = new List<string>();
        string? envDir = Environment.GetEnvironmentVariable("LSE_USERLIB_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
            dirs.Add(Path.GetFullPath(envDir));

        if (!string.IsNullOrWhiteSpace(modelBaseDir))
        {
            string localUserlib = Path.Combine(modelBaseDir, "Userlib");
            if (Directory.Exists(localUserlib))
                dirs.Add(Path.GetFullPath(localUserlib));
        }

        string appUserlib = Path.Combine(AppContext.BaseDirectory, "Userlib");
        if (Directory.Exists(appUserlib))
            dirs.Add(Path.GetFullPath(appUserlib));

        return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Load any .lse/.lib function/procedure definitions and .lkt/.csv lookup tables from Userlib folders.
    /// </summary>
    public static UserlibLoadSummary LoadInto(
        string? modelBaseDir,
        LookupTableStore targetTables,
        Func<string, EesFileNode> parser)
    {
        var functions = new List<FunctionDefNode>();
        var procedures = new List<ProcedureDefNode>();
        var loadedPaths = new List<string>();
        int libFiles = 0;
        int lktFiles = 0;

        foreach (string dir in GetSearchDirectories(modelBaseDir))
        {
            foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".lkt" or ".csv")
                {
                    if (TryLoadLookupTableFile(path, targetTables))
                    {
                        lktFiles++;
                        loadedPaths.Add(path);
                    }
                }
                else if (ext is ".lse" or ".lib")
                {
                    try
                    {
                        string text = File.ReadAllText(path);
                        // Skip binary proprietary files safely (must be printable ASCII/UTF-8 text)
                        if (text.Take(256).Any(c => c == '\0')) continue;
                        string preprocessed = EesPreprocessor.Process(text, new EesPreprocessContext()).ExpandedSource;
                        var ast = parser(preprocessed);
                        int added = 0;
                        foreach (var fn in ast.Functions) { functions.Add(fn); added++; }
                        foreach (var pr in ast.Procedures) { procedures.Add(pr); added++; }
                        foreach (var stmt in ast.Statements)
                        {
                            if (stmt is FunctionDefNode fn) { functions.Add(fn); added++; }
                            else if (stmt is ProcedureDefNode pr) { procedures.Add(pr); added++; }
                        }
                        if (added > 0)
                        {
                            libFiles++;
                            loadedPaths.Add(path);
                        }
                    }
                    catch
                    {
                        // Ignore malformed or binary third-party files in Userlib gracefully
                    }
                }
            }
        }

        return new UserlibLoadSummary(libFiles, lktFiles, functions, procedures, loadedPaths);
    }

    public static bool TryLoadLookupTableFile(string path, LookupTableStore targetTables)
    {
        try
        {
            byte[] head = File.ReadAllBytes(path);
            // Skip binary .LKT files unless ASCII text (CSV / TSV / EES text lookup)
            if (head.Length == 0 || head.Take(Math.Min(128, head.Length)).Any(b => b == 0))
                return false;

            string[] lines = File.ReadAllLines(path)
                .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#"))
                .ToArray();
            if (lines.Length < 2) return false;

            char sep = lines[0].Contains('\t') ? '\t' : (lines[0].Contains(',') ? ',' : ';');
            string[] headers = lines[0].Split(sep).Select(h => h.Trim().Trim('"', '\'')).ToArray();
            if (headers.Length == 0) return false;

            string tableName = Path.GetFileNameWithoutExtension(path);
            var table = new LookupTable(tableName);
            foreach (string h in headers)
                table.Columns.Add(string.IsNullOrWhiteSpace(h) ? $"Col{table.Columns.Count + 1}" : h);

            for (int r = 1; r < lines.Length; r++)
            {
                var parts = lines[r].Split(sep);
                var row = new double[headers.Length];
                for (int c = 0; c < headers.Length; c++)
                {
                    if (c < parts.Length && double.TryParse(parts[c].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        row[c] = v;
                    else
                        row[c] = double.NaN;
                }
                table.Rows.Add(row);
            }

            if (table.Rows.Count > 0)
            {
                targetTables.AddTable(table);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
