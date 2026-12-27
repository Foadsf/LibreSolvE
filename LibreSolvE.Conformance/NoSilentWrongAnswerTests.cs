using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Input that cannot be calculated as written has to end in an error, never in a plausible number.</summary>
public class NoSilentWrongAnswerTests
{
    private static LseExecutionResult Run(string source) => LseEngine.Run(source);

    [Theory]
    [InlineData("0.01")]
    [InlineData("1e-4")]
    [InlineData("4e-6")] // 250,000 steps: once cut off at 200,000 and reported as solved
    public void A_small_fixed_step_reaches_the_upper_limit(string step)
    {
        var r = Run($"dydt = -y\ny = 1 + Integral(dydt, t, 0, 1, {step})\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(Math.Exp(-1), r.Store!.GetVariable("y"), 1e-8);
    }

    [Fact]
    public void A_step_that_needs_too_many_steps_is_an_error()
    {
        var r = Run("dydt = -y\ny = 1 + Integral(dydt, t, 0, 1, 1e-8)\n");
        Assert.False(r.Succeeded);
        Assert.Contains("steps", r.FailureMessage);
    }

    [Theory]
    [InlineData("x^2 + y = 7x - y = -1")]
    [InlineData("a = 3 b = 4")]
    [InlineData("a = 2 (3)")]
    [InlineData("FUNCTION f(x)\n f := 2 x\nEND\ny = f(3)")]
    public void Equations_on_one_line_need_a_separator(string source)
    {
        var r = Run(source + "\n");
        Assert.False(r.Succeeded);
        Assert.Contains("missing before", r.FailureMessage);
        Assert.DoesNotContain("Antlr", r.FailureMessage);
        Assert.Contains(source.Split('\n').First(l => r.FailureMessage!.Contains(l.Trim())).Trim(), r.FailureMessage);
    }

    [Theory]
    [InlineData("a = 3; b = 4")]
    [InlineData("a = 3 {first} b = 4")]
    [InlineData("a = 3 \"first\" b = 4")]
    [InlineData("a = 3\nb = 4")]
    [InlineData("a = 1 +\n 2\nb = 4")]
    public void Separated_equations_are_accepted(string source)
    {
        var r = Run(source + "\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(3, r.Store!.GetVariable("a"));
        Assert.Equal(4, r.Store.GetVariable("b"));
    }

    [Fact]
    public void Arrays_window_shows_one_row_per_index_with_units()
    {
        var r = Run("P[1] = 5 [kPa]\nP[3] = 7 [kPa]\nT[1] = 20 [C]\n");
        var lines = TextGrid.Arrays(r.Store!).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Contains("P[i] [kPa]", lines[0]);
        Assert.Matches(@"^1\s+5\s+20$", lines[1]);
        Assert.Matches(@"^3\s+7$", lines[2]);
    }
}
