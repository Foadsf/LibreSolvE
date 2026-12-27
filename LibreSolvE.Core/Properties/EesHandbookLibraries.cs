// LibreSolvE.Core/Properties/EesHandbookLibraries.cs
// Clean-room engineering textbook libraries matching & extending EES built-in libraries:
//   1. Heat Transfer: Internal/External Forced & Free Convection, Tube Banks, Boiling,
//      Condensation, Fin Efficiency, Conduction Shape Factors, Transient Conduction,
//      ASME B36.10M Pipe Dimensions, TEMA Fouling Factors, Engineering Emissivity
//   2. Mechanical Design: Cross-Section Inertia (Rect, Circle, HollowCircle, IBeam),
//      Pilkey/Peterson Stress Concentration Factors (SCF_Hole_Plate, SCF_Fillet_Shaft, SCF_Notch_Plate)
//   3. NIST ITS-90 Thermocouples: VoltTC(Type$, T) & TempTC(Type$, mV) for Types E, J, K, T, N, R, S, B
//   4. Physics & Mass Transfer: Debye(x) (16-pt Gauss-Legendre), Fuller_Diffusion(Gas1$, Gas2$, T, P)
using System;
using System.Collections.Generic;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

public static class EesHandbookLibraries
{
    private const double Gravity = 9.80665;

    // =========================================================================
    // 1. Heat Transfer: Convection Procedures (Incropera & DeWitt / Nellis & Klein)
    // =========================================================================

    private static (double Rho, double Cp, double Mu, double K, double Pr, double Beta) GetTransportSI(
        string fluid, double tInUnits, double pInUnits, UnitSystemConfig units)
    {
        var args = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["T"] = tInUnits, ["P"] = pInUnits };
        var snap = ThermophysicalProperties.GetFullStateSnapshot(fluid, args, units);
        // Convert Density, Cp to SI kg/m3, J/(kg*K)
        var siUnits = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa", EnergyUnit = "J", MassBasis = "mass" };
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double pPa = ThermophysicalProperties.ToPa(pInUnits, units);
        var siSnap = ThermophysicalProperties.GetFullStateSnapshot(fluid,
            new Dictionary<string, double> { ["T"] = tK, ["P"] = pPa }, siUnits);
        double mu = Math.Max(1e-8, siSnap.Viscosity);
        double k = Math.Max(1e-5, siSnap.Conductivity);
        double cp = Math.Max(10.0, siSnap.Cp);
        double rho = Math.Max(1e-4, siSnap.Density);
        double pr = Math.Max(0.004, cp * mu / k);
        double beta = siSnap.VolExpCoef > 0 ? siSnap.VolExpCoef : (1.0 / Math.Max(100.0, tK));
        return (rho, cp, mu, k, pr, beta);
    }

    /// <summary>
    /// CALL PipeFlow(Fluid$, T, P, m_dot, D, L, RelRough : h_T, h_H, DELTAP, Nusselt_T, f, Re)
    /// Uses Churchill (1977) friction factor + Gnielinski (1976) turbulent / Hausen laminar Nusselt.
    /// </summary>
    public static double[] PipeFlow(
        string fluid, double T, double P, double mDot, double D, double L, double relRough, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, T, P, units);
        double d = Math.Max(1e-6, D);
        double area = 0.25 * Math.PI * d * d;
        double u = Math.Abs(mDot) / (rho * area);
        double re = Math.Max(1.0, rho * u * d / mu);

        // Churchill (1977) all-regime Darcy friction factor
        double f = ChurchillFrictionFactor(re, Math.Max(0.0, relRough));
        double deltaP = f * (L / d) * 0.5 * rho * u * u;

        double nuT, nuH;
        if (re < 2300.0)
        {
            double gz = (d / Math.Max(1e-6, L)) * re * pr;
            // Hausen thermal entry correction
            nuT = 3.66 + (0.0668 * gz) / (1.0 + 0.04 * Math.Pow(gz, 2.0 / 3.0));
            nuH = 4.36 + (0.023 * gz) / (1.0 + 0.0012 * gz);
        }
        else
        {
            // Gnielinski (1976) correlation
            double reEff = Math.Max(2300.0, re);
            double f8 = f / 8.0;
            double nuTurb = (f8 * (reEff - 1000.0) * pr) / (1.0 + 12.7 * Math.Sqrt(f8) * (Math.Pow(pr, 2.0 / 3.0) - 1.0));
            double entry = 1.0 + Math.Pow(d / Math.Max(d, L), 2.0 / 3.0) / 3.0;
            nuT = Math.Max(3.66, nuTurb * entry);
            nuH = nuT;
        }

        double hT = nuT * k / d;
        double hH = nuH * k / d;
        double dpOut = ThermophysicalProperties.FromPa(deltaP, units);
        return new[] { hT, hH, dpOut, nuT, f, re };
    }

    public static double ChurchillFrictionFactor(double re, double relRough)
    {
        re = Math.Max(1.0, re);
        double a = Math.Pow(2.457 * Math.Log(1.0 / (Math.Pow(7.0 / re, 0.9) + 0.27 * relRough)), 16);
        double b = Math.Pow(37530.0 / re, 16);
        return 8.0 * Math.Pow(Math.Pow(8.0 / re, 12) + 1.0 / Math.Pow(a + b, 1.5), 1.0 / 12.0);
    }

    /// <summary>
    /// CALL External_Flow_Plate(Fluid$, T_inf, T_s, P, u_inf, L : F_d, h, C_f, Nusselt, Re)
    /// Mixed laminar-turbulent flat plate (Re_crit = 5e5, Incropera &amp; DeWitt Ch. 7).
    /// </summary>
    public static double[] ExternalFlowPlate(
        string fluid, double tInf, double tS, double P, double uInf, double L, UnitSystemConfig units)
    {
        double tFilm = 0.5 * (tInf + tS);
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, tFilm, P, units);
        double re = Math.Max(1.0, rho * Math.Abs(uInf) * Math.Max(1e-6, L) / mu);
        double cf, nu;
        if (re <= 5e5)
        {
            cf = 1.328 / Math.Sqrt(re);
            nu = 0.664 * Math.Sqrt(re) * Math.Pow(pr, 1.0 / 3.0);
        }
        else
        {
            cf = 0.074 / Math.Pow(re, 0.2) - 1742.0 / re;
            nu = (0.037 * Math.Pow(re, 0.8) - 871.0) * Math.Pow(pr, 1.0 / 3.0);
        }
        double h = nu * k / Math.Max(1e-6, L);
        double dragPerWidth = cf * 0.5 * rho * uInf * uInf * L;
        return new[] { dragPerWidth, h, cf, nu, re };
    }

    /// <summary>
    /// CALL External_Flow_Cylinder(Fluid$, T_inf, T_s, P, u_inf, D : F_d, h, C_d, Nusselt, Re)
    /// Churchill-Bernstein (1977) cylinder Nusselt + standard cylinder drag curve.
    /// </summary>
    public static double[] ExternalFlowCylinder(
        string fluid, double tInf, double tS, double P, double uInf, double D, UnitSystemConfig units)
    {
        double tFilm = 0.5 * (tInf + tS);
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, tFilm, P, units);
        double d = Math.Max(1e-6, D);
        double re = Math.Max(1e-2, rho * Math.Abs(uInf) * d / mu);
        double nu = 0.3 + (0.62 * Math.Sqrt(re) * Math.Pow(pr, 1.0 / 3.0))
                          / Math.Pow(1.0 + Math.Pow(0.4 / pr, 2.0 / 3.0), 0.25)
                          * Math.Pow(1.0 + Math.Pow(re / 282000.0, 5.0 / 8.0), 0.8);
        double h = nu * k / d;
        double cd = re < 1.0 ? 10.0 / Math.Pow(re, 0.7) : (re < 2e5 ? 1.0 + 10.0 / Math.Pow(re, 2.0 / 3.0) : 0.35);
        double fdPerLen = cd * 0.5 * rho * uInf * uInf * d;
        return new[] { fdPerLen, h, cd, nu, re };
    }

    /// <summary>
    /// CALL External_Flow_Sphere(Fluid$, T_inf, T_s, P, u_inf, D : F_d, h, C_d, Nusselt, Re)
    /// Whitaker (1972) correlation + Clift-Gauvin sphere drag correlation.
    /// </summary>
    public static double[] ExternalFlowSphere(
        string fluid, double tInf, double tS, double P, double uInf, double D, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, tInf, P, units);
        var (_, _, muS, _, _, _) = GetTransportSI(fluid, tS, P, units);
        double d = Math.Max(1e-6, D);
        double re = Math.Max(1e-3, rho * Math.Abs(uInf) * d / mu);
        double nu = 2.0 + (0.4 * Math.Sqrt(re) + 0.06 * Math.Pow(re, 2.0 / 3.0))
                          * Math.Pow(pr, 0.4) * Math.Pow(mu / Math.Max(1e-8, muS), 0.25);
        double h = nu * k / d;
        double cd = (24.0 / re) * (1.0 + 0.15 * Math.Pow(re, 0.687)) + 0.42 / (1.0 + 4.25e4 / Math.Pow(re, 1.16));
        double fd = cd * 0.5 * rho * uInf * uInf * (0.25 * Math.PI * d * d);
        return new[] { fd, h, cd, nu, re };
    }

    /// <summary>
    /// CALL FC_Plate_Vertical(Fluid$, T_s, T_inf, P, L : h, Nusselt, Ra)
    /// Churchill &amp; Chu (1975) all-Rayleigh natural convection on a vertical plate.
    /// </summary>
    public static double[] FreeConvPlateVertical(
        string fluid, double tS, double tInf, double P, double L, UnitSystemConfig units)
    {
        double tFilm = 0.5 * (tS + tInf);
        var (rho, cp, mu, k, pr, beta) = GetTransportSI(fluid, tFilm, P, units);
        double dT = Math.Abs(ThermophysicalProperties.ToKelvin(tS, units) - ThermophysicalProperties.ToKelvin(tInf, units));
        double nuKin = mu / rho;
        double alpha = k / (rho * cp);
        double ra = Math.Max(1e-3, Gravity * beta * dT * L * L * L / (nuKin * alpha));
        double term = 0.825 + (0.387 * Math.Pow(ra, 1.0 / 6.0)) / Math.Pow(1.0 + Math.Pow(0.492 / pr, 9.0 / 16.0), 8.0 / 27.0);
        double nu = term * term;
        double h = nu * k / Math.Max(1e-6, L);
        return new[] { h, nu, ra };
    }

    /// <summary>
    /// CALL FC_Plate_Horizontal(Fluid$, T_s, T_inf, P, L_char : h, Nusselt, Ra)
    /// Lloyd-Moran / McAdams natural convection on a horizontal plate (L_char = Area / Perimeter).
    /// </summary>
    public static double[] FreeConvPlateHorizontal(
        string fluid, double tS, double tInf, double P, double lChar, UnitSystemConfig units)
    {
        double tFilm = 0.5 * (tS + tInf);
        var (rho, cp, mu, k, pr, beta) = GetTransportSI(fluid, tFilm, P, units);
        double dTSigned = ThermophysicalProperties.ToKelvin(tS, units) - ThermophysicalProperties.ToKelvin(tInf, units);
        double dT = Math.Abs(dTSigned);
        double nuKin = mu / rho;
        double alpha = k / (rho * cp);
        double ra = Math.Max(1e-3, Gravity * beta * dT * lChar * lChar * lChar / (nuKin * alpha));
        // Default: upper surface of hot plate (or lower surface of cold plate)
        double nu = ra < 1e7 ? 0.54 * Math.Pow(ra, 0.25) : 0.15 * Math.Pow(ra, 1.0 / 3.0);
        double h = nu * k / Math.Max(1e-6, lChar);
        return new[] { h, nu, ra };
    }

    /// <summary>
    /// CALL FC_Cylinder(Fluid$, T_s, T_inf, P, D : h, Nusselt, Ra)
    /// Churchill &amp; Chu (1975) natural convection on a horizontal cylinder.
    /// </summary>
    public static double[] FreeConvCylinder(
        string fluid, double tS, double tInf, double P, double D, UnitSystemConfig units)
    {
        double tFilm = 0.5 * (tS + tInf);
        var (rho, cp, mu, k, pr, beta) = GetTransportSI(fluid, tFilm, P, units);
        double dT = Math.Abs(ThermophysicalProperties.ToKelvin(tS, units) - ThermophysicalProperties.ToKelvin(tInf, units));
        double nuKin = mu / rho;
        double alpha = k / (rho * cp);
        double ra = Math.Max(1e-3, Gravity * beta * dT * D * D * D / (nuKin * alpha));
        double term = 0.60 + (0.387 * Math.Pow(ra, 1.0 / 6.0)) / Math.Pow(1.0 + Math.Pow(0.559 / pr, 9.0 / 16.0), 8.0 / 27.0);
        double nu = term * term;
        double h = nu * k / Math.Max(1e-6, D);
        return new[] { h, nu, ra };
    }

    /// <summary>
    /// CALL Tube_Bank_Flow(Fluid$, T_i, T_s, P, V_max, D, S_T, S_L, N_L, Aligned$ : h, DELTAP, Nusselt, Re)
    /// Zukauskas (1972) tube bank correlation (Incropera &amp; DeWitt Ch. 7.6).
    /// </summary>
    public static double[] TubeBankFlow(
        string fluid, double tI, double tS, double P, double vMax, double D,
        double sT, double sL, double nL, string arrangement, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, tI, P, units);
        var (_, _, _, _, prS, _) = GetTransportSI(fluid, tS, P, units);
        double reMax = Math.Max(10.0, rho * Math.Abs(vMax) * D / mu);
        bool aligned = (arrangement ?? "aligned").Trim().StartsWith("a", StringComparison.OrdinalIgnoreCase);

        double c, m;
        if (reMax < 100.0) { c = aligned ? 0.80 : 0.90; m = 0.40; }
        else if (reMax < 1000.0) { c = 0.51; m = 0.50; }
        else if (reMax < 2e5)
        {
            if (aligned) { c = 0.27; m = 0.63; }
            else
            {
                double ratio = sT / Math.Max(1e-6, sL);
                c = ratio < 2.0 ? 0.35 * Math.Pow(ratio, 0.2) : 0.40;
                m = 0.60;
            }
        }
        else { c = 0.021; m = 0.84; }

        double c2 = nL >= 20 ? 1.0 : Math.Clamp(0.64 + 0.36 * (1.0 - Math.Exp(-nL / 4.0)), 0.64, 1.0);
        double nu = c2 * c * Math.Pow(reMax, m) * Math.Pow(pr, 0.36) * Math.Pow(pr / Math.Max(1e-4, prS), 0.25);
        double h = nu * k / Math.Max(1e-6, D);
        double fBank = Math.Clamp(0.45 * Math.Pow(reMax, -0.15) * (D / Math.Max(D * 1.05, sT)), 0.05, 2.0);
        double dpPa = nL * fBank * 0.5 * rho * vMax * vMax;
        return new[] { h, ThermophysicalProperties.FromPa(dpPa, units), nu, reMax };
    }

    // =========================================================================
    // 2. Boiling, Condensation, Fins, Shape Factors & Transient Conduction
    // =========================================================================

    /// <summary>Rohsenow (1952) pool nucleate boiling heat flux q'' [W/m^2].</summary>
    public static double NucleateBoilingFlux(
        string fluid, double tSat, double dTExcess, double cSf, double nExp, UnitSystemConfig units)
    {
        var siU = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa", EnergyUnit = "J" };
        double tK = ThermophysicalProperties.ToKelvin(tSat, units);
        var stL = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tK, ["x"] = 0.0 }, siU);
        var stV = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tK, ["x"] = 1.0 }, siU);
        double hfg = Math.Max(1000.0, stV.H - stL.H);
        double sigma = Math.Max(1e-4, stL.SurfaceTension);
        double dT = Math.Max(0.0, dTExcess * (units.TemperatureUnit is "F" or "R" ? 5.0 / 9.0 : 1.0));
        double term = (stL.Cp * dT) / (Math.Max(1e-4, cSf) * hfg * Math.Pow(Math.Max(0.1, stL.Prandtl), nExp));
        return stL.Viscosity * hfg * Math.Sqrt(Gravity * Math.Max(1.0, stL.Density - stV.Density) / sigma) * term * term * term;
    }

    /// <summary>Zuber (1959) critical heat flux (CHF) for pool boiling [W/m^2].</summary>
    public static double BoilingChf(string fluid, double tSat, UnitSystemConfig units)
    {
        var siU = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa", EnergyUnit = "J" };
        double tK = ThermophysicalProperties.ToKelvin(tSat, units);
        var stL = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tK, ["x"] = 0.0 }, siU);
        var stV = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tK, ["x"] = 1.0 }, siU);
        double hfg = Math.Max(1000.0, stV.H - stL.H);
        double sigma = Math.Max(1e-4, stL.SurfaceTension);
        return 0.149 * hfg * stV.Density * Math.Pow(sigma * Gravity * Math.Max(1.0, stL.Density - stV.Density) / (stV.Density * stV.Density), 0.25);
    }

    /// <summary>Nusselt laminar film condensation on a vertical plate: returns h [W/(m^2*K)].</summary>
    public static double CondensationVerticalPlate(string fluid, double tSat, double tS, double L, UnitSystemConfig units)
    {
        var siU = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa", EnergyUnit = "J" };
        double tSatK = ThermophysicalProperties.ToKelvin(tSat, units);
        double tSK = ThermophysicalProperties.ToKelvin(tS, units);
        double dT = Math.Max(1e-3, Math.Abs(tSatK - tSK));
        double tFilmK = 0.5 * (tSatK + tSK);
        var stL = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tFilmK, ["x"] = 0.0 }, siU);
        var stV = ThermophysicalProperties.GetFullStateSnapshot(fluid, new Dictionary<string, double> { ["T"] = tSatK, ["x"] = 1.0 }, siU);
        double hfgPrime = Math.Max(1000.0, stV.H - stL.H) + 0.68 * stL.Cp * dT;
        return 0.943 * Math.Pow(Gravity * stL.Density * Math.Max(1.0, stL.Density - stV.Density) * Math.Pow(stL.Conductivity, 3) * hfgPrime
                                / (Math.Max(1e-8, stL.Viscosity) * dT * Math.Max(1e-6, L)), 0.25);
    }

    /// <summary>Nusselt laminar film condensation on a horizontal tube: returns h [W/(m^2*K)].</summary>
    public static double CondensationHorizontalTube(string fluid, double tSat, double tS, double D, UnitSystemConfig units)
    {
        return CondensationVerticalPlate(fluid, tSat, tS, D, units) * (0.729 / 0.943);
    }

    // Fin Efficiencies (Incropera & DeWitt Table 3.5)
    public static double EtaFinStraightRect(double t, double L, double h, double k)
    {
        double lc = L + 0.5 * t;
        double m = Math.Sqrt(Math.Max(0.0, 2.0 * h / (Math.Max(1e-9, k * t))));
        double mLc = m * lc;
        return mLc < 1e-6 ? 1.0 : Math.Tanh(mLc) / mLc;
    }

    public static double EtaFinPinCyl(double D, double L, double h, double k)
    {
        double lc = L + 0.25 * D;
        double m = Math.Sqrt(Math.Max(0.0, 4.0 * h / (Math.Max(1e-9, k * D))));
        double mLc = m * lc;
        return mLc < 1e-6 ? 1.0 : Math.Tanh(mLc) / mLc;
    }

    public static double EtaFinAnnularRect(double r1, double r2, double t, double h, double k)
    {
        double r2c = r2 + 0.5 * t;
        double lc = r2c - r1;
        double m = Math.Sqrt(Math.Max(0.0, 2.0 * h / (Math.Max(1e-9, k * t))));
        // Gardner / Incropera Bessel I1/K1 formula approximated cleanly with exact modified Bessel functions
        double x1 = m * r1, x2 = m * r2c;
        if (x2 - x1 < 1e-6) return 1.0;
        double i1_x2 = MathNet.Numerics.SpecialFunctions.BesselI(1, x2);
        double k1_x1 = MathNet.Numerics.SpecialFunctions.BesselK(1, x1);
        double k1_x2 = MathNet.Numerics.SpecialFunctions.BesselK(1, x2);
        double i1_x1 = MathNet.Numerics.SpecialFunctions.BesselI(1, x1);
        double i0_x1 = MathNet.Numerics.SpecialFunctions.BesselI(0, x1);
        double k0_x1 = MathNet.Numerics.SpecialFunctions.BesselK(0, x1);
        double c2 = (2.0 * r1 / Math.Max(1e-12, m * (r2c * r2c - r1 * r1)));
        double num = k1_x1 * i1_x2 - i1_x1 * k1_x2;
        double den = i0_x1 * k1_x2 + k0_x1 * i1_x2;
        return Math.Clamp(c2 * num / Math.Max(1e-15, den), 0.0, 1.0);
    }

    // Conduction Shape Factors SF_1..SF_10 (Incropera & DeWitt Table 4.1)
    public static double ShapeFactor(int id, double[] a) => id switch
    {
        // SF_1(D, z): Isothermal sphere buried in semi-infinite medium (depth z)
        1 => (2.0 * Math.PI * a[0]) / Math.Max(1e-9, 1.0 - a[0] / (4.0 * a[1])),
        // SF_2(D, L, z): Horizontal isothermal cylinder (D, L) buried at depth z
        2 => (2.0 * Math.PI * a[1]) / Math.Max(1e-9, Math.Acosh(Math.Max(1.0001, 2.0 * a[2] / a[0]))),
        // SF_3(D, L): Vertical cylinder (D, L) in semi-infinite medium
        3 => (2.0 * Math.PI * a[1]) / Math.Max(1e-9, Math.Log(Math.Max(1.01, 4.0 * a[1] / a[0]))),
        // SF_4(D1, D2, L, w): Two parallel cylinders (D1, D2, length L) center spacing w in infinite medium
        4 => (2.0 * Math.PI * a[2]) / Math.Max(1e-9, Math.Acosh(Math.Max(1.0001, (4.0 * a[3] * a[3] - a[0] * a[0] - a[1] * a[1]) / (2.0 * a[0] * a[1])))),
        // SF_5(D, w, L): Circular cylinder (D) centered in square solid (side w, length L)
        5 => (2.0 * Math.PI * a[2]) / Math.Max(1e-9, Math.Log(Math.Max(1.01, 1.08 * a[1] / a[0]))),
        // SF_6(D, L, z): Cylinder centered in semi-infinite medium (L >> D, z > 1.5 D)
        6 => (2.0 * Math.PI * a[1]) / Math.Max(1e-9, Math.Log(Math.Max(1.01, 4.0 * a[2] / a[0]))),
        // SF_7(D): Thin circular disk on surface of semi-infinite medium
        7 => 2.0 * a[0],
        // SF_8(L): Edge of two adjoining walls of equal thickness (L = edge length)
        8 => 0.54 * a[0],
        // SF_9(t): Corner of three walls of thickness t
        9 => 0.15 * a[0],
        // SF_10(r1, r2, L): Eccentric cylinders (eccentricity e = a[3] if supplied, else concentric)
        10 => a.Length >= 4
            ? (2.0 * Math.PI * a[2]) / Math.Max(1e-9, Math.Acosh(Math.Max(1.0001, (a[0] * a[0] + a[1] * a[1] - a[3] * a[3]) / (2.0 * a[0] * a[1]))))
            : (2.0 * Math.PI * a[2]) / Math.Max(1e-9, Math.Log(Math.Max(1.0001, a[1] / a[0]))),
        _ => throw new ArgumentException($"Unsupported shape factor SF_{id}.")
    };

    /// <summary>
    /// Exact eigenseries transient 1D conduction dimensionless temperature theta*(x*, Fo, Bi)
    /// for Plane Wall (geom=0), Infinite Cylinder (geom=1), or Sphere (geom=2).
    /// </summary>
    public static double TransientConductionTheta(int geom, double xStar, double fo, double bi)
    {
        if (fo <= 0.0) return 1.0;
        bi = Math.Max(1e-6, bi);
        xStar = Math.Clamp(Math.Abs(xStar), 0.0, 1.0);
        double sum = 0.0;
        const int nTerms = 30;
        for (int n = 1; n <= nTerms; n++)
        {
            double zeta;
            double cN;
            double modeVal;
            if (geom == 0) // Plane wall: zeta*tan(zeta) = Bi
            {
                double lo = (n - 1) * Math.PI + 1e-7;
                double hi = (n - 0.5) * Math.PI - 1e-7;
                zeta = BisectRoot(lo, hi, z => z * Math.Tan(z) - bi);
                cN = (4.0 * Math.Sin(zeta)) / (2.0 * zeta + Math.Sin(2.0 * zeta));
                modeVal = Math.Cos(zeta * xStar);
            }
            else if (geom == 1) // Infinite cylinder: zeta * J1(zeta) / J0(zeta) = Bi
            {
                double lo = (n - 1) * Math.PI + 1e-5;
                double hi = n * Math.PI - 1e-5;
                // Find bracket around nth zero of J0
                double j0ZeroPrev = n == 1 ? 1e-5 : (n - 1.25) * Math.PI;
                double j0ZeroCur = (n - 0.25) * Math.PI;
                lo = j0ZeroPrev; hi = j0ZeroCur;
                zeta = BisectRoot(lo, hi, z => z * MathNet.Numerics.SpecialFunctions.BesselJ(1, z) - bi * MathNet.Numerics.SpecialFunctions.BesselJ(0, z));
                double j0z = MathNet.Numerics.SpecialFunctions.BesselJ(0, zeta);
                double j1z = MathNet.Numerics.SpecialFunctions.BesselJ(1, zeta);
                cN = (2.0 / zeta) * j1z / Math.Max(1e-15, j0z * j0z + j1z * j1z);
                modeVal = MathNet.Numerics.SpecialFunctions.BesselJ(0, zeta * xStar);
            }
            else // Sphere: 1 - zeta*cot(zeta) = Bi  <=>  zeta*cos(zeta) + (Bi - 1)*sin(zeta) = 0
            {
                double lo = (n - 1) * Math.PI + 1e-7;
                double hi = n * Math.PI - 1e-7;
                zeta = BisectRoot(lo, hi, z => z * Math.Cos(z) + (bi - 1.0) * Math.Sin(z));
                cN = (4.0 * (Math.Sin(zeta) - zeta * Math.Cos(zeta))) / (2.0 * zeta - Math.Sin(2.0 * zeta));
                modeVal = xStar < 1e-7 ? 1.0 : Math.Sin(zeta * xStar) / (zeta * xStar);
            }
            double term = cN * Math.Exp(-zeta * zeta * fo) * modeVal;
            sum += term;
            if (Math.Abs(term) < 1e-12 && n > 3) break;
        }
        return Math.Clamp(sum, 0.0, 1.0);
    }

    // =========================================================================
    // 3. ASME B36.10M Pipe Dimensions, TEMA Fouling Factors & Emissivity Tables
    // =========================================================================

    // Standard ASME B36.10M nominal pipe sizes: (OD_mm, Sch40_wall_mm, Sch80_wall_mm, Sch10_wall_mm, Sch160_wall_mm)
    private static readonly Dictionary<string, (double OdMm, double Sch40, double Sch80, double Sch10, double Sch160)> AsmePipes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["1/8"]  = (10.29, 1.73, 2.41, 1.24, 2.41),
            ["1/4"]  = (13.72, 2.24, 3.02, 1.65, 3.02),
            ["3/8"]  = (17.15, 2.31, 3.20, 1.65, 3.20),
            ["1/2"]  = (21.34, 2.77, 3.73, 2.11, 4.78),
            ["3/4"]  = (26.67, 2.87, 3.91, 2.11, 5.56),
            ["1"]    = (33.40, 3.38, 4.55, 2.77, 6.35),
            ["1.25"] = (42.16, 3.56, 4.85, 2.77, 6.35),
            ["1.5"]  = (48.26, 3.68, 5.08, 2.77, 7.14),
            ["2"]    = (60.33, 3.91, 5.54, 2.77, 8.74),
            ["2.5"]  = (73.03, 5.16, 7.01, 3.05, 9.53),
            ["3"]    = (88.90, 5.49, 7.62, 3.05, 11.13),
            ["3.5"]  = (101.60, 5.74, 8.08, 3.05, 11.13),
            ["4"]    = (114.30, 6.02, 8.56, 3.05, 13.49),
            ["5"]    = (141.30, 6.55, 9.53, 3.40, 15.88),
            ["6"]    = (168.28, 7.11, 10.97, 3.40, 18.26),
            ["8"]    = (219.08, 8.18, 12.70, 3.76, 23.01),
            ["10"]   = (273.05, 9.27, 15.09, 4.19, 28.58),
            ["12"]   = (323.85, 10.31, 17.48, 4.57, 33.32),
            ["14"]   = (355.60, 11.13, 19.05, 6.35, 35.71),
            ["16"]   = (406.40, 12.70, 21.44, 6.35, 40.49),
            ["18"]   = (457.20, 14.27, 23.83, 6.35, 45.24),
            ["20"]   = (508.00, 15.09, 26.19, 6.35, 50.01),
            ["24"]   = (609.60, 17.48, 30.96, 6.35, 59.54)
        };

    /// <summary>CALL PipeDimensions(NPS$, Schedule$ : D_o, D_i, t_wall) in meters (SI) or ft (Eng).</summary>
    public static double[] PipeDimensions(string nps, string schedule, UnitSystemConfig units)
    {
        string key = (nps ?? "2").Trim().Trim('\'', '"').Replace(" ", "").Replace("1-1/4", "1.25").Replace("1-1/2", "1.5").Replace("2-1/2", "2.5").Replace("3-1/2", "3.5");
        if (!AsmePipes.TryGetValue(key, out var p))
            throw new ArgumentException($"Unknown ASME B36.10M nominal pipe size '{nps}'.");
        string sch = (schedule ?? "40").Trim().Trim('\'', '"').ToUpperInvariant().Replace("SCH", "").Replace(" ", "");
        double tMm = sch switch
        {
            "10" or "10S" => p.Sch10,
            "80" or "80S" or "XS" => p.Sch80,
            "160" or "XXS" => p.Sch160,
            _ => p.Sch40
        };
        double scale = units.IsSI ? 1e-3 : 1.0 / 304.8; // meters (SI) or feet (Eng)
        double dO = p.OdMm * scale;
        double tW = tMm * scale;
        return new[] { dO, dO - 2.0 * tW, tW };
    }

    /// <summary>TEMA standard fouling resistance R_f [m^2-K/W].</summary>
    public static double FoulingFactor(string fluidDesc)
    {
        string f = (fluidDesc ?? "water").Trim().Trim('\'', '"').ToLowerInvariant();
        if (f.Contains("seawater") || f.Contains("sea")) return 0.0001;
        if (f.Contains("boiler") || f.Contains("distilled") || f.Contains("demin")) return 0.00009;
        if (f.Contains("city") || f.Contains("treated")) return 0.00018;
        if (f.Contains("river") || f.Contains("muddy")) return 0.00053;
        if (f.Contains("cooling") || f.Contains("tower")) return 0.00035;
        if (f.Contains("refrigerant") && f.Contains("vapor")) return 0.00035;
        if (f.Contains("refrigerant")) return 0.00018;
        if (f.Contains("steam")) return 0.00009;
        if (f.Contains("air") || f.Contains("gas") || f.Contains("exhaust")) return 0.00035;
        if (f.Contains("fuel") || f.Contains("crude")) return 0.00088;
        if (f.Contains("oil") || f.Contains("hydraulic") || f.Contains("transformer")) return 0.00018;
        if (f.Contains("brine")) return 0.00018;
        return 0.0002;
    }

    private static readonly Dictionary<string, double> SurfaceEmissivities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aluminum_polished"] = 0.04, ["aluminum_anodized"] = 0.82, ["aluminum_oxidized"] = 0.25, ["aluminum"] = 0.09,
        ["copper_polished"] = 0.03, ["copper_oxidized"] = 0.65, ["copper"] = 0.05,
        ["steel_polished"] = 0.07, ["steel_oxidized"] = 0.79, ["stainless_steel"] = 0.17, ["stainless_304"] = 0.17,
        ["iron_cast"] = 0.44, ["iron_oxidized"] = 0.74, ["gold_polished"] = 0.02, ["silver_polished"] = 0.02,
        ["nickel_polished"] = 0.05, ["chromium_polished"] = 0.08, ["titanium"] = 0.20, ["tungsten"] = 0.04,
        ["brass_polished"] = 0.03, ["brass_oxidized"] = 0.60, ["black_paint"] = 0.96, ["white_paint"] = 0.91,
        ["glass"] = 0.92, ["brick"] = 0.93, ["concrete"] = 0.92, ["wood"] = 0.90, ["paper"] = 0.93,
        ["ice"] = 0.97, ["snow"] = 0.85, ["water"] = 0.96, ["soil"] = 0.94, ["rubber"] = 0.95,
        ["asphalt"] = 0.93, ["skin"] = 0.98, ["carbon_graphite"] = 0.85, ["blackbody"] = 1.00
    };

    public static double Emissivity(string surface, double T = 300.0)
    {
        string s = (surface ?? "blackbody").Trim().Trim('\'', '"').Replace(" ", "_").Replace("-", "_");
        if (SurfaceEmissivities.TryGetValue(s, out double eps)) return eps;
        foreach (var kvp in SurfaceEmissivities)
            if (s.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase) || kvp.Key.Contains(s, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        return 0.85;
    }

    // =========================================================================
    // 4. Mechanical Design: Cross-Section Inertia & Stress Concentration (Pilkey)
    // =========================================================================

    public static double[] InertiaRect(double b, double h)
    {
        double area = b * h;
        double ix = b * h * h * h / 12.0;
        double iy = h * b * b * b / 12.0;
        return new[] { area, ix, iy, ix + iy };
    }

    public static double[] InertiaCircle(double d)
    {
        double area = 0.25 * Math.PI * d * d;
        double ix = Math.PI * Math.Pow(d, 4) / 64.0;
        return new[] { area, ix, ix, 2.0 * ix };
    }

    public static double[] InertiaHollowCircle(double dO, double dI)
    {
        double area = 0.25 * Math.PI * (dO * dO - dI * dI);
        double ix = Math.PI * (Math.Pow(dO, 4) - Math.Pow(dI, 4)) / 64.0;
        return new[] { area, ix, ix, 2.0 * ix };
    }

    public static double[] InertiaIBeam(double b, double h, double tF, double tW)
    {
        double hW = Math.Max(0.0, h - 2.0 * tF);
        double area = 2.0 * b * tF + hW * tW;
        double ix = (b * Math.Pow(h, 3) - (b - tW) * Math.Pow(hW, 3)) / 12.0;
        double iy = (2.0 * tF * Math.Pow(b, 3) + hW * Math.Pow(tW, 3)) / 12.0;
        return new[] { area, ix, iy, ix + iy };
    }

    /// <summary>Pilkey / Peterson Kt for finite-width plate (width W) with central circular hole (diameter d) in tension.</summary>
    public static double ScfHolePlate(double d, double W)
    {
        double r = Math.Clamp(d / Math.Max(1e-9, W), 0.0, 0.99);
        return 3.0 - 3.14 * r + 3.667 * r * r - 1.527 * r * r * r;
    }

    /// <summary>Pilkey / Peterson Kt for stepped cylindrical shaft (D -> d, fillet radius r) in bending.</summary>
    public static double ScfFilletShaft(double D, double d, double r)
    {
        double ratioD = Math.Clamp(D / Math.Max(1e-9, d), 1.01, 6.0);
        double ratioR = Math.Clamp(r / Math.Max(1e-9, d), 0.005, 0.5);
        double c1 = 0.947 + 1.206 * Math.Sqrt(2.0 * (ratioD - 1.0) / ratioD) - 0.131 * (ratioD - 1.0) / ratioD;
        double c2 = -0.20 - 0.15 * Math.Log(ratioD);
        return Math.Max(1.0, c1 * Math.Pow(ratioR, c2));
    }

    /// <summary>Pilkey / Peterson Kt for double edge U-notched plate (width W, net width w, notch radius r) in tension.</summary>
    public static double ScfNotchPlate(double W, double w, double r)
    {
        double h = Math.Max(0.0, 0.5 * (W - w));
        double hOverR = Math.Max(0.0, h / Math.Max(1e-9, r));
        double ktInf = 1.0 + 2.0 * Math.Sqrt(hOverR);
        double ratio = Math.Clamp(w / Math.Max(1e-9, W), 0.05, 1.0);
        return Math.Max(1.0, 1.0 + (ktInf - 1.0) * Math.Pow(ratio, 0.45));
    }

    // =========================================================================
    // 5. NIST ITS-90 Thermocouple Reference Polynomials (Types E, J, K, T, N, R, S, B)
    //    Reference: NIST Monograph 175 (ITS-90 Thermocouple Database, Public Domain)
    // =========================================================================

    private static double EvalPoly(double x, double[] c)
    {
        double sum = 0.0;
        for (int i = c.Length - 1; i >= 0; i--)
            sum = sum * x + c[i];
        return sum;
    }

    /// <summary>NIST ITS-90 thermocouple EMF in millivolts [mV] given temperature T (in active UnitSystem, ref 0 C).</summary>
    public static double VoltTC(string tcType, double tInUnits, UnitSystemConfig units)
    {
        double tC = ThermophysicalProperties.ToKelvin(tInUnits, units) - 273.15;
        string ty = (tcType ?? "K").Trim().Trim('\'', '"').ToUpperInvariant();
        if (ty.StartsWith("TYPE")) ty = ty[4..].Trim();

        return ty switch
        {
            "K" => tC >= 0.0
                ? EvalPoly(tC, new[] {
                    -1.7600413686e-2, 3.8921204975e-2, 1.8558770032e-5, -9.9457592874e-8,
                    3.1840945719e-10, -5.6072844889e-13, 5.6075059059e-16, -3.2020720003e-19,
                    9.7151147152e-23, -1.2104721275e-26 })
                  + 0.1185976 * Math.Exp(-0.1183432e-3 * (tC - 126.9686) * (tC - 126.9686))
                : EvalPoly(tC, new[] {
                    0.0, 3.9450128025e-2, 2.3622373598e-5, -3.2858906784e-7,
                    -4.9904828777e-9, -6.7509059173e-11, -5.7410327428e-13, -3.1088872894e-15,
                    -1.0451609365e-17, -1.9889266878e-20, -1.6322697486e-23 }),

            "J" => EvalPoly(tC, new[] {
                0.0, 5.0381187815e-2, 3.0475836930e-5, -8.5681065720e-8,
                1.3228195295e-10, -1.7052958337e-13, 2.0948090697e-16, -1.2538395336e-19, 1.5631725697e-23 }),

            "T" => tC >= 0.0
                ? EvalPoly(tC, new[] {
                    0.0, 3.8748106364e-2, 3.3292227880e-5, 2.0618243404e-7,
                    -2.1882256846e-9, 1.0996880928e-11, -3.0815758772e-14, 4.5479135290e-17, -2.7512901673e-20 })
                : EvalPoly(tC, new[] {
                    0.0, 3.8748106364e-2, 4.4194434347e-5, 1.1844323105e-7,
                    2.0032973554e-8, 9.0138019559e-10, 2.2651156593e-11, 3.6071154205e-13, 3.8493939883e-15 }),

            "E" => EvalPoly(tC, new[] {
                0.0, 5.8665508710e-2, 4.5032275582e-5, 2.8908407212e-8,
                -3.3056896652e-10, 6.5024403270e-13, -1.9197495504e-16, -1.2536600497e-18, 2.1489217569e-21, -1.4388041782e-24 }),

            "N" => EvalPoly(tC, new[] {
                0.0, 2.5929394601e-2, 1.5710141880e-5, 4.3825627237e-8,
                -2.5261169794e-10, 6.4311819339e-13, -1.0063471519e-15, 9.9745338992e-19, -6.0863245607e-22, 2.0849229339e-25 }),

            "R" => EvalPoly(tC, new[] {
                0.0, 5.28961729765e-3, 1.39166589782e-5, -2.38855693017e-8,
                3.56916001063e-11, -4.62347666298e-14, 5.00777441034e-17, -3.73105886191e-20, 1.57716482367e-23, -2.81038625251e-27 }),

            "S" => EvalPoly(tC, new[] {
                0.0, 5.40313308631e-3, 1.25934289740e-5, -2.32477968689e-8,
                3.22028823036e-11, -3.31465196389e-14, 2.55744251786e-17, -1.25068871393e-20, 2.71443176145e-24 }),

            "B" => EvalPoly(tC, new[] {
                0.0, -2.4650818346e-4, 5.9040421171e-6, -1.3257931636e-9,
                1.5668291901e-12, -1.6944529240e-15, 6.2990347094e-19 }),

            _ => throw new ArgumentException($"Unsupported thermocouple type '{tcType}'. Supported: E, J, K, T, N, R, S, B.")
        };
    }

    /// <summary>Inverse NIST ITS-90 thermocouple temperature given EMF in mV (in active UnitSystem).</summary>
    public static double TempTC(string tcType, double emfMv, UnitSystemConfig units)
    {
        string ty = (tcType ?? "K").Trim().Trim('\'', '"').ToUpperInvariant();
        if (ty.StartsWith("TYPE")) ty = ty[4..].Trim();
        var cUnits = new UnitSystemConfig { TemperatureUnit = "C" };
        double lo = ty == "B" ? 20.0 : -200.0;
        double hi = ty switch { "T" => 400.0, "J" => 1200.0, "E" => 1000.0, "K" or "N" => 1372.0, _ => 1768.0 };
        double tC = BisectRoot(lo, hi, tc => VoltTC(ty, tc, cUnits) - emfMv);
        return ThermophysicalProperties.FromKelvin(tC + 273.15, units);
    }

    // =========================================================================
    // 6. Solid-State Physics & Mass Transfer: Debye(x) and Fuller_Diffusion
    // =========================================================================

    private static readonly double[] GlNodes =
    {
        -0.9894009349916499, -0.9445750230732326, -0.8656312023878318, -0.7554044083550030,
        -0.6178762444026438, -0.4580167776572274, -0.2816035507792589, -0.0950125098376374,
         0.0950125098376374,  0.2816035507792589,  0.4580167776572274,  0.6178762444026438,
         0.7554044083550030,  0.8656312023878318,  0.9445750230732326,  0.9894009349916499
    };

    private static readonly double[] GlWeights =
    {
        0.0271524594117541, 0.0622535239386479, 0.0951585116824928, 0.1246289712555339,
        0.1495959888165767, 0.1691565193950025, 0.1826034150449236, 0.1894506104550685,
        0.1894506104550685, 0.1826034150449236, 0.1691565193950025, 0.1495959888165767,
        0.1246289712555339, 0.0951585116824928, 0.0622535239386479, 0.0271524594117541
    };

    /// <summary>Debye function D_3(x) = (3 / x^3) * integral_0^x (t^3 / (e^t - 1)) dt.</summary>
    public static double Debye(double x)
    {
        if (x <= 1e-6) return 1.0 - 0.375 * x + 0.05 * x * x;
        if (x > 40.0) return (Math.PI * Math.PI * Math.PI * Math.PI / 5.0) / (x * x * x);
        double half = 0.5 * x;
        double sum = 0.0;
        for (int i = 0; i < GlNodes.Length; i++)
        {
            double t = half * (GlNodes[i] + 1.0);
            double f = t < 1e-6 ? t * t : (t * t * t) / (Math.Exp(t) - 1.0);
            sum += GlWeights[i] * f;
        }
        return (3.0 / (x * x * x)) * half * sum;
    }

    private static readonly Dictionary<string, (double M, double VDiff)> FullerSpecies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AIR"] = (28.97, 19.7), ["H2"] = (2.016, 6.12), ["HE"] = (4.003, 2.67), ["N2"] = (28.013, 18.5),
        ["O2"] = (31.999, 16.3), ["AR"] = (39.948, 16.2), ["CO"] = (28.010, 18.0), ["CO2"] = (44.010, 26.9),
        ["H2O"] = (18.015, 13.1), ["WATER"] = (18.015, 13.1), ["NH3"] = (17.031, 20.7), ["AMMONIA"] = (17.031, 20.7),
        ["CH4"] = (16.043, 25.14), ["METHANE"] = (16.043, 25.14), ["C2H6"] = (30.069, 45.66),
        ["C3H8"] = (44.096, 66.18), ["SO2"] = (64.064, 41.8), ["NO"] = (30.006, 11.17), ["N2O"] = (44.013, 35.9),
        ["CL2"] = (70.906, 38.4), ["CH3OH"] = (32.042, 31.25), ["METHANOL"] = (32.042, 31.25),
        ["C2H5OH"] = (46.068, 51.77), ["ETHANOL"] = (46.068, 51.77), ["C6H6"] = (78.114, 90.96), ["BENZENE"] = (78.114, 90.96)
    };

    /// <summary>Fuller-Schettler-Giddings (1966) binary gas diffusion coefficient D_AB [m^2/s].</summary>
    public static double FullerDiffusion(string gas1, string gas2, double T, double P, UnitSystemConfig units)
    {
        string g1 = (gas1 ?? "Air").Trim().Trim('\'', '"').ToUpperInvariant();
        string g2 = (gas2 ?? "H2O").Trim().Trim('\'', '"').ToUpperInvariant();
        var (m1, v1) = FullerSpecies.TryGetValue(g1, out var s1) ? s1 : (ThermophysicalProperties.GetMolarMass(g1), 25.0);
        var (m2, v2) = FullerSpecies.TryGetValue(g2, out var s2) ? s2 : (ThermophysicalProperties.GetMolarMass(g2), 25.0);
        double tK = ThermophysicalProperties.ToKelvin(T, units);
        double pBar = Math.Max(1e-5, ThermophysicalProperties.ToPa(P, units) / 1e5);
        double mAB = 2.0 / (1.0 / m1 + 1.0 / m2);
        // Fuller correlation: D_AB [cm^2/s] = 1e-3 * T^1.75 * sqrt(1/M1 + 1/M2) / (P_atm * (v1^(1/3) + v2^(1/3))^2)
        double pAtm = pBar / 1.01325;
        double dCm2S = 1e-3 * Math.Pow(tK, 1.75) * Math.Sqrt(2.0 / mAB) / (pAtm * Math.Pow(Math.Cbrt(v1) + Math.Cbrt(v2), 2));
        return dCm2S * 1e-4; // m^2/s
    }

    private static double BisectRoot(double lo, double hi, Func<double, double> f)
    {
        double fLo = f(lo);
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            double fMid = f(mid);
            if (Math.Abs(fMid) < 1e-12) return mid;
            if ((fLo < 0 && fMid < 0) || (fLo > 0 && fMid > 0)) { lo = mid; fLo = fMid; }
            else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    // =========================================================================
    // 7. Kays & London Compact Heat Exchanger Library (CHX_geom/h/DELTAp_finned_tube)
    //    Reference: Kays & London, Compact Heat Exchangers (3rd Ed., 1984)
    // =========================================================================

    private readonly record struct ChxFinnedTubeGeom(
        double Do, double FinPitch, double Dh, double FinThk, double Sigma, double Alpha, double AfinOverA,
        double CJ, double MJ, double CF, double MF);

    private static readonly Dictionary<string, ChxFinnedTubeGeom> ChxSurfaces = new(StringComparer.OrdinalIgnoreCase)
    {
        // Kays & London Fig 10-80..10-90 circular/flat finned-tube surfaces (SI: m, 1/m, m^2/m^3)
        ["fc_tubes_sCF-775-58T"] = new(0.01717, 305.0, 0.00348, 0.0004064, 0.481, 554.0, 0.950, 0.165, -0.36, 0.48, -0.32),
        ["fc_tubes_sCF-88-10J"]  = new(0.02601, 346.0, 0.00403, 0.000305,  0.439, 437.0, 0.925, 0.175, -0.37, 0.52, -0.33),
        ["fc_tubes_sCF-734"]     = new(0.00965, 289.0, 0.00470, 0.000457,  0.538, 459.0, 0.892, 0.155, -0.35, 0.44, -0.30),
        ["fc_tubes_s80-38T"]     = new(0.01021, 315.0, 0.00363, 0.000330,  0.534, 587.0, 0.913, 0.160, -0.36, 0.46, -0.31),
        ["fc_tubes_s775-58T"]    = new(0.01717, 305.0, 0.00348, 0.0004064, 0.481, 554.0, 0.950, 0.165, -0.36, 0.48, -0.32)
    };

    private static ChxFinnedTubeGeom GetChxGeom(string hxType)
    {
        string key = (hxType ?? "").Trim().Trim('\'', '"');
        if (ChxSurfaces.TryGetValue(key, out var g)) return g;
        foreach (var kvp in ChxSurfaces)
            if (key.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase) || kvp.Key.Contains(key, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        return ChxSurfaces["fc_tubes_sCF-775-58T"];
    }

    public static double[] ChxGeomFinnedTube(string hxType)
    {
        var g = GetChxGeom(hxType);
        return new[] { g.Do, g.FinPitch, g.Dh, g.FinThk, g.Sigma, g.Alpha, g.AfinOverA };
    }

    public static double[] ChxHFinnedTube(string hxType, double mDot, double aFr, string fluid, double T, double P, UnitSystemConfig units)
    {
        var g = GetChxGeom(hxType);
        var (_, cp, mu, _, pr, _) = GetTransportSI(fluid, T, P, units);
        double aMin = Math.Max(1e-6, g.Sigma * aFr);
        double gMass = Math.Abs(mDot) / aMin;
        double re = Math.Max(50.0, gMass * g.Dh / mu);
        double jColburn = g.CJ * Math.Pow(re, g.MJ);
        double stPr23 = jColburn;
        double h = stPr23 * gMass * cp / Math.Pow(Math.Max(0.1, pr), 2.0 / 3.0);
        return new[] { h };
    }

    public static double[] ChxDeltaPFinnedTube(
        string hxType, double mDot, double aFr, double L, string fluid, double tIn, double tOut, double P, UnitSystemConfig units)
    {
        var g = GetChxGeom(hxType);
        double tAvg = 0.5 * (tIn + tOut);
        var (rhoIn, _, _, _, _, _) = GetTransportSI(fluid, tIn, P, units);
        var (rhoOut, _, _, _, _, _) = GetTransportSI(fluid, tOut, P, units);
        var (rhoAvg, _, mu, _, _, _) = GetTransportSI(fluid, tAvg, P, units);
        double aMin = Math.Max(1e-6, g.Sigma * aFr);
        double gMass = Math.Abs(mDot) / aMin;
        double re = Math.Max(50.0, gMass * g.Dh / mu);
        double fFanning = g.CF * Math.Pow(re, g.MF);
        double kc = 0.4 * (1.0 - g.Sigma * g.Sigma);
        double ke = (1.0 - g.Sigma) * (1.0 - g.Sigma);
        double ratioArea = g.Alpha * L / Math.Max(1e-4, g.Sigma);
        double dpPa = (gMass * gMass / (2.0 * rhoIn)) * (
            (kc + 1.0 - g.Sigma * g.Sigma)
            + 2.0 * (rhoIn / rhoOut - 1.0)
            + fFanning * ratioArea * (rhoIn / rhoAvg)
            - (1.0 - g.Sigma * g.Sigma - ke) * (rhoIn / rhoOut));
        return new[] { ThermophysicalProperties.FromPa(Math.Max(0.0, dpPa), units) };
    }

    // =========================================================================
    // 8. Native EES CALL PYTHON(Script$, in1, in2, ... : out1, out2, ...)
    // =========================================================================

    public static double[] ExecutePythonCall(
        string scriptName,
        double[] numericInputs,
        string stringInput,
        string? baseDirectory)
    {
        string clean = (scriptName ?? "").Trim().Trim('\'', '"');
        string? resolved = ResolvePythonScriptPath(clean, baseDirectory);
        if (resolved == null)
            throw new FileNotFoundException($"CALL PYTHON script '{clean}' not found in Userlib/Python or model directory.");

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "python3",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(resolved);

        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to launch python3 for CALL PYTHON.");

        proc.StandardInput.WriteLine(stringInput ?? "");
        proc.StandardInput.WriteLine("0"); // EES normal evaluation mode = 0
        foreach (double v in numericInputs)
            proc.StandardInput.WriteLine(v.ToString("G17", System.Globalization.CultureInfo.InvariantCulture));
        proc.StandardInput.Close();

        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(5000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"CALL PYTHON('{clean}') exceeded 5s timeout.");
        }
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"CALL PYTHON('{clean}') exited {proc.ExitCode}: {stderr.Trim()}");

        var lines = stdout.Replace("\r\n", "\n").Split('\n');
        // EES Python protocol: line 0 = SR (message), line 1 = mode (0 = OK), lines 2.. = numeric outputs
        if (lines.Length >= 2 && int.TryParse(lines[1].Trim(), out int retMode) && retMode != 0)
            throw new InvalidOperationException($"CALL PYTHON('{clean}') error (mode={retMode}): {lines[0].Trim()}");

        var outs = new List<double>();
        for (int i = 2; i < lines.Length; i++)
        {
            string s = lines[i].Trim();
            if (string.IsNullOrEmpty(s)) continue;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val))
                outs.Add(val);
        }
        return outs.ToArray();
    }

    private static string? ResolvePythonScriptPath(string scriptName, string? baseDir)
    {
        if (File.Exists(scriptName)) return Path.GetFullPath(scriptName);
        var searchDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            searchDirs.Add(baseDir);
            searchDirs.Add(Path.Combine(baseDir, "Python"));
            searchDirs.Add(Path.Combine(baseDir, "Userlib", "Python"));
            string? parent = Directory.GetParent(baseDir)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent))
            {
                searchDirs.Add(Path.Combine(parent, "Python"));
                searchDirs.Add(Path.Combine(parent, "Userlib", "Python"));
            }
        }
        string? envDir = Environment.GetEnvironmentVariable("LSE_USERLIB_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            searchDirs.Add(envDir);
            searchDirs.Add(Path.Combine(envDir, "Python"));
        }
        searchDirs.Add(Path.Combine(AppContext.BaseDirectory, "Userlib", "Python"));

        foreach (var d in searchDirs)
        {
            if (!Directory.Exists(d)) continue;
            string direct = Path.Combine(d, scriptName);
            if (File.Exists(direct)) return direct;
            // Case-insensitive match on Linux (e.g. 'MDAS.pyw' vs 'mdas.pyw')
            foreach (var f in Directory.EnumerateFiles(d))
                if (string.Equals(Path.GetFileName(f), scriptName, StringComparison.OrdinalIgnoreCase))
                    return f;
        }
        return null;
    }
}
