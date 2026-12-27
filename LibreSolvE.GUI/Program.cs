using Avalonia;
using LibreSolvE.Core;
using System;
using System.Linq;

namespace LibreSolvE.GUI;

sealed class Program
{
    public static string? InitialFilePath { get; private set; }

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

        InitialFilePath = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (InitialFilePath != null && !System.IO.File.Exists(InitialFilePath))
        {
            Console.Error.WriteLine($"Error: file not found: '{InitialFilePath}'.");
            return 2;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
