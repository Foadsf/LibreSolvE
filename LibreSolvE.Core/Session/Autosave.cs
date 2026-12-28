// LibreSolvE.Core/Session/Autosave.cs
using System.Globalization;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A copy of the model that is being edited, for when the app or the computer stops. As in EES it lies next to the model and has
/// a tilde before its name; that of a model without a file is in LibreSolvE's own folder. The number of the app that writes it is in
/// its name, so that two apps with the same model, or an app and what an earlier one left behind, do not replace each other's copy.
/// It is removed when the model is saved or closed.
/// </summary>
public static class Autosave
{
    /// <summary>Where this app writes. A copy is always an .ees file, which holds tables and plots too.</summary>
    public static string CopyOf(string? modelPath) => CopyOf(modelPath, Environment.ProcessId);

    internal static string CopyOf(string? modelPath, int app)
    {
        var (folder, start) = PlaceOf(modelPath);
        return Path.Combine(folder, $"{start}{app}.ees");
    }

    private static (string Folder, string Start) PlaceOf(string? modelPath)
        => string.IsNullOrEmpty(modelPath) ? (Preferences.DataFolder, Untitled) : (Path.GetDirectoryName(Path.GetFullPath(modelPath))!, $"~{Path.GetFileName(modelPath)}~");

    private const string Untitled = "~untitled-";

    /// <summary>True when written. A folder that cannot be written to is no reason to disturb the user.</summary>
    public static bool Write(EesDocument document, string? modelPath)
    {
        string copy = CopyOf(modelPath), half = copy + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            EesBinaryCodec.WriteFile(document, half);
            File.Move(half, copy, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or InvalidDataException)
        {
            Delete(half);
            return false;
        }
    }

    /// <summary>The newest copy that was left behind by an app that no longer runs, or null.</summary>
    public static string? LeftBy(string? modelPath)
    {
        var (folder, start) = PlaceOf(modelPath);
        return LeftIn(folder, start);
    }

    internal static string? LeftUntitled(string folder) => LeftIn(folder, Untitled);

    private static string? LeftIn(string folder, string start)
    {
        static bool Runs(FileInfo file, string number)
        {
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id == Environment.ProcessId) return true;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(id);
                // After a restart another program can have the number. The one that wrote the copy was there before it.
                return !process.HasExited && process.StartTime.ToUniversalTime() <= file.LastWriteTimeUtc.AddSeconds(2);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException) { return true; }
        }
        try
        {
            return !Directory.Exists(folder) ? null : new DirectoryInfo(folder).EnumerateFiles("~*.ees")
                .Where(f => f.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && !Runs(f, Path.GetFileNameWithoutExtension(f.Name)[start.Length..])).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Discard(string? modelPath) => Delete(CopyOf(modelPath));

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
