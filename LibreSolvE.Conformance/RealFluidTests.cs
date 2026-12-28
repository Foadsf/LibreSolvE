using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using LibreSolvE.Core;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Units;
using Xunit.Abstractions;

namespace LibreSolvE.Conformance;

/// <summary>
/// Checks the equations of state, saturation, flash and transport against states that CoolProp computed
/// (tools/build_fluid_reference_states.py), for every fluid in the library.
/// </summary>
public class RealFluidTests(ITestOutputHelper output)
{
    private sealed record State(string Kind, string Fluid, double T, double P, double Rho, double H, double S, double Cp, double Cv, double W, double Mu, double K)
    {
        public override string ToString() => $"{Kind} {Fluid} T={T:G5} P={P:G4}";
    }

    private static readonly List<State> States = Load();

    private static List<State> Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith("coolprop_states.tsv.gz"));
        using var reader = new StreamReader(new GZipStream(asm.GetManifestResourceStream(name)!, CompressionMode.Decompress));
        var list = new List<State>();
        while (reader.ReadLine() is { } line)
        {
            var c = line.Split('\t');
            double[] v = c.Skip(2).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            list.Add(new(c[0], c[1], v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9]));
        }
        return list;
    }

    private static RealFluid Fluid(string name)
    {
        Assert.True(RealFluidLibrary.TryGet(RealFluidLibrary.Key(name == "Air" ? "Air_ha" : name)!, out var f), name);
        return f;
    }

    private void AssertNone(IEnumerable<(double Deviation, string What)> deviations, double tolerance)
    {
        var worst = deviations.Where(d => !(d.Deviation <= tolerance)).OrderByDescending(d => double.IsNaN(d.Deviation) ? 1e99 : d.Deviation).ToList();
        foreach (var (d, what) in worst.Take(40)) output.WriteLine($"{d:E2}  {what}");
        Assert.True(worst.Count == 0, $"{worst.Count} deviations above {tolerance:G2}; worst {worst.FirstOrDefault()}");
    }

    private static double Rel(double a, double b) => a == b ? 0 : Math.Abs(a - b) / Math.Max(Math.Abs(b), 1e-300);

    [Fact]
    public void Library_covers_every_reference_fluid()
    {
        Assert.True(States.Count > 1800);
        Assert.Equal(136, States.Select(s => s.Fluid).Distinct().Count());
    }

    [Fact]
    public void Equations_of_state_reproduce_every_property()
    {
        // The reference state is a convention, checked separately; h and s count from each fluid's first state here.
        var origin = States.GroupBy(s => s.Fluid).ToDictionary(g => g.Key, g => (State: g.First(), Q: Fluid(g.Key).At(g.First().T, g.First().Rho)));
        AssertNone(States.SelectMany(s =>
        {
            var f = Fluid(s.Fluid);
            var q = f.At(s.T, s.Rho);
            var (s0, q0) = origin[s.Fluid];
            double h = q.H - q0.H + s0.H, sm = q.S - q0.S + s0.S, rt = f.R * s.T;
            // The liquid pressure far below its bulk modulus is a difference of large numbers, hence the density-based scale.
            return new[]
            {
                (Math.Abs(q.P - s.P) / Math.Max(s.P, s.Rho * rt), $"p {s}"), (Math.Abs(h - s.H) / rt, $"h {s}"), (Math.Abs(sm - s.S) / f.R, $"s {s}"),
                (Rel(q.Cp, s.Cp), $"cp {s}"), (Rel(q.Cv, s.Cv), $"cv {s}"), (Rel(q.W, s.W), $"w {s}")
            };
        }), 2e-6);
    }

    [Fact]
    public void Saturation_and_phase_selection_match()
    {
        // CoolProp's propylene glycol at 282 K is not in equilibrium: its phases differ by 400 J/mol in Gibbs energy.
        AssertNone(States.Where(s => !(s.Fluid == "PropyleneGlycol" && s.T < 283)).Select(s =>
        {
            var f = Fluid(s.Fluid);
            if (s.Kind == "S") return (Rel(f.DensityAt(s.T, s.P), s.Rho), $"rho {s}");
            var sat = f.Saturate(s.T);
            double p = s.Kind == "L" ? sat.PLiquid : sat.PVapor, rho = s.Kind == "L" ? sat.RhoLiquid : sat.RhoVapor;
            return (Math.Max(Rel(p, s.P), Rel(rho, s.Rho)), $"sat {s} got p={p:G6} rho={rho:G6} want {s.P:G6} {s.Rho:G6}");
        }), 1e-5);
    }

    [Fact]
    public void Every_input_pair_returns_to_the_same_state()
    {
        AssertNone(States.Where(s => s.Kind == "S").AsParallel().SelectMany(s =>
        {
            var f = Fluid(s.Fluid);
            var q = f.FromTP(s.T, s.P);
            var pairs = new (string Name, Func<ThermophysicalProperties.FluidState> Flash)[]
            {
                ("P,h", () => f.FromP(q.P, RealFluid.Coordinate.H, q.H)), ("P,s", () => f.FromP(q.P, RealFluid.Coordinate.S, q.S)),
                ("P,v", () => f.FromP(q.P, RealFluid.Coordinate.V, q.V)), ("T,s", () => f.FromT(q.T, RealFluid.Coordinate.S, q.S)),
                ("T,v", () => f.FromT(q.T, RealFluid.Coordinate.V, q.V)), ("v,u", () => f.FromV(q.V, RealFluid.Coordinate.U, q.U)),
                ("v,s", () => f.FromV(q.V, RealFluid.Coordinate.S, q.S)), ("h,s", () => f.FromS(q.S, RealFluid.Coordinate.H, q.H)),
            };
            return pairs.Select(p =>
            {
                try
                {
                    var r = p.Flash();
                    double scale = f.R / f.MolarMass * q.T;
                    return (Math.Max(Rel(r.T, q.T), Math.Abs(r.H - q.H) / scale), $"{p.Name} {s} got T={r.T:G7} P={r.P:G6}");
                }
                catch (Exception e) when (e is ArgumentException) { return (double.NaN, $"{p.Name} {s} {e.Message}"); }
            });
        }), 1e-4);
    }

    [Fact]
    public void Transport_matches_published_and_fitted_correlations()
    {
        AssertNone(States.SelectMany(s =>
        {
            var f = Fluid(s.Fluid);
            var (mu, k) = f.Transport.At(f.At(s.T, s.Rho));
            Assert.True(mu > 0 && k > 0, $"{s}: viscosity {mu}, conductivity {k}");
            return new[] { (double.IsNaN(s.Mu) ? 0 : Rel(mu, s.Mu), $"mu {s} {mu:G4} want {s.Mu:G4}"), (double.IsNaN(s.K) ? 0 : Rel(k, s.K), $"k {s} {k:G4} want {s.K:G4}") };
        }), 0.11);
    }

    private static double Property(string name, string fluid, UnitSystemConfig units, params (string, double)[] inputs)
        => ThermophysicalProperties.Evaluate(name, fluid, inputs.ToDictionary(i => i.Item1, i => i.Item2), units);

    private static UnitSystemConfig Units(string directive)
    {
        var u = new UnitSystemConfig();
        u.ApplyDirective("$UnitSystem " + directive);
        return u;
    }

    [Theory]
    [InlineData("R134a", 0, 0)]                 // ASHRAE: zero for saturated liquid at -40 °C
    [InlineData("R22", 200, 1)]                 // IIR, stated at 0 °C
    [InlineData("Ammonia", 200, 1)]
    [InlineData("Propane", 200, 1)]
    public void Default_reference_states_are_those_EES_documents(string fluid, double h, double s)
    {
        var u = Units("SI C kPa kJ mass");
        double t = fluid == "R134a" ? -40 : 0;
        Assert.Equal(h, Property("Enthalpy", fluid, u, ("T", t), ("x", 0)), 6);
        Assert.Equal(s, Property("Entropy", fluid, u, ("T", t), ("x", 0)), 6);
    }

    [Fact]
    public void Reference_directive_changes_the_reference_state_and_accepts_a_string_variable()
    {
        const string model = "$UnitSystem SI C kPa kJ mass\nR$='R134a'\n{0}\nh=Enthalpy(R$,T=0,x=0)\ns=Entropy(R$,T=0,x=0)\nT=Temperature(R$,h=h+50,P=200)\n";
        var standard = LseEngine.Run(string.Format(model, ""));
        var iir = LseEngine.Run(string.Format(model, "$Reference R$ IIR"));
        Assert.True(standard.Succeeded && iir.Succeeded, iir.FailureMessage);
        Assert.InRange(standard.Store!.GetVariable("h"), 51.8, 51.9);
        Assert.Equal(200, iir.Store!.GetVariable("h"), 6);
        Assert.Equal(1, iir.Store.GetVariable("s"), 6);
        Assert.Equal(standard.Store.GetVariable("T"), iir.Store.GetVariable("T"), 6);
    }

    [Fact]
    public void Formula_names_are_ideal_gases_and_spelled_out_names_are_real_fluids()
    {
        var u = Units("SI K kPa kJ molar");
        Assert.True(ThermophysicalProperties.IsIdealGasFluid("N2") && ThermophysicalProperties.IsIdealGasFluid("Air"));
        Assert.False(ThermophysicalProperties.IsIdealGasFluid("Nitrogen") || ThermophysicalProperties.IsIdealGasFluid("Air_ha"));
        Assert.Equal(-393510, Property("Enthalpy", "CO2", u, ("T", 298.15)), 0);                    // heat of formation included
        Assert.InRange(Property("Enthalpy", "CarbonDioxide", u, ("T", 298.15), ("P", 101.325)), -50, -30);
        Assert.Throws<ArgumentException>(() => Property("P_sat", "N2", u, ("T", 100)));
    }

    [Theory]
    // Values EES stored in its example files (2-stroke, 4-stroke and Diesel engine).
    [InlineData(464.7761472510231, 108.07507193858689, 333.7908119350712, 6.125585100911071)]
    [InlineData(352.5493629966888, 95.0, 252.1190873258333, 5.882652280813034)]
    [InlineData(899.9999999994233, 95.0, 674.8883779404796, 6.866398473152098)]
    public void Air_matches_EES(double t, double p, double u, double s)
    {
        var units = Units("SI K kPa kJ mass");
        Assert.InRange(Property("IntEnergy", "Air", units, ("T", t)) / u, 1 - 1e-4, 1 + 1e-4);
        Assert.InRange(Property("Entropy", "Air", units, ("T", t), ("P", p)) / s, 1 - 3e-4, 1 + 3e-4);
    }

    [Fact]
    public void Water_transport_reproduces_the_IAPWS_check_values()
    {
        var f = Fluid("Water");
        double At(double t, double rho, bool viscosity)
        {
            var (mu, k) = f.Transport.At(f.At(t, rho / f.MolarMass));
            return viscosity ? mu * 1e6 : k * 1e3;
        }
        Assert.Equal(889.735100, At(298.15, 998, true), 4);              // IAPWS R12-08, table 4 (µPa·s)
        Assert.Equal(1437.649467, At(298.15, 1200, true), 4);
        Assert.Equal(307.883622, At(373.15, 1000, true), 4);
        Assert.InRange(At(298.15, 998, false), 607.0, 608.5);            // IAPWS R15-11 with the critical term
    }

    [Theory]
    [InlineData("Temperature", "P", 100, "h", 5000000)]
    [InlineData("Density", "T", 5, "P", 100)]
    public void States_outside_the_fluid_range_are_refused(string property, string a, double x, string b, double y)
        => Assert.Throws<ArgumentOutOfRangeException>(() => Property(property, "R134a", Units("SI K kPa kJ mass"), (a, x), (b, y)));

    [Fact]
    public void Moist_air_matches_EES()
    {
        // Supermkt.ees (English units) and errorbars.EES (SI).
        var eng = Units("Eng F psia mass");
        Close(0.006470670735443741, Property("HumRat", "AirH2O", eng, ("T", 62), ("R", 0.55), ("P", 14.7)), 1e-6);
        Close(21.9053891617293, Property("Enthalpy", "AirH2O", eng, ("T", 62), ("R", 0.55), ("P", 14.7)), 3e-4);
        Close(28.29688202817554, Property("Enthalpy", "AirH2O", eng, ("T", 74), ("R", 0.54), ("P", 14.7)), 3e-4);
        var si = Units("SI C kPa kJ mass");
        Close(0.0074980575, Property("HumRat", "AirH2O", si, ("T", 20), ("B", 14), ("P", 101.3)), 1e-3);
        Close(0.51592177, Property("RelHum", "AirH2O", si, ("T", 20), ("B", 14), ("P", 101.3)), 1e-3);
    }

    [Fact]
    public void Moist_air_state_is_recovered_from_every_pair_of_properties()
    {
        var u = Units("SI C kPa kJ mass");
        foreach (var (t, r) in new[] { (25.0, 0.5), (-10.0, 0.8), (60.0, 0.1), (5.0, 0.95) })
        {
            double Of(string name) => Property(name, "AirH2O", u, ("T", t), ("R", r), ("P", 101.325));
            var known = new Dictionary<string, double> { ["T"] = t, ["R"] = r, ["W"] = Of("HumRat"), ["D"] = Of("DewPoint"), ["B"] = Of("WetBulb"), ["H"] = Of("Enthalpy"), ["S"] = Of("Entropy"), ["V"] = Of("Volume") };
            foreach (var (a, b) in new[] { ("T", "W"), ("T", "D"), ("T", "B"), ("T", "H"), ("T", "V"), ("W", "R"), ("W", "B"), ("W", "H"), ("W", "V"), ("R", "D"), ("R", "B"), ("R", "H"), ("R", "S"), ("D", "B"), ("D", "H") })
            {
                double tBack = Property("Temperature", "AirH2O", u, (a, known[a]), (b, known[b]), ("P", 101.325)), rBack = Property("RelHum", "AirH2O", u, (a, known[a]), (b, known[b]), ("P", 101.325));
                Assert.True(Math.Abs(tBack - t) < 1e-5 && Math.Abs(rBack - r) < 1e-5, $"T={t}, R={r} from {a} and {b}: T={tBack}, R={rBack}");
            }
        }
    }

    [Fact]
    public void Transport_and_sound_speed_follow_the_unit_system()
    {
        var si = Units("SI C kPa kJ mass");
        var eng = Units("Eng F psia mass");
        double Ratio(string name) => Property(name, "Air", eng, ("T", 77), ("P", 14.695948775)) / Property(name, "Air", si, ("T", 25), ("P", 101.325));
        Close(2419.0883, Ratio("Viscosity"), 1e-6);          // lb_m/ft-hr
        Close(0.57778932, Ratio("Conductivity"), 1e-6);      // Btu/hr-ft-F
        Close(3.2808399, Ratio("SoundSpeed"), 1e-6);         // ft/s
        Close(1, Ratio("Prandtl"), 1e-9);
    }

    [Theory]
    [InlineData("f = MoodyChart(10000, 0.001)", "f", 0.03269019858359407)]        // moody.ees
    [InlineData("K = K_45deg_elbow(1e-6)", "K", 0.10409655751902444)]             // DualAxes.EES
    [InlineData("e = HX('crossflow_both_unmixed', 0.80438977, 72.60162, 125.48388, 'epsilon')", "e", 0.47082447)] // HX_effectiveness.EES
    public void Library_functions_return_the_values_EES_stored(string source, string name, double expected)
    {
        var res = LseEngine.Run(source);
        Assert.True(res.Succeeded, res.FailureMessage);
        Close(expected, res.Store!.GetVariable(name), 1e-7);
    }

    private static void Close(double expected, double actual, double relative)
        => Assert.True(Math.Abs(actual - expected) <= relative * Math.Abs(expected), $"expected {expected:G9}, got {actual:G9}");
}
