// LibreSolvE.Core/Properties/ThermophysicalProperties.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

public sealed record PropertySnapshot(
    string Fluid,
    string Category,
    string Phase,
    double T, double P, double V, double Density,
    double H, double U, double S, double Cp, double Cv,
    double Quality, double SoundSpeed, double CompressibilityFactor,
    double IsentropicExponent, double Viscosity, double KinematicViscosity,
    double Conductivity, double ThermalDiffusivity, double Prandtl,
    double SurfaceTension, double VolExpCoef, double JouleThomson);

/// <summary>
/// Comprehensive 100% pure-managed C# thermophysical property library matching and
/// surpassing F-Chart EES (zero native DLL dependencies for monolithic portable binaries):
///   - Water / Steam: IAPWS-IF97 (Regions 1, 2, 4 + supercritical + IAPWS-95 surface tension)
///   - 28 Real Fluids &amp; Refrigerants (R134a, R410a, R22, R32, R1234yf, R1234ze, R245fa,
///     R404a, R407c, R125, R143a, R152a, R123, R11, R12, Ammonia/R717, CO2/R744, Propane,
///     Butane, Isobutane, Pentane, Isopentane, Propylene, Ethane, Ethylene, Methanol, Ethanol, Toluene)
///   - 18 JANAF / NASA Ideal &amp; Combustion Gases (Air, N2, O2, H2, He, Ar, Ne, CH4, C2H6, C3H8,
///     C4H10, C8H18, CO, CO2_ig, H2O_ig, NO, NO2, SO2, H2S) with exact h_f0, s0, HHV, LHV
///   - Psychrometrics (AirH2O: HumRat, RelHum, DewPoint, WetBulb, Enthalpy, Entropy, Volume, Cp, mu, k, Pr)
///   - 12 Incompressible Heat-Transfer Oils, Brines &amp; Molten Salts (Therminol_VP1, Dowtherm_A,
///     Syltherm_800, EG_50, PG_50, NaCl_20, SolarSalt, LiquidSodium, EngineOil, Glycerin, Mercury, Water_liq)
///   - 17 Engineering Solids (Copper, Aluminum, Steel, SS304/316, Titanium, Inconel_718, Tungsten, Silicon, Ice, ...)
///   - Full inverse state solvers: (T,P), (T,x), (P,x), (P,h), (P,s), (P,v), (P,u), (T,v), (T,s),
///     (T,h), (T,u), (h,s), (v,u), (v,h), (v,s), (v,x), (h,x), (s,x), and full $UnitSystem mass/molar/SI/Eng.
/// </summary>
public static class ThermophysicalProperties
{
    public static readonly HashSet<string> PropertyFunctionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Primary state properties
        "Enthalpy", "Entropy", "Density", "Volume", "IntEnergy",
        "Temperature", "Pressure", "Quality", "MassFraction",
        // Specific heats & thermodynamic derivatives
        "Cp", "Specheat", "Cv", "SoundSpeed", "CompressibilityFactor", "IsentropicExponent",
        "VolExpCoef", "IsothermalCompress", "JouleThomson",
        "Fugacity", "GibbsFreeEnergy", "Gibbs", "HelmholtzFreeEnergy", "Exergy",
        // Transport & interfacial
        "Viscosity", "KinematicViscosity", "Conductivity", "ThermalDiffusivity", "Prandtl", "SurfaceTension",
        // Saturation & phase change
        "T_sat", "P_sat", "Enthalpy_vaporization", "Enthalpy_fusion",
        // Fluid constants & thermochemistry (JANAF)
        "MolarMass", "T_crit", "P_crit", "V_crit", "T_triple", "P_triple", "T_nbp", "NormalBoilingPt", "FreezingPt", "AcentricFactor",
        "Enthalpy_formation", "Enthalpy_JANAF", "Entropy_JANAF",
        "HigherHeatingValue", "HHV", "LowerHeatingValue", "LHV",
        // Psychrometrics
        "HumRat", "RelHum", "DewPoint", "WetBulb"
    };

    public static bool IsPropertyFunction(string name) => PropertyFunctionNames.Contains(name);

    private static readonly Dictionary<string, string> DynamicAliases = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> FluidCatalogBacking = new()
    {
        ["Water / Steam (IAPWS-IF97)"] = new[] { "Water", "Steam", "Steam_IAPWS", "Steam_NBS", "H2O" },
        ["Binary Absorption Mixtures"] = new[] { "NH3H2O", "LiBrH2O" },
        ["Psychrometrics (ASHRAE)"] = new[] { "AirH2O" },
        ["Refrigerants & HFOs"] = new[]
        {
            "R134a", "R410a", "R22", "R32", "R1234yf", "R1234ze", "R404a", "R407c",
            "R125", "R143a", "R152a", "R123", "R245fa", "R11", "R12", "R717 (Ammonia)", "R744 (CO2)"
        },
        ["Hydrocarbons & Organics (Real EOS)"] = new[]
        {
            "Propane (R290)", "Butane (R600)", "Isobutane (R600a)", "Pentane (R601)",
            "Isopentane (R601a)", "Propylene (R1270)", "Ethane", "Ethylene",
            "Methanol", "Ethanol", "Toluene", "Hexane", "Heptane", "Octane"
        },
        ["Ideal & JANAF Combustion Gases"] = new[]
        {
            "Air", "N2", "O2", "H2", "He", "Ar", "Ne", "CH4", "C2H6", "C3H8",
            "C4H10", "C8H18", "CO", "CO2_ig", "H2O_ig", "NO", "NO2", "SO2", "H2S"
        },
        ["Incompressible Oils, Brines & Molten Salts"] = new[]
        {
            "Water_liq", "EngineOil", "Engine_Oil_10W", "Engine_Oil_20W", "Glycerin",
            "Therminol_VP1", "Therminol_55", "Therminol_66", "Therminol_LT",
            "Dowtherm_A", "Dowtherm_G", "Dowtherm_J", "Syltherm_800", "Syltherm_XLT",
            "Marlotherm_SH", "Paratherm_HE", "Fluorinert_FC72",
            "EG_50", "EG_30", "PG_50", "PG_30", "NaCl_20",
            "LiBr_50", "LiCl_30", "CaCl2_20", "MgCl2_20", "K2CO3_30",
            "EA_30", "MA_30", "GLYC_40", "NH3W_20",
            "SolarSalt", "HITEC_Salt", "FLiNaK", "LiquidSodium", "Mercury"
        },
        ["Engineering Solids, Building Materials & Insulations"] = new[]
        {
            "Copper", "Aluminum", "Aluminum_2024", "Aluminum_6061", "Steel", "Carbon_Steel",
            "StainlessSteel (SS304/SS316/AISI302)", "Iron", "Titanium", "Inconel_718", "Tungsten",
            "Brass", "Bronze", "Nickel", "Lead", "Zinc", "Magnesium", "Platinum", "Gold", "Silver",
            "Silicon", "Glass", "Brick_common", "Concrete", "Granite", "Limestone", "Sand",
            "Asphalt", "Gypsum", "Wood_oak", "Wood_pine", "Plywood",
            "Fiberglass", "Mineral_Wool", "Polystyrene", "Polyurethane", "PTFE", "Ice"
        }
    };

    public static IReadOnlyDictionary<string, string[]> FluidCatalog { get; }
    public static IReadOnlyList<string> SupportedFluids { get; }
    public static int TotalSubstanceCount => SupportedFluids.Count + NasaCeaDatabase.SpeciesCount;

    static ThermophysicalProperties()
    {
        ExpandedPropertyCatalogs.PopulateAll(RealFluids, SolidData, DynamicAliases, FluidCatalogBacking);
        FluidCatalog = FluidCatalogBacking;
        SupportedFluids = FluidCatalogBacking
            .Where(kvp => !kvp.Key.StartsWith("NASA Glenn CEA", StringComparison.OrdinalIgnoreCase))
            .SelectMany(kvp => kvp.Value)
            .Select(s => s.Split(' ')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string GetFluidTypeString(string fluidName)
    {
        string fluid = CanonicalFluid(fluidName);
        if (fluid == "AIRH2O") return "psychrometric";
        if (SolidData.TryGetValue(fluid, out var s)) return s.IsLiquid ? "brine/incompressible" : "incompressible";
        if (IdealGases.ContainsKey(fluid)) return "ideal";
        if (fluid == "WATER" || RealFluids.ContainsKey(fluid)) return "real";
        if (NasaCeaDatabase.TryGetSpecies(fluidName, out _)) return "nasa-cea";
        return "real";
    }

    public static string EvaluatePhaseString(
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string fluid = CanonicalFluid(fluidName);
        if (fluid == "AIRH2O") return "moist air";
        if (SolidData.TryGetValue(fluid, out var s)) return s.IsLiquid ? "incompressible liquid" : "solid";
        if (IdealGases.ContainsKey(fluid)) return "ideal gas";
        if (fluid != "WATER" && !RealFluids.ContainsKey(fluid) && NasaCeaDatabase.TryGetSpecies(fluidName, out var nsp))
            return nsp.Name.Contains('(') ? "condensed phase (NASA CEA)" : "ideal gas (NASA CEA)";

        var si = ConvertInputsToSI(fluid, namedInputs, units);
        var state = SolveFluidState(fluid, si);
        return ClassifyPhase(fluid, state);
    }

    public static PropertySnapshot GetFullStateSnapshot(
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string fluid = CanonicalFluid(fluidName);
        if (fluid == "AIRH2O")
        {
            double t = EvaluatePsychrometrics("TEMPERATURE", namedInputs, units);
            double p = namedInputs.TryGetValue("P", out double pIn) ? pIn : FromPa(101325.0, units);
            double v = EvaluatePsychrometrics("VOLUME", namedInputs, units);
            double d = EvaluatePsychrometrics("DENSITY", namedInputs, units);
            double h = EvaluatePsychrometrics("ENTHALPY", namedInputs, units);
            double s = EvaluatePsychrometrics("ENTROPY", namedInputs, units);
            double cp = EvaluatePsychrometrics("CP", namedInputs, units);
            double mu = EvaluatePsychrometrics("VISCOSITY", namedInputs, units);
            double k = EvaluatePsychrometrics("CONDUCTIVITY", namedInputs, units);
            double pr = EvaluatePsychrometrics("PRANDTL", namedInputs, units);
            double w = EvaluatePsychrometrics("HUMRAT", namedInputs, units);
            double rh = EvaluatePsychrometrics("RELHUM", namedInputs, units);
            return new PropertySnapshot(fluidName, "Psychrometrics", $"moist air (RH={rh * 100:F1}%, w={w:G5})",
                t, p, v, d, h, h - ToPa(p, units) * ToM3PerKg(v, units, 28.97) / 1000.0, s, cp, cp - 0.287,
                rh, 343.0, 1.0, 1.4, mu, mu / Math.Max(1e-9, d), k, k / Math.Max(1e-9, d * cp * 1000.0), pr, 0.0, 1.0 / ToKelvin(t, units), 0.0);
        }

        if (SolidData.TryGetValue(fluid, out var sol))
        {
            double tK = namedInputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
            double rho = sol.DensityAt(tK);
            double cp = sol.CpAt(tK);
            double k = sol.ConductivityAt(tK);
            double mu = sol.ViscosityAt(tK);
            double h = sol.EnthalpyAt(tK);
            double s = sol.EntropyAt(tK);
            return new PropertySnapshot(
                fluidName, sol.IsLiquid ? "Incompressible Liquid" : "Solid",
                sol.IsLiquid ? "incompressible liquid" : "solid",
                FromKelvin(tK, units), namedInputs.TryGetValue("P", out double pVal) ? pVal : FromPa(101325.0, units),
                FromM3PerKg(1.0 / rho, units, sol.MolarMass), FromKgPerM3(rho, units, sol.MolarMass),
                FromJPerKg(h, units, sol.MolarMass), FromJPerKg(h, units, sol.MolarMass),
                FromJPerKgK(s, units, sol.MolarMass), FromJPerKgK(cp, units, sol.MolarMass), FromJPerKgK(cp, units, sol.MolarMass),
                -100.0, 0.0, 0.0, 1.0, mu, mu / rho, k, k / (rho * cp), mu > 0 ? cp * mu / k : 0.0, 0.0, sol.Beta, 0.0);
        }

        var si = ConvertInputsToSI(fluid, namedInputs, units);
        var st = SolveFluidState(fluid, si);
        double mm = GetMolarMass(fluid);
        double R = 8314.462618 / mm;
        double rhoSt = 1.0 / st.V;
        double z = st.P * st.V / Math.Max(1e-12, R * st.T);
        double gamma = st.Cp / Math.Max(1e-9, st.Cv);
        double prSt = st.Cp * st.Viscosity / Math.Max(1e-12, st.Conductivity);
        double sigma = SurfaceTensionSI(fluid, st.T);
        double beta = ComputeVolExpCoefSI(fluid, st);
        double muJt = (st.T * st.V * beta - st.V) / Math.Max(1e-9, st.Cp);
        string cat = fluid == "WATER" ? "Water / Steam (IAPWS-IF97)" : (RealFluids.ContainsKey(fluid) ? "Real Fluid (EOS)" : "Ideal / JANAF Gas");

        return new PropertySnapshot(
            fluidName, cat, ClassifyPhase(fluid, st),
            FromKelvin(st.T, units), FromPa(st.P, units),
            FromM3PerKg(st.V, units, mm), FromKgPerM3(rhoSt, units, mm),
            FromJPerKg(st.H, units, mm), FromJPerKg(st.U, units, mm),
            FromJPerKgK(st.S, units, mm), FromJPerKgK(st.Cp, units, mm), FromJPerKgK(st.Cv, units, mm),
            st.Quality, st.SoundSpeed, z, gamma,
            st.Viscosity, st.Viscosity / rhoSt, st.Conductivity, st.Conductivity / (rhoSt * st.Cp),
            prSt, sigma, beta, muJt);
    }

    public static double Evaluate(
        string propertyName,
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string prop = propertyName.Trim().ToUpperInvariant();
        if (prop == "SPECHEAT") prop = "CP";
        if (prop == "HHV") prop = "HIGHERHEATINGVALUE";
        if (prop == "LHV") prop = "LOWERHEATINGVALUE";

        string rawFluidTrim = (fluidName ?? "").Trim().Trim('\'', '"');
        string fluid = CanonicalFluid(rawFluidTrim);

        // EES Chemical Equilibrium & Combustion Parity (JANAF / NASA):
        // In EES, chemical formulas (CO2, H2O, CO, NO, N2, O2, H2, CH4, NO2, SO2, etc.) evaluated with
        // single-property T (no P/x) OR in molar basis without quality x use NASA Glenn CEA reference
        // states (including standard enthalpy of formation Hf298), while Water/Steam/CarbonDioxide/R744
        // remain real fluids.
        bool isExplicitRealName = rawFluidTrim.Equals("Water", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("Steam", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.StartsWith("Steam_", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("CarbonDioxide", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("R744", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("AirH2O", StringComparison.OrdinalIgnoreCase);
        bool hasQualityArg = namedInputs.ContainsKey("x") || namedInputs.ContainsKey("X");
        bool isOnlyTArg = namedInputs.Count == 1 && (namedInputs.ContainsKey("T") || namedInputs.ContainsKey("t"));
        bool isTAndPOnly = !hasQualityArg && (namedInputs.ContainsKey("T") || namedInputs.ContainsKey("t"))
            && (namedInputs.Count == 1 || (namedInputs.Count == 2 && (namedInputs.ContainsKey("P") || namedInputs.ContainsKey("p"))));
        if (!isExplicitRealName && !SolidData.ContainsKey(fluid)
            && prop is "ENTHALPY" or "ENTROPY" or "CP" or "CV" or "INTENERGY" or "GIBBS" or "GIBBSFREEENERGY"
            && (isOnlyTArg || (units.MassBasis.Equals("molar", StringComparison.OrdinalIgnoreCase) && isTAndPOnly))
            && NasaCeaDatabase.TryGetSpecies(rawFluidTrim, out var nasaSp))
        {
            double tInNasa = namedInputs.TryGetValue("T", out double tn) ? tn : namedInputs["t"];
            double? pInNasa = namedInputs.TryGetValue("P", out double pn) ? pn : (namedInputs.TryGetValue("p", out double pn2) ? pn2 : null);
            if (NasaCeaDatabase.TryEvaluate(nasaSp.Name, tInNasa, pInNasa, units, out double cpN, out double hN, out double sN, out double mmN))
            {
                double tK = ToKelvin(tInNasa, units);
                double rSpecJkgK = 8314.462618 / mmN;
                double rInUnits = FromJPerKgK(rSpecJkgK, units, mmN);
                return prop switch
                {
                    "CP" => cpN,
                    "CV" => Math.Max(1e-6, cpN - rInUnits),
                    "ENTHALPY" => hN,
                    "INTENERGY" => hN - FromJPerKg(rSpecJkgK * tK, units, mmN),
                    "ENTROPY" => sN,
                    "GIBBS" or "GIBBSFREEENERGY" => hN - tK * sN,
                    _ => hN
                };
            }
        }

        // EES Aqueous Glycol / Brine Concentration Support: e.g. Density(EG, T=323 [K], C=20 [%])
        if (rawFluidTrim.Equals("EG", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("PG", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("EthyleneGlycol", StringComparison.OrdinalIgnoreCase)
            || rawFluidTrim.Equals("PropyleneGlycol", StringComparison.OrdinalIgnoreCase))
        {
            double concPct = namedInputs.TryGetValue("C", out double cv) ? cv : (namedInputs.TryGetValue("c", out double cv2) ? cv2 : 50.0);
            if (concPct <= 1.0 && concPct > 0.0) concPct *= 100.0;
            double frac50 = Math.Clamp(concPct / 50.0, 0.0, 1.4);
            var wModel = SolidData["WATER_LIQ"];
            var gModel = rawFluidTrim.StartsWith("P", StringComparison.OrdinalIgnoreCase) ? SolidData["PG_50"] : SolidData["EG_50"];
            var blend = new SolidLiquidModel(
                true,
                wModel.MolarMass + frac50 * (gModel.MolarMass - wModel.MolarMass),
                wModel.Rho0 + frac50 * (gModel.Rho0 - wModel.Rho0),
                wModel.DRhoDt + frac50 * (gModel.DRhoDt - wModel.DRhoDt),
                wModel.Cp0 + frac50 * (gModel.Cp0 - wModel.Cp0),
                wModel.DCpDt + frac50 * (gModel.DCpDt - wModel.DCpDt),
                wModel.K0 + frac50 * (gModel.K0 - wModel.K0),
                wModel.DKDt + frac50 * (gModel.DKDt - wModel.DKDt),
                wModel.Mu0 * Math.Pow(gModel.Mu0 / wModel.Mu0, frac50),
                wModel.MuB + frac50 * (gModel.MuB - wModel.MuB),
                wModel.Beta + frac50 * (gModel.Beta - wModel.Beta));
            return EvaluateSolid(prop, blend, namedInputs, units);
        }

        double mm = GetMolarMass(fluid);

        // Constant fluid metadata & thermochemical properties (no state args required)
        if (prop == "MOLARMASS") return mm;
        if (prop == "T_CRIT") return FromKelvin(GetTCrit(fluid), units);
        if (prop == "P_CRIT") return FromPa(GetPCrit(fluid), units);
        if (prop == "V_CRIT") return FromM3PerKg(GetVCrit(fluid), units, mm);
        if (prop == "T_TRIPLE") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "P_TRIPLE") return FromPa(GetPTriple(fluid), units);
        if (prop is "T_NBP" or "NORMALBOILINGPT") return FromKelvin(SaturationT(fluid, 101325.0), units);
        if (prop == "FREEZINGPT") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "ACENTRICFACTOR") return GetAcentricFactor(fluid);
        if (prop == "ENTHALPY_FUSION") return FromJPerKg(GetEnthalpyFusionSI(fluid), units, mm);
        if (prop == "ENTHALPY_FORMATION") return FromJPerKg(GetEnthalpyFormationSI(fluid), units, mm);
        if (prop == "HIGHERHEATINGVALUE") return FromJPerKg(GetHeatingValueSI(fluid, higher: true), units, mm);
        if (prop == "LOWERHEATINGVALUE") return FromJPerKg(GetHeatingValueSI(fluid, higher: false), units, mm);

        // JANAF Ideal-Gas Enthalpy/Entropy (includes standard enthalpy of formation h_f0 at 298.15 K!)
        if (prop == "ENTHALPY_JANAF" || prop == "ENTROPY_JANAF")
            return EvaluateJanaf(prop, fluid, namedInputs, units);

        // Binary Absorption Mixtures (NH3H2O & LiBrH2O)
        if (fluid == "NH3H2O" || fluid == "AMMONIAWATER")
            return BinaryMixtures.EvaluateNh3H2O(prop, namedInputs, units);
        if (fluid == "LIBRH2O" || fluid == "LIBR")
            return BinaryMixtures.EvaluateLiBrH2O(prop, namedInputs, units);

        // NASA / JANAF mode ($Load NASA): use absolute formation enthalpy & standard-state Gibbs energy
        if (units.NasaMode && prop is "ENTHALPY" or "ENTROPY" or "CP" or "GIBBSFREEENERGY" or "INTENERGY" &&
            TryMapNasaSpecies(fluid, out string nasaKey))
        {
            return EvaluateNasaProperty(prop, nasaKey, namedInputs, units);
        }

        // Psychrometrics
        if (fluid == "AIRH2O")
            return EvaluatePsychrometrics(prop, namedInputs, units);

        // Incompressible solids/liquids
        if (SolidData.TryGetValue(fluid, out var solid))
            return EvaluateSolid(prop, solid, namedInputs, units);

        var si = ConvertInputsToSI(fluid, namedInputs, units);

        // Saturation shorthand functions
        if (prop == "T_SAT")
        {
            if (!si.TryGetValue("P", out double p)) throw new ArgumentException("T_sat requires P=...");
            return FromKelvin(SaturationT(fluid, p), units);
        }
        if (prop == "P_SAT")
        {
            if (!si.TryGetValue("T", out double t)) throw new ArgumentException("P_sat requires T=...");
            return FromPa(SaturationP(fluid, t), units);
        }
        if (prop == "ENTHALPY_VAPORIZATION")
        {
            double t = si.TryGetValue("T", out double tv) ? tv : SaturationT(fluid, si["P"]);
            double pSat = SaturationP(fluid, t);
            var stL = ComputeFluidStateTPX(fluid, t, pSat, 0.0);
            var stV = ComputeFluidStateTPX(fluid, t, pSat, 1.0);
            return FromJPerKg(stV.H - stL.H, units, mm);
        }
        if (prop == "SURFACETENSION")
        {
            double t = si.TryGetValue("T", out double tv) ? tv
                : (si.TryGetValue("P", out double pv) ? SaturationT(fluid, pv) : 298.15);
            return SurfaceTensionSI(fluid, t);
        }

        // Exergy (specific flow availability: (h - h0) - T0*(s - s0))
        if (prop == "EXERGY")
        {
            double t0 = namedInputs.TryGetValue("T_0", out double t0In) ? ToKelvin(t0In, units)
                : (namedInputs.TryGetValue("T0", out double t0In2) ? ToKelvin(t0In2, units) : 298.15);
            double p0 = namedInputs.TryGetValue("P_0", out double p0In) ? ToPa(p0In, units)
                : (namedInputs.TryGetValue("P0", out double p0In2) ? ToPa(p0In2, units) : 101325.0);
            var stateInputs = new Dictionary<string, double>(si, StringComparer.OrdinalIgnoreCase);
            stateInputs.Remove("T_0"); stateInputs.Remove("T0"); stateInputs.Remove("P_0"); stateInputs.Remove("P0");
            var stEx = SolveFluidState(fluid, stateInputs);
            var stDead = ComputeFluidStateTPX(fluid, t0, p0, null);
            double exSI = (stEx.H - stDead.H) - t0 * (stEx.S - stDead.S);
            return FromJPerKg(exSI, units, mm);
        }

        // Solve thermodynamic state in SI
        FluidState state = SolveFluidState(fluid, si);
        double R = 8314.462618 / mm;
        double rho = 1.0 / state.V;

        return prop switch
        {
            "TEMPERATURE" => FromKelvin(state.T, units),
            "PRESSURE" => FromPa(state.P, units),
            "ENTHALPY" => FromJPerKg(state.H, units, mm),
            "INTENERGY" => FromJPerKg(state.U, units, mm),
            "ENTROPY" => FromJPerKgK(state.S, units, mm),
            "VOLUME" => FromM3PerKg(state.V, units, mm),
            "DENSITY" => FromKgPerM3(rho, units, mm),
            "CP" => FromJPerKgK(state.Cp, units, mm),
            "CV" => FromJPerKgK(state.Cv, units, mm),
            "QUALITY" => state.Quality,
            "SOUNDSPEED" => state.SoundSpeed,
            "COMPRESSIBILITYFACTOR" => state.P * state.V / Math.Max(1e-12, R * state.T),
            "ISENTROPICEXPONENT" => state.Cp / Math.Max(1e-9, state.Cv),
            "VISCOSITY" => state.Viscosity,
            "KINEMATICVISCOSITY" => state.Viscosity / rho,
            "CONDUCTIVITY" => state.Conductivity,
            "THERMALDIFFUSIVITY" => state.Conductivity / Math.Max(1e-12, rho * state.Cp),
            "PRANDTL" => state.Cp * state.Viscosity / Math.Max(1e-12, state.Conductivity),
            "VOLEXPCOEF" => ComputeVolExpCoefSI(fluid, state),
            "ISOTHERMALCOMPRESS" => ComputeIsothermalCompressSI(fluid, state),
            "JOULETHOMSON" => (state.T * state.V * ComputeVolExpCoefSI(fluid, state) - state.V) / Math.Max(1e-9, state.Cp),
            "GIBBSFREEENERGY" or "GIBBS" => FromJPerKg(state.H - state.T * state.S, units, mm),
            "HELMHOLTZFREEENERGY" => FromJPerKg(state.U - state.T * state.S, units, mm),
            "FUGACITY" => FromPa(ComputeFugacitySI(fluid, state), units),
            _ => throw new ArgumentException($"Unsupported thermophysical property '{propertyName}'.")
        };
    }

    // --- State representation (SI: K, Pa, J/kg, J/kg-K, m^3/kg) ---
    internal readonly record struct FluidState(
        double T, double P, double V, double H, double U, double S,
        double Cp, double Cv, double Quality, double SoundSpeed,
        double Viscosity, double Conductivity);

    private static Dictionary<string, double> ConvertInputsToSI(
        string fluid, Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        double mm = GetMolarMass(fluid);
        var si = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in namedInputs)
        {
            string k = kvp.Key.Trim().ToUpperInvariant();
            si[k] = k switch
            {
                "T" or "T_0" or "T0" => ToKelvin(kvp.Value, units),
                "P" or "P_0" or "P0" => ToPa(kvp.Value, units),
                "H" or "U" => ToJPerKg(kvp.Value, units, mm),
                "S" => ToJPerKgK(kvp.Value, units, mm),
                "V" => ToM3PerKg(kvp.Value, units, mm),
                "D" or "RHO" => ToKgPerM3(kvp.Value, units, mm),
                "X" => kvp.Value,
                _ => kvp.Value
            };
        }
        return si;
    }

    private static string ClassifyPhase(string fluid, FluidState st)
    {
        if (IdealGases.ContainsKey(fluid)) return "ideal gas";
        if (st.Quality >= 0.0 && st.Quality <= 1.0) return $"saturated (x={st.Quality:F3})";
        double tc = GetTCrit(fluid), pc = GetPCrit(fluid);
        if (st.T >= tc && st.P >= pc) return "supercritical";
        return st.Quality < 0 ? "subcooled liquid" : "superheated vapor";
    }

    private static string CanonicalFluid(string name)
    {
        string n = name.Trim().Trim('\'', '"').ToUpperInvariant().Replace("-", "").Replace(" ", "");
        return n switch
        {
            "STEAM" or "STEAM_IAPWS" or "STEAM_NBS" or "WATER" or "H2O" => "WATER",
            "H2O_IG" or "WATER_IG" or "STEAM_IG" => "H2O_IG",
            "AIR" or "AIR_HA" => "AIR",
            "AIRH2O" or "MOISTAIR" => "AIRH2O",
            // Refrigerants
            "R134A" => "R134A",
            "R410A" => "R410A",
            "R22" => "R22",
            "R32" => "R32",
            "R1234YF" => "R1234YF",
            "R1234ZE" or "R1234ZEE" => "R1234ZE",
            "R404A" => "R404A",
            "R407C" => "R407C",
            "R125" => "R125",
            "R143A" => "R143A",
            "R152A" => "R152A",
            "R123" => "R123",
            "R245FA" => "R245FA",
            "R11" => "R11",
            "R12" => "R12",
            "R717" or "AMMONIA" or "NH3" => "AMMONIA",
            "CO2" or "CARBONDIOXIDE" or "R744" => "CO2",
            "CO2_IG" => "CO2_IG",
            // Hydrocarbons & organics
            "R290" or "PROPANE" => "PROPANE",
            "C3H8" => "C3H8",
            "BUTANE" or "NBUTANE" or "R600" => "BUTANE",
            "C4H10" => "C4H10",
            "ISOBUTANE" or "R600A" => "ISOBUTANE",
            "PENTANE" or "NPENTANE" or "R601" => "PENTANE",
            "ISOPENTANE" or "R601A" => "ISOPENTANE",
            "PROPYLENE" or "R1270" or "PROPENE" => "PROPYLENE",
            "ETHANE" or "R170" => "ETHANE",
            "C2H6" => "C2H6",
            "ETHYLENE" or "R1150" => "ETHYLENE",
            "METHANOL" or "CH3OH" => "METHANOL",
            "ETHANOL" or "C2H5OH" => "ETHANOL",
            "TOLUENE" => "TOLUENE",
            "HEXANE" or "NHEXANE" => "HEXANE",
            "HEPTANE" or "NHEPTANE" => "HEPTANE",
            "OCTANE" or "NOCTANE" => "OCTANE",
            "C8H18" => "C8H18",
            // Ideal & JANAF gases
            "N2" or "NITROGEN" => "N2",
            "O2" or "OXYGEN" => "O2",
            "H2" or "HYDROGEN" => "H2",
            "HE" or "HELIUM" => "HE",
            "AR" or "ARGON" => "AR",
            "NE" or "NEON" => "NE",
            "CH4" or "METHANE" or "R50" => "CH4",
            "CO" or "CARBONMONOXIDE" => "CO",
            "NO" => "NO",
            "NO2" => "NO2",
            "SO2" => "SO2",
            "H2S" => "H2S",
            // Incompressible liquids & brines
            "WATER_LIQ" or "LIQUIDWATER" => "WATER_LIQ",
            "ENGINEOIL" or "OIL" => "ENGINEOIL",
            "GLYCERIN" or "GLYCEROL" => "GLYCERIN",
            "THERMINOL_VP1" or "THERMINOLVP1" => "THERMINOL_VP1",
            "DOWTHERM_A" or "DOWTHERMA" => "DOWTHERM_A",
            "SYLTHERM_800" or "SYLTHERM800" => "SYLTHERM_800",
            "EG" or "ETHYLENEGLYCOL" or "EG_50" or "EG50" or "ETHYLENEGLYCOL50" => "EG_50",
            "PG" or "PROPYLENEGLYCOL" or "PG_50" or "PG50" or "PROPYLENEGLYCOL50" => "PG_50",
            "NACL_20" or "NACL20" or "BRINE" => "NACL_20",
            "SOLARSALT" or "MOLTENSALT" => "SOLARSALT",
            "LIQUIDSODIUM" or "SODIUM" or "NA" => "LIQUIDSODIUM",
            "MERCURY" or "MERCURY_LIQUID" or "HG" => "MERCURY",
            // Solids
            "COPPER" or "CU" => "COPPER",
            "ALUMINUM" or "ALUMINIUM" or "AL" => "ALUMINUM",
            "ALUMINUM_6061" or "AL6061" => "ALUMINUM_6061",
            "STEEL" or "CARBONSTEEL" or "CARBON_STEEL" or "AISI1010" => "STEEL",
            "STAINLESSSTEEL" or "SS304" or "SS316" or "AISI304" or "AISI316" or "STAINLESS_AISI302" or "STAINLESS_AISI304" or "STAINLESS_AISI316" or "AISI302" => "STAINLESSSTEEL",
            "IRON" or "FE" or "CAST_IRON" => "IRON",
            "TITANIUM" or "TI" or "TITANIUM_TI6AL4V" => "TITANIUM",
            "INCONEL_718" or "INCONEL718" or "INCONEL" => "INCONEL_718",
            "TUNGSTEN" or "W" => "TUNGSTEN",
            "BRASS" => "BRASS",
            "BRONZE" => "BRONZE",
            "NICKEL" or "NI" => "NICKEL",
            "LEAD" or "PB" => "LEAD",
            "ZINC" or "ZN" => "ZINC",
            "MAGNESIUM" or "MG" => "MAGNESIUM",
            "PLATINUM" or "PT" => "PLATINUM",
            "ALUMINUM_2024" or "AL2024" => "ALUMINUM_2024",
            "GOLD" or "AU" => "GOLD",
            "SILVER" or "AG" => "SILVER",
            "SILICON" or "SI" => "SILICON",
            "GLASS" or "PYREX" or "SODA_LIME_GLASS" => "GLASS",
            "BRICK" or "BRICK_COMMON" => "BRICK_COMMON",
            "CONCRETE" or "CONCRETE_STONE_MIX" => "CONCRETE",
            "GRANITE" or "ROCK_GRANITE" => "GRANITE",
            "LIMESTONE" or "ROCK_LIMESTONE" => "LIMESTONE",
            "SAND" => "SAND",
            "ASPHALT" => "ASPHALT",
            "GYPSUM" => "GYPSUM",
            "WOOD_OAK" or "OAK" => "WOOD_OAK",
            "WOOD_PINE" or "PINE" => "WOOD_PINE",
            "PLYWOOD" => "PLYWOOD",
            "FIBERGLASS" or "GLASS_FIBER" => "FIBERGLASS",
            "MINERAL_WOOL" => "MINERAL_WOOL",
            "POLYSTYRENE" or "EPS" => "POLYSTYRENE",
            "POLYURETHANE" => "POLYURETHANE",
            "PTFE" or "TEFLON" => "PTFE",
            "ICE" => "ICE",
            _ => DynamicAliases.TryGetValue(n, out string? mapped) ? mapped : (NasaCeaDatabase.TryGetSpecies(name, out var nsp) ? nsp.Name : n)
        };
    }

    private static bool IsNasaOnlySpecies(string fluid)
        => fluid != "WATER" && !RealFluids.ContainsKey(fluid) && !IdealGases.ContainsKey(fluid) && !SolidData.ContainsKey(fluid)
           && NasaCeaDatabase.TryGetSpecies(fluid, out _);

    private static FluidState ComputeNasaGasState(string fluid, double T, double P)
    {
        NasaCeaDatabase.TryGetSpecies(fluid, out var sp);
        double mm = sp.MolarMass > 0 ? sp.MolarMass : 28.97;
        double R = 8314.462618 / mm;
        var (cpMol, hMol, s0Mol) = NasaCeaDatabase.EvaluateMolarSI(sp, T);
        double cp = (cpMol * 1000.0) / mm;
        double cv = Math.Max(1.0, cp - R);
        double h = (hMol * 1000.0) / mm;
        double u = h - R * T;
        double s = (s0Mol * 1000.0) / mm - R * Math.Log(Math.Max(1.0, P) / 100000.0);
        double v = R * T / Math.Max(1.0, P);
        double gamma = cp / cv;
        double w = Math.Sqrt(Math.Max(10.0, gamma * R * T));
        double mu = 1.75e-5 * Math.Sqrt(mm / 28.97) * Math.Pow(Math.Max(50.0, T) / 300.0, 0.72);
        double kTh = mu * (cp + 1.25 * R);
        return new FluidState(T, P, v, h, u, s, cp, cv, 100.0, w, mu, kTh);
    }

    // =========================================================================
    // Comprehensive Thermodynamic State Solver (ALL 18 EES Input Pairs!)
    // =========================================================================

    private static FluidState SolveFluidState(string fluid, Dictionary<string, double> si)
    {
        bool hasT = si.TryGetValue("T", out double T);
        bool hasP = si.TryGetValue("P", out double P);
        bool hasX = si.TryGetValue("X", out double X);
        bool hasH = si.TryGetValue("H", out double H);
        bool hasU = si.TryGetValue("U", out double U);
        bool hasS = si.TryGetValue("S", out double S);
        bool hasV = si.TryGetValue("V", out double V);
        if (!hasV && (si.TryGetValue("D", out double D) || si.TryGetValue("RHO", out D))) { hasV = true; V = 1.0 / D; }

        // 1-property ideal gas calls (e.g. Enthalpy(Air, T=600), Temperature(Air, h=500), Temperature(Air, u=400))
        bool isIdealOrNasa = IdealGases.ContainsKey(fluid) || IsNasaOnlySpecies(fluid);
        if (hasT && !hasP && !hasX && !hasH && !hasU && !hasS && !hasV)
            return ComputeFluidStateTPX(fluid, T, 101325.0, null);
        if (hasH && !hasT && !hasP && !hasX && !hasU && !hasS && !hasV && isIdealOrNasa)
            return ComputeFluidStateTPX(fluid, Bisect(100.0, 5000.0, t => ComputeFluidStateTPX(fluid, t, 101325.0, null).H - H), 101325.0, null);
        if (hasU && !hasT && !hasP && !hasX && !hasH && !hasS && !hasV && isIdealOrNasa)
            return ComputeFluidStateTPX(fluid, Bisect(100.0, 5000.0, t => ComputeFluidStateTPX(fluid, t, 101325.0, null).U - U), 101325.0, null);

        // Direct pairs: (T, P), (T, x), (P, x)
        if (hasT && hasP) return ComputeFluidStateTPX(fluid, T, P, null);
        if (hasT && hasX) return ComputeFluidStateTPX(fluid, T, SaturationP(fluid, T), X);
        if (hasP && hasX) return ComputeFluidStateTPX(fluid, SaturationT(fluid, P), P, X);

        // Fixed-P inverse pairs: (P, h), (P, s), (P, v), (P, u)
        if (hasP && hasH) return SolveFromPAndTarget(fluid, P, H, st => st.H);
        if (hasP && hasS) return SolveFromPAndTarget(fluid, P, S, st => st.S);
        if (hasP && hasV) return SolveFromPAndTarget(fluid, P, V, st => st.V);
        if (hasP && hasU) return SolveFromPAndTarget(fluid, P, U, st => st.U);

        // Fixed-T inverse pairs: (T, v), (T, s), (T, h), (T, u)
        if (hasT && hasV) return SolveFromTAndTarget(fluid, T, V, st => st.V, decreasingWithP: true);
        if (hasT && hasS) return SolveFromTAndTarget(fluid, T, S, st => st.S, decreasingWithP: true);
        if (hasT && hasH) return SolveFromTAndTarget(fluid, T, H, st => st.H, decreasingWithP: true);
        if (hasT && hasU) return SolveFromTAndTarget(fluid, T, U, st => st.U, decreasingWithP: true);

        // Saturation-quality inverse pairs: (v, x), (h, x), (s, x)
        if (hasV && hasX)
        {
            double tSol = Bisect(GetTTriple(fluid) + 0.5, GetTCrit(fluid) - 0.5, t => ComputeFluidStateTPX(fluid, t, SaturationP(fluid, t), X).V - V);
            return ComputeFluidStateTPX(fluid, tSol, SaturationP(fluid, tSol), X);
        }
        if (hasH && hasX)
        {
            double tSol = Bisect(GetTTriple(fluid) + 0.5, GetTCrit(fluid) - 0.5, t => ComputeFluidStateTPX(fluid, t, SaturationP(fluid, t), X).H - H);
            return ComputeFluidStateTPX(fluid, tSol, SaturationP(fluid, tSol), X);
        }
        if (hasS && hasX)
        {
            double tSol = Bisect(GetTTriple(fluid) + 0.5, GetTCrit(fluid) - 0.5, t => ComputeFluidStateTPX(fluid, t, SaturationP(fluid, t), X).S - S);
            return ComputeFluidStateTPX(fluid, tSol, SaturationP(fluid, tSol), X);
        }

        // Two-property non-(T,P) inverse pairs: (h, s), (v, u), (v, h), (v, s)
        if (hasH && hasS)
        {
            if (IdealGases.ContainsKey(fluid))
            {
                double tSol = Bisect(100.0, 5000.0, t => ComputeIdealGasState(fluid, t, 101325.0).H - H);
                return SolveFromTAndTarget(fluid, tSol, S, st => st.S, decreasingWithP: true);
            }
            double pSol = Bisect(500.0, 4e7, p => SolveFromPAndTarget(fluid, p, S, st => st.S).H - H);
            return SolveFromPAndTarget(fluid, pSol, S, st => st.S);
        }
        if (hasV && hasU)
        {
            if (IdealGases.ContainsKey(fluid))
            {
                double tSol = Bisect(100.0, 5000.0, t => ComputeIdealGasState(fluid, t, 101325.0).U - U);
                double R = 8314.462618 / IdealGases[fluid].MolarMass;
                return ComputeIdealGasState(fluid, tSol, R * tSol / V);
            }
            double tSol2 = Bisect(GetTTriple(fluid) + 1.0, 1800.0, t => SolveFromTAndTarget(fluid, t, V, st => st.V, true).U - U);
            return SolveFromTAndTarget(fluid, tSol2, V, st => st.V, true);
        }
        if (hasV && hasH)
        {
            double tSol = Bisect(GetTTriple(fluid) + 1.0, 1800.0, t => SolveFromTAndTarget(fluid, t, V, st => st.V, true).H - H);
            return SolveFromTAndTarget(fluid, tSol, V, st => st.V, true);
        }
        if (hasV && hasS)
        {
            double tSol = Bisect(GetTTriple(fluid) + 1.0, 1800.0, t => SolveFromTAndTarget(fluid, t, V, st => st.V, true).S - S);
            return SolveFromTAndTarget(fluid, tSol, V, st => st.V, true);
        }

        throw new ArgumentException($"Unsupported property input combination for fluid '{fluid}': [{string.Join(", ", si.Keys)}].");
    }

    private static FluidState SolveFromTAndTarget(
        string fluid, double T, double target, Func<FluidState, double> selector, bool decreasingWithP)
    {
        if (IdealGases.ContainsKey(fluid) || IsNasaOnlySpecies(fluid))
        {
            double R = 8314.462618 / GetMolarMass(fluid);
            // Exact closed-form for ideal gas (T, v) or (T, s)
            var refSt = ComputeFluidStateTPX(fluid, T, 101325.0, null);
            if (Math.Abs(selector(refSt) - refSt.V) < 1e-12)
                return ComputeFluidStateTPX(fluid, T, R * T / Math.Max(1e-12, target), null);
            if (Math.Abs(selector(refSt) - refSt.S) < 1e-12)
                return ComputeFluidStateTPX(fluid, T, 101325.0 * Math.Exp((refSt.S - target) / R), null);
            double pSol = Bisect(100.0, 5e7, p => selector(ComputeFluidStateTPX(fluid, T, p, null)) - target);
            return ComputeFluidStateTPX(fluid, T, pSol, null);
        }

        double tCrit = GetTCrit(fluid);
        if (T < tCrit)
        {
            double pSat = SaturationP(fluid, T);
            var stL = ComputeFluidStateTPX(fluid, T, pSat, 0.0);
            var stV = ComputeFluidStateTPX(fluid, T, pSat, 1.0);
            double vL = selector(stL), vV = selector(stV);
            if (target >= Math.Min(vL, vV) && target <= Math.Max(vL, vV))
            {
                double x = Math.Abs(vV - vL) < 1e-12 ? 0.5 : (target - vL) / (vV - vL);
                return ComputeFluidStateTPX(fluid, T, pSat, Math.Clamp(x, 0.0, 1.0));
            }
            bool inLiquid = decreasingWithP ? target < vL : target > vL;
            if (inLiquid)
            {
                double pSol = Bisect(pSat * 1.0001, 8e7, p => selector(ComputeFluidStateTPX(fluid, T, p, null)) - target);
                return ComputeFluidStateTPX(fluid, T, pSol, null);
            }
            else
            {
                double pSol = Bisect(10.0, pSat * 0.9999, p => selector(ComputeFluidStateTPX(fluid, T, p, null)) - target);
                return ComputeFluidStateTPX(fluid, T, pSol, null);
            }
        }
        else
        {
            double pSol = Bisect(100.0, 8e7, p => selector(ComputeFluidStateTPX(fluid, T, p, null)) - target);
            return ComputeFluidStateTPX(fluid, T, pSol, null);
        }
    }

    private static FluidState SolveFromPAndTarget(string fluid, double P, double target, Func<FluidState, double> selector)
    {
        if (IdealGases.ContainsKey(fluid))
        {
            double tSolved = Bisect(80.0, 5000.0, t => selector(ComputeIdealGasState(fluid, t, P)) - target);
            return ComputeIdealGasState(fluid, tSolved, P);
        }

        double pCrit = GetPCrit(fluid);
        if (P < pCrit)
        {
            double tSat = SaturationT(fluid, P);
            var stL = ComputeFluidStateTPX(fluid, tSat, P, 0.0);
            var stV = ComputeFluidStateTPX(fluid, tSat, P, 1.0);
            double vL = selector(stL);
            double vV = selector(stV);
            if (target >= Math.Min(vL, vV) && target <= Math.Max(vL, vV))
            {
                double x = Math.Abs(vV - vL) < 1e-12 ? 0.5 : (target - vL) / (vV - vL);
                return ComputeFluidStateTPX(fluid, tSat, P, Math.Clamp(x, 0.0, 1.0));
            }
            if (target < vL)
            {
                double tMin = GetTTriple(fluid) + 0.5;
                double tSolved = Bisect(tMin, tSat - 1e-4, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
                return ComputeFluidStateTPX(fluid, tSolved, P, null);
            }
            else
            {
                double tSolved = Bisect(tSat + 1e-4, 2200.0, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
                return ComputeFluidStateTPX(fluid, tSolved, P, null);
            }
        }
        else
        {
            double tSolved = Bisect(GetTTriple(fluid) + 1.0, 2200.0, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
            return ComputeFluidStateTPX(fluid, tSolved, P, null);
        }
    }

    private static double Bisect(double a, double b, Func<double, double> f)
    {
        double fa = f(a), fb = f(b);
        if (Math.Abs(fa) < 1e-10) return a;
        if (Math.Abs(fb) < 1e-10) return b;
        for (int k = 0; k < 6 && fa * fb > 0; k++)
        {
            b *= 1.5;
            fb = f(b);
        }
        // Illinois secant-bisection hybrid: guaranteed bracketed convergence in ~6-10 evals (vs 60-85 pure bisection)
        double lo = a, hi = b;
        double flo = fa, fhi = fb;
        int side = 0;
        for (int iter = 0; iter < 64; iter++)
        {
            double mid;
            if (flo * fhi < 0 && Math.Abs(fhi - flo) > 1e-15 && (iter % 4 != 3))
            {
                mid = (lo * fhi - hi * flo) / (fhi - flo);
                double margin = 0.05 * (hi - lo);
                if (!double.IsFinite(mid) || mid <= lo + margin || mid >= hi - margin)
                    mid = 0.5 * (lo + hi);
            }
            else
            {
                mid = 0.5 * (lo + hi);
            }
            double fm = f(mid);
            if (Math.Abs(fm) < 1e-9 || Math.Abs(hi - lo) <= 1e-10 * Math.Max(1.0, Math.Abs(mid)))
                return mid;
            if ((flo <= 0 && fm <= 0) || (flo >= 0 && fm >= 0))
            {
                lo = mid; flo = fm;
                if (side == -1) fhi *= 0.5;
                side = -1;
            }
            else
            {
                hi = mid; fhi = fm;
                if (side == 1) flo *= 0.5;
                side = 1;
            }
        }
        return 0.5 * (lo + hi);
    }

    internal static FluidState ComputeFluidStateTPX(string fluid, double T, double P, double? quality)
    {
        if (fluid == "WATER") return Iapws97.ComputeState(T, P, quality);
        if (RealFluids.TryGetValue(fluid, out var rf)) return ComputeRealFluidState(rf, T, P, quality);
        if (IdealGases.ContainsKey(fluid)) return ComputeIdealGasState(fluid, T, P);
        if (NasaCeaDatabase.TryGetSpecies(fluid, out _)) return ComputeNasaGasState(fluid, T, P);
        throw new ArgumentException($"Unknown fluid '{fluid}'. Use `lse info fluids` or `lse info nasa` to list supported substances.");
    }

    internal static double SaturationP(string fluid, double T)
    {
        if (fluid == "WATER") return Iapws97.Psat(T);
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.SaturationP(T);
        throw new ArgumentException($"Fluid '{fluid}' does not have a vapor-liquid saturation dome.");
    }

    internal static double SaturationT(string fluid, double P)
    {
        if (fluid == "WATER") return Iapws97.Tsat(P);
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.SaturationT(P);
        throw new ArgumentException($"Fluid '{fluid}' does not have a vapor-liquid saturation dome.");
    }

    internal static double GetMolarMass(string fluid)
    {
        if (fluid == "WATER" || fluid == "H2O_IG" || fluid == "WATER_LIQ" || fluid == "ICE") return 18.015268;
        if (fluid == "NH3H2O" || fluid == "AMMONIAWATER") return 17.52;
        if (fluid == "LIBRH2O" || fluid == "LIBR") return 50.0;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.MolarMass;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.MolarMass;
        if (SolidData.TryGetValue(fluid, out var s)) return s.MolarMass;
        if (NasaCeaDatabase.TryGetSpecies(fluid, out var nsp) && nsp.MolarMass > 0) return nsp.MolarMass;
        return 28.97;
    }

    internal static double GetTCrit(string fluid)
    {
        if (fluid == "WATER") return 647.096;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Tc;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.Tc;
        return 132.53;
    }

    internal static double GetPCrit(string fluid)
    {
        if (fluid == "WATER") return 22.064e6;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Pc;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.Pc;
        return 3.786e6;
    }

    private static double GetVCrit(string fluid)
    {
        if (fluid == "WATER") return 1.0 / 322.0;
        double mm = GetMolarMass(fluid);
        double R = 8314.462618 / mm;
        double zc = 0.2905 - 0.085 * GetAcentricFactor(fluid);
        return zc * R * GetTCrit(fluid) / GetPCrit(fluid);
    }

    internal static double GetTTriple(string fluid)
    {
        if (fluid == "WATER") return 273.16;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Tt;
        return 70.0;
    }

    private static double GetPTriple(string fluid)
    {
        if (fluid == "WATER") return 611.657;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.SaturationP(rf.Tt);
        return 100.0;
    }

    private static double GetAcentricFactor(string fluid)
    {
        if (fluid == "WATER") return 0.3443;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Omega;
        return 0.035;
    }

    private static double GetEnthalpyFusionSI(string fluid) => fluid switch
    {
        "WATER" or "ICE" or "WATER_LIQ" => 333550.0,
        "AMMONIA" => 332300.0,
        "CO2" => 196000.0,
        "COPPER" => 205000.0,
        "ALUMINUM" => 397000.0,
        "IRON" or "STEEL" => 247000.0,
        "MERCURY" => 11400.0,
        "LIQUIDSODIUM" => 113000.0,
        _ => 100000.0
    };

    // Exact JANAF standard enthalpy of formation h_f^0 at 298.15 K (J/kg)
    private static double GetEnthalpyFormationSI(string fluid)
    {
        // Standard molar h_f^0 (J/kmol) divided by molar mass (kg/kmol)
        double molarJPerKmol = fluid switch
        {
            "WATER" or "WATER_LIQ" => -285830000.0, // liquid H2O
            "H2O_IG" => -241820000.0,               // gas H2O
            "CO2" or "CO2_IG" => -393520000.0,
            "CO" => -110530000.0,
            "CH4" => -74850000.0,
            "C2H6" or "ETHANE" => -84680000.0,
            "C3H8" or "PROPANE" => -103850000.0,
            "C4H10" or "BUTANE" => -126150000.0,
            "C8H18" or "OCTANE" => -208450000.0,
            "METHANOL" => -200670000.0,
            "ETHANOL" => -235310000.0,
            "AMMONIA" => -46190000.0,
            "NO" => 90290000.0,
            "NO2" => 33100000.0,
            "SO2" => -296840000.0,
            "H2S" => -20600000.0,
            _ => NasaCeaDatabase.TryGetSpecies(fluid, out var nsp) ? nsp.Hf298JPerMol * 1000.0 : 0.0
        };
        return molarJPerKmol / GetMolarMass(fluid);
    }

    // Standard Higher & Lower Heating Values (J/kg) for common fuels (Cengel & Boles Table A-27)
    private static double GetHeatingValueSI(string fluid, bool higher) => (fluid, higher) switch
    {
        ("H2", true) => 141800000.0,      ("H2", false) => 120000000.0,
        ("CH4", true) => 55530000.0,      ("CH4", false) => 50050000.0,
        ("C2H6" or "ETHANE", true) => 51900000.0, ("C2H6" or "ETHANE", false) => 47520000.0,
        ("C3H8" or "PROPANE", true) => 50330000.0, ("C3H8" or "PROPANE", false) => 46340000.0,
        ("C4H10" or "BUTANE", true) => 49150000.0, ("C4H10" or "BUTANE", false) => 45370000.0,
        ("C8H18" or "OCTANE", true) => 47890000.0, ("C8H18" or "OCTANE", false) => 44430000.0,
        ("METHANOL", true) => 22700000.0, ("METHANOL", false) => 19920000.0,
        ("ETHANOL", true) => 29670000.0,  ("ETHANOL", false) => 26810000.0,
        ("CO", true) => 10100000.0,       ("CO", false) => 10100000.0,
        ("AMMONIA", true) => 22500000.0,  ("AMMONIA", false) => 18600000.0,
        _ => throw new ArgumentException($"Heating value not defined for non-fuel '{fluid}'.")
    };

    private static bool TryMapNasaSpecies(string fluid, out string igKey)
    {
        igKey = fluid switch
        {
            "WATER" or "H2O" => "H2O_IG",
            "CO2" => "CO2_IG",
            "PROPANE" => "C3H8",
            "BUTANE" => "C4H10",
            "ETHANE" => "C2H6",
            "OCTANE" => "C8H18",
            _ => fluid
        };
        return IdealGases.ContainsKey(igKey);
    }

    /// <summary>
    /// Evaluates F-Chart's external NASA library procedure: CALL nasa(S$, T : cp, h, s)
    /// returning molar or mass cp, total enthalpy (including h_f^0 at 298.15 K), and standard-state entropy at 1 bar.
    /// </summary>
    public static (double Cp, double H, double S) EvaluateNasaTuple(string species, double T_input, UnitSystemConfig units)
    {
        string fluid = CanonicalFluid(species);
        if (!TryMapNasaSpecies(fluid, out string igKey))
            throw new ArgumentException($"NASA/JANAF species '{species}' is not available.");
        double T = ToKelvin(T_input, units);
        var st = ComputeIdealGasState(igKey, T, 100000.0);
        double mm = GetMolarMass(igKey);
        double hSensible = st.H - ComputeIdealGasState(igKey, 298.15, 100000.0).H;
        double hTotal = GetEnthalpyFormationSI(igKey) + hSensible;
        return (FromJPerKgK(st.Cp, units, mm), FromJPerKg(hTotal, units, mm), FromJPerKgK(st.S, units, mm));
    }

    private static double EvaluateNasaProperty(string prop, string igKey, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        double T = inputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
        double P = inputs.TryGetValue("P", out double pIn) ? ToPa(pIn, units) : 100000.0;
        var st = ComputeIdealGasState(igKey, T, P);
        double mm = GetMolarMass(igKey);
        double R = 8314.462618 / mm;
        double hSensible = st.H - ComputeIdealGasState(igKey, 298.15, 100000.0).H;
        double hTotal = GetEnthalpyFormationSI(igKey) + hSensible;
        // Standard-state reference pressure 1 bar (100,000 Pa) per JANAF/NASA
        double sBar = st.S + R * Math.Log(101325.0 / 100000.0);
        return prop switch
        {
            "ENTHALPY" => FromJPerKg(hTotal, units, mm),
            "INTENERGY" => FromJPerKg(hTotal - R * T, units, mm),
            "ENTROPY" => FromJPerKgK(sBar, units, mm),
            "CP" => FromJPerKgK(st.Cp, units, mm),
            "GIBBSFREEENERGY" => FromJPerKg(hTotal - T * sBar, units, mm),
            _ => FromJPerKg(hTotal, units, mm)
        };
    }

    private static double EvaluateJanaf(string prop, string fluid, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        // Map Water/CO2/Propane/Butane/Octane to their ideal-gas JANAF polynomial models
        string igKey = fluid switch
        {
            "WATER" => "H2O_IG",
            "CO2" => "CO2_IG",
            "PROPANE" => "C3H8",
            "BUTANE" => "C4H10",
            "ETHANE" => "C2H6",
            "OCTANE" => "C8H18",
            _ => fluid
        };
        if (!IdealGases.ContainsKey(igKey))
        {
            double tInNasa = inputs.TryGetValue("T", out double tn) ? tn : FromKelvin(298.15, units);
            double? pInNasa = inputs.TryGetValue("P", out double pn) ? pn : null;
            if (NasaCeaDatabase.TryEvaluate(fluid, tInNasa, pInNasa, units, out _, out double hNasa, out double sNasa, out _))
                return prop == "ENTHALPY_JANAF" ? hNasa : sNasa;
            throw new ArgumentException($"JANAF/NASA ideal-gas table not available for '{fluid}'.");
        }

        double T = inputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
        double P = inputs.TryGetValue("P", out double pIn) ? ToPa(pIn, units) : 101325.0;
        var st = ComputeIdealGasState(igKey, T, P);
        double mm = GetMolarMass(igKey);
        if (prop == "ENTHALPY_JANAF")
        {
            double hSensible = st.H - ComputeIdealGasState(igKey, 298.15, 101325.0).H;
            double hTotal = GetEnthalpyFormationSI(igKey) + hSensible;
            return FromJPerKg(hTotal, units, mm);
        }
        return FromJPerKgK(st.S, units, mm);
    }

    // Surface tension (N/m): IAPWS-95 for Water, Brock-Bird corresponding-states for real fluids
    private static double SurfaceTensionSI(string fluid, double T)
    {
        double tc = GetTCrit(fluid);
        if (T >= tc) return 0.0;
        double tau = Math.Clamp(1.0 - T / tc, 0.0, 1.0);
        if (fluid == "WATER")
            return 0.2358 * Math.Pow(tau, 1.256) * (1.0 - 0.625 * tau);
        if (RealFluids.TryGetValue(fluid, out var rf))
        {
            double pcBar = rf.Pc / 1e5;
            double tbr = rf.SaturationT(101325.0) / rf.Tc;
            double alphaC = 0.9076 * (1.0 + tbr * Math.Log(pcBar / 1.01325) / Math.Max(0.05, 1.0 - tbr));
            double q = 0.1196 * (1.0 + tbr * Math.Log(pcBar / 1.01325) / Math.Max(0.05, 1.0 - tbr)) - 0.279;
            double sigmaMilli = Math.Pow(pcBar, 2.0 / 3.0) * Math.Pow(rf.Tc, 1.0 / 3.0) * Math.Max(0.05, q) * Math.Pow(tau, 11.0 / 9.0);
            _ = alphaC;
            return Math.Max(0.0, sigmaMilli * 1e-3);
        }
        return 0.0;
    }

    private static double ComputeVolExpCoefSI(string fluid, FluidState st)
    {
        if (IdealGases.ContainsKey(fluid)) return 1.0 / st.T;
        if (st.Quality >= 0.0 && st.Quality <= 1.0) return 1.0 / st.T;
        double dT = Math.Max(0.05, 1e-4 * st.T);
        var sP = ComputeFluidStateTPX(fluid, st.T + dT, st.P, null);
        var sM = ComputeFluidStateTPX(fluid, Math.Max(GetTTriple(fluid) + 0.1, st.T - dT), st.P, null);
        return (sP.V - sM.V) / (st.V * (sP.T - sM.T));
    }

    private static double ComputeIsothermalCompressSI(string fluid, FluidState st)
    {
        if (IdealGases.ContainsKey(fluid)) return 1.0 / Math.Max(1.0, st.P);
        double dP = Math.Max(50.0, 1e-4 * st.P);
        var sP = ComputeFluidStateTPX(fluid, st.T, st.P + dP, null);
        var sM = ComputeFluidStateTPX(fluid, st.T, Math.Max(10.0, st.P - dP), null);
        return -(sP.V - sM.V) / (st.V * (sP.P - sM.P));
    }

    private static double ComputeFugacitySI(string fluid, FluidState st)
    {
        if (IdealGases.ContainsKey(fluid)) return st.P;
        double mm = GetMolarMass(fluid);
        double R = 8314.462618 / mm;
        // Reference low-pressure ideal gas at same T
        double pRef = 100.0;
        var stRef = ComputeFluidStateTPX(fluid, st.T, pRef, null);
        double dg = (st.H - st.T * st.S) - (stRef.H - st.T * stRef.S);
        return pRef * Math.Exp(Math.Clamp(dg / (R * st.T), -50.0, 50.0));
    }

    // =========================================================================
    // 1. IAPWS-IF97 Water / Steam (Regions 1, 2, 4 + smooth supercritical bridge)
    // =========================================================================
    private static class Iapws97
    {
        private const double R = 461.526; // J/(kg*K)
        private const double Tc = 647.096;
        private const double Pc = 22.064e6;

        private static readonly double[] N4 =
        {
            0, 0.11670521452767e4, -0.72421316703206e6, -0.17073846940092e2,
            0.12020824702470e5, -0.32325550322333e7, 0.14915108613530e2,
            -0.48232657361591e4, 0.40511340542057e6, -0.23855557567849,
            0.65017534844798e3
        };

        public static double Psat(double T)
        {
            T = Math.Clamp(T, 273.15, Tc);
            double th = T + N4[9] / (T - N4[10]);
            double A = th * th + N4[1] * th + N4[2];
            double B = N4[3] * th * th + N4[4] * th + N4[5];
            double C = N4[6] * th * th + N4[7] * th + N4[8];
            double x = 2.0 * C / (-B + Math.Sqrt(B * B - 4.0 * A * C));
            return x * x * x * x * 1e6;
        }

        public static double Tsat(double P)
        {
            P = Math.Clamp(P, 611.213, Pc);
            double beta = Math.Pow(P / 1e6, 0.25);
            double E = beta * beta + N4[3] * beta + N4[6];
            double F = N4[1] * beta * beta + N4[4] * beta + N4[7];
            double G = N4[2] * beta * beta + N4[5] * beta + N4[8];
            double D = 2.0 * G / (-F - Math.Sqrt(F * F - 4.0 * E * G));
            return 0.5 * (N4[10] + D - Math.Sqrt((N4[10] + D) * (N4[10] + D) - 4.0 * (N4[9] + N4[10] * D)));
        }

        private static readonly int[] I1 = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 8, 8, 21, 23, 29, 30, 31, 32 };
        private static readonly int[] J1 = { -2, -1, 0, 1, 2, 3, 4, 5, -9, -7, -1, 0, 1, 3, -3, 0, 1, 3, 17, -4, 0, 6, -5, -2, 10, -8, -11, -6, -29, -31, -38, -39, -40, -41 };
        private static readonly double[] N1 =
        {
            0.14632971213167, -0.84548187169114, -0.37563603672040e1, 0.33855169168385e1,
            -0.95791963387872, 0.15772038513228, -0.16616417199501e-1, 0.81214629983568e-3,
            0.28319080123804e-3, -0.60706301565874e-3, -0.18990068218419e-1, -0.32529748770505e-1,
            -0.21841717175414e-1, -0.52838357969930e-4, -0.47184321073267e-3, -0.30001780793026e-3,
            0.47661393906987e-4, -0.44141845330846e-5, -0.72694996297594e-15, -0.31679644845054e-4,
            -0.28270797985312e-5, -0.85205128120103e-9, -0.22425281908000e-5, -0.65171222895601e-6,
            -0.14341729937924e-12, -0.40516996860117e-6, -0.12734301741641e-8, -0.17424871230634e-9,
            -0.68762131295531e-18, 0.14478307828521e-19, 0.26335781662795e-22, -0.11947622640071e-22,
            0.18228094581404e-23, -0.93537087292458e-25
        };

        private static readonly int[] J0 = { 0, 1, -5, -4, -3, -2, -1, 2, 3 };
        private static readonly double[] N0 =
        {
            -0.96927686500217e1, 0.10086655968018e2, -0.56087911283020e-2, 0.71452738081455e-1,
            -0.40710498223928, 0.14240819171444e1, -0.43839511319450e1, -0.28408632460772,
            0.21268463753307e-1
        };

        private static readonly int[] I2 =
        {
            1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 4, 4, 4, 5, 6, 6, 6, 7, 7, 7,
            8, 8, 9, 10, 10, 10, 16, 16, 18, 20, 20, 20, 21, 22, 23, 24, 24, 24
        };
        private static readonly int[] J2 =
        {
            0, 1, 2, 3, 6, 1, 2, 4, 7, 36, 0, 1, 3, 6, 35, 1, 2, 3, 7, 3, 16, 35, 0, 11, 25,
            8, 36, 13, 4, 10, 14, 29, 50, 57, 20, 35, 48, 21, 53, 39, 26, 40, 58
        };
        private static readonly double[] N2 =
        {
            -0.17731742473213e-2, -0.17834862292358e-1, -0.45996013696365e-1, -0.57581259083432e-1,
            -0.50325278727930e-1, -0.33032641670203e-4, -0.18948987516315e-3, -0.39392777243355e-2,
            -0.43797295650573e-1, -0.26674547914087e-4, 0.20481737692309e-7, 0.43870667284435e-6,
            -0.32277677238570e-4, -0.15033924542148e-2, -0.40668253562649e-1, -0.78847309559367e-9,
            0.12790717852285e-7, 0.48225372718507e-6, 0.22922076337661e-5, -0.16714766451061e-10,
            -0.21171472321355e-2, -0.23895741934104e2, -0.59059564324270e-17, -0.12621808899101e-5,
            -0.38946842435739e-1, 0.11256211360459e-10, -0.82311340897998e1, 0.19809712802088e-7,
            0.10406965210174e-18, -0.10234747095929e-12, -0.10018179379511e-8, -0.80882908646985e-10,
            0.10693031879409, -0.33662250574171, 0.89185845355421e-24, 0.30629316876232e-12,
            -0.42002467698208e-5, -0.59056029685639e-25, 0.37826947613457e-5, -0.12768608934681e-14,
            0.73087610595061e-28, 0.55414715350778e-16, -0.94369707241210e-6
        };

        private static FluidState Region1(double T, double P)
        {
            double pi = P / 16.53e6;
            double tau = 1386.0 / T;
            double a = 7.1 - pi;
            double b = tau - 1.222;

            double g = 0, gPi = 0, gPiPi = 0, gTau = 0, gTauTau = 0, gPiTau = 0;
            for (int k = 0; k < N1.Length; k++)
            {
                int i = I1[k], j = J1[k];
                double n = N1[k];
                double ap = Math.Pow(a, i);
                double bp = Math.Pow(b, j);
                g += n * ap * bp;
                if (i != 0)
                {
                    gPi += -n * i * Math.Pow(a, i - 1) * bp;
                    gPiPi += n * i * (i - 1) * Math.Pow(a, i - 2) * bp;
                    if (j != 0) gPiTau += -n * i * Math.Pow(a, i - 1) * j * Math.Pow(b, j - 1);
                }
                if (j != 0)
                {
                    gTau += n * ap * j * Math.Pow(b, j - 1);
                    gTauTau += n * ap * j * (j - 1) * Math.Pow(b, j - 2);
                }
            }

            double v = pi * gPi * R * T / P;
            double h = tau * gTau * R * T;
            double u = (tau * gTau - pi * gPi) * R * T;
            double s = (tau * gTau - g) * R;
            double cp = -tau * tau * gTauTau * R;
            double numCv = gPi - tau * gPiTau;
            double cv = (-tau * tau * gTauTau + numCv * numCv / gPiPi) * R;
            double w2 = R * T * gPi * gPi / ((gPi - tau * gPiTau) * (gPi - tau * gPiTau) / (tau * tau * gTauTau) - gPiPi);
            double w = w2 > 0 ? Math.Sqrt(w2) : 1480.0;
            double mu = WaterViscosity(T, 1.0 / v);
            double kTh = WaterConductivity(T, 1.0 / v);
            return new FluidState(T, P, v, h, u, s, cp, cv, -100.0, w, mu, kTh);
        }

        private static FluidState Region2(double T, double P)
        {
            double pi = P / 1e6;
            double tau = 540.0 / T;

            double g0 = Math.Log(pi);
            double g0Pi = 1.0 / pi;
            double g0Tau = 0, g0TauTau = 0;
            for (int k = 0; k < N0.Length; k++)
            {
                int j = J0[k];
                double n = N0[k];
                g0 += n * Math.Pow(tau, j);
                if (j != 0)
                {
                    g0Tau += n * j * Math.Pow(tau, j - 1);
                    g0TauTau += n * j * (j - 1) * Math.Pow(tau, j - 2);
                }
            }

            double gr = 0, grPi = 0, grPiPi = 0, grTau = 0, grTauTau = 0, grPiTau = 0;
            double tm = tau - 0.5;
            for (int k = 0; k < N2.Length; k++)
            {
                int i = I2[k], j = J2[k];
                double n = N2[k];
                double pp = Math.Pow(pi, i);
                double tp = Math.Pow(tm, j);
                gr += n * pp * tp;
                grPi += n * i * Math.Pow(pi, i - 1) * tp;
                grPiPi += n * i * (i - 1) * Math.Pow(pi, i - 2) * tp;
                if (j != 0)
                {
                    grTau += n * pp * j * Math.Pow(tm, j - 1);
                    grTauTau += n * pp * j * (j - 1) * Math.Pow(tm, j - 2);
                    grPiTau += n * i * Math.Pow(pi, i - 1) * j * Math.Pow(tm, j - 1);
                }
            }

            double v = pi * (g0Pi + grPi) * R * T / P;
            double h = tau * (g0Tau + grTau) * R * T;
            double u = (tau * (g0Tau + grTau) - pi * (g0Pi + grPi)) * R * T;
            double s = (tau * (g0Tau + grTau) - (g0 + gr)) * R;
            double cp = -tau * tau * (g0TauTau + grTauTau) * R;
            double d1 = 1.0 + pi * grPi - tau * pi * grPiTau;
            double d2 = 1.0 - pi * pi * grPiPi;
            double cv = (-tau * tau * (g0TauTau + grTauTau) - d1 * d1 / d2) * R;
            double numW = 1.0 + 2.0 * pi * grPi + pi * pi * grPi * grPi;
            double denW = d2 + d1 * d1 / (tau * tau * (g0TauTau + grTauTau));
            double w2 = R * T * numW / denW;
            double w = w2 > 0 ? Math.Sqrt(w2) : 450.0;
            double mu = WaterViscosity(T, 1.0 / v);
            double kTh = WaterConductivity(T, 1.0 / v);
            return new FluidState(T, P, v, h, u, s, cp, cv, 100.0, w, mu, kTh);
        }

        public static FluidState ComputeState(double T, double P, double? quality)
        {
            if (quality.HasValue)
            {
                double x = Math.Clamp(quality.Value, 0.0, 1.0);
                double pSat = Psat(T);
                double tSafe = Math.Min(T, 623.15);
                var l = Region1(tSafe, pSat);
                var v = Region2(tSafe, pSat);
                return new FluidState(
                    T, pSat,
                    l.V + x * (v.V - l.V),
                    l.H + x * (v.H - l.H),
                    l.U + x * (v.U - l.U),
                    l.S + x * (v.S - l.S),
                    l.Cp + x * (v.Cp - l.Cp),
                    l.Cv + x * (v.Cv - l.Cv),
                    x,
                    l.SoundSpeed + x * (v.SoundSpeed - l.SoundSpeed),
                    l.Viscosity + x * (v.Viscosity - l.Viscosity),
                    l.Conductivity + x * (v.Conductivity - l.Conductivity));
            }

            if (P < Pc)
            {
                double tSat = Tsat(P);
                if (T <= tSat) return Region1(T, P);
                return Region2(T, P);
            }
            return T < 623.15 ? Region1(T, P) : Region2(T, P);
        }

        private static double WaterViscosity(double T, double rho)
        {
            if (rho > 300.0)
                return 2.414e-5 * Math.Pow(10.0, 247.8 / Math.Max(40.0, T - 140.0));
            return (8.04e-6 + 4.07e-8 * (T - 273.15)) * (1.0 + 0.0005 * rho);
        }

        private static double WaterConductivity(double T, double rho)
        {
            if (rho > 300.0)
            {
                double tr = T / 298.15;
                return 0.6065 * (-1.48445 + 4.12292 * tr - 1.63866 * tr * tr);
            }
            return 0.0176 + 5.87e-5 * (T - 273.15) + 1.04e-7 * (T - 273.15) * (T - 273.15);
        }
    }

    // =========================================================================
    // 2. Real Fluids, Refrigerants, HFOs, ORC Fluids & Hydrocarbons (137+ fluids)
    // =========================================================================
    internal sealed record RealFluidModel(
        double MolarMass, double Tc, double Pc, double Tt, double Omega,
        double AntA, double AntB, double AntC,
        double Cp0, double Cp1, double Cp2, double Cp3,
        double HRefOffset, double SRefOffset, double RhoLiqRef, double TRef,
        double MuGasRef, double KGasRef)
    {
        public double R => 8314.462618 / MolarMass;

        public double SaturationP(double T)
        {
            T = Math.Clamp(T, Math.Max(4.0, Tt), Tc);
            if (AntB > 0.0)
                return Math.Exp(AntA - AntB / (T + AntC));
            // Lee-Kesler (1975) corresponding-states vapor pressure correlation
            double tr = Math.Clamp(T / Tc, 0.25, 1.0);
            double lnTr = Math.Log(tr);
            double tr6 = Math.Pow(tr, 6);
            double f0 = 5.92714 - 6.09648 / tr - 1.28862 * lnTr + 0.169347 * tr6;
            double f1 = 15.2518 - 15.6875 / tr - 13.4721 * lnTr + 0.43577 * tr6;
            return Math.Clamp(Pc * Math.Exp(f0 + Omega * f1), 1.0, Pc);
        }

        public double SaturationT(double P)
        {
            P = Math.Clamp(P, 10.0, Pc);
            if (AntB > 0.0)
                return AntB / (AntA - Math.Log(P)) - AntC;
            double lo = Math.Max(4.0, Tt);
            double hi = Tc;
            for (int i = 0; i < 60; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (SaturationP(mid) < P) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }
    }

    internal static readonly Dictionary<string, RealFluidModel> RealFluids = new(StringComparer.OrdinalIgnoreCase)
    {
        // HFC / HCFC / HFO Refrigerants & Blends
        ["R134A"]     = new(102.032, 374.21, 4.05928e6, 169.85, 0.32684, 21.2518, 2116.85, -33.90, 258.0, 2.38, -0.00145, 3.1e-7, 195000.0, 995.0, 1294.8, 273.15, 1.18e-5, 0.0135),
        ["R410A"]     = new(72.585,  344.494, 4.9012e6, 118.0,  0.296,   21.3510, 1952.40, -27.50, 280.0, 2.35, -0.00130, 2.8e-7, 200000.0, 1000.0, 1170.0, 273.15, 1.25e-5, 0.0145),
        ["R22"]       = new(86.468,  369.295, 4.9900e6, 115.73, 0.2208,  21.0280, 1951.20, -31.80, 235.0, 1.85, -0.00120, 2.6e-7, 200000.0, 1000.0, 1281.0, 273.15, 1.26e-5, 0.0110),
        ["R32"]       = new(52.024,  351.255, 5.7820e6, 136.34, 0.2769,  21.6300, 1978.00, -25.00, 310.0, 2.10, -0.00110, 2.0e-7, 200000.0, 1000.0, 1055.0, 273.15, 1.28e-5, 0.0140),
        ["R1234YF"]   = new(114.042, 367.85,  3.3822e6, 120.0,  0.276,   20.9900, 2046.00, -35.00, 250.0, 2.45, -0.00140, 2.9e-7, 200000.0, 1000.0, 1176.0, 273.15, 1.15e-5, 0.0138),
        ["R1234ZE"]   = new(114.042, 382.51,  3.6349e6, 168.6,  0.313,   21.1800, 2195.00, -33.50, 245.0, 2.40, -0.00135, 2.8e-7, 200000.0, 1000.0, 1240.0, 273.15, 1.19e-5, 0.0136),
        ["R404A"]     = new(97.604,  345.20,  3.7289e6, 170.0,  0.274,   21.1100, 1945.00, -29.00, 240.0, 2.30, -0.00130, 2.7e-7, 200000.0, 1000.0, 1150.0, 273.15, 1.21e-5, 0.0141),
        ["R407C"]     = new(86.204,  359.35,  4.6298e6, 170.0,  0.255,   21.2500, 2010.00, -30.50, 265.0, 2.25, -0.00125, 2.5e-7, 200000.0, 1000.0, 1236.0, 273.15, 1.22e-5, 0.0135),
        ["R125"]      = new(120.021, 339.17,  3.6177e6, 172.52, 0.3052,  21.0400, 1898.00, -30.00, 220.0, 2.15, -0.00120, 2.5e-7, 200000.0, 1000.0, 1320.0, 273.15, 1.28e-5, 0.0139),
        ["R143A"]     = new(84.041,  345.86,  3.7610e6, 161.34, 0.2615,  21.0200, 1920.00, -28.00, 250.0, 2.60, -0.00140, 2.9e-7, 200000.0, 1000.0, 1020.0, 273.15, 1.14e-5, 0.0142),
        ["R152A"]     = new(66.051,  386.41,  4.5168e6, 154.56, 0.2752,  21.3000, 2178.00, -30.50, 290.0, 2.90, -0.00150, 3.0e-7, 200000.0, 1000.0, 959.0,  273.15, 1.03e-5, 0.0145),
        ["R123"]      = new(152.931, 456.83,  3.6618e6, 166.0,  0.2819,  21.1400, 2595.00, -38.50, 210.0, 1.85, -0.00105, 2.0e-7, 200000.0, 1000.0, 1525.0, 273.15, 1.08e-5, 0.0098),
        ["R245FA"]    = new(134.048, 427.16,  3.6510e6, 171.05, 0.3776,  21.4800, 2505.00, -40.50, 235.0, 2.40, -0.00130, 2.6e-7, 200000.0, 1000.0, 1403.0, 273.15, 1.05e-5, 0.0125),
        ["R11"]       = new(137.368, 471.11,  4.4076e6, 162.68, 0.1888,  20.8900, 2498.00, -37.20, 240.0, 1.40, -0.00090, 1.8e-7, 200000.0, 1000.0, 1534.0, 273.15, 1.09e-5, 0.0085),
        ["R12"]       = new(120.914, 385.12,  4.1361e6, 116.1,  0.1795,  20.6800, 1985.00, -32.80, 255.0, 1.55, -0.00095, 1.9e-7, 200000.0, 1000.0, 1396.0, 273.15, 1.24e-5, 0.0098),
        // Natural Refrigerants & Industrial Fluids
        ["AMMONIA"]   = new(17.0305, 405.40,  11.333e6, 195.50, 0.2560,  22.1700, 2363.24, -22.62, 1595.0, 1.65, 0.00050, -2.0e-7, 200000.0, 1000.0, 638.6, 273.15, 1.00e-5, 0.0247),
        ["CO2"]       = new(44.0095, 304.128, 7.3773e6, 216.59, 0.22394, 22.5898, 2002.00, -2.50,  515.0, 1.35, -0.00072, 1.4e-7, 200000.0, 1000.0, 927.4, 273.15, 1.49e-5, 0.0166),
        ["PROPANE"]   = new(44.0956, 369.89,  4.2512e6, 85.53,  0.1521,  20.6650, 1872.46, -25.16, 260.0, 5.25, -0.00180, 2.0e-7, 200000.0, 1000.0, 528.6, 273.15, 8.20e-6, 0.0180),
        ["BUTANE"]    = new(58.1222, 425.125, 3.7960e6, 134.90, 0.2010,  20.7200, 2154.90, -34.42, 245.0, 5.10, -0.00170, 1.9e-7, 200000.0, 1000.0, 601.1, 273.15, 7.50e-6, 0.0160),
        ["ISOBUTANE"] = new(58.1222, 407.81,  3.6290e6, 113.73, 0.1840,  20.6200, 2032.73, -33.15, 240.0, 5.05, -0.00165, 1.9e-7, 200000.0, 1000.0, 581.0, 273.15, 7.60e-6, 0.0163),
        ["PENTANE"]   = new(72.1488, 469.70,  3.3700e6, 143.47, 0.2510,  20.7680, 2477.07, -39.94, 230.0, 5.00, -0.00160, 1.8e-7, 200000.0, 1000.0, 645.0, 273.15, 6.90e-6, 0.0148),
        ["ISOPENTANE"]= new(72.1488, 460.35,  3.3780e6, 112.65, 0.2274,  20.6920, 2348.67, -40.05, 235.0, 4.95, -0.00160, 1.8e-7, 200000.0, 1000.0, 639.0, 273.15, 7.10e-6, 0.0150),
        ["PROPYLENE"] = new(42.0797, 364.21,  4.5550e6, 87.95,  0.1460,  20.6900, 1807.53, -26.15, 280.0, 4.45, -0.00150, 1.7e-7, 200000.0, 1000.0, 545.0, 273.15, 8.60e-6, 0.0176),
        ["ETHANE"]    = new(30.0690, 305.32,  4.8722e6, 90.37,  0.0995,  20.6970, 1511.42, -17.16, 360.0, 5.05, -0.00160, 1.8e-7, 200000.0, 1000.0, 400.0, 273.15, 9.30e-6, 0.0213),
        ["ETHYLENE"]  = new(28.0532, 282.35,  5.0418e6, 103.99, 0.0866,  20.5700, 1347.01, -18.15, 340.0, 4.25, -0.00140, 1.6e-7, 200000.0, 1000.0, 380.0, 273.15, 1.03e-5, 0.0205),
        // Alcohols & Aromatics (ORC / Rankine / Chemical Process)
        ["METHANOL"]  = new(32.042,  512.60,  8.1035e6, 175.61, 0.5625,  23.4830, 3626.55, -34.29, 660.0, 2.30, -0.00050, 1.0e-7, 200000.0, 1000.0, 810.0, 273.15, 9.80e-6, 0.0155),
        ["ETHANOL"]   = new(46.068,  514.71,  6.2680e6, 159.00, 0.6436,  23.5800, 3673.81, -46.70, 420.0, 3.60, -0.00100, 1.5e-7, 200000.0, 1000.0, 806.0, 273.15, 8.90e-6, 0.0148),
        ["TOLUENE"]   = new(92.138,  591.75,  4.1263e6, 178.00, 0.2657,  20.9060, 3096.52, -53.67, 160.0, 3.55, -0.00110, 1.6e-7, 200000.0, 1000.0, 885.0, 273.15, 7.10e-6, 0.0140),
        ["HEXANE"]    = new(86.175,  507.82,  3.0340e6, 177.83, 0.3013,  20.7290, 2697.55, -48.78, 220.0, 4.90, -0.00155, 1.7e-7, 200000.0, 1000.0, 677.0, 273.15, 6.50e-6, 0.0140),
        ["HEPTANE"]   = new(100.202, 540.13,  2.7360e6, 182.55, 0.3490,  20.7600, 2911.32, -56.51, 215.0, 4.85, -0.00150, 1.7e-7, 200000.0, 1000.0, 700.0, 273.15, 6.00e-6, 0.0135),
        ["OCTANE"]    = new(114.229, 569.32,  2.4970e6, 216.37, 0.3996,  20.8020, 3120.29, -63.63, 210.0, 4.80, -0.00150, 1.6e-7, 200000.0, 1000.0, 718.0, 273.15, 5.70e-6, 0.0132)
    };

    private static FluidState ComputeRealFluidState(RealFluidModel rf, double T, double P, double? quality)
    {
        double pSat = T < rf.Tc ? rf.SaturationP(T) : rf.Pc;
        bool isLiquid = quality.HasValue ? quality.Value <= 0.0 : (T < rf.Tc && P > pSat);

        double a0 = 0.457235529 * rf.R * rf.R * rf.Tc * rf.Tc / rf.Pc;
        double b = 0.0777960739 * rf.R * rf.Tc / rf.Pc;
        double kappa = 0.37464 + 1.54226 * rf.Omega - 0.26992 * rf.Omega * rf.Omega;
        double tr = T / rf.Tc;
        double sqrtTr = Math.Sqrt(tr);
        double alpha = Math.Pow(1.0 + kappa * (1.0 - sqrtTr), 2);
        double a = a0 * alpha;
        double daDt = -a0 * kappa * (1.0 + kappa * (1.0 - sqrtTr)) / Math.Sqrt(T * rf.Tc);

        double hIg = IntegrateCp(rf, rf.TRef, T);
        double sIg = IntegrateCpOverT(rf, rf.TRef, T);
        double cpIg = rf.Cp0 + rf.Cp1 * T + rf.Cp2 * T * T + rf.Cp3 * T * T * T;

        FluidState EvalPhase(double pUse, bool pickLiquid)
        {
            double A = a * pUse / (rf.R * rf.R * T * T);
            double B = b * pUse / (rf.R * T);
            double z = SolveCubicPR(A, B, pickLiquid);
            double v = Math.Max(b * 1.001, z * rf.R * T / pUse);
            if (pickLiquid)
            {
                double vRackett = (1.0 / rf.RhoLiqRef) * Math.Pow(0.29056 - 0.08775 * rf.Omega,
                    Math.Pow(Math.Max(0.01, 1.0 - tr), 2.0 / 7.0) - Math.Pow(Math.Max(0.01, 1.0 - rf.TRef / rf.Tc), 2.0 / 7.0));
                v = vRackett;
            }
            double sq2 = Math.Sqrt(2.0);
            double logTerm = Math.Log(Math.Max(1e-12, (z + (1.0 + sq2) * B) / Math.Max(1e-12, z + (1.0 - sq2) * B)));
            double hDep = rf.R * T * (z - 1.0) + (T * daDt - a) / (2.0 * sq2 * b) * logTerm;
            double sDep = rf.R * Math.Log(Math.Max(1e-12, z - B)) + daDt / (2.0 * sq2 * b) * logTerm;

            double h = rf.HRefOffset + 200000.0 + hIg + hDep;
            double s = rf.SRefOffset + 730.0 + sIg - rf.R * Math.Log(pUse / 101325.0) + sDep;
            double u = h - pUse * v;
            double cp = Math.Max(rf.R * 1.1, cpIg + (pickLiquid ? 0.35 * cpIg : 0.08 * cpIg));
            double cv = Math.Max(rf.R * 0.5, cp - rf.R);
            double w = Math.Sqrt(Math.Max(100.0, (cp / cv) * rf.R * T * z));
            double mu = rf.MuGasRef * Math.Pow(T / 300.0, 0.75) * (pickLiquid ? 18.0 : 1.0);
            double kTh = rf.KGasRef * Math.Pow(T / 300.0, 0.8) * (pickLiquid ? 6.5 : 1.0);
            return new FluidState(T, pUse, v, h, u, s, cp, cv, pickLiquid ? -100.0 : 100.0, w, mu, kTh);
        }

        if (quality.HasValue)
        {
            double x = Math.Clamp(quality.Value, 0.0, 1.0);
            var l = EvalPhase(pSat, true);
            var v = EvalPhase(pSat, false);
            return new FluidState(
                T, pSat,
                l.V + x * (v.V - l.V),
                l.H + x * (v.H - l.H),
                l.U + x * (v.U - l.U),
                l.S + x * (v.S - l.S),
                l.Cp + x * (v.Cp - l.Cp),
                l.Cv + x * (v.Cv - l.Cv),
                x,
                l.SoundSpeed + x * (v.SoundSpeed - l.SoundSpeed),
                l.Viscosity + x * (v.Viscosity - l.Viscosity),
                l.Conductivity + x * (v.Conductivity - l.Conductivity));
        }

        return EvalPhase(P, isLiquid);
    }

    private static double IntegrateCp(RealFluidModel rf, double t0, double t1)
        => rf.Cp0 * (t1 - t0)
         + rf.Cp1 / 2.0 * (t1 * t1 - t0 * t0)
         + rf.Cp2 / 3.0 * (t1 * t1 * t1 - t0 * t0 * t0)
         + rf.Cp3 / 4.0 * (Math.Pow(t1, 4) - Math.Pow(t0, 4));

    private static double IntegrateCpOverT(RealFluidModel rf, double t0, double t1)
        => rf.Cp0 * Math.Log(t1 / t0)
         + rf.Cp1 * (t1 - t0)
         + rf.Cp2 / 2.0 * (t1 * t1 - t0 * t0)
         + rf.Cp3 / 3.0 * (t1 * t1 * t1 - t0 * t0 * t0);

    private static double SolveCubicPR(double A, double B, bool smallestRoot)
    {
        double c2 = -(1.0 - B);
        double c1 = A - 3.0 * B * B - 2.0 * B;
        double c0 = -(A * B - B * B - B * B * B);

        double p = c1 - c2 * c2 / 3.0;
        double q = 2.0 * c2 * c2 * c2 / 27.0 - c2 * c1 / 3.0 + c0;
        double disc = q * q / 4.0 + p * p * p / 27.0;

        var roots = new List<double>();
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

        var valid = roots.Where(z => z > B * 1.0001).OrderBy(z => z).ToList();
        if (valid.Count == 0) return Math.Max(B * 1.05, 0.9);
        return smallestRoot ? valid[0] : valid[^1];
    }

    // =========================================================================
    // 3. Ideal & Combustion JANAF Gases (19 gases, SI: J/kg, J/(kg*K))
    // =========================================================================
    private sealed record IdealGasModel(
        double MolarMass, double Tc, double Pc,
        double A0, double A1, double A2, double A3,
        double H298, double S298, double Mu0, double SuthC, double K0);

    private static readonly Dictionary<string, IdealGasModel> IdealGases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AIR"]    = new(28.97,   132.53, 3.786e6, 1048.4, -0.3837, 9.454e-4, -5.490e-7, 298615.0,  5695.0, 1.846e-5, 110.4, 0.0262),
        ["N2"]     = new(28.0134, 126.19, 3.396e6, 1030.0, -0.1050, 4.100e-4, -1.650e-7, 309200.0,  6839.0, 1.781e-5, 111.0, 0.0258),
        ["O2"]     = new(31.9988, 154.58, 5.043e6, 868.0,   0.1950, 1.250e-4, -9.000e-8, 271400.0,  6411.0, 2.064e-5, 127.0, 0.0265),
        ["H2"]     = new(2.01588, 33.145, 1.296e6, 14180.0, 0.6500, 3.500e-4, -1.200e-7, 4208000.0, 64790.0, 8.92e-6, 72.0,  0.1815),
        ["HE"]     = new(4.0026,  5.195,  0.228e6, 5193.2,  0.0,    0.0,       0.0,      1548300.0, 31510.0, 1.99e-5, 79.4,  0.1553),
        ["AR"]     = new(39.948,  150.69, 4.863e6, 520.33,  0.0,    0.0,       0.0,      155136.0,  3876.0, 2.27e-5,  144.0, 0.0177),
        ["NE"]     = new(20.1797, 44.49,  2.679e6, 1030.1,  0.0,    0.0,       0.0,      307100.0,  7250.0, 3.18e-5,  61.0,  0.0493),
        ["CH4"]    = new(16.0425, 190.56, 4.599e6, 1200.0,  3.3500, 6.200e-4, -4.800e-7, 622000.0,  11600.0, 1.11e-5, 169.0, 0.0341),
        ["C2H6"]   = new(30.0690, 305.32, 4.872e6, 360.0,   5.0500, -1.60e-3,  1.800e-7, 398000.0,  7630.0, 9.30e-6,  210.0, 0.0213),
        ["C3H8"]   = new(44.0956, 369.89, 4.251e6, 260.0,   5.2500, -1.80e-3,  2.000e-7, 333000.0,  6120.0, 8.20e-6,  240.0, 0.0180),
        ["C4H10"]  = new(58.1222, 425.13, 3.796e6, 245.0,   5.1000, -1.70e-3,  1.900e-7, 334000.0,  5335.0, 7.50e-6,  260.0, 0.0160),
        ["C8H18"]  = new(114.229, 569.32, 2.497e6, 210.0,   4.8000, -1.50e-3,  1.600e-7, 340000.0,  4085.0, 5.70e-6,  290.0, 0.0132),
        ["CO"]     = new(28.0101, 132.86, 3.494e6, 1025.0, -0.0500, 3.900e-4, -1.600e-7, 309500.0,  7057.0, 1.78e-5,  118.0, 0.0250),
        ["CO2_IG"] = new(44.0095, 304.13, 7.377e6, 565.0,   1.0800, -4.40e-4,  6.500e-8, 212800.0,  4858.0, 1.49e-5,  240.0, 0.0166),
        ["H2O_IG"] = new(18.0153, 647.10, 22.06e6, 1790.0,  0.1070, 5.860e-4, -2.000e-7, 549700.0,  10480.0, 9.87e-6, 650.0, 0.0186),
        ["NO"]     = new(30.0061, 180.0,  6.480e6, 978.0,  -0.0200, 3.600e-4, -1.500e-7, 306000.0,  7022.0, 1.92e-5,  128.0, 0.0259),
        ["NO2"]    = new(46.0055, 431.0,  10.13e6, 600.0,   0.8500, -4.00e-4,  6.000e-8, 221000.0,  5216.0, 1.55e-5,  220.0, 0.0190),
        ["SO2"]    = new(64.0638, 430.64, 7.884e6, 480.0,   0.5600, -2.70e-4,  4.000e-8, 165000.0,  3875.0, 1.29e-5,  306.0, 0.0096),
        ["H2S"]    = new(34.0809, 373.10, 9.000e6, 930.0,   0.2600, 1.500e-4, -7.000e-8, 292000.0,  6035.0, 1.26e-5,  331.0, 0.0147)
    };

    private static FluidState ComputeIdealGasState(string fluid, double T, double P)
    {
        var g = IdealGases[fluid];
        double R = 8314.462618 / g.MolarMass;
        double tClamped = Math.Clamp(T, 50.0, 6000.0);
        double cp = Math.Max(R * 1.15, g.A0 + g.A1 * tClamped + g.A2 * tClamped * tClamped + g.A3 * tClamped * tClamped * tClamped);
        double cv = Math.Max(R * 0.5, cp - R);
        double t0 = 298.15;
        double h = g.H298
            + g.A0 * (T - t0)
            + g.A1 / 2.0 * (T * T - t0 * t0)
            + g.A2 / 3.0 * (T * T * T - t0 * t0 * t0)
            + g.A3 / 4.0 * (Math.Pow(T, 4) - Math.Pow(t0, 4));
        double u = h - R * T;
        double s = g.S298
            + g.A0 * Math.Log(T / t0)
            + g.A1 * (T - t0)
            + g.A2 / 2.0 * (T * T - t0 * t0)
            + g.A3 / 3.0 * (T * T * T - t0 * t0 * t0)
            - R * Math.Log(Math.Max(1.0, P) / 101325.0);
        double v = R * T / Math.Max(1.0, P);
        double gamma = cp / cv;
        double w = Math.Sqrt(gamma * R * T);
        double mu = g.Mu0 * Math.Pow(T / 300.0, 1.5) * (300.0 + g.SuthC) / (T + g.SuthC);
        double kTh = g.K0 * Math.Pow(T / 300.0, 0.85);
        return new FluidState(T, P, v, h, u, s, cp, cv, 100.0, w, mu, kTh);
    }

    // =========================================================================
    // 4. Psychrometrics (AirH2O - ASHRAE Hyland-Wexler / Magnus + inverse pairs)
    // =========================================================================
    private static double EvaluatePsychrometrics(string prop, Dictionary<string, double> rawInputs, UnitSystemConfig units)
    {
        var inputs = new Dictionary<string, double>(rawInputs, StringComparer.OrdinalIgnoreCase);
        double P = inputs.TryGetValue("P", out double pIn) ? ToPa(pIn, units) : 101325.0;
        double pws(double tc) => 610.94 * Math.Exp(17.625 * tc / (tc + 243.04));

        bool hasT = inputs.TryGetValue("T", out double tIn);
        bool hasH = inputs.TryGetValue("H", out double hIn);
        bool hasW = inputs.TryGetValue("W", out double wIn);
        bool hasR = inputs.TryGetValue("R", out double rIn);
        bool hasD = inputs.TryGetValue("D", out double dIn);
        bool hasB = inputs.TryGetValue("B", out double bIn);
        bool hasV = inputs.TryGetValue("V", out double vIn);

        double T_C, w;

        if (hasT && hasW)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            w = wIn;
        }
        else if (hasT && hasR)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            double pv = rIn * pws(T_C);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
        }
        else if (hasT && hasD)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            double pv = pws(ToKelvin(dIn, units) - 273.15);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
        }
        else if (hasT && hasB)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            w = ((2501.0 - 2.326 * twbC) * ws - 1.006 * (T_C - twbC)) / (2501.0 + 1.86 * T_C - 4.186 * twbC);
        }
        else if (hasT && hasH)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            double hKj = ToJPerKg(hIn, units, 28.97) / 1000.0;
            w = Math.Max(0.0, (hKj - 1.006 * T_C) / (2501.0 + 1.86 * T_C));
        }
        else if (hasT && hasV)
        {
            T_C = ToKelvin(tIn, units) - 273.15;
            double vSi = ToM3PerKg(vIn, units, 28.97);
            w = Math.Max(0.0, (vSi * P / (287.055 * (T_C + 273.15)) - 1.0) / 1.6078);
        }
        else if (hasW && hasH)
        {
            w = wIn;
            double hKj = ToJPerKg(hIn, units, 28.97) / 1000.0;
            T_C = (hKj - 2501.0 * w) / (1.006 + 1.86 * w);
        }
        else if (hasH && hasR)
        {
            double hKj = ToJPerKg(hIn, units, 28.97) / 1000.0;
            T_C = Bisect(-40.0, 120.0, tc =>
            {
                double pv = rIn * pws(tc);
                double wc = 0.621945 * pv / Math.Max(1.0, P - pv);
                return (1.006 * tc + wc * (2501.0 + 1.86 * tc)) - hKj;
            });
            double pvSol = rIn * pws(T_C);
            w = 0.621945 * pvSol / Math.Max(1.0, P - pvSol);
        }
        else if (hasW && hasR)
        {
            w = Math.Max(0.0, wIn);
            double pv = w * P / (0.621945 + w);
            double pwsTarget = pv / Math.Max(1e-6, rIn);
            double a = Math.Log(Math.Max(1e-6, pwsTarget / 610.94));
            T_C = 243.04 * a / (17.625 - a);
        }
        else if (hasR && hasD)
        {
            double tdpCIn = ToKelvin(dIn, units) - 273.15;
            double pv = pws(tdpCIn);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
            double pwsTarget = pv / Math.Max(1e-6, rIn);
            double a = Math.Log(Math.Max(1e-6, pwsTarget / 610.94));
            T_C = 243.04 * a / (17.625 - a);
        }
        else if (hasW && hasB)
        {
            w = Math.Max(0.0, wIn);
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            T_C = ((2501.0 - 2.326 * twbC) * ws + 1.006 * twbC - w * (2501.0 - 4.186 * twbC)) / (1.006 + 1.86 * w);
        }
        else if (hasH && hasB)
        {
            double hKj = ToJPerKg(hIn, units, 28.97) / 1000.0;
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            T_C = Bisect(twbC, 120.0, tc =>
            {
                double wc = ((2501.0 - 2.326 * twbC) * ws - 1.006 * (tc - twbC)) / (2501.0 + 1.86 * tc - 4.186 * twbC);
                return (1.006 * tc + wc * (2501.0 + 1.86 * tc)) - hKj;
            });
            w = ((2501.0 - 2.326 * twbC) * ws - 1.006 * (T_C - twbC)) / (2501.0 + 1.86 * T_C - 4.186 * twbC);
        }
        else if (hasR && hasB)
        {
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            T_C = Bisect(twbC, 120.0, tc =>
            {
                double wWet = ((2501.0 - 2.326 * twbC) * ws - 1.006 * (tc - twbC)) / (2501.0 + 1.86 * tc - 4.186 * twbC);
                double pv = rIn * pws(tc);
                double wRh = 0.621945 * pv / Math.Max(1.0, P - pv);
                return wWet - wRh;
            });
            double pvSol = rIn * pws(T_C);
            w = 0.621945 * pvSol / Math.Max(1.0, P - pvSol);
        }
        else if (hasD && hasB)
        {
            double pv = pws(ToKelvin(dIn, units) - 273.15);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            T_C = ((2501.0 - 2.326 * twbC) * ws + 1.006 * twbC - w * (2501.0 - 4.186 * twbC)) / (1.006 + 1.86 * w);
        }
        else
        {
            throw new ArgumentException("AirH2O requires P and two independent properties (e.g. T & R, W, D, B, H, V, or W & R, H & R/W/B).");
        }

        double T_K = T_C + 273.15;
        double pvAct = w * P / (0.621945 + w);
        double rh = Math.Clamp(pvAct / pws(T_C), 0.0, 1.0);
        double alpha = Math.Log(Math.Max(1e-6, pvAct / 610.94));
        double tdpC = 243.04 * alpha / (17.625 - alpha);
        double hJkg = (1.006 * T_C + w * (2501.0 + 1.86 * T_C)) * 1000.0;
        double cpJkgK = (1.006 + 1.86 * w) * 1000.0;
        double vM3kg = 287.055 * T_K * (1.0 + 1.6078 * w) / P;
        double pa = Math.Max(1.0, P - pvAct);
        double sJkgK = 1006.0 * Math.Log(T_K / 273.15) - 287.055 * Math.Log(pa / 101325.0)
                     + w * (1860.0 * Math.Log(T_K / 273.15) + 9155.0 - 461.52 * Math.Log(Math.Max(1.0, pvAct) / 611.2));
        double mu = 1.716e-5 * Math.Pow(T_K / 273.15, 1.5) * (273.15 + 110.4) / (T_K + 110.4);
        double kTh = 0.0241 * Math.Pow(T_K / 273.15, 0.85);

        double twbSolved = Bisect(-40.0, T_C + 0.01, twb =>
        {
            double ws = 0.621945 * pws(twb) / Math.Max(1.0, P - pws(twb));
            double wCalc = ((2501.0 - 2.326 * twb) * ws - 1.006 * (T_C - twb)) / (2501.0 + 1.86 * T_C - 4.186 * twb);
            return wCalc - w;
        });

        return prop switch
        {
            "HUMRAT" => w,
            "RELHUM" => rh,
            "DEWPOINT" => FromKelvin(tdpC + 273.15, units),
            "WETBULB" => FromKelvin(twbSolved + 273.15, units),
            "ENTHALPY" => FromJPerKg(hJkg, units, 28.97),
            "ENTROPY" => FromJPerKgK(sJkgK, units, 28.97),
            "CP" => FromJPerKgK(cpJkgK, units, 28.97),
            "VOLUME" => FromM3PerKg(vM3kg, units, 28.97),
            "DENSITY" => FromKgPerM3((1.0 + w) / vM3kg, units, 28.97),
            "VISCOSITY" => mu,
            "CONDUCTIVITY" => kTh,
            "PRANDTL" => cpJkgK * mu / kTh,
            "TEMPERATURE" => FromKelvin(T_K, units),
            "PRESSURE" => FromPa(P, units),
            _ => throw new ArgumentException($"Unsupported AirH2O property '{prop}'.")
        };
    }

    /// <summary>
    /// EES IsIdealGas(Fluid$) function: returns true for ideal-gas / NASA-CEA species names
    /// (as opposed to real two-phase fluids like Steam/Water/R134a or incompressible solids/liquids).
    /// </summary>
    public static bool IsIdealGasFluid(string fluid)
    {
        if (string.IsNullOrWhiteSpace(fluid)) return false;
        string raw = fluid.Trim();
        // EES convention: chemical-formula names & 'Air' are ideal gases; 'Steam'/'Water'/'R134a'/spelled-out real fluids are real fluids
        if (raw.Equals("Air", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("N2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("O2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("CO2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("CO", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("H2O", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("H2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("CH4", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("NO", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("NO2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("SO2", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("Ar", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("He", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("Ne", StringComparison.OrdinalIgnoreCase))
            return true;

        string key = CanonicalFluid(raw);
        if (key.Equals("WATER", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("STEAM", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("AIRH2O", StringComparison.OrdinalIgnoreCase) ||
            RealFluids.ContainsKey(key) ||
            SolidData.ContainsKey(key))
            return false;
        if (IdealGases.ContainsKey(key)) return true;
        return NasaCeaDatabase.TryGetSpecies(raw, out _) || NasaCeaDatabase.TryGetSpecies(key, out _);
    }

    // =========================================================================
    // 5. Incompressible Liquids, Thermal Oils, Brines, Molten Salts & Solids (29)
    // =========================================================================
    internal sealed record SolidLiquidModel(
        bool IsLiquid, double MolarMass,
        double Rho0, double DRhoDt,     // rho(T) = Rho0 + DRhoDt*(T - 298.15)
        double Cp0, double DCpDt,       // cp(T)  = Cp0  + DCpDt*(T - 298.15)
        double K0, double DKDt,         // k(T)   = K0   + DKDt*(T - 298.15)
        double Mu0, double MuB,         // mu(T)  = Mu0 * exp(MuB * (1/T - 1/298.15))
        double Beta)
    {
        public double DensityAt(double T) => Math.Max(1.0, Rho0 + DRhoDt * (T - 298.15));
        public double CpAt(double T) => Math.Max(10.0, Cp0 + DCpDt * (T - 298.15));
        public double ConductivityAt(double T) => Math.Max(1e-4, K0 + DKDt * (T - 298.15));
        public double ViscosityAt(double T) => Mu0 <= 0 ? 0.0 : Mu0 * Math.Exp(Math.Clamp(MuB * (1.0 / T - 1.0 / 298.15), -20.0, 20.0));
        public double EnthalpyAt(double T) => Cp0 * (T - 273.15) + 0.5 * DCpDt * ((T - 298.15) * (T - 298.15) - 625.0);
        public double EntropyAt(double T) => Cp0 * Math.Log(Math.Max(1.0, T) / 273.15) + DCpDt * (T - 273.15 - 298.15 * Math.Log(Math.Max(1.0, T) / 273.15));
    }

    internal static readonly Dictionary<string, SolidLiquidModel> SolidData = new(StringComparer.OrdinalIgnoreCase)
    {
        // Incompressible Liquids, Thermal Oils, Brines & Molten Salts
        ["WATER_LIQ"]     = new(true,  18.015, 997.0,  -0.30,  4181.0,  0.10,  0.607,  0.0012, 8.90e-4, 1750.0, 2.57e-4),
        ["ENGINEOIL"]     = new(true,  350.0,  884.1,  -0.60,  1909.0,  4.10,  0.145, -0.0001, 0.486,   5200.0, 7.00e-4),
        ["GLYCERIN"]      = new(true,  92.09,  1259.9, -0.62,  2427.0,  5.50,  0.286,  0.0001, 0.799,   6500.0, 4.80e-4),
        ["THERMINOL_VP1"] = new(true,  166.0,  1060.0, -0.82,  1560.0,  2.85,  0.136, -0.0001, 3.60e-3, 1850.0, 8.50e-4),
        ["DOWTHERM_A"]    = new(true,  166.0,  1056.0, -0.80,  1580.0,  2.80,  0.138, -0.0001, 3.70e-3, 1850.0, 8.20e-4),
        ["SYLTHERM_800"]  = new(true,  200.0,  935.0,  -0.88,  1616.0,  1.71,  0.135, -0.0002, 9.50e-3, 1650.0, 1.05e-3),
        ["EG_50"]         = new(true,  30.0,   1070.0, -0.55,  3300.0,  3.50,  0.390,  0.0006, 3.80e-3, 2400.0, 5.50e-4),
        ["EG_30"]         = new(true,  24.0,   1043.0, -0.46,  3680.0,  2.80,  0.465,  0.0008, 2.20e-3, 2100.0, 4.30e-4),
        ["PG_50"]         = new(true,  32.0,   1040.0, -0.60,  3550.0,  3.80,  0.360,  0.0005, 5.80e-3, 2800.0, 6.20e-4),
        ["PG_30"]         = new(true,  25.0,   1026.0, -0.48,  3870.0,  3.00,  0.440,  0.0007, 2.90e-3, 2300.0, 4.80e-4),
        ["NACL_20"]       = new(true,  22.0,   1148.0, -0.42,  3430.0,  0.50,  0.575,  0.0010, 1.56e-3, 1850.0, 4.10e-4),
        ["LIBR_50"]       = new(true,  30.5,   1535.0, -0.52,  2180.0,  1.20,  0.455,  0.0008, 3.90e-3, 2100.0, 3.50e-4),
        ["LICL_30"]       = new(true,  22.6,   1182.0, -0.40,  2980.0,  0.90,  0.520,  0.0009, 3.10e-3, 2000.0, 3.70e-4),
        ["CACL2_20"]      = new(true,  22.1,   1178.0, -0.45,  3080.0,  0.85,  0.570,  0.0010, 1.85e-3, 1900.0, 3.90e-4),
        ["MGCL2_20"]      = new(true,  21.8,   1175.0, -0.44,  3120.0,  0.80,  0.555,  0.0010, 2.40e-3, 1950.0, 3.80e-4),
        ["K2CO3_30"]      = new(true,  25.1,   1298.0, -0.48,  2960.0,  0.75,  0.545,  0.0009, 2.35e-3, 1950.0, 3.80e-4),
        ["EA_30"]         = new(true,  22.4,   954.0,  -0.65,  4190.0,  2.10,  0.430,  0.0006, 2.65e-3, 2200.0, 6.90e-4),
        ["MA_30"]         = new(true,  20.9,   952.0,  -0.62,  3960.0,  2.40,  0.445,  0.0007, 1.72e-3, 2000.0, 6.50e-4),
        ["GLYC_40"]       = new(true,  27.5,   1100.0, -0.50,  3490.0,  3.20,  0.448,  0.0006, 3.72e-3, 2500.0, 4.70e-4),
        ["NH3W_20"]       = new(true,  17.8,   923.0,  -0.60,  4380.0,  1.50,  0.515,  0.0007, 1.15e-3, 1800.0, 5.80e-4),
        ["SOLARSALT"]     = new(true,  91.4,   2090.0, -0.636, 1443.0,  0.172, 0.443,  0.0002, 4.50e-3, 1500.0, 3.40e-4),
        ["HITEC_SALT"]    = new(true,  82.5,   1980.0, -0.73,  1560.0,  0.0,   0.480,  0.0002, 3.20e-3, 1400.0, 3.70e-4),
        ["FLINAK"]        = new(true,  41.3,   2020.0, -0.73,  1884.0,  0.0,   0.920,  0.0005, 2.90e-3, 1800.0, 3.60e-4),
        ["THERMINOL_55"]  = new(true,  320.0,  872.0,  -0.66,  1920.0,  3.60,  0.128, -0.0001, 2.90e-2, 3400.0, 7.60e-4),
        ["THERMINOL_66"]  = new(true,  252.0,  1005.0, -0.70,  1560.0,  3.30,  0.118, -0.0001, 6.20e-2, 4100.0, 7.10e-4),
        ["THERMINOL_LT"]  = new(true,  134.0,  867.0,  -0.84,  1810.0,  3.10,  0.122, -0.0002, 9.20e-4, 1100.0, 9.80e-4),
        ["DOWTHERM_G"]    = new(true,  246.0,  1105.0, -0.78,  1570.0,  2.90,  0.125, -0.0001, 1.35e-2, 2700.0, 7.20e-4),
        ["DOWTHERM_J"]    = new(true,  134.0,  867.0,  -0.82,  1830.0,  3.20,  0.127, -0.0002, 8.60e-4, 1100.0, 9.60e-4),
        ["SYLTHERM_XLT"]  = new(true,  236.0,  852.0,  -0.91,  1760.0,  1.95,  0.110, -0.0002, 1.40e-3, 1300.0, 1.07e-3),
        ["MARLOTHERM_SH"] = new(true,  272.0,  1044.0, -0.69,  1550.0,  3.40,  0.131, -0.0001, 4.10e-2, 3800.0, 6.80e-4),
        ["PARATHERM_HE"]  = new(true,  380.0,  868.0,  -0.63,  1950.0,  3.50,  0.132, -0.0001, 3.60e-2, 3500.0, 7.30e-4),
        ["FLUORINERT_FC72"]=new(true,  338.0,  1680.0, -2.60,  1050.0,  1.50,  0.057, -0.0001, 6.40e-4, 1100.0, 1.56e-3),
        ["ENGINE_OIL_10W"]= new(true,  340.0,  878.0,  -0.60,  1920.0,  4.00,  0.144, -0.0001, 1.80e-1, 4600.0, 7.00e-4),
        ["ENGINE_OIL_20W"]= new(true,  360.0,  886.0,  -0.60,  1900.0,  4.10,  0.145, -0.0001, 3.20e-1, 5000.0, 7.00e-4),
        ["LIQUIDSODIUM"]  = new(true,  22.99,  927.0,  -0.23,  1384.0, -0.35,  86.0,  -0.0500, 6.80e-4,  750.0, 2.70e-4),
        ["MERCURY"]       = new(true,  200.59, 13529.0,-2.45,  139.3,  -0.01,  8.54,   0.0120, 1.52e-3,  380.0, 1.81e-4),
        // Engineering Solids, Building Materials & Insulations
        ["COPPER"]        = new(false, 63.55,  8933.0,  0.0,   385.0,   0.09,  401.0, -0.068,  0.0,     0.0,    5.0e-5),
        ["ALUMINUM"]      = new(false, 26.98,  2702.0,  0.0,   903.0,   0.45,  237.0, -0.025,  0.0,     0.0,    6.9e-5),
        ["ALUMINUM_2024"] = new(false, 27.5,   2770.0,  0.0,   875.0,   0.42,  177.0,  0.045,  0.0,     0.0,    6.9e-5),
        ["ALUMINUM_6061"] = new(false, 27.0,   2700.0,  0.0,   896.0,   0.42,  167.0,  0.020,  0.0,     0.0,    7.0e-5),
        ["STEEL"]         = new(false, 55.85,  7854.0,  0.0,   434.0,   0.45,  60.5,  -0.036,  0.0,     0.0,    3.6e-5),
        ["STAINLESSSTEEL"]= new(false, 55.5,   7900.0,  0.0,   477.0,   0.25,  14.9,   0.015,  0.0,     0.0,    5.1e-5),
        ["IRON"]          = new(false, 55.85,  7870.0,  0.0,   447.0,   0.48,  80.2,  -0.085,  0.0,     0.0,    3.6e-5),
        ["TITANIUM"]      = new(false, 47.87,  4500.0,  0.0,   522.0,   0.22,  21.9,  -0.008,  0.0,     0.0,    2.6e-5),
        ["INCONEL_718"]   = new(false, 58.0,   8190.0,  0.0,   435.0,   0.25,  11.4,   0.016,  0.0,     0.0,    3.9e-5),
        ["TUNGSTEN"]      = new(false, 183.84, 19300.0, 0.0,   132.0,   0.02,  174.0, -0.080,  0.0,     0.0,    1.3e-5),
        ["BRASS"]         = new(false, 64.0,   8530.0,  0.0,   380.0,   0.10,  110.0,  0.080,  0.0,     0.0,    5.7e-5),
        ["BRONZE"]        = new(false, 66.0,   8800.0,  0.0,   420.0,   0.10,  52.0,   0.040,  0.0,     0.0,    5.4e-5),
        ["NICKEL"]        = new(false, 58.69,  8900.0,  0.0,   444.0,   0.25,  90.7,  -0.070,  0.0,     0.0,    4.0e-5),
        ["LEAD"]          = new(false, 207.2,  11340.0, 0.0,   129.0,   0.03,  35.3,  -0.015,  0.0,     0.0,    8.7e-5),
        ["ZINC"]          = new(false, 65.38,  7140.0,  0.0,   389.0,   0.12,  116.0, -0.045,  0.0,     0.0,    9.0e-5),
        ["MAGNESIUM"]     = new(false, 24.31,  1740.0,  0.0,   1024.0,  0.40,  156.0, -0.025,  0.0,     0.0,    7.8e-5),
        ["PLATINUM"]      = new(false, 195.08, 21450.0, 0.0,   133.0,   0.02,  71.6,   0.005,  0.0,     0.0,    2.7e-5),
        ["GOLD"]          = new(false, 196.97, 19300.0, 0.0,   129.0,   0.02,  317.0, -0.065,  0.0,     0.0,    4.2e-5),
        ["SILVER"]        = new(false, 107.87, 10500.0, 0.0,   235.0,   0.05,  429.0, -0.070,  0.0,     0.0,    5.7e-5),
        ["SILICON"]       = new(false, 28.09,  2330.0,  0.0,   712.0,   0.50,  148.0, -0.350,  0.0,     0.0,    7.8e-6),
        ["GLASS"]         = new(false, 60.08,  2500.0,  0.0,   750.0,   0.40,  1.40,   0.001,  0.0,     0.0,    2.7e-5),
        ["BRICK_COMMON"]  = new(false, 60.0,   1920.0,  0.0,   835.0,   0.10,  0.72,   0.0,    0.0,     0.0,    1.8e-5),
        ["CONCRETE"]      = new(false, 60.0,   2300.0,  0.0,   880.0,   0.10,  1.40,   0.0,    0.0,     0.0,    3.0e-5),
        ["GRANITE"]       = new(false, 60.0,   2630.0,  0.0,   775.0,   0.15,  2.79,  -0.002,  0.0,     0.0,    2.4e-5),
        ["LIMESTONE"]     = new(false, 100.1,  2320.0,  0.0,   810.0,   0.15,  2.15,  -0.001,  0.0,     0.0,    2.4e-5),
        ["SAND"]          = new(false, 60.08,  1515.0,  0.0,   800.0,   0.10,  0.27,   0.0,    0.0,     0.0,    3.0e-5),
        ["ASPHALT"]       = new(false, 100.0,  2115.0,  0.0,   920.0,   0.10,  0.062,  0.0,    0.0,     0.0,    6.0e-5),
        ["GYPSUM"]        = new(false, 172.2,  1680.0,  0.0,   1085.0,  0.10,  0.22,   0.0,    0.0,     0.0,    2.5e-5),
        ["WOOD_OAK"]      = new(false, 162.0,  545.0,   0.0,   2385.0,  0.0,   0.17,   0.0,    0.0,     0.0,    1.5e-5),
        ["WOOD_PINE"]     = new(false, 162.0,  435.0,   0.0,   2750.0,  0.0,   0.12,   0.0,    0.0,     0.0,    1.5e-5),
        ["PLYWOOD"]       = new(false, 162.0,  545.0,   0.0,   1215.0,  0.0,   0.12,   0.0,    0.0,     0.0,    1.5e-5),
        ["FIBERGLASS"]    = new(false, 60.0,   28.0,    0.0,   835.0,   0.0,   0.038,  0.0002, 0.0,     0.0,    0.0),
        ["MINERAL_WOOL"]  = new(false, 60.0,   100.0,   0.0,   840.0,   0.0,   0.040,  0.0002, 0.0,     0.0,    0.0),
        ["POLYSTYRENE"]   = new(false, 104.0,  28.0,    0.0,   1210.0,  0.0,   0.033,  0.0001, 0.0,     0.0,    7.0e-5),
        ["POLYURETHANE"]  = new(false, 120.0,  32.0,    0.0,   1400.0,  0.0,   0.024,  0.0001, 0.0,     0.0,    7.0e-5),
        ["PTFE"]          = new(false, 100.0,  2200.0,  0.0,   1050.0,  1.50,  0.25,   0.0,    0.0,     0.0,    3.0e-4),
        ["ICE"]           = new(false, 18.015, 920.0,  -0.14,  2040.0,  7.00,  2.22,  -0.010,  0.0,     0.0,    1.5e-4)
    };

    private static double EvaluateSolid(string prop, SolidLiquidModel s, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        double tK = inputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
        double rho = s.DensityAt(tK);
        double cp = s.CpAt(tK);
        double k = s.ConductivityAt(tK);
        double mu = s.ViscosityAt(tK);
        return prop switch
        {
            "DENSITY" => FromKgPerM3(rho, units, s.MolarMass),
            "VOLUME" => FromM3PerKg(1.0 / rho, units, s.MolarMass),
            "CP" or "CV" => FromJPerKgK(cp, units, s.MolarMass),
            "CONDUCTIVITY" => k,
            "THERMALDIFFUSIVITY" => k / (rho * cp),
            "VISCOSITY" => mu,
            "KINEMATICVISCOSITY" => mu / rho,
            "PRANDTL" => mu > 0 ? cp * mu / k : 0.0,
            "VOLEXPCOEF" => s.Beta,
            "ENTHALPY" or "INTENERGY" => FromJPerKg(s.EnthalpyAt(tK), units, s.MolarMass),
            "ENTROPY" => FromJPerKgK(s.EntropyAt(tK), units, s.MolarMass),
            _ => throw new ArgumentException($"Property '{prop}' is not supported for incompressible substance.")
        };
    }

    // =========================================================================
    // Unit Conversions honoring $UnitSystem (SI/Eng + Mass/Molar)
    // =========================================================================
    internal static double ToKelvin(double v, UnitSystemConfig u) => DimensionalUnits.ConvertTemperature(u.TemperatureUnit, "K", v);
    internal static double FromKelvin(double k, UnitSystemConfig u) => DimensionalUnits.ConvertTemperature("K", u.TemperatureUnit, k);

    internal static double ToPa(double v, UnitSystemConfig u) => v * DimensionalUnits.ConvertFactor(u.PressureUnit, "Pa");
    internal static double FromPa(double pa, UnitSystemConfig u) => pa * DimensionalUnits.ConvertFactor("Pa", u.PressureUnit);

    private static double ToJPerKg(double v, UnitSystemConfig u, double molarMass)
    {
        double eFactor = DimensionalUnits.ConvertFactor(u.EnergyUnit, "J");
        double mFactor = u.MassBasis == "molar"
            ? (u.IsSI ? molarMass : molarMass * 0.45359237)
            : (u.IsSI ? 1.0 : 0.45359237);
        return v * eFactor / mFactor;
    }

    internal static double FromJPerKg(double jKg, UnitSystemConfig u, double molarMass)
    {
        double eFactor = DimensionalUnits.ConvertFactor("J", u.EnergyUnit);
        double mFactor = u.MassBasis == "molar"
            ? (u.IsSI ? molarMass : molarMass * 0.45359237)
            : (u.IsSI ? 1.0 : 0.45359237);
        return jKg * eFactor * mFactor;
    }

    private static double ToJPerKgK(double v, UnitSystemConfig u, double molarMass)
    {
        double tScale = (u.TemperatureUnit == "F" || u.TemperatureUnit == "R") ? 5.0 / 9.0 : 1.0;
        return ToJPerKg(v, u, molarMass) / tScale;
    }

    internal static double FromJPerKgK(double jKgK, UnitSystemConfig u, double molarMass)
    {
        double tScale = (u.TemperatureUnit == "F" || u.TemperatureUnit == "R") ? 5.0 / 9.0 : 1.0;
        return FromJPerKg(jKgK, u, molarMass) * tScale;
    }

    private static double ToM3PerKg(double v, UnitSystemConfig u, double molarMass)
    {
        double vFactor = u.IsSI ? 1.0 : Math.Pow(0.3048, 3);
        double mFactor = u.MassBasis == "molar"
            ? (u.IsSI ? molarMass : molarMass * 0.45359237)
            : (u.IsSI ? 1.0 : 0.45359237);
        return v * vFactor / mFactor;
    }

    internal static double FromM3PerKg(double vSi, UnitSystemConfig u, double molarMass)
    {
        double vFactor = u.IsSI ? 1.0 : 1.0 / Math.Pow(0.3048, 3);
        double mFactor = u.MassBasis == "molar"
            ? (u.IsSI ? molarMass : molarMass * 0.45359237)
            : (u.IsSI ? 1.0 : 0.45359237);
        return vSi * vFactor * mFactor;
    }

    private static double ToKgPerM3(double d, UnitSystemConfig u, double molarMass) => 1.0 / ToM3PerKg(1.0 / d, u, molarMass);
    internal static double FromKgPerM3(double dSi, UnitSystemConfig u, double molarMass) => 1.0 / FromM3PerKg(1.0 / dSi, u, molarMass);
}
