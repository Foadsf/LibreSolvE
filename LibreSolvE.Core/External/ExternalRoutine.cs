using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.External;

/// <summary>How EES calls a compiled routine: a function (.DLF), a procedure with linked lists (.DLP) or with arrays (.FDL).</summary>
public enum ExternalKind { Function = 1, ListProcedure = 2, ArrayProcedure = 3 }

/// <summary>A function or procedure that somebody compiled for EES into a Windows DLL.</summary>
public sealed class ExternalRoutine
{
    private const int Kept = 512;
    private readonly ConcurrentDictionary<string, (double[] Values, string? Warning)> _results = new();
    private readonly Lazy<ExternalKind> _kind;

    public string Name { get; }
    public string File { get; }
    public ExternalKind Kind => _kind.Value;

    internal ExternalRoutine(string name, string file, ExternalKind? kind)
    {
        (Name, File) = (name, file);
        // The names in a .DLL do not tell how a routine is called; the DLL does, when it is asked.
        _kind = new(() => kind ?? (DllHost.For(File).KindOf(File, name) ?? throw new InvalidOperationException($"'{Path.GetFileName(File)}' has no external routine '{name}'.")));
    }

    /// <summary>Calls the routine. The same inputs give the same outputs, so recent calls are remembered: every output of a CALL is an equation of its own.</summary>
    /// <exception cref="InvalidOperationException">The routine reported an error or failed.</exception>
    public double[] Call(string text, double[] inputs, int outputs, Action<string>? warn = null)
    {
        string key = $"{outputs}|{text}|{Convert.ToHexString(System.Runtime.InteropServices.MemoryMarshal.AsBytes(inputs.AsSpan()))}";
        if (!_results.TryGetValue(key, out var result))
        {
            var (mode, said, values) = Ask(text, 0, inputs, outputs);
            string message = said.Equals(text, StringComparison.Ordinal) ? "" : said;
            // A procedure with arrays need not clear the text; the others report errors with it.
            if (mode > 0 || mode == 0 && message.Length > 0 && Kind != ExternalKind.ArrayProcedure)
                throw new InvalidOperationException($"{Name}: {(message.Length > 0 ? message : $"error {mode}")}");
            result = (values, mode < 0 && message.Length > 0 ? $"{Name}: {message}" : null);
            if (_results.Count >= Kept) _results.Clear();
            _results[key] = result;
        }
        if (result.Warning != null) warn?.Invoke(result.Warning);
        return result.Values;
    }

    /// <summary>An example of the call, which most routines give.</summary>
    public string Example() => About(-1);

    /// <summary>The units of the inputs or outputs of a call like this one; null for those that the routine does not tell.</summary>
    public string?[] Units(string text, double[] inputs, int outputs, bool ofOutputs)
    {
        int count = ofOutputs ? outputs : inputs.Length;
        var units = new string?[count];
        string[] told = About(ofOutputs ? -3 : -2, text, inputs, outputs).Split(',', ';');
        // One that does not know the question answers with a message, or with nothing.
        if (told.Length > count && told.Skip(count).Any(u => u.Trim().Length > 0)) return units;
        for (int i = 0; i < Math.Min(count, told.Length); i++)
            if (told[i].Trim().Trim('[', ']') is { Length: > 0 } unit && DimensionalUnits.TryParse(unit, out _)) units[i] = unit;
        return units;
    }

    private string About(int mode, string text = "", double[]? inputs = null, int outputs = 1)
    {
        try { return Ask(text, mode, inputs ?? new double[1], outputs).Text; }
        catch (InvalidOperationException) { return ""; }
    }

    private (int Mode, string Text, double[] Values) Ask(string text, int mode, double[] inputs, int outputs)
        => DllHost.For(File).Call(File, Name, Kind, text, mode, inputs, Kind == ExternalKind.Function ? 1 : outputs);

    // ------------------------------------------------------------------ finding them

    public static bool IsLibrary(string file) => KindOf(file) is ".dlf" or ".dlp" or ".fdl" or ".dll";

    /// <summary>The extension; that of a file for the 64-bit EES has 64 behind it.</summary>
    private static string KindOf(string file)
    {
        string extension = Path.GetExtension(file).ToLowerInvariant();
        return extension.EndsWith("64", StringComparison.Ordinal) ? extension[..^2] : extension;
    }

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, IReadOnlyList<ExternalRoutine> Routines)> Known = new();

    /// <summary>The routines that a file says it has.</summary>
    public static IReadOnlyList<ExternalRoutine> ListedIn(string file)
    {
        var all = In(file);
        if (KindOf(file) != ".dll" || all.Count == 0) return all;
        var host = DllHost.For(file);
        return all.Where(r => host.KindOf(file, r.Name) != null).ToList();
    }

    /// <summary>The routines in a file, without running it. A file that is no DLL has none.</summary>
    public static IReadOnlyList<ExternalRoutine> In(string file)
    {
        var stamp = System.IO.File.GetLastWriteTimeUtc(file);
        if (Known.TryGetValue(file, out var known) && known.Stamp == stamp) return known.Routines;
        ExternalKind? kind = KindOf(file) switch { ".dlf" => ExternalKind.Function, ".dlp" => ExternalKind.ListProcedure, ".fdl" => ExternalKind.ArrayProcedure, _ => null };
        var exports = DllFile.Read(file)?.Exports.Select(DllFile.Plain).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> names = exports == null ? Array.Empty<string>()
            : kind != null ? new[] { Path.GetFileNameWithoutExtension(file) }
            : exports.Overlaps(DllFile.Lists) ? exports.Where(e => !DllFile.Lists.Contains(e.TrimEnd('_'), StringComparer.OrdinalIgnoreCase)) : Array.Empty<string>(); // another program's DLL
        var routines = names.Select(n => new ExternalRoutine(n, file, kind)).ToList();
        Known[file] = (stamp, routines);
        return routines;
    }
}

/// <summary>What the head of a Windows DLL says.</summary>
internal sealed record DllFile(bool Is64Bit, IReadOnlyList<string> Exports)
{
    /// <summary>The routines with which a DLL tells EES what is in it.</summary>
    public static readonly string[] Lists = { "DLFNames", "DLPNames", "FDLNames" };

    /// <summary>The name without the decoration that some compilers add: _name@32.</summary>
    public static string Plain(string export)
    {
        int at = export.IndexOf('@');
        return at > 0 && export[(at + 1)..].All(char.IsAsciiDigit) ? export[..at].TrimStart('_') : export;
    }

    public static DllFile? Read(string file)
    {
        try
        {
            byte[] all = System.IO.File.ReadAllBytes(file);
            int I(int at) => BinaryPrimitives.ReadInt32LittleEndian(all.AsSpan(at));
            int S(int at) => BinaryPrimitives.ReadUInt16LittleEndian(all.AsSpan(at));
            if (all.Length < 64 || S(0) != 0x5A4D) return null;
            int head = I(60);
            if (I(head) != 0x4550) return null;
            int machine = S(head + 4), sections = S(head + 6), optional = head + 24, table = optional + S(head + 20);
            if (machine is not (0x14C or 0x8664)) return null;
            bool wide = S(optional) == 0x20B;
            int At(int address)
            {
                for (int i = 0; i < sections; i++)
                {
                    int s = table + 40 * i, start = I(s + 12);
                    if (address >= start && address < start + Math.Max(I(s + 8), I(s + 16))) return address - start + I(s + 20);
                }
                throw new InvalidDataException();
            }
            var names = new List<string>();
            int exports = I(optional + (wide ? 112 : 96));
            if (exports != 0)
            {
                int e = At(exports), count = I(e + 24), list = count > 0 ? At(I(e + 32)) : 0;
                for (int i = 0; i < Math.Min(count, 100_000); i++)
                {
                    int start = At(I(list + 4 * i)), end = Array.IndexOf(all, (byte)0, start);
                    names.Add(Encoding.Latin1.GetString(all, start, end - start));
                }
            }
            return new DllFile(wide, names);
        }
        catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException) { return null; }
    }
}
