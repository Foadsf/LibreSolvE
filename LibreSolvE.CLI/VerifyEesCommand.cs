// LibreSolvE.CLI/VerifyEesCommand.cs
// `lse verify-ees <file|dir>`: solve native .EES files and compare with the values EES saved in them.
using System.Globalization;
using System.Text.Json;
using LibreSolvE.Core.Analysis;

namespace LibreSolvE.CLI;

internal static class VerifyEesCommand
{
    public static int Run(string[] args)
    {
        string? target = null;
        double tol = EesStoredSolutionComparer.DefaultRelativeTolerance;
        bool json = false, verbose = false;
        int timeoutSeconds = 30;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--rel-tol" when i + 1 < args.Length: tol = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--timeout" when i + 1 < args.Length: timeoutSeconds = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--json": json = true; break;
                case "--verbose": verbose = true; break;
                default: target ??= args[i]; break;
            }
        }
        if (target == null || (!File.Exists(target) && !Directory.Exists(target)))
        {
            Console.Error.WriteLine("Usage: lse verify-ees <file.ees|directory> [--rel-tol 1e-3] [--timeout 30] [--verbose] [--json]");
            return 2;
        }

        var files = File.Exists(target)
            ? new List<string> { target }
            : Directory.EnumerateFiles(target, "*", SearchOption.TopDirectoryOnly)
                .Where(f => f.EndsWith(".ees", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

        var results = new EesComparisonResult[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
        {
            string name = Path.GetFileName(files[i]);
            try { results[i] = EesStoredSolutionComparer.CompareFile(files[i], tol, timeoutSeconds); }
            catch (Exception ex) { results[i] = new EesComparisonResult { File = name, Agreement = EesAgreement.NotSolved, FailureMessage = ex.Message }; }
        });

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions
            {
                WriteIndented = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
            }));
        }
        else
        {
            foreach (var r in results)
            {
                string detail = r.Agreement switch
                {
                    EesAgreement.NotSolved => r.FailureMessage ?? "",
                    EesAgreement.StaleReference when r.Disagreements.First(d => d.Arithmetic) is var d => $"EES's saved values are not a solution: line {d.Line}, {d.Equation} gives {d.Left:G6} = {d.Right:G6}",
                    EesAgreement.Mismatch => $"{r.Deviations.Count}/{r.Compared} differ, worst {r.Deviations[0].Name}: EES {r.Deviations[0].EesValue:G7}, LSE {r.Deviations[0].LseValue:G7}",
                    _ => $"{r.Compared} variables"
                };
                if (r.Missing.Count > 0) detail += $"; no LSE value for {string.Join(", ", r.Missing.Take(5))}{(r.Missing.Count > 5 ? ", ..." : "")}";
                Console.WriteLine($"{r.Agreement,-12} {r.File,-44} {(r.SolvedFrom == "Equations window" ? "" : $"[solved from the {r.SolvedFrom}] ")}{detail.ReplaceLineEndings(" ")}");
                foreach (var t in r.Tables)
                    Console.WriteLine($"               table '{t.Table}': {t.Runs - t.FailedRuns}/{t.Runs} runs solved, {t.Compared - t.Deviating}/{t.Compared} computed cells match EES"
                        + (t.Worst is { } w ? $"; worst run {t.WorstRun} {w.Name}: EES {w.EesValue:G7}, LSE {w.LseValue:G7}" : "")
                        + (t.FirstFailure is { } f ? $"; {f.ReplaceLineEndings(" ")}" : ""));
                if (!verbose) continue;
                foreach (var b in r.BoundInputs) Console.WriteLine($"               input {b.Name} = {b.Display} ({b.Source})");
                foreach (var d in r.Disagreements.Take(12)) Console.WriteLine($"               with EES's values, line {d.Line}: {d.Equation} gives {d.Left:G7} = {d.Right:G7}");
                foreach (var d in r.Deviations) Console.WriteLine($"               {d.Name,-24} EES {d.EesValue,-14:G8} LSE {d.LseValue,-14:G8} rel {d.RelativeError:E1}");
            }
            int N(EesAgreement a) => results.Count(r => r.Agreement == a);
            var tables = results.SelectMany(r => r.Tables).ToList();
            Console.WriteLine();
            Console.WriteLine($"{tables.Count} tables: {tables.Sum(t => t.Runs - t.FailedRuns)}/{tables.Sum(t => t.Runs)} runs solved, {tables.Sum(t => t.Compared - t.Deviating)}/{tables.Sum(t => t.Compared)} computed cells match EES.");
            Console.WriteLine($"{results.Length} files at relative tolerance {tol:G2}: {N(EesAgreement.Match)} match EES, {N(EesAgreement.Mismatch)} differ, " +
                              $"{N(EesAgreement.NoReference)} have no saved EES solution, {N(EesAgreement.StaleReference)} hold saved values that are not a solution, {N(EesAgreement.NotSolved)} not solved.");
        }
        Console.Out.Flush();
        return results.All(r => r.Agreement is EesAgreement.Match or EesAgreement.NoReference or EesAgreement.StaleReference) ? 0 : 1;
    }
}
