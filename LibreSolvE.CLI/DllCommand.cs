using LibreSolvE.Core.External;

namespace LibreSolvE.CLI;

/// <summary>lse dll: what a Windows DLL that was compiled for EES has in it.</summary>
internal static class DllCommand
{
    public static int Run(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine("Usage: lse dll <file.dll|.dlf|.dlp|.fdl>... (or with 64 behind it)"); return 2; }
        bool ok = true;
        foreach (string file in args)
            try
            {
                if (!File.Exists(file)) throw new FileNotFoundException($"file not found: '{file}'.");
                var routines = ExternalRoutine.ListedIn(Path.GetFullPath(file));
                Console.WriteLine($"{Path.GetFileName(file)}: {(routines.Count == 0 ? "no functions or procedures for EES" : routines.Count == 1 ? "1 routine" : $"{routines.Count} routines")}");
                foreach (var routine in routines)
                {
                    string example = routine.Example();
                    Console.WriteLine($"  {routine.Name,-16} {(routine.Kind == ExternalKind.Function ? "function " : "procedure")}  {(example.Length > 0 ? example : "(gives no example)")}");
                }
            }
            catch (Exception failure) when (failure is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Error: {failure.Message}");
                ok = false;
            }
        return ok ? 0 : 1;
    }
}
