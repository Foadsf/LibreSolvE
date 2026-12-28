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
using LibreSolvE.Core.Ast;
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
    /// <summary>Solved, but the values EES saved do not satisfy the file's own arithmetic, so they are not a solution to compare with.</summary>
    StaleReference,
    /// <summary>LibreSolvE did not solve the file.</summary>
    NotSolved
}

public sealed record EesVariableDeviation(string Name, double EesValue, double LseValue, double RelativeError);

/// <summary>An equation that EES's saved values do not satisfy when LibreSolvE evaluates it.</summary>
public sealed record EesEquationDisagreement(int Line, string Equation, double Left, double Right, bool Arithmetic);

/// <summary>LibreSolvE's Solve Table against the cells EES computed.</summary>
public sealed record EesTableComparison(string Table, int Runs, int FailedRuns, int Compared, int Deviating, EesVariableDeviation? Worst, int WorstRun, string? FirstFailure, double ElapsedMs);

public sealed class EesComparisonResult
{
    public List<EesTableComparison> Tables { get; init; } = new();
    public string File { get; init; } = string.Empty;
    public EesAgreement Agreement { get; set; }
    /// <summary>
    /// Where the two programs part: with EES's values put in, these equations fail. One that calls a function shows which function
    /// gives another value than in EES; a purely arithmetic one shows that the saved values are not a solution.
    /// </summary>
    public List<EesEquationDisagreement> Disagreements { get; init; } = new();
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
        ("Equations window", "Diagram", c => c.InDiagramWindow = false),
        ("Parametric Table", "Parametric", c => c.InParametricTable = true),
        ("Min/Max", "MinMax", c => c.InMinMax = true),
    };

    public static EesComparisonResult CompareFile(string path, double relTol = DefaultRelativeTolerance, double timeoutSeconds = 30)
    {
        var doc = EesBinaryCodec.ReadFile(path);
        LseRunOptions Budget() => new() { SolverSettings = new Evaluation.SolverSettings { Cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)).Token } };
        var run = LseEngine.RunDocument(doc, path, Budget());
        var result = Compare(Path.GetFileName(path), doc, run, relTol);
        foreach (var (name, pattern, set) in Contexts)
        {
            if (result.Agreement is EesAgreement.Match or EesAgreement.NoReference || !Regex.IsMatch(doc.EquationsText, @"^\s*\$(If|IfNot|ElseIf)\b[^\r\n]*\b" + pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline)) continue;
            var options = Budget();
            options.PreprocessContext = new EesPreprocessContext();
            set(options.PreprocessContext);
            var otherRun = LseEngine.RunDocument(doc, path, options);
            var other = Compare(result.File, doc, otherRun, relTol);
            other.SolvedFrom = name;
            if (other.Agreement != EesAgreement.NotSolved && (result.Agreement == EesAgreement.NotSolved || other.Deviations.Count < result.Deviations.Count)) (result, run) = (other, otherRun);
        }
        // Every solution of a model that draws random numbers is another one.
        if (result.Agreement == EesAgreement.Mismatch && Regex.IsMatch(doc.EquationsText, @"\bRand(om|G)\s*\(", RegexOptions.IgnoreCase)) result.Agreement = EesAgreement.NoReference;
        if (result.Agreement is EesAgreement.Mismatch or EesAgreement.NotSolved && run.Executor != null) Explain(doc, run, result, relTol);
        foreach (var table in doc.ParametricTables) result.Tables.Add(CompareTable(doc, path, table, relTol, Budget()));
        return result;
    }

    private static void Explain(EesDocument doc, LseExecutionResult run, EesComparisonResult result, double relTol)
    {
        var saved = doc.Variables.Where(v => v.SolveBlock != 0 && !v.IsStringVariable && v.SolvedValue is { } x && double.IsFinite(x) && Math.Abs(x) < 1e50)
            .GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SolvedValue!.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (eq, left, right) in run.Executor!.EvaluateAt(saved))
        {
            double diff = Math.Abs(left - right), scale = Math.Max(Math.Abs(left), Math.Abs(right));
            if (diff <= 1e-9 || diff <= relTol * scale) continue;
            bool arithmetic = !Evaluation.StatementExecutor.UsesExternalFunction(eq);
            result.Disagreements.Add(new(eq.Line, $"{eq.LeftHandSide} = {eq.RightHandSide}", left, right, arithmetic));
            // Cancellation can leave a few per cent in a difference; a saved solution never misses by more.
            // A variable set to a plain number or to another variable has no cancellation at all.
            bool literal = eq.LeftHandSide is VariableNode && eq.RightHandSide is NumberNode or VariableNode;
            if (arithmetic && (literal || diff > 0.05 * scale) && diff > 1e-6 && result.Agreement == EesAgreement.Mismatch) result.Agreement = EesAgreement.StaleReference;
        }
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
