using System.Text;
using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.Session;

namespace LibreSolvE.CLI;

/// <summary>lse diagram: shows, operates and draws the Diagram windows of a model.</summary>
internal static class DiagramCommand
{
    public static int Run(string[] args)
    {
        string? file = null, svg = null, save = null, window = null, frames = null;
        var steps = new List<Action<ModelSession>>();
        bool solve = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            bool more = i + 1 < args.Length;
            switch (a)
            {
                case "--set" when more:
                    string[] pair = args[++i].Split('=', 2);
                    if (pair.Length != 2) { Console.Error.WriteLine($"Error: --set expects Name=value, not '{pair[0]}'."); return 2; }
                    steps.Add(s => s.SetControl(pair[0], pair[1]));
                    break;
                case "--press" when more:
                    string caption = args[++i];
                    steps.Add(s =>
                    {
                        var buttons = Enumerable.Range((int)DiagramKind.CalculateButton, DiagramKind.LinkButton - DiagramKind.CalculateButton + 1).Select(k => (DiagramKind)k).ToArray();
                        if (s.Press(s.Diagram.Find(caption, buttons)) is { } request) Console.WriteLine($"'{caption}' opens {request}, which needs the window app.");
                    });
                    break;
                case "--load-inputs" when more: string from = args[++i]; steps.Add(s => s.LoadInputs(Path.GetFullPath(from))); break;
                case "--save-inputs" when more: string to = args[++i]; steps.Add(s => s.SaveInputs(Path.GetFullPath(to))); break;
                case "--solve": solve = true; break;
                case "--window" when more: window = args[++i]; break;
                case "--svg" when more: svg = args[++i]; break;
                case "--frames" when more: frames = args[++i]; break;
                case "--save" when more: save = args[++i]; break;
                default:
                    if (a.StartsWith('-') || file != null) { Console.Error.WriteLine($"Error: '{a}' is not an option of lse diagram."); return 2; }
                    file = a;
                    break;
            }
        }
        if (file == null) { Console.Error.WriteLine("Usage: lse diagram model.ees [--set Name=value] [--press Caption] [--solve] [--window Name] [--svg file.svg] [--frames folder] [--save-inputs file] [--load-inputs file] [--save new.ees]"); return 2; }

        try
        {
            var session = new ModelSession(file);
            foreach (var step in steps) step(session);
            if (solve && session.Solve() is { Succeeded: false } failed) { Console.Error.WriteLine($"Error: {failed.FailureMessage}"); return 1; }
            int number = session.DiagramWindow(window ?? "");
            if (svg != null) { File.WriteAllText(svg, session.DiagramSvg(number)); Console.WriteLine($"Wrote {svg}"); }
            if (frames != null)
            {
                Directory.CreateDirectory(frames);
                var all = session.DiagramFrames();
                for (int f = 0; f < all.Count; f++) File.WriteAllText(Path.Combine(frames, $"{f + 1:D4}.svg"), session.DiagramSvg(number, all[f]));
                Console.WriteLine($"Wrote {all.Count} pictures to {frames}");
            }
            if (save != null) session.Save(Path.GetFullPath(save));
            foreach (string message in session.Messages) Console.WriteLine(message);
            if (svg == null && frames == null && save == null) Console.Write(Describe(session));
            return 0;
        }
        catch (Exception failure) when (failure is IOException or KeyNotFoundException or ArgumentException or InvalidOperationException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: {failure.Message}");
            return 1;
        }
    }

    /// <summary>The controls and values of every Diagram window as text.</summary>
    private static string Describe(ModelSession session)
    {
        var text = new StringBuilder();
        foreach (var window in session.Diagram.Windows)
        {
            text.AppendLine(window.Name);
            foreach (string line in session.DescribeDiagram(window.Number)) text.Append("  ").AppendLine(line);
        }
        return text.ToString();
    }
}
