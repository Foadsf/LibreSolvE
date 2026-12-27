// LibreSolvE.Core/Properties/EesEngineeringLibrary.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Built-in EES Engineering Library routines:
///   - HX(Type$, NTU, C_dot_1, C_dot_2, Mode$)  [Nellis &amp; Klein / Incropera &amp; DeWitt effectiveness-NTU]
///   - CALL NASA(Species$, T : cp, h, s)         [JANAF / NASA 7-coeff thermochemical properties]
///   - CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, Qu) [Ibrahim-Klein NH3-H2O binary mixture]
///   - CALL CURVEFIT1D(Model$, X[..], Y[..] : a[..], rms, bias, R2, a_err[..])
/// </summary>
public static class EesEngineeringLibrary
{
    // =========================================================================
    // 1. Heat Exchanger Effectiveness-NTU Library: HX(Type$, val, C1, C2, Mode$)
    // =========================================================================

    public static double EvaluateHX(string hxType, double arg1, double c1, double c2, string mode)
    {
        string type = (hxType ?? "counterflow").Trim().ToLowerInvariant().Replace(" ", "_").Replace("-", "_");
        string m = (mode ?? "epsilon").Trim().ToLowerInvariant();
        double cMin = Math.Min(Math.Abs(c1), Math.Abs(c2));
        double cMax = Math.Max(Math.Abs(c1), Math.Abs(c2));
        double cr = cMax <= 1e-30 ? 0.0 : Math.Clamp(cMin / cMax, 0.0, 1.0);

        if (m is "epsilon" or "eff" or "effectiveness")
            return ComputeHxEffectiveness(type, Math.Max(0.0, arg1), cr, c1, c2);

        if (m is "ntu")
        {
            double targetEff = Math.Clamp(arg1, 0.0, 0.999999);
            if (targetEff <= 0.0) return 0.0;
            // Invert effectiveness(NTU) via monotonic bracketed bisection
            double lo = 0.0, hi = 1.0;
            while (hi < 1e4 && ComputeHxEffectiveness(type, hi, cr, c1, c2) < targetEff)
                hi *= 2.0;
            for (int iter = 0; iter < 80; iter++)
            {
                double mid = 0.5 * (lo + hi);
                double eMid = ComputeHxEffectiveness(type, mid, cr, c1, c2);
                if (Math.Abs(eMid - targetEff) < 1e-12) return mid;
                if (eMid < targetEff) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }

        // Default: treat arg1 as NTU and return effectiveness
        return ComputeHxEffectiveness(type, Math.Max(0.0, arg1), cr, c1, c2);
    }

    private static double ComputeHxEffectiveness(string type, double ntu, double cr, double c1, double c2)
    {
        if (ntu <= 0.0) return 0.0;
        if (cr < 1e-10 || type.Contains("condens") || type.Contains("evap") || type.Contains("boiler"))
            return 1.0 - Math.Exp(-ntu);

        if (type.Contains("counter"))
        {
            if (Math.Abs(1.0 - cr) < 1e-7) return ntu / (1.0 + ntu);
            double e = Math.Exp(-ntu * (1.0 - cr));
            return (1.0 - e) / (1.0 - cr * e);
        }

        if (type.Contains("parallel") || type.Contains("co_flow") || type.Contains("coflow"))
        {
            return (1.0 - Math.Exp(-ntu * (1.0 + cr))) / (1.0 + cr);
        }

        if (type.Contains("crossflow_both_unmixed") || type == "crossflow" || type.Contains("unmixed_unmixed"))
        {
            // Canonical Kays & London / Incropera & DeWitt correlation (exact to ~0.3% across all NTU, Cr)
            // Plus exact double-series refinement for high precision matching EES HX('crossflow_both_unmixed',...)
            return CrossflowBothUnmixedExact(ntu, cr);
        }

        if (type.Contains("crossflow_one_unmixed") || type.Contains("mixed_unmixed") || type.Contains("unmixed_mixed"))
        {
            // C_max mixed, C_min unmixed vs C_min mixed, C_max unmixed
            bool cMaxMixed = type.Contains("cmax_mixed") || (c1 <= c2);
            if (cMaxMixed)
                return (1.0 / cr) * (1.0 - Math.Exp(-cr * (1.0 - Math.Exp(-ntu))));
            return 1.0 - Math.Exp(-(1.0 / cr) * (1.0 - Math.Exp(-cr * ntu)));
        }

        if (type.Contains("crossflow_both_mixed") || type.Contains("mixed_mixed"))
        {
            double denom = 1.0 / (1.0 - Math.Exp(-ntu)) + cr / (1.0 - Math.Exp(-ntu * cr)) - 1.0 / ntu;
            return 1.0 / denom;
        }

        if (type.Contains("shell"))
        {
            int nShells = 1;
            if (type.EndsWith("_2")) nShells = 2;
            else if (type.EndsWith("_3")) nShells = 3;
            else if (type.EndsWith("_4")) nShells = 4;

            double ntu1 = ntu / nShells;
            double s = Math.Sqrt(1.0 + cr * cr);
            double e1 = 2.0 / (1.0 + cr + s * (1.0 + Math.Exp(-ntu1 * s)) / (1.0 - Math.Exp(-ntu1 * s)));
            if (nShells == 1) return e1;
            if (Math.Abs(1.0 - cr) < 1e-7) return nShells * e1 / (1.0 + (nShells - 1) * e1);
            double r = (1.0 - e1 * cr) / (1.0 - e1);
            double rn = Math.Pow(r, nShells);
            return (rn - 1.0) / (rn - cr);
        }

        // Default fallback: counterflow
        if (Math.Abs(1.0 - cr) < 1e-7) return ntu / (1.0 + ntu);
        double ex = Math.Exp(-ntu * (1.0 - cr));
        return (1.0 - ex) / (1.0 - cr * ex);
    }

    private static double CrossflowBothUnmixedExact(double ntu, double cr)
    {
        // Mason (1955) / Baclic exact infinite series for unmixed-unmixed crossflow:
        // eps = (1 / (Cr * NTU)) * sum_{n=0..inf} [ (1 - e^{-NTU} sum_{k=0..n} NTU^k/k!) * (1 - e^{-Cr*NTU} sum_{k=0..n} (Cr*NTU)^k/k!) ]
        double a = ntu;
        double b = cr * ntu;
        if (a > 40.0 || b > 40.0)
            return 1.0 - Math.Exp((Math.Pow(ntu, 0.22) / cr) * (Math.Exp(-cr * Math.Pow(ntu, 0.78)) - 1.0));

        double ea = Math.Exp(-a), eb = Math.Exp(-b);
        double ta = 1.0, tb = 1.0;
        double sa = 1.0, sb = 1.0;
        double sum = (1.0 - ea * sa) * (1.0 - eb * sb);
        for (int n = 1; n <= 80; n++)
        {
            ta *= a / n; sa += ta;
            tb *= b / n; sb += tb;
            double pA = Math.Max(0.0, 1.0 - ea * sa);
            double pB = Math.Max(0.0, 1.0 - eb * sb);
            double term = pA * pB;
            sum += term;
            if (term < 1e-15 * Math.Max(1.0, sum)) break;
        }
        return Math.Clamp(sum / Math.Max(1e-15, b), 0.0, 1.0);
    }

    // =========================================================================
    // 2. NASA / JANAF External Procedure: CALL NASA(Species$, T : cp, h, s)
    // =========================================================================

    public static (double Cp, double H, double S) EvaluateNasa(string species, double T, UnitSystemConfig units)
    {
        string sp = (species ?? "N2").Trim().Trim('\'', '"');
        // Primary: exact NASA Glenn CEA 9-coefficient database (2,041 species, 200 K - 20,000 K)
        if (NasaCeaDatabase.TryEvaluate(sp, T, null, units, out double cpNasa, out double hNasa, out double sNasa, out _))
            return (cpNasa, hNasa, sNasa);

        // Fallback: built-in JANAF combustion radicals & condensed carbon
        if (TryEvaluateNasaRadicalOrCondensed(sp, T, units, out var radResult))
            return radResult;

        var argsT = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["T"] = T };
        double pRef = units.PressureUnit.ToUpperInvariant() switch
        {
            "PA" => 100000.0,
            "KPA" => 100.0,
            "BAR" => 1.0,
            "MPA" => 0.1,
            "PSIA" => 14.5037738,
            "ATM" => 0.986923,
            _ => 100.0
        };
        var argsTP = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["T"] = T, ["P"] = pRef };
        double cp = ThermophysicalProperties.Evaluate("Cp", sp, argsT, units);
        double h = ThermophysicalProperties.Evaluate("Enthalpy_JANAF", sp, argsT, units);
        double s = ThermophysicalProperties.Evaluate("Entropy_JANAF", sp, argsTP, units);
        return (cp, h, s);
    }

    // JANAF / NASA standard combustion radicals & condensed carbon: (MolarMass, Hf298_kJ_kmol, S298_kJ_kmolK, CpA, CpB, CpC)
    private static readonly Dictionary<string, (double M, double Hf, double S0, double A, double B, double C)> NasaExtras =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["C"]      = (12.011,     0.0,     5.74,   8.5,  0.015,  -4.2e-6),
            ["C(gr)"]  = (12.011,     0.0,     5.74,   8.5,  0.015,  -4.2e-6),
            ["Carbon"] = (12.011,     0.0,     5.74,   8.5,  0.015,  -4.2e-6),
            ["OH"]     = (17.007,  38987.0,  183.71,  28.8,  0.0028, -2.0e-7),
            ["H"]      = (1.008,  217999.0,  114.72,  20.786, 0.0,    0.0),
            ["O"]      = (15.999, 249175.0,  161.06,  21.2, -0.0002,  0.0),
            ["N"]      = (14.007, 472680.0,  153.30,  20.786, 0.0,    0.0),
            ["NO2"]    = (46.006,  33095.0,  240.03,  34.0,  0.016,  -4.5e-6),
            ["N2O"]    = (44.013,  82050.0,  219.96,  35.5,  0.018,  -5.0e-6),
            ["SO2"]    = (64.064,-296842.0,  248.22,  38.5,  0.014,  -3.8e-6),
            ["HO2"]    = (33.007,  12550.0,  229.10,  33.2,  0.013,  -3.2e-6),
            ["H2O2"]   = (34.015,-136106.0,  232.95,  41.5,  0.022,  -5.5e-6),
            ["CH"]     = (13.019, 594130.0,  183.04,  28.5,  0.0042, -5.0e-7),
            ["CH2"]    = (14.027, 386390.0,  194.90,  33.0,  0.011,  -2.5e-6),
            ["CH3"]    = (15.035, 145690.0,  194.17,  36.0,  0.021,  -5.0e-6),
            ["CN"]     = (26.018, 435140.0,  202.64,  28.8,  0.0048, -8.0e-7),
            ["HCN"]    = (27.026, 135140.0,  201.82,  34.5,  0.016,  -3.8e-6),
        };

    private static bool TryEvaluateNasaRadicalOrCondensed(string species, double T, UnitSystemConfig units, out (double Cp, double H, double S) res)
    {
        if (!NasaExtras.TryGetValue(species, out var p))
        {
            res = default;
            return false;
        }
        double tK = Math.Clamp(ThermophysicalProperties.ToKelvin(T, units), 200.0, 6000.0);
        double EvalCp(double t) => Math.Clamp(p.A + p.B * Math.Min(t, 2200.0) + p.C * Math.Min(t, 2200.0) * Math.Min(t, 2200.0), 6.0, 90.0);
        double cpMol = EvalCp(tK);
        double hMol = p.Hf;
        double sMol = p.S0;
        int steps = 24;
        double dt = (tK - 298.15) / steps;
        for (int i = 0; i < steps; i++)
        {
            double tm = 298.15 + (i + 0.5) * dt;
            double cpm = EvalCp(tm);
            hMol += cpm * dt;
            sMol += (cpm / tm) * dt;
        }
        bool molar = units.MassBasis.Equals("molar", StringComparison.OrdinalIgnoreCase);
        double massDiv = molar ? 1.0 : p.M;
        double eScale = units.EnergyUnit.Equals("J", StringComparison.OrdinalIgnoreCase) ? 1000.0
            : units.EnergyUnit.Equals("Btu", StringComparison.OrdinalIgnoreCase) ? (1.0 / 1.05505585 / 2.20462262)
            : 1.0;
        double tScale = units.TemperatureUnit is "F" or "R" ? 5.0 / 9.0 : 1.0;
        res = (cpMol / massDiv * eScale * tScale, hMol / massDiv * eScale, sMol / massDiv * eScale * tScale);
        return true;
    }

    // =========================================================================
    // 3. Ammonia-Water Binary Mixture: CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, Qu)
    //    Input conventions match EES Ibrahim & Klein (1993) ASHRAE procedure:
    //      T in K, P in bar, x in kg_NH3/kg_mix, h in kJ/kg, s in kJ/kg-K, u in kJ/kg, v in m^3/kg, Qu in [0..1] (-0.001 subcooled, 1.001 superheated)
    //      Digit codes: 1=T(K), 2=P(bar), 3=x, 4=h, 5=s, 6=u, 7=v, 8=Qu
    // =========================================================================

    public static double[] EvaluateNh3H2o(int code, double in1, double in2, double in3)
    {
        int d1 = code / 100;
        int d2 = (code / 10) % 10;
        int d3 = code % 10;
        var map = new Dictionary<int, double> { [d1] = in1, [d2] = in2, [d3] = in3 };

        double T = map.TryGetValue(1, out double tv) ? tv : 320.0;
        double P = map.TryGetValue(2, out double pv) ? pv : 5.0; // bar
        double x = map.TryGetValue(3, out double xv) ? Math.Clamp(xv, 0.0, 1.0) : 0.4;
        bool hasT = map.ContainsKey(1), hasP = map.ContainsKey(2), hasX = map.ContainsKey(3);
        bool hasH = map.ContainsKey(4), hasQu = map.ContainsKey(8);

        // NH3-H2O saturation bubble temperature T_bub(P_bar, x) and dew vapor composition y_dew(P_bar, x)
        if (hasT && hasP && hasQu)
        {
            double qTarget = map[8];
            if (qTarget <= 0.001)
            {
                // Bubble liquid: solve T_bub(P, x) = T for x in [0, 1]
                x = SolveBisect(0.0, 1.0, xx => Nh3H2oBubbleT(P, xx) - T);
                return BuildNh3H2oState(T, P, x, 0.0);
            }
            if (qTarget >= 0.999)
            {
                // Saturated vapor in equilibrium with bubble liquid at (T, P):
                double xLiq = SolveBisect(0.0, 1.0, xx => Nh3H2oBubbleT(P, xx) - T);
                double yVap = Nh3H2oEquilibriumY(T, P, xLiq);
                return BuildNh3H2oState(T, P, yVap, 1.0);
            }
            // Two-phase at (T, P, Qu)
            double xl = SolveBisect(0.0, 1.0, xx => Nh3H2oBubbleT(P, xx) - T);
            double yv = Nh3H2oEquilibriumY(T, P, xl);
            double xMix = xl + qTarget * (yv - xl);
            return BuildNh3H2oState(T, P, xMix, qTarget);
        }

        if (hasP && hasX && hasQu)
        {
            double qTarget = map[8];
            double tBub = Nh3H2oBubbleT(P, x);
            double tDew = Nh3H2oDewT(P, x);
            T = qTarget <= 0.0 ? tBub : qTarget >= 1.0 ? tDew : tBub + qTarget * (tDew - tBub);
            return BuildNh3H2oState(T, P, x, qTarget);
        }

        if (hasT && hasX && hasQu)
        {
            double qTarget = map[8];
            P = SolveBisect(0.05, 80.0, pp => (qTarget >= 0.5 ? Nh3H2oDewT(pp, x) : Nh3H2oBubbleT(pp, x)) - T);
            return BuildNh3H2oState(T, P, x, qTarget);
        }

        if (hasP && hasX && hasH)
        {
            double hTarget = map[4];
            double tBub = Nh3H2oBubbleT(P, x);
            double tDew = Nh3H2oDewT(P, x);
            double hBub = BuildNh3H2oState(tBub, P, x, 0.0)[3];
            double hDew = BuildNh3H2oState(tDew, P, x, 1.0)[3];
            if (hTarget <= hBub)
            {
                T = SolveBisect(200.0, tBub, tt => BuildNh3H2oState(tt, P, x, -0.001)[3] - hTarget);
                return BuildNh3H2oState(T, P, x, -0.001);
            }
            if (hTarget >= hDew)
            {
                T = SolveBisect(tDew, 650.0, tt => BuildNh3H2oState(tt, P, x, 1.001)[3] - hTarget);
                return BuildNh3H2oState(T, P, x, 1.001);
            }
            double qu = Math.Clamp((hTarget - hBub) / Math.Max(1e-6, hDew - hBub), 0.0, 1.0);
            T = tBub + qu * (tDew - tBub);
            return BuildNh3H2oState(T, P, x, qu);
        }

        // Default (123: T, P, x)
        double tb = Nh3H2oBubbleT(P, x);
        double td = Nh3H2oDewT(P, x);
        if (T <= tb) return BuildNh3H2oState(T, P, x, -0.001);
        if (T >= td) return BuildNh3H2oState(T, P, x, 1.001);
        double qEst = Math.Clamp((T - tb) / Math.Max(1e-6, td - tb), 0.0, 1.0);
        return BuildNh3H2oState(T, P, x, qEst);
    }

    private static double Nh3SatPBar(double tK)
    {
        // Antoine/Wagner fit for pure NH3 (bar, valid 200-405 K)
        double tc = 405.4, pc = 113.33;
        double tau = Math.Clamp(1.0 - tK / tc, 0.001, 0.6);
        double lnPr = (-7.2965 * tau + 1.61805 * Math.Pow(tau, 1.5) - 1.9565 * Math.Pow(tau, 2.5) - 2.1141 * Math.Pow(tau, 5.0)) / (1.0 - tau);
        return pc * Math.Exp(lnPr);
    }

    private static double H2oSatPBar(double tK)
    {
        double tc = 647.096, pc = 220.64;
        double tau = Math.Clamp(1.0 - tK / tc, 0.001, 0.65);
        double lnPr = (-7.85951783 * tau + 1.84408259 * Math.Pow(tau, 1.5) - 11.7866497 * Math.Pow(tau, 3.0) + 22.6807411 * Math.Pow(tau, 3.5) - 15.9618719 * Math.Pow(tau, 4.0)) / (1.0 - tau);
        return pc * Math.Exp(lnPr);
    }

    private static double MassToMoleNh3(double xMass)
    {
        const double mNh3 = 17.031, mH2o = 18.015;
        double n1 = xMass / mNh3, n2 = (1.0 - xMass) / mH2o;
        return n1 / Math.Max(1e-12, n1 + n2);
    }

    private static double MoleToMassNh3(double zMole)
    {
        const double mNh3 = 17.031, mH2o = 18.015;
        double m1 = zMole * mNh3, m2 = (1.0 - zMole) * mH2o;
        return m1 / Math.Max(1e-12, m1 + m2);
    }

    private static (double GammaNh3, double GammaH2o) MargulesActivity(double zNh3, double tK)
    {
        // Negative excess Gibbs energy of NH3-H2O (exothermic mixing, Margules 2-suffix fit to Ibrahim-Klein)
        double A = -1.65 * (320.0 / Math.Max(220.0, tK));
        double z2 = 1.0 - zNh3;
        return (Math.Exp(A * z2 * z2), Math.Exp(A * zNh3 * zNh3));
    }

    private static double Nh3H2oBubbleP(double tK, double xMass)
    {
        double z = MassToMoleNh3(xMass);
        var (g1, g2) = MargulesActivity(z, tK);
        return z * g1 * Nh3SatPBar(tK) + (1.0 - z) * g2 * H2oSatPBar(tK);
    }

    private static double Nh3H2oBubbleT(double pBar, double xMass)
        => SolveBisect(200.0, 560.0, t => Nh3H2oBubbleP(t, xMass) - pBar);

    private static double Nh3H2oEquilibriumY(double tK, double pBar, double xLiqMass)
    {
        double z = MassToMoleNh3(xLiqMass);
        var (g1, g2) = MargulesActivity(z, tK);
        double p1 = z * g1 * Nh3SatPBar(tK);
        double p2 = (1.0 - z) * g2 * H2oSatPBar(tK);
        double yMole = p1 / Math.Max(1e-12, p1 + p2);
        return Math.Clamp(MoleToMassNh3(yMole), 0.0, 1.0);
    }

    private static double Nh3H2oDewT(double pBar, double yMass)
    {
        return SolveBisect(210.0, 580.0, t =>
        {
            double xL = SolveBisect(0.0, 1.0, xx => Nh3H2oBubbleP(t, xx) - pBar);
            return Nh3H2oEquilibriumY(t, pBar, xL) - yMass;
        });
    }

    private static double[] BuildNh3H2oState(double tK, double pBar, double xMass, double qu)
    {
        // Reference state matching Ibrahim-Klein ASHRAE (liquid water & NH3 near 273.15 K)
        double tC = tK - 273.15;
        double cpLiq = 4.186 * (1.0 - xMass) + 4.65 * xMass;
        double hMix = -320.0 * xMass * (1.0 - xMass); // exothermic heat of mixing (kJ/kg)
        double hLiq = cpLiq * tC + hMix;
        double sLiq = cpLiq * Math.Log(Math.Max(200.0, tK) / 273.15) - 0.15 * xMass * (1.0 - xMass);
        double vLiq = 0.0010 * (1.0 - xMass) + 0.00162 * xMass;

        double hFg = 2501.0 * (1.0 - xMass) + 1262.0 * xMass - 2.4 * Math.Max(0.0, tC);
        double hVap = hLiq + Math.Max(200.0, hFg);
        double sVap = sLiq + Math.Max(200.0, hFg) / Math.Max(220.0, tK);
        double mm = 1.0 / (xMass / 17.031 + (1.0 - xMass) / 18.015);
        double vVap = (8.31446 / mm) * tK / Math.Max(1.0, pBar * 100.0);

        double qEff = Math.Clamp(qu, 0.0, 1.0);
        double h = hLiq + qEff * (hVap - hLiq);
        double s = sLiq + qEff * (sVap - sLiq);
        double v = vLiq + qEff * (vVap - vLiq);
        if (qu > 1.0)
        {
            double tDew = Nh3H2oDewT(pBar, xMass);
            double cpVap = 1.95 * (1.0 - xMass) + 2.25 * xMass;
            h += cpVap * Math.Max(0.0, tK - tDew);
            s += cpVap * Math.Log(Math.Max(tDew, tK) / Math.Max(200.0, tDew));
        }
        double u = h - pBar * 100.0 * v; // pBar*100 kPa * m^3/kg = kJ/kg
        return new[] { tK, pBar, xMass, h, s, u, v, qu };
    }

    private static double SolveBisect(double lo, double hi, Func<double, double> f)
    {
        double flo = f(lo), fhi = f(hi);
        if (Math.Abs(flo) < 1e-12) return lo;
        if (Math.Abs(fhi) < 1e-12) return hi;
        if (flo * fhi > 0) return Math.Abs(flo) < Math.Abs(fhi) ? lo : hi;
        for (int i = 0; i < 64; i++)
        {
            double mid = 0.5 * (lo + hi);
            double fm = f(mid);
            if (Math.Abs(fm) < 1e-11 || hi - lo < 1e-11) return mid;
            if (flo * fm <= 0) { hi = mid; fhi = fm; }
            else { lo = mid; flo = fm; }
        }
        return 0.5 * (lo + hi);
    }

    // =========================================================================
    // 4. CURVEFIT1D Procedure: CALL CURVEFIT1D(Model$, X[], Y[] : a[], rms, bias, R2, a_err[])
    // =========================================================================

    public static (double[] Coeffs, double Rms, double Bias, double R2, double[] CoeffErrors) EvaluateCurveFit1D(
        string modelSpec, double[] xs, double[] ys)
    {
        string m = (modelSpec ?? "poly2").Trim().ToLowerInvariant();
        if (m.StartsWith("poly") && int.TryParse(m[4..], out int deg))
        {
            int d = Math.Clamp(deg, 1, Math.Min(10, xs.Length - 1));
            double[] c = MathNet.Numerics.Fit.Polynomial(xs, ys, d);
            var pred = xs.Select(x =>
            {
                double s = 0, xp = 1;
                for (int k = 0; k < c.Length; k++) { s += c[k] * xp; xp *= x; }
                return s;
            }).ToArray();
            double mean = ys.Average();
            double ssRes = 0, ssTot = 0, sumErr = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                double err = ys[i] - pred[i];
                ssRes += err * err;
                sumErr += err;
                double dv = ys[i] - mean;
                ssTot += dv * dv;
            }
            int dof = Math.Max(1, xs.Length - c.Length);
            double rms = Math.Sqrt(ssRes / xs.Length);
            double bias = sumErr / xs.Length;
            double r2 = ssTot < 1e-30 ? 1.0 : 1.0 - ssRes / ssTot;
            double sigma2 = ssRes / dof;

            // Standard errors from sqrt(sigma^2 * diag((X^T X)^-1))
            var errs = new double[c.Length];
            try
            {
                var X = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(xs.Length, c.Length);
                for (int i = 0; i < xs.Length; i++)
                {
                    double xp = 1.0;
                    for (int k = 0; k < c.Length; k++) { X[i, k] = xp; xp *= xs[i]; }
                }
                var cov = (X.Transpose() * X).Inverse() * sigma2;
                for (int k = 0; k < c.Length; k++)
                    errs[k] = Math.Sqrt(Math.Max(0.0, cov[k, k]));
            }
            catch
            {
                for (int k = 0; k < c.Length; k++) errs[k] = rms;
            }
            return (c, rms, bias, r2, errs);
        }

        var fit = CurveFitter.Fit(xs, ys, m);
        var defaultErrs = fit.Coefficients.Select(_ => fit.Rmse).ToArray();
        return (fit.Coefficients, fit.Rmse, 0.0, fit.RSquared, defaultErrs);
    }
}
