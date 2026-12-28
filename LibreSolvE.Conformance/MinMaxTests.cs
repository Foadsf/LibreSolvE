using System.Diagnostics;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Min/Max on models that have no solution until the varied variables are fixed, against known answers.</summary>
public sealed class MinMaxTests
{
    private static OptimizationResult Minimize(string model, string objective, OptimizationAlgorithm algorithm, params (string, double, double)[] vary)
    {
        var best = LseEngine.RunOptimization(model, new OptimizationSpec(objective, vary, false, algorithm));
        Assert.True(best.Converged, best.FailureMessage);
        return best;
    }

    // y'' + y/4 = 8 with y(0) = y(10) = 0, by shooting; y'(0) = 16 (cos 5 - 1) / sin 5.
    [Theory]
    [InlineData(OptimizationAlgorithm.Auto)]
    [InlineData(OptimizationAlgorithm.GoldenSection)]
    [InlineData(OptimizationAlgorithm.Direct)]
    [InlineData(OptimizationAlgorithm.VariableMetricBfgs)]
    [InlineData(OptimizationAlgorithm.Genetic)]
    public void A_boundary_value_problem_is_solved_by_shooting(OptimizationAlgorithm algorithm)
    {
        const string model = "a + y/4 = 8\nv = v_0 + Integral(a, x, 0, 10)\ny = Integral(v, x, 0, 10)\nmiss = abs(y)\n";
        var best = Minimize(model, "miss", algorithm, ("v_0", -100, 100));
        Assert.Equal(16 * (Math.Cos(5) - 1) / Math.Sin(5), best.OptimalDecisionVariables["v_0"], 1e-4);
        Assert.True(best.Solution!.Succeeded);
        Assert.Equal(best.OptimalDecisionVariables["v_0"], best.Solution.Store!.GetVariable("v_0"));
    }

    // Rotating disk (von Karman). White, Viscous Fluid Flow: F'(0) = 0.5102, G'(0) = -0.6159. The middle of the box cannot be solved.
    [Theory]
    [InlineData(OptimizationAlgorithm.Auto)]
    [InlineData(OptimizationAlgorithm.Direct)]
    [InlineData(OptimizationAlgorithm.VariableMetricBfgs)]
    [InlineData(OptimizationAlgorithm.Genetic)]
    public void The_search_gets_past_a_start_that_cannot_be_solved(OptimizationAlgorithm algorithm)
    {
        const string model = """
            F2 = F^2 - G^2 + F1*H
            G2 = 2*F*G + H*G1
            H1 = -2*F
            F1 = F1_0 + Integral(F2, x, 0, 10)
            F = Integral(F1, x, 0, 10)
            G1 = G1_0 + Integral(G2, x, 0, 10)
            G = 1 + Integral(G1, x, 0, 10)
            H = Integral(H1, x, 0, 10)
            miss = abs(F) + abs(G)
            """;
        var best = Minimize(model, "miss", algorithm, ("F1_0", 0, 1), ("G1_0", -1, 0));
        Assert.InRange(best.OptimalObjective, 0, 1e-5);
        // With infinity cut off at 10, F and G also vanish there from (0.5043, -0.5927); a global search may find either.
        if (algorithm != OptimizationAlgorithm.Auto) return;
        Assert.Equal(0.5102, best.OptimalDecisionVariables["F1_0"], 1e-4);
        Assert.Equal(-0.6159, best.OptimalDecisionVariables["G1_0"], 1e-4);
    }

    [Theory]
    [InlineData(OptimizationAlgorithm.Auto)]
    [InlineData(OptimizationAlgorithm.VariableMetricBfgs)]
    [InlineData(OptimizationAlgorithm.Direct)]
    public void Variables_of_very_different_size_are_found_alike(OptimizationAlgorithm algorithm)
    {
        var best = Minimize("y = ((p - 3e6)/1e6)^2 + ((d - 0.002)/0.001)^2 + 5\n", "y", algorithm, ("p", 1e5, 1e7), ("d", 1e-4, 0.01));
        Assert.Equal(5, best.OptimalObjective, 1e-6);
        Assert.Equal(3e6, best.OptimalDecisionVariables["p"], 3e6 * 1e-3);
        Assert.Equal(0.002, best.OptimalDecisionVariables["d"], 0.002 * 1e-3);
    }

    [Fact]
    public void The_search_starts_at_the_guess_value()
    {
        // Two valleys, at -2 (y = 1) and 2 (y = 0.9): the guess decides which one the local search finds.
        const string model = "y = (x^2 - 4)^2 + 0.95 - 0.025*x\nz = y + w\nw = 0*w0\n";
        double From(double guess) => Minimize($"{{$GUESS x = {guess}}}\n" + model, "z", OptimizationAlgorithm.NelderMead, ("x", -3, 3), ("w0", 0, 1)).OptimalDecisionVariables["x"];
        Assert.Equal(-2, From(-2.2), 0.01);
        Assert.Equal(2, From(2.2), 0.01);
    }

    [Fact]
    public void Limits_the_wrong_way_round_are_an_error()
        => Assert.Contains("below", Assert.Throws<InvalidOperationException>(() => Minimize("y = x^2\n", "y", OptimizationAlgorithm.Auto, ("x", 5, 1))).Message);
}
