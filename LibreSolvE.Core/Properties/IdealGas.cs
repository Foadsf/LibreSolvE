using FluidState = LibreSolvE.Core.Properties.ThermophysicalProperties.FluidState;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// An ideal gas: "Air", with the heat capacity of Lemmon et al. (2000) and EES's reference state, or any species of the
/// NASA Glenn database, whose enthalpies include the heat of formation. Transport is the zero-density limit of the matching
/// real fluid where there is one. SI units per kilogram.
/// </summary>
internal sealed class IdealGas
{
    private const double UniversalGasConstant = 8314.462618;      // J/kmol-K

    /// <summary>EES's gas constant for Air is 287.0432 J/kg-K, hence this molar mass.</summary>
    private const double AirMolarMass = UniversalGasConstant / 287.0431586;

    /// <summary>EES's Air has h = 298.594 kJ/kg and s = 5.69552 kJ/kg-K at 25 °C and 1 atm.</summary>
    private static readonly FluidReference AirReference = new(FluidReference.Kind.IdealGas, 298.15, 101.325, 298.594, 5.695525);

    /// <summary>Viscosity at 300 K, Sutherland constant and conductivity at 300 K for gases without a real-fluid model.</summary>
    private static readonly Dictionary<string, (double Mu, double Sutherland, double K)> Measured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NO"] = (1.92e-5, 128, 0.0259), ["NO2"] = (1.55e-5, 220, 0.0190), ["C2H2"] = (1.04e-5, 198, 0.0214)
    };

    public string Name { get; }
    public double MolarMass { get; }                              // kg/kmol
    public double R => UniversalGasConstant / MolarMass;

    /// <summary>The same substance as a real fluid, when the library has it.</summary>
    public RealFluid? RealCounterpart { get; }

    private readonly NasaSpecies? _species;
    private readonly (double H, double S) _airShift;

    private IdealGas(string name, double molarMass, NasaSpecies? species, RealFluid? real)
    {
        Name = name; MolarMass = molarMass; _species = species; RealCounterpart = real;
        if (species == null) _airShift = real!.ShiftFromDefault(AirReference);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IdealGas?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ideal gas of that name; real-fluid names must be resolved before asking.</summary>
    public static bool TryGet(string name, out IdealGas gas)
    {
        gas = Cache.GetOrAdd(name, Create)!;
        return gas != null;
    }

    private static IdealGas? Create(string name)
    {
        if (name.Equals("AIR", StringComparison.OrdinalIgnoreCase))
            return RealFluidLibrary.TryGet("AIR_HA", out var air) ? new("Air", AirMolarMass, null, air) : null;
        if (!NasaCeaDatabase.TryGetSpecies(name, out var species)) return null;
        RealFluid? real = RealFluidLibrary.KeyOfFormula(name) is { } key && RealFluidLibrary.TryGet(key, out var r) ? r : null;
        return new(species.Name, species.MolarMass > 0 ? species.MolarMass : 28.97, species, real);
    }

    /// <summary>cp, h and the entropy at 1 bar, all per kilogram.</summary>
    private (double Cp, double H, double S) Caloric(double t)
    {
        if (_species == null)
        {
            var (cp, h, s) = RealCounterpart!.IdealGasCaloric(t, 1e5);
            return (cp, h + _airShift.H, s + _airShift.S);
        }
        var (cpMol, hMol, sMol) = NasaCeaDatabase.EvaluateMolarSI(_species, t);
        double perKg = 1000 / MolarMass;
        return (cpMol * perKg, hMol * perKg, sMol * perKg);
    }

    public FluidState At(double t, double p)
    {
        var (cp, h, s) = Caloric(t);
        double cv = Math.Max(cp - R, 1e-3 * R);
        var (mu, k) = Transport(t, cp);
        return new(t, p, R * t / p, h, h - R * t, s - R * Math.Log(p / 1e5), cp, cv, 100, Math.Sqrt(cp / cv * R * t), mu, k);
    }

    private (double Mu, double K) Transport(double t, double cp)
    {
        if (RealCounterpart != null) return RealCounterpart.DiluteTransport(t);
        if (Measured.TryGetValue(Name, out var m))
            return (m.Mu * Math.Pow(t / 300, 1.5) * (300 + m.Sutherland) / (t + m.Sutherland), m.K * Math.Pow(t / 300, 0.85));
        // No data: scale air by molar mass and use Eucken's relation.
        double mu = 1.75e-5 * Math.Sqrt(MolarMass / 28.97) * Math.Pow(Math.Max(50, t) / 300, 0.72);
        return (mu, mu * (cp + 1.25 * R));
    }

    /// <summary>
    /// The state from any two independent properties. Enthalpy and internal energy depend on temperature alone, so one of them
    /// stands in for T; with only one property given, the pressure is 1 atm.
    /// </summary>
    public FluidState Solve(IReadOnlyDictionary<string, double> si)
    {
        bool Has(string k, out double v) => si.TryGetValue(k, out v);
        double? v = Has("V", out double vv) ? vv : Has("D", out double d) || Has("RHO", out d) ? 1 / d : null;
        double? s = Has("S", out double ss) ? ss : null, p = Has("P", out double pp) ? pp : null;
        double t;
        if (Has("T", out double tt)) t = tt;
        else if (Has("H", out double h)) t = Invert(x => Caloric(x).H - h, x => Caloric(x).Cp, $"h={h:G6} J/kg");
        else if (Has("U", out double u)) t = Invert(x => Caloric(x).H - R * x - u, x => Caloric(x).Cp - R, $"u={u:G6} J/kg");
        else if (p != null && v != null) t = p.Value * v.Value / R;
        else if (s != null && p != null) t = Invert(x => Caloric(x).S - R * Math.Log(p.Value / 1e5) - s.Value, x => Caloric(x).Cp / x, $"s={s:G6} J/kg-K");
        else if (s != null && v != null) t = Invert(x => Caloric(x).S - R * Math.Log(R * x / v.Value / 1e5) - s.Value, x => (Caloric(x).Cp - R) / x, $"s={s:G6} J/kg-K");
        else throw new ArgumentException($"{Name}: [{string.Join(", ", si.Keys)}] does not fix the state of an ideal gas.");
        if (t <= 0 || !double.IsFinite(t)) throw new ArgumentOutOfRangeException(null, $"{Name}: no state at T={t:G6} K.");
        double pressure = p ?? (v != null ? R * t / v.Value : s != null ? 1e5 * Math.Exp((Caloric(t).S - s.Value) / R) : 101325);
        return At(t, pressure);
    }

    /// <summary>Newton's method inside a bracket; every caloric function of an ideal gas rises with temperature.</summary>
    private double Invert(Func<double, double> f, Func<double, double> slope, string what)
    {
        double lo = 20, hi = 9000, t = 400;
        if (f(lo) > 0 || f(hi) < 0) throw new ArgumentOutOfRangeException(null, $"{Name}: no state with {what}.");
        for (int i = 0; i < 100; i++)
        {
            double y = f(t);
            if (y > 0) hi = t; else lo = t;
            double next = t - y / slope(t);
            if (!(next > lo && next < hi)) next = 0.5 * (lo + hi);
            if (Math.Abs(next - t) <= 1e-13 * t) return next;
            t = next;
        }
        return t;
    }
}
