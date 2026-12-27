// LibreSolvE.Core/Properties/NasaCeaDatabase.cs
// Clean-room parser and evaluator for NASA Glenn CEA 9-coefficient thermochemical polynomials
// (NASA RP-1311 / NASA TP-2002-211556, US Government Public Domain, https://github.com/nasa/cea).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

public readonly record struct NasaPolyInterval(
    double TLow, double THigh,
    double A1, double A2, double A3, double A4, double A5, double A6, double A7,
    double B1, double B2);

public sealed record NasaSpecies(
    string Name,
    double MolarMass,
    double Hf298JPerMol,
    NasaPolyInterval[] Intervals);

/// <summary>
/// Embedded NASA Glenn CEA thermochemical database (2,041 species, 200 K - 20,000 K).
/// Evaluates Cp, H (including enthalpy of formation), S (with pressure term), and G
/// using exact NASA-9 polynomials (McBride, Zehe &amp; Gordon, NASA/TP-2002-211556).
/// </summary>
public static class NasaCeaDatabase
{
    /// <summary>The gas constant the NASA-9 coefficients were fitted with (McBride 2002); it reproduces the tabulated Hf298.</summary>
    private const double RUniversal = 8.314510;     // J/(mol*K)
    private const double PStd = 100000.0; // 1 bar standard pressure in NASA CEA

    private static readonly Lazy<Dictionary<string, NasaSpecies>> LazySpecies = new(LoadEmbeddedDatabase);

    private static readonly Dictionary<string, string> SpeciesAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C"] = "C(gr)",
        ["Carbon"] = "C(gr)",
        ["Graphite"] = "C(gr)",
        ["CO2_ig"] = "CO2",
        ["H2O_ig"] = "H2O",
        ["Steam"] = "H2O",
        ["Water"] = "H2O",
        ["Water_ig"] = "H2O",
        ["Air"] = "Air",
        ["Methane"] = "CH4",
        ["Ethane"] = "C2H6",
        ["Propane"] = "C3H8",
        ["Butane"] = "C4H10,n-butane",
        ["C4H10"] = "C4H10,n-butane",
        ["Isobutane"] = "C4H10,isobutane",
        ["Pentane"] = "C5H12,n-pentane",
        ["C5H12"] = "C5H12,n-pentane",
        ["Hexane"] = "C6H14,n-hexane",
        ["C6H14"] = "C6H14,n-hexane",
        ["Heptane"] = "C7H16,n-heptane",
        ["C7H16"] = "C7H16,n-heptane",
        ["Octane"] = "C8H18,isooctane",
        ["C8H18"] = "C8H18,isooctane",
        ["Isooctane"] = "C8H18,isooctane",
        ["Ethylene"] = "C2H4",
        ["Acetylene"] = "C2H2,acetylene",
        ["C2H2"] = "C2H2,acetylene",
        ["Propylene"] = "C3H6,propylene",
        ["C3H6"] = "C3H6,propylene",
        ["Benzene"] = "C6H6",
        ["Methanol"] = "CH3OH",
        ["Ethanol"] = "C2H5OH",
        ["Ammonia"] = "NH3",
        ["Hydrogen"] = "H2",
        ["Oxygen"] = "O2",
        ["Nitrogen"] = "N2",
        ["Helium"] = "He",
        ["Argon"] = "Ar",
        ["Neon"] = "Ne",
        ["Krypton"] = "Kr",
        ["Xenon"] = "Xe",
        ["SulfurDioxide"] = "SO2",
        ["HydrogenSulfide"] = "H2S",
        ["NitricOxide"] = "NO",
        ["NitrogenDioxide"] = "NO2",
        ["NitrousOxide"] = "N2O",
        ["CarbonMonoxide"] = "CO",
        ["CarbonDioxide"] = "CO2",
        ["Ozone"] = "O3"
    };

    public static int SpeciesCount => LazySpecies.Value.Count;

    public static IReadOnlyCollection<string> SpeciesNames => LazySpecies.Value.Keys;

    public static IEnumerable<string> SearchSpecies(string query, int limit = 50)
    {
        if (string.IsNullOrWhiteSpace(query))
            return LazySpecies.Value.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Take(limit);
        string q = query.Trim();
        return LazySpecies.Value.Keys
            .Where(k => k.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(k => k.Length)
            .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Take(limit);
    }

    public static bool TryGetSpecies(string rawName, out NasaSpecies species)
    {
        var db = LazySpecies.Value;
        string name = (rawName ?? "").Trim().Trim('\'', '"');
        if (db.TryGetValue(name, out species!)) return true;
        if (SpeciesAliases.TryGetValue(name, out string? mapped) && db.TryGetValue(mapped, out species!)) return true;

        // Try stripped suffix _ig or space/dash normalization
        if (name.EndsWith("_ig", StringComparison.OrdinalIgnoreCase))
        {
            string trimmed = name[..^3];
            if (db.TryGetValue(trimmed, out species!)) return true;
            if (SpeciesAliases.TryGetValue(trimmed, out mapped) && db.TryGetValue(mapped, out species!)) return true;
        }
        string compact = name.Replace(" ", "");
        if (db.TryGetValue(compact, out species!)) return true;

        species = null!;
        return false;
    }

    /// <summary>
    /// Evaluate NASA-9 molar Cp [J/(mol*K)], H [J/mol] (absolute including Hf298),
    /// and S0 [J/(mol*K)] at 1 bar standard pressure.
    /// </summary>
    public static (double CpMol, double HMol, double S0Mol) EvaluateMolarSI(NasaSpecies sp, double tKelvin)
    {
        var iv = SelectInterval(sp.Intervals, tKelvin);
        double T = Math.Clamp(tKelvin, Math.Max(50.0, iv.TLow * 0.5), iv.THigh * 1.5);
        double invT = 1.0 / T;
        double invT2 = invT * invT;
        double T2 = T * T;
        double T3 = T2 * T;
        double T4 = T3 * T;
        double lnT = Math.Log(T);

        double cpOverR = iv.A1 * invT2 + iv.A2 * invT + iv.A3 + iv.A4 * T + iv.A5 * T2 + iv.A6 * T3 + iv.A7 * T4;
        double hOverRT = -iv.A1 * invT2 + iv.A2 * lnT * invT + iv.A3
                         + iv.A4 * T / 2.0 + iv.A5 * T2 / 3.0 + iv.A6 * T3 / 4.0 + iv.A7 * T4 / 5.0
                         + iv.B1 * invT;
        double sOverR = -iv.A1 * invT2 / 2.0 - iv.A2 * invT + iv.A3 * lnT
                        + iv.A4 * T + iv.A5 * T2 / 2.0 + iv.A6 * T3 / 3.0 + iv.A7 * T4 / 4.0
                        + iv.B2;

        return (
            Math.Max(1e-3, cpOverR * RUniversal),
            hOverRT * RUniversal * T,
            sOverR * RUniversal
        );
    }

    /// <summary>
    /// Evaluate NASA-9 species in the active UnitSystem (J/kg or kJ/kg or kJ/kmol or Btu/lbm, etc.).
    /// </summary>
    public static bool TryEvaluate(
        string speciesName,
        double tInUnits,
        double? pInUnits,
        UnitSystemConfig units,
        out double cp,
        out double h,
        out double s,
        out double molarMass)
    {
        if (!TryGetSpecies(speciesName, out var sp))
        {
            cp = h = s = molarMass = 0.0;
            return false;
        }

        double tK = ThermophysicalProperties.ToKelvin(tInUnits, units);
        var (cpMol, hMol, s0Mol) = EvaluateMolarSI(sp, tK);
        double sMol = s0Mol;
        if (pInUnits.HasValue)
        {
            double pPa = Math.Max(1.0, ThermophysicalProperties.ToPa(pInUnits.Value, units));
            // Condensed phases (cr), (L), (gr), (s) do not get ideal-gas pressure entropy term
            bool isCondensed = sp.Name.Contains('(') &&
                (sp.Name.EndsWith("(gr)", StringComparison.OrdinalIgnoreCase) ||
                 sp.Name.EndsWith("(L)", StringComparison.OrdinalIgnoreCase) ||
                 sp.Name.EndsWith("(cr)", StringComparison.OrdinalIgnoreCase) ||
                 sp.Name.EndsWith("(s)", StringComparison.OrdinalIgnoreCase) ||
                 sp.Name.Contains("(a)", StringComparison.OrdinalIgnoreCase) ||
                 sp.Name.Contains("(b)", StringComparison.OrdinalIgnoreCase));
            if (!isCondensed)
                sMol -= RUniversal * Math.Log(pPa / PStd);
        }

        // Convert J/mol and J/(mol*K) -> J/kg and J/(kg*K), then to active UnitSystem
        double mm = sp.MolarMass > 0 ? sp.MolarMass : 28.97; // g/mol == kg/kmol
        double cpJkgK = (cpMol * 1000.0) / mm;
        double hJkg = (hMol * 1000.0) / mm;
        double sJkgK = (sMol * 1000.0) / mm;

        cp = ThermophysicalProperties.FromJPerKgK(cpJkgK, units, mm);
        h = ThermophysicalProperties.FromJPerKg(hJkg, units, mm);
        s = ThermophysicalProperties.FromJPerKgK(sJkgK, units, mm);
        molarMass = mm;
        return true;
    }

    private static NasaPolyInterval SelectInterval(NasaPolyInterval[] intervals, double T)
    {
        if (intervals.Length == 1) return intervals[0];
        for (int i = 0; i < intervals.Length; i++)
        {
            if (T >= intervals[i].TLow && T <= intervals[i].THigh)
                return intervals[i];
        }
        return T < intervals[0].TLow ? intervals[0] : intervals[^1];
    }

    private static Dictionary<string, NasaSpecies> LoadEmbeddedDatabase()
    {
        var map = new Dictionary<string, NasaSpecies>(2200, StringComparer.OrdinalIgnoreCase);
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("nasa_cea.tsv.gz", StringComparison.OrdinalIgnoreCase));
        if (resName == null) return map;

        using var raw = asm.GetManifestResourceStream(resName);
        if (raw == null) return map;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var sr = new StreamReader(gz);

        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            if (cols.Length < 4) continue;

            string name = cols[0].Trim();
            if (!double.TryParse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double mw)) continue;
            if (!double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double hf)) hf = 0.0;

            var ivParts = cols[3].Split(';', StringSplitOptions.RemoveEmptyEntries);
            var intervals = new List<NasaPolyInterval>(ivParts.Length);
            foreach (var ivStr in ivParts)
            {
                var nums = ivStr.Split(',');
                if (nums.Length < 11) continue;
                intervals.Add(new NasaPolyInterval(
                    ParseD(nums[0]), ParseD(nums[1]),
                    ParseD(nums[2]), ParseD(nums[3]), ParseD(nums[4]), ParseD(nums[5]),
                    ParseD(nums[6]), ParseD(nums[7]), ParseD(nums[8]),
                    ParseD(nums[9]), ParseD(nums[10])));
            }
            if (intervals.Count == 0) continue;
            intervals.Sort((a, b) => a.TLow.CompareTo(b.TLow));
            map[name] = new NasaSpecies(name, mw, hf, intervals.ToArray());
        }
        return map;
    }

    private static double ParseD(string s)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0.0;
}
