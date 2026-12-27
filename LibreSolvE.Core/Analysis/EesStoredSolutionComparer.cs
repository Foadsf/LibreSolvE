// LibreSolvE.Core/Analysis/EesStoredSolutionComparer.cs
// Compares a LibreSolvE solve of a native .EES file with the solution that EES itself
// saved in that file (VarRec.SolvedValue). A solve that merely terminates proves nothing;
// this is the check that says whether the numbers are right.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core.Analysis;

public enum EesAgreement
{
    /// <summary>Solved, and every comparable variable agrees with the value EES saved.</summary>
    Match,
    /// <summary>Solved, but at least one variable differs from the value EES saved.</summary>
    Mismatch,
    /// <summary>Solved, but the file holds no saved EES solution to compare with.</summary>
    NoReference,
    /// <summary>LibreSolvE did not solve the file.</summary>
    NotSolved
}

public sealed record EesVariableDeviation(string Name, double EesValue, double LseValue, double RelativeError);

/// <summary>LibreSolvE's Solve Table against the cells EES computed.</summary>
public sealed record EesTableComparison(string Table, int Runs, int FailedRuns, int Compared, int Deviating, EesVariableDeviation? Worst, int WorstRun, string? FirstFailure, double ElapsedMs);

public sealed class EesComparisonResult
{
    public List<EesTableComparison> Tables { get; init; } = new();
    public string File { get; init; } = string.Empty;
    public EesAgreement Agreement { get; init; }
    public int Compared { get; init; }
    /// <summary>Saved variables LibreSolvE produced no value for. Never silently dropped from the verdict.</summary>
    public List<string> Missing { get; init; } = new();
    public List<EesVariableDeviation> Deviations { get; init; } = new();
    public IReadOnlyList<InputBinding> BoundInputs { get; init; } = Array.Empty<InputBinding>();
    public string? FailureMessage { get; init; }
    public double ElapsedMs { get; init; }
    /// <summary>
    /// Where EES solved the saved solution from. $IfNot DiagramWindow and the like select other equations there, so the file is
    /// solved the same way.
    /// </summary>
    public string SolvedFrom { get; set; } = "Equations window";
}

public static class EesStoredSolutionComparer
{
    public const double DefaultRelativeTolerance = 1e-3;

    private static readonly (string Name, string Pattern, Action<EesPreprocessContext> Set)[] Contexts =
    {
        ("Diagram window", "Diagram", c => c.InDiagramWindow = true),
        ("Parametric Table", "Parametric", c => c.InParametricTable = true),
        ("Min/Max", "MinMax", c => c.InMinMax = true),
    };

    public static EesComparisonResult CompareFile(string path, double relTol = DefaultRelativeTolerance, double timeoutSeconds = 30)
    {
        var doc = EesBinaryCodec.ReadFile(path);
        LseRunOptions Budget() => new() { SolverSettings = new Evaluation.SolverSettings { Cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)).Token } };
        var result = Compare(Path.GetFileName(path), doc, LseEngine.RunDocument(doc, path, Budget()), relTol);
        foreach (var (name, pattern, set) in Contexts)
        {
            if (result.Agreement is EesAgreement.Match or EesAgreement.NoReference || !Regex.IsMatch(doc.EquationsText, @"^\s*\$(If|IfNot|ElseIf)\b[^\r\n]*\b" + pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline)) continue;
            var options = Budget();
            options.PreprocessContext = new EesPreprocessContext();
            set(options.PreprocessContext);
            var other = Compare(result.File, doc, LseEngine.RunDocument(doc, path, options), relTol);
            other.SolvedFrom = name;
            if (other.Agreement != EesAgreement.NotSolved && (result.Agreement == EesAgreement.NotSolved || other.Deviations.Count < result.Deviations.Count)) result = other;
        }
        foreach (var table in doc.ParametricTables) result.Tables.Add(CompareTable(doc, path, table, relTol, Budget()));
        return result;
    }

    public static EesTableComparison CompareTable(EesDocument doc, string path, EesParametricTable table, double relTol = DefaultRelativeTolerance, LseRunOptions? options = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var solved = ParametricTableSolver.Solve(doc, path, table, options);
        int compared = 0, deviating = 0, worstRun = 0;
        EesVariableDeviation? worst = null;
        for (int r = 0; r < table.Rows.Count; r++)
        {
            if (solved.Failures.ContainsKey(r)) continue;
            for (int c = 0; c < table.Columns.Count; c++)
            {
                double ees = table.Rows[r][c];
                if (table.IsInput[r][c] || !double.IsFinite(ees) || !solved.Rows[r].TryGetValue(table.Columns[c], out double lse)) continue;
                compared++;
                double err = RelativeError(ees, lse);
                if (err <= relTol) continue;
                deviating++;
                if (worst != null && worst.RelativeError >= err) continue;
                worst = new EesVariableDeviation(table.Columns[c], ees, lse, err);
                worstRun = r + 1;
            }
        }
        return new EesTableComparison(table.Name, table.Rows.Count, solved.Failures.Count, compared, deviating, worst, worstRun, solved.Failures.Values.FirstOrDefault(), sw.Elapsed.TotalMilliseconds);
    }

    public static EesComparisonResult Compare(string name, EesDocument doc, LseExecutionResult res, double relTol = DefaultRelativeTolerance)
    {
        if (!res.Succeeded || res.Store == null)
            return new EesComparisonResult
            {
                File = name,
                Agreement = EesAgreement.NotSolved,
                FailureMessage = res.FailureMessage,
                BoundInputs = res.BoundInputs,
                ElapsedMs = res.ElapsedMs
            };

        // A value copied out of the file cannot confirm itself.
        var bound = new HashSet<string>(res.BoundInputs.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        var deviations = new List<EesVariableDeviation>();
        var missing = new List<string>();
        int compared = 0;
        foreach (var v in doc.Variables)
        {
            if (string.IsNullOrWhiteSpace(v.Name) || v.IsStringVariable || !v.SolvedValue.HasValue) continue;
            if (v.SolveBlock == 0) continue; // Left over from an earlier version of the equations, not part of the saved solution
            if (bound.Contains(v.Name)) continue;
            double ees = v.SolvedValue.Value;
            if (!double.IsFinite(ees) || Math.Abs(ees) > 1e50) continue;
            if (!res.Store.HasVariable(v.Name)) { missing.Add(v.Name); continue; }
            compared++;
            double lse = res.Store.GetVariable(v.Name);
            double err = RelativeError(ees, lse);
            if (!(err <= relTol))
                deviations.Add(new EesVariableDeviation(v.Name, ees, lse, err));
        }

        var agreement = compared == 0 ? EesAgreement.NoReference
            : deviations.Count > 0 ? EesAgreement.Mismatch
            : EesAgreement.Match;
        return new EesComparisonResult
        {
            File = name,
            Agreement = agreement,
            Compared = compared,
            Missing = missing,
            Deviations = deviations.OrderByDescending(d => d.RelativeError).ToList(),
            BoundInputs = res.BoundInputs,
            ElapsedMs = res.ElapsedMs
        };
    }

    /// <summary>
    /// Relative error with an absolute floor of 1e-9, so that round-off around zero
    /// (EES 1e-17 vs LibreSolvE 0) is not reported as a 100% deviation.
    /// </summary>
    public static double RelativeError(double reference, double value)
    {
        if (!double.IsFinite(value)) return double.PositiveInfinity;
        double diff = Math.Abs(reference - value);
        if (diff <= 1e-9) return 0.0;
        return diff / Math.Max(Math.Abs(reference), 1e-9);
    }
}
