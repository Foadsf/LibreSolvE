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

    /// <summary>The numbers of an .IDG file of the user, molar and with enthalpy from the elements.</summary>
    private readonly double[]? _file;

    private IdealGas(string name, double[] numbers) { Name = name; MolarMass = numbers[0]; _file = numbers; }

    /// <summary>A gas from the numbers of an .IDG file, in the order that EES's help on user-supplied property data gives.</summary>
    public static IdealGas FromFile(string name, double[] numbers)
        => numbers.Length < 46 ? throw new FormatException($"it has {numbers.Length} numbers instead of 47") : new(name, numbers);

    /// <summary>cp and its integrals dT and dT/T, in kJ/kmol-K and kJ/kmol.</summary>
    private static (double Cp, double H, double S) FileCaloric(double[] n, double t)
    {
        if (n[1] < 0)                                             // DIPPR equation 107, in J/kmol-K
        {
            double c1 = n[4], c2 = n[6], c3 = n[8], c4 = n[10], c5 = n[12], x = c3 / t, y = c5 / t;
            double a = x / Math.Sinh(x), b = y / Math.Cosh(y);
            return (1e-3 * (c1 + c2 * a * a + c4 * b * b), 1e-3 * (c1 * t + c2 * c3 / Math.Tanh(x) - c4 * c5 * Math.Tanh(y)),
                1e-3 * (c1 * Math.Log(t) + c2 * (x / Math.Tanh(x) - Math.Log(Math.Sinh(x))) - c4 * (y * Math.Tanh(y) - Math.Log(Math.Cosh(y)))));
        }
        double cp = 0, h = 0, s = 0, r = t / n[1];
        for (int i = 4; i < 24; i += 2)
        {
            double a = n[i], b = n[i + 1], term = a * Math.Pow(r, b);
            if (a == 0) continue;
            cp += term;
            h += b == -1 ? a * n[1] * Math.Log(r) : term * t / (b + 1);
            s += b == 0 ? a * Math.Log(r) : term / b;
        }
        return (cp, h, s);
    }

    private double FileTransport(double t, int type, int at, string what)
    {
        double[] n = _file!;
        if (n[at..(at + 6)].All(c => c == 0)) throw new NotSupportedException($"The file of {Name} has no {what}.");
        if (t < n[at - 2] || t > n[at - 1]) PropertyNotes.Add($"{Name}: the {what} is used at {t:F1} K, outside its range of {n[at - 2]} to {n[at - 1]} K.");
        if (n[type] == 1) return n[at] * Math.Pow(t, n[at + 1]) / (1 + n[at + 2] / t + n[at + 3] / (t * t));
        double sum = 0;
        for (int i = 5; i >= 0; i--) sum = sum * t + n[at + i];
        return sum;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IdealGas?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ideal gas of that name; real-fluid names must be resolved before asking.</summary>
    public static bool TryGet(string name, out IdealGas gas)
    {
        gas = (Cache.GetOrAdd(name, Create) ?? UserFluids.Gas(name))!;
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
        if (_file is { } n)
        {
            var at = FileCaloric(n, t);
            var reference = FileCaloric(n, n[24]);
            return (at.Cp * 1000 / MolarMass, (n[26] + at.H - reference.H) * 1000 / MolarMass, (n[27] + at.S - reference.S) * 1000 / MolarMass - R * Math.Log(1e5 / (1000 * n[25])));
        }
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
        return new(t, p, R * t / p, h, h - R * t, s - R * Math.Log(p / 1e5), cp, cv, 100, Math.Sqrt(cp / cv * R * t));
    }

    public (double Viscosity, double Conductivity) TransportAt(double t)
    {
        if (_file != null) return (FileTransport(t, 28, 32, "viscosity"), FileTransport(t, 29, 40, "conductivity"));
        if (RealCounterpart != null) return RealCounterpart.DiluteTransport(t);
        if (Measured.TryGetValue(Name, out var m))
            return (m.Mu * Math.Pow(t / 300, 1.5) * (300 + m.Sutherland) / (t + m.Sutherland), m.K * Math.Pow(t / 300, 0.85));
        // No data: scale air by molar mass and use Eucken's relation.
        double mu = 1.75e-5 * Math.Sqrt(MolarMass / 28.97) * Math.Pow(Math.Max(50, t) / 300, 0.72);
        return (mu, mu * (Caloric(t).Cp + 1.25 * R));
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
