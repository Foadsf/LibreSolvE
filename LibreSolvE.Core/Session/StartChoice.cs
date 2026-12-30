namespace LibreSolvE.Core.Session;

/// <summary>The three faces of the one program.</summary>
public enum Face { CommandLine, TerminalApp, WindowApp }

/// <summary>How the program was started.</summary>
/// <param name="InTerminal">Keys and text both go through a terminal.</param>
/// <param name="FromFileManager">Double-clicked, or opened with Enter, in a file manager.</param>
/// <param name="WithFiles">The files named were given by the file manager: dropped on the program, or opened with it.</param>
public readonly record struct Start(bool InTerminal, bool FromFileManager, bool WithFiles);

/// <summary>Which face <c>lse</c> shows. A double click opens the window app, a terminal the terminal app, and files are solved.</summary>
public static class StartChoice
{
    public const string Window = "--gui", Terminal = "--tui";

    /// <returns>The face, and the arguments without the one that chose it.</returns>
    /// <exception cref="ArgumentException">Both apps are asked for, or an app gets an option that it does not have.</exception>
    public static (Face Face, string[] Args) Choose(string[] args, Start start, Func<string, bool> fileExists)
    {
        bool window = args.Contains(Window), terminal = args.Contains(Terminal);
        if (window && terminal) throw new ArgumentException($"{Window} and {Terminal} cannot be used together.");
        if (window || terminal)
        {
            string[] rest = args.Where(a => a is not (Window or Terminal)).ToArray();
            if (rest.Any(a => a is "--help" or "-h" or "--version" or "-v")) return (Face.CommandLine, rest);
            if (rest.FirstOrDefault(a => a.StartsWith('-') && a != "--smoke-check") is { } unknown)
                throw new ArgumentException($"'{unknown}' cannot be used with {(window ? Window : Terminal)}.");
            return (window ? Face.WindowApp : Face.TerminalApp, rest);
        }
        if (args.Length == 0) return (start.FromFileManager ? Face.WindowApp : start.InTerminal ? Face.TerminalApp : Face.CommandLine, args);
        return (start.WithFiles && args.All(fileExists) ? Face.WindowApp : Face.CommandLine, args);
    }
}
