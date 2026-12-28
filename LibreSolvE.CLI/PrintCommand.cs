using LibreSolvE.Core.Printing;
using LibreSolvE.Core.Session;

namespace LibreSolvE.CLI;

/// <summary>lse print: puts windows of a model on paper or into a PDF file.</summary>
internal static class PrintCommand
{
    private const string Usage = "Usage: lse print model.ees [Equ For Sol Arr Par1 Look1 Diag Plot1 ...] [-o file.pdf | --printer name] [--landscape] [--copies n] [--no-solve] [--list]";

    public static int Run(string[] args)
    {
        string? file = null, output = null, printer = null;
        bool landscape = false, solve = true, list = false;
        int copies = 1;
        var parts = new List<string>();
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "-o" or "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--printer" when i + 1 < args.Length: printer = args[++i]; break;
                case "--copies" when i + 1 < args.Length && int.TryParse(args[i + 1], out copies) && copies is > 0 and < 100: i++; break;
                case "--landscape": landscape = true; break;
                case "--no-solve": solve = false; break;
                case "--list": list = true; break;
                case var a when a.StartsWith('-'): Console.Error.WriteLine($"Error: '{a}' is not understood. {Usage}"); return 2;
                case var a: if (file == null) file = a; else parts.Add(a); break;
            }
        if (file == null) { Console.Error.WriteLine(Usage); return 2; }
        try
        {
            using var session = new ModelSession(file) { MayChangeFiles = true, RunsMacros = false };
            if (solve && session.Solve() is { Succeeded: false } failed) Console.Error.WriteLine($"Not solved: {failed.FailureMessage}");
            if (list) { foreach (var (name, window) in PrintJob.PartsOf(session)) Console.WriteLine($"{name,-8} {window}"); return 0; }
            session.Printing = new PrinterSettings(output == null ? printer : Path.GetFullPath(output.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? output : output + ".pdf"), landscape, copies);
            Console.WriteLine(session.Print(parts));
            return 0;
        }
        catch (Exception failure) when (failure is IOException or KeyNotFoundException or ArgumentException or InvalidOperationException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: {failure.Message}");
            return 1;
        }
    }
}
