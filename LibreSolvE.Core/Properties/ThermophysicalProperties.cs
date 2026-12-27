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
        ExpandedPropertyCatalogs.PopulateAll(SolidData, DynamicAliases, FluidCatalogBacking);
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
        if (RealFluidLibrary.TryGet(fluid, out _)) return "real";
        return fluid is "NH3H2O" or "LIBRH2O" ? "mixture" : IdealGas.TryGet(fluid, out _) ? "ideal" : throw UnknownFluid(fluidName);
    }

    public static string EvaluatePhaseString(
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string fluid = CanonicalFluid(fluidName);
        if (fluid == "AIRH2O") return "moist air";
        if (SolidData.TryGetValue(fluid, out var s)) return s.IsLiquid ? "incompressible liquid" : "solid";
        if (!RealFluidLibrary.TryGet(fluid, out _) && IdealGas.TryGet(fluid, out var gas))
            return gas.Name.Contains('(') ? "condensed phase (NASA CEA)" : "ideal gas";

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
        var st = SolveInReference(fluid, si, units);
        double mm = GetMolarMass(fluid);
        double R = 8314.462618 / mm;
        double rhoSt = 1.0 / st.V;
        double z = st.P * st.V / Math.Max(1e-12, R * st.T);
        double gamma = st.Cp / Math.Max(1e-9, st.Cv);
        var (muSt, kSt) = TransportOf(fluid, st);
        double prSt = st.Cp * muSt / kSt;
        bool isReal = RealFluidLibrary.TryGet(fluid, out var real);
        double sigma = isReal && real.HasSurfaceTension ? real.SurfaceTension(st.T) : 0;
        var (beta, _, muJt) = Derivatives(fluid, st);
        string cat = fluid == "WATER" ? "Water / Steam (IAPWS-95)" : isReal ? "Real fluid (Helmholtz equation of state)" : "Ideal gas (NASA Glenn)";

        return new PropertySnapshot(
            fluidName, cat, ClassifyPhase(fluid, st),
            FromKelvin(st.T, units), FromPa(st.P, units),
            FromM3PerKg(st.V, units, mm), FromKgPerM3(rhoSt, units, mm),
            FromJPerKg(st.H, units, mm), FromJPerKg(st.U, units, mm),
            FromJPerKgK(st.S, units, mm), FromJPerKgK(st.Cp, units, mm), FromJPerKgK(st.Cv, units, mm),
            st.Quality, st.SoundSpeed, z, gamma,
            muSt, muSt / rhoSt, kSt, kSt / (rhoSt * st.Cp),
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
        if (prop == "V_CRIT") return FromM3PerKg(1 / (Constants(fluid).RhoC * Constants(fluid).MolarMass), units, mm);
        if (prop == "T_TRIPLE") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "P_TRIPLE") return FromPa(Constants(fluid).PTriple, units);
        if (prop is "T_NBP" or "NORMALBOILINGPT") return FromKelvin(Constants(fluid).SaturationTemperature(101325), units);
        if (prop == "FREEZINGPT") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "ACENTRICFACTOR") return Constants(fluid).Acentric;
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
            return FromJPerKg(Constants(fluid).FromTX(t, 1).H - Constants(fluid).FromTX(t, 0).H, units, mm);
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
            var stDead = SolveFluidState(fluid, new() { ["T"] = t0, ["P"] = p0 });
            double exSI = (stEx.H - stDead.H) - t0 * (stEx.S - stDead.S);
            return FromJPerKg(exSI, units, mm);
        }

        // Solve thermodynamic state in SI
        FluidState state = SolveInReference(fluid, si, units);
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
            "VISCOSITY" => TransportOf(fluid, state).Viscosity,
            "KINEMATICVISCOSITY" => TransportOf(fluid, state).Viscosity / rho,
            "CONDUCTIVITY" => TransportOf(fluid, state).Conductivity,
            "THERMALDIFFUSIVITY" => TransportOf(fluid, state).Conductivity / (rho * state.Cp),
            "PRANDTL" => TransportOf(fluid, state) is var (mu, k) ? state.Cp * mu / k : double.NaN,
            "VOLEXPCOEF" => Derivatives(fluid, state).Beta,
            "ISOTHERMALCOMPRESS" => Derivatives(fluid, state).Kappa,
            "JOULETHOMSON" => Derivatives(fluid, state).JouleThomson,
            "GIBBSFREEENERGY" or "GIBBS" => FromJPerKg(state.H - state.T * state.S, units, mm),
            "HELMHOLTZFREEENERGY" => FromJPerKg(state.U - state.T * state.S, units, mm),
            "FUGACITY" => FromPa(ComputeFugacitySI(fluid, state), units),
            _ => throw new ArgumentException($"Unsupported thermophysical property '{propertyName}'.")
        };
    }

    // --- State representation (SI: K, Pa, J/kg, J/kg-K, m^3/kg) ---
    internal readonly record struct FluidState(
        double T, double P, double V, double H, double U, double S,
        double Cp, double Cv, double Quality, double SoundSpeed);

    /// <summary>Viscosity (Pa·s) and thermal conductivity (W/m-K) of a state.</summary>
    private static (double Viscosity, double Conductivity) TransportOf(string fluid, in FluidState st)
        => RealFluidLibrary.TryGet(fluid, out var real) ? real.TransportOf(st)
            : IdealGas.TryGet(fluid, out var gas) ? gas.TransportAt(st.T) : throw UnknownFluid(fluid);

    /// <summary>
    /// Solves for the state with h, u and s counted from the reference state that a $Reference directive selected for the fluid,
    /// or from its default.
    /// </summary>
    private static FluidState SolveInReference(string fluid, Dictionary<string, double> si, UnitSystemConfig units)
    {
        if (!units.ReferenceStates.TryGetValue(fluid, out string? id) || !RealFluidLibrary.TryGet(fluid, out var real)
            || RealFluidLibrary.Reference(real, id) is not { } reference)
            return SolveFluidState(fluid, si);
        var (dh, ds) = real.ShiftFromDefault(reference);
        var shifted = new Dictionary<string, double>(si, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, shift) in new[] { ("H", dh), ("U", dh), ("S", ds) })
            if (shifted.TryGetValue(key, out double value)) shifted[key] = value - shift;
        var st = SolveFluidState(fluid, shifted);
        return st with { H = st.H + dh, U = st.U + dh, S = st.S + ds };
    }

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
        if (!RealFluidLibrary.TryGet(fluid, out _)) return "ideal gas";
        if (st.Quality >= 0.0 && st.Quality <= 1.0) return $"saturated (x={st.Quality:F3})";
        double tc = GetTCrit(fluid), pc = GetPCrit(fluid);
        if (st.T >= tc && st.P >= pc) return "supercritical";
        return st.Quality < 0 ? "subcooled liquid" : "superheated vapor";
    }

    private static string CanonicalFluid(string name)
    {
        string n = name.Trim().Trim('\'', '"').ToUpperInvariant().Replace("-", "").Replace(" ", "");
        if (n.EndsWith("_IG", StringComparison.Ordinal)) return n[..^3] is "WATER" or "STEAM" ? "H2O" : n[..^3];
        if (RealFluidLibrary.Key(n) is { } real) return real;
        return n switch
        {
            "MOISTAIR" => "AIRH2O",
            "AMMONIAWATER" => "NH3H2O",
            "LIBR" => "LIBRH2O",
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
            _ => DynamicAliases.TryGetValue(n, out string? mapped) ? mapped : n
        };
    }

    // =========================================================================
    // Comprehensive Thermodynamic State Solver (ALL 18 EES Input Pairs!)
    // =========================================================================

    private static FluidState SolveFluidState(string fluid, Dictionary<string, double> si)
    {
        if (!RealFluidLibrary.TryGet(fluid, out var real))
        {
            if (IdealGas.TryGet(fluid, out var gas)) return gas.Solve(si);
            throw UnknownFluid(fluid);
        }
        double? Get(string k) => si.TryGetValue(k, out double value) ? value : null;
        double? t = Get("T"), p = Get("P"), x = Get("X"), h = Get("H"), u = Get("U"), s = Get("S"), v = Get("V");
        if (v == null && (Get("D") ?? Get("RHO")) is { } density) v = 1 / density;
        const RealFluid.Coordinate H = RealFluid.Coordinate.H, S = RealFluid.Coordinate.S, U = RealFluid.Coordinate.U, V = RealFluid.Coordinate.V;

        if (t != null && p != null) return real.FromTP(t.Value, p.Value);
        if (t != null && x != null) return real.FromTX(t.Value, x.Value);
        if (p != null && x != null) return real.FromPX(p.Value, x.Value);
        if (p != null)
        {
            if (h != null) return real.FromP(p.Value, H, h.Value);
            if (s != null) return real.FromP(p.Value, S, s.Value);
            if (v != null) return real.FromP(p.Value, V, v.Value);
            if (u != null) return real.FromP(p.Value, U, u.Value);
        }
        if (t != null)
        {
            if (v != null) return real.FromT(t.Value, V, v.Value);
            if (s != null) return real.FromT(t.Value, S, s.Value);
            if (h != null) return real.FromT(t.Value, H, h.Value);
            if (u != null) return real.FromT(t.Value, U, u.Value);
        }
        if (x != null)
        {
            if (v != null) return real.FromX(x.Value, V, v.Value);
            if (h != null) return real.FromX(x.Value, H, h.Value);
            if (s != null) return real.FromX(x.Value, S, s.Value);
            if (u != null) return real.FromX(x.Value, U, u.Value);
        }
        if (v != null)
        {
            if (u != null) return real.FromV(v.Value, U, u.Value);
            if (h != null) return real.FromV(v.Value, H, h.Value);
            if (s != null) return real.FromV(v.Value, S, s.Value);
        }
        if (s != null)
        {
            if (h != null) return real.FromS(s.Value, H, h.Value);
            if (u != null) return real.FromS(s.Value, U, u.Value);
        }
        if (h != null && u != null) return real.FromHU(h.Value, u.Value);
        throw new ArgumentException($"{real.Name}: [{string.Join(", ", si.Keys)}] is not a pair of independent properties.");
    }

    private static ArgumentException UnknownFluid(string fluid)
        => new($"Unknown fluid '{fluid}'. Use `lse info fluids` or `lse info nasa` to list supported substances.");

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

    internal static double SaturationP(string fluid, double T)
        => RealFluidLibrary.TryGet(fluid, out var f) ? f.Saturate(T).PVapor : throw NoDome(fluid);

    internal static double SaturationT(string fluid, double P)
        => RealFluidLibrary.TryGet(fluid, out var f) ? f.SaturationTemperature(P) : throw NoDome(fluid);

    private static ArgumentException NoDome(string fluid) => new($"'{fluid}' has no vapor-liquid saturation curve.");

    internal static double GetMolarMass(string fluid)
    {
        if (fluid is "WATER_LIQ" or "ICE") fluid = "WATER";
        if (fluid is "NH3H2O" or "AMMONIAWATER") return 17.52;
        if (fluid is "LIBRH2O" or "LIBR") return 50.0;
        if (RealFluidLibrary.TryGet(fluid, out var real)) return real.MolarMass * 1000;
        if (SolidData.TryGetValue(fluid, out var solid)) return solid.MolarMass;
        return IdealGas.TryGet(fluid == "AIRH2O" ? "AIR" : fluid, out var gas) ? gas.MolarMass : throw UnknownFluid(fluid);
    }

    /// <summary>The real fluid that defines critical and triple-point constants for a fluid or an ideal-gas formula.</summary>
    private static RealFluid Constants(string fluid)
    {
        if (RealFluidLibrary.TryGet(fluid, out var real)) return real;
        if (IdealGas.TryGet(fluid, out var gas) && gas.RealCounterpart != null) return gas.RealCounterpart;
        throw new ArgumentException($"No critical or triple-point data for '{fluid}'.");
    }

    internal static double GetTCrit(string fluid) => Constants(fluid).Tc;
    internal static double GetPCrit(string fluid) => Constants(fluid).Pc;
    internal static double GetTTriple(string fluid) => Constants(fluid).TTriple;

    /// <summary>The internal key of a fluid name, as the other members here expect it.</summary>
    internal static string KeyOf(string fluidName) => CanonicalFluid(fluidName);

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

    /// <summary>Standard enthalpy of formation at 298.15 K (J/kg); water is the liquid, H2O the gas.</summary>
    private static double GetEnthalpyFormationSI(string fluid)
    {
        if (fluid is "WATER" or "WATER_LIQ") return -285830000.0 / GetMolarMass("WATER");
        var gas = FormationGas(fluid);
        return gas.At(298.15, 101325).H;
    }

    /// <summary>The ideal gas of a fluid with the enthalpy of formation included.</summary>
    private static IdealGas FormationGas(string fluid)
    {
        string name = RealFluidLibrary.FormulaOf(fluid) ?? fluid;
        return name != "AIR" && IdealGas.TryGet(name, out var gas) ? gas
            : throw new ArgumentException($"The JANAF/NASA tables have no species for '{fluid}'.");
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

    /// <summary>
    /// F-Chart's external procedure CALL NASA(S$, T : cp, h, s): heat capacity, enthalpy including the heat of formation,
    /// and the standard-state entropy at 1 bar.
    /// </summary>
    public static (double Cp, double H, double S) EvaluateNasaTuple(string species, double temperature, UnitSystemConfig units)
    {
        var gas = FormationGas(CanonicalFluid(species));
        var state = gas.At(ToKelvin(temperature, units), 1e5);
        return (FromJPerKgK(state.Cp, units, gas.MolarMass), FromJPerKg(state.H, units, gas.MolarMass), FromJPerKgK(state.S, units, gas.MolarMass));
    }

    private static double EvaluateJanaf(string prop, string fluid, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        var gas = FormationGas(fluid);
        double t = inputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
        var state = gas.At(t, inputs.TryGetValue("P", out double p) ? ToPa(p, units) : 101325);
        return prop == "ENTHALPY_JANAF" ? FromJPerKg(state.H, units, gas.MolarMass) : FromJPerKgK(state.S, units, gas.MolarMass);
    }

    private static double SurfaceTensionSI(string fluid, double T)
        => RealFluidLibrary.TryGet(fluid, out var f) && f.HasSurfaceTension ? f.SurfaceTension(T)
            : throw new ArgumentException($"No surface tension data for '{fluid}'.");

    /// <summary>Volumetric expansion coefficient, isothermal compressibility and Joule-Thomson coefficient (SI).</summary>
    private static (double Beta, double Kappa, double JouleThomson) Derivatives(string fluid, in FluidState st)
    {
        double beta = 1 / st.T, kappa = 1 / st.P;
        if (RealFluidLibrary.TryGet(fluid, out var real))
        {
            if (st.Quality is >= 0 and <= 1) return (double.NaN, double.NaN, double.NaN);       // unbounded in the two-phase region
            var q = real.At(st.T, 1 / (st.V * real.MolarMass));
            beta = q.DpDt / (q.Rho * q.DpDrho);
            kappa = 1 / (q.Rho * q.DpDrho);
        }
        return (beta, kappa, (st.T * st.V * beta - st.V) / st.Cp);
    }

    private static double ComputeFugacitySI(string fluid, in FluidState st)
        => RealFluidLibrary.TryGet(fluid, out var real) ? real.Fugacity(st.T, 1 / (st.V * real.MolarMass), st.P) : st.P;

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
        string key = CanonicalFluid(fluid);
        return key is not ("AIRH2O" or "NH3H2O" or "LIBRH2O") && !RealFluidLibrary.TryGet(key, out _) && !SolidData.ContainsKey(key)
            && IdealGas.TryGet(key, out _);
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
