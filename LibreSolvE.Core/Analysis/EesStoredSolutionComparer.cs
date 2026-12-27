// LibreSolvE.Core/Analysis/EesStoredSolutionComparer.cs
// Compares a LibreSolvE solve of a native .EES file with the solution that EES itself
// saved in that file (VarRec.SolvedValue). A solve that merely terminates proves nothing;
// this is the check that says whether the numbers are right.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

public sealed class EesComparisonResult
{
    public string File { get; init; } = string.Empty;
    public EesAgreement Agreement { get; init; }
    public int Compared { get; init; }
    /// <summary>Saved variables LibreSolvE produced no value for. Never silently dropped from the verdict.</summary>
    public List<string> Missing { get; init; } = new();
    public List<EesVariableDeviation> Deviations { get; init; } = new();
    public IReadOnlyList<InputBinding> BoundInputs { get; init; } = Array.Empty<InputBinding>();
    public string? FailureMessage { get; init; }
    public double ElapsedMs { get; init; }
}

public static class EesStoredSolutionComparer
{
    public const double DefaultRelativeTolerance = 1e-3;

    public static EesComparisonResult CompareFile(string path, double relTol = DefaultRelativeTolerance)
    {
        var doc = EesBinaryCodec.ReadFile(path);
        var res = LseEngine.RunFile(path);
        return Compare(Path.GetFileName(path), doc, res, relTol);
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
