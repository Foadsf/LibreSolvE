using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace LibreSolvE.Core.Properties;

/// <summary>Every fluid with a Helmholtz equation of state, by name. Fluids are built on first use.</summary>
internal static class RealFluidLibrary
{
    private static readonly Dictionary<string, Lazy<RealFluid>> ByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> KeyOfAlias = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> KeyByFormula = new(StringComparer.Ordinal);

    /// <summary>Primary names in the library's own spelling.</summary>
    public static IReadOnlyList<string> Names { get; }

    /// <summary>
    /// EES takes a chemical formula as the ideal gas and a spelled-out name as the real fluid ("N2" against "Nitrogen"),
    /// so these are never aliases of a real fluid.
    /// </summary>
    internal static readonly HashSet<string> IdealGasFormulas = new(StringComparer.OrdinalIgnoreCase)
    {
        "Air", "Ar", "He", "Ne", "Kr", "Xe", "H2", "D2", "N2", "O2", "F2", "Cl2", "CO", "CO2", "H2O", "NO", "NO2", "N2O", "SO2", "SO3", "H2S", "NH3", "HCl",
        "CH4", "C2H2", "C2H4", "C2H6", "C3H6", "C3H8", "C4H8", "C4H10", "C5H12", "C6H6", "C6H14", "C7H16", "C8H18", "CH3OH", "C2H5OH", "COS"
    };

    /// <summary>Names EES or LibreSolvE models use that the library spells differently.</summary>
    private static readonly Dictionary<string, string> ExtraAliases = new()
    {
        ["STEAM"] = "WATER", ["STEAM_IAPWS"] = "WATER", ["STEAM_NBS"] = "WATER", ["CARBONDIOXIDE_HA"] = "CARBONDIOXIDE",
        ["AMMONIA_MH"] = "AMMONIA", ["PROPANE_MH"] = "NPROPANE", ["R1234ZE"] = "R1234ZE(E)", ["R1233ZD"] = "R1233ZD(E)", ["R143M"] = "HFE143M",
        ["DEUTERIUMOXIDE"] = "HEAVYWATER", ["ISOBUTENE"] = "ISOBUTENE", ["BUTENE"] = "1BUTENE", ["PROPENE"] = "PROPYLENE", ["R1224YD(Z)"] = "R1224YDZ",
        ["HFO1336MZZ(Z)"] = "R1336MZZ(Z)", ["HFO1336MZZ(E)"] = "R1336MZZ(E)", ["R717_MH"] = "AMMONIA"
    };

    private static readonly FluidReference IdealAt25C = new(FluidReference.Kind.IdealGas, 298.15, 101.325);
    private static readonly FluidReference GasAt25C = new(FluidReference.Kind.Gas, 298.15, 101.325);

    /// <summary>EES's documented default reference states where they differ from IIR (200 kJ/kg, 1 kJ/kg-K at 0 °C).</summary>
    private static readonly Dictionary<string, FluidReference> DefaultReferences = Build();

    private static Dictionary<string, FluidReference> Build()
    {
        var map = new Dictionary<string, FluidReference>();
        void Set(FluidReference r, params string[] names) { foreach (var n in names) map[n] = r; }
        Set(FluidReference.Published, "WATER", "HEAVYWATER", "NITROGEN", "CARBONMONOXIDE", "XENON", "KRYPTON", "ORTHOHYDROGEN", "AIR_HA", "NUNDECANE");
        Set(FluidReference.Ashrae, "R134A", "R11", "R12", "R13", "R114", "R141B");
        Set(FluidReference.NormalBoiling, "TOLUENE", "CYCLOHEXANE", "DEUTERIUM", "HELIUM", "1BUTENE", "ISOBUTENE", "CIS2BUTENE", "TRANS2BUTENE",
            "CYCLOPENTANE", "D4", "D5", "MM", "MDM", "MD2M", "DIETHYLETHER", "DIMETHYLCARBONATE", "DIMETHYLETHER", "ETHYLBENZENE",
            "MXYLENE", "OXYLENE", "PXYLENE", "HYDROGENCHLORIDE");
        Set(IdealAt25C, "CARBONDIOXIDE", "OXYGEN", "ETHANE", "ETHYLENE", "FLUORINE", "PROPYLENE", "METHANE");
        Set(GasAt25C, "NEON", "NDODECANE", "NHEPTANE", "NHEXANE", "NOCTANE", "NPENTANE");
        Set(new(FluidReference.Kind.IdealGas, 298.15, 100), "HYDROGENSULFIDE");
        Set(new(FluidReference.Kind.IdealGas, 273.15, 101.325), "METHANOL");
        Set(new(FluidReference.Kind.IdealGas, 353.21635, 101.325), "BENZENE");
        Set(new(FluidReference.Kind.Gas, 298.15, 191.1325), "ARGON");
        Set(new(FluidReference.Kind.Gas, 298.15, 1), "ISOPENTANE");
        Set(new(FluidReference.Kind.Gas, 273.15, 1), "R116");
        Set(new(FluidReference.Kind.Gas, 273.15, 101.325), "SULFURHEXAFLUORIDE");
        Set(new(FluidReference.Kind.Gas, 298.15, 101.325, 3932, 53.37), "HYDROGEN");
        Set(new(FluidReference.Kind.Gas, 298.15, 101.325, 4426, 56.70), "PARAHYDROGEN");
        Set(new(FluidReference.Kind.SaturatedLiquidAtT, 173.15, H: 142.5, S: 1.784), "R14");
        Set(new(FluidReference.Kind.SaturatedLiquidAtT, 273.15, H: 65.569, S: 0.71486), "NITROUSOXIDE");
        return map;
    }

    static RealFluidLibrary()
    {
        var asm = Assembly.GetExecutingAssembly();
        JsonElement.ArrayEnumerator Read(string file)
        {
            string resource = asm.GetManifestResourceNames().Single(n => n.EndsWith(file, StringComparison.Ordinal));
            using var gz = new GZipStream(asm.GetManifestResourceStream(resource)!, CompressionMode.Decompress);
            return JsonDocument.Parse(gz).RootElement.GetProperty("fluids").EnumerateArray();
        }
        var fluids = Read("helmholtz_fluids.json.gz").Concat(Read("refrigerant_blends.json.gz")).ToList();
        var names = new List<string>();
        foreach (var e in fluids)
        {
            string name = e.GetProperty("name").GetString()!, key = KeyFromName(name);
            names.Add(name == "Air" ? "Air_ha" : name);
            ByKey[key] = new(() => new RealFluid(e, DefaultReferences.GetValueOrDefault(key)));
        }
        foreach (var e in fluids)
        {
            string key = KeyFromName(e.GetProperty("name").GetString()!);
            KeyByFormula.TryAdd(key == "AIR_HA" ? "AIR" : key, key);
            foreach (var alias in e.GetProperty("aliases").EnumerateArray())
            {
                string raw = alias.GetString()!, a = Normalize(raw);
                if (IdealGasFormulas.Contains(raw)) KeyByFormula.TryAdd(a, key);
                else if (!ByKey.ContainsKey(a)) KeyOfAlias.TryAdd(a, key);
            }
        }
        foreach (var (alias, key) in ExtraAliases)
            if (ByKey.ContainsKey(key)) KeyOfAlias[alias] = key;
        Names = names;
    }

    /// <summary>The chemical formula ("CO2") of a library key ("CARBONDIOXIDE"), where EES has an ideal gas for it.</summary>
    public static string? FormulaOf(string key) => IdealGasFormulas.FirstOrDefault(f => KeyByFormula.GetValueOrDefault(Normalize(f)) == key);

    /// <summary>"Air" alone means the ideal gas in EES; the real mixture is Air_ha.</summary>
    private static string KeyFromName(string name) => name == "Air" ? "AIR_HA" : Normalize(name);

    /// <summary>The real fluid behind a chemical formula ("N2" → "NITROGEN"), or null.</summary>
    public static string? KeyOfFormula(string formula) => KeyByFormula.GetValueOrDefault(Normalize(formula));

    private static string Normalize(string name)
        => name.Trim().Trim('\'', '"').ToUpperInvariant().Replace("-", "").Replace(" ", "");

    /// <summary>True for a name that reads like arithmetic or a function call unless it is known as a fluid: n-Octane, cis-2-Butene, R1234ze(E).</summary>
    public static bool IsCompoundName(string text) => text.AsSpan().IndexOfAny('-', '(') > 0 && char.IsAsciiLetterOrDigit(text[0]) && Key(text) != null;

    /// <summary>The library key for a fluid name, or null when it has no equation of state (ideal gases included).</summary>
    public static string? Key(string name)
    {
        string n = Normalize(name);
        if (IdealGasFormulas.Contains(n)) return null;
        return ByKey.ContainsKey(n) ? n : KeyOfAlias.GetValueOrDefault(n);
    }

    public static bool TryGet(string key, out RealFluid fluid)
    {
        if (ByKey.TryGetValue(key, out var lazy)) { fluid = lazy.Value; return true; }
        fluid = null!;
        return false;
    }

    /// <summary>
    /// The state behind a $Reference identifier. EES falls back to the default when a reference does not exist for a fluid.
    /// </summary>
    public static FluidReference? Reference(RealFluid fluid, string id) => id.ToUpperInvariant() switch
    {
        "IIR" when fluid.Tc > 273.15 => FluidReference.Iir,
        "ASH" when fluid.Tc > 233.15 => FluidReference.Ashrae,
        "NBP" when fluid.Pc > 101325 => FluidReference.NormalBoiling,
        _ => null
    };
}
