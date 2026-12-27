// LibreSolvE.Core/Properties/EesScientificDllParity.cs
// Clean-room pure-managed scientific parity implementations for standard engineering libraries:
//   1. GEN_EOS: Lee-Kesler (1975) 3-parameter corresponding-states EOS
//   2. Peng_Robinson: Peng-Robinson (1976) cubic EOS + Van der Waals mixing rules
//   3. LIBR / SSCLiBr / LiClH2O: Aqueous LiBr (Patek & Klomfar 2006 / ASHRAE) & LiCl (Conde 2004)
//   4. 3D Radiation View Factors: Howell analytical formulas (F3D_1..4, F3D_15, F3D71..77)
//      and deterministic cosine-weighted Monte Carlo ray-tracing (F3D_21MC, F3D_31MC, F3D_32MC)
using System;
using System.Collections.Generic;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

public static class EesScientificDllParity
{
    private const double RUniversal = 8.31446261815324; // kJ/(kmol*K) == J/(mol*K)

    // =========================================================================
    // 1. GEN_EOS: Lee-Kesler (1975) Corresponding-States EOS
    //    Reference: Lee & Kesler, AIChE Journal 21(3):510-527, 1975
    // =========================================================================

    private readonly record struct LkParams(
        double b1, double b2, double b3, double b4,
        double c1, double c2, double c3, double c4,
        double d1, double d2, double beta, double gamma);

    private static readonly LkParams LkSimple = new(
        0.1181193, 0.265728, 0.154790, 0.030323,
        0.0236744, 0.0186984, 0.0, 0.042724,
        0.155488e-4, 0.623689e-4, 0.65392, 0.060167);

    private static readonly LkParams LkRef = new(
        0.2026579, 0.331511, 0.027655, 0.203488,
        0.0313385, 0.0503618, 0.016901, 0.041577,
        0.48736e-4, 0.0740336e-4, 1.226, 0.03754);

    private const double OmegaRef = 0.3978;

    private static (double Z, double HDepOverRTc, double SDepOverR, double LnPhi) SolveLeeKeslerFluid(
        double tr, double pr, LkParams p)
    {
        tr = Math.Clamp(tr, 0.3, 10.0);
        pr = Math.Clamp(pr, 1e-5, 20.0);

        double B = p.b1 - p.b2 / tr - p.b3 / (tr * tr) - p.b4 / (tr * tr * tr);
        double C = p.c1 - p.c2 / tr + p.c3 / (tr * tr * tr);
        double D = p.d1 + p.d2 / tr;

        double EvalPr(double vr)
        {
            double invV = 1.0 / vr;
            double invV2 = invV * invV;
            double invV5 = invV2 * invV2 * invV;
            double gOverV2 = p.gamma * invV2;
            double z = 1.0 + B * invV + C * invV2 + D * invV5
                       + (p.c4 / (tr * tr * tr * vr * vr)) * (p.beta + gOverV2) * Math.Exp(-gOverV2);
            return z * tr / vr;
        }

        // Solve Pr(vr) = pr using safeguarded Newton/bisection across vapor & liquid branches
        double SolveBranch(double vrStart, double vrMin, double vrMax)
        {
            double vr = Math.Clamp(vrStart, vrMin, vrMax);
            for (int iter = 0; iter < 60; iter++)
            {
                double f = EvalPr(vr) - pr;
                if (Math.Abs(f) < 1e-11 * Math.Max(1.0, pr)) break;
                double dv = Math.Max(1e-7, vr * 1e-5);
                double df = (EvalPr(vr + dv) - EvalPr(vr - dv)) / (2.0 * dv);
                if (Math.Abs(df) < 1e-14) break;
                double step = Math.Clamp(f / df, -0.4 * vr, 0.4 * vr);
                vr = Math.Clamp(vr - step, vrMin, vrMax);
            }
            return vr;
        }

        double vrVap = SolveBranch(tr / pr, 0.12, Math.Max(100.0, 2.0 * tr / pr));
        double vrLiq = SolveBranch(0.18, 0.08, 0.65);

        double CalcLnPhi(double vr)
        {
            double invV = 1.0 / vr;
            double invV2 = invV * invV;
            double invV5 = invV2 * invV2 * invV;
            double gOverV2 = p.gamma * invV2;
            double z = pr * vr / tr;
            double E = (p.c4 / (2.0 * tr * tr * tr * p.gamma)) *
                       (p.beta + 1.0 - (p.beta + 1.0 + gOverV2) * Math.Exp(-gOverV2));
            return (z - 1.0) - Math.Log(Math.Max(1e-12, z)) + B * invV + C * invV2 / 2.0 + D * invV5 / 5.0 + E;
        }

        // Select thermodynamically stable phase (minimum Gibbs energy -> minimum ln(phi))
        double errVap = Math.Abs(EvalPr(vrVap) - pr);
        double errLiq = Math.Abs(EvalPr(vrLiq) - pr);
        double vrUse = vrVap;
        if (tr < 1.0 && errLiq < 1e-4 * Math.Max(1.0, pr))
        {
            if (errVap > 1e-4 * Math.Max(1.0, pr) || CalcLnPhi(vrLiq) < CalcLnPhi(vrVap))
                vrUse = vrLiq;
        }

        double Z = pr * vrUse / tr;
        double invVr = 1.0 / vrUse;
        double invVr2 = invVr * invVr;
        double invVr5 = invVr2 * invVr2 * invVr;
        double gV2 = p.gamma * invVr2;
        double ETerm = (p.c4 / (2.0 * tr * tr * tr * p.gamma)) *
                       (p.beta + 1.0 - (p.beta + 1.0 + gV2) * Math.Exp(-gV2));

        // Enthalpy departure: (h* - h)/(R*Tc) = -Tr * [ (Z-1) - (b2 + 2*b3/Tr + 3*b4/Tr^2)/(Tr*vr)
        //                                            - (c2 - 3*c3/Tr^2)/(2*Tr*vr^2) + d2/(5*Tr*vr^5) + 3*E ]
        double hDepOverRTc = -tr * (
            (Z - 1.0)
            - (p.b2 + 2.0 * p.b3 / tr + 3.0 * p.b4 / (tr * tr)) / (tr * vrUse)
            - (p.c2 - 3.0 * p.c3 / (tr * tr)) / (2.0 * tr * vrUse * vrUse)
            + p.d2 / (5.0 * tr * Math.Pow(vrUse, 5))
            + 3.0 * ETerm);

        // Entropy departure: (s* - s)/R = -ln(Z) + (b1 + b3/Tr^2 + 2*b4/Tr^3)/vr
        //                                 + (c1 - 2*c3/Tr^3)/(2*vr^2) + d1/(5*vr^5) - 2*E
        double sDepOverR = -Math.Log(Math.Max(1e-12, Z))
            + (p.b1 + p.b3 / (tr * tr) + 2.0 * p.b4 / (tr * tr * tr)) * invVr
            + (p.c1 - 2.0 * p.c3 / (tr * tr * tr)) * invVr2 / 2.0
            + p.d1 * invVr5 / 5.0
            - 2.0 * ETerm;

        double lnPhi = (Z - 1.0) - Math.Log(Math.Max(1e-12, Z))
            + B * invVr + C * invVr2 / 2.0 + D * invVr5 / 5.0 + ETerm;

        return (Z, hDepOverRTc, sDepOverR, lnPhi);
    }

    public static double CompressLeeKesler(double tr, double pr, double omega)
    {
        var s0 = SolveLeeKeslerFluid(tr, pr, LkSimple);
        var sr = SolveLeeKeslerFluid(tr, pr, LkRef);
        return s0.Z + (omega / OmegaRef) * (sr.Z - s0.Z);
    }

    public static double EnthDepLeeKesler(double tr, double pr, double omega)
    {
        var s0 = SolveLeeKeslerFluid(tr, pr, LkSimple);
        var sr = SolveLeeKeslerFluid(tr, pr, LkRef);
        return s0.HDepOverRTc + (omega / OmegaRef) * (sr.HDepOverRTc - s0.HDepOverRTc);
    }

    public static double EntrDepLeeKesler(double tr, double pr, double omega)
    {
        var s0 = SolveLeeKeslerFluid(tr, pr, LkSimple);
        var sr = SolveLeeKeslerFluid(tr, pr, LkRef);
        return s0.SDepOverR + (omega / OmegaRef) * (sr.SDepOverR - s0.SDepOverR);
    }

    public static double FugCoefLeeKesler(double tr, double pr, double omega)
    {
        var s0 = SolveLeeKeslerFluid(tr, pr, LkSimple);
        var sr = SolveLeeKeslerFluid(tr, pr, LkRef);
        double lnPhi = s0.LnPhi + (omega / OmegaRef) * (sr.LnPhi - s0.LnPhi);
        return Math.Exp(Math.Clamp(lnPhi, -40.0, 40.0));
    }

    // =========================================================================
    // 2. Peng-Robinson (1976) Cubic EOS Library
    // =========================================================================

    public static (double A, double B, double DaDt) PengRobinsonAB(double T, double Tc, double Pc, double omega)
    {
        // Expects T, Tc in K; Pc in Pa (or consistent pressure units with R = 8314.462618 Pa*m3/(kmol*K))
        const double R = 8314.46261815324;
        double kappa = omega <= 0.491
            ? 0.37464 + 1.54226 * omega - 0.26992 * omega * omega
            : 0.379642 + 1.48503 * omega - 0.164423 * omega * omega + 0.016666 * omega * omega * omega;
        double sqrtTr = Math.Sqrt(Math.Max(1e-6, T / Tc));
        double alpha = Math.Pow(1.0 + kappa * (1.0 - sqrtTr), 2);
        double a0 = 0.457235529 * R * R * Tc * Tc / Pc;
        double a = a0 * alpha;
        double b = 0.0777960739 * R * Tc / Pc;
        double daDt = -a0 * kappa * (1.0 + kappa * (1.0 - sqrtTr)) / Math.Sqrt(Math.Max(1e-6, T * Tc));
        return (a, b, daDt);
    }

    public static double SolvePengRobinsonZ(double A, double B, bool liquidRoot)
    {
        double c2 = -(1.0 - B);
        double c1 = A - 3.0 * B * B - 2.0 * B;
        double c0 = -(A * B - B * B - B * B * B);

        double p = c1 - c2 * c2 / 3.0;
        double q = 2.0 * c2 * c2 * c2 / 27.0 - c2 * c1 / 3.0 + c0;
        double disc = q * q / 4.0 + p * p * p / 27.0;

        var roots = new List<double>(3);
        if (disc > 0)
        {
            double s = Math.Sqrt(disc);
            roots.Add(Math.Cbrt(-q / 2.0 + s) + Math.Cbrt(-q / 2.0 - s) - c2 / 3.0);
        }
        else
        {
            double r = Math.Sqrt(Math.Max(1e-18, -p * p * p / 27.0));
            double phi = Math.Acos(Math.Clamp(-q / (2.0 * r), -1.0, 1.0));
            double m = 2.0 * Math.Cbrt(r);
            roots.Add(m * Math.Cos(phi / 3.0) - c2 / 3.0);
            roots.Add(m * Math.Cos((phi + 2.0 * Math.PI) / 3.0) - c2 / 3.0);
            roots.Add(m * Math.Cos((phi + 4.0 * Math.PI) / 3.0) - c2 / 3.0);
        }

        double best = liquidRoot ? double.PositiveInfinity : double.NegativeInfinity;
        foreach (double z in roots)
        {
            if (z <= B * 1.00001) continue;
            if (liquidRoot && z < best) best = z;
            if (!liquidRoot && z > best) best = z;
        }
        if (double.IsInfinity(best)) return Math.Max(B * 1.05, 0.9);
        return best;
    }

    public static double PengRobinsonHDep(double T, double P, double a, double b, double daDt, double Z)
    {
        const double R = 8314.46261815324;
        double B = b * P / (R * T);
        double sq2 = Math.Sqrt(2.0);
        double logTerm = Math.Log(Math.Max(1e-12, (Z + (1.0 + sq2) * B) / Math.Max(1e-12, Z + (1.0 - sq2) * B)));
        // J/kmol -> return kJ/kmol (standard EES molar energy unit)
        return (R * T * (Z - 1.0) + (T * daDt - a) / (2.0 * sq2 * b) * logTerm) / 1000.0;
    }

    public static double PengRobinsonSDep(double T, double P, double a, double b, double daDt, double Z)
    {
        const double R = 8314.46261815324;
        double B = b * P / (R * T);
        double sq2 = Math.Sqrt(2.0);
        double logTerm = Math.Log(Math.Max(1e-12, (Z + (1.0 + sq2) * B) / Math.Max(1e-12, Z + (1.0 - sq2) * B)));
        // kJ/(kmol*K)
        return (R * Math.Log(Math.Max(1e-12, Z - B)) + daDt / (2.0 * sq2 * b) * logTerm) / 1000.0;
    }

    public static double PengRobinsonPhi(double A, double B, double Z)
    {
        double sq2 = Math.Sqrt(2.0);
        double logTerm = Math.Log(Math.Max(1e-12, (Z + (1.0 + sq2) * B) / Math.Max(1e-12, Z + (1.0 - sq2) * B)));
        double lnPhi = (Z - 1.0) - Math.Log(Math.Max(1e-12, Z - B)) - (A / (2.0 * sq2 * B)) * logTerm;
        return Math.Exp(Math.Clamp(lnPhi, -40.0, 40.0));
    }

    public static double PengRobinsonPhiComponent(double Ai, double Bi, double Amix, double Bmix, double Z, double sumYAij)
    {
        double sq2 = Math.Sqrt(2.0);
        double logTerm = Math.Log(Math.Max(1e-12, (Z + (1.0 + sq2) * Bmix) / Math.Max(1e-12, Z + (1.0 - sq2) * Bmix)));
        double lnPhiI = (Bi / Bmix) * (Z - 1.0) - Math.Log(Math.Max(1e-12, Z - Bmix))
                        - (Amix / (2.0 * sq2 * Bmix)) * (2.0 * sumYAij / Math.Max(1e-18, Amix) - Bi / Bmix) * logTerm;
        return Math.Exp(Math.Clamp(lnPhiI, -40.0, 40.0));
    }

    // Binary Van der Waals mixing rules: AB_MIX_PR(y1, a1, a2, b1, b2, k12 : a_mix, b_mix)
    public static (double AMix, double BMix) PengRobinsonMixBinary(
        double y1, double a1, double a2, double b1, double b2, double k12)
    {
        double y2 = 1.0 - y1;
        double a12 = Math.Sqrt(Math.Max(0.0, a1 * a2)) * (1.0 - k12);
        double aMix = y1 * y1 * a1 + 2.0 * y1 * y2 * a12 + y2 * y2 * a2;
        double bMix = y1 * b1 + y2 * b2;
        return (aMix, bMix);
    }

    public static double PengRobinsonDaDtMixBinary(
        double y1, double a1, double a2, double da1, double da2, double k12)
    {
        double y2 = 1.0 - y1;
        double prod = Math.Max(1e-30, a1 * a2);
        double da12 = 0.5 * (1.0 - k12) * (a1 * da2 + a2 * da1) / Math.Sqrt(prod);
        return y1 * y1 * da1 + 2.0 * y1 * y2 * da12 + y2 * y2 * da2;
    }

    // =========================================================================
    // 3. Aqueous LiBr-H2O (ASHRAE / Patek & Klomfar 2006) & LiCl-H2O (Conde 2004)
    // =========================================================================

    private static double NormalizeMassFraction(double x) => x > 1.0 ? Math.Clamp(x / 100.0, 0.0, 0.75) : Math.Clamp(x, 0.0, 0.75);

    // ASHRAE Ch. 30 / McNeely-Patek saturation vapor pressure of aqueous LiBr:
    // T_dew(T_sol, X) maps solution T (C) and mass fraction w [0..0.75] to equilibrium pure water T_w (C)
    private static double LiBrEquilWaterTempC(double tSolC, double w)
    {
        // Classic ASHRAE Fundamentals (Table 1, Ch. 30) / Patek-Klomfar mapping:
        // T_sol = A(w) + B(w) * T_w, with w in percent [0..70]
        double xPct = Math.Clamp(w * 100.0, 0.0, 72.0);
        double A = -2.00755 + 0.16976 * xPct - 3.133362e-3 * xPct * xPct + 1.97668e-5 * xPct * xPct * xPct;
        double B = 1.0 + 2.3455e-4 * xPct - 5.195e-6 * xPct * xPct + 7.21e-8 * xPct * xPct * xPct;
        // Anchor exact pure water (x=0 => T_w = T_sol)
        if (xPct < 1e-6) return tSolC;
        double a0 = -2.00755;
        double aCorr = (xPct < 40.0) ? A * (xPct / 40.0) - a0 * (1.0 - xPct / 40.0) : A;
        double tWaterC = (tSolC - aCorr) / B;
        return Math.Clamp(tWaterC, -10.0, 350.0);
    }

    private static double LiBrSolTempFromWaterTempC(double tWaterC, double w)
    {
        double xPct = Math.Clamp(w * 100.0, 0.0, 72.0);
        if (xPct < 1e-6) return tWaterC;
        double A = -2.00755 + 0.16976 * xPct - 3.133362e-3 * xPct * xPct + 1.97668e-5 * xPct * xPct * xPct;
        double B = 1.0 + 2.3455e-4 * xPct - 5.195e-6 * xPct * xPct + 7.21e-8 * xPct * xPct * xPct;
        double a0 = -2.00755;
        double aCorr = (xPct < 40.0) ? A * (xPct / 40.0) - a0 * (1.0 - xPct / 40.0) : A;
        return aCorr + B * tWaterC;
    }

    public static double LiBrPressure(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = NormalizeMassFraction(xIn);
        double tWaterK = LiBrEquilWaterTempC(tC, w) + 273.15;
        double pPa = ThermophysicalProperties.SaturationP("WATER", Math.Clamp(tWaterK, 273.16, 640.0));
        return ThermophysicalProperties.FromPa(pPa, units);
    }

    public static double LiBrTemperature(double pInUnits, double xIn, UnitSystemConfig units)
    {
        double pPa = Math.Max(100.0, ThermophysicalProperties.ToPa(pInUnits, units));
        double w = NormalizeMassFraction(xIn);
        double tWaterC = ThermophysicalProperties.SaturationT("WATER", pPa) - 273.15;
        double tSolK = LiBrSolTempFromWaterTempC(tWaterC, w) + 273.15;
        return ThermophysicalProperties.FromKelvin(tSolK, units);
    }

    public static double LiBrConcentration(double tInUnits, double pInUnits, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double pPa = Math.Max(100.0, ThermophysicalProperties.ToPa(pInUnits, units));
        double tWaterTarget = ThermophysicalProperties.SaturationT("WATER", pPa) - 273.15;
        // Monotonic bisection in w in [0, 0.72] where LiBrSolTempFromWaterTempC(tWaterTarget, w) == tC
        double lo = 0.0, hi = 0.72;
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (LiBrSolTempFromWaterTempC(tWaterTarget, mid) < tC) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    public static double LiBrEnthalpy(double tInUnits, double xIn, UnitSystemConfig units)
    {
        // ASHRAE Fundamentals (Ch. 30, Table 1) enthalpy correlation h(T_C, X_pct) [kJ/kg]
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = NormalizeMassFraction(xIn);
        double x = w * 100.0;

        // Smooth blend from pure liquid water (x=0) to ASHRAE polynomial (40..70 wt%)
        double hWaterKj = 4.186 * tC;
        double x40 = Math.Max(40.0, x);
        double A = -2024.33 + 163.309 * x40 - 4.88161 * x40 * x40 + 6.302948e-2 * Math.Pow(x40, 3) - 2.913705e-4 * Math.Pow(x40, 4);
        double B = 18.2829 - 1.1691757 * x40 + 3.248041e-2 * x40 * x40 - 4.034184e-4 * Math.Pow(x40, 3) + 1.8520569e-6 * Math.Pow(x40, 4);
        double C = -3.7008214e-2 + 2.8877666e-3 * x40 - 8.1313015e-5 * x40 * x40 + 9.9116628e-7 * Math.Pow(x40, 3) - 4.4441207e-9 * Math.Pow(x40, 4);
        double hPolyKj = A + B * tC + C * tC * tC;
        double hKjKg = x >= 40.0 ? hPolyKj : hWaterKj + (x / 40.0) * (hPolyKj - hWaterKj);
        return ThermophysicalProperties.FromJPerKg(hKjKg * 1000.0, units, 18.015 + w * 68.83);
    }

    public static double LiBrCp(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double dt = 0.5;
        double h1 = LiBrEnthalpy(ThermophysicalProperties.FromKelvin(tK - dt, units), xIn, new UnitSystemConfig { TemperatureUnit = "K", EnergyUnit = "J" });
        double h2 = LiBrEnthalpy(ThermophysicalProperties.FromKelvin(tK + dt, units), xIn, new UnitSystemConfig { TemperatureUnit = "K", EnergyUnit = "J" });
        double cpJkgK = (h2 - h1) / (2.0 * dt);
        double w = NormalizeMassFraction(xIn);
        return ThermophysicalProperties.FromJPerKgK(Math.Max(500.0, cpJkgK), units, 18.015 + w * 68.83);
    }

    public static double LiBrEntropy(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double w = NormalizeMassFraction(xIn);
        // Integrate cp(T, w)/T from 273.15 K using 16-point Simpson/midpoint + mixing entropy offset
        double sJkgK = 0.0;
        int steps = 20;
        double dt = (tK - 273.15) / steps;
        var siUnits = new UnitSystemConfig { TemperatureUnit = "K", EnergyUnit = "J" };
        for (int i = 0; i < steps; i++)
        {
            double tm = 273.15 + (i + 0.5) * dt;
            sJkgK += LiBrCp(tm, w, siUnits) / tm * dt;
        }
        // Ideal-solution mixing term
        double nW = (1.0 - w) / 18.015, nS = w / 86.845;
        double xMol = nS / Math.Max(1e-12, nW + nS);
        if (xMol > 1e-6 && xMol < 0.999)
            sJkgK -= (nW + nS) * 8314.4626 * (xMol * Math.Log(xMol) + (1.0 - xMol) * Math.Log(1.0 - xMol)) * 0.25;
        return ThermophysicalProperties.FromJPerKgK(sJkgK, units, 18.015 + w * 68.83);
    }

    public static double LiBrSpecificVolume(double tInUnits, double xIn, UnitSystemConfig units)
    {
        // Patek & Klomfar (2006) density correlation for aqueous LiBr [kg/m3]
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = NormalizeMassFraction(xIn);
        double rho = 1000.0 * (1.0 + 0.722 * w + 0.495 * w * w + 0.560 * w * w * w) - (0.35 + 0.30 * w) * (tC - 20.0);
        double vSi = 1.0 / Math.Max(500.0, rho);
        return ThermophysicalProperties.FromM3PerKg(vSi, units, 18.015 + w * 68.83);
    }

    public static double LiBrViscosity(double tInUnits, double xIn, UnitSystemConfig units)
    {
        // Lee et al. (1990) / ASHRAE viscosity of aqueous LiBr [Pa-s]
        double tK = Math.Clamp(ThermophysicalProperties.ToKelvin(tInUnits, units), 273.15, 480.0);
        double x = NormalizeMassFraction(xIn) * 100.0;
        double a1 = -4.94122 + 0.04579 * x;
        double a2 = 1637.92 - 20.896 * x + 0.3516 * x * x;
        double a3 = 0.0041 * x;
        double muMpaS = Math.Exp(Math.Clamp(a1 + a2 / tK + a3 * Math.Log(tK), -6.0, 6.0));
        return muMpaS * 1e-3;
    }

    public static double LiBrConductivity(double tInUnits, double xIn, UnitSystemConfig units)
    {
        // DiGuilio et al. (1990) thermal conductivity of aqueous LiBr [W/(m*K)]
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = NormalizeMassFraction(xIn);
        return Math.Max(0.25, 0.565 + 0.0018 * tC - 5.5e-6 * tC * tC - 0.355 * w + 0.04 * w * w);
    }

    public static double LiBrCrystallizationTemp(double xIn, UnitSystemConfig units)
    {
        // ASHRAE Ch. 30 LiBr-H2O crystallization boundary T_cryst(w) [C]
        double x = NormalizeMassFraction(xIn) * 100.0;
        double tC = x switch
        {
            < 50.0 => -20.0 + (x - 40.0) * 1.5,
            < 60.0 => -5.0 + 2.5 * (x - 50.0),
            < 66.0 => 20.0 + 8.5 * (x - 60.0),
            _ => 71.0 + 13.0 * (x - 66.0)
        };
        return ThermophysicalProperties.FromKelvin(tC + 273.15, units);
    }

    public static double LiBrActivityCoeff(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double w = NormalizeMassFraction(xIn);
        double pSol = ThermophysicalProperties.ToPa(LiBrPressure(tInUnits, w, units), units);
        double pPure = ThermophysicalProperties.SaturationP("WATER", Math.Clamp(tK, 273.16, 640.0));
        double xW = ((1.0 - w) / 18.015) / (((1.0 - w) / 18.015) + (w / 86.845));
        return Math.Clamp((pSol / Math.Max(1.0, pPure)) / Math.Max(1e-6, xW), 0.01, 2.0);
    }

    /// <summary>
    /// Isenthalpic flash of aqueous LiBr solution: CALL LiBrSSCflash(h, P, X : T, Q, X_l, h_l, h_v)
    /// </summary>
    public static double[] LiBrFlash(double hIn, double pIn, double xIn, UnitSystemConfig units)
    {
        double w = NormalizeMassFraction(xIn);
        double tSat = LiBrTemperature(pIn, w, units);
        double hSatLiq = LiBrEnthalpy(tSat, w, units);

        if (hIn <= hSatLiq)
        {
            // Subcooled liquid: invert h(T, w) = hIn
            double lo = ThermophysicalProperties.FromKelvin(273.15, units);
            double hi = tSat;
            for (int i = 0; i < 60; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (LiBrEnthalpy(mid, w, units) < hIn) lo = mid; else hi = mid;
            }
            double tSub = 0.5 * (lo + hi);
            double hVapAtP = ThermophysicalProperties.Evaluate("Enthalpy", "WATER",
                new Dictionary<string, double> { ["P"] = pIn, ["x"] = 1.0 }, units);
            return new[] { tSub, 0.0, xIn, hIn, hVapAtP };
        }

        // Two-phase flash: vapor is pure H2O at (T, P), liquid concentrates to x_l = w / (1 - Q)
        double loQ = 0.0, hiQ = Math.Min(0.95, 1.0 - w / 0.72);
        double tOut = tSat, xlOut = w, hlOut = hSatLiq, hvOut = hSatLiq;
        for (int iter = 0; iter < 60; iter++)
        {
            double q = 0.5 * (loQ + hiQ);
            double xl = Math.Clamp(w / Math.Max(1e-6, 1.0 - q), w, 0.72);
            double tF = LiBrTemperature(pIn, xl, units);
            double hl = LiBrEnthalpy(tF, xl, units);
            double hv = ThermophysicalProperties.Evaluate("Enthalpy", "WATER",
                new Dictionary<string, double> { ["T"] = tF, ["P"] = pIn }, units);
            double hMix = (1.0 - q) * hl + q * hv;
            tOut = tF; xlOut = xl; hlOut = hl; hvOut = hv;
            if (hMix < hIn) loQ = q; else hiQ = q;
        }
        double qSol = 0.5 * (loQ + hiQ);
        double xlRet = xIn > 1.0 ? xlOut * 100.0 : xlOut;
        return new[] { tOut, qSol, xlRet, hlOut, hvOut };
    }

    // Aqueous LiCl-H2O (Conde 2004, Int. J. Thermal Sciences 43:367-382)
    public static double LiClPressure(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        double theta = tK / 647.096;
        double pPure = ThermophysicalProperties.SaturationP("WATER", Math.Clamp(tK, 273.16, 640.0));
        // Conde (2004) Eq. (7)-(10) vapor pressure ratio pi = p_sol / p_pure
        double pi25 = 1.0 - Math.Pow(1.0 + Math.Pow(w / 0.28, -4.30), -0.60);
        double fTheta = (2.0 - Math.Pow(1.0 + Math.Pow(w / 0.21, 5.10), 0.49))
                      + (-1.0 + Math.Pow(1.0 + Math.Pow(w / 0.21, 5.10), 0.49)) * theta;
        double pSol = Math.Clamp(pPure * pi25 * fTheta, 10.0, pPure);
        return ThermophysicalProperties.FromPa(pSol, units);
    }

    public static double LiClTemperature(double pInUnits, double xIn, UnitSystemConfig units)
    {
        double pPa = Math.Max(10.0, ThermophysicalProperties.ToPa(pInUnits, units));
        double lo = 273.15, hi = 473.15;
        var siU = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa" };
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (LiClPressure(mid, xIn, siU) < pPa) lo = mid; else hi = mid;
        }
        return ThermophysicalProperties.FromKelvin(0.5 * (lo + hi), units);
    }

    public static double LiClCp(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        double cpJkgK = (4.184 - 4.45 * w + 2.60 * w * w + 0.0012 * tC * (1.0 - w)) * 1000.0;
        return ThermophysicalProperties.FromJPerKgK(Math.Max(1500.0, cpJkgK), units, 18.015 + w * 24.38);
    }

    public static double LiClEnthalpy(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        double cpAvg = 4.184 - 4.45 * w + 2.60 * w * w;
        // Include differential enthalpy of dilution (exothermic mixing)
        double hDilKj = -320.0 * w * (1.0 - 0.65 * w);
        double hJkg = (cpAvg * tC + hDilKj) * 1000.0;
        return ThermophysicalProperties.FromJPerKg(hJkg, units, 18.015 + w * 24.38);
    }

    public static double LiClDensity(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        double rho = 998.2 * (1.0 + 0.540966 * w + 0.303792 * w * w) - (0.28 + 0.15 * w) * (tC - 20.0);
        return ThermophysicalProperties.FromKgPerM3(rho, units, 18.015 + w * 24.38);
    }

    public static double LiClViscosity(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tK = Math.Clamp(ThermophysicalProperties.ToKelvin(tInUnits, units), 273.15, 420.0);
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        double muWater = 2.414e-5 * Math.Pow(10.0, 247.8 / Math.Max(50.0, tK - 140.0));
        return muWater * Math.Exp(4.15 * w + 8.5 * w * w);
    }

    public static double LiClConductivity(double tInUnits, double xIn, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        double w = Math.Clamp(xIn > 1.0 ? xIn / 100.0 : xIn, 0.0, 0.50);
        return Math.Max(0.35, 0.569 + 0.0017 * tC - 0.24 * w);
    }

    // =========================================================================
    // 4. 3D Radiation View Factors (Howell Analytical + Seeded Monte Carlo)
    // =========================================================================

    /// <summary>F3D_1(a, b, c): Identical parallel directly opposed rectangles a x b separated by c.</summary>
    public static double F3D_1(double a, double b, double c)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        double X = a / c, Y = b / c;
        double x2 = X * X, y2 = Y * Y;
        double sqX = Math.Sqrt(1.0 + x2), sqY = Math.Sqrt(1.0 + y2);
        double term1 = Math.Log(Math.Sqrt((1.0 + x2) * (1.0 + y2) / (1.0 + x2 + y2)));
        double term2 = X * sqY * Math.Atan(X / sqY);
        double term3 = Y * sqX * Math.Atan(Y / sqX);
        double term4 = -X * Math.Atan(X) - Y * Math.Atan(Y);
        return Math.Clamp((2.0 / (Math.PI * X * Y)) * (term1 + term2 + term3 + term4), 0.0, 1.0);
    }

    /// <summary>F3D_2(a, b, c): Perpendicular rectangles with common edge a (widths b and c).</summary>
    public static double F3D_2(double a, double b, double c)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        double H = c / a, W = b / a;
        double h2 = H * H, w2 = W * W, s2 = h2 + w2;
        double t1 = W * Math.Atan(1.0 / W) + H * Math.Atan(1.0 / H) - Math.Sqrt(s2) * Math.Atan(1.0 / Math.Sqrt(s2));
        double lnArg = ((1.0 + w2) * (1.0 + h2) / (1.0 + s2))
                     * Math.Pow(w2 * (1.0 + s2) / ((1.0 + w2) * s2), w2)
                     * Math.Pow(h2 * (1.0 + s2) / ((1.0 + h2) * s2), h2);
        double t2 = 0.25 * Math.Log(Math.Max(1e-30, lnArg));
        return Math.Clamp((1.0 / (Math.PI * W)) * (t1 + t2), 0.0, 1.0);
    }

    /// <summary>F3D_3(r1, r2, h): Parallel coaxial circular disks of radii r1, r2 separated by h.</summary>
    public static double F3D_3(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= 0 || h <= 0) return 0.0;
        double R1 = r1 / h, R2 = r2 / h;
        double X = 1.0 + (1.0 + R2 * R2) / (R1 * R1);
        double rad = Math.Sqrt(Math.Max(0.0, X * X - 4.0 * (R2 / R1) * (R2 / R1)));
        return Math.Clamp(0.5 * (X - rad), 0.0, 1.0);
    }

    /// <summary>F3D_4(r1, r2, h): Outer coaxial cylinder (r2) to inner coaxial cylinder (r1) of length h.</summary>
    public static double F3D_4(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= r1 || h <= 0) return 0.0;
        double R = r2 / r1, L = h / r1;
        double A = L * L + R * R - 1.0;
        double B = L * L - R * R + 1.0;
        double t1 = (1.0 / R) - (1.0 / (Math.PI * R)) * (
            Math.Acos(Math.Clamp(B / A, -1.0, 1.0))
            - (1.0 / (2.0 * L)) * (
                Math.Sqrt(Math.Max(0.0, (A + 2.0) * (A + 2.0) - 4.0 * R * R)) * Math.Acos(Math.Clamp(B / (R * A), -1.0, 1.0))
                + B * Math.Asin(Math.Clamp(1.0 / R, -1.0, 1.0))
                - Math.PI * A / 2.0));
        return Math.Clamp(t1, 0.0, 1.0);
    }

    /// <summary>F3D_15(w, l, h): Two parallel finite rectangles of width w, length l separated by h (alias / offset).</summary>
    public static double F3D_15(double w, double l, double h) => F3D_1(w, l, h);

    /// <summary>F3D71(r_sphere, r_disk, h): Sphere of radius r_s to coaxial disk of radius r_d at center distance h.</summary>
    public static double F3D71(double rSphere, double rDisk, double h)
    {
        if (rDisk <= 0 || h <= rSphere) return 0.0;
        double R = rDisk / h;
        return Math.Clamp(0.5 * (1.0 - 1.0 / Math.Sqrt(1.0 + R * R)), 0.0, 0.5);
    }

    /// <summary>F3D72(r_sphere, a, b, h): Sphere to parallel rectangle a x b with corner directly under center at height h.</summary>
    public static double F3D72(double a, double b, double h)
    {
        if (a <= 0 || b <= 0 || h <= 0) return 0.0;
        double D1 = a / h, D2 = b / h;
        return Math.Clamp((1.0 / (4.0 * Math.PI)) * Math.Atan(D1 * D2 / Math.Sqrt(1.0 + D1 * D1 + D2 * D2)), 0.0, 0.25);
    }

    /// <summary>F3D73(r_inner, r_outer, h): Coaxial cylinders (outer cylinder self-view factor F_22).</summary>
    public static double F3D73(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= r1 || h <= 0) return 0.0;
        double R = r2 / r1, L = h / r1;
        double A = L * L + R * R - 1.0;
        double B = L * L - R * R + 1.0;
        double f22 = 1.0 - (1.0 / R) + (2.0 / (Math.PI * R)) * Math.Atan(2.0 * Math.Sqrt(R * R - 1.0) / L)
                     - (L / (2.0 * Math.PI * R)) * (
                         (Math.Sqrt(4.0 * R * R + L * L) / L) * Math.Asin(Math.Clamp((4.0 * (R * R - 1.0) + (L * L / (R * R)) * (R * R - 2.0)) / (L * L + 4.0 * (R * R - 1.0)), -1.0, 1.0))
                         - Math.Asin(Math.Clamp((R * R - 2.0) / (R * R), -1.0, 1.0))
                         + (Math.PI / 2.0) * (Math.Sqrt(4.0 * R * R + L * L) / L - 1.0));
        return Math.Clamp(f22, 0.0, 1.0);
    }

    /// <summary>F3D74(r1, r2, h): Annular ring (r1..r2) to coaxial disk of radius r1 separated by h.</summary>
    public static double F3D74(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= r1 || h <= 0) return 0.0;
        double a1 = Math.PI * r1 * r1;
        double a2 = Math.PI * r2 * r2;
        double aRing = a2 - a1;
        double fDisk2ToDisk1 = F3D_3(r2, r1, h);
        double fDisk1ToDisk1 = F3D_3(r1, r1, h);
        return Math.Clamp((a2 * fDisk2ToDisk1 - a1 * fDisk1ToDisk1) / aRing, 0.0, 1.0);
    }

    /// <summary>F3D75(r, l, s): Parallel infinite cylinders of equal radius r with center spacing s (per unit length).</summary>
    public static double F3D75(double r, double s)
    {
        if (r <= 0 || s <= 2.0 * r) return 0.0;
        double X = s / (2.0 * r);
        return Math.Clamp((1.0 / Math.PI) * (Math.Sqrt(X * X - 1.0) + Math.Asin(1.0 / X) - X), 0.0, 0.5);
    }

    /// <summary>F3D76(r, h): Inside of circular cylinder (radius r, height h) to its circular base disk.</summary>
    public static double F3D76(double r, double h)
    {
        if (r <= 0 || h <= 0) return 0.0;
        double fBaseToTop = F3D_3(r, r, h);
        double aBase = Math.PI * r * r;
        double aWall = 2.0 * Math.PI * r * h;
        // F_base_to_wall = 1 - F_base_to_top; by reciprocity F_wall_to_base = (aBase/aWall)*(1 - F_base_to_top)
        return Math.Clamp((aBase / aWall) * (1.0 - fBaseToTop), 0.0, 0.5);
    }

    /// <summary>F3D77(r1, r2, h): Inner cylinder (r1) to outer coaxial cylinder (r2) of length h.</summary>
    public static double F3D77(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= r1 || h <= 0) return 0.0;
        return Math.Clamp((r2 / r1) * F3D_4(r1, r2, h), 0.0, 1.0);
    }

    /// <summary>
    /// F3D_21MC(a, b, c, dx, dy, N): Deterministic cosine-weighted Monte Carlo view factor
    /// between parallel rectangles [0,a]x[0,b] (z=0) and [dx,dx+a]x[dy,dy+b] (z=c).
    /// </summary>
    public static double F3D_21MC(double a, double b, double c, double dx = 0.0, double dy = 0.0, int nRays = 50000)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        int n = Math.Clamp(nRays, 1000, 200000);
        var rng = new Random(133742);
        int hits = 0;
        for (int i = 0; i < n; i++)
        {
            double x0 = rng.NextDouble() * a;
            double y0 = rng.NextDouble() * b;
            // Lambertian cosine-weighted hemisphere: sin^2(theta) = u1, phi = 2*pi*u2
            double u1 = rng.NextDouble();
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double sinT = Math.Sqrt(u1);
            double cosT = Math.Sqrt(Math.Max(1e-12, 1.0 - u1));
            double t = c / cosT;
            double x1 = x0 + t * sinT * Math.Cos(phi);
            double y1 = y0 + t * sinT * Math.Sin(phi);
            if (x1 >= dx && x1 <= dx + a && y1 >= dy && y1 <= dy + b) hits++;
        }
        return (double)hits / n;
    }

    /// <summary>
    /// F3D_31MC(r1, r2, h, offset, N): Deterministic Monte Carlo view factor between
    /// parallel circular disks of radii r1, r2 separated by h with lateral center offset.
    /// </summary>
    public static double F3D_31MC(double r1, double r2, double h, double offset = 0.0, int nRays = 50000)
    {
        if (r1 <= 0 || r2 <= 0 || h <= 0) return 0.0;
        int n = Math.Clamp(nRays, 1000, 200000);
        var rng = new Random(133743);
        double r2Sq = r2 * r2;
        int hits = 0;
        for (int i = 0; i < n; i++)
        {
            double rad = r1 * Math.Sqrt(rng.NextDouble());
            double ang = 2.0 * Math.PI * rng.NextDouble();
            double x0 = rad * Math.Cos(ang);
            double y0 = rad * Math.Sin(ang);

            double u1 = rng.NextDouble();
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double sinT = Math.Sqrt(u1);
            double cosT = Math.Sqrt(Math.Max(1e-12, 1.0 - u1));
            double t = h / cosT;
            double x1 = x0 + t * sinT * Math.Cos(phi) - offset;
            double y1 = y0 + t * sinT * Math.Sin(phi);
            if (x1 * x1 + y1 * y1 <= r2Sq) hits++;
        }
        return (double)hits / n;
    }

    /// <summary>
    /// F3D_32MC(a, b, c, N): Deterministic Monte Carlo view factor between perpendicular
    /// rectangles a x b (z=0, y in [0,b]) and a x c (y=0, z in [0,c]) sharing edge a.
    /// </summary>
    public static double F3D_32MC(double a, double b, double c, int nRays = 50000)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        int n = Math.Clamp(nRays, 1000, 200000);
        var rng = new Random(133744);
        int hits = 0;
        for (int i = 0; i < n; i++)
        {
            double x0 = rng.NextDouble() * a;
            double y0 = rng.NextDouble() * b;
            double u1 = rng.NextDouble();
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double sinT = Math.Sqrt(u1);
            double cosT = Math.Sqrt(Math.Max(1e-12, 1.0 - u1));
            double dy = sinT * Math.Sin(phi);
            if (dy >= -1e-12) continue; // moving away from y = 0 plane
            double t = -y0 / dy;
            double x1 = x0 + t * sinT * Math.Cos(phi);
            double z1 = t * cosT;
            if (x1 >= 0.0 && x1 <= a && z1 >= 0.0 && z1 <= c) hits++;
        }
        return (double)hits / n;
    }
}
