// LibreSolvE.CLI/Starter.cs
using System.Diagnostics;
using System.Runtime.InteropServices;
using LibreSolvE.Core.Session;

namespace LibreSolvE.CLI;

/// <summary>Finds out how the program was started, and gives each app the surroundings that it needs.</summary>
internal static class Starter
{
    public static Start Find()
    {
        if (OperatingSystem.IsWindows())
        {
            bool opened = OpenedInWindows();
            return new(!opened && !Console.IsInputRedirected && !Console.IsOutputRedirected, opened, opened);
        }
        bool keys = !Console.IsInputRedirected, text = !Console.IsOutputRedirected;
        if (keys && text)
        {
            bool opened = OperatingSystem.IsMacOS() && OpenedInFinder();
            return new(!opened, opened, false);
        }
        // A file manager gives its programs no terminal. Scripts do the same, but they mostly read the text through a pipe.
        bool alone = !keys && !text && Console.IsErrorRedirected && !Has("SSH_CONNECTION") && !HasControllingTerminal() && !WritesToPipe()
            && (OperatingSystem.IsMacOS() || Has("DISPLAY") || Has("WAYLAND_DISPLAY"));
        // A menu entry, or "Open With", leaves the number of the program that it started. What that program starts has another number.
        return new(false, alone, alone && Environment.GetEnvironmentVariable("GIO_LAUNCHED_DESKTOP_FILE_PID") == Environment.ProcessId.ToString());
    }

    private static bool Has(string variable) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable));

    // ----- Linux and macOS -----

    private static bool HasControllingTerminal()
    {
        try { using var terminal = File.OpenHandle("/dev/tty"); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("libc")]
    private static extern long lseek(int file, long offset, int from);

    private static bool WritesToPipe()
    {
        // There is no /proc on macOS. A pipe has no position there, and what a launcher gives, /dev/null, has one.
        if (OperatingSystem.IsMacOS()) return lseek(1, 0, 1) < 0;
        try { return File.ResolveLinkTarget("/proc/self/fd/1", false)?.Name.StartsWith("pipe:", StringComparison.Ordinal) == true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("libc")]
    private static extern int getppid();

    /// <summary>
    /// Finder opens a program in a new Terminal window, in the home folder, as the first command of its shell. That command comes at once,
    /// sooner than anybody types.
    /// </summary>
    private static bool OpenedInFinder()
    {
        if (Environment.GetEnvironmentVariable("TERM_PROGRAM") is not ("Apple_Terminal" or "iTerm.app")) return false;
        if (Environment.CurrentDirectory.TrimEnd('/') != Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/')) return false;
        try
        {
            using Process shell = Process.GetProcessById(getppid()), own = Process.GetCurrentProcess();
            return own.StartTime - shell.StartTime < TimeSpan.FromSeconds(3);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    // ----- Windows -----

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList([Out] uint[] processes, uint size);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();

    private static uint OnConsole() => GetConsoleProcessList(new uint[4], 4);

    /// <summary>
    /// Explorer gives the program a console of its own, or none (app.manifest asks for that, and Windows 11 24H2 listens). In a terminal the
    /// shell is on the console too, or the terminal has left its mark in the environment.
    /// </summary>
    private static bool OpenedInWindows()
    {
        if (!Environment.UserInteractive || Has("WT_SESSION") || Has("TERM") || Has("MSYSTEM") || Has("SSH_CONNECTION")) return false;
        const int output = -11;
        // Without a console, .NET must not be asked about it: it remembers the answer after NeedConsole has made one.
        bool nowhere = GetStdHandle(output) is 0 or -1;
        return OnConsole() <= 1 && (nowhere || !Console.IsOutputRedirected);
    }

    // ----- What the apps need -----

    private const string Relaunched = "LSE_WINDOW_APP";

    /// <summary>
    /// Takes the window app away from the console that it was started in.
    /// </summary>
    /// <returns>Another process shows the window; this one is done.</returns>
    public static bool LeaveConsole(string[] args, Start start)
    {
        bool again = Has(Relaunched);
        Environment.SetEnvironmentVariable(Relaunched, null);
        if (OperatingSystem.IsWindows())
        {
            // The prompt comes back at once, as with every window program, and closing the console does not close the model.
            if (!again && OnConsole() > 1 && !Console.IsOutputRedirected && StartAgain(null, args)) return true;
            if (OnConsole() == 1) FreeConsole();
            return false;
        }
        // The Terminal window that Finder opened can be closed then.
        return OperatingSystem.IsMacOS() && !again && start is { FromFileManager: true } && !Console.IsOutputRedirected && StartAgain("/usr/bin/nohup", args);
    }

    private static bool StartAgain(string? through, string[] args)
    {
        // Started through dotnet, while developing: stay in this process.
        if (Environment.ProcessPath is not { } program || Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return false;
        var info = new ProcessStartInfo(through ?? program) { UseShellExecute = false, CreateNoWindow = true };
        if (through != null) { info.ArgumentList.Add(program); info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true; }
        info.ArgumentList.Add(StartChoice.Window);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment[Relaunched] = "1";
        try { return Process.Start(info) != null; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>A shortcut to the terminal app on Windows can start without a console.</summary>
    public static void NeedConsole()
    {
        if (OperatingSystem.IsWindows() && OnConsole() == 0) AllocConsole();
    }

    /// <summary>Why no window can be shown; null when nothing speaks against it.</summary>
    public static string? NoWindow() => OperatingSystem.IsLinux() && !Has("DISPLAY") && !Has("WAYLAND_DISPLAY")
        ? $"there is no desktop here to show a window on. {StartChoice.Terminal} opens the terminal app." : null;
}
