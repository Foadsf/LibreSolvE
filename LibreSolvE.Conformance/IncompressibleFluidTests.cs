using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

public class IncompressibleFluidTests
{
    private static LseExecutionResult Solve(string code) => LseEngine.Run("$UnitSystem SI K Pa J mass\n" + code);

    // CoolProp 8.0.0: PropsSI(..., 'T', 300, 'P', 1e6, 'INCOMP::MEG[0.2]') and so on.
    [Theory]
    [InlineData("EG", 20, 1021.7623, 3908.6425, 0.00138142, 0.5152394)]
    [InlineData("PG", 30, 1020.4966, 3875.4331, 0.00233011, 0.449952)]
    [InlineData("CACL2", 20, 1178.0296, 3126.8118, 0.00165208, 0.58471)]
    [InlineData("NACL", 10, 1067.9823, 3731.8051, 0.00102415, 0.599698)]
    public void Brines_MatchCoolProp(string name, double percent, double rho, double cp, double mu, double k)
    {
        var r = Solve($"rho=Density({name},T=300,C={percent})\ncp=Cp({name},T=300,C={percent})\nmu=Viscosity({name},T=300,C={percent})\nk=Conductivity({name},T=300,C={percent})");
        Assert.True(r.Succeeded, r.FailureMessage);
        foreach (var (v, expected) in new[] { ("rho", rho), ("cp", cp), ("mu", mu), ("k", k) })
            Assert.InRange(r.Store!.GetVariable(v), expected * (1 - 2e-5), expected * (1 + 2e-5));
        Assert.Empty(r.Notes);
    }

    [Fact]
    public void EthyleneGlycol_MatchesEes()
    {
        var r = Solve("rho=Density(EG,T=349.86,C=20)\ncp=Cp(EG,T=349.86,C=20)");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.InRange(r.Store!.GetVariable("rho"), 995.952 * 0.999, 995.952 * 1.001);
        Assert.InRange(r.Store.GetVariable("cp"), 3999.06 * 0.998, 3999.06 * 1.002);
    }

    [Fact]
    public void Brine_WithoutConcentration_IsAnError()
    {
        var r = Solve("rho=Density(EG,T=300)");
        Assert.False(r.Succeeded);
        Assert.Contains("concentration", r.FailureMessage);
    }

    [Fact]
    public void ConcentrationBelowOne_IsStillPercent()
    {
        var r = Solve("a=Density(EG,T=300,C=0.5)\nb=Density(EG,T=300,C=50)");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.True(r.Store!.GetVariable("b") > r.Store.GetVariable("a") + 40);
    }

    [Fact]
    public void ApproximateAndOutOfRangeData_AreDisclosed()
    {
        Assert.Contains(Solve("rho=Density(Therminol_55,T=300)").Notes, n => n.Contains("approximate"));
        Assert.Contains(Solve("rho=Density(EG,T=500,C=20)").Notes, n => n.Contains("outside the range"));
        Assert.Contains(Solve("rho=Density(EG,T=255,C=20)").Notes, n => n.Contains("freezing"));
        Assert.Empty(Solve("rho=Density(Water,T=300,P=1e5)\nmu=Viscosity(Water,T=300,P=1e5)").Notes);
    }

    [Fact]
    public void Libraries_TakeTheConcentrationOfABrineInPlaceOfThePressure()
    {
        var r = Solve("call PipeFlow('EG',300,20,0.2,0.02,1,0:h_T,h_H,dp,Nusselt,f,Re)\nRe_direct=4*0.2/(pi*0.02*Viscosity(EG,T=300,C=20))");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(r.Store!.GetVariable("Re_direct"), r.Store.GetVariable("Re"), 3);
    }

    [Fact]
    public void FoulingFactor_IsTheTemaValue_AndUnknownStreamsAreErrors()
    {
        Assert.InRange(Solve("r=FoulingFactor('Ethylene glycol solution')").Store!.GetVariable("r"), 0.000352, 0.000353);
        var unknown = Solve("r=FoulingFactor('Maple syrup')");
        Assert.False(unknown.Succeeded);
        Assert.Contains("Maple syrup", unknown.FailureMessage);
    }

    [Fact]
    public void Mercury_AcceptsTheEesName()
    {
        var r = Solve("a$='mercury_liquid'\nmu=Viscosity(a$,T=350)\nb=beta_(a$,350)\nk=k_(a$,350)");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.InRange(r.Store!.GetVariable("mu"), 0.00130, 0.00132);
    }
}
