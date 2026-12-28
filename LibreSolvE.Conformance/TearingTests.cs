using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Loops of substitutions that Newton's method on all their variables does not solve from the default guess of 1.</summary>
public class TearingTests
{
    [Theory]
    [InlineData("k=exp(12-3000/T)\nc=1/(1+k*20)\nq=5e4*(1-c)\nT=300+q/200")]
    [InlineData("a=ln(b)\nb=sqrt(c-50)\nc=1000/(1+d)\nd=exp(e/10)\ne=a*b")]
    [InlineData("I=1e-12*(exp(Vd/0.02585)-1)\nVd=5-V1-V2\nV1=I*1000\nV2=P/(I+1e-9)\nP=I^2*220")]
    public void A_loop_of_substitutions_is_solved_from_the_default_guesses(string model)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.All(r.SolveReport!.Residuals, e => Assert.InRange(e.Residual, 0, 1e-6));
    }

    [Fact]
    public void Tearing_respects_the_bounds_of_every_variable()
    {
        // y = x^2 - 2 and x = 3 - y/3 meet at x = 2.77 and x = -5.77.
        const string loop = "y=x^2-10+z\nz=sin(w)*0\nw=y+x\nx=2-y/3\n";
        var free = LseEngine.Run(loop);
        Assert.True(free.Succeeded, free.FailureMessage);
        var bounded = LseEngine.Run("{$BOUNDS x = [-1e300, 0]}\n" + loop);
        Assert.True(bounded.Succeeded, bounded.FailureMessage);
        Assert.InRange(bounded.Store!.GetVariable("x"), double.NegativeInfinity, 0);
    }
}
