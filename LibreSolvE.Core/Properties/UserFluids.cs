using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using FluidState = LibreSolvE.Core.Properties.ThermophysicalProperties.FluidState;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Fluids that a user adds with EES's property files, found in the folders of the user library: .MHE for a real fluid with the
/// Martin-Hou equation of state and .IDG for an ideal gas. Names that LibreSolvE has itself keep their built-in data.
/// </summary>
internal static class UserFluids
{
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, string? Name)> Read = new();
    private static readonly ConcurrentDictionary<string, string> Unreadable = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, MartinHouFluid> Fluids = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, IdealGas> Gases = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string name, out MartinHouFluid fluid) => Fluids.TryGetValue(Key(name), out fluid!);
    /// <summary>Why the file of a fluid could not be read, or null.</summary>
    public static string? Failure(string name) => Unreadable.GetValueOrDefault(Key(name));
    public static IdealGas? Gas(string name) => Gases.GetValueOrDefault(Key(name));
    private static string Key(string name) => name.Trim().Trim('\'', '"').Replace("-", "").Replace(" ", "");

    private static string TitleOf(string file)
    {
        try { return Key(File.ReadLines(file, Encoding.Latin1).First(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("//")).Split('|')[0]); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { return Key(Path.GetFileNameWithoutExtension(file)); }
    }

    /// <summary>Makes the fluids in these files known. A file is read again only when it has changed.</summary>
    public static void Load(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".mhe" or ".idg")) continue;
            var stamp = File.GetLastWriteTimeUtc(file);
            if (Read.TryGetValue(file, out var known) && known.Stamp == stamp) continue;
            string? name = null;
            try
            {
                var (title, numbers) = Parse(File.ReadLines(file, Encoding.Latin1));
                name = Key(title);
                Unreadable.TryRemove(name, out _);
                if (extension == ".mhe") Fluids[name] = new MartinHouFluid(title, numbers);
                else Gases[name] = IdealGas.FromFile(title, numbers);
            }
            catch (Exception failure) when (failure is FormatException or IOException or ArgumentException or IndexOutOfRangeException)
            {
                Unreadable[name ?? TitleOf(file)] = $"'{file}' could not be read: {failure.Message}.";
            }
            Read[file] = (stamp, name);
        }
    }

    /// <summary>The name, and the numbers that stand in front of the comments in braces.</summary>
    private static (string Name, double[] Numbers) Parse(IEnumerable<string> lines)
    {
        string? name = null;
        var numbers = new List<double>();
        foreach (string line in lines)
        {
            string text = line.Trim();
            if (text.Length == 0 || text.StartsWith("//")) continue;
            if (name == null) { name = text.Split('|', '{')[0].Trim(); continue; }
            foreach (string word in text.Split('{')[0].Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries))
                numbers.Add(double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : throw new FormatException($"'{word}' is not a number"));
        }
        return (name ?? throw new FormatException("the file is empty"), numbers.ToArray());
    }
}

/// <summary>
/// The Martin-Hou equation of state (A.I.Ch.E. Journal 1:142, 1955) as EES's .MHE files give it, in English units: psia, ft3/lbm, R and Btu.
/// The liquid has a density of temperature alone, and its enthalpy follows from the vapour's by Clapeyron's equation.
/// </summary>
internal sealed class MartinHouFluid
{
    private const double Psia = 6894.757293168, Cubic = 0.3048 * 0.3048 * 0.3048 / 0.45359237, BtuPerLb = 2326, PerRankine = 4186.8;
    private const double Work = Psia * Cubic / BtuPerLb;                 // Btu in a psia-ft3

    public string Name { get; }
    public double MolarMass { get; }                                     // kg/kmol
    public double Tc { get; }                                            // K
    public double Pc { get; }                                            // Pa
    public double Vc { get; }                                            // m3/kg
    public double Acentric => -Math.Log10(PressureOfSaturation(0.7 * Tc) / Pc) - 1;

    /// <summary>For a blend: the dew-point pressure has its own coefficients, and the heat of vaporization is a polynomial.</summary>
    private readonly double[]? _dew, _heat;
    private readonly double[] _rho, _p, _cv, _a = new double[7], _b = new double[7], _c = new double[7];
    private readonly double _r, _covolume, _beta, _alpha, _cPrime, _h0, _s0, _tc, _tLow;
    private readonly (double Low, double High, double[] Terms) _gasViscosity, _liquidViscosity, _gasConductivity, _liquidConductivity;

    public MartinHouFluid(string name, double[] n)
    {
        bool blend = n.Length > 1 && n[1] == 400;
        if (n.Length < (blend ? 78 : 73)) throw new FormatException($"it has {n.Length} numbers instead of {(blend ? 79 : 74)}");
        if (blend)
        {
            // Six pairs for the bubble and the dew point instead of six numbers, and the coefficients of the heat of vaporization.
            _dew = Enumerable.Range(0, 5).Select(i => n[10 + 2 * i]).ToArray();
            var bubble = Enumerable.Range(0, 6).Select(i => n[9 + 2 * i]);
            var rest = n[21..];
            if (rest[31] != 7 || rest[32] != 1) throw new FormatException($"its heat of vaporization is of type {rest[32]}, and only type 1 is known");
            _heat = rest[33..39];
            n = n[..9].Concat(bubble).Concat(rest[..31]).Append(0).Concat(rest[39..]).ToArray();
        }
        Name = name; MolarMass = n[0];
        _rho = n[2..9]; _p = n[9..14]; _r = n[15]; _covolume = n[16];
        for (int i = 2; i <= 6; i++) (_a[i], _b[i], _c[i]) = (n[17 + 3 * (i - 2)], n[18 + 3 * (i - 2)], n[19 + 3 * (i - 2)]);
        _beta = n[32]; _alpha = n[33]; _cPrime = n[34]; _cv = n[35..40]; _h0 = n[40]; _s0 = n[41];
        _tc = n[43];
        Pc = n[42] * Psia; Tc = _tc / 1.8; Vc = n[44] * Cubic;
        _tLow = n[45] > 100 && n[45] < _tc ? n[45] : 0.4 * _tc;
        (double, double, double[]) Range(int at) => (n[at], n[at + 1], n[(at + 2)..(at + 6)]);
        _gasViscosity = Range(48); _liquidViscosity = Range(54); _gasConductivity = Range(61); _liquidConductivity = Range(67);
    }

    // ---- The equation of state, English units ----

    /// <summary>The integral of the last term of the equation, dv from v to infinity: 1 / (e^(αv) (1 + C' e^(αv))).</summary>
    private double Tail(double v)
    {
        if (_alpha == 0) return 0;
        double y = Math.Exp(_alpha * v);
        return (1 / y - (_cPrime == 0 ? 0 : _cPrime * Math.Log(1 + 1 / (_cPrime * y)))) / _alpha;
    }

    private (double P, double Dv, double Dt) Pressure(double t, double v)
    {
        double w = v - _covolume, e = Math.Exp(-_beta * t / _tc), power = 1 / w;
        double p = _r * t / w, dv = -_r * t / (w * w), dt = _r / w;
        for (int i = 2; i <= 5; i++)
        {
            power /= w;
            double k = _a[i] + _b[i] * t + _c[i] * e;
            p += k * power; dv -= i * k * power / w; dt += (_b[i] - _beta / _tc * _c[i] * e) * power;
        }
        if (_alpha != 0)
        {
            double y = Math.Exp(_alpha * v), z = 1 / (y * (1 + _cPrime * y)), k = _a[6] + _b[6] * t + _c[6] * e;
            p += k * z; dv -= k * _alpha * (1 + 2 * _cPrime * y) * y * z * z; dt += (_b[6] - _beta / _tc * _c[6] * e) * z;
        }
        return (p, dv, dt);
    }

    /// <summary>Enthalpy in Btu/lbm and entropy in Btu/lbm-R of the vapour.</summary>
    private (double H, double S) Caloric(double t, double v)
    {
        double w = v - _covolume, x = _beta * t / _tc, e = Math.Exp(-x), sumH = 0, sumS = 0, power = 1;
        void Add(int i, double integral)
        {
            sumH += (_a[i] + _c[i] * (1 + x) * e) * integral;
            sumS += (_b[i] - _beta / _tc * _c[i] * e) * integral;
        }
        for (int i = 2; i <= 5; i++) { power /= w; Add(i, power / (i - 1)); }
        Add(6, Tail(v));
        double h = _cv[0] * t + _cv[1] * t * t / 2 + _cv[2] * t * t * t / 3 + _cv[3] * t * t * t * t / 4 - _cv[4] / t;
        double s = _cv[0] * Math.Log(t) + _cv[1] * t + _cv[2] * t * t / 2 + _cv[3] * t * t * t / 3 - _cv[4] / (2 * t * t);
        return (h + Work * (Pressure(t, v).P * v + sumH) + _h0, s + Work * (_r * Math.Log(w) - sumS) + _s0);
    }

    private double VapourVolume(double t, double p)
    {
        double v = _r * t / p + _covolume;                               // the largest root is the vapour
        for (int i = 0; i < 200; i++)
        {
            var (q, dv, _) = Pressure(t, v);
            double step = dv < 0 ? (p - q) / dv : 0.05 * v;
            v += Math.Clamp(step, -0.2 * (v - _covolume), 0.5 * v);
            if (Math.Abs(step) < 1e-13 * v) break;
        }
        return v;
    }

    private double LiquidVolume(double t)
    {
        double z = Math.Max(0, 1 - t / _tc), c = Math.Cbrt(z);
        return 1 / (_rho[0] + _rho[1] * c + _rho[2] * c * c + _rho[3] * z + _rho[4] * z * c + _rho[5] * Math.Sqrt(z) + _rho[6] * z * z);
    }

    private (double P, double Slope) Saturation(double t, bool dew = false)
    {
        double[] c = dew ? _dew ?? _p : _p;
        double z = Math.Max(0, 1 - t / _tc), p = Math.Exp(c[0] / t + c[1] + c[2] * t + c[3] * Math.Pow(z, 1.5) + c[4] * t * t);
        return (p, p * (-c[0] / (t * t) + c[2] - 1.5 * c[3] * Math.Sqrt(z) / _tc + 2 * c[4] * t));
    }

    // ---- States, SI ----

    public double PressureOfSaturation(double t) => t >= Tc ? Pc : Saturation(Check(t)).P * Psia;

    public double TemperatureOfSaturation(double p, bool dew = false) => p >= Pc ? Tc
        : Root(t => Math.Log(Saturation(t, dew).P * Psia / p), _tLow, _tc, $"P={p:G6} Pa") / 1.8;

    private double Check(double t) => t * 1.8 >= 0.98 * _tLow && t <= 3000 ? t * 1.8 : throw new ArgumentOutOfRangeException(null, $"{Name}: no state at T={t:G6} K.");

    private FluidState Vapour(double t, double v)
    {
        var (p, dv, dt) = Pressure(t, v);
        var (h, s) = Caloric(t, v);
        double step = 1e-4 * t, cv = (Caloric(t + step, v) is var hi && Caloric(t - step, v) is var lo ? t * (hi.S - lo.S) / (2 * step) : 0);
        double cp = cv - Work * t * dt * dt / dv;
        double sound = -v * v * cp / cv * dv * Psia * Cubic;
        return Si(t, p, v, h, s, cp, cv, 100, sound > 0 ? Math.Sqrt(sound) : double.NaN);
    }

    private static FluidState Si(double t, double p, double v, double h, double s, double cp, double cv, double quality, double sound)
        => new(t / 1.8, p * Psia, v * Cubic, h * BtuPerLb, (h - Work * p * v) * BtuPerLb, s * PerRankine, cp * PerRankine, cv * PerRankine, quality, sound);

    private (double H, double S, double V) SaturatedLiquid(double t)
    {
        var (p, slope) = Saturation(t, dew: true);
        double vg = VapourVolume(t, p), vf = LiquidVolume(t);
        var (h, s) = Caloric(t, vg);
        double heat = Work * t * slope * (vg - vf);
        if (_heat is { } c)
        {
            double x = Math.Cbrt(Math.Max(0, 1 - t / _tc)) - c[0];
            heat = c[1] + x * (c[2] + x * (c[3] + x * (c[4] + x * c[5])));
        }
        return (h - heat, s - heat / t, vf);
    }

    /// <summary>The liquid does not yield to pressure: its density and entropy depend on temperature alone.</summary>
    private FluidState Liquid(double t, double p, double quality)
    {
        var (h, s, v) = SaturatedLiquid(t);
        double step = 1e-4 * t, cp = (SaturatedLiquid(Math.Min(_tc, t + step)).S - SaturatedLiquid(t - step).S) * t / (Math.Min(_tc, t + step) - t + step);
        return Si(t, p, v, h + Work * v * (p - Saturation(t).P), s, cp, cp, quality, double.NaN);
    }

    private FluidState AtTP(double kelvin, double pascal)
    {
        double t = Check(kelvin), p = pascal / Psia;
        if (!(p > 0)) throw new ArgumentOutOfRangeException(null, $"{Name}: no state at P={pascal:G6} Pa.");
        if (t >= _tc) return Vapour(t, VapourVolume(t, p));
        double bubble = Saturation(t).P, dew = Saturation(t, dew: true).P;
        return p >= bubble ? Liquid(t, p, -100) : p <= dew ? Vapour(t, VapourVolume(t, p)) : AtTX(kelvin, (bubble - p) / (bubble - dew));
    }

    /// <summary>The temperature of a blend rises from the bubble to the dew point.</summary>
    private FluidState AtPX(double pascal, double x)
    {
        if (_dew == null || pascal >= Pc) return AtTX(TemperatureOfSaturation(pascal), x) with { P = pascal };
        FluidState l = AtTX(TemperatureOfSaturation(pascal), 0), v = AtTX(TemperatureOfSaturation(pascal, dew: true), 1);
        double Mix(double a, double b) => a + x * (b - a);
        if (x is < 0 or > 1) throw new ArgumentOutOfRangeException(null, $"{Name}: the quality {x:G4} is not between 0 and 1.");
        return new(Mix(l.T, v.T), pascal, Mix(l.V, v.V), Mix(l.H, v.H), Mix(l.U, v.U), Mix(l.S, v.S), Mix(l.Cp, v.Cp), Mix(l.Cv, v.Cv), x, x == 1 ? v.SoundSpeed : double.NaN);
    }

    private FluidState AtTX(double kelvin, double x)
    {
        if (kelvin >= Tc) throw new ArgumentOutOfRangeException(null, $"{Name}: no saturated state at T={kelvin:G6} K; the critical temperature is {Tc:G5} K.");
        if (x is < 0 or > 1) throw new ArgumentOutOfRangeException(null, $"{Name}: the quality {x:G4} is not between 0 and 1.");
        double t = Check(kelvin), p = Saturation(t).P, dew = Saturation(t, dew: true).P;
        var l = Liquid(t, p, 0);
        var v = Vapour(t, VapourVolume(t, dew));
        double Mix(double a, double b) => a + x * (b - a);
        return new(kelvin, Mix(p, dew) * Psia, Mix(l.V, v.V), Mix(l.H, v.H), Mix(l.U, v.U), Mix(l.S, v.S), Mix(l.Cp, v.Cp), Mix(l.Cv, v.Cv), x, x == 1 ? v.SoundSpeed : double.NaN);
    }

    /// <summary>The state from any two independent properties.</summary>
    public FluidState Solve(IReadOnlyDictionary<string, double> si)
    {
        double? Get(string k) => si.TryGetValue(k, out double value) ? value : null;
        double? t = Get("T"), p = Get("P"), x = Get("X"), v = Get("V") ?? 1 / (Get("D") ?? Get("RHO"));
        if (t != null && p != null) return AtTP(t.Value, p.Value);
        if (t != null && x != null) return AtTX(t.Value, x.Value);
        if (p != null && x != null) return AtPX(p.Value, x.Value);
        var others = new List<(double Value, Func<FluidState, double> Of)>();
        if (v != null) others.Add((v.Value, q => q.V));
        if (Get("H") is { } h) others.Add((h, q => q.H));
        if (Get("S") is { } s) others.Add((s, q => q.S));
        if (Get("U") is { } u) others.Add((u, q => q.U));
        string what = string.Join(", ", si.Select(k => $"{k.Key}={k.Value:G6}"));
        if (p != null && others.Count > 0) return FromP(p.Value, others[0], what);
        if (t != null && others.Count > 0) return FromT(t.Value, others[0], what);
        double low = _tLow / 1.8, high = 3 * Tc;
        if (x != null && others.Count > 0) return AtTX(Root(z => others[0].Of(AtTX(z, x.Value)) - others[0].Value, low, Tc * (1 - 1e-6), what), x.Value);
        if (others.Count > 1)
        {
            // Along a line of constant h, s, u or v every pressure has one state; look for the pressure where the other property fits.
            FluidState At(double z) => FromP(Math.Exp(z), others[0], what);
            double? before = null;
            double lastZ = 0;
            for (double z = Math.Log(10); z < Math.Log(20 * Pc); z += 0.4)
            {
                double f;
                try { f = others[1].Of(At(z)) - others[1].Value; }
                catch (ArgumentOutOfRangeException) { before = null; continue; }
                if (before * f <= 0) return At(Root(q => others[1].Of(At(q)) - others[1].Value, lastZ, z, what));
                (before, lastZ) = (f, z);
            }
            throw new ArgumentOutOfRangeException(null, $"{Name}: no state with {what}.");
        }
        throw new ArgumentException($"{Name}: [{string.Join(", ", si.Keys)}] is not a pair of independent properties.");
    }

    private FluidState FromP(double p, (double Value, Func<FluidState, double> Of) wanted, string what)
    {
        double lo = _tLow / 1.8, hi = 3 * Tc;
        if (p < Pc && p > Saturation(_tLow).P * Psia)
        {
            double l = wanted.Of(AtPX(p, 0)), g = wanted.Of(AtPX(p, 1));
            if (wanted.Value >= l && wanted.Value <= g) return AtPX(p, (wanted.Value - l) / (g - l));
            if (wanted.Value < l) hi = TemperatureOfSaturation(p) * (1 - 1e-12); else lo = TemperatureOfSaturation(p, dew: true) * (1 + 1e-12);
        }
        double t = Root(z => wanted.Of(AtTP(z, p)) - wanted.Value, lo, hi, what);
        return AtTP(t, p);
    }

    private FluidState FromT(double t, (double Value, Func<FluidState, double> Of) wanted, string what)
    {
        double pressure = 1e-3, top = 50 * Pc;
        if (t < Tc)
        {
            double l = wanted.Of(AtTX(t, 0)), g = wanted.Of(AtTX(t, 1));
            if (wanted.Value >= l && wanted.Value <= g) return AtTX(t, (wanted.Value - l) / (g - l));
            if (wanted.Value > g) top = Saturation(t * 1.8, dew: true).P * Psia * (1 - 1e-12); else pressure = PressureOfSaturation(t);
        }
        return AtTP(t, Math.Exp(Root(z => wanted.Of(AtTP(t, Math.Exp(z))) - wanted.Value, Math.Log(pressure), Math.Log(top), what)));
    }

    private double Root(Func<double, double> f, double lo, double hi, string what)
    {
        double a = f(lo), b = f(hi);
        if (a == 0) return lo;
        if (b == 0) return hi;
        if (!(a * b < 0)) throw new ArgumentOutOfRangeException(null, $"{Name}: no state with {what}.");
        for (int i = 0; i < 200 && hi - lo > 1e-13 * Math.Abs(hi); i++)
        {
            double mid = i % 3 == 2 ? 0.5 * (lo + hi) : lo - a * (hi - lo) / (b - a);         // false position, with a bisection now and then
            if (!(mid > lo && mid < hi)) mid = 0.5 * (lo + hi);
            double c = f(mid);
            if (c == 0) return mid;
            if (a * c < 0) { hi = mid; b = c; a *= 0.5; } else { lo = mid; a = c; b *= 0.5; }
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Viscosity (Pa·s) and conductivity (W/m-K), which these files give as functions of temperature.</summary>
    public double Transport(in FluidState st, bool viscosity)
    {
        double t = st.T;
        string what = viscosity ? "viscosity" : "conductivity";
        double Of((double Low, double High, double[] C) range, bool liquid)
        {
            if (range.Low < -1 || range.C.All(c => c == 0)) throw new NotSupportedException($"The file of {Name} has no {what} of the {(liquid ? "liquid" : "vapor")}.");
            if (range.High > range.Low && (t < range.Low || t > range.High)) PropertyNotes.Add($"{Name}: the {what} is used at {t:F1} K, outside its range of {range.Low} to {range.High} K.");
            return range.C[0] + t * (range.C[1] + t * (range.C[2] + t * range.C[3]));
        }
        double Gas() => viscosity ? 1e-12 * Of(_gasViscosity, false) : Of(_gasConductivity, false);
        double Liquid() => viscosity ? 1e-6 * Of(_liquidViscosity, true) : Of(_liquidConductivity, true);
        return st.Quality <= 0 ? Liquid() : st.Quality >= 1 ? Gas() : Liquid() + st.Quality * (Gas() - Liquid());
    }
}
