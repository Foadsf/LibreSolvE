using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;
using MathNet.Numerics.LinearAlgebra;

namespace LibreSolvE.Core.Solver;

/// <summary>Says in words why a group of equations has no solution, or has more than one.</summary>
public sealed partial class TarjanBlockSolver
{
    /// <summary>In larger groups the dependence of the equations on one another is not looked for.</summary>
    private const int LargestExplained = 50;

    private string Explain(IReadOnlyList<EquationNode> equations, IReadOnlyList<string> variables, Func<ExpressionNode, IReadOnlySet<string>> variablesOf)
    {
        string where = equations.Count == 1 ? Where(equations[0]) : $"{equations.Count} equations that are solved together (lines {Some(equations.Select(e => e.Line).Where(l => l > 0).Distinct().OrderBy(l => l))}) for {Some(variables.OrderBy(v => v, VariableNameOrder.Instance))}";
        foreach (var e in equations)
            foreach (var side in new[] { e.LeftHandSide, e.RightHandSide })
            {
                string? wrong = null;
                try { if (!double.IsFinite(Eval(side))) wrong = $"{Short(side.ToString())} has no finite value"; }
                catch (Exception ex) when (ex is not OperationCanceledException) { wrong = CallTrace.Describe(ex).TrimEnd('.'); }
                if (wrong != null) return $"No solution found for {where}. {(equations.Count == 1 ? "" : Where(e) + ": ")}{wrong}, with {Values(e, variablesOf)}. {Advice(variables)}";
            }

        var worst = equations.OrderByDescending(e => Relative(e)).First();
        string far = FormattableString.Invariant($"{(equations.Count == 1 ? "" : Where(worst) + ": ")}the left side is {Eval(worst.LeftHandSide):G5} and the right side {Eval(worst.RightHandSide):G5} at best");
        if (equations.Count > 1 && equations.Count <= LargestExplained && Free(equations, variables, variablesOf) != null)
            return $"No solution found for {where}. Some of these equations say the same about the variables, so they contradict each other or do not determine them. {char.ToUpperInvariant(far[0])}{far[1..]}.";
        return $"No solution found for {where}: {far}. {Advice(variables)}";
    }

    /// <summary>Of a solved group: the variables that can have other values too, when all equations of the group stay satisfied.</summary>
    private IReadOnlyList<string> Undetermined(IReadOnlyList<EquationNode> equations, IReadOnlyList<string> variables, Func<ExpressionNode, IReadOnlySet<string>> variablesOf)
    {
        if (equations.Count is < 2 or > LargestExplained || Free(equations, variables, variablesOf) is not { } way) return Array.Empty<string>();
        var at = variables.Select(_store.GetVariable).ToArray();
        try
        {
            // Only what is certain: the equations must hold at a good distance on both sides.
            foreach (double far in new[] { -0.1, -0.01, 0.01, 0.1 })
            {
                for (int j = 0; j < at.Length; j++) _store.SetSolvedVariable(variables[j], at[j] + far * way[j]);
                foreach (var e in equations) if (!(Relative(e) <= 1e-9)) return Array.Empty<string>();
            }
        }
        // A function may refuse values beside the solution, which says nothing against the solution itself.
        catch (Exception ex) when (ex is not OperationCanceledException) { return Array.Empty<string>(); }
        finally { for (int j = 0; j < at.Length; j++) _store.SetSolvedVariable(variables[j], at[j]); }
        double most = way.Max(Math.Abs);
        return variables.Where((_, j) => Math.Abs(way[j]) > 1e-6 * most).OrderBy(v => v, VariableNameOrder.Instance).ToList();
    }

    /// <summary>A change of the variables that no equation notices, to first order; null when there is none.</summary>
    private double[]? Free(IReadOnlyList<EquationNode> equations, IReadOnlyList<string> variables, Func<ExpressionNode, IReadOnlySet<string>> variablesOf)
    {
        int n = variables.Count;
        if (equations.Count != n) return null;
        var at = variables.Select(_store.GetVariable).ToArray();
        if (!at.All(double.IsFinite)) return null;
        var scale = at.Select(x => Math.Max(Math.Abs(x), 1e-3)).ToArray();
        var uses = equations.Select(e => variablesOf(e.LeftHandSide).Concat(variablesOf(e.RightHandSide)).ToHashSet(StringComparer.OrdinalIgnoreCase)).ToArray();
        var slopes = Matrix<double>.Build.Dense(n, n);
        try
        {
            for (int j = 0; j < n; j++)
            {
                double step = 1e-5 * scale[j];
                for (int i = 0; i < n; i++)
                {
                    if (!uses[i].Contains(variables[j])) continue;
                    _store.SetSolvedVariable(variables[j], at[j] + step);
                    double up = Difference(equations[i]);
                    _store.SetSolvedVariable(variables[j], at[j] - step);
                    double down = Difference(equations[i]);
                    if (!double.IsFinite(up - down)) return null;
                    slopes[i, j] = (up - down) / (2 * step) * scale[j];
                }
                _store.SetSolvedVariable(variables[j], at[j]);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        finally { for (int j = 0; j < n; j++) _store.SetSolvedVariable(variables[j], at[j]); }
        for (int i = 0; i < n; i++)
        {
            double largest = slopes.Row(i).AbsoluteMaximum();
            if (largest > 0) slopes.SetRow(i, slopes.Row(i) / largest);
        }
        var parts = slopes.Svd();
        if (parts.S[n - 1] > 1e-8 * parts.S[0]) return null;
        return parts.VT.Row(n - 1).Select((v, j) => v * scale[j]).ToArray();
    }

    private double Difference(EquationNode e) => Eval(e.LeftHandSide) - Eval(e.RightHandSide);

    private double Relative(EquationNode e)
    {
        double left = Eval(e.LeftHandSide), right = Eval(e.RightHandSide);
        return Math.Abs(left - right) / Math.Max(1e-3, Math.Max(Math.Abs(left), Math.Abs(right)));
    }

    private string Values(EquationNode e, Func<ExpressionNode, IReadOnlySet<string>> variablesOf)
        => Some(variablesOf(e.LeftHandSide).Concat(variablesOf(e.RightHandSide)).Distinct(StringComparer.OrdinalIgnoreCase).Select(v => FormattableString.Invariant($"{v} = {_store.GetVariable(v):G5}")));

    private static string Where(EquationNode e) => (e.Line > 0 ? $"line {e.Line}: " : "") + Short($"{CallTrace.Readable(e.LeftHandSide.ToString() ?? "")} = {CallTrace.Readable(e.RightHandSide.ToString() ?? "")}");
    private static string Short(string? text) => text is null ? "" : text.Length <= 90 ? text : text[..87] + "...";
    private static string Advice(IEnumerable<string> variables) => $"Other guess values or limits in Variable Info (F9) for {Some(variables)} may help.";
    private static string Some<T>(IEnumerable<T> items)
    {
        var all = items.Select(i => Convert.ToString(i, CultureInfo.InvariantCulture)).ToList();
        return string.Join(", ", all.Take(6)) + (all.Count > 6 ? $" and {all.Count - 6} more" : "");
    }
}
