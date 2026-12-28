// LibreSolvE.Core/Analysis/ParametricTableSolver.cs
// "Solve Table" (F3 in EES) for the Parametric Tables stored in a native .EES file.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Analysis;

/// <summary>Which runs of a table to solve, counted from 1, and how.</summary>
public sealed record TableRunOptions(int FirstRow = 1, int LastRow = int.MaxValue, bool Backwards = false, bool StopAtError = false, bool UpdateGuesses = false);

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
    public static ParametricTableResult Solve(EesDocument doc, string path, EesParametricTable table, LseRunOptions? options = null, TableRunOptions? how = null)
    {
        how ??= new TableRunOptions();
        int first = Math.Max(1, how.FirstRow) - 1, end = Math.Min(how.LastRow, table.Rows.Count);
        bool Wanted(int r) => r >= first && r < end;
        var (source, opts) = LseEngine.PrepareDocument(doc, path, options);
        int runs = table.Rows.Count, cols = table.Columns.Count;

        var working = new LookupTable(table.Name, table.Columns) { IsParametric = true };
        for (int r = 0; r < runs; r++)
            working.Rows.Add(table.Rows[r].Select((v, c) => table.IsInput[r][c] || !Wanted(r) ? v : double.NaN).ToArray());
        opts.LookupTables = opts.LookupTables?.ShallowCopy() ?? new LookupTableStore();
        opts.LookupTables.AddTable(working);

        // $IF can test a string cell, so each distinct set of strings needs its own preprocessing.
        var models = new Dictionary<string, PreparedLseModel>();
        PreparedLseModel ModelFor(Dictionary<string, string> strings)
        {
            string key = string.Join("\n", strings.Select(kv => kv.Key + "=" + kv.Value));
            if (models.TryGetValue(key, out var m)) return m;
            var ctx = new EesPreprocessContext { InParametricTable = true, InDiagramWindow = opts.PreprocessContext?.InDiagramWindow ?? false, BaseDirectory = opts.BaseDirectory, InitialUnitSystem = opts.InitialUnitSystem };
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

        // A value in the table and another one in the equations: the run cannot satisfy both.
        string? Contradiction(int r)
        {
            foreach (var equation in prepared[r].ExecAst.Statements.OfType<EquationNode>())
                if (equation is { LeftHandSide: VariableNode { Name: var name }, RightHandSide: NumberNode { Value: var value } } && inputs[r].TryGetValue(name, out double cell) && Math.Abs(cell - value) > 1e-9 * Math.Abs(value))
                    return FormattableString.Invariant($"Line {equation.Line} sets {name} to {value:G6}, but the table gives it the value {cell:G6}. Remove that equation, or put it between {{ }}.");
            return null;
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

        bool sequential = how.StopAtError || how.UpdateGuesses || how.Backwards || ReferencesOtherRuns.IsMatch(source) || TableIntegral.IsMatch(source);
        if (first < end && sequential)
        {
            int step = how.Backwards ? -1 : 1;
            LseExecutionResult? last = null;
            for (int r = how.Backwards ? end - 1 : first; Wanted(r); r += step)
            {
                var res = SolveRun(r, how.UpdateGuesses ? last : null);
                if (!res.Succeeded && !how.UpdateGuesses && last != null) res = SolveRun(r, last);
                Keep(r, res);
                last = res.Succeeded ? res : last;
                if (!res.Succeeded && how.StopAtError) break;
            }
        }
        else if (first < end)
        {
            Keep(first, SolveRun(first));
            Parallel.For(first + 1, end, r => Keep(r, SolveRun(r)));
        }

        // A run that fails from the file's guesses gets a second try from its nearest solved neighbour.
        for (int r = first + 1; r < end && !sequential; r++)
            if (!results[r]!.Succeeded && results[r - 1]!.Succeeded) Keep(r, SolveRun(r, results[r - 1]));
        for (int r = end - 2; r >= first && !sequential; r--)
            if (!results[r]!.Succeeded && results[r + 1]!.Succeeded) Keep(r, SolveRun(r, results[r + 1]));

        var output = new ParametricTableResult { TableName = table.Name, SweepVariable = string.Join(", ", table.InputColumns), Notes = results.FirstOrDefault(r => r != null)?.Notes ?? Array.Empty<string>(), Runs = results };
        output.Columns.AddRange(table.Columns);
        for (int r = 0; r < runs; r++)
        {
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < cols; c++)
            {
                string name = table.Columns[c];
                if (double.IsFinite(working.Rows[r][c])) row[name] = working.Rows[r][c];
                if (texts[r].TryGetValue(name, out var text) || (results[r]?.Store?.HasStringVariable(name) == true && (text = results[r]!.Store!.GetStringVariable(name)) != null))
                    output.Text[(r, name)] = text;
            }
            output.Rows.Add(row);
            if (results[r] == null) continue;
            if (results[r]!.Succeeded) output.ConvergedRuns++;
            else output.Failures[r] = Contradiction(r) ?? results[r]!.FailureMessage ?? "Did not solve.";
        }
        return output;
    }
}
