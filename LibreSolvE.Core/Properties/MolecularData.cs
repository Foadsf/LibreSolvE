namespace LibreSolvE.Core.Properties;

/// <summary>Dipole moments and Lennard-Jones parameters of molecules.</summary>
internal static class MolecularData
{
    /// <summary>
    /// Measured dipole moments in debye: the NIST Computational Chemistry Comparison and Benchmark Database, and for those it lacks
    /// Muller et al. (n-butane, R114, R125, xylenes) and Poling et al., The Properties of Gases and Liquids (R22).
    /// </summary>
    private static readonly Dictionary<string, double> Measured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WATER"] = 1.85, ["AMMONIA"] = 1.47, ["METHANOL"] = 1.70, ["ETHANOL"] = 1.69, ["ACETONE"] = 2.88, ["CARBONMONOXIDE"] = 0.11, ["HYDROGENSULFIDE"] = 0.97, ["SULFURDIOXIDE"] = 1.63,
        ["NITROUSOXIDE"] = 0.17, ["HYDROGENCHLORIDE"] = 1.08, ["CARBONYLSULFIDE"] = 0.71, ["PROPANE"] = 0.08, ["BUTANE"] = 0, ["ISOBUTANE"] = 0.13, ["PROPYLENE"] = 0.36, ["1-BUTENE"] = 0.36, ["ISOBUTENE"] = 0.50,
        ["CIS-2-BUTENE"] = 0.26, ["TOLUENE"] = 0.33, ["ETHYLBENZENE"] = 0.59, ["O-XYLENE"] = 0.63, ["M-XYLENE"] = 0.30, ["DIMETHYLETHER"] = 1.30, ["DIETHYLETHER"] = 1.15, ["ETHYLENEOXIDE"] = 1.89,
        ["R11"] = 0.45, ["R12"] = 0.51, ["R13"] = 0.50, ["R13B1"] = 0.64, ["R22"] = 1.4, ["R23"] = 1.65, ["R32"] = 1.97, ["R40"] = 1.87, ["R41"] = 1.85, ["R114"] = 0.56, ["R115"] = 0.52, ["R125"] = 1.54,
        ["R142B"] = 2.14, ["R143A"] = 2.32, ["R152A"] = 2.27, ["R161"] = 1.96
    };

    /// <summary>Molecules whose symmetry leaves no dipole moment.</summary>
    private static readonly string[] Symmetric =
    {
        "HELIUM", "NEON", "ARGON", "KRYPTON", "XENON", "HYDROGEN", "PARAHYDROGEN", "ORTHOHYDROGEN", "DEUTERIUM", "NITROGEN", "OXYGEN", "FLUORINE", "CHLORINE", "CARBONDIOXIDE", "METHANE", "ETHANE", "ETHYLENE",
        "BENZENE", "CYCLOHEXANE", "NEOPENTANE", "R14", "R116", "SULFURHEXAFLUORIDE", "P-XYLENE", "TRANS-2-BUTENE"
    };

    private static readonly Dictionary<string, double> ByCode = Build();
    /// <summary>EES's names of ideal gases, which are chemical formulas.</summary>
    private static readonly Dictionary<string, string> Formulas = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CH4"] = "METHANE", ["C2H2"] = "ACETYLENE", ["C2H4"] = "ETHYLENE", ["C2H6"] = "ETHANE", ["C3H8"] = "PROPANE", ["C4H10"] = "BUTANE", ["C5H12"] = "PENTANE", ["C6H14"] = "HEXANE", ["C8H18"] = "OCTANE", ["CO"] = "CARBONMONOXIDE",
        ["CO2"] = "CARBONDIOXIDE", ["H2"] = "HYDROGEN", ["H2O"] = "WATER", ["N2"] = "NITROGEN", ["O2"] = "OXYGEN", ["SO2"] = "SULFURDIOXIDE", ["NH3"] = "AMMONIA", ["AR"] = "ARGON", ["CH3OH"] = "METHANOL", ["C2H5OH"] = "ETHANOL", ["HE"] = "HELIUM",
        ["N2O"] = "NITROUSOXIDE", ["H2S"] = "HYDROGENSULFIDE", ["HCL"] = "HYDROGENCHLORIDE"
    };
    private static string Named(string name) => Formulas.GetValueOrDefault(name.Trim(), name);
    private static string Code(string name) => RealFluidLibrary.TryGet(name, out var f) ? f.Name.ToUpperInvariant() : name.Replace("-", "").ToUpperInvariant();
    private static Dictionary<string, double> Build()
    {
        var all = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Symmetric) all[Code(name)] = 0;
        foreach (var (name, value) in Measured) all[Code(name)] = value;
        return all;
    }

    public static double? Dipole(string fluid) => ByCode.TryGetValue(Code(Named(fluid)), out double debye) ? debye : null;

    /// <summary>
    /// The length in m and the energy divided by Boltzmann's constant in K: those of the fluid's viscosity correlation, or else from the
    /// critical point (Bird, Stewart and Lightfoot: 0.841 V_c^(1/3) and 0.77 T_c).
    /// </summary>
    public static (double Sigma, double Energy, bool Estimated)? LennardJones(string fluid)
        => !RealFluidLibrary.TryGet(Named(fluid), out var f) ? null
            : f.LennardJones is { } known ? (known.Sigma, known.Energy, false)
            : (0.841e-10 * Math.Cbrt(1e6 / f.RhoC), 0.77 * f.Tc, true);
}
