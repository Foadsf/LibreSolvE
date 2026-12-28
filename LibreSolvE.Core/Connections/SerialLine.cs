using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LibreSolvE.Core.Connections;

/// <summary>An open serial port. COM1 is /dev/ttyS0 on Linux; other ports are named by their device, such as /dev/ttyUSB0.</summary>
public sealed class SerialLine : IDisposable
{
    private readonly FileStream _stream;
    private readonly byte[] _buffer;
    private int _next, _count;
    private readonly int _timeOut;

    public static string DeviceOf(string port)
    {
        port = port.Trim().TrimEnd(':');
        bool numbered = port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(port[3..], NumberStyles.None, CultureInfo.InvariantCulture, out _);
        if (OperatingSystem.IsWindows()) return numbered ? @"\\.\" + port.ToUpperInvariant() : port;
        if (numbered && OperatingSystem.IsLinux()) return $"/dev/ttyS{int.Parse(port[3..], CultureInfo.InvariantCulture) - 1}";
        if (numbered) throw new ArgumentException($"On this system a serial port is named by its device, such as /dev/cu.usbserial-1, not {port}.");
        return port.StartsWith('/') ? port : "/dev/" + port;
    }

    /// <summary>The serial ports of this computer that are there now.</summary>
    public static IReadOnlyList<string> Names()
    {
        if (OperatingSystem.IsWindows()) return NamesOnWindows();
        if (OperatingSystem.IsMacOS()) return Directory.GetFiles("/dev", "cu.*").Order(StringComparer.Ordinal).ToList();
        // Linux lists 32 built-in ports whether they exist or not; the ones without hardware have the type 0.
        static bool IsReal(string name) => !File.Exists($"/sys/class/tty/{name}/type") || File.ReadAllText($"/sys/class/tty/{name}/type").Trim() != "0";
        return Directory.Exists("/sys/class/tty")
            ? Directory.GetFileSystemEntries("/sys/class/tty").Select(f => Path.GetFileName(f)!).Where(n => Directory.Exists($"/sys/class/tty/{n}/device") && IsReal(n)).Order(StringComparer.Ordinal).Select(n => "/dev/" + n).ToList()
            : new List<string>();
    }

    [SupportedOSPlatform("windows")]
    private static List<string> NamesOnWindows()
    {
        using var map = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        var names = new List<string>();
        foreach (string entry in map?.GetValueNames() ?? Array.Empty<string>()) if (map!.GetValue(entry) is string name) names.Add(name);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    private static string Others() => Names() is { Count: > 0 } names ? $" There is {string.Join(", ", names)}." : " This computer has no serial port now.";

    /// <param name="parity">n, e, o, m or s.</param>
    /// <param name="stop">1, 1.5 or 2 stop bits.</param>
    /// <param name="timeOut">How long a read waits, in milliseconds.</param>
    public SerialLine(string port, int baud = 9600, char parity = 'n', double stop = 1, int bufferSize = 1024, int timeOut = 1000)
    {
        parity = char.ToLowerInvariant(parity);
        if (baud <= 0) throw new ArgumentException($"A serial port cannot have {baud} baud.");
        if (!"neoms".Contains(parity)) throw new ArgumentException($"'{parity}' is not a parity: use n, e, o, m or s.");
        if (stop is not (1 or 1.5 or 2)) throw new ArgumentException("A serial port has 1, 1.5 or 2 stop bits.");
        _buffer = new byte[bufferSize <= 0 ? 1024 : Math.Min(bufferSize, 8192)];
        _timeOut = Math.Max(1, timeOut);
        string device = DeviceOf(port);
        if (OperatingSystem.IsWindows()) _stream = OpenOnWindows(device, baud, parity, stop);
        else
        {
            if (!File.Exists(device)) throw new FileNotFoundException($"There is no serial port {device}.{Others()}");
            string settings = $"{baud} raw -echo -echoe -echok cs8 cread clocal -crtscts -ixon -ixoff min 0 time 1 {(stop > 1 ? "cstopb" : "-cstopb")} " + parity switch
            {
                'e' => "parenb -parodd", 'o' => "parenb parodd", 'n' => "-parenb",
                _ when OperatingSystem.IsLinux() => "parenb cmspar " + (parity == 'm' ? "parodd" : "-parodd"),
                _ => throw new ArgumentException("This system has no mark or space parity.")
            };
            // Before opening, so that opening does not wait for a modem; and after, because some systems forget the settings of a closed port.
            Stty(device, settings);
            _stream = new FileStream(device, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, bufferSize: 0);
            try { Stty(device, settings); } catch { _stream.Dispose(); throw; }
        }
    }

    private static void Stty(string device, string settings)
    {
        var start = new ProcessStartInfo("stty") { RedirectStandardError = true };
        start.ArgumentList.Add(OperatingSystem.IsMacOS() ? "-f" : "-F");
        start.ArgumentList.Add(device);
        foreach (string word in settings.Split(' ')) start.ArgumentList.Add(word);
        using var stty = Process.Start(start)!;
        string wrong = stty.StandardError.ReadToEnd().Trim();
        stty.WaitForExit();
        if (stty.ExitCode != 0) throw new IOException($"The serial port {device} cannot be set up: {wrong}");
    }

    // ------------------------------------------------------------------ reading and writing

    private int ReadByte(Stopwatch waited)
    {
        while (_next >= _count)
        {
            _next = 0;
            _count = _stream.Read(_buffer, 0, _buffer.Length); // gives nothing after a tenth of a second
            if (_count == 0 && waited.ElapsedMilliseconds >= _timeOut) return -1;
        }
        return _buffer[_next++];
    }

    /// <summary>One character, or an empty text when none came in time.</summary>
    public string ReadChar() => ReadByte(Stopwatch.StartNew()) is >= 0 and var b ? ((char)b).ToString() : "";

    /// <summary>What came until the end of the line or the time out.</summary>
    public string ReadLine()
    {
        var line = new StringBuilder();
        var waited = Stopwatch.StartNew();
        while (ReadByte(waited) is >= 0 and var b)
        {
            if (b == '\n') break;
            line.Append((char)b);
        }
        return line.ToString().TrimEnd('\r');
    }

    public double ReadNumber()
    {
        string line = ReadLine();
        if (double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return value;
        throw new InvalidDataException(line.Length == 0 ? $"No number came in {_timeOut} ms." : $"'{line}' is not a number.");
    }

    public void Write(string text)
    {
        _stream.Write(Encoding.Latin1.GetBytes(text));
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();

    // ------------------------------------------------------------------ Windows

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EventChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts { public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant; }

    [DllImport("kernel32", SetLastError = true)] private static extern bool GetCommState(SafeFileHandle port, ref Dcb state);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetCommState(SafeFileHandle port, ref Dcb state);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetCommTimeouts(SafeFileHandle port, ref Timeouts timeouts);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);

    [SupportedOSPlatform("windows")]
    private static FileStream OpenOnWindows(string device, int baud, char parity, double stop)
    {
        var handle = CreateFileW(device, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException($"The serial port {device} cannot be opened: {Marshal.GetLastPInvokeErrorMessage()}.{Others()}");
        var state = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
        // Binary, parity checked when there is one, DTR and RTS on, no flow control.
        bool set = GetCommState(handle, ref state);
        (state.BaudRate, state.ByteSize, state.Parity, state.StopBits) = ((uint)baud, 8, (byte)"noems".IndexOf(parity), (byte)(stop == 1 ? 0 : stop == 1.5 ? 1 : 2));
        state.Flags = 1u | (parity == 'n' ? 0u : 2u) | 1u << 4 | 1u << 12;
        // A read returns at once with what there is, or after a tenth of a second with nothing.
        var timeouts = new Timeouts { ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = 100 };
        if (!set || !SetCommState(handle, ref state) || !SetCommTimeouts(handle, ref timeouts))
        {
            string why = Marshal.GetLastPInvokeErrorMessage();
            handle.Dispose();
            throw new IOException($"The serial port {device} cannot be set up: {why}");
        }
        return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: false);
    }
}
