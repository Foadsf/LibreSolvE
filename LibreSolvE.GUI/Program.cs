using Avalonia;
using LibreSolvE.Core;
using System;
using System.Linq;

namespace LibreSolvE.GUI;

sealed class Program
{
    public static string? InitialFilePath { get; private set; }
    /// <summary>A macro named on the command line, played when the window is open.</summary>
    public static string? InitialMacroPath { get; private set; }
    /// <summary>A textbook index named on the command line: its menu is there and its first problem is open.</summary>
    public static string? InitialTextbookPath { get; private set; }

    /// <summary>What the user keeps for every model. Read once; the window writes it.</summary>
    public static LibreSolvE.Core.Session.Preferences Preferences { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--version") || args.Contains("-v"))
        {
            Console.WriteLine($"LibreSolvE GUI (lse-gui) v{LseEngine.Version}");
            return 0;
        }
        if (args.Contains("--smoke-check"))
        {
            var r = LseEngine.Run("$UnitSystem SI C kPa kJ mass\nT = 500 [C]\nh = Enthalpy(Water, T=T, P=8000)\n");
            if (!r.Succeeded) { Console.Error.WriteLine($"GUI SMOKE FAIL: {r.FailureMessage}"); return 1; }
            Console.WriteLine($"GUI SMOKE OK: h={r.Store!.GetVariable("h"):F2} kJ/kg");
            return 0;
        }

        var files = args.Where(a => !a.StartsWith('-')).ToList();
        if (files.FirstOrDefault(f => !System.IO.File.Exists(f)) is { } missing)
        {
            Console.Error.WriteLine($"Error: file not found: '{missing}'.");
            return 2;
        }
        InitialMacroPath = files.FirstOrDefault(f => f.EndsWith(".emf", StringComparison.OrdinalIgnoreCase));
        InitialTextbookPath = files.FirstOrDefault(f => f.EndsWith(".txb", StringComparison.OrdinalIgnoreCase));
        InitialFilePath = files.FirstOrDefault(f => f != InitialMacroPath && f != InitialTextbookPath);
        // The files that a macro opens are usually beside it.
        if (InitialMacroPath != null && InitialFilePath == null)
            System.IO.Directory.SetCurrentDirectory(System.IO.Path.GetDirectoryName(InitialMacroPath = System.IO.Path.GetFullPath(InitialMacroPath))!);
        Preferences = LibreSolvE.Core.Session.Preferences.Load();
        Preferences.Apply();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Without a graphics card, every blink of the cursor would otherwise take a new image of the whole window.
            .With(new X11PlatformOptions { UseRetainedFramebuffer = true })
            .WithInterFont()
            .LogToTrace();
}
