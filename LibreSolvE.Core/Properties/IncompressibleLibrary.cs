using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Brines and heat-transfer liquids. The coefficients come from CoolProp's incompressible fluids (Melinder's brines, manufacturers'
/// data; tools/build_incompressible_library.py), the tables of engine oil, glycerin and mercury from the saturated-liquid tables in
/// Incropera and DeWitt, Fundamentals of Heat and Mass Transfer.
/// </summary>
public static class IncompressibleLibrary
{
    internal readonly record struct Term(int X, int U, double Value);

    public sealed class Liquid
    {
        internal Term[]? Rho, Cp, K, LnMu, Freezing;
        internal double[][]? Table;
        public string Name { get; init; } = "";
        public bool IsSolution { get; init; }
        public double TMin { get; init; }
        public double TMax { get; init; }
        /// <summary>Limits of the mass fraction of a solution.</summary>
        public double XMin { get; init; }
        public double XMax { get; init; }
        public double SoluteMolarMass { get; init; }

        private double Sum(Term[]? terms, double T, double x, string what)
        {
            if (terms == null) throw new NotSupportedException($"No {what} data for {Name}.");
            double u = (2 * T - TMax - TMin) / (TMax - TMin), c = IsSolution ? (2 * x - XMax - XMin) / (XMax - XMin) : 0, sum = 0;
            foreach (var t in terms) sum += t.Value * Power(c, t.X) * Power(u, t.U);
            return sum;
        }

        private static double Power(double b, int n)
        {
            double r = 1;
            while (n-- > 0) r *= b;
            return r;
        }

        // Columns of the tables: T [K], density, cp [kJ/kg-K], viscosity [1e-2 Pa-s], conductivity [1e-3 W/m-K], expansion [1e-3 1/K].
        private double Row(int column, double T)
        {
            var rows = Table!;
            int i = 1;
            while (i < rows.Length - 1 && rows[i][0] < T) i++;
            double w = (T - rows[i - 1][0]) / (rows[i][0] - rows[i - 1][0]), a = rows[i - 1][column], b = rows[i][column];
            return column == 3 ? Math.Exp(Math.Log(a) + w * Math.Log(b / a)) : a + w * (b - a);
        }

        // Outside its range a fit is held at the limit, so that an iteration passing through stays finite.
        private double Held(double T) => Math.Clamp(T, TMin, TMax);

        public double Density(double T, double x) => Table != null ? Row(1, Held(T)) : Sum(Rho, Held(T), x, "density");
        public double HeatCapacity(double T, double x) => Table != null ? 1e3 * Row(2, Held(T)) : Sum(Cp, Held(T), x, "specific heat");
        public double Viscosity(double T, double x) => Table != null ? 1e-2 * Row(3, Held(T)) : Math.Exp(Sum(LnMu, Held(T), x, "viscosity"));
        public double Conductivity(double T, double x) => Table != null ? 1e-3 * Row(4, Held(T)) : Sum(K, Held(T), x, "conductivity");
        public double Expansion(double T, double x) => Table != null ? 1e-3 * Row(5, Held(T)) : -(Density(T + 0.05, x) - Density(T - 0.05, x)) / 0.1 / Density(T, x);

        /// <summary>The temperature is the scaled variable of the fit, which here is the concentration.</summary>
        public double FreezingPoint(double x)
        {
            if (Freezing == null) throw new NotSupportedException($"No freezing point data for {Name}.");
            double c = (2 * x - XMax - XMin) / (XMax - XMin), sum = 0;
            foreach (var t in Freezing) sum += t.Value * Power(c, t.U);
            return sum;
        }

        public double MolarMass(double x) => IsSolution && SoluteMolarMass > 0 ? 1 / (x / SoluteMolarMass + (1 - x) / 18.015268) : SoluteMolarMass > 0 ? SoluteMolarMass : double.NaN;

        /// <summary>Integral of cp (or cp/T) from 0 C.</summary>
        public double Integral(double T, double x, bool overT)
        {
            const double from = 273.15;
            double half = 0.5 * (T - from) / 4, sum = 0;
            for (int panel = 0; panel < 4; panel++)
                for (int g = 0; g < 5; g++)
                {
                    double at = from + half * (2 * panel + 1 + Nodes[g]);
                    sum += Weights[g] * HeatCapacity(at, x) / (overT ? at : 1);
                }
            return sum * half;
        }

        private static readonly double[] Nodes = { -0.9061798459386640, -0.5384693101056831, 0, 0.5384693101056831, 0.9061798459386640 };
        private static readonly double[] Weights = { 0.2369268850561891, 0.4786286704993665, 0.5688888888888889, 0.4786286704993665, 0.2369268850561891 };
    }

    /// <summary>EES's brine names and common trade names, with the CoolProp key and the molar mass of the solute (0: not known).</summary>
    private static readonly (string Name, string Source, double SoluteMolarMass)[] Names =
    {
        ("EG", "MEG", 62.068), ("ETHYLENEGLYCOL", "MEG", 62.068), ("PG", "MPG", 76.094), ("PROPYLENEGLYCOL", "MPG", 76.094), ("EA", "MEA", 46.068), ("MA", "MMA", 32.042),
        ("GLYC", "MGL", 92.094), ("NH3W", "MAM", 17.031), ("K2CO3", "MKC", 138.205), ("CACL2", "MCA", 110.984), ("MGCL2", "MMG", 95.211), ("NACL", "MNA", 58.443),
        ("KAC", "MKA", 98.142), ("KFO", "MKF", 84.116), ("LICL", "MLI", 42.394),
        ("THERMINOL_66", "T66", 252), ("THERMINOL_VP1", "TVP1", 166), ("DOWTHERM_A", "TVP1", 166), ("THERMINOL_D12", "TD12", 160), ("THERMINOL_72", "T72", 205), ("THERMINOL_VLT", "TVP1869", 0),
        ("DOWTHERM_J", "DowJ", 134), ("DOWTHERM_Q", "DowQ", 190), ("SYLTHERM_800", "S800", 0), ("SYLTHERM_XLT", "XLT", 317), ("PARATHERM_NF", "PNF", 350), ("PARATHERM_HE", "PHE", 0),
        ("TEXATHERM_22", "TX22", 0), ("HFE_7100", "HFE", 250), ("LIBR", "LiBr", 86.845), ("LIQUIDSODIUM", "LiqNa", 22.98977), ("SODIUM", "LiqNa", 22.98977), ("NAK", "NaK", 0), ("SEAWATER", "MITSW", 58.443)
    };

    private static readonly Dictionary<string, Liquid> Liquids = Load();

    public static IEnumerable<string> DisplayNames => Liquids.Values.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Finds EG as well as EG_50, a name with the concentration in per cent.</summary>
    public static bool TryGet(string key, out Liquid liquid, out double? fraction)
    {
        fraction = null;
        key = key.Trim().Trim('\'', '"').Replace("-", "").Replace(" ", "");
        if (Liquids.TryGetValue(key.Replace("_", ""), out liquid!)) return true;
        if (key.EndsWith("_liquid", StringComparison.OrdinalIgnoreCase) && Liquids.TryGetValue(key[..^7], out liquid!)) return true;     // mercury_liquid
        int cut = key.LastIndexOf('_');
        if (cut <= 0 || !double.TryParse(key.AsSpan(cut + 1), out double percent) || !Liquids.TryGetValue(key[..cut].Replace("_", ""), out liquid!) || !liquid.IsSolution) return false;
        fraction = percent / 100;
        return true;
    }

    private static Dictionary<string, Liquid> Load()
    {
        var result = new Dictionary<string, Liquid>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(IncompressibleLibrary).Assembly;
        string resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("incompressible_fluids.json.gz", StringComparison.Ordinal));
        using var stream = new GZipStream(assembly.GetManifestResourceStream(resource)!, CompressionMode.Decompress);
        using var json = JsonDocument.Parse(stream);
        var bySource = new Dictionary<string, JsonElement>();
        foreach (var fluid in json.RootElement.GetProperty("fluids").EnumerateObject()) bySource[fluid.Name] = fluid.Value;

        Liquid Make(string name, JsonElement f, double molarMass) => new()
        {
            Name = name, SoluteMolarMass = molarMass, IsSolution = f.GetProperty("solution").GetBoolean(),
            TMin = f.GetProperty("tmin").GetDouble(), TMax = f.GetProperty("tmax").GetDouble(),
            XMin = f.GetProperty("xmin").GetDouble(), XMax = f.GetProperty("xmax").GetDouble(),
            Rho = Terms(f, "rho"), Cp = Terms(f, "cp"), K = Terms(f, "k"), LnMu = Terms(f, "mu"), Freezing = Terms(f, "tf")
        };
        foreach (var (name, source, molarMass) in Names) result[name.Replace("_", "")] = Make(name, bySource[source], molarMass);
        foreach (var (source, f) in bySource) 
            if (source != "AL") result.TryAdd(source, Make(source, f, 0));      // AL is aluminium

        Liquid Tabulated(string name, double molarMass, double[][] rows) => new() { Name = name, SoluteMolarMass = molarMass, TMin = rows[0][0], TMax = rows[^1][0], Table = rows };
        result["ENGINEOIL"] = Tabulated("ENGINEOIL", 0, new[]
        {
            new[] { 273, 899.1, 1.796, 385, 147, 0.70 }, new[] { 280, 895.3, 1.827, 217, 144, 0.70 }, new[] { 290, 890.0, 1.868, 99.9, 145, 0.70 },
            new[] { 300, 884.1, 1.909, 48.6, 145, 0.70 }, new[] { 310, 877.9, 1.951, 25.3, 145, 0.70 }, new[] { 320, 871.8, 1.993, 14.1, 143, 0.70 },
            new[] { 330, 865.8, 2.035, 8.36, 141, 0.70 }, new[] { 340, 859.9, 2.076, 5.31, 139, 0.70 }, new[] { 350, 853.9, 2.118, 3.56, 138, 0.70 },
            new[] { 360, 847.8, 2.161, 2.52, 138, 0.70 }, new[] { 370, 841.8, 2.206, 1.86, 137, 0.70 }, new[] { 380, 836.0, 2.250, 1.41, 136, 0.70 },
            new[] { 390, 830.6, 2.294, 1.10, 135, 0.70 }, new[] { 400, 825.1, 2.337, 0.874, 134, 0.70 }, new[] { 410, 818.9, 2.381, 0.698, 133, 0.70 },
            new[] { 420, 812.1, 2.427, 0.564, 133, 0.70 }, new[] { 430, 806.5, 2.471, 0.470, 132, 0.70 }
        });
        result["GLYCERIN"] = Tabulated("GLYCERIN", 92.094, new[]
        {
            new[] { 273, 1276.0, 2.261, 1060, 282, 0.47 }, new[] { 280, 1271.9, 2.298, 534, 284, 0.47 }, new[] { 290, 1265.8, 2.367, 185, 286, 0.48 },
            new[] { 300, 1259.9, 2.427, 79.9, 286, 0.48 }, new[] { 310, 1253.9, 2.490, 35.2, 286, 0.49 }, new[] { 320, 1247.2, 2.564, 21.0, 287, 0.50 }
        });
        result["MERCURY"] = Tabulated("MERCURY", 200.592, new[]
        {
            new[] { 273, 13595, 0.1404, 0.1688, 8180, 0.181 }, new[] { 300, 13529, 0.1393, 0.1523, 8540, 0.181 }, new[] { 350, 13407, 0.1377, 0.1309, 9180, 0.181 },
            new[] { 400, 13287, 0.1365, 0.1171, 9800, 0.181 }, new[] { 450, 13167, 0.1357, 0.1075, 10400, 0.181 }, new[] { 500, 13048, 0.1353, 0.1007, 10950, 0.182 },
            new[] { 550, 12929, 0.1352, 0.0953, 11450, 0.184 }, new[] { 600, 12809, 0.1355, 0.0911, 11950, 0.187 }
        });
        return result;
    }

    private static Term[]? Terms(JsonElement fluid, string name) => !fluid.TryGetProperty(name, out var p) ? null
        : p.GetProperty("terms").EnumerateArray().Select(t => new Term(t[0].GetInt32(), t[1].GetInt32(), t[2].GetDouble())).ToArray();
}

/// <summary>
/// What a user should know about the property data behind a solution: approximate data, or a state outside the range of a correlation.
/// Collected while the solved equations are evaluated once more, so that states an iteration merely passes through do not count.
/// </summary>
public static class PropertyNotes
{
    [ThreadStatic] private static List<string>? _notes;

    public static bool Collecting => _notes != null;

    public static void Add(string note)
    {
        if (_notes != null && !_notes.Contains(note)) _notes.Add(note);
    }

    public static IReadOnlyList<string> Collect(Action evaluate)
    {
        var outer = _notes;
        _notes = new List<string>();
        try
        {
            evaluate();
            return _notes;
        }
        finally { _notes = outer; }
    }
}
