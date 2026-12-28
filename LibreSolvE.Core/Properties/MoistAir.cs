namespace LibreSolvE.Core.Properties;

/// <summary>
/// Moist air as EES's AirH2O: an ideal mixture of dry air and water vapor with the saturation pressure of Hyland and Wexler
/// (1983). SI units; specific properties are per kilogram of dry air, density is the total mass per volume.
/// </summary>
internal sealed class MoistAir
{
    /// <summary>EES's ratio of the molar masses of water and dry air.</summary>
    private const double MassRatio = 0.62198;

    private static readonly Lazy<(IdealGas Air, RealFluid Water)> Components = new(() =>
        IdealGas.TryGet("AIR", out var air) && RealFluidLibrary.TryGet("WATER", out var water) ? (air, water) : throw new InvalidOperationException("Air and water models are missing."));

    private static IdealGas Air => Components.Value.Air;
    private static RealFluid Water => Components.Value.Water;

    /// <summary>The temperature at which the enthalpy of dry air is zero: 0 °C in SI and 0 °F in English units.</summary>
    private readonly double _airZero;
    private readonly double _p;

    public MoistAir(double pressure, bool isSi)
    {
        if (!(pressure > 0)) throw new ArgumentOutOfRangeException(null, "AirH2O: the pressure must be positive.");
        _p = pressure;
        _airZero = Air.At(isSi ? 273.15 : 459.67 / 1.8, 101325).H;
    }

    public readonly record struct State(double T, double W, double P, double RelativeHumidity, double H, double U, double S, double V, double Cp)
    {
        public double Density => (1 + W) / V;
    }

    /// <summary>Saturation pressure over ice below 0 °C and over liquid water above (ASHRAE Fundamentals 2009, chapter 1, eqs 5 and 6).</summary>
    public static double SaturationPressure(double t)
    {
        if (t is < 173.15 or > 473.15) throw new ArgumentOutOfRangeException(null, $"AirH2O: {t - 273.15:G5} °C is outside the range -100 to 200 °C.");
        double ln = Math.Log(t);
        return t < 273.15
            ? Math.Exp(-5.6745359e3 / t + 6.3925247 + t * (-9.677843e-3 + t * (6.2215701e-7 + t * (2.0747825e-9 - 9.484024e-13 * t))) + 4.1635019 * ln)
            : Math.Exp(-5.8002206e3 / t + 1.3914993 + t * (-4.8640239e-2 + t * (4.1764768e-5 - 1.4452093e-8 * t)) + 6.5459673 * ln);
    }

    private double HumidityAt(double vaporPressure)
        => vaporPressure < _p ? MassRatio * vaporPressure / (_p - vaporPressure) : double.PositiveInfinity;

    private double VaporPressure(double w) => _p * w / (MassRatio + w);

    private double EnthalpyAt(double t, double w) => Air.At(t, 101325).H - _airZero + w * Water.IdealGasCaloric(t, 611).H;

    public State At(double t, double w)
    {
        if (!(w >= 0) || !double.IsFinite(w)) throw new ArgumentOutOfRangeException(null, $"AirH2O: no state at T={t:G6} K with humidity ratio {w:G5}.");
        double pv = VaporPressure(w);
        var air = Air.At(t, _p - pv);
        var vapor = Water.IdealGasCaloric(t, Math.Max(pv, 1e-9));
        double h = air.H - _airZero + w * vapor.H, v = air.V;
        return new(t, w, _p, pv / SaturationPressure(t), h, h - _p * v, air.S + (w > 0 ? w * vapor.S : 0), v, air.Cp + w * vapor.Cp);
    }

    /// <summary>Enthalpy of liquid water, or of ice below 0 °C.</summary>
    private static double CondensateEnthalpy(double t) => t >= 273.16 ? Water.FromTX(t, 0).H : -333430 + 2093 * (t - 273.15);

    /// <summary>Humidity ratio from temperature and wet-bulb temperature, taken as the adiabatic saturation temperature.</summary>
    private double HumidityFromWetBulb(double t, double wetBulb)
    {
        double ws = HumidityAt(SaturationPressure(wetBulb)), hf = CondensateEnthalpy(wetBulb);
        double dryT = Air.At(t, 101325).H, dryB = Air.At(wetBulb, 101325).H;
        return (ws * (Water.IdealGasCaloric(wetBulb, 611).H - hf) - (dryT - dryB)) / (Water.IdealGasCaloric(t, 611).H - hf);
    }

    public double WetBulb(in State st)
    {
        var (t, w) = (st.T, st.W);
        return st.RelativeHumidity >= 1 ? t : Root(b => HumidityFromWetBulb(t, b) - w, Math.Max(173.15, t - 100), t, "wet bulb");
    }

    public double DewPoint(in State st)
    {
        double pv = VaporPressure(st.W);
        return Root(t => Math.Log(SaturationPressure(t) / pv), 173.15, 473.15, "dew point");
    }

    /// <summary>Finds the state from two of T, W, R, D, B, H, U, S, V.</summary>
    public State Solve(IReadOnlyDictionary<string, double> si)
    {
        double? Get(string k) => si.TryGetValue(k, out double value) ? value : null;
        double? t = Get("T"), w = Get("W"), r = Get("R"), d = Get("D"), b = Get("B");
        if (d != null) w ??= HumidityAt(SaturationPressure(d.Value));

        Func<double, double>? humidity = w != null ? _ => w.Value
            : r != null ? x => HumidityAt(r.Value * SaturationPressure(x))
            : b != null ? x => HumidityFromWetBulb(x, b.Value) : null;

        if (t != null && humidity != null) return At(t.Value, humidity(t.Value));

        // A caloric property, or a second humidity measure, fixes what is left.
        Func<State, double>? error = null;
        foreach (var (key, value) in new (string, Func<State, double>)[] { ("H", x => x.H), ("U", x => x.U), ("S", x => x.S), ("V", x => x.V) })
            if (Get(key) is { } target) { error = x => value(x) - target; break; }
        if (t != null && error != null)
        {
            double tk = t.Value;
            return At(tk, Root(x => error(At(tk, x)), 0, 10, "humidity"));
        }
        if (error == null && r != null && w != null) error = x => x.RelativeHumidity - r.Value;
        if (error == null && b != null && (w != null || r != null)) error = x => x.W - HumidityFromWetBulb(x.T, b.Value);
        if (humidity == null || error == null)
            throw new ArgumentException("AirH2O needs P and two more properties, at least one of them a measure of humidity (W, R, D or B) or T.");

        // The mixture exists up to the temperature where the vapor would need the whole pressure.
        double high = 473.15;
        if (r is > 0 && w == null) while (high > 180 && !(r.Value * SaturationPressure(high) < 0.98 * _p)) high -= 0.5;
        double low = b ?? 173.15;
        return At(Root(x => error(At(x, humidity(x))), low, high, "temperature"), 0) is var dry ? At(dry.T, humidity(dry.T)) : default;
    }

    /// <summary>Viscosity by Wilke's rule and conductivity by Wassiljewa's with the same interaction factors.</summary>
    public static (double Viscosity, double Conductivity) TransportOf(in State st)
    {
        const double ma = 28.9659, mw = 18.0153;
        var (muA, kA) = Air.TransportAt(st.T);
        var (muW, kW) = Water.DiluteTransport(st.T);
        double xw = st.W / (MassRatio + st.W), xa = 1 - xw;
        static double Phi(double mu1, double mu2, double m1, double m2)
            => Math.Pow(1 + Math.Sqrt(mu1 / mu2) * Math.Pow(m2 / m1, 0.25), 2) / Math.Sqrt(8 * (1 + m1 / m2));
        double a = xa / (xa + xw * Phi(muA, muW, ma, mw)), w = xw / (xw + xa * Phi(muW, muA, mw, ma));
        return (a * muA + w * muW, a * kA + w * kW);
    }

    private static double Root(Func<double, double> f, double lo, double hi, string what)
    {
        double flo = f(lo), fhi = f(hi);
        if (!(flo * fhi <= 0)) throw new ArgumentOutOfRangeException(null, $"AirH2O: no {what} satisfies the given properties.");
        for (int i = 0; i < 200 && hi - lo > 1e-13 * Math.Max(1, Math.Abs(hi)); i++)
        {
            // Regula falsi steps, with bisection every third step to guarantee the bracket shrinks.
            double x = i % 3 == 2 ? 0.5 * (lo + hi) : lo - flo * (hi - lo) / (fhi - flo);
            if (!(x > lo && x < hi)) x = 0.5 * (lo + hi);
            double fx = f(x);
            if (fx == 0) return x;
            if (fx * flo < 0) { hi = x; fhi = fx; } else { lo = x; flo = fx; }
        }
        return Math.Abs(flo) < Math.Abs(fhi) ? lo : hi;
    }
}
