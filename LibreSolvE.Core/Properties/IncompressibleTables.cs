using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Properties of solids and incompressible liquids from the tables of an EES installation (Userlib/EES_System/Incompressible), when
/// the user library has them. Such a table has the temperature in K in column T, one column per property in SI units with kJ, and
/// constants of the substance in the columns ConstantID or ColumnID and Constants. EES interpolates linearly.
/// </summary>
internal static class IncompressibleTables
{
    private static readonly Dictionary<string, string> Columns = new()
    {
        ["CONDUCTIVITY"] = "k", ["VISCOSITY"] = "mu", ["VOLEXPCOEF"] = "beta", ["SURFACETENSION"] = "sigma", ["TOTALTHERMALEXP"] = @"DELTAL\L_293",
        ["YOUNGSMODULUS"] = "E", ["POISSONSRATIO"] = "Nu", ["ULTIMATESTRESS"] = "Su", ["YIELDSTRESS"] = "Sy", ["ELECTRICALRESISTIVITY"] = "rho_e", ["EMISSIVITY"] = "epsilon", ["INTK"] = "IntK"
    };

    private static readonly Dictionary<string, string[]> Constants = new()
    {
        ["MOLARMASS"] = new[] { "MolarMass" }, ["FREEZINGPT"] = new[] { "FreezingPt" }, ["NORMALBOILINGPT"] = new[] { "NormalBoilingPt", "Normal Boiling Pt" }, ["T_NBP"] = new[] { "NormalBoilingPt", "Normal Boiling Pt" },
        ["DEBYE_T"] = new[] { "Theta_D", "Debye_T" }, ["DIPOLE"] = new[] { "diPole" }, ["T_CRIT"] = new[] { "T_c" }, ["P_CRIT"] = new[] { "P_c" }, ["ACENTRICFACTOR"] = new[] { "acentricFactor" }, ["ENTHALPY_FUSION"] = new[] { "DELTAh_fusion" },
        ["ENTHALPY_FORMATION"] = new[] { "enthalpy_formation" }, ["HIGHERHEATINGVALUE"] = new[] { "HHV" }, ["LOWERHEATINGVALUE"] = new[] { "LHV" }
    };

    /// <summary>The table of a substance, or null when the user library has none.</summary>
    public static LookupTable? Find(string substance, LookupTableStore? tables)
    {
        if (tables?.Fallback is not { } library) return null;
        string name = substance.Trim().Trim('\'', '"');
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        var table = library(name) ?? (name.EndsWith("_liquid", StringComparison.OrdinalIgnoreCase) ? library(name[..^7]) : null);
        return table != null && Column(table, "T") >= 0 && (Column(table, "IntK") >= 0 || Column(table, "epsilon") >= 0) ? table : null;
    }

    /// <summary>The value in SI units (J, K, Pa; moduli in GPa and stresses in MPa); null when the table does not have the property.</summary>
    public static double? Evaluate(string property, LookupTable table, double? temperature, double? pressure)
    {
        if (Constants.TryGetValue(property, out var names))
        {
            double value = Constant(table, names);
            if (!double.IsFinite(value)) return null;
            return property switch
            {
                "P_CRIT" or "ENTHALPY_FUSION" => 1e3 * value,
                "ENTHALPY_FORMATION" or "HIGHERHEATINGVALUE" or "LOWERHEATINGVALUE" => 1e3 * value / Constant(table, Constants["MOLARMASS"]),      // kJ/kmol
                _ => value
            };
        }
        double At(string column) => Interpolate(table, column, temperature ?? throw new ArgumentException($"The properties of {table.Name} need a temperature (T=...)."));
        double result = property switch
        {
            "DENSITY" => At("rho"),
            "VOLUME" => 1 / At("rho"),
            "CP" or "CV" => 1e3 * At("c"),
            "INTENERGY" => 1e3 * At("u"),
            "ENTHALPY" => 1e3 * At("u") + (pressure is { } p ? p / At("rho") : 0),
            "ENTROPY" => 1e3 * At("s"),
            "KINEMATICVISCOSITY" => At("mu") / At("rho"),
            "THERMALDIFFUSIVITY" => At("k") / (At("rho") * 1e3 * At("c")),
            "PRANDTL" => 1e3 * At("c") * At("mu") / At("k"),
            "LINEAREXPCOEF" => At("beta") / 3,
            "P_SAT" => 1e3 * At("Pv"),
            "ENTHALPY_VAPORIZATION" => 1e3 * At("DELTAh_vap"),
            _ => Columns.TryGetValue(property, out string? column) ? At(column) : double.NaN
        };
        return double.IsFinite(result) ? result : null;
    }

    private static int Column(LookupTable table, string name) => table.Columns.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static double Constant(LookupTable table, string[] names)
    {
        int id = Column(table, "ConstantID") is >= 0 and var c ? c : Column(table, "ColumnID"), value = Column(table, "Constants");
        if (id < 0 || value < 0) return double.NaN;
        for (int row = 0; row < table.Rows.Count; row++)
            if (table.Text.TryGetValue((row, id), out string? text) && names.Contains(text.Trim(), StringComparer.OrdinalIgnoreCase)) return table.Rows[row][value];
        return double.NaN;
    }

    /// <summary>Linear interpolation over the rows that have a value; NaN when there is none. The ends hold outside the data, with a note.</summary>
    private static double Interpolate(LookupTable table, string column, double t)
    {
        int x = Column(table, "T"), y = Column(table, column);
        if (y < 0) return double.NaN;
        var rows = table.Rows.Where(r => double.IsFinite(r[x]) && double.IsFinite(r[y])).ToList();
        if (rows.Count == 0) return double.NaN;
        if (t < rows[0][x] - 0.01 || t > rows[^1][x] + 0.01)
            PropertyNotes.Add($"{table.Name}: {t - 273.15:F1} °C is outside the range of the data for {column}, {rows[0][x] - 273.15:F0} to {rows[^1][x] - 273.15:F0} °C.");
        if (t <= rows[0][x]) return rows[0][y];
        int i = rows.FindIndex(r => r[x] >= t);
        if (i < 0) return rows[^1][y];
        return rows[i - 1][y] + (rows[i][y] - rows[i - 1][y]) * (t - rows[i - 1][x]) / (rows[i][x] - rows[i - 1][x]);
    }
}
