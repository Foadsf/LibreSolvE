// LibreSolvE.Core/Properties/ExpandedPropertyCatalogs.cs
// Clean-room loaders for:
//   1. 137 CoolProp Real Fluids (MIT License, https://github.com/CoolProp/CoolProp)
//   2. 112 CoolProp Incompressible Oils, Brines & Secondary Fluids (MIT License)
//   3. 140+ Engineering Solids, Alloys, Ceramics, Polymers, Insulations, Woods & Building Materials
//      (compiled from NIST, Incropera & DeWitt, ASHRAE Handbook of Fundamentals, and Cengel)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace LibreSolvE.Core.Properties;

internal static class ExpandedPropertyCatalogs
{
    public static void PopulateAll(
        Dictionary<string, ThermophysicalProperties.RealFluidModel> realFluids,
        Dictionary<string, ThermophysicalProperties.SolidLiquidModel> solidData,
        Dictionary<string, string> aliasMap,
        Dictionary<string, string[]> fluidCatalog)
    {
        var addedRealNames = new List<string>();
        var addedIncompLiquidNames = new List<string>();
        var addedSolidNames = new List<string>();

        LoadCoolPropRealFluids(realFluids, aliasMap, addedRealNames);
        LoadCoolPropIncompressibles(solidData, aliasMap, addedIncompLiquidNames);
        PopulateExtendedSolidsAndLiquids(solidData, aliasMap, addedSolidNames, addedIncompLiquidNames);

        if (addedRealNames.Count > 0)
            fluidCatalog["Extended Real Fluids (CoolProp / NIST)"] = addedRealNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (addedIncompLiquidNames.Count > 0)
            fluidCatalog["Extended Incompressible Fluids, Oils & Brines (CoolProp)"] = addedIncompLiquidNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (addedSolidNames.Count > 0)
            fluidCatalog["Extended Engineering Solids, Alloys, Ceramics & Polymers"] = addedSolidNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (NasaCeaDatabase.SpeciesCount > 0)
            fluidCatalog[$"NASA Glenn CEA Thermochemical Species ({NasaCeaDatabase.SpeciesCount} species via CALL NASA or ideal-gas properties)"] = new[]
            {
                "H", "O", "N", "OH", "HO2", "H2O2", "O3", "C(gr)", "CH", "CH2", "CH3", "CN", "HCN",
                "N2O", "C2H2,acetylene", "C6H6", "C8H18,isooctane", "NH3", "SF6", "SiO2", "Al2O3(a)", "Fe2O3(a)",
                "... (run `lse info nasa <query>` to search all 2,041 species)"
            };
    }

    private static string NormalizeKey(string raw)
        => raw.Trim().Trim('\'', '"').ToUpperInvariant().Replace("-", "").Replace(" ", "");

    private static void LoadCoolPropRealFluids(
        Dictionary<string, ThermophysicalProperties.RealFluidModel> realFluids,
        Dictionary<string, string> aliasMap,
        List<string> addedDisplayNames)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("real_fluids_coolprop.tsv.gz", StringComparison.OrdinalIgnoreCase));
        if (resName == null) return;

        using var raw = asm.GetManifestResourceStream(resName);
        if (raw == null) return;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var sr = new StreamReader(gz);

        // Skip fluids that are handled by dedicated IAPWS-IF97 / IdealGas keys unless aliased
        var skipPrimary = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WATER", "AIR", "N2", "NITROGEN", "O2", "OXYGEN", "H2", "HYDROGEN",
            "HE", "HELIUM", "AR", "ARGON", "NE", "NEON", "CH4", "METHANE", "CO", "CARBONMONOXIDE"
        };

        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            if (cols.Length < 7) continue;

            string displayName = cols[0].Trim();
            string key = NormalizeKey(displayName);
            double mm = ParseD(cols[1]);
            double tc = ParseD(cols[2]);
            double pc = ParseD(cols[3]);
            double omega = ParseD(cols[4]);
            double tt = ParseD(cols[5]);
            double cpMass = ParseD(cols[6]);
            string aliasesRaw = cols.Length > 7 ? cols[7] : "";

            if (mm <= 0 || tc <= 1.0 || pc <= 100.0) continue;

            // Register aliases to existing key if already present (preserving hand-tuned Antoine fluids)
            string targetKey = key;
            if (aliasMap.TryGetValue(key, out string? existingTarget))
                targetKey = existingTarget;

            bool alreadyExists = realFluids.ContainsKey(targetKey) || skipPrimary.Contains(targetKey);
            if (!alreadyExists)
            {
                // Estimate Rackett reference liquid density at T_ref = min(298.15, 0.75 * Tc)
                double tRef = Math.Clamp(Math.Min(298.15, 0.75 * tc), Math.Max(10.0, tt), tc * 0.9);
                double zra = Math.Clamp(0.29056 - 0.08775 * omega, 0.18, 0.31);
                double R = 8314.462618 / mm;
                double vLiqRef = (R * tc / pc) * Math.Pow(zra, 1.0 + Math.Pow(Math.Max(0.05, 1.0 - tRef / tc), 2.0 / 7.0));
                double rhoLiqRef = Math.Clamp(1.0 / Math.Max(1e-5, vLiqRef), 50.0, 3500.0);

                // Estimate ideal-gas Cp linear slope around 300 K, and transport refs via Chapman-Enskog scaling
                double cp0 = Math.Max(R * 1.4, cpMass * 0.65);
                double cp1 = Math.Max(0.0, (cpMass - cp0) / 300.0);
                double muRef = Math.Clamp(1.05e-5 * Math.Sqrt(mm / 44.0), 4e-6, 3e-5);
                double kRef = Math.Clamp(muRef * (cpMass + 1.25 * R), 0.006, 0.18);

                // AntA = 0, AntB = 0 signals Lee-Kesler corresponding-states vapor pressure P_sat(Tc, Pc, omega)
                realFluids[key] = new ThermophysicalProperties.RealFluidModel(
                    mm, tc, pc, Math.Max(4.0, tt), omega,
                    0.0, 0.0, 0.0,
                    cp0, cp1, -cp1 * 2.5e-4, 0.0,
                    200000.0, 1000.0, rhoLiqRef, tRef,
                    muRef, kRef);
                addedDisplayNames.Add(displayName);
            }

            if (!string.IsNullOrWhiteSpace(aliasesRaw))
            {
                foreach (var al in aliasesRaw.Split('|', StringSplitOptions.RemoveEmptyEntries))
                {
                    string normAl = NormalizeKey(al);
                    if (normAl.Length > 0 && !aliasMap.ContainsKey(normAl) && normAl != targetKey && !skipPrimary.Contains(normAl))
                        aliasMap[normAl] = targetKey;
                }
            }
        }
    }

    private static void LoadCoolPropIncompressibles(
        Dictionary<string, ThermophysicalProperties.SolidLiquidModel> solidData,
        Dictionary<string, string> aliasMap,
        List<string> addedLiquidNames)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("incomp_coolprop.tsv.gz", StringComparison.OrdinalIgnoreCase));
        if (resName == null) return;

        using var raw = asm.GetManifestResourceStream(resName);
        if (raw == null) return;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var sr = new StreamReader(gz);

        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            if (cols.Length < 10) continue;

            string code = cols[0].Trim();
            string desc = cols[1].Trim();
            double tref = ParseD(cols[2]);
            double rhoAtRef = ParseD(cols[3]);
            double drho = ParseD(cols[4]);
            double cpAtRef = ParseD(cols[5]);
            double dcp = ParseD(cols[6]);
            double kAtRef = ParseD(cols[7]);
            double dk = ParseD(cols[8]);
            double muAtRef = ParseD(cols[9]);

            if (rhoAtRef <= 1.0 || cpAtRef <= 10.0) continue;

            // Shift linear reference from tref -> 298.15 K (SolidLiquidModel convention)
            double shift = 298.15 - tref;
            double rho298 = Math.Max(50.0, rhoAtRef + drho * shift);
            double cp298 = Math.Max(50.0, cpAtRef + dcp * shift);
            double k298 = Math.Max(0.01, kAtRef + dk * shift);
            double beta = Math.Clamp(-drho / Math.Max(100.0, rho298), 1e-5, 5e-3);
            double mu298 = muAtRef > 1e-7 ? muAtRef : 2.0e-3;
            double muB = mu298 > 0.05 ? 3500.0 : 1800.0;

            string key = NormalizeKey(code);
            // Avoid clobbering reserved primary fluids (WATER, AIR, AIRH2O) or element symbol AL (Aluminum)
            if (key is "WATER" or "H2O" or "STEAM" or "AIR" or "AIRH2O") key = "INCOMP_" + key;
            if (key == "AL") key = "ANTIFROGEN_L";
            if (!solidData.ContainsKey(key))
            {
                solidData[key] = new ThermophysicalProperties.SolidLiquidModel(
                    true, 100.0, rho298, drho, cp298, dcp, k298, dk, mu298, muB, beta);
                addedLiquidNames.Add(key == "ANTIFROGEN_L" ? "Antifrogen_L" : code);
            }

            // Also register descriptive alias e.g. "Dowtherm Q" -> "DQ", without overwriting reserved fluids
            string descFirst = desc.Split(',')[0].Trim();
            string normDesc = NormalizeKey(descFirst);
            if (normDesc.Length >= 4 && normDesc is not ("WATER" or "STEAM" or "AIRH2O")
                && !aliasMap.ContainsKey(normDesc) && !solidData.ContainsKey(normDesc))
                aliasMap[normDesc] = key;
        }
    }

    private static void PopulateExtendedSolidsAndLiquids(
        Dictionary<string, ThermophysicalProperties.SolidLiquidModel> solidData,
        Dictionary<string, string> aliasMap,
        List<string> addedSolids,
        List<string> addedLiquids)
    {
        // Clean-room engineering solids & liquids from Incropera & DeWitt (7th/8th Ed.),
        // ASHRAE Handbook of Fundamentals, and NIST reference tables (298.15 K base).
        // Format: (Key, DisplayName, IsLiquid, MolarMass, Rho0, dRho, Cp0, dCp, K0, dK, Mu0, MuB, Beta)
        var extras = new (string Key, string Display, bool Liq, double MM, double Rho, double dRho, double Cp, double dCp, double K, double dK, double Mu, double MuB, double Beta)[]
        {
            // Pure Metals & Elements
            ("BERYLLIUM", "Beryllium", false, 9.012, 1850, 0, 1825, 1.5, 200.0, -0.18, 0, 0, 3.4e-5),
            ("BISMUTH", "Bismuth", false, 208.98, 9780, 0, 122, 0.03, 7.86, -0.005, 0, 0, 4.0e-5),
            ("CADMIUM", "Cadmium", false, 112.41, 8650, 0, 231, 0.06, 96.8, -0.04, 0, 0, 9.0e-5),
            ("CHROMIUM", "Chromium", false, 52.00, 7160, 0, 449, 0.30, 93.7, -0.06, 0, 0, 1.5e-5),
            ("COBALT", "Cobalt", false, 58.93, 8862, 0, 421, 0.28, 99.2, -0.08, 0, 0, 3.9e-5),
            ("GERMANIUM", "Germanium", false, 72.64, 5360, 0, 322, 0.08, 59.9, -0.15, 0, 0, 1.8e-5),
            ("IRIDIUM", "Iridium", false, 192.22, 22500, 0, 130, 0.02, 147.0, -0.05, 0, 0, 1.9e-5),
            ("MANGANESE", "Manganese", false, 54.94, 7430, 0, 479, 0.30, 7.8, 0.005, 0, 0, 6.6e-5),
            ("MOLYBDENUM", "Molybdenum", false, 95.95, 10240, 0, 251, 0.05, 138.0, -0.03, 0, 0, 1.4e-5),
            ("NIOBIUM", "Niobium", false, 92.91, 8570, 0, 265, 0.05, 53.7, 0.012, 0, 0, 2.2e-5),
            ("PALLADIUM", "Palladium", false, 106.42, 12020, 0, 244, 0.05, 71.8, 0.015, 0, 0, 3.5e-5),
            ("RHODIUM", "Rhodium", false, 102.91, 12450, 0, 243, 0.05, 150.0, -0.04, 0, 0, 2.5e-5),
            ("TANTALUM", "Tantalum", false, 180.95, 16600, 0, 140, 0.02, 57.5, 0.005, 0, 0, 1.9e-5),
            ("TIN", "Tin", false, 118.71, 7310, 0, 227, 0.08, 66.6, -0.035, 0, 0, 6.6e-5),
            ("URANIUM", "Uranium", false, 238.03, 19070, 0, 116, 0.08, 27.6, 0.020, 0, 0, 4.2e-5),
            ("VANADIUM", "Vanadium", false, 50.94, 6100, 0, 489, 0.25, 30.7, 0.012, 0, 0, 2.5e-5),
            ("ZIRCONIUM", "Zirconium", false, 91.22, 6570, 0, 278, 0.10, 22.7, -0.005, 0, 0, 1.7e-5),
            ("CARBON_GRAPHITE", "Graphite", false, 12.011, 2210, 0, 709, 1.80, 130.0, -0.15, 0, 0, 1.2e-5),
            ("DIAMOND", "Diamond", false, 12.011, 3500, 0, 509, 1.50, 2300.0, -3.50, 0, 0, 3.0e-6),

            // Structural Alloys & Steels (AISI / Aerospace / Marine)
            ("AISI_1010", "AISI_1010", false, 55.85, 7832, 0, 434, 0.45, 63.9, -0.040, 0, 0, 3.6e-5),
            ("AISI_1020", "AISI_1020", false, 55.85, 7870, 0, 486, 0.40, 51.9, -0.030, 0, 0, 3.6e-5),
            ("AISI_1040", "AISI_1040", false, 55.85, 7845, 0, 486, 0.40, 50.7, -0.030, 0, 0, 3.5e-5),
            ("AISI_4130", "AISI_4130", false, 55.85, 7850, 0, 477, 0.40, 42.7, -0.020, 0, 0, 3.4e-5),
            ("AISI_302", "AISI_302", false, 55.5, 8055, 0, 480, 0.25, 15.1, 0.015, 0, 0, 5.2e-5),
            ("AISI_304", "AISI_304", false, 55.5, 7900, 0, 477, 0.25, 14.9, 0.015, 0, 0, 5.2e-5),
            ("AISI_316", "AISI_316", false, 56.0, 8238, 0, 468, 0.25, 13.4, 0.015, 0, 0, 4.8e-5),
            ("AISI_347", "AISI_347", false, 55.5, 7978, 0, 480, 0.25, 14.2, 0.015, 0, 0, 5.0e-5),
            ("AISI_410", "AISI_410", false, 55.8, 7750, 0, 460, 0.30, 24.9, 0.008, 0, 0, 3.0e-5),
            ("ALUMINUM_1100", "Aluminum_1100", false, 27.0, 2710, 0, 904, 0.45, 222.0, -0.02, 0, 0, 7.1e-5),
            ("ALUMINUM_2014", "Aluminum_2014", false, 27.6, 2800, 0, 880, 0.42, 154.0, 0.04, 0, 0, 6.9e-5),
            ("ALUMINUM_3003", "Aluminum_3003", false, 27.1, 2730, 0, 893, 0.42, 162.0, 0.03, 0, 0, 7.0e-5),
            ("ALUMINUM_5052", "Aluminum_5052", false, 26.8, 2680, 0, 880, 0.42, 138.0, 0.04, 0, 0, 7.1e-5),
            ("ALUMINUM_7075", "Aluminum_7075", false, 28.0, 2810, 0, 960, 0.40, 130.0, 0.05, 0, 0, 7.0e-5),
            ("ALUMINUM_BRONZE", "Aluminum_Bronze", false, 60.0, 7700, 0, 410, 0.12, 71.0, 0.05, 0, 0, 5.1e-5),
            ("CARTRIDGE_BRASS", "Cartridge_Brass", false, 64.0, 8530, 0, 380, 0.10, 110.0, 0.08, 0, 0, 6.0e-5),
            ("CONSTANTAN", "Constantan", false, 61.0, 8920, 0, 384, 0.12, 23.0, 0.02, 0, 0, 4.5e-5),
            ("CUPRONICKEL", "Cupronickel", false, 62.0, 8940, 0, 377, 0.12, 29.0, 0.03, 0, 0, 4.8e-5),
            ("HASTELLOY_C276", "Hastelloy_C276", false, 60.0, 8890, 0, 427, 0.20, 10.2, 0.016, 0, 0, 3.4e-5),
            ("INCONEL_600", "Inconel_600", false, 58.0, 8470, 0, 444, 0.25, 14.9, 0.016, 0, 0, 4.0e-5),
            ("INCONEL_625", "Inconel_625", false, 59.0, 8440, 0, 410, 0.24, 9.8, 0.015, 0, 0, 3.8e-5),
            ("INCONEL_X750", "Inconel_X750", false, 58.0, 8510, 0, 439, 0.25, 11.7, 0.016, 0, 0, 3.8e-5),
            ("INVAR", "Invar", false, 56.5, 8050, 0, 515, 0.20, 10.5, 0.012, 0, 0, 3.6e-6),
            ("KOVAR", "Kovar", false, 56.8, 8360, 0, 439, 0.20, 17.3, 0.010, 0, 0, 1.5e-5),
            ("MONEL_400", "Monel_400", false, 60.5, 8800, 0, 427, 0.20, 21.8, 0.022, 0, 0, 4.2e-5),
            ("NICHROME", "Nichrome", false, 57.5, 8400, 0, 420, 0.22, 12.0, 0.015, 0, 0, 4.2e-5),
            ("PHOSPHOR_BRONZE", "Phosphor_Bronze", false, 65.0, 8860, 0, 380, 0.10, 69.0, 0.04, 0, 0, 5.4e-5),
            ("SOLDER_60_40", "Solder_60_40", false, 145.0, 8500, 0, 176, 0.05, 50.0, -0.02, 0, 0, 7.2e-5),
            ("TI_6AL_4V", "Ti_6Al_4V", false, 46.5, 4430, 0, 526, 0.24, 6.7, 0.011, 0, 0, 2.6e-5),
            ("CAST_IRON", "Cast_Iron", false, 55.8, 7272, 0, 420, 0.40, 52.0, -0.04, 0, 0, 3.3e-5),
            ("DUCTILE_IRON", "Ductile_Iron", false, 55.8, 7100, 0, 460, 0.40, 32.3, -0.02, 0, 0, 3.5e-5),

            // Ceramics, Refractories & Semiconductors
            ("ALUMINA", "Alumina", false, 101.96, 3970, 0, 765, 1.00, 36.0, -0.07, 0, 0, 2.4e-5),
            ("ALUMINUM_NITRIDE", "Aluminum_Nitride", false, 40.99, 3260, 0, 740, 0.90, 180.0, -0.30, 0, 0, 1.4e-5),
            ("BERYLLIA", "Beryllia", false, 25.01, 3000, 0, 1030, 1.20, 272.0, -0.55, 0, 0, 2.4e-5),
            ("BORON_NITRIDE", "Boron_Nitride", false, 24.82, 2100, 0, 800, 0.90, 30.0, -0.02, 0, 0, 1.0e-5),
            ("FUSED_QUARTZ", "Fused_Quartz", false, 60.08, 2200, 0, 745, 0.60, 1.38, 0.0012, 0, 0, 1.6e-6),
            ("GALLIUM_ARSENIDE", "Gallium_Arsenide", false, 144.64, 5320, 0, 327, 0.10, 55.0, -0.12, 0, 0, 1.7e-5),
            ("MAGNESIA", "Magnesia", false, 40.30, 3580, 0, 924, 0.80, 48.0, -0.08, 0, 0, 3.6e-5),
            ("MACOR", "Macor", false, 60.0, 2520, 0, 790, 0.30, 1.46, 0.0005, 0, 0, 2.8e-5),
            ("PORCELAIN", "Porcelain", false, 60.0, 2400, 0, 1085, 0.30, 1.50, 0.0005, 0, 0, 1.5e-5),
            ("PYROCERAM", "Pyroceram", false, 60.0, 2600, 0, 808, 0.60, 3.98, -0.002, 0, 0, 1.5e-5),
            ("SAPPHIRE", "Sapphire", false, 101.96, 3980, 0, 755, 0.90, 42.0, -0.08, 0, 0, 2.1e-5),
            ("SILICON_CARBIDE", "Silicon_Carbide", false, 40.10, 3160, 0, 675, 0.80, 120.0, -0.15, 0, 0, 1.2e-5),
            ("SILICON_NITRIDE", "Silicon_Nitride", false, 140.28, 3200, 0, 700, 0.70, 30.0, -0.03, 0, 0, 9.6e-6),
            ("SODA_LIME_GLASS", "Soda_Lime_Glass", false, 60.0, 2500, 0, 750, 0.40, 1.40, 0.001, 0, 0, 2.7e-5),
            ("BOROSILICATE_GLASS", "Borosilicate_Glass", false, 60.0, 2225, 0, 835, 0.40, 1.14, 0.0012, 0, 0, 9.9e-6),
            ("TUNGSTEN_CARBIDE", "Tungsten_Carbide", false, 195.85, 15630, 0, 203, 0.04, 110.0, -0.04, 0, 0, 1.6e-5),
            ("ZIRCONIA", "Zirconia", false, 123.22, 5680, 0, 460, 0.25, 2.20, 0.0005, 0, 0, 3.1e-5),

            // Polymers, Plastics, Composites & Elastomers
            ("ABS", "ABS", false, 100.0, 1050, 0, 1400, 2.0, 0.18, 0.0001, 0, 0, 2.4e-4),
            ("ACRYLIC", "Acrylic", false, 100.1, 1185, 0, 1465, 2.0, 0.19, 0.0001, 0, 0, 2.1e-4),
            ("BAKELITE", "Bakelite", false, 100.0, 1300, 0, 1465, 1.5, 0.23, 0.0002, 0, 0, 1.2e-4),
            ("CFRP", "CFRP", false, 100.0, 1550, 0, 1040, 1.0, 5.00, 0.002, 0, 0, 6.0e-6),
            ("DELRIN", "Delrin", false, 30.03, 1420, 0, 1465, 2.0, 0.23, 0.0001, 0, 0, 3.3e-4),
            ("EPOXY", "Epoxy", false, 100.0, 1200, 0, 1100, 1.5, 0.20, 0.0001, 0, 0, 1.8e-4),
            ("FR4", "FR4", false, 100.0, 1850, 0, 1150, 1.0, 0.30, 0.0001, 0, 0, 4.5e-5),
            ("HDPE", "HDPE", false, 28.05, 955, 0, 1900, 3.0, 0.48, -0.0003, 0, 0, 3.6e-4),
            ("KAPTON", "Kapton", false, 100.0, 1420, 0, 1090, 1.0, 0.12, 0.0002, 0, 0, 6.0e-5),
            ("KEVLAR", "Kevlar", false, 100.0, 1440, 0, 1420, 1.2, 0.04, 0.0001, 0, 0, -6.0e-6),
            ("LDPE", "LDPE", false, 28.05, 922, 0, 2300, 3.5, 0.33, -0.0002, 0, 0, 5.0e-4),
            ("NEOPRENE", "Neoprene", false, 88.5, 1230, 0, 2140, 2.0, 0.19, 0.0001, 0, 0, 6.0e-4),
            ("NYLON_6", "Nylon_6", false, 113.2, 1140, 0, 1700, 2.5, 0.25, 0.0001, 0, 0, 2.5e-4),
            ("NYLON_66", "Nylon_66", false, 226.3, 1140, 0, 1670, 2.5, 0.25, 0.0001, 0, 0, 2.4e-4),
            ("PEEK", "PEEK", false, 288.3, 1320, 0, 1340, 1.8, 0.25, 0.0002, 0, 0, 1.4e-4),
            ("PET", "PET", false, 192.2, 1380, 0, 1200, 2.0, 0.24, 0.0001, 0, 0, 1.9e-4),
            ("POLYCARBONATE", "Polycarbonate", false, 254.3, 1200, 0, 1200, 2.0, 0.20, 0.0001, 0, 0, 2.0e-4),
            ("POLYPROPYLENE", "Polypropylene", false, 42.08, 905, 0, 1920, 3.0, 0.16, 0.0001, 0, 0, 3.3e-4),
            ("PVC", "PVC", false, 62.50, 1380, 0, 1000, 1.5, 0.16, 0.0001, 0, 0, 2.1e-4),
            ("RUBBER_HARD", "Rubber_Hard", false, 68.1, 1190, 0, 2010, 2.0, 0.16, 0.0001, 0, 0, 2.3e-4),
            ("RUBBER_SOFT", "Rubber_Soft", false, 68.1, 1100, 0, 2010, 2.0, 0.13, 0.0001, 0, 0, 6.0e-4),
            ("SILICONE_RUBBER", "Silicone_Rubber", false, 74.1, 1250, 0, 1300, 1.5, 0.20, 0.0001, 0, 0, 8.0e-4),

            // Building Materials, Masonry, Rocks, Soils & Woods (ASHRAE / Incropera)
            ("BRICK_FIRECLAY", "Brick_Fireclay", false, 60.0, 2050, 0, 960, 0.20, 1.00, 0.0005, 0, 0, 1.6e-5),
            ("BRICK_FACE", "Brick_Face", false, 60.0, 2083, 0, 835, 0.10, 1.31, 0.0, 0, 0, 1.8e-5),
            ("CEMENT_MORTAR", "Cement_Mortar", false, 60.0, 1860, 0, 780, 0.10, 0.72, 0.0, 0, 0, 3.0e-5),
            ("CONCRETE_LIGHT", "Concrete_Light", false, 60.0, 1280, 0, 840, 0.10, 0.38, 0.0, 0, 0, 2.8e-5),
            ("GYPSUM_BOARD", "Gypsum_Board", false, 172.2, 800, 0, 1090, 0.10, 0.17, 0.0, 0, 0, 2.5e-5),
            ("MARBLE", "Marble", false, 100.1, 2680, 0, 830, 0.15, 2.80, -0.002, 0, 0, 2.2e-5),
            ("PLASTER", "Plaster", false, 145.0, 1440, 0, 840, 0.10, 0.48, 0.0, 0, 0, 2.5e-5),
            ("SANDSTONE", "Sandstone", false, 60.1, 2150, 0, 745, 0.15, 2.90, -0.002, 0, 0, 3.0e-5),
            ("SLATE", "Slate", false, 60.0, 2750, 0, 760, 0.15, 2.00, 0.0, 0, 0, 2.4e-5),
            ("SOIL_DRY", "Soil_Dry", false, 60.0, 1500, 0, 800, 0.10, 0.52, 0.0, 0, 0, 0.0),
            ("SOIL_WET", "Soil_Wet", false, 45.0, 1900, 0, 1480, 0.10, 1.80, 0.0, 0, 0, 0.0),
            ("CLAY_DRY", "Clay_Dry", false, 60.0, 1460, 0, 880, 0.10, 0.85, 0.0, 0, 0, 0.0),
            ("SNOW_FRESH", "Snow_Fresh", false, 18.02, 110, 0, 2090, 0.0, 0.049, 0.0, 0, 0, 0.0),
            ("SNOW_PACKED", "Snow_Packed", false, 18.02, 500, 0, 2090, 0.0, 0.19, 0.0, 0, 0, 0.0),
            ("WOOD_BALSA", "Wood_Balsa", false, 162.0, 140, 0, 2720, 0.0, 0.055, 0.0, 0, 0, 1.5e-5),
            ("WOOD_CEDAR", "Wood_Cedar", false, 162.0, 350, 0, 1630, 0.0, 0.097, 0.0, 0, 0, 1.5e-5),
            ("WOOD_FIR", "Wood_Fir", false, 162.0, 415, 0, 2720, 0.0, 0.11, 0.0, 0, 0, 1.5e-5),
            ("WOOD_MAPLE", "Wood_Maple", false, 162.0, 700, 0, 1600, 0.0, 0.16, 0.0, 0, 0, 1.5e-5),
            ("WOOD_SPRUCE", "Wood_Spruce", false, 162.0, 420, 0, 1630, 0.0, 0.11, 0.0, 0, 0, 1.5e-5),
            ("WOOD_WALNUT", "Wood_Walnut", false, 162.0, 640, 0, 1500, 0.0, 0.15, 0.0, 0, 0, 1.5e-5),
            ("MDF", "MDF", false, 162.0, 750, 0, 1700, 0.0, 0.14, 0.0, 0, 0, 2.0e-5),
            ("OSB", "OSB", false, 162.0, 650, 0, 1700, 0.0, 0.13, 0.0, 0, 0, 2.0e-5),
            ("CORK", "Cork", false, 162.0, 120, 0, 1800, 0.0, 0.039, 0.0, 0, 0, 0.0),
            ("PAPER", "Paper", false, 162.0, 930, 0, 1340, 0.0, 0.18, 0.0, 0, 0, 0.0),
            ("CARDBOARD", "Cardboard", false, 162.0, 680, 0, 1400, 0.0, 0.064, 0.0, 0, 0, 0.0),
            ("COTTON", "Cotton", false, 162.0, 80, 0, 1300, 0.0, 0.060, 0.0, 0, 0, 0.0),
            ("WOOL", "Wool", false, 162.0, 90, 0, 1720, 0.0, 0.038, 0.0, 0, 0, 0.0),

            // Insulations & Aerogels
            ("AEROGEL", "Aerogel", false, 60.08, 120, 0, 840, 0.2, 0.015, 0.00008, 0, 0, 0.0),
            ("CALCIUM_SILICATE", "Calcium_Silicate", false, 116.2, 190, 0, 840, 0.2, 0.055, 0.00012, 0, 0, 0.0),
            ("CELLULOSE_INSUL", "Cellulose_Insul", false, 162.0, 55, 0, 1380, 0.0, 0.039, 0.0001, 0, 0, 0.0),
            ("FOAM_GLASS", "Foam_Glass", false, 60.0, 135, 0, 840, 0.2, 0.045, 0.00012, 0, 0, 2.5e-5),
            ("PERLITE", "Perlite", false, 60.0, 105, 0, 837, 0.1, 0.047, 0.0001, 0, 0, 0.0),
            ("PHENOLIC_FOAM", "Phenolic_Foam", false, 100.0, 35, 0, 1400, 0.0, 0.021, 0.0001, 0, 0, 0.0),
            ("POLYISOCYANURATE", "Polyisocyanurate", false, 100.0, 32, 0, 1450, 0.0, 0.023, 0.0001, 0, 0, 0.0),
            ("ROCK_WOOL", "Rock_Wool", false, 60.0, 100, 0, 840, 0.1, 0.037, 0.00018, 0, 0, 0.0),
            ("VERMICULITE", "Vermiculite", false, 60.0, 120, 0, 840, 0.1, 0.062, 0.0001, 0, 0, 0.0),
            ("XPS_FOAM", "XPS_Foam", false, 104.0, 35, 0, 1210, 0.0, 0.029, 0.0001, 0, 0, 7.0e-5),

            // Additional Liquid Metals, Fuels & Process Liquids
            ("LIQUID_BISMUTH", "Liquid_Bismuth", true, 208.98, 10050, -1.22, 149, 0.0, 15.5, 0.005, 1.60e-3, 600, 1.2e-4),
            ("LIQUID_GALLIUM", "Liquid_Gallium", true, 69.72, 6090, -0.60, 397, 0.0, 31.0, 0.02, 1.80e-3, 500, 1.2e-4),
            ("LIQUID_LEAD", "Liquid_Lead", true, 207.2, 10670, -1.32, 147, 0.0, 16.0, 0.011, 2.20e-3, 850, 1.2e-4),
            ("LIQUID_LITHIUM", "Liquid_Lithium", true, 6.94, 512, -0.10, 4190, 0.0, 46.0, 0.025, 5.00e-4, 650, 2.0e-4),
            ("LIQUID_POTASSIUM", "Liquid_Potassium", true, 39.10, 828, -0.23, 800, 0.0, 52.0, -0.025, 5.10e-4, 600, 2.8e-4),
            ("NAK_78", "NaK_78", true, 33.8, 866, -0.24, 960, -0.2, 22.5, 0.010, 7.80e-4, 680, 2.8e-4),
            ("LBE_EUTECTIC", "LBE_Eutectic", true, 208.0, 10470, -1.38, 147, 0.0, 11.2, 0.012, 2.10e-3, 750, 1.3e-4),
            ("FLIBE", "FLiBe", true, 33.0, 1980, -0.49, 2386, 0.0, 1.10, 0.0005, 8.00e-3, 2500, 2.5e-4),
            ("DIESEL_FUEL", "Diesel_Fuel", true, 200.0, 835, -0.70, 2050, 3.5, 0.130, -0.0001, 2.80e-3, 1800, 8.5e-4),
            ("GASOLINE", "Gasoline", true, 108.0, 735, -0.85, 2220, 4.0, 0.118, -0.0001, 5.00e-4, 900, 1.1e-3),
            ("JET_A1", "Jet_A1", true, 165.0, 804, -0.74, 2010, 3.6, 0.115, -0.0001, 1.50e-3, 1500, 9.2e-4),
            ("KEROSENE", "Kerosene", true, 170.0, 810, -0.74, 2010, 3.5, 0.145, -0.0001, 1.64e-3, 1500, 9.0e-4),
            ("TRANSFORMER_OIL", "Transformer_Oil", true, 290.0, 875, -0.65, 1900, 3.8, 0.126, -0.0001, 1.40e-2, 2600, 7.5e-4),
            ("HYDRAULIC_OIL", "Hydraulic_Oil", true, 320.0, 870, -0.63, 1950, 3.8, 0.135, -0.0001, 4.00e-2, 3400, 7.2e-4),
            ("SEAWATER", "Seawater", true, 18.4, 1024, -0.32, 3993, 0.4, 0.596, 0.0012, 9.60e-4, 1780, 2.9e-4),
            ("BLOOD", "Blood", true, 18.5, 1056, -0.35, 3617, 0.5, 0.520, 0.0010, 3.50e-3, 2100, 3.0e-4),
            ("MILK", "Milk", true, 19.0, 1030, -0.35, 3930, 0.5, 0.560, 0.0011, 2.00e-3, 1900, 3.0e-4),
            ("OLIVE_OIL", "Olive_Oil", true, 885.0, 913, -0.68, 1970, 3.5, 0.168, -0.0001, 6.80e-2, 3300, 7.2e-4),
            ("SAFFLOWER_OIL", "Vegetable_Oil", true, 880.0, 918, -0.68, 1960, 3.5, 0.170, -0.0001, 5.50e-2, 3200, 7.2e-4),
            ("SULFURIC_ACID", "Sulfuric_Acid", true, 98.08, 1830, -1.00, 1416, 1.2, 0.335, 0.0005, 2.42e-2, 2400, 5.5e-4),
            ("ACETIC_ACID", "Acetic_Acid", true, 60.05, 1044, -1.10, 2043, 3.0, 0.158, -0.0002, 1.12e-3, 1200, 1.07e-3),
            ("CHLOROFORM", "Chloroform", true, 119.38, 1480, -1.85, 960, 1.2, 0.117, -0.0002, 5.42e-4, 800, 1.27e-3),
            ("CARBON_TETRACHLORIDE", "Carbon_Tetrachloride", true, 153.82, 1584, -1.90, 855, 1.0, 0.103, -0.0002, 9.08e-4, 1100, 1.22e-3),
            ("ETHYL_ACETATE", "Ethyl_Acetate", true, 88.11, 895, -1.20, 1930, 3.0, 0.144, -0.0002, 4.26e-4, 900, 1.35e-3),
            ("DIETHYL_ETHER", "Diethyl_Ether", true, 74.12, 708, -1.15, 2320, 3.5, 0.130, -0.0002, 2.24e-4, 750, 1.62e-3),
            ("PARAFFIN_WAX", "Paraffin_Wax", false, 350.0, 900, 0, 2500, 2.0, 0.25, 0.0, 0, 0, 3.0e-4)
        };

        foreach (var e in extras)
        {
            if (!solidData.ContainsKey(e.Key))
            {
                solidData[e.Key] = new ThermophysicalProperties.SolidLiquidModel(
                    e.Liq, e.MM, e.Rho, e.dRho, e.Cp, e.dCp, e.K, e.dK, e.Mu, e.MuB, e.Beta);
                if (e.Liq) addedLiquids.Add(e.Display);
                else addedSolids.Add(e.Display);
            }
        }

        // Useful EES-style aliases
        var aliases = new (string From, string To)[]
        {
            ("PMMA", "ACRYLIC"),
            ("PLEXIGLAS", "ACRYLIC"),
            ("PLEXIGLASS", "ACRYLIC"),
            ("POM", "DELRIN"),
            ("POLYIMIDE", "KAPTON"),
            ("QUARTZ", "FUSED_QUARTZ"),
            ("AL2O3", "ALUMINA"),
            ("ALN", "ALUMINUM_NITRIDE"),
            ("SIC", "SILICON_CARBIDE"),
            ("SI3N4", "SILICON_NITRIDE"),
            ("ZRO2", "ZIRCONIA"),
            ("MGO", "MAGNESIA"),
            ("BEO", "BERYLLIA"),
            ("GAAS", "GALLIUM_ARSENIDE"),
            ("WC", "TUNGSTEN_CARBIDE"),
            ("GRAPHITE", "CARBON_GRAPHITE"),
            ("CARBON", "CARBON_GRAPHITE"),
            ("TI6AL4V", "TI_6AL_4V"),
            ("PYREXGLASS", "BOROSILICATE_GLASS"),
            ("DRYWALL", "GYPSUM_BOARD"),
            ("SHEETROCK", "GYPSUM_BOARD"),
            ("PIR", "POLYISOCYANURATE"),
            ("POLYISO", "POLYISOCYANURATE"),
            ("XPS", "XPS_FOAM"),
            ("NAK", "NAK_78"),
            ("LBE", "LBE_EUTECTIC"),
            ("DIESEL", "DIESEL_FUEL"),
            ("JETA", "JET_A1"),
            ("VEGETABLEOIL", "SAFFLOWER_OIL"),
            ("SALTWATER", "SEAWATER"),
            ("H2SO4", "SULFURIC_ACID"),
            ("STEEL_AISI1010", "AISI_1010"),
            ("STEEL_AISI1020", "AISI_1020"),
            ("STEEL_AISI1040", "AISI_1040"),
            ("STEEL_AISI4130", "AISI_4130"),
            ("AL7075", "ALUMINUM_7075"),
            ("AL5052", "ALUMINUM_5052"),
            ("AL3003", "ALUMINUM_3003"),
            ("AL1100", "ALUMINUM_1100")
        };
        foreach (var (from, to) in aliases)
        {
            string norm = NormalizeKey(from);
            if (!aliasMap.ContainsKey(norm))
                aliasMap[norm] = to;
        }
    }

    private static double ParseD(string s)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0.0;
}
