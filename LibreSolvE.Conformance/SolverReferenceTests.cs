using System.Diagnostics;
using LibreSolvE.Core;
using LibreSolvE.Core.Evaluation;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Differential equations against published solutions, and what a model may not do silently.</summary>
public sealed class SolverReferenceTests
{
    private static VariableStore Solve(string model)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        return r.Store!;
    }

    // Robertson's reaction at t = 40; reference: Hairer and Wanner's test set.
    [Fact]
    public void A_stiff_reaction_system()
    {
        var s = Solve("""
            d1 = -0.04*y1 + 1e4*y2*y3
            d3 = 3e7*y2^2
            d2 = -d1 - d3
            y1 = 1 + Integral(d1, t, 0, 40)
            y2 = Integral(d2, t, 0, 40)
            y3 = Integral(d3, t, 0, 40)
            """);
        Assert.Equal(0.7158270688, s.GetVariable("y1"), 1e-5);
        Assert.Equal(9.185534765e-6, s.GetVariable("y2"), 1e-9);
        Assert.Equal(0.2841637457, s.GetVariable("y3"), 1e-5);
    }

    // Van der Pol, mu = 1000, at t = 2000; reference: Mazzia and Magherini's test set.
    [Fact]
    public void A_stiff_oscillator()
    {
        var s = Solve("dv = 1000*(1 - y^2)*v - y\ny = 2 + Integral(v, t, 0, 2000)\nv = Integral(dv, t, 0, 2000)\n");
        Assert.Equal(1.706167732170469, s.GetVariable("y"), 1e-3);
    }

    [Fact]
    public void A_long_calculation_can_be_stopped()
    {
        using var stop = new CancellationTokenSource();
        // Not a timer: those wait for a free thread, and the other tests keep them all busy.
        var stopper = new Thread(() => { Thread.Sleep(100); stop.Cancel(); });
        stopper.Start();
        var options = new LseRunOptions();
        options.SolverSettings.Cancellation = stop.Token;
        var clock = Stopwatch.StartNew();
        try { Assert.False(LseEngine.Run("dy = -y*sin(t)\ny = 1 + Integral(dy, t, 0, 1, 6e-7)\n", options).Succeeded); }
        catch (OperationCanceledException) { }
        finally { stopper.Join(); }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"stopped after {clock.Elapsed}");
    }

    [Theory]
    [InlineData("x + y = 3\n", "nderspecified")]
    [InlineData("$Input T\ny = 2*T\n", "T")]
    [InlineData("x^2 = -1\n", "")]
    public void A_model_without_an_answer_has_no_solution(string model, string reason)
    {
        var r = LseEngine.Run(model);
        Assert.False(r.Succeeded);
        Assert.Contains(reason, r.FailureMessage);
    }

    [Fact]
    public void Constants_are_known_inside_functions()
        => Assert.Equal(12, Solve("$Constant k# = 4 [-]\nFUNCTION f(x)\nf := k#*x\nEND\ny = f(3)\n").GetVariable("y"));

    [Theory]
    [InlineData("a", 1)]
    [InlineData("b", 2)]
    [InlineData("c", 3)]
    public void ElseIf_chooses_one_branch(string choice, double expected)
        => Assert.Equal(expected, Solve($"m$ = '{choice}'\n$If m$='a'\nx = 1\n$ElseIf m$='b'\nx = 2\n$Else\nx = 3\n$EndIf\n").GetVariable("x"));
}
