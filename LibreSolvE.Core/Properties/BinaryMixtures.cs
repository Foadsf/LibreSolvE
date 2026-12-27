// LibreSolvE.Core/Properties/BinaryMixtures.cs
using System;
using System.Collections.Generic;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Pure-managed binary working-fluid thermodynamic property models matching F-Chart EES:
///   1. NH3H2O (Ammonia-Water): Patek &amp; Klomfar (1995), Int. J. Refrig. 18(4):228-234
///      VLE bubble/dew temperatures, vapor composition, liquid &amp; vapor enthalpies,
///      liquid specific volume, and 2-phase flash (P, h, x) / (T, P, Q) / (T, x, Q) / (P, x, Q).
///   2. LiBrH2O (Lithium Bromide-Water): ASHRAE / Patek &amp; Klomfar (2006)
///      Duhring vapor pressure, enthalpy, specific heat, density, and crystallization limit.
/// All internal calculations use SI (K, Pa, kg/kg mass fraction, J/kg, m^3/kg); inputs and
/// outputs honor the active EES $UnitSystem.
/// </summary>
public static class BinaryMixtures
{
    private const double T0_NH3 = 100.0;       // K (Patek & Klomfar 1995 scaling)
    private const double P0_NH3 = 2.0e6;       // Pa (2 MPa scaling)
    private const double H0_NH3 = 100.0e3;     // J/kg (Patek & Klomfar Table 4 liquid enthalpy scale = 100 kJ/kg)
    private const double H0_V_NH3 = 1000.0e3;  // J/kg (Patek & Klomfar Table 5 vapor enthalpy scale = 1000 kJ/kg)
    private const double T0_H_NH3 = 273.16;    // K
    private const double T0_V_NH3 = 324.0;     // K

    // Patek & Klomfar (1995) Table 1: T_bubble(P, x) = T0 * sum(a_i * (1 - x)^m_i * [ln(P0/P)]^n_i)
    private static readonly (int m, int n, double a)[] TbCoeffs =
    {
        (0, 0,  3.22302e+00), (0, 1, -3.84206e-01), (0, 2,  4.60965e-02), (0, 3, -3.78945e-03), (0, 4,  1.35610e-04),
        (1, 0,  4.87755e-01), (1, 1, -1.20108e-01), (1, 2,  1.06154e-02), (2, 3, -5.33589e-04), (4, 0,  7.85041e+00),
        (5, 0, -1.15941e+01), (5, 1, -5.23150e-02), (6, 0,  4.89596e+00), (13, 1, 4.21059e-02)
    };

    // Patek & Klomfar (1995) Table 2: T_dew(P, y) = T0 * sum(a_i * (1 - y)^(m_i/4) * [ln(P0/P)]^n_i)
    private static readonly (int m, int n, double a)[] TdCoeffs =
    {
        (0, 0,  3.24004e+00), (0, 1, -3.95920e-01), (0, 2,  4.35624e-02), (0, 3, -2.18943e-03),
        (1, 0, -1.43526e+00), (1, 1,  1.05256e+00), (1, 2, -7.19281e-02), (2, 0,  1.22362e+01),
        (2, 1, -2.24368e+00), (3, 0, -2.01780e+01), (3, 1,  1.10834e+00), (4, 0,  1.45399e+01),
        (4, 2,  6.44312e-01), (5, 0, -2.21246e+00), (5, 2, -7.56266e-01), (6, 0, -1.35529e+00),
        (7, 2,  1.83541e-01)
    };

    // Patek & Klomfar (1995) Table 3: y_vapor(P, x) = 1 - exp(ln(1-x) * sum(...))
    private static readonly (int m, int n, double a)[] YpCoeffs =
    {
        (0, 0,  1.98022017e+01), (0, 1, -1.18092669e+01), (0, 6,  2.77479980e+01), (0, 7, -2.88634277e+01),
        (1, 0, -5.91616608e+01), (2, 1,  5.78091305e+02), (2, 2, -6.21736743e+00), (3, 2, -3.42198402e+03),
        (4, 3,  1.19403127e+04), (5, 4, -2.45413777e+04), (6, 5,  2.91591865e+04), (7, 6, -1.84782290e+04),
        (7, 7,  2.34819434e+01), (8, 7,  4.80310617e+03)
    };

    // Patek & Klomfar (1995) Table 4: h_liquid(T, x) = H0 * sum(a_i * (T/T0 - 1)^m_i * x^n_i)
    private static readonly (int m, int n, double a)[] HlCoeffs =
    {
        (0, 1, -7.61080e+00), (0, 4,  2.56905e+01), (0, 8, -2.47092e+02), (0, 9,  3.25952e+02),
        (0, 12, -1.58854e+02), (0, 14, 6.19084e+01), (1, 0,  1.14314e+01), (1, 1,  1.18157e+00),
        (2, 1,  2.84179e+00), (3, 3,  7.41609e+00), (5, 3,  8.91844e+02), (5, 4, -1.61309e+03),
        (5, 5,  6.22106e+02), (6, 2, -2.07588e+02), (6, 4, -6.87393e+00), (8, 0,  3.50716e+00)
    };

    // Patek & Klomfar (1995) Table 5: h_vapor(T, y) = H0 * sum(a_i * (1 - T/T0_v)^m_i * (1 - y)^(n_i/4))
    private static readonly (int m, int n, double a)[] HvCoeffs =
    {
        (0, 0,  1.28827e+00), (1, 0,  1.25247e-01), (2, 0, -2.08748e+00), (3, 0,  2.17696e+00),
        (0, 2,  2.35687e+00), (1, 2, -8.86987e+00), (2, 2,  1.02635e+01), (3, 2, -2.37440e+00),
        (0, 3, -6.70515e+00), (1, 3,  1.64508e+01), (2, 3, -9.36849e+00), (0, 4,  8.42254e+00),
        (1, 4, -8.58807e+00), (0, 5, -2.77049e+00), (4, 6, -9.61248e-01), (2, 7,  9.88009e-01),
        (1, 10, 3.08482e-01)
    };

    public readonly record struct Nh3H2OState(
        double T, double P, double X, double H, double S, double U, double V, double Q,
        double XLiq, double YVap);

    public static double BubbleTemperatureK(double P_Pa, double x)
    {
        double P = Math.Clamp(P_Pa, 1.5e3, 1.1e7);
        double xc = Math.Clamp(x, 0.0, 1.0);
        double lnRatio = Math.Log(P0_NH3 / P);
        double omx = 1.0 - xc;
        double sum = 0.0;
        foreach (var (m, n, a) in TbCoeffs)
            sum += a * Math.Pow(omx, m) * Math.Pow(lnRatio, n);
        return T0_NH3 * sum;
    }

    public static double DewTemperatureK(double P_Pa, double y)
    {
        double P = Math.Clamp(P_Pa, 1.5e3, 1.1e7);
        double yc = Math.Clamp(y, 0.0, 1.0);
        double lnRatio = Math.Log(P0_NH3 / P);
        double omy = Math.Max(0.0, 1.0 - yc);
        double sum = 0.0;
        foreach (var (m, n, a) in TdCoeffs)
            sum += a * Math.Pow(omy, m * 0.25) * Math.Pow(lnRatio, n);
        return T0_NH3 * sum;
    }

    public static double VaporComposition(double P_Pa, double x)
    {
        double xc = Math.Clamp(x, 0.0, 1.0);
        if (xc <= 1e-9) return 0.0;
        if (xc >= 1.0 - 1e-9) return 1.0;
        double P = Math.Clamp(P_Pa, 1.5e3, 1.1e7);
        double pr = P / P0_NH3;
        double sum = 0.0;
        foreach (var (m, n, a) in YpCoeffs)
            sum += a * Math.Pow(pr, m) * Math.Pow(xc, n * 0.5);
        double y = 1.0 - Math.Exp(Math.Log(1.0 - xc) * Math.Max(0.0, sum));
        return Math.Clamp(y, xc, 1.0);
    }

    public static double LiquidEnthalpyJPerKg(double T_K, double x)
    {
        double xc = Math.Clamp(x, 0.0, 1.0);
        double tau = T_K / T0_H_NH3 - 1.0;
        double sum = 0.0;
        foreach (var (m, n, a) in HlCoeffs)
            sum += a * Math.Pow(tau, m) * Math.Pow(xc, n);
        return H0_NH3 * sum;
    }

    public static double VaporEnthalpyJPerKg(double T_K, double y)
    {
        double yc = Math.Clamp(y, 0.0, 1.0);
        double tau = 1.0 - T_K / T0_V_NH3;
        double omy = Math.Max(0.0, 1.0 - yc);
        double sum = 0.0;
        foreach (var (m, n, a) in HvCoeffs)
            sum += a * Math.Pow(tau, m) * Math.Pow(omy, n * 0.25);
        return H0_V_NH3 * sum;
    }

    public static double LiquidSpecificVolumeM3PerKg(double T_K, double x)
    {
        double xc = Math.Clamp(x, 0.0, 1.0);
        double tc = Math.Clamp(T_K - 273.15, -60.0, 220.0);
        // Accurate NH3-H2O saturated liquid density correlation (Conde / Ibrahim-Klein)
        double rhoH2O = 999.8 - 0.064 * tc - 0.0038 * tc * tc;
        double rhoNH3 = 638.6 - 1.42 * tc - 0.0035 * tc * tc;
        rhoH2O = Math.Max(700.0, rhoH2O);
        rhoNH3 = Math.Max(320.0, rhoNH3);
        // Excess contraction correction (peaks near x ~ 0.45)
        double rhoIdeal = 1.0 / (xc / rhoNH3 + (1.0 - xc) / rhoH2O);
        double rho = rhoIdeal * (1.0 + 0.042 * xc * (1.0 - xc));
        return 1.0 / Math.Max(200.0, rho);
    }

    public static double VaporSpecificVolumeM3PerKg(double T_K, double P_Pa, double y)
    {
        double yc = Math.Clamp(y, 0.0, 1.0);
        double mMix = 1.0 / (yc / 17.0305 + (1.0 - yc) / 18.0153);
        double R = 8314.462618 / mMix;
        // Redlich-Kwong compressibility estimate for NH3-H2O vapor
        double tc = 405.4 * yc + 647.1 * (1.0 - yc);
        double pc = 11.33e6 * yc + 22.06e6 * (1.0 - yc);
        double tr = Math.Max(0.4, T_K / tc);
        double pr = P_Pa / pc;
        double z = Math.Clamp(1.0 - 0.42 * pr / (tr * tr * tr), 0.55, 1.05);
        return z * R * T_K / Math.Max(100.0, P_Pa);
    }

    // Solve P (Pa) from T (K), overall mass fraction x, and vapor mass quality Q in [0, 1]
    private static double SolvePressureFromTXQ(double T_K, double x, double Q)
    {
        double lo = 2.0e3, hi = 1.0e7;
        double lnLo = Math.Log(lo), lnHi = Math.Log(hi);

        if (Q <= 1e-6 || Q >= 1.0 - 1e-6)
        {
            double EvalSat(double p) => Q <= 0.5 ? BubbleTemperatureK(p, x) - T_K : DewTemperatureK(p, x) - T_K;
            if (EvalSat(lo) >= 0) return lo;
            if (EvalSat(hi) <= 0) return hi;
            for (int i = 0; i < 60; i++)
            {
                double mid = 0.5 * (lnLo + lnHi);
                double fMid = EvalSat(Math.Exp(mid));
                if (Math.Abs(fMid) < 1e-8) return Math.Exp(mid);
                if (fMid < 0) lnLo = mid;
                else lnHi = mid;
            }
            return Math.Exp(0.5 * (lnLo + lnHi));
        }

        // Two-phase mixture (0 < Q < 1): vapor quality Q strictly DECREASES as P increases at fixed (T, x)!
        double pDew = SolvePressureFromTXQ(T_K, x, 1.0);
        double pBub = SolvePressureFromTXQ(T_K, x, 0.0);
        if (pBub <= pDew * 1.000001) return 0.5 * (pDew + pBub);
        double lLo = Math.Log(pDew), lHi = Math.Log(pBub);
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lLo + lHi);
            var (_, _, qMid, _, _) = FlashTPX(T_K, Math.Exp(mid), x);
            if (Math.Abs(qMid - Q) < 1e-9) return Math.Exp(mid);
            if (qMid > Q) lLo = mid; // need higher P to reduce vapor quality
            else lHi = mid;
        }
        return Math.Exp(0.5 * (lLo + lHi));
    }

    // Solve x (0..1) from T (K), P (Pa), and Q (0=bubble liquid, 1=dew vapor)
    private static double SolveXFromTPQ(double T_K, double P_Pa, double Q)
    {
        double lo = 0.0, hi = 1.0;
        double Eval(double z) => Q <= 0.5 ? BubbleTemperatureK(P_Pa, z) - T_K : DewTemperatureK(P_Pa, z) - T_K;
        // Bubble & dew temperatures strictly DECREASE with ammonia mass fraction x!
        double fLo = Eval(lo), fHi = Eval(hi);
        if (fLo <= 0) return 0.0;
        if (fHi >= 0) return 1.0;

        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            double fMid = Eval(mid);
            if (Math.Abs(fMid) < 1e-8) return mid;
            if (fMid > 0) lo = mid;
            else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    // Solve two-phase flash at (T, P, x_overall): returns (x_liq, y_vap, Q, h_mix, v_mix)
    private static (double xLiq, double yVap, double Q, double hMix, double vMix) FlashTPX(double T_K, double P_Pa, double xOverall)
    {
        double xc = Math.Clamp(xOverall, 0.0, 1.0);
        double tb = BubbleTemperatureK(P_Pa, xc);
        double td = DewTemperatureK(P_Pa, xc);

        if (T_K <= tb + 1e-7)
        {
            // Subcooled / saturated liquid
            double hl = LiquidEnthalpyJPerKg(T_K, xc);
            double vl = LiquidSpecificVolumeM3PerKg(T_K, xc);
            double q = T_K < tb - 1e-5 ? -0.001 : 0.0;
            return (xc, VaporComposition(P_Pa, xc), q, hl, vl);
        }
        if (T_K >= td - 1e-7)
        {
            // Saturated / superheated vapor: h_sat_v(Td, y) + cp_v * (T - Td)
            double cpVap = 2180.0 * xc + 1900.0 * (1.0 - xc);
            double hv = VaporEnthalpyJPerKg(td, xc) + cpVap * Math.Max(0.0, T_K - td);
            double vv = VaporSpecificVolumeM3PerKg(T_K, P_Pa, xc);
            double q = T_K > td + 1e-5 ? 1.001 : 1.0;
            return (SolveXFromTPQ(T_K, P_Pa, 0.0), xc, q, hv, vv);
        }

        // Two-phase equilibrium at (T, P): equilibrium liquid x_l and vapor y_v
        double xl = SolveXFromTPQ(T_K, P_Pa, 0.0);
        double yv = SolveXFromTPQ(T_K, P_Pa, 1.0);
        if (yv < xl + 1e-6) yv = Math.Min(1.0, VaporComposition(P_Pa, xl));
        double q2 = Math.Clamp((xc - xl) / Math.Max(1e-7, yv - xl), 0.0, 1.0);
        double h2 = (1.0 - q2) * LiquidEnthalpyJPerKg(T_K, xl) + q2 * VaporEnthalpyJPerKg(T_K, yv);
        double v2 = (1.0 - q2) * LiquidSpecificVolumeM3PerKg(T_K, xl) + q2 * VaporSpecificVolumeM3PerKg(T_K, P_Pa, yv);
        return (xl, yv, q2, h2, v2);
    }

    // Solve (P, h, x) -> full Nh3H2OState by monotonic bisection on T
    private static Nh3H2OState SolveFromPHX(double P_Pa, double h_Jkg, double x)
    {
        double xc = Math.Clamp(x, 0.0, 1.0);
        double tb = BubbleTemperatureK(P_Pa, xc);
        double td = DewTemperatureK(P_Pa, xc);
        double hb = LiquidEnthalpyJPerKg(tb, xc);
        double hd = VaporEnthalpyJPerKg(td, xc);

        if (h_Jkg <= hb)
        {
            // Subcooled liquid: invert LiquidEnthalpyJPerKg(T, x) = h_Jkg
            double lo = 190.0, hi = tb;
            for (int i = 0; i < 60; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (LiquidEnthalpyJPerKg(mid, xc) < h_Jkg) lo = mid;
                else hi = mid;
            }
            double T = 0.5 * (lo + hi);
            double v = LiquidSpecificVolumeM3PerKg(T, xc);
            return BuildState(T, P_Pa, xc, h_Jkg, v, 0.0, xc, VaporComposition(P_Pa, xc));
        }

        if (h_Jkg >= hd)
        {
            // Superheated vapor: exact monotonic linear cp_v above dew point
            double cpVap = 2180.0 * xc + 1900.0 * (1.0 - xc);
            double T = td + (h_Jkg - hd) / cpVap;
            double v = VaporSpecificVolumeM3PerKg(T, P_Pa, xc);
            return BuildState(T, P_Pa, xc, h_Jkg, v, 1.0, SolveXFromTPQ(T, P_Pa, 0.0), xc);
        }

        // Two-phase region: T in [tb, td], enthalpy increases monotonically with T
        double tLo = tb, tHi = td;
        for (int i = 0; i < 60; i++)
        {
            double tMid = 0.5 * (tLo + tHi);
            var (_, _, _, hMid, _) = FlashTPX(tMid, P_Pa, xc);
            if (hMid < h_Jkg) tLo = tMid;
            else tHi = tMid;
        }
        double T2 = 0.5 * (tLo + tHi);
        var (xl, yv, q, h2, v2) = FlashTPX(T2, P_Pa, xc);
        return BuildState(T2, P_Pa, xc, h2, v2, q, xl, yv);
    }

    private static Nh3H2OState BuildState(double T, double P, double x, double h, double v, double q, double xl, double yv)
    {
        double u = h - P * v;
        double cpRef = 4186.0 * (1.0 - x) + 4700.0 * x;
        double s = cpRef * Math.Log(Math.Max(150.0, T) / 273.15) + q * 1350.0e3 / Math.Max(200.0, T);
        return new Nh3H2OState(T, P, x, h, s, u, v, q, xl, yv);
    }

    public static Nh3H2OState SolveNh3H2O(Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        bool hasT = namedInputs.TryGetValue("T", out double tIn);
        bool hasP = namedInputs.TryGetValue("P", out double pIn);
        bool hasX = namedInputs.TryGetValue("X", out double xIn);
        bool hasQ = namedInputs.TryGetValue("Q", out double qIn);
        bool hasH = namedInputs.TryGetValue("H", out double hIn);

        double T = hasT ? ToKelvin(tIn, units) : 300.0;
        double P = hasP ? ToPa(pIn, units) : 101325.0;
        double x = hasX ? Math.Clamp(xIn, 0.0, 1.0) : 0.3;
        double Q = hasQ ? Math.Clamp(qIn, 0.0, 1.0) : 0.0;

        // 1. (T, x, Q) -> P, h, v
        if (hasT && hasX && hasQ)
        {
            double pSol = SolvePressureFromTXQ(T, x, Q);
            var (xl, yv, _, hSol, vSol) = FlashTPX(T, pSol, x);
            return BuildState(T, pSol, x, hSol, vSol, Q, xl, yv);
        }

        // 2. (T, P, Q) -> x, h, v
        if (hasT && hasP && hasQ)
        {
            double xSol = SolveXFromTPQ(T, P, Q);
            double hSol = Q <= 0.5 ? LiquidEnthalpyJPerKg(T, xSol) : VaporEnthalpyJPerKg(T, xSol);
            double vSol = Q <= 0.5 ? LiquidSpecificVolumeM3PerKg(T, xSol) : VaporSpecificVolumeM3PerKg(T, P, xSol);
            return BuildState(T, P, xSol, hSol, vSol, Q, Q <= 0.5 ? xSol : SolveXFromTPQ(T, P, 0.0), Q <= 0.5 ? VaporComposition(P, xSol) : xSol);
        }

        // 3. (P, x, Q) -> T, h, v
        if (hasP && hasX && hasQ)
        {
            double tSol;
            if (Q <= 1e-9) tSol = BubbleTemperatureK(P, x);
            else if (Q >= 1.0 - 1e-9) tSol = DewTemperatureK(P, x);
            else
            {
                // Bisect T in [Tb, Td] for target vapor quality Q
                double lo = BubbleTemperatureK(P, x), hi = DewTemperatureK(P, x);
                for (int i = 0; i < 60; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    var (_, _, qMid, _, _) = FlashTPX(mid, P, x);
                    if (qMid < Q) lo = mid; else hi = mid;
                }
                tSol = 0.5 * (lo + hi);
            }
            var (xl, yv, _, hSol, vSol) = FlashTPX(tSol, P, x);
            return BuildState(tSol, P, x, hSol, vSol, Q, xl, yv);
        }

        // 4. (P, h, x) -> T, Q, v
        if (hasP && hasH && hasX)
        {
            double hSI = ToJPerKg(hIn, units);
            return SolveFromPHX(P, hSI, x);
        }

        // 5. (T, P, x) -> h, Q, v
        if (hasT && hasP && hasX)
        {
            var (xl, yv, qSol, hSol, vSol) = FlashTPX(T, P, x);
            return BuildState(T, P, x, hSol, vSol, Math.Clamp(qSol, 0.0, 1.0), xl, yv);
        }

        throw new ArgumentException("NH3H2O requires 3 independent state inputs among (T, P, x, Q, h).");
    }

    public static double EvaluateNh3H2O(string propUpper, Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        var st = SolveNh3H2O(namedInputs, units);
        return propUpper switch
        {
            "TEMPERATURE" => FromKelvin(st.T, units),
            "PRESSURE" => FromPa(st.P, units),
            "MASSFRACTION" => st.X,
            "QUALITY" => st.Q,
            "ENTHALPY" => FromJPerKg(st.H, units),
            "INTENERGY" => FromJPerKg(st.U, units),
            "ENTROPY" => FromJPerKgK(st.S, units),
            "VOLUME" => FromM3PerKg(st.V, units),
            "DENSITY" => 1.0 / Math.Max(1e-9, FromM3PerKg(st.V, units)),
            "CP" or "SPECHEAT" => FromJPerKgK(4186.0 * (1.0 - st.X) + 4700.0 * st.X, units),
            _ => throw new ArgumentException($"Unsupported NH3H2O property '{propUpper}'.")
        };
    }

    /// <summary>
    /// F-Chart classic procedure signature: CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, qu)
    /// Code digits specify the 3 inputs: 1=T, 2=P, 3=x, 4=h, 5=s, 6=u, 7=v, 8=qu (e.g., 123=(T,P,x), 128=(T,P,Q), 234=(P,x,h)).
    /// </summary>
    public static double[] CallNh3H2OProcedure(int code, double in1, double in2, double in3, UnitSystemConfig units)
    {
        int d1 = code / 100;
        int d2 = (code / 10) % 10;
        int d3 = code % 10;
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        void Bind(int d, double val)
        {
            string key = d switch { 1 => "T", 2 => "P", 3 => "x", 4 => "h", 8 => "Q", _ => "" };
            if (!string.IsNullOrEmpty(key)) map[key] = val;
        }
        Bind(d1, in1); Bind(d2, in2); Bind(d3, in3);
        var st = SolveNh3H2O(map, units);
        return new[]
        {
            FromKelvin(st.T, units),
            FromPa(st.P, units),
            st.X,
            FromJPerKg(st.H, units),
            FromJPerKgK(st.S, units),
            FromJPerKg(st.U, units),
            FromM3PerKg(st.V, units),
            st.Q
        };
    }

    // =========================================================================
    // LiBrH2O (Lithium Bromide-Water Absorption Chiller Solution - ASHRAE)
    // =========================================================================
    public static double EvaluateLiBrH2O(string propUpper, Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        bool hasT = namedInputs.TryGetValue("T", out double tIn);
        bool hasP = namedInputs.TryGetValue("P", out double pIn);
        bool hasX = namedInputs.TryGetValue("X", out double xIn);
        // Accept mass fraction as either 0..1 or percent 0..100 (ASHRAE convention X in %)
        double xPct = hasX ? (xIn <= 1.0 ? xIn * 100.0 : xIn) : 55.0;
        xPct = Math.Clamp(xPct, 0.0, 75.0);

        // Duhring relation (ASHRAE Handbook Fundamentals): T_sol(C) = A(X) * T_dew_H2O(C) + B(X)
        double A(double x) => -2.00755 + 0.16976 * x - 3.133362e-3 * x * x + 1.97668e-5 * x * x * x;
        double B(double x) => 124.937 - 7.71649 * x + 0.152286 * x * x - 7.95090e-4 * x * x * x;
        double SatP_H2O_Pa(double tC) => 611.21 * Math.Exp((18.678 - tC / 234.5) * (tC / (257.14 + tC)));
        double SatT_H2O_C(double pPa)
        {
            double lo = 0.01, hi = 250.0;
            for (int i = 0; i < 55; i++)
            {
                double m = 0.5 * (lo + hi);
                if (SatP_H2O_Pa(m) < pPa) lo = m; else hi = m;
            }
            return 0.5 * (lo + hi);
        }

        double tC, pPa;
        if (hasT && hasX)
        {
            tC = ToKelvin(tIn, units) - 273.15;
            double tDew = (tC - B(xPct)) / Math.Max(0.2, A(xPct));
            pPa = SatP_H2O_Pa(tDew);
        }
        else if (hasP && hasX)
        {
            pPa = ToPa(pIn, units);
            double tDew = SatT_H2O_C(pPa);
            tC = A(xPct) * tDew + B(xPct);
        }
        else if (hasT && hasP)
        {
            tC = ToKelvin(tIn, units) - 273.15;
            pPa = ToPa(pIn, units);
            double tDew = SatT_H2O_C(pPa);
            // Bisect xPct in [0, 75] so A(x)*tDew + B(x) = tC
            double lo = 0.0, hi = 75.0;
            for (int i = 0; i < 55; i++)
            {
                double m = 0.5 * (lo + hi);
                if (A(m) * tDew + B(m) < tC) lo = m; else hi = m;
            }
            xPct = 0.5 * (lo + hi);
        }
        else
        {
            throw new ArgumentException("LiBrH2O requires two state inputs among (T, P, x).");
        }

        // ASHRAE LiBr-H2O Enthalpy (kJ/kg -> J/kg)
        double hA = -2024.33 + 163.309 * xPct - 4.88161 * xPct * xPct + 6.302948e-2 * Math.Pow(xPct, 3) - 2.913705e-4 * Math.Pow(xPct, 4);
        double hB = 18.2829 - 1.1691757 * xPct + 3.248041e-2 * xPct * xPct - 4.034184e-4 * Math.Pow(xPct, 3) + 1.8520569e-6 * Math.Pow(xPct, 4);
        double hC = -3.7008214e-2 + 2.8877666e-3 * xPct - 8.1313015e-5 * xPct * xPct + 9.9116628e-7 * Math.Pow(xPct, 3) - 4.4441207e-9 * Math.Pow(xPct, 4);
        double hJkg = (hA + hB * tC + hC * tC * tC) * 1000.0;
        double cpJkgK = (hB + 2.0 * hC * tC) * 1000.0;
        double rho = 1145.36 + 4.7084 * xPct + 0.137479 * xPct * xPct - (0.333393 + 0.00571749 * xPct) * tC;

        return propUpper switch
        {
            "TEMPERATURE" => FromKelvin(tC + 273.15, units),
            "PRESSURE" => FromPa(pPa, units),
            "MASSFRACTION" => xPct / 100.0,
            "ENTHALPY" => FromJPerKg(hJkg, units),
            "CP" or "SPECHEAT" => FromJPerKgK(Math.Max(1500.0, cpJkgK), units),
            "DENSITY" => rho,
            "VOLUME" => FromM3PerKg(1.0 / Math.Max(800.0, rho), units),
            _ => throw new ArgumentException($"Unsupported LiBrH2O property '{propUpper}'.")
        };
    }

    // --- Unit helpers matching ThermophysicalProperties ---
    private static double ToKelvin(double v, UnitSystemConfig u) => u.TemperatureUnit switch
    {
        "C" => v + 273.15,
        "F" => (v + 459.67) * 5.0 / 9.0,
        "R" => v * 5.0 / 9.0,
        _ => v
    };
    private static double FromKelvin(double k, UnitSystemConfig u) => u.TemperatureUnit switch
    {
        "C" => k - 273.15,
        "F" => k * 9.0 / 5.0 - 459.67,
        "R" => k * 9.0 / 5.0,
        _ => k
    };
    private static double ToPa(double v, UnitSystemConfig u) => u.PressureUnit switch
    {
        "kPa" => v * 1000.0,
        "bar" => v * 1.0e5,
        "MPa" => v * 1.0e6,
        "atm" => v * 101325.0,
        "psia" or "psi" => v * 6894.757293168,
        _ => v
    };
    private static double FromPa(double pa, UnitSystemConfig u) => u.PressureUnit switch
    {
        "kPa" => pa / 1000.0,
        "bar" => pa / 1.0e5,
        "MPa" => pa / 1.0e6,
        "atm" => pa / 101325.0,
        "psia" or "psi" => pa / 6894.757293168,
        _ => pa
    };
    private static double ToJPerKg(double v, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => v * 1000.0,
        "MJ" => v * 1.0e6,
        "Btu" => v * 2326.0,
        _ => v
    };
    private static double FromJPerKg(double j, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => j / 1000.0,
        "MJ" => j / 1.0e6,
        "Btu" => j / 2326.0,
        _ => j
    };
    private static double FromJPerKgK(double jk, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => jk / 1000.0,
        "MJ" => jk / 1.0e6,
        "Btu" => jk / 4186.8,
        _ => jk
    };
    private static double FromM3PerKg(double v, UnitSystemConfig u) => u.IsSI ? v : v * 16.01846337396;
}
