using System;
using System.Linq;
using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>What is said about equations without a solution, or with many.</summary>
public class FailureMessageTests
{
    private static LseExecutionResult Run(string text) => LseEngine.Run(text);

    [Fact]
    public void EquationsThatContradictEachOtherAreNamed()
    {
        var r = Run("a = 1\nx + y = 3\nx + y = 4 + a\n");
        Assert.False(r.Succeeded);
        Assert.Contains("lines 2, 3", r.FailureMessage);
        Assert.Contains("contradict", r.FailureMessage);
    }

    [Fact]
    public void AnEquationWithoutASolutionTellsBothSides()
    {
        var r = Run("x^2 = -1\n");
        Assert.False(r.Succeeded);
        Assert.Contains("line 1", r.FailureMessage);
        Assert.Contains("right side -1", r.FailureMessage);
        Assert.Contains("F9", r.FailureMessage);
    }

    [Theory]
    [InlineData("x + y = 3\n2*x + 2*y = 6\n", "x, y")]
    [InlineData("a - b = 1\nb - c = 1\nc - a = -2\n", "a, b, c")]
    public void ManySolutionsAreNotShownAsTheOnlyOne(string text, string names)
    {
        var r = Run(text);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Contains(r.Notes, n => n.StartsWith(names + " can have other values", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("x + y = 3\nx - y = 1\n")]
    [InlineData("x*y = 0\nx + y = 0\n")]           // the slopes agree in the solution only
    [InlineData("(x-y)^2 = 0\nx + y = 2\n")]
    [InlineData("x + y = 3\nx + 1.0001*y = 3.0001\n")]
    public void OneSolutionHasNoSuchNote(string text)
    {
        var r = Run(text);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.DoesNotContain(r.Notes, n => n.Contains("other values"));
    }
}
