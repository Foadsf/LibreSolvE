// LibreSolvE.Conformance/DimensionalAndBuckinghamPiTests.cs
using System;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Units;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>
/// Canonical verification suite for:
///   - Buckingham Pi Theorem (exact rational nullspace over Q across all classic Wikipedia &amp; engineering cases)
///   - Bidirectional automatic unit inference (forward, backward, rational powers, thermophysical properties)
///   - Exact unit scale-factor mismatch warnings &amp; transcendental argument checks
///   - Automatic Coherent-SI Unit Conversion mode ({$UNITS auto} / $AutoUnits / --auto-units).
/// </summary>
public class DimensionalAndBuckinghamPiTests
{
    [Fact]
    public void BuckinghamPi_WikipediaPendulum_MassDropsOutAndYieldsExactPeriodGroup()
    {
        // Wikipedia Buckingham Pi Theorem classic example: simple pendulum (t, L, m, g)
        // n = 4 variables, r = 3 base dimensions (L, M, T) => p = 1 group: t^2 * g / L (mass m has exponent 0!)
        var res = BuckinghamPiEngine.AnalyzeFromSpec("t[s], L[m], m[kg], g[m/s^2]");

        Assert.Equal(4, res.VariableCount);
        Assert.Equal(3, res.DimensionalRank);
        Assert.Equal(1, res.PiGroupCount);

        var pi1 = res.PiGroups[0];
        Assert.True(pi1.IsVerifiedDimensionless);
        Assert.False(pi1.Exponents.ContainsKey("m"), "Mass m must drop out of pendulum Pi group!");
        Assert.Equal(new ExactRational(2), pi1.Exponents["t"]);
        Assert.Equal(new ExactRational(1), pi1.Exponents["g"]);
        Assert.Equal(new ExactRational(-1), pi1.Exponents["L"]);
        Assert.Contains("Pendulum", pi1.RecognizedName ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuckinghamPi_WikipediaPipeFlow_YieldsEulerReynoldsLengthAndRoughness()
    {
        // Pipe flow pressure drop: DeltaP, L, D, rho, V, mu, eps with repeating [rho, V, D]
        var res = BuckinghamPiEngine.AnalyzeFromSpec(
            "DeltaP=2500[Pa], L=10[m], D=0.05[m], rho=998[kg/m^3], V=2.5[m/s], mu=0.001[Pa-s], eps=0.00015[m]",
            new[] { "rho", "V", "D" });

        Assert.Equal(7, res.VariableCount);
        Assert.Equal(3, res.DimensionalRank);
        Assert.Equal(4, res.PiGroupCount);
        Assert.All(res.PiGroups, g => Assert.True(g.IsVerifiedDimensionless));

        // 1. Euler number: DeltaP / (rho * V^2) = 2500 / (998 * 6.25) = 0.4008016
        var eu = res.PiGroups.Single(g => g.RecognizedName?.Contains("Euler") == true);
        Assert.InRange(eu.NumericalValue!.Value, 0.4007, 0.4009);

        // 2. Reynolds number: rho * V * D / mu = 998 * 2.5 * 0.05 / 0.001 = 124750
        var re = res.PiGroups.Single(g => g.RecognizedName?.Contains("Reynolds") == true);
        Assert.InRange(re.NumericalValue!.Value, 124749.0, 124751.0);

        // 3. Geometric ratios: L/D = 200 and eps/D = 0.003
        var ratios = res.PiGroups.Where(g => g.RecognizedName?.Contains("Length Ratio") == true)
            .Select(g => g.NumericalValue!.Value).OrderBy(x => x).ToList();
        Assert.Equal(2, ratios.Count);
        Assert.InRange(ratios[0], 0.00299, 0.00301);
        Assert.InRange(ratios[1], 199.99, 200.01);
    }

    [Fact]
    public void BuckinghamPi_SphereDragGravitySurfaceTension_YieldsCdReFrWe()
    {
        var res = BuckinghamPiEngine.AnalyzeFromSpec(
            "F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2], sigma[N/m]",
            new[] { "rho", "V", "D" });

        Assert.Equal(7, res.VariableCount);
        Assert.Equal(3, res.DimensionalRank);
        Assert.Equal(4, res.PiGroupCount);
        Assert.All(res.PiGroups, g => Assert.True(g.IsVerifiedDimensionless));

        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Drag") == true);
        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Reynolds") == true);
        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Froude") == true);
        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Weber") == true);
    }

    [Fact]
    public void BuckinghamPi_ForcedConvectionHeatTransfer_4DimensionsYieldsNuRePr()
    {
        // 4 SI base dimensions: L, M, T, Theta (K)
        var res = BuckinghamPiEngine.AnalyzeFromSpec(
            "h[W/m^2-K], D[m], V[m/s], rho[kg/m^3], mu[Pa-s], k[W/m-K], cp[J/kg-K]",
            new[] { "D", "V", "rho", "k" });

        Assert.Equal(7, res.VariableCount);
        Assert.Equal(4, res.DimensionalRank);
        Assert.Equal(3, res.PiGroupCount);
        Assert.All(res.PiGroups, g => Assert.True(g.IsVerifiedDimensionless));

        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Nusselt") == true);
        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Reynolds") == true);
        // With repeating [D, V, rho, k], cp gives Peclet (rho*cp*V*D/k)
        Assert.Contains(res.PiGroups, g => g.RecognizedName?.Contains("Peclet") == true || g.RecognizedName?.Contains("Prandtl") == true);
    }

    [Fact]
    public void BuckinghamPi_SedovTaylorBlastWave_AndMhdHartmannNumber()
    {
        // 1. Sedov-Taylor nuclear explosion scaling: R, E, rho, t => R^5 * rho / (E * t^2)
        var blast = BuckinghamPiEngine.AnalyzeFromSpec("R[m], E[J], rho[kg/m^3], t[s]");
        Assert.Equal(3, blast.DimensionalRank);
        Assert.Equal(1, blast.PiGroupCount);
        var gBlast = blast.PiGroups[0];
        Assert.True(gBlast.IsVerifiedDimensionless);
        Assert.Equal(new ExactRational(5), gBlast.Exponents["R"]);
        Assert.Equal(new ExactRational(1), gBlast.Exponents["rho"]);
        Assert.Equal(new ExactRational(-1), gBlast.Exponents["E"]);
        Assert.Equal(new ExactRational(-2), gBlast.Exponents["t"]);
        Assert.Contains("Sedov-Taylor", gBlast.RecognizedName ?? "");

        // 2. Magnetohydrodynamics (L, M, T, I): B[Tesla], L[m], sigma_e[S/m], mu[Pa-s] => Ha^2 = B^2*L^2*sigma_e/mu
        var mhd = BuckinghamPiEngine.AnalyzeFromSpec("B=0.5[Tesla], L=0.1[m], sigma_e=1e6[S/m], mu=0.001[Pa-s]");
        Assert.Equal(3, mhd.DimensionalRank);
        Assert.Equal(1, mhd.PiGroupCount);
        var gHa = mhd.PiGroups[0];
        Assert.True(gHa.IsVerifiedDimensionless);
        Assert.Contains("Hartmann", gHa.RecognizedName ?? "");
        // Ha^2 = 0.25 * 0.01 * 1e6 / 0.001 = 2.5e6
        Assert.InRange(gHa.NumericalValue!.Value, 2.499e6, 2.501e6);
    }

    [Fact]
    public void BuckinghamPi_RejectsDimensionallyDependentRepeatingBasis()
    {
        // L [m] and D [m] are dimensionally dependent -> cannot both be in repeating basis!
        Assert.Throws<ArgumentException>(() =>
            BuckinghamPiEngine.AnalyzeFromSpec("F[N], L[m], D[m], V[m/s]", new[] { "L", "D", "V" }));
    }

    [Fact]
    public void AutomaticUnitPropagation_ForwardBackwardRationalPowersAndScaleWarnings()
    {
        // 1. Forward + backward inference + rational sqrt power
        string src = @"
m = 5 [kg]
g = 9.80665 [m/s^2]
h = 10 [m]
F = m * g
v = SQRT(2 * g * h)
F = m * a
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.True(res.UnitReport!.IsConsistent);
        Assert.Equal("N", res.Store!.GetUnit("F"));
        Assert.Equal("m/s", res.Store.GetUnit("v"));
        Assert.Equal("m/s^2", res.Store.GetUnit("a"));

        // 2. Exact unit scale mismatch warning (kN vs N -> ratio 1000)
        string scaleSrc = @"
P = 500 [kPa]
A = 2 [m^2]
F = 1000 [N]
F_check = P * A
diff = F - F_check
";
        var resScale = LseEngine.Run(scaleSrc);
        Assert.True(resScale.UnitReport!.HasScaleWarnings, "Expected scale mismatch warning between [N] and [kN].");
        Assert.False(resScale.UnitReport.HasDimensionErrors);

        // 3. Transcendental argument must be dimensionless: exp(T) with T = 300 [K] is an error!
        string badExp = @"
T = 300 [K]
y = EXP(T)
";
        var resBad = LseEngine.Run(badExp);
        Assert.True(resBad.UnitReport!.HasDimensionErrors, "Expected dimensional error for EXP(T[K]).");
    }

    [Fact]
    public void AutoUnitsMode_MixedImperialMetricCelsius_SolvesExactlyWithoutManualConvert()
    {
        string src = @"
{$UNITS auto}

m = 10 [lbm]
v = 60 [mph]
h = 50 [ft]
g = 9.80665 [m/s^2]

KE = 0.5 * m * v^2
PE = m * g * h
E_tot = KE + PE

{ Implicit ideal gas law mixing bar, Liters, Celsius, J/kg-K -> display mass in grams }
P = 2 [bar]
Vol = 50 [L]
T = 25 [C]
R_air = 287.05 [J/kg-K]
P * Vol = m_air * R_air * T

$VarInfo E_tot units='kJ'
$VarInfo m_air units='g'
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.True(res.AutoUnitsApplied);
        Assert.True(res.UnitReport!.IsConsistent);

        // Exact SI reference:
        // m = 4.5359237 kg, v = 26.8224 m/s => KE = 1631.6634 J
        // h = 15.24 m, g = 9.80665 => PE = 677.9094 J => E_tot = 2.309573 kJ
        double mKg = 10.0 * 0.45359237;
        double vMs = 60.0 * 0.44704;
        double hM = 50.0 * 0.3048;
        double expectedEkJ = (0.5 * mKg * vMs * vMs + mKg * 9.80665 * hM) / 1000.0;
        double expectedAirG = (2e5 * 0.05) / (287.05 * 298.15) * 1000.0;

        Assert.InRange(Math.Abs(res.Store!.GetVariable("E_tot") - expectedEkJ), 0.0, 1e-4);
        Assert.Equal("kJ", res.Store.GetUnit("E_tot"));
        Assert.InRange(Math.Abs(res.Store.GetVariable("m_air") - expectedAirG), 0.0, 1e-4);
        Assert.Equal("g", res.Store.GetUnit("m_air"));
        // Input variables converted back to their original display units!
        Assert.InRange(Math.Abs(res.Store.GetVariable("m") - 10.0), 0.0, 1e-6);
        Assert.Equal("lbm", res.Store.GetUnit("m"));
        Assert.InRange(Math.Abs(res.Store.GetVariable("T") - 25.0), 0.0, 1e-6);
        Assert.Equal("C", res.Store.GetUnit("T"));
    }

    [Fact]
    public void BuckinghamPi_ModelDirective_BindsPiGroupsIntoVariableStore()
    {
        string src = @"
F_D = 25 [N]
rho = 1000 [kg/m^3]
V = 2.0 [m/s]
D = 0.1 [m]
mu = 0.001 [Pa-s]
g = 9.81 [m/s^2]

{$BUCKINGHAM F_D, rho, V, D, mu, g repeating=[rho, V, D]}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Single(res.BuckinghamPiResults);
        var pi = res.BuckinghamPiResults[0];
        Assert.Equal(3, pi.PiGroupCount);
        Assert.True(res.Store!.HasVariable("Pi_1"));
        Assert.True(res.Store.HasVariable("Pi_2"));
        Assert.True(res.Store.HasVariable("Pi_3"));

        // C_D = 25 / (1000 * 4 * 0.01) = 0.625, Re = 1000 * 2 * 0.1 / 0.001 = 200000
        Assert.InRange(res.Store.GetVariable("Pi_1"), 0.6249, 0.6251);
        Assert.InRange(res.Store.GetVariable("Pi_2"), 199999.0, 200001.0);
    }

    [Fact]
    public void CheckUnits_Off_leaves_out_the_equations_after_it()
    {
        // The example of EES's help: the constant 3 has no units.
        const string text = "Y=2 [m]\nX=3 + 4*Y + 5*Y^2\nZ=Y+1 [s]\n";
        UnitCheckReport Of(string source) => LseEngine.Run(source).UnitReport!;
        Assert.Equal(new[] { "OK", "?", "?" }, new[] { 1, 2, 3 }.Select(Of(text).StatusOf));

        string off = Core.Session.UnitCheckLines.Set(text, 2, on: false);
        Assert.Equal("Y=2 [m]\n$CheckUnits Off\nX=3 + 4*Y + 5*Y^2\n$CheckUnits On\nZ=Y+1 [s]\n", off);
        Assert.Equal(new[] { "OK", "X", "?" }, new[] { 1, 3, 5 }.Select(Of(off).StatusOf));
        Assert.Equal(text, Core.Session.UnitCheckLines.Set(off, 3, on: true));

        // An equation inside a longer part that is off, line ends of Windows, and an equation of several lines.
        Assert.Equal("$CheckUnits Off\r\na=1\r\n$CheckUnits On\r\nb=2+ &\r\n 3\r\n$CheckUnits Off", Core.Session.UnitCheckLines.Set("$CheckUnits Off\r\na=1\r\nb=2+ &\r\n 3", 3, on: true));
        Assert.Equal("a note", Core.Session.UnitCheckLines.Set("a note", 1, on: false));
        // How EES decides when to check on its own is nothing that LSE needs.
        Assert.Equal("?", Of("$CheckUnits AutoOff\n" + text).StatusOf(3));
    }
}
