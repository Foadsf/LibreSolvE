// LibreSolvE.Core/Properties/ThermophysicalProperties.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.IO;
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
/// EES's property functions. Real fluids use Helmholtz equations of state (IAPWS-95 for water), ideal gases the NASA Glenn
/// polynomials, AirH2O the ASHRAE formulation, liquids and brines correlations. Any pair of independent properties gives the state.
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
        "MolarMass", "MolarMass_Soln", "T_crit", "P_crit", "V_crit", "T_triple", "P_triple", "T_nbp", "NormalBoilingPt", "FreezingPt", "AcentricFactor",
        "Enthalpy_formation", "Enthalpy_JANAF", "Entropy_JANAF",
        "HigherHeatingValue", "HHV", "LowerHeatingValue", "LHV",
        // Solids
        "Debye_T", "Dipole", "ek_LJ", "sigma_LJ", "IntK", "Electrical_Resistivity", "HenryConstant_Water", "LinearExpCoef", "TotalThermalExp", "YoungsModulus", "PoissonsRatio", "UltimateStress", "YieldStress", "ElectricalResistivity",
        // Psychrometrics
        "HumRat", "RelHum", "DewPoint", "WetBulb"
    };

    public static bool IsPropertyFunction(string name) => PropertyFunctionNames.Contains(name);

    private static readonly Dictionary<string, string> DynamicAliases = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> FluidCatalogBacking = new()
    {
        ["Water / Steam (IAPWS-95)"] = new[] { "Water", "Steam", "Steam_IAPWS", "Steam_NBS", "H2O" },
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
        ["Molten salts and oils (approximate data)"] = new[]
        {
            "Water_liq", "Engine_Oil_10W", "Engine_Oil_20W", "Therminol_55", "Therminol_LT", "Dowtherm_G", "Marlotherm_SH", "Fluorinert_FC72",
            "SolarSalt", "HITEC_Salt", "FLiNaK"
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
        string given = fluidName.Trim().Trim('\'', '"').ToUpperInvariant();
        if (given.Length <= 2 && IncompressibleLibrary.TryGet(given, out var abbreviated, out _) && abbreviated.IsSolution) return "brine";       // PG is EES's brine, PropyleneGlycol the pure fluid
        if (!RealFluidLibrary.TryGet(fluid, out _) && IncompressibleLibrary.TryGet(fluid, out var liquid, out _)) return liquid.IsSolution ? "brine" : "incompressible";
        if (SolidData.ContainsKey(fluid)) return "incompressible";
        if (RealFluidLibrary.TryGet(fluid, out _) || UserFluids.TryGet(fluid, out _)) return "real";
        return fluid is "NH3H2O" or "LIBRH2O" ? "mixture" : IdealGas.TryGet(fluid, out _) ? "ideal" : throw UnknownFluid(fluidName);
    }

    /// <summary>EES's IsIdealGas: 1 for an ideal gas, 0 for a real fluid, -1 for a solid or incompressible liquid, -2 for a brine.</summary>
    public static double IdealGasCode(string fluidName) => GetFluidTypeString(fluidName) switch { "ideal" or "psychrometric" => 1, "brine" => -2, "incompressible" => -1, _ => 0 };

    public static string EvaluatePhaseString(
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string fluid = CanonicalFluid(fluidName);
        if (fluid == "AIRH2O") return "moist air";
        if (IncompressibleLibrary.TryGet(fluid, out _, out _) && !RealFluidLibrary.TryGet(fluid, out _)) return "incompressible liquid";
        if (SolidData.TryGetValue(fluid, out var s)) return s.IsLiquid ? "incompressible liquid" : "incompressible solid";
        if (!IsReal(fluid) && IdealGas.TryGet(fluid, out var gas))
            return gas.Name.Contains('(') ? "condensed phase (NASA CEA)" : "ideal gas";

        var si = ConvertInputsToSI(fluid, namedInputs, units);
        var state = SolveFluidState(fluid, si);
        if (!IsReal(fluid)) return "ideal gas";
        if (state.Quality is >= 0 and <= 1) return "saturated";
        return state.T >= GetTCrit(fluid) ? "supercritical" : state.Quality < 0 || state.P > GetPCrit(fluid) ? "liquid" : "superheated";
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

        SolidData.TryGetValue(fluid, out var sol);
        var known = LiquidFor(fluidName, fluid, namedInputs, out double fraction);
        if (sol != null || known != null)
        {
            var state = known != null ? StateOf(known, RequiredTemperature(known.Name, namedInputs, units), fraction) : StateOf(fluid, sol!, RequiredTemperature(fluid, namedInputs, units));
            bool isLiquid = known != null || sol!.IsLiquid;
            var (tK, rho, cp, k, mu, expansion, h, s, molarMass) = state;
            return new PropertySnapshot(
                fluidName, isLiquid ? "Incompressible Liquid" : "Solid",
                isLiquid ? "incompressible liquid" : "solid",
                FromKelvin(tK, units), namedInputs.TryGetValue("P", out double pVal) ? pVal : FromPa(101325.0, units),
                FromM3PerKg(1.0 / rho, units, molarMass), FromKgPerM3(rho, units, molarMass),
                FromJPerKg(h, units, molarMass), FromJPerKg(h, units, molarMass),
                FromJPerKgK(s, units, molarMass), FromJPerKgK(cp, units, molarMass), FromJPerKgK(cp, units, molarMass),
                -100.0, 0.0, 0.0, 1.0, mu, mu / rho, k, k / (rho * cp), mu > 0 ? cp * mu / k : 0.0, 0.0, expansion, 0.0);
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
        string cat = fluid == "WATER" ? "Water / Steam (IAPWS-95)" : isReal ? "Real fluid (Helmholtz equation of state)" : UserFluids.TryGet(fluid, out _) ? "Real fluid (Martin-Hou equation, user file)" : "Ideal gas (NASA Glenn)";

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

    /// <summary>A property in the user's units. Transport and derivative properties come from every model in SI and are converted here.</summary>
    public static double Evaluate(
        string propertyName,
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units,
        Analysis.LookupTableStore? tables = null)
    {
        double value = FromTables(propertyName, fluidName, namedInputs, units, tables) ?? EvaluateCore(propertyName, fluidName, namedInputs, units);
        return FromSI(propertyName.Trim().ToUpperInvariant(), value, units);
    }

    /// <summary>The property of a solid or an incompressible liquid from the tables of the user library, if they have it.</summary>
    private static double? FromTables(string propertyName, string fluidName, Dictionary<string, double> inputs, UnitSystemConfig units, Analysis.LookupTableStore? tables)
    {
        if (tables?.Fallback == null || inputs.ContainsKey("C") || inputs.Keys.Any(k => !k.Equals("T", StringComparison.OrdinalIgnoreCase) && !k.Equals("P", StringComparison.OrdinalIgnoreCase))) return null;
        string fluid = CanonicalFluid(fluidName ?? "");
        if (fluid is "AIRH2O" or "NH3H2O" or "LIBRH2O" || IsReal(fluid)) return null;
        if (IncompressibleTables.Find(fluidName!, tables) is not { } table) return null;
        string prop = propertyName.Trim().ToUpperInvariant() switch { "SPECHEAT" => "CP", "HHV" => "HIGHERHEATINGVALUE", "LHV" => "LOWERHEATINGVALUE", "ELECTRICAL_RESISTIVITY" => "ELECTRICALRESISTIVITY", var p => p };
        if (IncompressibleTables.Evaluate(prop, table, inputs.TryGetValue("T", out double t) ? ToKelvin(t, units) : null, inputs.TryGetValue("P", out double pressure) ? ToPa(pressure, units) : null) is not { } si) return null;
        double MolarMass() => units.MassBasis != "molar" ? 1 : IncompressibleTables.Evaluate("MOLARMASS", table, null, null) ?? throw new NotSupportedException($"The molar mass of {fluidName} is not known.");
        return prop switch
        {
            "FREEZINGPT" or "NORMALBOILINGPT" or "T_NBP" or "T_CRIT" => FromKelvin(si, units),
            "DEBYE_T" => units.IsSI ? si : 1.8 * si,
            "P_CRIT" or "P_SAT" => FromPa(si, units),
            "DENSITY" => FromKgPerM3(si, units, MolarMass()),
            "VOLUME" => FromM3PerKg(si, units, MolarMass()),
            "CP" or "CV" or "ENTROPY" => FromJPerKgK(si, units, MolarMass()),
            "ENTHALPY" or "INTENERGY" or "ENTHALPY_FUSION" or "ENTHALPY_VAPORIZATION" or "ENTHALPY_FORMATION" or "HIGHERHEATINGVALUE" or "LOWERHEATINGVALUE" => FromJPerKg(si, units, MolarMass()),
            _ => si
        };
    }

    private static double FromSI(string property, double value, UnitSystemConfig units)
    {
        const double foot = 0.3048, pound = 0.45359237, btu = 1055.05585262;
        double pressureUnit = ToPa(1, units);
        if (property == "ISOTHERMALCOMPRESS") return value * pressureUnit;                       // 1/kPa, 1/psia
        if (property == "JOULETHOMSON") return value * pressureUnit * (units.IsSI ? 1 : 1.8);    // K/kPa, F/psia
        if (units.IsSI) return value;
        return property switch
        {
            "VISCOSITY" => value * 3600 * foot / pound,                                          // lb_m/ft-hr
            "CONDUCTIVITY" => value * 3600 * foot / (1.8 * btu),                                 // Btu/hr-ft-F
            "KINEMATICVISCOSITY" or "THERMALDIFFUSIVITY" => value * 3600 / (foot * foot),        // ft^2/hr
            "SOUNDSPEED" => value / foot,                                                        // ft/s
            "SURFACETENSION" => value * foot / 4.4482216152605,                                  // lb_f/ft
            "VOLEXPCOEF" or "LINEAREXPCOEF" => value / 1.8,                                      // 1/F
            "YOUNGSMODULUS" => value * 145.0377377,                                              // GPa to ksi
            "ULTIMATESTRESS" or "YIELDSTRESS" => value * 0.1450377377,                           // MPa to ksi
            "INTK" => value * 3600 * foot / btu,                                                 // Btu/hr-ft
            "ELECTRICALRESISTIVITY" or "ELECTRICAL_RESISTIVITY" => value / foot,                                             // ohm-ft
            _ => value
        };
    }

    private static double EvaluateCore(
        string propertyName,
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string prop = propertyName.Trim().ToUpperInvariant();
        if (prop == "SPECHEAT") prop = "CP";
        if (prop == "ELECTRICAL_RESISTIVITY") prop = "ELECTRICALRESISTIVITY";
        if (prop == "HHV") prop = "HIGHERHEATINGVALUE";
        if (prop == "LHV") prop = "LOWERHEATINGVALUE";

        string rawFluidTrim = (fluidName ?? "").Trim().Trim('\'', '"');
        string fluid = CanonicalFluid(rawFluidTrim);

        if (LiquidFor(rawFluidTrim, fluid, namedInputs, out double fraction) is { } liquid)
        {
            if (prop == "FREEZINGPT") return FromKelvin(liquid.FreezingPoint(fraction), units);
            if (prop is "MOLARMASS" or "MOLARMASS_SOLN") return liquid.MolarMass(fraction) is > 0 and var m ? m : throw new NotSupportedException($"The molar mass of {liquid.Name} is not known.");
            if (prop is "NORMALBOILINGPT" or "T_NBP" or "T_CRIT" or "P_CRIT" or "V_CRIT" or "ENTHALPY_FORMATION" or "HIGHERHEATINGVALUE" or "LOWERHEATINGVALUE" or "ENTHALPY_FUSION")
                throw new NotSupportedException($"{propertyName} is not known for {liquid.Name}.");
            return EvaluateCondensed(prop, StateOf(liquid, RequiredTemperature(liquid.Name, namedInputs, units), fraction), units);
        }

        if (prop == "HENRYCONSTANT_WATER") return FromPa(HenryConstant(fluid, RequiredTemperature("Henry's law", namedInputs, units)), units);
        if (prop == "DIPOLE" && MolecularData.Dipole(fluid) is { } debye) return debye;
        if (prop is "EK_LJ" or "SIGMA_LJ" && MolecularData.LennardJones(fluid) is { } molecule)
        {
            if (molecule.Estimated) PropertyNotes.Add($"{fluidName}: the Lennard-Jones parameters are estimated from the critical point.");
            return prop == "EK_LJ" ? units.IsSI ? molecule.Energy : 1.8 * molecule.Energy : units.IsSI ? molecule.Sigma : molecule.Sigma / 0.3048;
        }
        if (prop is "DIPOLE" or "DEBYE_T" or "INTK" or "EK_LJ" or "SIGMA_LJ")
            throw new NotSupportedException($"LSE has no {propertyName} data for {fluidName}. EES keeps it in the tables of its Incompressible library; {UserlibLoader.Hint}");
        double mm = GetMolarMass(fluid);

        // Constant fluid metadata & thermochemical properties (no state args required)
        if (prop == "MOLARMASS") return mm;
        if (prop == "T_CRIT") return FromKelvin(GetTCrit(fluid), units);
        if (prop == "P_CRIT") return FromPa(GetPCrit(fluid), units);
        if (prop == "V_CRIT") return FromM3PerKg(UserFluids.TryGet(fluid, out var u) ? u.Vc : 1 / (Constants(fluid).RhoC * Constants(fluid).MolarMass), units, mm);
        if (prop == "T_TRIPLE") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "P_TRIPLE") return FromPa(Constants(fluid).PTriple, units);
        if (prop is "T_NBP" or "NORMALBOILINGPT") return FromKelvin(SaturationT(fluid, 101325), units);
        if (prop == "FREEZINGPT") return FromKelvin(GetTTriple(fluid), units);
        if (prop == "ACENTRICFACTOR") return UserFluids.TryGet(fluid, out var user) ? user.Acentric : Constants(fluid).Acentric;
        if (prop == "ENTHALPY_FUSION") return FromJPerKg(GetEnthalpyFusionSI(fluid), units, mm);
        bool asGas = fluid.Contains(',') || rawFluidTrim.EndsWith("_ig", StringComparison.OrdinalIgnoreCase);
        if (prop == "ENTHALPY_FORMATION") return FromJPerKg(GetEnthalpyFormationSI(fluid, asGas), units, mm);
        if (prop == "HIGHERHEATINGVALUE") return FromJPerKg(GetHeatingValueSI(fluid, asGas, higher: true), units, mm);
        if (prop == "LOWERHEATINGVALUE") return FromJPerKg(GetHeatingValueSI(fluid, asGas, higher: false), units, mm);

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
            return EvaluateCondensed(prop, StateOf(fluid, solid, RequiredTemperature(fluid, namedInputs, units)), units);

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
            FluidState Saturated(double x) => UserFluids.TryGet(fluid, out var own) ? own.Solve(new Dictionary<string, double> { ["T"] = t, ["X"] = x }) : Constants(fluid).FromTX(t, x);
            return FromJPerKg(Saturated(1).H - Saturated(0).H, units, mm);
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

        NoteTransport(prop, fluid);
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
            "ISENTROPICEXPONENT" => state.SoundSpeed * state.SoundSpeed * rho / state.P,      // -(v/P)(dP/dv)_s; cp/cv only for an ideal gas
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
        => RealFluidLibrary.TryGet(fluid, out var real) ? real.TransportOf(st)     // callers disclose estimates with NoteTransport
            : UserFluids.TryGet(fluid, out var user) ? (user.Transport(st, viscosity: true), user.Transport(st, viscosity: false))
            : IdealGas.TryGet(fluid, out var gas) ? gas.TransportAt(st.T) : throw UnknownFluid(fluid);

    /// <summary>Tells the user when a transport property comes from corresponding states instead of a fitted correlation.</summary>
    private static void NoteTransport(string property, string fluid)
    {
        if (!RealFluidLibrary.TryGet(fluid, out var real)) return;
        if (real.Transport.ViscosityEstimated && property is "VISCOSITY" or "KINEMATICVISCOSITY" or "PRANDTL")
            PropertyNotes.Add($"{fluid}: the viscosity is an estimate by corresponding states; no fitted correlation is available.");
        if (real.Transport.ConductivityEstimated && property is "CONDUCTIVITY" or "THERMALDIFFUSIVITY" or "PRANDTL")
            PropertyNotes.Add($"{fluid}: the conductivity is an estimate by corresponding states; no fitted correlation is available.");
    }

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

    /// <summary>True for a fluid with a liquid and a vapour, from the library or from a file of the user.</summary>
    private static bool IsReal(string fluid) => RealFluidLibrary.TryGet(fluid, out _) || UserFluids.TryGet(fluid, out _);

    private static string ClassifyPhase(string fluid, FluidState st)
    {
        if (!IsReal(fluid)) return "ideal gas";
        if (st.Quality >= 0.0 && st.Quality <= 1.0) return $"saturated (x={st.Quality:F3})";
        double tc = GetTCrit(fluid), pc = GetPCrit(fluid);
        if (st.T >= tc && st.P >= pc) return "supercritical";
        return st.Quality < 0 ? "subcooled liquid" : "superheated vapor";
    }

    internal static string CanonicalFluid(string name)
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
            "SOLARSALT" or "MOLTENSALT" => "SOLARSALT",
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
            "OIL" => "ENGINEOIL",
            "GLYCEROL" => "GLYCERIN",
            "SODIUM" or "NA" => "LIQUIDSODIUM",
            "HG" => "MERCURY",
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
            if (UserFluids.TryGet(fluid, out var user)) return user.Solve(si);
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
        => new(UserFluids.Failure(fluid) ?? $"Unknown fluid '{fluid}'. Use `lse info fluids` or `lse info nasa` to list supported substances.");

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
        => RealFluidLibrary.TryGet(fluid, out var f) ? f.Saturate(T).PVapor : UserFluids.TryGet(fluid, out var u) ? u.PressureOfSaturation(T) : throw NoDome(fluid);

    internal static double SaturationT(string fluid, double P)
        => RealFluidLibrary.TryGet(fluid, out var f) ? f.SaturationTemperature(P) : UserFluids.TryGet(fluid, out var u) ? u.TemperatureOfSaturation(P) : throw NoDome(fluid);

    private static ArgumentException NoDome(string fluid) => new($"'{fluid}' has no vapor-liquid saturation curve.");

    internal static double GetMolarMass(string fluid)
    {
        if (fluid is "WATER_LIQ" or "ICE") fluid = "WATER";
        if (fluid is "NH3H2O" or "AMMONIAWATER") return 17.52;
        if (fluid is "LIBRH2O" or "LIBR") return 50.0;
        if (RealFluidLibrary.TryGet(fluid, out var real)) return real.MolarMass * 1000;
        if (UserFluids.TryGet(fluid, out var user)) return user.MolarMass;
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

    internal static double GetTCrit(string fluid) => UserFluids.TryGet(fluid, out var u) ? u.Tc : Constants(fluid).Tc;
    internal static double GetPCrit(string fluid) => UserFluids.TryGet(fluid, out var u) ? u.Pc : Constants(fluid).Pc;
    internal static double GetTTriple(string fluid) => Constants(fluid).TTriple;

    /// <summary>The internal key of a fluid name, as the other members here expect it.</summary>
    internal static string KeyOf(string fluidName) => CanonicalFluid(fluidName);

    /// <summary>Heat of fusion at the melting point in kJ/mol (CRC Handbook of Chemistry and Physics) and the molar mass.</summary>
    private static readonly Dictionary<string, (double Heat, double MolarMass)> Fusion = new()
    {
        ["WATER"] = (6.009, 18.01527), ["ICE"] = (6.009, 18.01527), ["WATER_LIQ"] = (6.009, 18.01527), ["AMMONIA"] = (5.66, 17.0305), ["CO2"] = (9.02, 44.0098),
        ["NITROGEN"] = (0.71, 28.0134), ["OXYGEN"] = (0.44, 31.9988), ["ARGON"] = (1.18, 39.948), ["METHANE"] = (0.94, 16.0428), ["COPPER"] = (13.26, 63.546),
        ["ALUMINUM"] = (10.789, 26.98154), ["IRON"] = (13.81, 55.845), ["MERCURY"] = (2.29, 200.59), ["LIQUIDSODIUM"] = (2.60, 22.98977), ["SODIUM"] = (2.60, 22.98977),
        ["LEAD"] = (4.77, 207.2), ["ZINC"] = (7.32, 65.38), ["SILVER"] = (11.28, 107.868), ["GOLD"] = (12.72, 196.967), ["NICKEL"] = (17.04, 58.693)
    };

    private static double GetEnthalpyFusionSI(string fluid) => Fusion.TryGetValue(fluid, out var f) ? f.Heat * 1e6 / f.MolarMass
        : throw new ArgumentException($"The heat of fusion of '{fluid}' is not known.");

    /// <summary>Heat of formation in kJ/mol of the substances that are liquid at 25 °C and 1 atm (CRC Handbook).</summary>
    private static readonly Dictionary<string, double> LiquidFormation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["H2O"] = -285.83, ["CH3OH"] = -239.2, ["C2H5OH"] = -277.6, ["C6H6"] = 49.1, ["C7H8"] = 12.4, ["C6H14,n-hexane"] = -198.7, ["C7H16,n-heptane"] = -224.2,
        ["C8H18,n-octane"] = -250.1, ["C8H18,isooctane"] = -259.2, ["C10H22,n-decane"] = -300.9
    };

    /// <summary>Standard enthalpy of formation at 25 °C in J/kg, as in EES of the phase the substance has at 25 °C and 1 atm; a NASA species named with its isomer, or a name with _ig, is a gas.</summary>
    private static double GetEnthalpyFormationSI(string fluid, bool asGas)
    {
        var gas = FormationGas(fluid);
        return !asGas && LiquidFormation.TryGetValue(gas.Name, out double liquid) ? liquid * 1e6 / gas.MolarMass : gas.At(298.15, 101325).H;
    }

    /// <summary>A, B and C of Henry's constant for gases in water (IAPWS guideline G7-04, 2004).</summary>
    private static readonly Dictionary<string, (double A, double B, double C)> Henry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["He"] = (-3.52839, 7.12983, 4.47770), ["Ne"] = (-3.18301, 5.31448, 5.43774), ["Ar"] = (-8.40954, 4.29587, 10.52779), ["Kr"] = (-8.97358, 3.61508, 11.29963), ["Xe"] = (-14.21635, 4.00041, 15.60999),
        ["H2"] = (-4.73284, 6.08954, 6.06066), ["N2"] = (-9.67578, 4.72162, 11.70585), ["O2"] = (-9.44833, 4.43822, 11.42005), ["CO"] = (-10.52862, 5.13259, 12.01421), ["CO2"] = (-8.55445, 4.01195, 9.52345),
        ["H2S"] = (-4.51499, 5.23538, 4.42126), ["CH4"] = (-10.44708, 4.66491, 12.12986), ["C2H6"] = (-19.67563, 4.51222, 20.62567), ["SF6"] = (-16.56118, 2.15289, 20.35440)
    };

    /// <summary>Partial pressure over mole fraction (Pa) of a gas dissolved in water.</summary>
    private static double HenryConstant(string fluid, double t)
    {
        if (!Henry.TryGetValue(RealFluidLibrary.FormulaOf(fluid) ?? fluid, out var c)) throw new NotSupportedException($"Henry's constant in water is known for {string.Join(", ", Henry.Keys)}, not for {fluid}.");
        double tr = t / 647.096, tau = 1 - tr;
        return SaturationP("WATER", t) * Math.Exp(c.A / tr + c.B * Math.Pow(tau, 0.355) / tr + c.C * Math.Pow(tr, -0.41) * Math.Exp(tau));
    }

    /// <summary>The ideal gas of a fluid with the enthalpy of formation included.</summary>
    private static IdealGas FormationGas(string fluid)
    {
        string name = RealFluidLibrary.FormulaOf(fluid) ?? fluid;
        return name != "AIR" && IdealGas.TryGet(name, out var gas) ? gas
            : throw new ArgumentException($"The JANAF/NASA tables have no species for '{fluid}'.");
    }

    /// <summary>
    /// Heating value in J/kg of a fuel of C, H, O and N in its natural phase at 25 °C, from the heats of formation of the fuel, CO2 and water
    /// (liquid for the higher, vapour for the lower value).
    /// </summary>
    private static double GetHeatingValueSI(string fluid, bool asGas, bool higher)
    {
        var gas = FormationGas(fluid);
        string formula = gas.Name.Split(',')[0];
        var atoms = new Dictionary<string, int> { ["C"] = 0, ["H"] = 0, ["O"] = 0, ["N"] = 0 };
        var parts = System.Text.RegularExpressions.Regex.Matches(formula, "([A-Z][a-z]?)([0-9]*)");
        if (parts.Sum(p => p.Length) != formula.Length || parts.Any(p => !atoms.ContainsKey(p.Groups[1].Value)))
            throw new ArgumentException($"The heating value is only defined for fuels of C, H, O and N, not for '{gas.Name}'.");
        foreach (System.Text.RegularExpressions.Match p in parts) atoms[p.Groups[1].Value] += p.Groups[2].Length == 0 ? 1 : int.Parse(p.Groups[2].Value);
        double heat = GetEnthalpyFormationSI(fluid, asGas) * gas.MolarMass / 1e6 + 393.51 * atoms["C"] + (higher ? 285.83 : 241.826) * atoms["H"] / 2;       // kJ/mol
        if (atoms["C"] + atoms["H"] == 0 || heat < 1) throw new ArgumentException($"'{gas.Name}' is not a fuel.");
        return heat * 1e6 / gas.MolarMass;
    }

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
    {
        if (!IsReal(fluid)) throw new ArgumentException($"No surface tension data for '{fluid}'.");
        if (RealFluidLibrary.TryGet(fluid == "ORTHOHYDROGEN" ? "HYDROGEN" : fluid, out var f) && f.HasSurfaceTension) return f.SurfaceTension(T);
        PropertyNotes.Add($"{fluid}: the surface tension is an estimate by corresponding states (Brock and Bird); no measured data are available.");
        return EstimatedSurfaceTension(GetTCrit(fluid), GetPCrit(fluid), SaturationT(fluid, 101325), T);
    }

    /// <summary>Brock and Bird (A.I.Ch.E. Journal 1:174, 1955) with Miller's relation for the critical parameter; N/m.</summary>
    internal static double EstimatedSurfaceTension(double tc, double pc, double boiling, double t)
    {
        double bar = pc / 1e5, br = boiling / tc, q = 0.1196 * (1 + br * Math.Log(bar / 1.01325) / (1 - br)) - 0.279;
        return t >= tc ? 0 : 1e-3 * Math.Pow(bar, 2.0 / 3) * Math.Cbrt(tc) * q * Math.Pow(1 - t / tc, 11.0 / 9);
    }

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
        else if (UserFluids.TryGet(fluid, out var user))
        {
            if (st.Quality is >= 0 and <= 1) return (double.NaN, double.NaN, double.NaN);
            double dt = 1e-4 * st.T, dp = 1e-4 * st.P;
            double V(double t, double p) => user.Solve(new Dictionary<string, double> { ["T"] = t, ["P"] = p }).V;
            beta = (V(st.T + dt, st.P) - V(st.T - dt, st.P)) / (2 * dt * st.V);
            kappa = -(V(st.T, st.P + dp) - V(st.T, st.P - dp)) / (2 * dp * st.V);
        }
        return (beta, kappa, (st.T * st.V * beta - st.V) / st.Cp);
    }

    private static double ComputeFugacitySI(string fluid, in FluidState st)
        => RealFluidLibrary.TryGet(fluid, out var real) ? real.Fugacity(st.T, 1 / (st.V * real.MolarMass), st.P) : st.P;

    // =========================================================================
    // 4. Psychrometrics (AirH2O - ASHRAE Hyland-Wexler / Magnus + inverse pairs)
    // =========================================================================
    private static double EvaluatePsychrometrics(string prop, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        const double mm = 28.9659;
        if (!inputs.TryGetValue("P", out double p)) throw new ArgumentException("AirH2O needs the pressure P and two more properties.");
        var si = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in inputs)
            si[key] = key.ToUpperInvariant() switch
            {
                "T" or "D" or "B" => ToKelvin(value, units),
                "H" or "U" => ToJPerKg(value, units, mm),
                "S" => ToJPerKgK(value, units, mm),
                "V" => ToM3PerKg(value, units, mm),
                _ => value
            };
        var air = new MoistAir(ToPa(p, units), units.IsSI);
        var st = air.Solve(si);
        return prop switch
        {
            "TEMPERATURE" => FromKelvin(st.T, units),
            "PRESSURE" => FromPa(st.P, units),
            "HUMRAT" => st.W,
            "RELHUM" => st.RelativeHumidity,
            "DEWPOINT" => FromKelvin(air.DewPoint(st), units),
            "WETBULB" => FromKelvin(air.WetBulb(st), units),
            "ENTHALPY" => FromJPerKg(st.H, units, mm),
            "INTENERGY" => FromJPerKg(st.U, units, mm),
            "ENTROPY" => FromJPerKgK(st.S, units, mm),
            "CP" => FromJPerKgK(st.Cp, units, mm),
            "VOLUME" => FromM3PerKg(st.V, units, mm),
            "DENSITY" => FromKgPerM3(st.Density, units, mm),
            "VISCOSITY" => MoistAir.TransportOf(st).Viscosity,
            "CONDUCTIVITY" => MoistAir.TransportOf(st).Conductivity,
            "PRANDTL" => MoistAir.TransportOf(st) is var (mu, k) ? st.Cp / (1 + st.W) * mu / k : double.NaN,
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
        return key is not ("AIRH2O" or "NH3H2O" or "LIBRH2O") && !RealFluidLibrary.TryGet(key, out _) && !SolidData.ContainsKey(key) && !IncompressibleLibrary.TryGet(key, out _, out _)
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
        ["SOLARSALT"]     = new(true,  91.4,   2090.0, -0.636, 1443.0,  0.172, 0.443,  0.0002, 4.50e-3, 1500.0, 3.40e-4),
        ["HITEC_SALT"]    = new(true,  82.5,   1980.0, -0.73,  1560.0,  0.0,   0.480,  0.0002, 3.20e-3, 1400.0, 3.70e-4),
        ["FLINAK"]        = new(true,  41.3,   2020.0, -0.73,  1884.0,  0.0,   0.920,  0.0005, 2.90e-3, 1800.0, 3.60e-4),
        ["THERMINOL_55"]  = new(true,  320.0,  872.0,  -0.66,  1920.0,  3.60,  0.128, -0.0001, 2.90e-2, 3400.0, 7.60e-4),
        ["THERMINOL_LT"]  = new(true,  134.0,  867.0,  -0.84,  1810.0,  3.10,  0.122, -0.0002, 9.20e-4, 1100.0, 9.80e-4),
        ["DOWTHERM_G"]    = new(true,  246.0,  1105.0, -0.78,  1570.0,  2.90,  0.125, -0.0001, 1.35e-2, 2700.0, 7.20e-4),
        ["MARLOTHERM_SH"] = new(true,  272.0,  1044.0, -0.69,  1550.0,  3.40,  0.131, -0.0001, 4.10e-2, 3800.0, 6.80e-4),
        ["FLUORINERT_FC72"]=new(true,  338.0,  1680.0, -2.60,  1050.0,  1.50,  0.057, -0.0001, 6.40e-4, 1100.0, 1.56e-3),
        ["ENGINE_OIL_10W"]= new(true,  340.0,  878.0,  -0.60,  1920.0,  4.00,  0.144, -0.0001, 1.80e-1, 4600.0, 7.00e-4),
        ["ENGINE_OIL_20W"]= new(true,  360.0,  886.0,  -0.60,  1900.0,  4.10,  0.145, -0.0001, 3.20e-1, 5000.0, 7.00e-4),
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

    /// <summary>Properties of a solid or an incompressible liquid in SI units.</summary>
    private readonly record struct CondensedState(double T, double Rho, double Cp, double K, double Mu, double Beta, double H, double S, double MolarMass);

    /// <summary>
    /// H(298.15 K) - H(0 K) in kJ/mol and S(298.15 K) in J/mol-K of the metallic elements (CODATA Key Values for Thermodynamics, JANAF tables):
    /// EES counts the energy and entropy of a metal from 0 K.
    /// </summary>
    private static readonly Dictionary<string, (double H, double S)> Absolute = new()
    {
        ["COPPER"] = (5.004, 33.15), ["ALUMINUM"] = (4.540, 28.30), ["SILVER"] = (5.745, 42.55), ["LEAD"] = (6.870, 64.80), ["ZINC"] = (5.657, 41.63), ["MAGNESIUM"] = (4.998, 32.67),
        ["SILICON"] = (3.217, 18.81), ["TITANIUM"] = (4.824, 30.72), ["IRON"] = (4.489, 27.28), ["TUNGSTEN"] = (4.973, 32.64), ["NICKEL"] = (4.787, 29.87)
    };

    /// <summary>True for solids whose energy and entropy count from 0 K, as in EES.</summary>
    internal static bool HasAbsoluteEnergy(string name) => Absolute.ContainsKey(CanonicalFluid(name));

    private static double RequiredTemperature(string name, Dictionary<string, double> inputs, UnitSystemConfig units)
        => inputs.TryGetValue("T", out double t) ? ToKelvin(t, units) : throw new ArgumentException($"The properties of {name} need a temperature (T=...).");

    private static CondensedState StateOf(string name, SolidLiquidModel s, double T)
    {
        PropertyNotes.Add($"{name}: approximate data, a value at 25 °C with a linear temperature dependence.");
        var (h, entropy) = Absolute.TryGetValue(name, out var at25) ? (at25.H * 1e6 / s.MolarMass - s.EnthalpyAt(298.15), at25.S * 1e3 / s.MolarMass - s.EntropyAt(298.15)) : (0, 0);
        return new(T, s.DensityAt(T), s.CpAt(T), s.ConductivityAt(T), s.ViscosityAt(T), s.Beta, h + s.EnthalpyAt(T), entropy + s.EntropyAt(T), s.MolarMass);
    }

    private static CondensedState StateOf(IncompressibleLibrary.Liquid l, double T, double x)
    {
        if (T < l.TMin - 0.01 || T > l.TMax + 0.01) PropertyNotes.Add($"{l.Name}: {T - 273.15:F1} °C is outside the range of the data, {l.TMin - 273.15:F0} to {l.TMax - 273.15:F0} °C.");
        else if (l.Freezing != null && T < l.FreezingPoint(x)) PropertyNotes.Add($"{l.Name}: {T - 273.15:F1} °C is below the freezing point, {l.FreezingPoint(x) - 273.15:F1} °C.");
        double Try(Func<double> f) { try { return f(); } catch (NotSupportedException) { return double.NaN; } }
        return new(T, l.Density(T, x), l.HeatCapacity(T, x), Try(() => l.Conductivity(T, x)), Try(() => l.Viscosity(T, x)), l.Expansion(T, x),
            l.Integral(T, x, overT: false), l.Integral(T, x, overT: true), l.MolarMass(x));
    }

    /// <summary>The brine or heat-transfer liquid a name stands for. EES takes the concentration as C, in per cent by mass.</summary>
    private static IncompressibleLibrary.Liquid? LiquidFor(string name, string canonical, Dictionary<string, double> inputs, out double fraction)
    {
        fraction = 0;
        bool concentration = inputs.TryGetValue("C", out double c);
        if (!concentration && RealFluidLibrary.TryGet(canonical, out _)) return null;
        if (!IncompressibleLibrary.TryGet(name, out var liquid, out var named) && !IncompressibleLibrary.TryGet(canonical, out liquid, out named)) return null;
        if (!liquid.IsSolution) return liquid;
        if (named == null && !concentration) throw new ArgumentException($"The properties of {liquid.Name} need the concentration in per cent by mass (C=...).");
        fraction = concentration ? c / 100 : named!.Value;
        if (fraction < liquid.XMin - 1e-6 || fraction > liquid.XMax + 1e-6)
            PropertyNotes.Add($"{liquid.Name}: a concentration of {100 * fraction:F1} % is outside the range of the data, {100 * liquid.XMin:F0} to {100 * liquid.XMax:F0} %.");
        fraction = Math.Clamp(fraction, liquid.XMin, liquid.XMax);
        return liquid;
    }

    private static double EvaluateCondensed(string prop, CondensedState s, UnitSystemConfig units)
    {
        double Known(double value) => double.IsFinite(value) ? value : throw new NotSupportedException($"{prop} is not known for this liquid.");
        return prop switch
        {
            "DENSITY" => FromKgPerM3(s.Rho, units, s.MolarMass),
            "VOLUME" => FromM3PerKg(1.0 / s.Rho, units, s.MolarMass),
            "CP" or "CV" => FromJPerKgK(s.Cp, units, s.MolarMass),
            "CONDUCTIVITY" => Known(s.K),
            "THERMALDIFFUSIVITY" => Known(s.K / (s.Rho * s.Cp)),
            "VISCOSITY" => Known(s.Mu),
            "KINEMATICVISCOSITY" => Known(s.Mu / s.Rho),
            "PRANDTL" => Known(s.Cp * s.Mu / s.K),
            "VOLEXPCOEF" => s.Beta,
            "ENTHALPY" or "INTENERGY" => FromJPerKg(s.H, units, s.MolarMass),
            "ENTROPY" => FromJPerKgK(s.S, units, s.MolarMass),
            "LINEAREXPCOEF" => Known(s.Beta) / 3,
            "TOTALTHERMALEXP" or "YOUNGSMODULUS" or "POISSONSRATIO" or "ULTIMATESTRESS" or "YIELDSTRESS" or "ELECTRICALRESISTIVITY" =>
                throw new NotSupportedException($"LSE has no {prop} data. EES keeps it in the tables of its Incompressible library; {UserlibLoader.Hint}"),
            _ => throw new NotSupportedException($"{prop} is not known for solids and incompressible liquids.")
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
