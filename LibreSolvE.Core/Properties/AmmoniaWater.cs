// LibreSolvE.Core/Properties/AmmoniaWater.cs
// Ammonia-water mixture: Gibbs-energy formulation of Ziegler & Trepp (1984) with the coefficients of
// Ibrahim & Klein, "Thermodynamic Properties of Ammonia-Water Mixtures", ASHRAE Trans. 99 (1993),
// the same formulation as EES's NH3H2O procedure. All of h, s, u and v derive from one g(T,P,x),
// so they are mutually consistent, and phase equilibrium is equality of chemical potentials.
using System;
using System.Collections.Generic;
using System.Linq;

namespace LibreSolvE.Core.Properties;

/// <summary>T [K], P [bar], X = ammonia mass fraction, energies per kg [kJ], V [m^3/kg], Q = vapour mass fraction
/// (-0.001 subcooled, 1.001 superheated, as in EES).</summary>
public readonly record struct AmmoniaWaterState(double T, double P, double X, double H, double S, double U, double V, double Q);

public static class AmmoniaWater
{
    private const double R = 8.314, TB = 100.0, PB = 10.0, Mn = 17.03, Mw = 18.02;
    private const double Subcooled = -0.001, Superheated = 1.001;
    private const double TMin = 200.0, TMax = 600.0, PMin = 1e-3, PMax = 200.0;

    private sealed record Component(double[] A, double[] B, double[] C, double[] D, double HL, double HG, double SL, double SG, double T0, double P0);

    private static readonly Component Nh3 = new(
        new[] { 3.971423e-2, -1.790557e-5, -1.308905e-2, 3.752836e-3 }, new[] { 16.34519, -6.508119, 1.448937 },
        new[] { -1.049377e-2, -8.288224, -664.7257, -3045.352 }, new[] { 3.673647, 9.989629e-2, 3.617622e-2 },
        4.878573, 26.468873, 1.644773, 8.339026, 3.2252, 2.0);

    private static readonly Component H2O = new(
        new[] { 2.748796e-2, -1.016665e-5, -4.452025e-3, 8.389246e-4 }, new[] { 12.14557, -1.898065, 0.2911966 },
        new[] { 2.136131e-2, -31.69291, -46346.11, 0.0 }, new[] { 4.019170, -5.175550e-2, 1.951939e-2 },
        21.821141, 60.965058, 5.733498, 13.453430, 5.0705, 3.0);

    private static readonly double[] E =
    {
        -41.733398, 0.02414, 6.702285, -0.011475, 63.608967, -62.490768, 1.761064, 0.008626,
        0.387983, -0.004772, -4.648107, 0.836376, -3.553627, 0.000904, 24.361723, -20.736547
    };

    // Reduced Gibbs energy g and its derivatives with respect to reduced T and P.
    private readonly record struct Gibbs(double G, double GT, double GP);

    private static Gibbs Liquid(Component c, double t, double p)
    {
        double[] a = c.A, b = c.B;
        double dh = b[0] * (t - c.T0) + b[1] / 2 * (t * t - c.T0 * c.T0) + b[2] / 3 * (t * t * t - c.T0 * c.T0 * c.T0);
        double s = c.SL + b[0] * Math.Log(t / c.T0) + b[1] * (t - c.T0) + b[2] / 2 * (t * t - c.T0 * c.T0);
        double v0 = a[0] + a[2] * t + a[3] * t * t, dp = p - c.P0;
        return new Gibbs(c.HL + dh - t * s + v0 * dp + a[1] / 2 * (p * p - c.P0 * c.P0),
            -s + (a[2] + 2 * a[3] * t) * dp, v0 + a[1] * p);
    }

    private static Gibbs Vapor(Component c, double t, double p)
    {
        double[] k = c.C, d = c.D;
        double t0 = c.T0, p0 = c.P0;
        double dh = d[0] * (t - t0) + d[1] / 2 * (t * t - t0 * t0) + d[2] / 3 * (t * t * t - t0 * t0 * t0);
        double s = c.SG + d[0] * Math.Log(t / t0) + d[1] * (t - t0) + d[2] / 2 * (t * t - t0 * t0);
        double t3 = t * t * t, t11 = Math.Pow(t, 11), t04 = Math.Pow(t0, 4), t011 = Math.Pow(t0, 11), t012 = t011 * t0;
        double p3 = p * p * p, p03 = p0 * p0 * p0, lnP = Math.Log(p / p0);
        return new Gibbs(
            c.HG + dh - t * s + t * lnP + k[0] * (p - p0)
                + k[1] * (p / t3 - 4 * p0 * t0 / t04 + 3 * p0 * t / t04)
                + k[2] * (p / t11 - 12 * p0 / t011 + 11 * p0 * t / t012)
                + k[3] / 3 * (p3 / t11 - 12 * p03 / t011 + 11 * p03 * t / t012),
            -s + lnP + 3 * k[1] * (p0 / t04 - p / (t3 * t)) + 11 * k[2] * (p0 / t012 - p / (t11 * t)) + 11 * k[3] / 3 * (p03 / t012 - p3 / (t11 * t)),
            t / p + k[0] + k[1] / t3 + k[2] / t11 + k[3] * p * p / t11);
    }

    /// <summary>Excess Gibbs energy of the liquid at ammonia mole fraction z, with its z-derivative.</summary>
    private static (Gibbs G, double Gz) Excess(double z, double t, double p)
    {
        double f1 = E[0] + E[1] * p + (E[2] + E[3] * p) * t + E[4] / t + E[5] / (t * t);
        double f2 = E[6] + E[7] * p + (E[8] + E[9] * p) * t + E[10] / t + E[11] / (t * t);
        double f3 = E[12] + E[13] * p + E[14] / t + E[15] / (t * t);
        double y = 2 * z - 1, w = z * (1 - z), t2 = t * t, t3 = t2 * t;
        double sum = f1 + f2 * y + f3 * y * y;
        double sumT = E[2] + E[3] * p - E[4] / t2 - 2 * E[5] / t3 + y * (E[8] + E[9] * p - E[10] / t2 - 2 * E[11] / t3) + y * y * (-E[14] / t2 - 2 * E[15] / t3);
        double sumP = E[1] + E[3] * t + y * (E[7] + E[9] * t) + y * y * E[13];
        return (new Gibbs(sum * w, sumT * w, sumP * w), sum * -y + w * (2 * f2 + 4 * f3 * y));
    }

    private static double MoleFraction(double x) => x / Mn / (x / Mn + (1 - x) / Mw);
    private static double MassFraction(double z) => z * Mn / (z * Mn + (1 - z) * Mw);
    private static double XLnX(double z) => z > 0 ? z * Math.Log(z) : 0;

    private static AmmoniaWaterState SinglePhase(bool vapor, double T, double P, double x, double q)
    {
        double t = T / TB, p = P / PB, z = MoleFraction(x), m = z * Mn + (1 - z) * Mw;
        Gibbs a = vapor ? Vapor(Nh3, t, p) : Liquid(Nh3, t, p), b = vapor ? Vapor(H2O, t, p) : Liquid(H2O, t, p);
        double mix = XLnX(z) + XLnX(1 - z);
        double g = z * a.G + (1 - z) * b.G + t * mix, gT = z * a.GT + (1 - z) * b.GT + mix, gP = z * a.GP + (1 - z) * b.GP;
        if (!vapor)
        {
            var (e, _) = Excess(z, t, p);
            g += e.G; gT += e.GT; gP += e.GP;
        }
        double h = g - t * gT;
        if (vapor) h += z * VaporTerm(t, p);
        h *= R * TB / m;
        double s = -gT * R / m, v = gP * R * TB / (PB * 100) / m;
        return new AmmoniaWaterState(T, P, x, h, s, h - 100 * P * v, v, q);
    }

    /// <summary>
    /// EES's procedure has 6 where the Gibbs energy gives 4 in one term of the enthalpy of ammonia vapour, which makes it 6 kJ/kg larger at
    /// low pressure. It is followed here, so that a model gives the same answer in both programs.
    /// </summary>
    private static double VaporTerm(double t, double p)
        => 2 * Nh3.C[3] * (p * p * p / Math.Pow(t, 11) - Nh3.P0 * Nh3.P0 * Nh3.P0 / Math.Pow(Nh3.T0, 11));

    /// <summary>Vapour mole fractions (NH3, H2O) in equilibrium with liquid z. They sum to 1 exactly at the bubble point.</summary>
    private static (double Nh3, double H2O) EquilibriumVapor(double z, double t, double p)
    {
        var (e, ez) = Excess(z, t, p);
        return (z * Math.Exp((Liquid(Nh3, t, p).G - Vapor(Nh3, t, p).G + e.G + (1 - z) * ez) / t),
            (1 - z) * Math.Exp((Liquid(H2O, t, p).G - Vapor(H2O, t, p).G + e.G - z * ez) / t));
    }

    private static double Bisect(Func<double, double> f, double lo, double hi, string what)
    {
        double fl = f(lo), fh = f(hi);
        if (fl == 0) return lo;
        if (fh == 0) return hi;
        if (!(fl * fh < 0)) throw new ArgumentException($"NH3H2O: no state with the given {what} in the range of the property data.");
        for (int i = 0; i < 100 && hi - lo > 1e-13 * Math.Max(1.0, Math.Abs(hi)); i++)
        {
            double mid = 0.5 * (lo + hi), fm = f(mid);
            if (fm == 0) return mid;
            if (fm > 0 == fl > 0) { lo = mid; fl = fm; } else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    public static double BubbleTemperature(double P, double x)
    {
        double z = MoleFraction(x);
        double Excess1(double T) { var (a, b) = EquilibriumVapor(z, T / TB, P / PB); return a + b - 1; }
        // March up to the first sign change: far above saturation the liquid equation is unphysical.
        const double step = 5;
        for (double lo = TMin; lo < TMax; lo += step)
            if (Excess1(lo) <= 0 && Excess1(lo + step) > 0) return Bisect(Excess1, lo, lo + step, "P and x");
        throw new ArgumentException($"NH3H2O: no bubble temperature at P={P} bar, x={x} in the range of the property data.");
    }

    private static double SolveLogPressure(Func<double, double> f, double lo, double hi, string what)
        => Math.Exp(Bisect(lp => f(Math.Exp(lp)), Math.Log(lo), Math.Log(hi), what));

    public static double BubblePressure(double T, double x)
    {
        double z = MoleFraction(x);
        double Excess1(double P) { var (a, b) = EquilibriumVapor(z, T / TB, P / PB); return a + b - 1; }
        // March up to the first sign change: far above saturation the vapour equation is unphysical.
        for (double lo = 1e-6; lo < PMax; lo *= 1.3)
            if (Excess1(lo) > 0 && Excess1(lo * 1.3) <= 0) return SolveLogPressure(Excess1, lo, lo * 1.3, "T and x");
        throw new ArgumentException($"NH3H2O: no bubble pressure at T={T} K, x={x} in the range of the property data.");
    }

    public static double DewPressure(double T, double x)
    {
        // Not up to the pressure of pure ammonia, which has none above its critical temperature.
        double pw = BubblePressure(T, 0), pb = BubblePressure(T, x);
        if (x <= 0 || x >= 1) return pb;
        return SolveLogPressure(P => (Equilibrium(T, P)?.Vapor ?? (P > Math.Sqrt(pw * pb) ? 1.0 : 0.0)) - x, pw, pb, "T and x");
    }

    /// <summary>
    /// Whether even pure ammonia is liquid. Far above the saturation pressure the vapour equation gives a volume below the liquid's, or a
    /// negative one, and then a Gibbs energy that is too low; it says nothing there.
    /// </summary>
    private static bool AllLiquid(double t, double p)
    {
        if (t >= 4.055) return false;
        Gibbs vapor = Vapor(Nh3, t, p), liquid = Liquid(Nh3, t, p);
        return vapor.GP <= liquid.GP || vapor.G >= liquid.G;
    }

    /// <summary>Equilibrium liquid and vapour mass fractions at T and P, or null when only one phase exists at any x.</summary>
    public static (double Liquid, double Vapor)? Equilibrium(double T, double P)
    {
        double t = T / TB, p = P / PB;
        double Excess1(double zz) { var (a, b) = EquilibriumVapor(zz, t, p); return a + b - 1; }
        if (AllLiquid(t, p) || Excess1(0) >= 0) return null;
        double hi = 1;
        if (Excess1(1) <= 0)
        {
            // Above ammonia's critical temperature the liquid equation bends back near pure ammonia: look for the first crossing.
            for (hi = 0.02; hi < 1 && Excess1(hi) <= 0; hi += 0.02) { }
            if (hi >= 1) return null;
        }
        double z = Bisect(Excess1, 0, hi, "T and P");
        return (MassFraction(z), MassFraction(EquilibriumVapor(z, t, p).Nh3));
    }

    public static double DewTemperature(double P, double x)
    {
        double tn = BubbleTemperature(P, x), tw = BubbleTemperature(P, 0);
        if (x <= 0 || x >= 1) return tn;
        double margin = 1e-9 * (tw - tn);
        return Bisect(T => (Equilibrium(T, P)?.Vapor ?? (T < 0.5 * (tn + tw) ? 1.0 : 0.0)) - x, tn + margin, tw - margin, "P and x");
    }

    public static AmmoniaWaterState FromTPX(double T, double P, double x)
    {
        var eq = Equilibrium(T, P);
        if (eq == null)
        {
            // Water boils at T above P, so everything is vapour; otherwise even pure ammonia is liquid.
            var (_, water) = EquilibriumVapor(0, T / TB, P / PB);
            bool vapor = !AllLiquid(T / TB, P / PB) && water >= 1;
            return SinglePhase(vapor, T, P, x, vapor ? Superheated : Subcooled);
        }
        var (xl, xv) = eq.Value;
        if (x < xl) return SinglePhase(false, T, P, x, Subcooled);
        if (x > xv) return SinglePhase(true, T, P, x, Superheated);
        return TwoPhase(T, P, xl, xv, (x - xl) / (xv - xl));
    }

    private static AmmoniaWaterState TwoPhase(double T, double P, double xl, double xv, double q)
    {
        var l = SinglePhase(false, T, P, xl, 0);
        var v = SinglePhase(true, T, P, xv, 1);
        double Mix(double a, double b) => a + q * (b - a);
        return new AmmoniaWaterState(T, P, Mix(xl, xv), Mix(l.H, v.H), Mix(l.S, v.S), Mix(l.U, v.U), Mix(l.V, v.V), q);
    }

    /// <summary>
    /// State from any two of T, P, x (keys 1, 2, 3) plus one more of T, P, x, h, s, u, v, Q (keys 1..8),
    /// the digit codes of EES's CALL NH3H2O.
    /// </summary>
    public static AmmoniaWaterState Solve(IReadOnlyDictionary<int, double> known)
    {
        bool hasT = known.TryGetValue(1, out double T), hasP = known.TryGetValue(2, out double P), hasX = known.TryGetValue(3, out double x);
        if (hasX && (x < 0 || x > 1)) throw new ArgumentException($"NH3H2O: ammonia mass fraction {x} is outside 0..1.");
        if (known.Count == 3 && known.TryGetValue(8, out double quality) && hasT != hasP && !hasX) return Saturated(hasT ? T : null, P, Math.Clamp(quality, 0, 1), known);
        if (known.Count != 3 || (hasT ? 1 : 0) + (hasP ? 1 : 0) + (hasX ? 1 : 0) < 2)
            throw new ArgumentException("NH3H2O needs three different inputs, of which at least two are T, P or x.");
        if (hasT && hasP && hasX) return FromTPX(T, P, x);

        int key = 0;
        foreach (int k in known.Keys) if (k > 3) key = k;
        double target = known[key];
        double Property(AmmoniaWaterState st) => Value(st, key);

        if (key == 8)
        {
            double q = Math.Clamp(target, 0, 1);
            if (hasT && hasP)
            {
                var eq = Equilibrium(T, P) ?? throw new ArgumentException($"NH3H2O: no liquid-vapour equilibrium at T={T} K, P={P} bar.");
                return TwoPhase(T, P, eq.Liquid, eq.Vapor, q);
            }
            if (hasP)
            {
                double tb = BubbleTemperature(P, x), td = DewTemperature(P, x);
                if (q <= 0) return SinglePhase(false, tb, P, x, 0);
                if (q >= 1) return SinglePhase(true, td, P, x, 1);
                return FromTPX(Bisect(tt => Math.Clamp(FromTPX(tt, P, x).Q, 0, 1) - q, tb, td, "P, x and Q"), P, x) with { Q = q };
            }
            double pBub = BubblePressure(T, x), pDew = DewPressure(T, x);
            if (q <= 0) return SinglePhase(false, T, pBub, x, 0);
            if (q >= 1) return SinglePhase(true, T, pDew, x, 1);
            return FromTPX(T, Bisect(pp => Math.Clamp(FromTPX(T, pp, x).Q, 0, 1) - q, pDew, pBub, "T, x and Q"), x) with { Q = q };
        }
        if (hasP && hasX) return FromTPX(Bisect(tt => Property(FromTPX(tt, P, x)) - target, TMin, TMax, "P, x and energy or volume"), P, x);
        if (hasT && hasX) return FromTPX(T, SolveLogPressure(pp => Property(FromTPX(T, pp, x)) - target, PMin, PMax, "T, x and energy or volume"), x);
        // The enthalpy of mixing makes h, s and u fall and rise again with the composition: the first that fits, going up from pure water.
        for (int i = 0; i < 50; i++)
        {
            double a = i / 50.0, b = (i + 1) / 50.0;
            if ((Property(FromTPX(T, P, a)) - target) * (Property(FromTPX(T, P, b)) - target) <= 0) return FromTPX(T, P, Bisect(xx => Property(FromTPX(T, P, xx)) - target, a, b, "T, P and energy or volume"));
        }
        throw new ArgumentException("NH3H2O: no state with the given T, P and energy or volume in the range of the property data.");
    }

    private static double Value(AmmoniaWaterState st, int key)
        => key switch { 4 => st.H, 5 => st.S, 6 => st.U, 7 => st.V, 8 => st.Q, _ => throw new ArgumentException($"NH3H2O: unknown input code {key}.") };

    /// <summary>A saturated state from T or P, the vapour fraction and h, s, u or v. The composition follows; going up from pure water, the first that fits.</summary>
    private static AmmoniaWaterState Saturated(double? T, double P, double q, IReadOnlyDictionary<int, double> known)
    {
        int key = known.Keys.Single(k => k is not (1 or 2 or 8));
        double target = known[key];
        AmmoniaWaterState? At(double other)
        {
            var (t, p) = T is { } given ? (given, Math.Exp(other)) : (other, P);
            return Equilibrium(t, p) is { } eq ? TwoPhase(t, p, eq.Liquid, eq.Vapor, q) : null;
        }
        // From the boiling point of water up in pressure, or down in temperature, as long as there are two phases.
        double water = T is { } fixedT ? Math.Log(BubblePressure(fixedT, 0)) : BubbleTemperature(P, 0);
        double step = T != null ? 0.05 : -1.5;
        double? before = null;
        double last = 0;
        for (double at = water + 1e-7 * step; T != null ? at < Math.Log(PMax) : at > TMin; at += step)
        {
            if (At(at) is not { } state) { if (before != null) break; continue; }
            double miss = Value(state, key) - target;
            if (before is { } b && b * miss <= 0)
            {
                double found = Bisect(o => Value(At(o)!.Value, key) - target, Math.Min(last, at), Math.Max(last, at), "quality");
                return At(found)!.Value;
            }
            (before, last) = (miss, at);
        }
        throw new ArgumentException($"NH3H2O: no saturated state with quality {q:G4} has the given {(T != null ? "T" : "P")} and property {key}.");
    }

    /// <summary>CALL NH3H2O(code, in1, in2, in3 : T, P, x, h, s, u, v, Qu). Always K, bar and kJ/kg, whatever the unit system, as in EES.</summary>
    public static double[] CallProcedure(int code, double in1, double in2, double in3)
    {
        int d1 = code / 100, d2 = code / 10 % 10, d3 = code % 10;
        if (d1 == d2 || d2 == d3 || d1 == d3) throw new ArgumentException($"NH3H2O: code {code} must name three different inputs.");
        var s = Solve(new Dictionary<int, double> { [d1] = in1, [d2] = in2, [d3] = in3 });
        return new[] { s.T, s.P, s.X, s.H, s.S, s.U, s.V, s.Q };
    }
}
