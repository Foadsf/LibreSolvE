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
        var siUnits = new UnitSystemConfig { TemperatureUnit = "K", PressureUnit = "Pa", EnergyUnit = "J", MassBasis = "mass" };
        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        double pPa = ThermophysicalProperties.ToPa(pInUnits, units);
        var siSnap = ThermophysicalProperties.GetFullStateSnapshot(fluid,
            IncompressibleLibrary.TryGet(fluid, out var liquid, out var named) && liquid.IsSolution && named == null
                ? new Dictionary<string, double> { ["T"] = tK, ["C"] = pInUnits }       // like EES, the libraries take a brine's concentration in place of the pressure
                : new Dictionary<string, double> { ["T"] = tK, ["P"] = pPa }, siUnits);
        double mu = siSnap.Viscosity, k = siSnap.Conductivity, cp = siSnap.Cp, rho = siSnap.Density;
        if (!(mu > 0 && k > 0 && cp > 0 && rho > 0))
            throw new ArgumentException($"There is no viscosity or conductivity for {fluid} at this state, which the correlation needs.");
        double pr = cp * mu / k;
        double beta = siSnap.VolExpCoef;
        return (rho, cp, mu, k, pr, beta);
    }

    // The EES libraries take lengths in ft, velocities in ft/min and flows in lb_m/hr when the unit system is English.
    private static double Length(double x, UnitSystemConfig u) => u.IsSI ? x : x * 0.3048;
    private static double Velocity(double x, UnitSystemConfig u) => u.IsSI ? x : x * 0.3048 / 60;
    private static double MassFlow(double x, UnitSystemConfig u) => u.IsSI ? x : x * 0.45359237 / 3600;
    private static double HeatTransferCoefficient(double h, UnitSystemConfig u) => u.IsSI ? h : h / 5.678263341;
    private static double HeatFlux(double q, UnitSystemConfig u) => u.IsSI ? q : q / 3.154590745;
    private static double Force(double f, UnitSystemConfig u) => u.IsSI ? f : f / 4.4482216152605;
    private static double Stress(double p, UnitSystemConfig u) => u.IsSI ? p : p / 6894.757293168;

    /// <summary>
    /// CALL PipeFlow(Fluid$, T, P, m_dot, D, L, RelRough : h_T, h_H, DELTAP, Nusselt_T, f, Re): averages over a pipe of length L,
    /// developing flow included, with the correlations of EES's Internal Flow library.
    /// </summary>
    public static double[] PipeFlow(
        string fluid, double T, double P, double mDot, double D, double L, double relRough, UnitSystemConfig units)
    {
        if (!(D > 0 && L > 0 && mDot > 0)) throw new ArgumentException("PipeFlow needs a positive flow, diameter and length.");
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, T, P, units);
        double d = Length(D, units), l = Length(L, units), m = MassFlow(mDot, units);
        double re = 4 * m / (Math.PI * d * mu);
        var (nuT, nuH, f) = PipeFlowNumbers(re, pr, l / d, relRough);
        double u = m / (rho * 0.25 * Math.PI * d * d);
        double dp = f * (l / d) * 0.5 * rho * u * u;
        return new[] { HeatTransferCoefficient(nuT * k / d, units), HeatTransferCoefficient(nuH * k / d, units), ThermophysicalProperties.FromPa(dp, units), nuT, f, re };
    }

    /// <summary>
    /// Average Nusselt numbers (constant wall temperature, constant flux) and Darcy friction factor of a pipe. Laminar below Re = 2300,
    /// turbulent above 3000 and linear in between.
    /// </summary>
    public static (double NuT, double NuH, double F) PipeFlowNumbers(double re, double pr, double lOverD, double relRough)
    {
        if (relRough < 0 || relRough > 0.05) throw new ArgumentException("The relative roughness of a pipe must be between 0 and 0.05.");
        if (re <= 2300) return LaminarPipe(re, pr, lOverD);
        if (re > 5e6) PropertyNotes.Add($"PipeFlow is used at Re = {re:G4}; its Nusselt number is valid up to 5e6.");
        if (re > 3000) return TurbulentPipe(re, pr, lOverD, relRough);
        var a = LaminarPipe(2300, pr, lOverD);
        var b = TurbulentPipe(3000, pr, lOverD, relRough);
        double w = (re - 2300) / 700;
        return (a.NuT + w * (b.NuT - a.NuT), a.NuH + w * (b.NuH - a.NuH), a.F + w * (b.F - a.F));
    }

    /// <summary>Shah and London (1978) apparent friction; Nellis and Klein's fits to Hornbeck's developing-flow Nusselt numbers.</summary>
    private static (double NuT, double NuH, double F) LaminarPipe(double re, double pr, double lOverD)
    {
        double x = lOverD / re, gz = re * pr / lOverD, entry = 3.44 / Math.Sqrt(x);
        double f = 4 / re * (entry + (1.25 / (4 * x) + 16 - entry) / (1 + 0.00021 / (x * x)));
        double nuT = 3.66 + (0.049 + 0.02 / pr) * Math.Pow(gz, 1.12) / (1 + 0.065 * Math.Pow(gz, 0.7));
        double nuH = 4.36 + (0.1156 + 0.08569 / Math.Pow(pr, 0.4)) * gz / (1 + 0.1158 * Math.Pow(gz, 0.6));
        return (nuT, nuH, f);
    }

    /// <summary>
    /// Friction of Li, Seem and Li (2011) in smooth and Offor and Alabi (2016) in rough pipes; Gnielinski (1976) for heat transfer,
    /// blended with Notter and Sleicher (1972) for liquid metals; 1 + (D/L)^0.7 for the entrance.
    /// </summary>
    private static (double NuT, double NuH, double F) TurbulentPipe(double re, double pr, double lOverD, double relRough)
    {
        double ln = Math.Log(re);
        double f = relRough > 1e-5
            ? Math.Pow(-2 * Math.Log10(relRough / 3.71 - 1.975 / re * Math.Log(Math.Pow(relRough / 3.93, 1.092) + 7.627 / (re + 395.9))), -2)
            : 4 * (-0.001570232 / ln + 0.394203137 / (ln * ln) + 2.534153311 / (ln * ln * ln));
        double nu = f / 8 * (re - 1000) * pr / (1 + 12.7 * Math.Sqrt(f / 8) * (Math.Pow(pr, 2.0 / 3.0) - 1));
        if (pr < 0.5)
        {
            double metal = 4.8 + 0.0156 * Math.Pow(re, 0.85) * Math.Pow(pr, 0.93);
            nu = pr < 0.1 ? metal : metal + (pr - 0.1) / 0.4 * (nu - metal);
        }
        double entry = 1 + Math.Pow(1 / lOverD, 0.7);
        return (nu * entry, nu * entry, f * entry);
    }

    public static double ChurchillFrictionFactor(double re, double relRough)
    {
        re = Math.Max(1.0, re);
        double a = Math.Pow(2.457 * Math.Log(1.0 / (Math.Pow(7.0 / re, 0.9) + 0.27 * relRough)), 16);
        double b = Math.Pow(37530.0 / re, 16);
        return 8.0 * Math.Pow(Math.Pow(8.0 / re, 12) + 1.0 / Math.Pow(a + b, 1.5), 1.0 / 12.0);
    }

    /// <summary>
    /// CALL External_Flow_Plate(Fluid$, T_inf, T_s, P, u_inf, L : tau, h, C_f, Nusselt, Re): averages over a plate of length L. Laminar
    /// (Blasius; Churchill and Ozoe) up to Re = 5e5, then a turbulent boundary layer behind the laminar part.
    /// </summary>
    public static double[] ExternalFlowPlate(
        string fluid, double tInf, double tS, double P, double uInf, double L, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, 0.5 * (tInf + tS), P, units);
        double u = Velocity(uInf, units), l = Length(L, units), re = rho * u * l / mu;
        if (!(re > 0)) throw new ArgumentException("External_Flow_Plate needs a positive velocity and length.");
        const double critical = 5e5;
        double laminar = Math.Min(re, critical), grown = Math.Pow(Math.Max(re, critical), 6.0 / 7.0) - Math.Pow(critical, 6.0 / 7.0);
        double nu = 0.6774 * Math.Cbrt(pr) * Math.Sqrt(laminar) / Math.Pow(1 + Math.Pow(0.0468 / pr, 2.0 / 3.0), 0.25) + 0.0158 * Math.Cbrt(pr) * grown;
        double cf = (1.328 * Math.Sqrt(laminar) + 0.0315 * grown) / re;
        return new[] { Stress(cf * 0.5 * rho * u * u, units), HeatTransferCoefficient(nu * k / l, units), cf, nu, re };
    }

    /// <summary>
    /// CALL External_Flow_Cylinder(Fluid$, T_inf, T_s, P, u_inf, D : F_d per length, h, C_d, Nusselt, Re): Churchill and Bernstein (1977),
    /// drag from the curve fit in White (1991).
    /// </summary>
    public static double[] ExternalFlowCylinder(
        string fluid, double tInf, double tS, double P, double uInf, double D, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, 0.5 * (tInf + tS), P, units);
        double u = Velocity(uInf, units), d = Length(D, units), re = rho * u * d / mu;
        if (!(re > 0)) throw new ArgumentException("External_Flow_Cylinder needs a positive velocity and diameter.");
        double nu = 0.3 + 0.62 * Math.Sqrt(re) * Math.Cbrt(pr) / Math.Pow(1 + Math.Pow(0.4 / pr, 2.0 / 3.0), 0.25) * Math.Pow(1 + Math.Pow(re / 282000, 0.625), 0.8);
        double cd = 1.18 + 6.8 / Math.Pow(re, 0.89) + 1.96 / Math.Sqrt(re) - 0.0004 * re / (1 + 3.64e-7 * re * re);
        double force = cd * 0.5 * rho * u * u * d;
        return new[] { units.IsSI ? force : Force(force, units) * 0.3048, HeatTransferCoefficient(nu * k / d, units), cd, nu, re };
    }

    /// <summary>
    /// CALL External_Flow_Sphere(Fluid$, T_inf, T_s, P, u_inf, D : F_d, h, C_d, Nusselt, Re): Whitaker (1972) with every property at the film
    /// temperature, as EES does, and White's drag fit.
    /// </summary>
    public static double[] ExternalFlowSphere(
        string fluid, double tInf, double tS, double P, double uInf, double D, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, 0.5 * (tInf + tS), P, units);
        double u = Velocity(uInf, units), d = Length(D, units), re = rho * u * d / mu;
        if (!(re > 0)) throw new ArgumentException("External_Flow_Sphere needs a positive velocity and diameter.");
        double nu = 2 + (0.4 * Math.Sqrt(re) + 0.06 * Math.Pow(re, 2.0 / 3.0)) * Math.Pow(pr, 0.4);
        double cd = 24 / re + 6 / (1 + Math.Sqrt(re)) + 0.4;
        return new[] { Force(cd * 0.5 * rho * u * u * 0.25 * Math.PI * d * d, units), HeatTransferCoefficient(nu * k / d, units), cd, nu, re };
    }

    /// <summary>
    /// CALL FC_Plate_Vertical(Fluid$, T_s, T_inf, P, L : h, Nusselt, Ra)
    /// Churchill &amp; Chu (1975) all-Rayleigh natural convection on a vertical plate.
    /// </summary>
    public static double[] FreeConvPlateVertical(
        string fluid, double tS, double tInf, double P, double L, UnitSystemConfig units)
    {
        L = Length(L, units);
        double tFilm = 0.5 * (tS + tInf);
        var (rho, cp, mu, k, pr, beta) = GetTransportSI(fluid, tFilm, P, units);
        double dT = Math.Abs(ThermophysicalProperties.ToKelvin(tS, units) - ThermophysicalProperties.ToKelvin(tInf, units));
        double nuKin = mu / rho;
        double alpha = k / (rho * cp);
        double ra = Math.Max(1e-3, Gravity * beta * dT * L * L * L / (nuKin * alpha));
        double term = 0.825 + (0.387 * Math.Pow(ra, 1.0 / 6.0)) / Math.Pow(1.0 + Math.Pow(0.492 / pr, 9.0 / 16.0), 8.0 / 27.0);
        double nu = term * term;
        double h = nu * k / Math.Max(1e-6, L);
        return new[] { HeatTransferCoefficient(h, units), nu, ra };
    }

    /// <summary>
    /// CALL FC_Plate_Horizontal(Fluid$, T_s, T_inf, P, L_char : h, Nusselt, Ra)
    /// Lloyd-Moran / McAdams natural convection on a horizontal plate (L_char = Area / Perimeter).
    /// </summary>
    public static double[] FreeConvPlateHorizontal(
        string fluid, double tS, double tInf, double P, double lChar, UnitSystemConfig units)
    {
        lChar = Length(lChar, units);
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
        return new[] { HeatTransferCoefficient(h, units), nu, ra };
    }

    /// <summary>
    /// CALL FC_Cylinder(Fluid$, T_s, T_inf, P, D : h, Nusselt, Ra)
    /// Churchill &amp; Chu (1975) natural convection on a horizontal cylinder.
    /// </summary>
    public static double[] FreeConvCylinder(
        string fluid, double tS, double tInf, double P, double D, UnitSystemConfig units)
    {
        D = Length(D, units);
        double tFilm = 0.5 * (tS + tInf);
        var (rho, cp, mu, k, pr, beta) = GetTransportSI(fluid, tFilm, P, units);
        double dT = Math.Abs(ThermophysicalProperties.ToKelvin(tS, units) - ThermophysicalProperties.ToKelvin(tInf, units));
        double nuKin = mu / rho;
        double alpha = k / (rho * cp);
        double ra = Math.Max(1e-3, Gravity * beta * dT * D * D * D / (nuKin * alpha));
        double term = 0.60 + (0.387 * Math.Pow(ra, 1.0 / 6.0)) / Math.Pow(1.0 + Math.Pow(0.559 / pr, 9.0 / 16.0), 8.0 / 27.0);
        double nu = term * term;
        double h = nu * k / Math.Max(1e-6, D);
        return new[] { HeatTransferCoefficient(h, units), nu, ra };
    }

    /// <summary>Zukauskas's correction for fewer than 20 rows of tubes, aligned and staggered (Incropera and DeWitt, table 7.6).</summary>
    private static readonly double[] BankRows = { 1, 2, 3, 4, 5, 7, 10, 13, 16, 20 },
        AlignedRows = { 0.70, 0.80, 0.86, 0.90, 0.92, 0.95, 0.97, 0.98, 0.99, 1 }, StaggeredRows = { 0.64, 0.76, 0.84, 0.89, 0.92, 0.95, 0.97, 0.98, 0.99, 1 };

    /// <summary>
    /// CALL Tube_Bank_Flow(Fluid$, T_i, T_s, P, V_max, D, S_T, S_L, N_L, 'aligned' or 'staggered' : h, Nusselt, Re). Zukauskas (1972), table 7.5
    /// of Incropera and DeWitt. An LSE procedure, not one of EES's; it gives no pressure drop, since the friction charts are not included.
    /// </summary>
    public static double[] TubeBankFlow(
        string fluid, double tI, double tS, double P, double vMax, double D,
        double sT, double sL, double nL, string arrangement, UnitSystemConfig units)
    {
        var (rho, _, mu, k, pr, _) = GetTransportSI(fluid, tI, P, units);
        var (_, _, _, _, prS, _) = GetTransportSI(fluid, tS, P, units);
        double d = Length(D, units), re = rho * Velocity(vMax, units) * d / mu;
        bool aligned = arrangement.Trim().ToLowerInvariant() switch
        {
            "aligned" or "inline" => true, "staggered" => false,
            _ => throw new ArgumentException("The arrangement of a tube bank is 'aligned' or 'staggered'.")
        };
        if (re < 10 || re > 2e6) throw new ArgumentException($"Tube_Bank_Flow is valid for Re between 10 and 2e6; here it is {re:G4}.");
        if (nL < 1) throw new ArgumentException("A tube bank has at least one row.");
        var (c, m) = re < 100 ? (aligned ? 0.80 : 0.90, 0.40) : re < 1000 ? (0.51, 0.50) : re < 2e5
            ? aligned ? (0.27, 0.63) : (sT / sL < 2 ? 0.35 * Math.Pow(sT / sL, 0.2) : 0.40, 0.60)
            : (aligned ? 0.021 : 0.022, 0.84);
        double rows = 1;
        if (nL < 20 && re > 1000)
        {
            var table = aligned ? AlignedRows : StaggeredRows;
            int i = Array.FindLastIndex(BankRows, n => n <= nL);
            rows = table[i] + (nL - BankRows[i]) / (BankRows[i + 1] - BankRows[i]) * (table[i + 1] - table[i]);
        }
        double nu = rows * c * Math.Pow(re, m) * Math.Pow(pr, 0.36) * Math.Pow(pr / prS, 0.25);
        return new[] { HeatTransferCoefficient(nu * k / d, units), nu, re };
    }

    // =========================================================================
    // 2. Boiling, Condensation, Fins, Shape Factors & Transient Conduction
    // =========================================================================

    /// <summary>Nucleate_Boiling(Fluid$, T_sat, T_w, C_sf) as in EES: Rohsenow with n = 1 for water and 1.7 for other fluids.</summary>
    public static double NucleateBoiling(string fluid, double tSat, double tWall, double cSf, UnitSystemConfig units) =>
        NucleateBoilingFlux(fluid, tSat, tWall - tSat, cSf, ThermophysicalProperties.CanonicalFluid(fluid) is "WATER" or "STEAM" ? 1.0 : 1.7, units);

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
        return HeatFlux(stL.Viscosity * hfg * Math.Sqrt(Gravity * Math.Max(1.0, stL.Density - stV.Density) / sigma) * term * term * term, units);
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
        return HeatFlux(0.149 * hfg * stV.Density * Math.Pow(sigma * Gravity * Math.Max(1.0, stL.Density - stV.Density) / (stV.Density * stV.Density), 0.25), units);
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
        return HeatTransferCoefficient(0.943 * Math.Pow(Gravity * stL.Density * Math.Max(1.0, stL.Density - stV.Density) * Math.Pow(stL.Conductivity, 3) * hfgPrime
                                / (Math.Max(1e-8, stL.Viscosity) * dT * Length(L, units)), 0.25), units);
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

    /// <summary>Eta_Fin_Annular_Rect(t, r_1, r_2, h, k), the exact solution for an annular fin with an adiabatic tip.</summary>
    public static double EtaFinAnnularRect(double t, double r1, double r2, double h, double k)
    {
        if (!(t > 0 && r1 > 0 && r2 > r1 && k > 0 && h >= 0)) throw new ArgumentException("An annular fin needs t > 0, 0 < r_1 < r_2, k > 0 and h >= 0.");
        double m = Math.Sqrt(2 * h / (k * t)), a = m * r1, b = m * r2;
        if (b < 1e-6) return 1;
        static double I(int n, double x) => MathNet.Numerics.SpecialFunctions.BesselI(n, x);
        static double K(int n, double x) => MathNet.Numerics.SpecialFunctions.BesselK(n, x);
        return 2 * r1 / (m * (r2 * r2 - r1 * r1)) * (K(1, a) * I(1, b) - I(1, a) * K(1, b)) / (I(0, a) * K(1, b) + K(0, a) * I(1, b));
    }

    /// <summary>
    /// The conduction shape factors SF_1 to SF_10 with the numbering and arguments of EES's library (Incropera and DeWitt, table 4.1; the
    /// polygons from the Handbook of Heat Transfer by Rohsenow, Hartnett and Cho).
    /// </summary>
    public static double ShapeFactor(int id, double[] a)
    {
        double twoPi = 2 * Math.PI, L = id switch { 2 or 5 or 7 or 9 or 10 => a[2], 4 or 6 => a[3], 3 => a[1], _ => 0 };
        void Need(bool ok, string what) { if (!ok) throw new ArgumentException($"SF_{id}: {what}."); }
        void Long(double width) { if (L < 2 * width) PropertyNotes.Add($"SF_{id} assumes a length much larger than the other dimensions."); }
        Need(a.All(x => x > 0), "all arguments must be positive");
        switch (id)
        {
            case 1:                                         // (D, w): sphere, centre at depth w
                Need(a[1] > a[0] / 2, "the sphere must be buried completely");
                return twoPi * a[0] / (1 - a[0] / (4 * a[1]));
            case 2:                                         // (D, w, L): horizontal cylinder, axis at depth w
                Need(a[1] > a[0] / 2, "the cylinder must be buried completely");
                Long(a[0]);
                return a[1] > 1.5 * a[0] ? twoPi * L / Math.Log(4 * a[1] / a[0]) : twoPi * L / Math.Acosh(2 * a[1] / a[0]);
            case 3:                                         // (D, L): vertical cylinder from the surface down
                Long(a[0]);
                return twoPi * L / Math.Log(4 * L / a[0]);
            case 4:                                         // (D_1, D_2, w, L): two parallel cylinders, axes w apart
                Need(a[2] > (a[0] + a[1]) / 2, "the cylinders must not touch");
                Long(Math.Max(a[2], Math.Max(a[0], a[1])));
                return twoPi * L / Math.Acosh((4 * a[2] * a[2] - a[0] * a[0] - a[1] * a[1]) / (2 * a[0] * a[1]));
            case 5:                                         // (d_in, d_out, L, N): regular polygon inside another, by inscribed circles
            {
                Need(a[1] > a[0] && a[3] >= 3, "needs d_out > d_in and at least three sides");
                Long(a[1]);
                double ratio = a[1] / a[0], n = a[3];
                return 2 * twoPi * L / Math.Log(1 + (ratio * ratio - 1) / (n / Math.PI * Math.Tan(Math.PI / n)));
            }
            case 6:                                         // (b, a, w, L): beam of thickness b and width a, its top at depth w
                Long(Math.Max(a[2], Math.Max(a[0], a[1])));
                return 2.756 * L * Math.Pow(Math.Log(1 + a[2] / a[1]), -0.59) * Math.Pow(a[2] / a[0], -0.078);
            case 7:                                         // (b, a, L): square tube, inner side b, outer side a
                Need(a[1] > a[0], "the outer side must be larger than the inner side");
                Long(a[1]);
                return a[1] / a[0] < 1.41 ? twoPi * L / (0.785 * Math.Log(a[1] / a[0])) : twoPi * L / (0.93 * Math.Log(a[1] / a[0]) - 0.0502);
            case 8:                                         // (D): disk on the surface
                return 2 * a[0];
            case 9:                                         // (d_in, d_out, L, N): circle inside a regular polygon
            {
                Need(a[1] > a[0] && a[3] >= 3, "needs d_out > d_in and at least three sides");
                Long(a[1]);
                double q = Math.Sqrt(2 * Math.Log(a[1] / a[0])), w = Math.Sqrt(q * q + 1);
                return 4 * a[3] * L / (q * w) * Math.Atan(w / q * Math.Tan(Math.PI / a[3]));
            }
            case 10:                                        // (D, w, L): cylinder midway between two plates, each w from its axis
                Need(a[1] > a[0] / 2, "the plates must not touch the cylinder");
                Long(a[1]);
                return twoPi * L / Math.Log(8 * a[1] / (Math.PI * a[0]));
            default: throw new ArgumentException($"Unsupported shape factor SF_{id}.");
        }
    }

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

    /// <summary>Metric nominal diameters (DN) of the inch sizes above.</summary>
    private static readonly Dictionary<int, string> MetricPipes = new()
    {
        [6] = "1/8", [8] = "1/4", [10] = "3/8", [15] = "1/2", [20] = "3/4", [25] = "1", [32] = "1.25", [40] = "1.5", [50] = "2", [65] = "2.5", [80] = "3",
        [90] = "3.5", [100] = "4", [125] = "5", [150] = "6", [200] = "8", [250] = "10", [300] = "12", [350] = "14", [400] = "16", [450] = "18", [500] = "20", [600] = "24"
    };

    /// <summary>
    /// CALL PipeDimensions(Size, Schedule$ : OD, ID, WallThickness, FlowArea) as in EES: the size is the nominal diameter in mm (inch in the
    /// English system), the dimensions are in mm (inch) and the area in m^2 (ft^2). A text such as '1-1/2' is an inch size in any system.
    /// </summary>
    public static double[] PipeDimensions(string? inches, double size, string schedule, UnitSystemConfig units)
    {
        string? key = inches?.Replace(" ", "").Replace("1-1/4", "1.25").Replace("1-1/2", "1.5").Replace("2-1/2", "2.5").Replace("3-1/2", "3.5");
        if (key == null)
            key = units.IsSI ? size == Math.Round(size) ? MetricPipes.GetValueOrDefault((int)size) : null
                : size switch { 0.125 => "1/8", 0.25 => "1/4", 0.375 => "3/8", 0.5 => "1/2", 0.75 => "3/4", _ => size.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (key == null || !AsmePipes.TryGetValue(key, out var p))
            throw new ArgumentException($"PipeDimensions knows no pipe of nominal size {inches ?? size.ToString("G5")} {(inches == null && units.IsSI ? "mm" : "inch")}.");
        double tMm = schedule.Trim().ToUpperInvariant() switch
        {
            "10" => p.Sch10, "40" => p.Sch40, "80" => p.Sch80, "160" when p.OdMm > 20 && key != "3.5" => p.Sch160,
            _ => throw new ArgumentException($"PipeDimensions has no schedule '{schedule}' for this size; it holds 10, 40, 80 and 160.")
        };
        double dI = p.OdMm - 2 * tMm, area = Math.PI / 4 * dI * dI, unit = units.IsSI ? 1 : 25.4;
        return new[] { p.OdMm / unit, dI / unit, tMm / unit, units.IsSI ? area * 1e-6 : area / (304.8 * 304.8) };
    }

    /// <summary>TEMA design fouling resistances in 0.001 h-ft^2-F/Btu, under the names EES uses for the streams.</summary>
    private static readonly Dictionary<string, double> FoulingResistances = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Brackish water"] = 1.5, ["City or well water"] = 1, ["City water"] = 1, ["Closed-loop treated water"] = 1, ["Engine jacket water"] = 1, ["Hard water (> 15 grains/gal)"] = 3,
        ["River water (average)"] = 2.5, ["River water (minimum)"] = 1.5,
        ["Engine lube oil"] = 1, ["No. 2 Fuel oil"] = 2, ["No. 6 Fuel oil"] = 5, ["Transformer oil"] = 1,
        ["Gasoline"] = 1.5, ["Lean oil"] = 2, ["Natural gas"] = 1.5, ["Rich oil"] = 1.5,
        ["Heavy fuel oil"] = 6, ["Heavy gas oil"] = 4, ["Kerosene"] = 2.5, ["Light gas oil"] = 2.5, ["Naphtha & light distillates"] = 2.5,
        ["Chlorine vapor"] = 2, ["CO2 vapor"] = 1, ["Coal flue gas"] = 10, ["Compressed air"] = 1, ["Engine exhaust gas"] = 10, ["Molten HT salts"] = 0.5,
        ["Natural gas flue gas"] = 5, ["Refrigerant vapors"] = 2, ["Steam"] = 0.5,
        ["Ammonia liquid"] = 1, ["Ammonia liquid(oil bearing)"] = 3, ["Calcium chloride solution"] = 3, ["Chlorine liquid"] = 2, ["CO2 liquid"] = 1, ["Ethanol solution"] = 2,
        ["Ethylene glycol solution"] = 2, ["Hydraulic fluid"] = 1, ["Ind. organic HT media"] = 2, ["Methanol solution"] = 2, ["Refrigerant liquids"] = 1, ["Sodium chloride solution"] = 3,
        ["Acidic gases"] = 2.5, ["Solvent vapors"] = 1, ["Stable overhead products"] = 1,
        ["Caustic solutions"] = 2, ["DEG and TEG solutions"] = 2, ["MEA and DEA solutions"] = 2, ["Stable side draw"] = 1.5, ["Vegetable oils"] = 3
    };

    /// <summary>TEMA design fouling resistance, in m^2-K/W or, in English units, ft^2-hr-F/Btu.</summary>
    public static double FoulingFactor(string stream, UnitSystemConfig units)
        => !FoulingResistances.TryGetValue(stream.Trim().Trim('\'', '"').Trim(), out double r)
            ? throw new ArgumentException($"FoulingFactor has no data for '{stream}'. It knows: {string.Join(", ", FoulingResistances.Keys)}.")
            : r * 1e-3 * (units.IsSI ? 0.176110 : 1);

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

    /// <summary>Typical total hemispherical emissivity near room temperature.</summary>
    public static double Emissivity(string surface)
    {
        string s = surface.Trim().Trim('\'', '"').Replace(" ", "_").Replace("-", "_");
        if (!SurfaceEmissivities.TryGetValue(s, out double eps))
            throw new ArgumentException($"The emissivity of '{surface}' is not known. Known surfaces: {string.Join(", ", SurfaceEmissivities.Keys)}. EES's own tables are in its Emissivity library; {IO.UserlibLoader.Hint}");
        PropertyNotes.Add($"Emissivity of {surface}: a typical value near room temperature.");
        return eps;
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
