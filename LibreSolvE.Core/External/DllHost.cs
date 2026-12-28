using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LibreSolvE.Core.Connections;

namespace LibreSolvE.Core.External;

/// <summary>
/// The small Windows program that loads EES's DLLs (helper/lse-dll-host.c). LibreSolvE is a 64-bit program and EES's DLLs are 32-bit, so
/// it cannot load them itself, not even on Windows. Elsewhere the program runs in Wine, in a Wine folder of its own.
/// </summary>
internal sealed class DllHost
{
    private static readonly DllHost For32 = new(32), For64 = new(64);
    private readonly int _bits;
    private readonly object _one = new();
    private readonly Dictionary<string, (int Number, DateTime Stamp, Dictionary<string, ExternalKind> Kinds)> _loaded = new(StringComparer.Ordinal);
    private Process? _process;
    private BinaryReader _from = null!;
    private BinaryWriter _to = null!;

    private DllHost(int bits)
    {
        _bits = bits;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    public static DllHost For(string file) => (DllFile.Read(file) ?? throw new InvalidOperationException($"'{file}' is not a Windows DLL.")).Is64Bit ? For64 : For32;

    // ------------------------------------------------------------------ requests

    public ExternalKind? KindOf(string file, string name)
    {
        lock (_one) return Load(file).Kinds.TryGetValue(name, out var kind) ? kind : null;
    }

    public (int Mode, string Text, double[] Values) Call(string file, string name, ExternalKind kind, string text, int mode, double[] inputs, int outputs)
    {
        byte[] said = Encoding.Latin1.GetBytes(text);
        if (said.Length > 255) throw new InvalidOperationException($"{name}: the text for an external routine can have 255 characters.");
        lock (_one)
        {
            int number = Load(file).Number;
            return Ask(name, () =>
            {
                _to.Write(2); _to.Write(number); _to.Write((int)kind);
                Write(Encoding.Latin1.GetBytes(name)); Write(said);
                _to.Write(mode);
                _to.Write(inputs.Length);
                foreach (double v in inputs) _to.Write(v);
                _to.Write(outputs);
            }, () =>
            {
                int answered = _from.ReadInt32();
                string back = Read().TrimEnd();
                var values = new double[outputs];
                for (int i = 0; i < outputs; i++) values[i] = _from.ReadDouble();
                return (answered, back, values);
            });
        }
    }

    private (int Number, DateTime Stamp, Dictionary<string, ExternalKind> Kinds) Load(string file)
    {
        var stamp = File.GetLastWriteTimeUtc(file);
        if (_process is { HasExited: true }) Stop();
        if (_loaded.TryGetValue(file, out var known))
        {
            if (known.Stamp == stamp) return known;
            Stop(); // it was compiled again, and Windows keeps the one it has
        }
        if (_process == null) Start();
        return _loaded[file] = Ask(Path.GetFileName(file), () =>
        {
            string path = OperatingSystem.IsWindows() ? file : "Z:" + file.Replace('/', '\\');
            _to.Write(1); _to.Write(path.Length); _to.Write(Encoding.Unicode.GetBytes(path));
        }, () =>
        {
            var kinds = new Dictionary<string, ExternalKind>(StringComparer.OrdinalIgnoreCase);
            for (int kind = 1; kind <= 3; kind++)
                foreach (string name in Read().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) kinds.TryAdd(name, (ExternalKind)kind);
            return (_loaded.Count, stamp, kinds);
        });
    }

    private T Ask<T>(string what, Action request, Func<T> answer)
    {
        try
        {
            request();
            _to.Flush();
            if (_from.ReadInt32() == 0) return answer();
        }
        catch (Exception ended) when (ended is IOException or ObjectDisposedException)
        {
            Stop();
            throw new InvalidOperationException($"{what} ended the program that runs external routines.");
        }
        throw new InvalidOperationException($"{what}: {Read()}");
    }

    private void Write(byte[] text) { _to.Write(text.Length); _to.Write(text); }
    private string Read() => Encoding.Latin1.GetString(_from.ReadBytes(_from.ReadInt32()));

    // ------------------------------------------------------------------ the program

    private static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "LibreSolvE");

    private void Start()
    {
        string program = Unpacked();
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows()) start = new ProcessStartInfo(program);
        else
        {
            string wine = OctaveSession.OnPath(Environment.GetEnvironmentVariable("LSE_WINE") is { Length: > 0 } given ? given : "wine")
                ?? throw new InvalidOperationException("The external routines of EES are Windows DLLs. Install Wine to use them, or set LSE_WINE to it.");
            start = new ProcessStartInfo(wine);
            start.ArgumentList.Add(program);
            string folder = Environment.GetEnvironmentVariable("LSE_WINEPREFIX") is { Length: > 0 } own ? own : Path.Combine(DataFolder, "wine");
            Directory.CreateDirectory(folder);
            start.Environment["WINEPREFIX"] = folder;
            start.Environment["WINEDEBUG"] = "-all";
            start.Environment["WINEDLLOVERRIDES"] = "mscoree,mshtml=;winemenubuilder.exe="; // no questions about .NET and HTML, no menu entries
            start.Environment.Remove("WINEARCH");
        }
        (start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError, start.CreateNoWindow, start.UseShellExecute) = (true, true, true, true, false);
        _process = Process.Start(start) ?? throw new InvalidOperationException("The program that runs external routines did not start.");
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        _from = new BinaryReader(new BufferedStream(_process.StandardOutput.BaseStream));
        _to = new BinaryWriter(new BufferedStream(_process.StandardInput.BaseStream));
    }

    private void Stop()
    {
        _loaded.Clear();
        if (_process is not { } process) return;
        _process = null;
        try
        {
            process.StandardInput.BaseStream.Close(); // it ends when nothing more comes
            if (!process.WaitForExit(2000)) process.Kill(entireProcessTree: true);
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }

    /// <summary>The program that LibreSolvE carries inside, as a file. Its name has its check sum, so versions do not mix.</summary>
    private string Unpacked()
    {
        using var inside = typeof(DllHost).Assembly.GetManifestResourceStream($"lse-dll-host-{_bits}.exe")!;
        var bytes = new byte[inside.Length];
        inside.ReadExactly(bytes);
        string folder = Path.Combine(DataFolder, "bin"), file = Path.Combine(folder, $"lse-dll-host-{_bits}-{Convert.ToHexString(SHA256.HashData(bytes))[..12]}.exe");
        if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) return file;
        Directory.CreateDirectory(folder);
        string unfinished = file + "." + Environment.ProcessId;
        File.WriteAllBytes(unfinished, bytes);
        File.Move(unfinished, file, overwrite: true);
        return file;
    }
}
