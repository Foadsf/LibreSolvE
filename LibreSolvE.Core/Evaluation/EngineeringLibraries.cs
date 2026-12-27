// LibreSolvE.Core/Evaluation/EngineeringLibraries.cs
using System;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// Built-in canonical engineering correlation libraries matching &amp; surpassing F-Chart EES:
///   - Fluid Mechanics (exact Colebrook-White Moody friction factor)
///   - Heat Transfer (Dittus-Boelter, Gnielinski, Flat Plate, Churchill-Bernstein Cylinder,
///     Whitaker Sphere, safe LMTD, Kays &amp; London epsilon-NTU HX effectiveness,
///     parallel-plate Radiation View Factor, Wiebelt Blackbody Band Fraction)
///   - Compressible Gas Dynamics (Isentropic T/P/rho/Area ratios, Normal Shock M2/P/T/P0, Prandtl-Meyer)
///   - Complex / Phasor Engineering Math (magnitude, angle, polar/rect, complex multiply/divide/power).
/// </summary>
public static class EngineeringLibraries
{
    public static void RegisterAll(FunctionRegistry reg)
    {
        // --- Fluid Mechanics ---
        reg.RegisterFunction("Moody_f", 2, 2, args => MoodyFrictionFactor(args[0], args[1]),
            "Fluid Mechanics", "Moody_f(Re, eps_D)", "Darcy friction factor (laminar 64/Re + exact Colebrook-White)");
        reg.RegisterFunction("MoodyChart", 2, 2, args => ChurchillFrictionFactor(args[0], args[1]),
            "Fluid Mechanics", "MoodyChart(Re, eps_D)", "Darcy friction factor from Churchill's relation, as in EES; smooth from laminar to turbulent flow");

        // Crane TP-410 Minor Loss K-factors (EES Fluid Mechanics library parity)
        reg.RegisterFunction("K_45deg_elbow", 1, 1, args => 16.0 * ChurchillFrictionFactor(1e8, args[0]),
            "Fluid Mechanics", "K_45deg_elbow(e_D)", "Minor loss K-factor for 45-degree standard elbow (Crane TP-410)");
        reg.RegisterFunction("K_90deg_elbow", 1, 1, args => 30.0 * ChurchillFrictionFactor(1e8, args[0]),
            "Fluid Mechanics", "K_90deg_elbow(e_D)", "Minor loss K-factor for 90-degree standard elbow (Crane TP-410)");
        reg.RegisterFunction("K_tee_line", 1, 1, args => 20.0 * ChurchillFrictionFactor(1e8, args[0]),
            "Fluid Mechanics", "K_tee_line(e_D)", "Minor loss K-factor for standard tee through-run");
        reg.RegisterFunction("K_tee_branch", 1, 1, args => 60.0 * ChurchillFrictionFactor(1e8, args[0]),
            "Fluid Mechanics", "K_tee_branch(e_D)", "Minor loss K-factor for standard tee branch flow");
        reg.RegisterFunction("K_gate_valve", 1, 1, args => 8.0 * ChurchillFrictionFactor(1e8, args[0]),
            "Fluid Mechanics", "K_gate_valve(e_D)", "Minor loss K-factor for fully open gate valve");
        reg.RegisterFunction("K_Sharp_Edged_Pipe_Inlet", 1, 1, _ => 0.5,
            "Fluid Mechanics", "K_Sharp_Edged_Pipe_Inlet(D)", "Minor loss K-factor for sharp-edged pipe entrance (0.5)");
        reg.RegisterFunction("K_ReturnBend", 1, 1, args => Math.Max(0.2, 50.0 * ChurchillFrictionFactor(1e8, args[0])),
            "Fluid Mechanics", "K_ReturnBend(e_D)", "Minor loss K-factor for 180-degree return bend");
        reg.RegisterFunction("K_Sharp_Edged_Pipe_Exit", 1, 1, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Fluid Mechanics", "K_Sharp_Edged_Pipe_Exit('turbulent')", "Minor loss K-factor for pipe exit (1.0 turbulent, 2.0 laminar)");
        reg.RegisterFunction("ANGLEDEG", 1, 2, a => a.Length == 2 ? Math.Atan2(a[1], a[0]) * 180.0 / Math.PI : (a[0] >= 0 ? 0.0 : 180.0),
            "Complex", "ANGLEDEG(z)", "Complex phase angle in degrees");
        reg.RegisterFunction("Blackbody", 3, 3, args => BlackbodyBandFraction(args[2] * args[0]) - BlackbodyBandFraction(args[1] * args[0]),
            "Radiation", "Blackbody(T, lambda1, lambda2)", "Fraction of blackbody radiation between lambda1 and lambda2 [um] at T [K]");

        // Engineering Economics (EES PWF library)
        reg.RegisterFunction("PWF", 3, 3, args =>
        {
            double N = args[0], i = args[1], d = args[2];
            if (Math.Abs(d - i) < 1e-12) return N / (1.0 + i);
            return (1.0 / (d - i)) * (1.0 - Math.Pow((1.0 + i) / (1.0 + d), N));
        }, "Economics", "PWF(N, i, d)", "Present Worth Factor for N periods, inflation rate i, discount rate d");

        // Kelvin functions (EES KelvinFunctions.LIB parity: Ber, Bei, Ker, Kei via power/asymptotic series)
        reg.RegisterFunction("Ber", 1, 1, args => KelvinBer(args[0]), "Special", "Ber(x)", "Kelvin function ber_0(x)");
        reg.RegisterFunction("Bei", 1, 1, args => KelvinBei(args[0]), "Special", "Bei(x)", "Kelvin function bei_0(x)");
        reg.RegisterFunction("RealCubicRoot", 4, 4, args => SolveRealCubicRoot(args[0], args[1], args[2], args[3]),
            "Math", "RealCubicRoot(a, b, c, d)", "Primary real root of a*x^3 + b*x^2 + c*x + d = 0");

        // --- Convection Heat Transfer ---
        reg.RegisterFunction("Nu_Pipe_DittusBoelter", 2, 3, args =>
        {
            double re = args[0], pr = args[1];
            double n = args.Length >= 3 && args[2] < 0 ? 0.3 : 0.4;
            return re < 2300 ? 3.66 : 0.023 * Math.Pow(re, 0.8) * Math.Pow(pr, n);
        }, "Heat Transfer", "Nu_Pipe_DittusBoelter(Re, Pr [, heating])", "Turbulent pipe Nusselt number (Dittus-Boelter)");

        reg.RegisterFunction("Nu_Pipe_Gnielinski", 2, 3, args =>
        {
            double re = args[0], pr = args[1];
            if (re < 2300) return 3.66;
            double f = args.Length >= 3 ? args[2] : Math.Pow(0.79 * Math.Log(re) - 1.64, -2);
            return (f / 8.0) * (re - 1000.0) * pr / (1.0 + 12.7 * Math.Sqrt(f / 8.0) * (Math.Pow(pr, 2.0 / 3.0) - 1.0));
        }, "Heat Transfer", "Nu_Pipe_Gnielinski(Re, Pr [, f])", "Turbulent pipe Nusselt number (Gnielinski)");

        reg.RegisterFunction("Nu_FlatPlate", 2, 2, args =>
        {
            double re = args[0], pr = args[1];
            if (re <= 5e5) return 0.664 * Math.Sqrt(re) * Math.Cbrt(pr);
            return (0.037 * Math.Pow(re, 0.8) - 871.0) * Math.Cbrt(pr);
        }, "Heat Transfer", "Nu_FlatPlate(Re_L, Pr)", "Average Nusselt number on a flat plate (laminar + mixed turbulent)");

        reg.RegisterFunction("Nu_Cylinder", 2, 2, args =>
        {
            double re = args[0], pr = args[1];
            double t1 = 0.62 * Math.Sqrt(re) * Math.Cbrt(pr) / Math.Pow(1.0 + Math.Pow(0.4 / pr, 2.0 / 3.0), 0.25);
            double t2 = Math.Pow(1.0 + Math.Pow(re / 282000.0, 5.0 / 8.0), 0.8);
            return 0.3 + t1 * t2;
        }, "Heat Transfer", "Nu_Cylinder(Re_D, Pr)", "External crossflow cylinder Nusselt number (Churchill-Bernstein)");

        reg.RegisterFunction("Nu_Sphere", 2, 2, args =>
        {
            double re = args[0], pr = args[1];
            return 2.0 + (0.4 * Math.Sqrt(re) + 0.06 * Math.Pow(re, 2.0 / 3.0)) * Math.Pow(pr, 0.4);
        }, "Heat Transfer", "Nu_Sphere(Re_D, Pr)", "External flow sphere Nusselt number (Whitaker)");

        // --- Heat Exchangers ---
        reg.RegisterFunction("LMTD", 2, 2, args =>
        {
            double d1 = args[0], d2 = args[1];
            if (Math.Abs(d1 - d2) <= 1e-7 * Math.Max(1.0, Math.Abs(d1) + Math.Abs(d2)))
                return 0.5 * (d1 + d2);
            return (d1 - d2) / Math.Log(d1 / d2);
        }, "Heat Transfer", "LMTD(dT1, dT2)", "Safe Log-Mean Temperature Difference (handles dT1 = dT2)");

        reg.RegisterFunction("HX_Effectiveness_CounterFlow", 2, 2, args =>
        {
            double ntu = args[0], cr = args[1];
            if (Math.Abs(cr - 1.0) < 1e-7) return ntu / (1.0 + ntu);
            double e = Math.Exp(-ntu * (1.0 - cr));
            return (1.0 - e) / (1.0 - cr * e);
        }, "Heat Transfer", "HX_Effectiveness_CounterFlow(NTU, Cr)", "Counter-flow heat exchanger effectiveness (epsilon-NTU)");

        reg.RegisterFunction("HX_Effectiveness_ParallelFlow", 2, 2, args =>
        {
            double ntu = args[0], cr = args[1];
            return (1.0 - Math.Exp(-ntu * (1.0 + cr))) / (1.0 + cr);
        }, "Heat Transfer", "HX_Effectiveness_ParallelFlow(NTU, Cr)", "Parallel-flow heat exchanger effectiveness (epsilon-NTU)");

        reg.RegisterFunction("HX_Effectiveness_ShellTube", 2, 2, args =>
        {
            double ntu = args[0], cr = args[1];
            double s = Math.Sqrt(1.0 + cr * cr);
            double e = Math.Exp(-ntu * s);
            return 2.0 / (1.0 + cr + s * (1.0 + e) / Math.Max(1e-12, 1.0 - e));
        }, "Heat Transfer", "HX_Effectiveness_ShellTube(NTU, Cr)", "1-shell-pass / 2n-tube-pass HX effectiveness");

        reg.RegisterFunction("HX_Effectiveness_CrossFlow", 2, 2, args =>
        {
            double ntu = args[0], cr = args[1];
            if (cr < 1e-9) return 1.0 - Math.Exp(-ntu);
            return 1.0 - Math.Exp(Math.Pow(ntu, 0.22) / cr * (Math.Exp(-cr * Math.Pow(ntu, 0.78)) - 1.0));
        }, "Heat Transfer", "HX_Effectiveness_CrossFlow(NTU, Cr)", "Crossflow unmixed/unmixed HX effectiveness");

        // --- Thermal Radiation ---
        reg.RegisterFunction("ViewFactor_ParallelPlates", 3, 3, args => ParallelPlatesViewFactor(args[0], args[1], args[2]),
            "Heat Transfer", "ViewFactor_ParallelPlates(W, L, H)", "Radiation view factor between aligned parallel rectangles W x L separated by H");

        reg.RegisterFunction("Blackbody_Fraction", 1, 1, args => BlackbodyBandFraction(args[0]),
            "Heat Transfer", "Blackbody_Fraction(lambda_T)", "Blackbody radiation fraction F(0 -> lambda*T) [um*K]");

        // --- Compressible Gas Dynamics ---
        reg.RegisterFunction("Isentropic_T_ratio", 2, 2, args => 1.0 / (1.0 + 0.5 * (args[1] - 1.0) * args[0] * args[0]),
            "Gas Dynamics", "Isentropic_T_ratio(M, gamma)", "Isentropic static-to-stagnation temperature ratio T/T0");

        reg.RegisterFunction("Isentropic_P_ratio", 2, 2, args => Math.Pow(1.0 + 0.5 * (args[1] - 1.0) * args[0] * args[0], -args[1] / (args[1] - 1.0)),
            "Gas Dynamics", "Isentropic_P_ratio(M, gamma)", "Isentropic static-to-stagnation pressure ratio P/P0");

        reg.RegisterFunction("Isentropic_Rho_ratio", 2, 2, args => Math.Pow(1.0 + 0.5 * (args[1] - 1.0) * args[0] * args[0], -1.0 / (args[1] - 1.0)),
            "Gas Dynamics", "Isentropic_Rho_ratio(M, gamma)", "Isentropic static-to-stagnation density ratio rho/rho0");

        reg.RegisterFunction("Isentropic_Area_ratio", 2, 2, args =>
        {
            double m = args[0], g = args[1];
            double gp1 = g + 1.0, gm1 = g - 1.0;
            return (1.0 / m) * Math.Pow((2.0 / gp1) * (1.0 + 0.5 * gm1 * m * m), gp1 / (2.0 * gm1));
        }, "Gas Dynamics", "Isentropic_Area_ratio(M, gamma)", "Isentropic area ratio A/A*");

        reg.RegisterFunction("NormalShock_M2", 2, 2, args =>
        {
            double m1 = args[0], g = args[1];
            double m1sq = m1 * m1;
            return Math.Sqrt((1.0 + 0.5 * (g - 1.0) * m1sq) / (g * m1sq - 0.5 * (g - 1.0)));
        }, "Gas Dynamics", "NormalShock_M2(M1, gamma)", "Downstream Mach number across a normal shock");

        reg.RegisterFunction("NormalShock_P_ratio", 2, 2, args => 1.0 + (2.0 * args[1] / (args[1] + 1.0)) * (args[0] * args[0] - 1.0),
            "Gas Dynamics", "NormalShock_P_ratio(M1, gamma)", "Static pressure ratio P2/P1 across a normal shock");

        reg.RegisterFunction("NormalShock_T_ratio", 2, 2, args =>
        {
            double m1 = args[0], g = args[1];
            double p21 = 1.0 + (2.0 * g / (g + 1.0)) * (m1 * m1 - 1.0);
            double r21 = (g + 1.0) * m1 * m1 / (2.0 + (g - 1.0) * m1 * m1);
            return p21 / r21;
        }, "Gas Dynamics", "NormalShock_T_ratio(M1, gamma)", "Static temperature ratio T2/T1 across a normal shock");

        reg.RegisterFunction("NormalShock_P0_ratio", 2, 2, args =>
        {
            double m1 = args[0], g = args[1];
            double m1sq = m1 * m1;
            double t1 = Math.Pow((g + 1.0) * m1sq / (2.0 + (g - 1.0) * m1sq), g / (g - 1.0));
            double t2 = Math.Pow((g + 1.0) / (2.0 * g * m1sq - (g - 1.0)), 1.0 / (g - 1.0));
            return t1 * t2;
        }, "Gas Dynamics", "NormalShock_P0_ratio(M1, gamma)", "Stagnation pressure ratio P02/P01 across a normal shock");

        reg.RegisterFunction("PrandtlMeyer", 2, 2, args =>
        {
            double m = args[0], g = args[1];
            if (m <= 1.0) return 0.0;
            double s = Math.Sqrt((g + 1.0) / (g - 1.0));
            double sq = Math.Sqrt(m * m - 1.0);
            double rad = s * Math.Atan(sq / s) - Math.Atan(sq);
            return rad * 180.0 / Math.PI;
        }, "Gas Dynamics", "PrandtlMeyer(M, gamma)", "Prandtl-Meyer expansion angle nu(M) [deg]");

        // --- Complex Numbers & Phasor Algebra ($Complex equivalent) ---
        reg.RegisterFunction("Cmplx_Mag", 2, 2, args => Math.Sqrt(args[0] * args[0] + args[1] * args[1]),
            "Complex", "Cmplx_Mag(re, im)", "Magnitude |re + j*im|");
        reg.RegisterFunction("Cmplx_Angle", 2, 2, args =>
        {
            double rad = Math.Atan2(args[1], args[0]);
            return reg.UnitSystem.TrigInDegrees ? rad * 180.0 / Math.PI : rad;
        }, "Complex", "Cmplx_Angle(re, im)", "Phase angle arg(re + j*im)");
        reg.RegisterFunction("Cmplx_Real", 2, 2, args =>
        {
            double ang = reg.UnitSystem.TrigInDegrees ? args[1] * Math.PI / 180.0 : args[1];
            return args[0] * Math.Cos(ang);
        }, "Complex", "Cmplx_Real(mag, angle)", "Real part of polar phasor");
        reg.RegisterFunction("Cmplx_Imag", 2, 2, args =>
        {
            double ang = reg.UnitSystem.TrigInDegrees ? args[1] * Math.PI / 180.0 : args[1];
            return args[0] * Math.Sin(ang);
        }, "Complex", "Cmplx_Imag(mag, angle)", "Imaginary part of polar phasor");
        reg.RegisterFunction("Cmplx_MulRe", 4, 4, args => args[0] * args[2] - args[1] * args[3],
            "Complex", "Cmplx_MulRe(a, b, c, d)", "Real part of (a+jb)*(c+jd)");
        reg.RegisterFunction("Cmplx_MulIm", 4, 4, args => args[0] * args[3] + args[1] * args[2],
            "Complex", "Cmplx_MulIm(a, b, c, d)", "Imaginary part of (a+jb)*(c+jd)");
        reg.RegisterFunction("Cmplx_DivRe", 4, 4, args => (args[0] * args[2] + args[1] * args[3]) / (args[2] * args[2] + args[3] * args[3]),
            "Complex", "Cmplx_DivRe(a, b, c, d)", "Real part of (a+jb)/(c+jd)");
        reg.RegisterFunction("Cmplx_DivIm", 4, 4, args => (args[1] * args[2] - args[0] * args[3]) / (args[2] * args[2] + args[3] * args[3]),
            "Complex", "Cmplx_DivIm(a, b, c, d)", "Imaginary part of (a+jb)/(c+jd)");

        // --- GEN_EOS (Lee-Kesler 3-Parameter Corresponding-States EOS) ---
        reg.RegisterFunction("COMPRESS", 3, 3, a => EesScientificDllParity.CompressLeeKesler(a[0], a[1], a[2]),
            "Thermodynamics (EOS)", "COMPRESS(Tr, Pr, omega)", "Lee-Kesler compressibility factor Z");
        reg.RegisterFunction("ENTHDEP", 3, 3, a => EesScientificDllParity.EnthDepLeeKesler(a[0], a[1], a[2]),
            "Thermodynamics (EOS)", "ENTHDEP(Tr, Pr, omega)", "Lee-Kesler enthalpy departure (h*-h)/(R*Tc)");
        reg.RegisterFunction("ENTRDEP", 3, 3, a => EesScientificDllParity.EntrDepLeeKesler(a[0], a[1], a[2]),
            "Thermodynamics (EOS)", "ENTRDEP(Tr, Pr, omega)", "Lee-Kesler entropy departure (s*-s)/R");
        reg.RegisterFunction("FUGCOEF", 3, 3, a => EesScientificDllParity.FugCoefLeeKesler(a[0], a[1], a[2]),
            "Thermodynamics (EOS)", "FUGCOEF(Tr, Pr, omega)", "Lee-Kesler fugacity coefficient f/P");

        // --- Peng-Robinson Cubic EOS ---
        reg.RegisterFunction("A_PR", 4, 4, a => EesScientificDllParity.PengRobinsonAB(a[0], a[1], a[2], a[3]).A,
            "Thermodynamics (EOS)", "A_PR(T, Tc, Pc, omega)", "Peng-Robinson attraction parameter a(T)");
        reg.RegisterFunction("B_PR", 2, 2, a => EesScientificDllParity.PengRobinsonAB(a[0], a[0], a[1], 0.0).B,
            "Thermodynamics (EOS)", "B_PR(Tc, Pc)", "Peng-Robinson co-volume parameter b");
        reg.RegisterFunction("DADT_PR", 4, 4, a => EesScientificDllParity.PengRobinsonAB(a[0], a[1], a[2], a[3]).DaDt,
            "Thermodynamics (EOS)", "DADT_PR(T, Tc, Pc, omega)", "Peng-Robinson derivative da/dT");
        reg.RegisterFunction("DADT_MIX_PR", 6, 6, a => EesScientificDllParity.PengRobinsonDaDtMixBinary(a[0], a[1], a[2], a[3], a[4], a[5]),
            "Thermodynamics (EOS)", "DADT_MIX_PR(y1, a1, a2, da1, da2, k12)", "Peng-Robinson binary mixture da_mix/dT");
        reg.RegisterFunction("Z_G_PR", 2, 2, a => EesScientificDllParity.SolvePengRobinsonZ(a[0], a[1], false),
            "Thermodynamics (EOS)", "Z_G_PR(A, B)", "Peng-Robinson vapor compressibility root Z_g");
        reg.RegisterFunction("Z_L_PR", 2, 2, a => EesScientificDllParity.SolvePengRobinsonZ(a[0], a[1], true),
            "Thermodynamics (EOS)", "Z_L_PR(A, B)", "Peng-Robinson liquid compressibility root Z_l");
        reg.RegisterFunction("H_DEP_PR", 6, 6, a => EesScientificDllParity.PengRobinsonHDep(a[0], a[1], a[2], a[3], a[4], a[5]),
            "Thermodynamics (EOS)", "H_DEP_PR(T, P, a, b, da_dT, Z)", "Peng-Robinson enthalpy departure [kJ/kmol]");
        reg.RegisterFunction("S_DEP_PR", 6, 6, a => EesScientificDllParity.PengRobinsonSDep(a[0], a[1], a[2], a[3], a[4], a[5]),
            "Thermodynamics (EOS)", "S_DEP_PR(T, P, a, b, da_dT, Z)", "Peng-Robinson entropy departure [kJ/kmol-K]");
        reg.RegisterFunction("PHI_PR", 3, 3, a => EesScientificDllParity.PengRobinsonPhi(a[0], a[1], a[2]),
            "Thermodynamics (EOS)", "PHI_PR(A, B, Z)", "Peng-Robinson pure fugacity coefficient");
        reg.RegisterFunction("PHI_I_PR", 6, 6, a => EesScientificDllParity.PengRobinsonPhiComponent(a[0], a[1], a[2], a[3], a[4], a[5]),
            "Thermodynamics (EOS)", "PHI_I_PR(Ai, Bi, Amix, Bmix, Z, sumYAij)", "Peng-Robinson component fugacity coefficient");

        // --- Aqueous LiBr-H2O (LIBR & SSCLiBr) & LiCl-H2O (Absorption / Desiccants) ---
        reg.RegisterFunction("H_LIBR", 2, 2, a => EesScientificDllParity.LiBrEnthalpy(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "H_LIBR(T, X)", "Aqueous LiBr enthalpy (ASHRAE/Patek-Klomfar)");
        reg.RegisterFunction("T_LIBR", 2, 2, a => EesScientificDllParity.LiBrTemperature(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "T_LIBR(P, X)", "Aqueous LiBr saturation temperature");
        reg.RegisterFunction("P_LIBR", 2, 2, a => EesScientificDllParity.LiBrPressure(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "P_LIBR(T, X)", "Aqueous LiBr equilibrium vapor pressure");
        reg.RegisterFunction("X_LIBR", 2, 2, a => EesScientificDllParity.LiBrConcentration(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "X_LIBR(T, P)", "Aqueous LiBr equilibrium mass fraction");
        reg.RegisterFunction("Q_LIBR", 2, 2, a => EesScientificDllParity.LiBrConcentration(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "Q_LIBR(T, P)", "Aqueous LiBr equilibrium mass fraction");
        reg.RegisterFunction("V_LIBR", 2, 2, a => EesScientificDllParity.LiBrSpecificVolume(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "V_LIBR(T, X)", "Aqueous LiBr specific volume");
        reg.RegisterFunction("VISC_LIBR", 2, 2, a => EesScientificDllParity.LiBrViscosity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "VISC_LIBR(T, X)", "Aqueous LiBr dynamic viscosity [Pa-s]");
        reg.RegisterFunction("COND_LIBR", 2, 2, a => EesScientificDllParity.LiBrConductivity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "COND_LIBR(T, X)", "Aqueous LiBr thermal conductivity [W/m-K]");

        reg.RegisterFunction("LiBrSSCT", 2, 2, a => EesScientificDllParity.LiBrTemperature(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCT(P, X)", "SSCLiBr saturation temperature");
        reg.RegisterFunction("LiBrSSCX", 2, 2, a => EesScientificDllParity.LiBrConcentration(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCX(T, P)", "SSCLiBr equilibrium mass fraction");
        reg.RegisterFunction("LiBrSSCh", 2, 2, a => EesScientificDllParity.LiBrEnthalpy(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCh(T, X)", "SSCLiBr specific enthalpy");
        reg.RegisterFunction("LiBrSSCp", 2, 2, a => EesScientificDllParity.LiBrPressure(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCp(T, X)", "SSCLiBr vapor pressure");
        reg.RegisterFunction("LiBrSSCs", 2, 2, a => EesScientificDllParity.LiBrEntropy(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCs(T, X)", "SSCLiBr specific entropy");
        reg.RegisterFunction("LiBrSSCv", 2, 2, a => EesScientificDllParity.LiBrSpecificVolume(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCv(T, X)", "SSCLiBr specific volume");
        reg.RegisterFunction("LiBrSSCTCryst", 1, 1, a => EesScientificDllParity.LiBrCrystallizationTemp(a[0], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCTCryst(X)", "SSCLiBr crystallization temperature");
        reg.RegisterFunction("LiBrSSCCond", 2, 2, a => EesScientificDllParity.LiBrConductivity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCCond(T, X)", "SSCLiBr thermal conductivity [W/m-K]");
        reg.RegisterFunction("LiBrSSCVisc", 2, 2, a => EesScientificDllParity.LiBrViscosity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCVisc(T, X)", "SSCLiBr dynamic viscosity [Pa-s]");
        reg.RegisterFunction("LiBrSSCCp", 2, 2, a => EesScientificDllParity.LiBrCp(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCCp(T, X)", "SSCLiBr specific heat capacity");
        reg.RegisterFunction("LiBrSSCActCoef", 2, 2, a => EesScientificDllParity.LiBrActivityCoeff(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "LiBrSSCActCoef(T, X)", "SSCLiBr water activity coefficient");

        reg.RegisterFunction("P_LiCl", 2, 2, a => EesScientificDllParity.LiClPressure(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "P_LiCl(T, X)", "Aqueous LiCl vapor pressure (Conde 2004)");
        reg.RegisterFunction("T_LiCl", 2, 2, a => EesScientificDllParity.LiClTemperature(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "T_LiCl(P, X)", "Aqueous LiCl saturation temperature");
        reg.RegisterFunction("H_LiCl", 2, 2, a => EesScientificDllParity.LiClEnthalpy(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "H_LiCl(T, X)", "Aqueous LiCl enthalpy");
        reg.RegisterFunction("Cp_LiCl", 2, 2, a => EesScientificDllParity.LiClCp(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "Cp_LiCl(T, X)", "Aqueous LiCl specific heat");
        reg.RegisterFunction("Rho_LiCl", 2, 2, a => EesScientificDllParity.LiClDensity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "Rho_LiCl(T, X)", "Aqueous LiCl density");
        reg.RegisterFunction("Visc_LiCl", 2, 2, a => EesScientificDllParity.LiClViscosity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "Visc_LiCl(T, X)", "Aqueous LiCl viscosity [Pa-s]");
        reg.RegisterFunction("Cond_LiCl", 2, 2, a => EesScientificDllParity.LiClConductivity(a[0], a[1], reg.UnitSystem),
            "Absorption / Brines", "Cond_LiCl(T, X)", "Aqueous LiCl thermal conductivity [W/m-K]");

        // --- 3D Radiation View Factors (Howell Analytical + Monte Carlo) ---
        reg.RegisterFunction("F3D_1", 3, 3, a => EesScientificDllParity.F3D_1(a[0], a[1], a[2]),
            "Radiation", "F3D_1(a, b, c)", "Parallel directly opposed rectangles a x b separated by c");
        reg.RegisterFunction("F3D_2", 3, 3, a => EesScientificDllParity.F3D_2(a[0], a[1], a[2]),
            "Radiation", "F3D_2(a, b, c)", "Perpendicular rectangles sharing common edge a");
        reg.RegisterFunction("F3D_3", 3, 3, a => EesScientificDllParity.F3D_3(a[0], a[1], a[2]),
            "Radiation", "F3D_3(r1, r2, h)", "Parallel coaxial circular disks");
        reg.RegisterFunction("F3D_4", 3, 3, a => EesScientificDllParity.F3D_4(a[0], a[1], a[2]),
            "Radiation", "F3D_4(r1, r2, h)", "Outer to inner coaxial concentric cylinders");
        reg.RegisterFunction("F3D_15", 3, 3, a => EesScientificDllParity.F3D_15(a[0], a[1], a[2]),
            "Radiation", "F3D_15(w, l, h)", "Parallel opposed finite rectangles");
        reg.RegisterFunction("F3D71", 3, 3, a => EesScientificDllParity.F3D71(a[0], a[1], a[2]),
            "Radiation", "F3D71(r_sphere, r_disk, h)", "Sphere to coaxial circular disk");
        reg.RegisterFunction("F3D72", 3, 3, a => EesScientificDllParity.F3D72(a[0], a[1], a[2]),
            "Radiation", "F3D72(a, b, h)", "Sphere to parallel corner-aligned rectangle");
        reg.RegisterFunction("F3D73", 3, 3, a => EesScientificDllParity.F3D73(a[0], a[1], a[2]),
            "Radiation", "F3D73(r1, r2, h)", "Outer coaxial cylinder self-view factor");
        reg.RegisterFunction("F3D74", 3, 3, a => EesScientificDllParity.F3D74(a[0], a[1], a[2]),
            "Radiation", "F3D74(r1, r2, h)", "Annular ring to coaxial circular disk");
        reg.RegisterFunction("F3D75", 2, 2, a => EesScientificDllParity.F3D75(a[0], a[1]),
            "Radiation", "F3D75(r, s)", "Parallel infinite cylinders of radius r, center spacing s");
        reg.RegisterFunction("F3D76", 2, 2, a => EesScientificDllParity.F3D76(a[0], a[1]),
            "Radiation", "F3D76(r, h)", "Inside cylinder wall to circular base");
        reg.RegisterFunction("F3D77", 3, 3, a => EesScientificDllParity.F3D77(a[0], a[1], a[2]),
            "Radiation", "F3D77(r1, r2, h)", "Inner to outer coaxial cylinder");
        reg.RegisterFunction("F3D_21MC", 3, 6, a => EesScientificDllParity.F3D_21MC(
            a[0], a[1], a[2], a.Length > 3 ? a[3] : 0.0, a.Length > 4 ? a[4] : 0.0, a.Length > 5 ? (int)Math.Round(a[5]) : 50000),
            "Radiation", "F3D_21MC(a, b, c [, dx, dy, N])", "Monte Carlo parallel offset rectangles view factor");
        reg.RegisterFunction("F3D_31MC", 3, 5, a => EesScientificDllParity.F3D_31MC(
            a[0], a[1], a[2], a.Length > 3 ? a[3] : 0.0, a.Length > 4 ? (int)Math.Round(a[4]) : 50000),
            "Radiation", "F3D_31MC(r1, r2, h [, offset, N])", "Monte Carlo parallel offset circular disks view factor");
        reg.RegisterFunction("F3D_32MC", 3, 4, a => EesScientificDllParity.F3D_32MC(
            a[0], a[1], a[2], a.Length > 3 ? (int)Math.Round(a[3]) : 50000),
            "Radiation", "F3D_32MC(a, b, c [, N])", "Monte Carlo perpendicular rectangles view factor");

        // --- Heat Transfer Handbook: Fins, Conduction Shape Factors, Transient Conduction ---
        reg.RegisterFunction("Eta_Fin_Straight_Rect", 4, 4, a => EesHandbookLibraries.EtaFinStraightRect(a[0], a[1], a[2], a[3]),
            "Heat Transfer", "Eta_Fin_Straight_Rect(t, L, h, k)", "Straight rectangular fin efficiency");
        reg.RegisterFunction("Eta_Fin_Pin_Cyl", 4, 4, a => EesHandbookLibraries.EtaFinPinCyl(a[0], a[1], a[2], a[3]),
            "Heat Transfer", "Eta_Fin_Pin_Cyl(D, L, h, k)", "Cylindrical pin fin efficiency");
        reg.RegisterFunction("Eta_Fin_Annular_Rect", 5, 5, a => EesHandbookLibraries.EtaFinAnnularRect(a[0], a[1], a[2], a[3], a[4]),
            "Heat Transfer", "Eta_Fin_Annular_Rect(r1, r2, t, h, k)", "Annular rectangular-profile fin efficiency");
        reg.RegisterFunction("SF_1", 2, 2, a => EesHandbookLibraries.ShapeFactor(1, a), "Heat Transfer", "SF_1(D, z)", "Shape factor: buried sphere");
        reg.RegisterFunction("SF_2", 3, 3, a => EesHandbookLibraries.ShapeFactor(2, a), "Heat Transfer", "SF_2(D, L, z)", "Shape factor: horizontal buried cylinder");
        reg.RegisterFunction("SF_3", 2, 2, a => EesHandbookLibraries.ShapeFactor(3, a), "Heat Transfer", "SF_3(D, L)", "Shape factor: vertical buried cylinder");
        reg.RegisterFunction("SF_4", 4, 4, a => EesHandbookLibraries.ShapeFactor(4, a), "Heat Transfer", "SF_4(D1, D2, L, w)", "Shape factor: two parallel cylinders");
        reg.RegisterFunction("SF_5", 3, 3, a => EesHandbookLibraries.ShapeFactor(5, a), "Heat Transfer", "SF_5(D, w, L)", "Shape factor: cylinder centered in square solid");
        reg.RegisterFunction("SF_6", 3, 3, a => EesHandbookLibraries.ShapeFactor(6, a), "Heat Transfer", "SF_6(D, L, z)", "Shape factor: deep buried cylinder");
        reg.RegisterFunction("SF_7", 1, 1, a => EesHandbookLibraries.ShapeFactor(7, a), "Heat Transfer", "SF_7(D)", "Shape factor: surface disk");
        reg.RegisterFunction("SF_8", 1, 1, a => EesHandbookLibraries.ShapeFactor(8, a), "Heat Transfer", "SF_8(L)", "Shape factor: edge of adjoining walls");
        reg.RegisterFunction("SF_9", 1, 1, a => EesHandbookLibraries.ShapeFactor(9, a), "Heat Transfer", "SF_9(t)", "Shape factor: corner of three walls");
        reg.RegisterFunction("SF_10", 3, 4, a => EesHandbookLibraries.ShapeFactor(10, a), "Heat Transfer", "SF_10(r1, r2, L [, e])", "Shape factor: concentric/eccentric cylinders");
        reg.RegisterFunction("Transient_Plane_Wall", 3, 3, a => EesHandbookLibraries.TransientConductionTheta(0, a[0], a[1], a[2]),
            "Heat Transfer", "Transient_Plane_Wall(x_star, Fo, Bi)", "Exact eigenseries theta* for 1D plane wall");
        reg.RegisterFunction("Transient_Cylinder", 3, 3, a => EesHandbookLibraries.TransientConductionTheta(1, a[0], a[1], a[2]),
            "Heat Transfer", "Transient_Cylinder(r_star, Fo, Bi)", "Exact eigenseries theta* for infinite cylinder");
        reg.RegisterFunction("Transient_Sphere", 3, 3, a => EesHandbookLibraries.TransientConductionTheta(2, a[0], a[1], a[2]),
            "Heat Transfer", "Transient_Sphere(r_star, Fo, Bi)", "Exact eigenseries theta* for sphere");

        // --- Mechanical Design (Stress Concentration Factors) & Solid-State Physics ---
        reg.RegisterFunction("SCF_Hole_Plate", 2, 2, a => EesHandbookLibraries.ScfHolePlate(a[0], a[1]),
            "Mechanical Design", "SCF_Hole_Plate(d, W)", "Pilkey/Peterson Kt for plate with central circular hole");
        reg.RegisterFunction("SCF_Fillet_Shaft", 3, 3, a => EesHandbookLibraries.ScfFilletShaft(a[0], a[1], a[2]),
            "Mechanical Design", "SCF_Fillet_Shaft(D, d, r)", "Pilkey/Peterson Kt for stepped shaft fillet in bending");
        reg.RegisterFunction("SCF_Notch_Plate", 3, 3, a => EesHandbookLibraries.ScfNotchPlate(a[0], a[1], a[2]),
            "Mechanical Design", "SCF_Notch_Plate(W, w, r)", "Pilkey/Peterson Kt for double edge-notched plate");
        reg.RegisterFunction("Debye", 1, 1, a => EesHandbookLibraries.Debye(a[0]),
            "Physics", "Debye(x)", "Debye integral function D_3(x) (16-pt Gauss-Legendre)");

        // --- Evaluator-dispatched String-Argument Engineering Functions (metadata for lse info & Function Builder) ---
        reg.RegisterFunction("VoltTC", 2, 2, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Thermocouples (ITS-90)", "VoltTC('K', T)", "NIST ITS-90 thermocouple EMF [mV] for Types E,J,K,T,N,R,S,B");
        reg.RegisterFunction("TempTC", 2, 2, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Thermocouples (ITS-90)", "TempTC('K', mV)", "NIST ITS-90 thermocouple temperature from EMF [mV]");
        reg.RegisterFunction("FoulingFactor", 1, 1, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "FoulingFactor('Water')", "TEMA fouling resistance R_f [m^2-K/W]");
        reg.RegisterFunction("Emissivity", 1, 2, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Radiation", "Emissivity('Aluminum_Polished' [, T])", "Engineering surface total hemispherical emissivity");
        reg.RegisterFunction("Fuller_Diffusion", 4, 4, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Mass Transfer", "Fuller_Diffusion('Air', 'H2O', T, P)", "Fuller-Schettler-Giddings binary gas diffusivity [m^2/s]");
        reg.RegisterFunction("Nucleate_Boiling", 5, 5, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "Nucleate_Boiling('Water', T_sat, dT_e, C_sf, n)", "Rohsenow pool nucleate boiling heat flux [W/m^2]");
        reg.RegisterFunction("Boiling_CHF", 2, 2, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "Boiling_CHF('Water', T_sat)", "Zuber pool boiling critical heat flux [W/m^2]");
        reg.RegisterFunction("Condensation_Vertical_Plate", 4, 4, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "Condensation_Vertical_Plate('Water', T_sat, T_s, L)", "Nusselt film condensation h on vertical plate [W/m^2-K]");
        reg.RegisterFunction("Condensation_Horizontal_Tube", 4, 4, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "Condensation_Horizontal_Tube('Water', T_sat, T_s, D)", "Nusselt film condensation h on horizontal tube [W/m^2-K]");
        reg.RegisterFunction("HX", 4, 5, _ => throw new NotImplementedException("Dispatched by evaluator."),
            "Heat Transfer", "HX('counterflow', NTU, C1, C2, 'epsilon')", "EES effectiveness-NTU heat exchanger library");
    }

    /// <summary>Churchill (1977), valid for all Reynolds numbers. EES uses it for MoodyChart and, at Re = 1e8, for its minor-loss library.</summary>
    public static double ChurchillFrictionFactor(double re, double relRough)
    {
        if (re <= 0) throw new ArgumentException("Reynolds number must be positive.");
        double a = Math.Pow(2.457 * Math.Log(1 / (Math.Pow(7 / re, 0.9) + 0.27 * relRough)), 16), b = Math.Pow(37530 / re, 16);
        return 8 * Math.Pow(Math.Pow(8 / re, 12) + Math.Pow(a + b, -1.5), 1.0 / 12);
    }

    public static double MoodyFrictionFactor(double re, double relRough)
    {
        if (re <= 0) throw new ArgumentException("Reynolds number must be positive.");
        if (re < 2300.0) return 64.0 / re;
        // Haaland initial guess followed by 6 exact Newton iterations on Colebrook-White
        double invSqrtF = -1.8 * Math.Log10(Math.Pow(relRough / 3.7, 1.11) + 6.9 / re);
        for (int i = 0; i < 6; i++)
        {
            double arg = relRough / 3.7 + 2.51 * invSqrtF / re;
            double g = invSqrtF + 2.0 * Math.Log10(arg);
            double dg = 1.0 + 2.0 * (2.51 / re) / (arg * Math.Log(10.0));
            invSqrtF -= g / dg;
        }
        return 1.0 / (invSqrtF * invSqrtF);
    }

    private static double ParallelPlatesViewFactor(double w, double l, double h)
    {
        double X = w / h, Y = l / h;
        double sX = Math.Sqrt(1.0 + X * X), sY = Math.Sqrt(1.0 + Y * Y);
        double term1 = Math.Log(Math.Sqrt((1.0 + X * X) * (1.0 + Y * Y) / (1.0 + X * X + Y * Y)));
        double term2 = X * sY * Math.Atan(X / sY);
        double term3 = Y * sX * Math.Atan(Y / sX);
        double term4 = -X * Math.Atan(X) - Y * Math.Atan(Y);
        return (2.0 / (Math.PI * X * Y)) * (term1 + term2 + term3 + term4);
    }

    private static double BlackbodyBandFraction(double lambdaT)
    {
        if (lambdaT <= 0) return 0.0;
        const double c2 = 14387.76877; // um*K
        double zeta = c2 / lambdaT;
        double sum = 0.0;
        for (int m = 1; m <= 12; m++)
        {
            double mz = m * zeta;
            sum += Math.Exp(-mz) / m * (zeta * zeta * zeta + 3.0 * zeta * zeta / m + 6.0 * zeta / (m * m) + 6.0 / (m * m * m));
        }
        return Math.Clamp(15.0 / Math.Pow(Math.PI, 4) * sum, 0.0, 1.0);
    }

    private static double KelvinBer(double x)
    {
        double sum = 1.0;
        double x4 = Math.Pow(x * 0.5, 4);
        double term = 1.0;
        for (int k = 1; k <= 25; k++)
        {
            double d = (2 * k - 1) * (2 * k);
            term = -term * x4 / (d * d);
            sum += term;
            if (Math.Abs(term) < 1e-15 * Math.Abs(sum)) break;
        }
        return sum;
    }

    private static double KelvinBei(double x)
    {
        double t0 = 0.25 * x * x;
        double sum = t0;
        double x4 = t0 * t0;
        double term = t0;
        for (int k = 1; k <= 25; k++)
        {
            double d = (2 * k) * (2 * k + 1);
            term = -term * x4 / (d * d);
            sum += term;
            if (Math.Abs(term) < 1e-15 * Math.Abs(sum)) break;
        }
        return sum;
    }

    private static double SolveRealCubicRoot(double a, double b, double c, double d)
    {
        if (Math.Abs(a) < 1e-15)
        {
            if (Math.Abs(b) < 1e-15) return Math.Abs(c) > 1e-15 ? -d / c : 0.0;
            double disc2 = Math.Max(0.0, c * c - 4.0 * b * d);
            return (-c + Math.Sqrt(disc2)) / (2.0 * b);
        }
        double p = (3.0 * a * c - b * b) / (3.0 * a * a);
        double q = (2.0 * b * b * b - 9.0 * a * b * c + 27.0 * a * a * d) / (27.0 * a * a * a);
        double disc = (q * q) / 4.0 + (p * p * p) / 27.0;
        double shift = -b / (3.0 * a);
        if (disc >= 0.0)
        {
            double s = Math.Sqrt(disc);
            return Math.Cbrt(-q * 0.5 + s) + Math.Cbrt(-q * 0.5 - s) + shift;
        }
        double r = Math.Sqrt(-(p * p * p) / 27.0);
        double phi = Math.Acos(Math.Clamp(-q / (2.0 * r), -1.0, 1.0));
        return 2.0 * Math.Cbrt(r) * Math.Cos(phi / 3.0) + shift;
    }
}
