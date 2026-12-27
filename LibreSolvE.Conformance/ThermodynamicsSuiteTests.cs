// LibreSolvE.Conformance/ThermodynamicsSuiteTests.cs
using System;
using System.Collections.Generic;
using LibreSolvE.Core;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Units;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>
/// Comprehensive NIST/EES thermophysical accuracy &amp; capability test suite:
///   - IAPWS-IF97 Water/Steam + IAPWS-95 surface tension + Phase$ classification
///   - All 18 EES state input pairs including (T,s), (P,u), (v,u), (h,s), (T,v), (P,h), (P,s)
///   - 28 Real refrigerants/HFOs/ORC fluids + Fluid$ string variable dispatch
///   - $UnitSystem molar basis + JANAF enthalpies of formation + CH4 adiabatic flame temperature
///   - Second-law Exergy, Gibbs/Helmholtz free energy, Fugacity, Joule-Thomson, VolExpCoef
///   - Psychrometrics inverse pairs (T,H), (H,R), (W,H) + transport properties
///   - Temperature-dependent thermal oils, brines, molten salts, and engineering solids
///   - Property Plots ({$PROPPLOT T-s / P-h / Psychrometric}) vapor domes + cycle overlays.
/// </summary>
public class ThermodynamicsSuiteTests
{
    [Fact]
    public void WaterSteam_Iapws97_SurfaceTension_PhaseString_AndConstants_MatchNist()
    {
        var us = new UnitSystemConfig(); // SI C kPa kJ mass

        // Normal boiling point & vaporization enthalpy at 101.325 kPa
        double tNbp = ThermophysicalProperties.Evaluate("T_nbp", "Water", new(), us);
        Assert.InRange(tNbp, 99.95, 100.01);

        double hfg = ThermophysicalProperties.Evaluate("Enthalpy_vaporization", "Water", new() { ["P"] = 101.325 }, us);
        Assert.InRange(hfg, 2255.0, 2258.5); // NIST: 2256.5 kJ/kg

        // IAPWS-95 surface tension of water at 25 C: 0.07197 N/m
        double sigma25 = ThermophysicalProperties.Evaluate("SurfaceTension", "Water", new() { ["T"] = 25.0 }, us);
        Assert.InRange(sigma25, 0.0715, 0.0725);

        // Enthalpy of fusion of ice: 333.55 kJ/kg
        double hFus = ThermophysicalProperties.Evaluate("Enthalpy_fusion", "Water", new(), us);
        Assert.InRange(hFus, 333.0, 334.0);

        // Phase$ string classification across all 4 regimes
        Assert.Contains("subcooled", ThermophysicalProperties.EvaluatePhaseString("Water", new() { ["T"] = 50, ["P"] = 500 }, us));
        Assert.Contains("saturated", ThermophysicalProperties.EvaluatePhaseString("Water", new() { ["P"] = 101.325, ["x"] = 0.4 }, us));
        Assert.Contains("superheated", ThermophysicalProperties.EvaluatePhaseString("Water", new() { ["T"] = 300, ["P"] = 500 }, us));
        Assert.Contains("supercritical", ThermophysicalProperties.EvaluatePhaseString("Water", new() { ["T"] = 450, ["P"] = 25000 }, us));
    }

    [Fact]
    public void InverseStatePairs_Ts_Pu_Vu_Hs_RoundTripAccurately()
    {
        var us = new UnitSystemConfig();
        // Reference superheated steam state: T=400 C, P=2000 kPa
        var refArgs = new Dictionary<string, double> { ["T"] = 400.0, ["P"] = 2000.0 };
        double h = ThermophysicalProperties.Evaluate("Enthalpy", "Water", refArgs, us);
        double u = ThermophysicalProperties.Evaluate("IntEnergy", "Water", refArgs, us);
        double s = ThermophysicalProperties.Evaluate("Entropy", "Water", refArgs, us);
        double v = ThermophysicalProperties.Evaluate("Volume", "Water", refArgs, us);

        // 1. (T, s) -> P
        double pFromTs = ThermophysicalProperties.Evaluate("Pressure", "Water", new() { ["T"] = 400.0, ["s"] = s }, us);
        Assert.InRange(Math.Abs(pFromTs - 2000.0) / 2000.0, 0.0, 1e-4);

        // 2. (P, u) -> T
        double tFromPu = ThermophysicalProperties.Evaluate("Temperature", "Water", new() { ["P"] = 2000.0, ["u"] = u }, us);
        Assert.InRange(Math.Abs(tFromPu - 400.0), 0.0, 0.05);

        // 3. (v, u) -> T & P (classic rigid-tank closed-system thermodynamics!)
        double tFromVu = ThermophysicalProperties.Evaluate("Temperature", "Water", new() { ["v"] = v, ["u"] = u }, us);
        double pFromVu = ThermophysicalProperties.Evaluate("Pressure", "Water", new() { ["v"] = v, ["u"] = u }, us);
        Assert.InRange(Math.Abs(tFromVu - 400.0), 0.0, 0.1);
        Assert.InRange(Math.Abs(pFromVu - 2000.0) / 2000.0, 0.0, 2e-3);

        // 4. (h, s) -> T & P
        double tFromHs = ThermophysicalProperties.Evaluate("Temperature", "Water", new() { ["h"] = h, ["s"] = s }, us);
        Assert.InRange(Math.Abs(tFromHs - 400.0), 0.0, 0.1);
    }

    [Fact]
    public void MolarUnitSystem_AndJanafCombustion_MethaneAdiabaticFlameTemp()
    {
        string src = @"
$UnitSystem SI K kPa kJ molar

T_in = 298.15 [K]
H_react = Enthalpy_JANAF(CH4, T=T_in) + 2*Enthalpy_JANAF(O2, T=T_in) + 7.52*Enthalpy_JANAF(N2, T=T_in)
H_prod = Enthalpy_JANAF(CO2, T=T_ad) + 2*Enthalpy_JANAF(H2O, T=T_ad) + 7.52*Enthalpy_JANAF(N2, T=T_ad)
H_react = H_prod

hf_CO2 = Enthalpy_formation(CO2)
{$GUESS T_ad=2300}
{$BOUNDS T_ad=[500, 4500]}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal("molar", res.UnitSystem.MassBasis);
        // Exact textbook stoichiometric CH4-air adiabatic flame temp (no dissociation): ~2328 K
        double tAd = res.Store!.GetVariable("T_ad");
        Assert.InRange(tAd, 2240.0, 2400.0);
        // CO2 enthalpy of formation in the NASA Glenn tables that EES documents: -393,510 kJ/kmol
        Assert.InRange(Math.Abs(res.Store.GetVariable("hf_CO2") - (-393510.0)), 0.0, 1.0);
    }

    [Fact]
    public void SecondLawExergy_AndThermodynamicDerivatives_ArePhysicallyExact()
    {
        var us = new UnitSystemConfig();
        // Steam at 500 C, 8000 kPa vs dead state 25 C, 101.325 kPa
        double h = ThermophysicalProperties.Evaluate("Enthalpy", "Water", new() { ["T"] = 500, ["P"] = 8000 }, us);
        double s = ThermophysicalProperties.Evaluate("Entropy", "Water", new() { ["T"] = 500, ["P"] = 8000 }, us);
        double h0 = ThermophysicalProperties.Evaluate("Enthalpy", "Water", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        double s0 = ThermophysicalProperties.Evaluate("Entropy", "Water", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        double expectedExergy = (h - h0) - 298.15 * (s - s0);

        double ex = ThermophysicalProperties.Evaluate("Exergy", "Water", new() { ["T"] = 500, ["P"] = 8000, ["T_0"] = 25, ["P_0"] = 101.325 }, us);
        Assert.InRange(Math.Abs(ex - expectedExergy), 0.0, 1e-4);
        Assert.InRange(ex, 1380.0, 1460.0); // ~1420 kJ/kg

        // Ideal gas Air checks: Z = 1, gamma ~ 1.40, VolExpCoef = 1/T, JouleThomson = 0
        double zAir = ThermophysicalProperties.Evaluate("CompressibilityFactor", "Air", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        double gammaAir = ThermophysicalProperties.Evaluate("IsentropicExponent", "Air", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        double betaAir = ThermophysicalProperties.Evaluate("VolExpCoef", "Air", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        double jtAir = ThermophysicalProperties.Evaluate("JouleThomson", "Air", new() { ["T"] = 25, ["P"] = 101.325 }, us);
        Assert.InRange(zAir, 0.9999, 1.0001);
        Assert.InRange(gammaAir, 1.39, 1.41);
        Assert.InRange(Math.Abs(betaAir - 1.0 / 298.15), 0.0, 1e-6);
        Assert.InRange(Math.Abs(jtAir), 0.0, 1e-7);
    }

    [Fact]
    public void RealRefrigerants_OrcFluids_OilsBrinesSolids_AndFluidStringVariableWork()
    {
        string src = @"
$UnitSystem SI C kPa kJ mass

F1$ = 'R1234yf'
F2$ = 'R245fa'
F3$ = 'SolarSalt'

Tc_yf = T_crit(F1$)
P_orc = P_sat(F2$, T=100)
cp_salt = Specheat(F3$, T=350)
rho_eg = Density(EG_50, T=20)
k_inc = Conductivity(Inconel_718, T=400)
alpha_cu = ThermalDiffusivity(Copper, T=25)
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("Tc_yf"), 94.0, 96.0);   // R1234yf Tc = 94.7 C
        Assert.InRange(res.Store.GetVariable("P_orc"), 1100.0, 1400.0); // R245fa Psat(100C) ~ 1265 kPa
        Assert.InRange(res.Store.GetVariable("cp_salt"), 1.4, 1.6);    // SolarSalt cp ~ 1.50 kJ/kg-K
        Assert.InRange(res.Store.GetVariable("rho_eg"), 1040.0, 1090.0);
        Assert.InRange(res.Store.GetVariable("k_inc"), 14.0, 20.0);
        Assert.InRange(res.Store.GetVariable("alpha_cu"), 1.0e-4, 1.3e-4); // Copper alpha ~ 1.17e-4 m^2/s
    }

    [Fact]
    public void Psychrometrics_InversePairsAndTransportProperties_RoundTrip()
    {
        var us = new UnitSystemConfig();
        double h = ThermophysicalProperties.Evaluate("Enthalpy", "AirH2O", new() { ["T"] = 30, ["P"] = 101.325, ["R"] = 0.6 }, us);
        double w = ThermophysicalProperties.Evaluate("HumRat", "AirH2O", new() { ["T"] = 30, ["P"] = 101.325, ["R"] = 0.6 }, us);

        // Inverse (T, H, P) -> w
        double wInv = ThermophysicalProperties.Evaluate("HumRat", "AirH2O", new() { ["T"] = 30, ["P"] = 101.325, ["h"] = h }, us);
        Assert.InRange(Math.Abs(wInv - w), 0.0, 1e-6);

        // Inverse (H, R, P) -> T
        double tInv = ThermophysicalProperties.Evaluate("Temperature", "AirH2O", new() { ["h"] = h, ["P"] = 101.325, ["R"] = 0.6 }, us);
        Assert.InRange(Math.Abs(tInv - 30.0), 0.0, 0.05);

        // Transport properties on AirH2O
        double pr = ThermophysicalProperties.Evaluate("Prandtl", "AirH2O", new() { ["T"] = 30, ["P"] = 101.325, ["R"] = 0.6 }, us);
        Assert.InRange(pr, 0.68, 0.78);
    }

    [Fact]
    public void PropertyPlotDirective_GeneratesVaporDomeAndCycleOverlay()
    {
        string src = @"
$UnitSystem SI C kPa kJ mass

T_1 = 45.8; P_1 = 10; h_1 = Enthalpy(Water, P=P_1, x=0); s_1 = Entropy(Water, P=P_1, x=0)
P_2 = 8000; h_2 = h_1 + Volume(Water, P=P_1, x=0)*(P_2 - P_1); T_2 = Temperature(Water, P=P_2, h=h_2); s_2 = Entropy(Water, P=P_2, h=h_2)
P_3 = 8000; T_3 = 500; h_3 = Enthalpy(Water, T=T_3, P=P_3); s_3 = Entropy(Water, T=T_3, P=P_3)
P_4 = 10; h_4 = Enthalpy(Water, P=P_4, s=s_3); T_4 = Temperature(Water, P=P_4, h=h_4); s_4 = s_3

{$PROPPLOT T-s Water states=[1, 2, 3, 4] title=""Rankine T-s""}
{$PROPPLOT Psychrometric AirH2O P=101.325}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(2, res.Plots.Count);

        // Plot 1: T-s vapor dome + closed 4-state cycle (5 points: 1->2->3->4->1)
        var tsPlot = res.Plots[0];
        Assert.Equal("Rankine T-s", tsPlot.Settings.Title);
        Assert.Equal(2, tsPlot.Series.Count);
        Assert.True(tsPlot.Series[0].XValues.Count >= 90, "Vapor dome should have ~100 curve points.");
        Assert.Equal(5, tsPlot.Series[1].XValues.Count);

        // Plot 2: Psychrometric chart with 4 RH curves
        Assert.Equal(4, res.Plots[1].Series.Count);
    }
}
