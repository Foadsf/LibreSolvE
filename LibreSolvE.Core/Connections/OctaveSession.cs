using System.Diagnostics;
using System.Text;

namespace LibreSolvE.Core.Connections;

/// <summary>
/// A running MATLAB language session that keeps its variables between commands. It is OctaLab
/// (https://github.com/Foadsf/octalab), or GNU Octave alone when OctaLab is not installed.
/// </summary>
/// <remarks>
/// Both take a program with --eval. That program, <see cref="Loop"/>, waits in its folder for commands and leaves their
/// output there. OctaLab ends an --eval after five minutes, so before that the loop saves the variables and is started again.
/// </remarks>
public sealed class OctaveSession : IDisposable
{
    private const int LoopSeconds = 240;
    private const string Loop = """
        % Carries out the commands that LibreSolvE writes into its folder.
        while true
          if (exist (lse_file ('command.m'), 'file') == 2)
            try
              lse_reply (evalc (lse_command ()), 'done');
            catch lse_error
              lse_reply (lse_error.message, 'failed');
              clear lse_error
            end_try_catch
            fflush (stdout);
          elseif (exist (lse_file ('stop'), 'file') == 2)
            break;
          elseif (exist (lse_file ('expired'), 'file') == 2 || time () > str2double (getenv ('LSE_OCTAVE_UNTIL')))
            save ('-binary', lse_file ('variables.mat'));
            lse_reply ('', 'again');
            break;
          else
            pause (0.02);
          endif
        endwhile
        """;
    private static readonly Dictionary<string, string> Files = new()
    {
        ["lse_file.m"] = "function name = lse_file (name)\n  name = [getenv('LSE_OCTAVE_FOLDER') '/' name];\nendfunction\n",
        ["lse_command.m"] = "function text = lse_command ()\n  text = fileread (lse_file ('command.m'));\n  delete (lse_file ('command.m'));\nendfunction\n",
        ["lse_reply.m"] = "function lse_reply (text, how)\n  f = fopen (lse_file ('reply.new'), 'w');\n  fputs (f, text);\n  fclose (f);\n  rename (lse_file ('reply.new'), lse_file (['reply.' how]));\nendfunction\n",
        ["lse_loop.m"] = Loop
    };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lse-octave-{Guid.NewGuid():N}");
    private readonly string _workingFolder;
    private readonly (string Program, string[] Arguments) _start;
    private readonly StringBuilder _said = new();
    private Process? _process;

    /// <summary>Such as "OctaLab" or "GNU Octave".</summary>
    public string Name { get; }
    public bool IsOpen => _process is { HasExited: false };

    private OctaveSession(string name, string program, string[] arguments, string workingFolder)
    {
        (Name, _start, _workingFolder) = (name, (program, arguments), workingFolder);
        AppDomain.CurrentDomain.ProcessExit += OnExit;
    }

    private void OnExit(object? sender, EventArgs e) => Dispose();

    // ------------------------------------------------------------------ finding it

    /// <summary>LSE_OCTALAB or LSE_OCTAVE can name the program, or for OctaLab the folder of its source.</summary>
    private static (string Name, string Program, string[] Arguments)? Find()
    {
        if (Environment.GetEnvironmentVariable("LSE_OCTALAB") is { Length: > 0 } given)
            return OctaLabAt(given) ?? throw new FileNotFoundException($"LSE_OCTALAB names '{given}', and OctaLab is not there.");
        if (Environment.GetEnvironmentVariable("LSE_OCTAVE") is { Length: > 0 } octave)
            return (OnPath(octave) is { } program ? ("GNU Octave", program, Array.Empty<string>()) : throw new FileNotFoundException($"LSE_OCTAVE names '{octave}', which is not there."));

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OnPath("octalab") is { } onPath) return ("OctaLab", onPath, Array.Empty<string>());
        foreach (string folder in new[] { Path.Combine(home, "Applications"), Path.Combine(home, ".local", "bin"), Path.Combine(home, "Downloads"), "/opt", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "/Applications" })
            if (Directory.Exists(folder))
                foreach (string file in Directory.EnumerateFiles(folder, "OctaLab-*", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true }).OrderDescending(StringComparer.OrdinalIgnoreCase))
                    if (OctaLabAt(file) is { } found) return found;
        foreach (string folder in new[] { Path.Combine(home, "octalab"), Path.Combine(home, "dev", "octalab") })
            if (OctaLabAt(folder) is { } found) return found;

        foreach (string name in new[] { "octave-cli", "octave" })
            if (OnPath(name) is { } program) return ("GNU Octave", program, Array.Empty<string>());
        foreach (string program in new[] { "/usr/local/bin/octave-cli", "/opt/homebrew/bin/octave-cli", "/snap/bin/octave" })
            if (File.Exists(program)) return ("GNU Octave", program, Array.Empty<string>());
        if (OperatingSystem.IsWindows())
            foreach (string root in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GNU Octave"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GNU Octave"), @"C:\Octave" })
                if (Directory.Exists(root))
                    foreach (string version in Directory.EnumerateDirectories(root, "Octave-*").OrderDescending(StringComparer.OrdinalIgnoreCase))
                        if (Path.Combine(version, "mingw64", "bin", "octave-cli.exe") is var program && File.Exists(program)) return ("GNU Octave", program, Array.Empty<string>());
        return null;
    }

    private static (string, string, string[])? OctaLabAt(string place)
    {
        string script = Path.Combine(place, "launch_octalab.py");
        if (File.Exists(script)) return OnPath(OperatingSystem.IsWindows() ? "python" : "python3") is { } python ? ("OctaLab", python, new[] { script }) : null;
        string? program = OnPath(place);
        if (program == null || program.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) return null;
        bool runs = OperatingSystem.IsWindows() ? program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) : (File.GetUnixFileMode(program) & UnixFileMode.UserExecute) != 0;
        return runs ? ("OctaLab", program, Array.Empty<string>()) : null;
    }

    internal static string? OnPath(string name)
    {
        if (name.Contains('/') || name.Contains('\\')) return File.Exists(name) ? Path.GetFullPath(name) : null;
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (string ending in OperatingSystem.IsWindows() ? new[] { ".exe", ".bat", ".cmd", "" } : new[] { "" })
                if (Path.Combine(folder, name + ending) is var file && File.Exists(file)) return file;
        return null;
    }

    public static OctaveSession Open(string workingFolder, CancellationToken cancel = default)
    {
        var (name, program, arguments) = Find() ?? throw new FileNotFoundException("MATLAB commands are carried out by OctaLab or GNU Octave, and neither is on this computer. OctaLab is at https://github.com/Foadsf/octalab; when it is in an unusual place, set LSE_OCTALAB to it.");
        var session = new OctaveSession(name, program, arguments, workingFolder);
        try
        {
            Directory.CreateDirectory(session._folder);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(session._folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var (file, text) in Files) File.WriteAllText(Path.Combine(session._folder, file), text.ReplaceLineEndings("\n"));
            session.Start();
            session.Execute("0;", cancel); // tells whether it runs at all
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    // ------------------------------------------------------------------ running

    private string In(string file) => Path.Combine(_folder, file);

    private void Start()
    {
        var start = new ProcessStartInfo(_start.Program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _workingFolder, CreateNoWindow = true };
        foreach (string word in _start.Arguments) start.ArgumentList.Add(word);
        string folder = _folder.Replace('\\', '/').Replace("'", "''");
        string program = $"addpath ('{folder}'); if (exist ('{folder}/variables.mat', 'file') == 2) load ('{folder}/variables.mat'); delete ('{folder}/variables.mat'); end, lse_loop";
        if (Name == "GNU Octave") foreach (string word in new[] { "--no-gui", "--quiet", "--no-history", "--no-init-file" }) start.ArgumentList.Add(word);
        start.ArgumentList.Add("--eval");
        start.ArgumentList.Add(program);
        start.Environment["LSE_OCTAVE_FOLDER"] = _folder.Replace('\\', '/');
        start.Environment["LSE_OCTAVE_UNTIL"] = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + LoopSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // An AppImage without FUSE unpacks itself instead of failing.
        if (_start.Program.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) && !File.Exists("/dev/fuse")) start.Environment["APPIMAGE_EXTRACT_AND_RUN"] = "1";
        _process = Process.Start(start) ?? throw new InvalidOperationException($"{Name} did not start.");
        void Keep(object _, DataReceivedEventArgs e) { if (e.Data != null) lock (_said) { if (_said.Length < 4000) _said.AppendLine(e.Data); } }
        _process.OutputDataReceived += Keep;
        _process.ErrorDataReceived += Keep;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _process.StandardInput.Close();
    }

    /// <summary>Carries out a command and returns what it displays. An error in the command is an <see cref="InvalidOperationException"/>.</summary>
    public string Execute(string command, CancellationToken cancel = default)
    {
        if (_process == null) throw new InvalidOperationException("MATLAB.Open comes first.");
        Send(command);
        while (true)
        {
            foreach (string how in new[] { "done", "failed", "again" })
            {
                string file = In("reply." + how);
                if (!File.Exists(file)) continue;
                string text = File.ReadAllText(file);
                File.Delete(file);
                if (how == "done") return text.ReplaceLineEndings("\n").Trim('\n');
                if (how == "failed") throw new InvalidOperationException($"{Name}: {text.Trim()}");
                // It saved its variables and stopped, perhaps before it saw the command.
                if (!_process.WaitForExit(20000)) _process.Kill(entireProcessTree: true);
                Start();
            }
            if (_process.HasExited && !File.Exists(In("reply.done")) && !File.Exists(In("reply.failed")) && !File.Exists(In("reply.again")))
            {
                _process.WaitForExit();
                string said;
                lock (_said) said = _said.ToString().Trim();
                throw new InvalidOperationException($"{Name} ended{(said.Length > 0 ? ": " + said : ".")}");
            }
            if (cancel.WaitHandle.WaitOne(10)) { Dispose(); cancel.ThrowIfCancellationRequested(); }
        }
    }

    /// <summary>Makes the loop save its variables and end now, as it does after some minutes. For tests.</summary>
    internal void Expire()
    {
        File.WriteAllText(In("expired"), "");
        while (!File.Exists(In("reply.again")) && _process is { HasExited: false }) Thread.Sleep(20);
        File.Delete(In("expired"));
    }

    private void Send(string command)
    {
        File.WriteAllText(In("command.new"), command + "\n");
        File.Move(In("command.new"), In("command.m"), overwrite: true);
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        if (_process is { } process)
        {
            _process = null;
            try
            {
                File.WriteAllText(In("stop"), "");
                if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
            catch (Exception failure) when (failure is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    }
}
