// LibreSolvE.Core/Analysis/ParametricTableSolver.cs
// "Solve Table" (F3 in EES) for the Parametric Tables stored in a native .EES file.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Analysis;

public static partial class ParametricTableSolver
{
    // These make a run depend on the runs before it, so the table must be solved from top to bottom.
    [GeneratedRegex(@"\b(TableValue|TableRun#|SumParametric|IntegralValue|AvgParametric|StdDevParametric|MinParametric|MaxParametric)", RegexOptions.IgnoreCase)]
    private static partial Regex ReferencesOtherRunsPattern();
    private static readonly Regex ReferencesOtherRuns = ReferencesOtherRunsPattern();

    [GeneratedRegex(@"\bIntegral\s*\([^,()]*(\([^()]*\)[^,()]*)*,[^,()]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex TableIntegralPattern();
    private static readonly Regex TableIntegral = TableIntegralPattern();

    /// <summary>
    /// Solves one run per table row with the typed cells as inputs. Computed cells are cleared first, so nothing
    /// EES stored in the table can reach the result; failed runs leave them empty and are listed with their reason.
    /// </summary>
    public static ParametricTableResult Solve(EesDocument doc, string path, EesParametricTable table, LseRunOptions? options = null)
    {
        var (source, opts) = LseEngine.PrepareDocument(doc, path, options);
        int runs = table.Rows.Count, cols = table.Columns.Count;

        var working = new LookupTable(table.Name, table.Columns) { IsParametric = true };
        for (int r = 0; r < runs; r++)
            working.Rows.Add(table.Rows[r].Select((v, c) => table.IsInput[r][c] ? v : double.NaN).ToArray());
        opts.LookupTables = opts.LookupTables?.ShallowCopy() ?? new LookupTableStore();
        opts.LookupTables.AddTable(working);

        // $IF can test a string cell, so each distinct set of strings needs its own preprocessing.
        var models = new Dictionary<string, PreparedLseModel>();
        PreparedLseModel ModelFor(Dictionary<string, string> strings)
        {
            string key = string.Join("\n", strings.Select(kv => kv.Key + "=" + kv.Value));
            if (models.TryGetValue(key, out var m)) return m;
            var ctx = new EesPreprocessContext { InParametricTable = true, BaseDirectory = opts.BaseDirectory, InitialUnitSystem = opts.InitialUnitSystem };
            foreach (var kv in strings) ctx.StringVariables[kv.Key] = kv.Value;
            opts.PreprocessContext = ctx;
            return models[key] = LseEngine.Prepare(source, opts);
        }

        var inputs = new Dictionary<string, double>[runs];
        var texts = new Dictionary<string, string>[runs];
        var prepared = new PreparedLseModel[runs];
        for (int r = 0; r < runs; r++)
        {
            inputs[r] = new(StringComparer.OrdinalIgnoreCase) { ["TableRun#"] = r + 1 };
            texts[r] = new(StringComparer.OrdinalIgnoreCase) { ["TableName$"] = table.Name };
            for (int c = 0; c < cols; c++)
            {
                if (!table.IsInput[r][c]) continue;
                if (table.Text[r][c] is { Length: > 0 } text) texts[r][table.Columns[c]] = text;
                else if (double.IsFinite(table.Rows[r][c])) inputs[r][table.Columns[c]] = table.Rows[r][c];
            }
            prepared[r] = ModelFor(texts[r]);
        }

        var cancel = opts.SolverSettings.Cancellation;
        var results = new LseExecutionResult?[runs];
        LseExecutionResult SolveRun(int r, LseExecutionResult? warm = null)
        {
            if (cancel.IsCancellationRequested) return results[r] ?? new LseExecutionResult { FailureMessage = "Cancelled." };
            var settings = prepared[r].BaseSettings.Clone();
            if (warm?.Store != null)
                foreach (var v in warm.Store.GetAllVariableNames())
                    settings.SetGuessValue(v, warm.Store.GetVariable(v));
            return LseEngine.RunPrepared(prepared[r], inputs[r], settings, texts[r], inTableRun: true, r > 0 ? results[r - 1]?.TableIntegrals : null);
        }
        void Keep(int r, LseExecutionResult res)
        {
            results[r] = res;
            if (!res.Succeeded || res.Store == null) return;
            for (int c = 0; c < cols; c++)
                if (!table.IsInput[r][c] && res.Store.HasVariable(table.Columns[c]))
                    working.Rows[r][c] = res.Store.GetVariable(table.Columns[c]);
        }

        Keep(0, SolveRun(0));
        bool sequential = ReferencesOtherRuns.IsMatch(source) || TableIntegral.IsMatch(source);
        if (sequential)
        {
            for (int r = 1; r < runs; r++)
            {
                var res = SolveRun(r);
                if (!res.Succeeded && results[r - 1]!.Succeeded) res = SolveRun(r, results[r - 1]);
                Keep(r, res);
            }
        }
        else
            Parallel.For(1, runs, r => Keep(r, SolveRun(r)));

        // A run that fails from the file's guesses gets a second try from its nearest solved neighbour.
        for (int r = 1; r < runs && !sequential; r++)
            if (!results[r]!.Succeeded && results[r - 1]!.Succeeded) Keep(r, SolveRun(r, results[r - 1]));
        for (int r = runs - 2; r >= 0 && !sequential; r--)
            if (!results[r]!.Succeeded && results[r + 1]!.Succeeded) Keep(r, SolveRun(r, results[r + 1]));

        var output = new ParametricTableResult { SweepVariable = string.Join(", ", table.InputColumns), Notes = results[0]?.Notes ?? Array.Empty<string>() };
        output.Columns.AddRange(table.Columns);
        for (int r = 0; r < runs; r++)
        {
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < cols; c++)
            {
                string name = table.Columns[c];
                if (double.IsFinite(working.Rows[r][c])) row[name] = working.Rows[r][c];
                if (texts[r].TryGetValue(name, out var text) || (results[r]!.Store?.HasStringVariable(name) == true && (text = results[r]!.Store!.GetStringVariable(name)) != null))
                    output.Text[(r, name)] = text;
            }
            output.Rows.Add(row);
            if (results[r]!.Succeeded) output.ConvergedRuns++;
            else output.Failures[r] = results[r]!.FailureMessage ?? "Did not solve.";
        }
        return output;
    }
}
