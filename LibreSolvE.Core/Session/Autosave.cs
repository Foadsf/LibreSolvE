// LibreSolvE.Core/Session/Autosave.cs
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Session;

/// <summary>
/// A copy of the model that is being edited, for when the app or the computer stops. As in EES it lies next to the model and has
/// a tilde before its name; that of a model without a file is in LibreSolvE's own folder. It is removed when the model is saved or closed.
/// </summary>
public static class Autosave
{
    /// <summary>A copy is always an .ees file, which holds tables and plots too.</summary>
    public static string CopyOf(string? modelPath)
        => string.IsNullOrEmpty(modelPath) ? Path.Combine(Preferences.DataFolder, $"{Untitled}{Environment.ProcessId}.ees")
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modelPath))!, "~" + Path.GetFileName(modelPath) + (modelPath.EndsWith(".ees", StringComparison.OrdinalIgnoreCase) ? "" : ".ees"));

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

    /// <summary>The copy that was left behind and is newer than the model, or null.</summary>
    public static string? LeftBy(string? modelPath)
    {
        if (string.IsNullOrEmpty(modelPath)) return LeftUntitled(Preferences.DataFolder);
        string copy = CopyOf(modelPath);
        if (!File.Exists(copy)) return null;
        return !File.Exists(modelPath) || File.GetLastWriteTimeUtc(copy) > File.GetLastWriteTimeUtc(modelPath) ? copy : null;
    }

    /// <summary>The newest untitled copy whose app no longer runs; that of a running one is still in use.</summary>
    internal static string? LeftUntitled(string folder)
    {
        static bool Runs(string file)
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file)[Untitled.Length..], out int id)) return true;
            if (id == Environment.ProcessId) return true;
            try { using var process = System.Diagnostics.Process.GetProcessById(id); return !process.HasExited; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ex is System.ComponentModel.Win32Exception; }
        }
        try { return !Directory.Exists(folder) ? null : new DirectoryInfo(folder).EnumerateFiles(Untitled + "*.ees").Where(f => !Runs(f.Name)).MaxBy(f => f.LastWriteTimeUtc)?.FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Discard(string? modelPath) => Delete(CopyOf(modelPath));

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
