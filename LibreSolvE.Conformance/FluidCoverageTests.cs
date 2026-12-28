using LibreSolvE.Core;
using LibreSolvE.Core.Properties;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Fluids that EES has: refrigerant blends, names with hyphens and brackets, and property files of the user.</summary>
public class FluidCoverageTests
{
    private static LseExecutionResult Run(string text, string? folder = null)
    {
        var r = LseEngine.Run(text, new LseRunOptions { BaseDirectory = folder });
        Assert.True(r.Succeeded, r.FailureMessage);
        return r;
    }

    /// <summary>Boiling and dew points at 1 atm as manufacturers publish them (Chemours, Honeywell, Climalife data sheets) and molar masses of ASHRAE Standard 34.</summary>
    [Theory]
    [InlineData("R448A", 86.3, -45.9, -39.8)]
    [InlineData("R449A", 87.2, -46.0, -39.9)]
    [InlineData("R450A", 108.7, -23.4, -22.8)]
    [InlineData("R452A", 103.5, -47.0, -43.2)]
    [InlineData("R452B", 63.5, -51.0, -50.3)]
    [InlineData("R454B", 62.6, -50.9, -50.0)]
    [InlineData("R454C", 90.8, -46.0, -37.8)]
    [InlineData("R513A", 108.4, -29.2, -29.1)]
    [InlineData("R514A", 139.6, 29.0, 29.0)]
    [InlineData("R515A", 118.7, -18.9, -18.9)]
    [InlineData("R500", 99.3, -33.6, -33.6)]
    [InlineData("R502", 111.6, -45.3, -45.0)]
    [InlineData("R508B", 95.4, -87.4, -87.0)]
    [InlineData("R407A", 90.1, -45.2, -38.7)]
    [InlineData("R407F", 82.1, -46.1, -39.7)]
    public void Blends_boil_where_they_are_published_to(string blend, double molarMass, double bubble, double dew)
    {
        var s = Run($"$UnitSystem SI C kPa kJ mass\nM=molarmass({blend})\nTb=temperature({blend},P=101.325,x=0)\nTd=temperature({blend},P=101.325,x=1)\nx=quality({blend},P=500,h=enthalpy({blend},P=500,x=0.3))").Store!;
        Assert.Equal(molarMass, s.GetVariable("M"), 0.06);
        Assert.Equal(bubble, s.GetVariable("Tb"), 0.9);
        Assert.Equal(dew, s.GetVariable("Td"), 1.0);
        Assert.Equal(0.3, s.GetVariable("x"), 1e-6);
    }

    /// <summary>The mixing rule against the blends whose viscosity and conductivity have been fitted to measurements.</summary>
    [Theory]
    [InlineData("R410A", "R32", 0.697615, "R125", 0.302385, null, 0)]
    [InlineData("R404A", "R125", 0.35782, "R134A", 0.038264, "R143A", 0.60392)]
    [InlineData("R407C", "R32", 0.3811, "R125", 0.1796, "R134A", 0.4393)]
    public void Transport_of_blends_follows_from_their_components(string blend, string a, double xa, string b, double xb, string? c, double xc)
    {
        Assert.True(RealFluidLibrary.TryGet(blend, out var fitted));
        var parts = $"\"{a}\":[{xa.ToString(System.Globalization.CultureInfo.InvariantCulture)}],\"{b}\":[{xb.ToString(System.Globalization.CultureInfo.InvariantCulture)}]" + (c == null ? "" : $",\"{c}\":[{xc.ToString(System.Globalization.CultureInfo.InvariantCulture)}]");
        var mixture = System.Text.Json.JsonDocument.Parse("{" + parts + "}").RootElement;
        var rule = new FluidTransport(fitted, default, default, mixture);
        foreach (var (t, x) in new[] { (273.15, 0.0), (298.15, 0.0), (298.15, 1.0), (273.15, 1.0) })
        {
            var state = fitted.FromTX(t, x);
            var q = fitted.At(t, 1 / (state.V * fitted.MolarMass));
            var (mu, k) = rule.At(q);
            var known = fitted.Transport.At(q);
            Assert.True(!fitted.Transport.ViscosityEstimated && !fitted.Transport.ConductivityEstimated, "no fit to compare with");
            Assert.True(Math.Abs(mu / known.Viscosity - 1) < 0.12 && Math.Abs(k / known.Conductivity - 1) < 0.12, $"{blend} at {t} K, x={x}: viscosity {mu:G4} against {known.Viscosity:G4}, conductivity {k:G4} against {known.Conductivity:G4}");
        }
    }

    [Theory]
    [InlineData("n-Octane", "C8H18", 114.2)]
    [InlineData("cis-2-Butene", "", 56.1)]
    [InlineData("m-Xylene", "", 106.2)]
    [InlineData("R1234ze(E)", "", 114.0)]
    [InlineData("HFO1336mzz(Z)", "", 164.1)]
    [InlineData("R1224yd(Z)", "", 148.5)]
    [InlineData("R1233zd(E)", "", 130.5)]
    public void Names_with_hyphens_and_brackets_need_no_quotes(string name, string _, double molarMass)
    {
        var s = Run($"$UnitSystem SI C kPa kJ mass\nM=molarmass({name})\nP=p_sat({name}, T=20)\nh=enthalpy({name}, T=20, P=P*2)\nn=5\noctane=2\nd=abs(n-octane)").Store!;
        Assert.Equal(molarMass, s.GetVariable("M"), 0.1);
        Assert.Equal(3, s.GetVariable("d"), 1e-9);
    }

    [Fact]
    public void Surface_tension_without_data_is_an_estimate_and_says_so()
    {
        var r = Run("$UnitSystem SI C kPa kJ mass\ns=surfacetension(R1243zf,T=0)");
        Assert.InRange(r.Store!.GetVariable("s"), 0.007, 0.014);
        Assert.Contains(r.Notes, n => n.Contains("estimate by corresponding states"));
        // against measurements
        foreach (var (name, at) in new[] { ("R134A", 263.15), ("R32", 263.15), ("R143A", 263.15), ("R125", 263.15) })
        {
            Assert.True(RealFluidLibrary.TryGet(name, out var f));
            Assert.Equal(1, ThermophysicalProperties.EstimatedSurfaceTension(f.Tc, f.Pc, f.SaturationTemperature(101325), at) / f.SurfaceTension(at), 0.07);
        }
    }

    /// <summary>A file in the format of EES's help, with coefficients that make the equation of state an ideal gas with a simple liquid.</summary>
    [Fact]
    public void Fluids_of_the_user_come_from_MHE_and_IDG_files()
    {
        string folder = Directory.CreateTempSubdirectory("lse-mhe").FullName;
        try
        {
            string files = Directory.CreateDirectory(Path.Combine(folder, "Userlib", "mhe Property Files")).FullName;
            // M; -; density a..g; vapour pressure a..e; -; R; b; A2..C6; beta, alpha, C'; cv a..e; href sref; Pc Tc vc; - -; transport
            double[] n = [50, 0, 20, 40, 0, 0, 0, 0, 0, -5000, 12, 0, 0, 0, 0, 10.7316 / 50, 0.01, .. new double[15], 5, 0, 0, 0.2, 0, 0, 0, 0, 100, 0.5, 500, 800, 0.05, 0, 0,
                2, 250, 500, 0, 3e4, 0, 0, 250, 440, 1000, -2, 0, 0, 2, 250, 500, 0.01, 0, 0, 0, 250, 440, 0.2, 0, 0, 0, 0];
            File.WriteAllText(Path.Combine(files, "mine.mhe"), "//a comment\nMyFluid|for a test\n" + string.Join("\n", n.Select((v, i) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + $"  {{{i}}}")));
            File.WriteAllText(Path.Combine(files, "gas.idg"), "MyGas\n28\n100\n200\n2000\n" + "30 0 {a0, b0}\n" + string.Concat(Enumerable.Repeat("0 0\n", 9)) + "298.15\n100\n-1000\n200\n0\n0\n200\n1000\n1E-5\n0\n0\n0\n0\n0\n200\n1000\n0.02\n0\n0\n0\n0\n0\n0\n");
            var s = Run("""
                $UnitSystem SI K kPa kJ mass
                P_v=p_sat(MyFluid,T=350)
                expected=exp(-5000/630+12)*6.894757
                v=volume(MyFluid,T=400,P=100)
                T_1=temperature(MyFluid,P=100,s=entropy(MyFluid,T=400,P=100))
                T_2=temperature(MyFluid,h=enthalpy(MyFluid,T=400,P=100),s=entropy(MyFluid,T=400,P=100))
                x=quality(MyFluid,T=350,v=volume(MyFluid,T=350,x=0.25))
                mu=viscosity(MyFluid,T=350,x=0)
                Tc=t_crit(MyFluid)
                c=cp(MyGas,T=500)
                dh=enthalpy(MyGas,T=500)-enthalpy(MyGas,T=400)
                ds=entropy(MyGas,T=500,P=100)-entropy(MyGas,T=500,P=200)
                k=conductivity(MyGas,T=500)
                """, folder).Store!;
            double V(string name) => s.GetVariable(name);
            Assert.Equal(V("expected"), V("P_v"), 1e-6 * V("expected"));
            Assert.Equal(400, V("T_1"), 1e-6);
            Assert.Equal(400, V("T_2"), 1e-5);
            Assert.Equal(0.25, V("x"), 1e-9);
            Assert.Equal(300e-6, V("mu"), 1e-9);
            Assert.Equal(444.44, V("Tc"), 0.01);
            Assert.Equal(8.314462618 / 50 * 400 / 100, V("v"), 1e-3);
            Assert.Equal(30.0 / 28, V("c"), 1e-9);
            Assert.Equal(100 * 30.0 / 28, V("dh"), 1e-6);
            Assert.Equal(8.314462618 / 28 * Math.Log(2), V("ds"), 1e-6);
            Assert.Equal(0.02, V("k"), 1e-12);

            File.WriteAllText(Path.Combine(files, "bad.mhe"), "BadFluid\n12\nabc\n");
            var failed = LseEngine.Run("P=p_sat(BadFluid,T=300)", new LseRunOptions { BaseDirectory = folder });
            Assert.Contains("'abc' is not a number", failed.FailureMessage);
        }
        finally { Directory.Delete(folder, true); }
    }
}
