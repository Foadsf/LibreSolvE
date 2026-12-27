// LibreSolvE.Core/Units/DimensionalEngine.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Units;

/// <summary>
/// Active EES unit system configuration (set via $UnitSystem directive or UI/CLI).
/// </summary>
public sealed class UnitSystemConfig
{
    public bool IsSI { get; set; } = true;
    public string TemperatureUnit { get; set; } = "C";   // C, K, F, R
    public string PressureUnit { get; set; } = "kPa";    // Pa, kPa, bar, MPa, atm, psia, psi
    public string EnergyUnit { get; set; } = "kJ";       // J, kJ, MJ, Btu
    public string MassBasis { get; set; } = "mass";      // mass, molar
    public bool TrigInDegrees { get; set; } = false;     // Rad default for corpus compat; $UnitSystem Deg switches to Deg

    public void ApplyDirective(string directiveLine)
    {
        var tokens = directiveLine.Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in tokens.Skip(1))
        {
            string t = raw.Trim();
            switch (t.ToUpperInvariant())
            {
                case "SI":
                    IsSI = true;
                    break;
                case "ENG":
                case "ENGLISH":
                    IsSI = false;
                    TemperatureUnit = "F";
                    PressureUnit = "psia";
                    EnergyUnit = "Btu";
                    break;
                case "MASS":
                    MassBasis = "mass";
                    break;
                case "MOLAR":
                    MassBasis = "molar";
                    break;
                case "C": TemperatureUnit = "C"; break;
                case "K": TemperatureUnit = "K"; break;
                case "F": TemperatureUnit = "F"; break;
                case "R": TemperatureUnit = "R"; break;
                case "PA": PressureUnit = "Pa"; break;
                case "KPA": PressureUnit = "kPa"; break;
                case "BAR": PressureUnit = "bar"; break;
                case "MPA": PressureUnit = "MPa"; break;
                case "ATM": PressureUnit = "atm"; break;
                case "PSIA": PressureUnit = "psia"; break;
                case "PSI": PressureUnit = "psi"; break;
                case "J": EnergyUnit = "J"; break;
                case "KJ": EnergyUnit = "kJ"; break;
                case "MJ": EnergyUnit = "MJ"; break;
                case "BTU": EnergyUnit = "Btu"; break;
                case "DEG": TrigInDegrees = true; break;
                case "RAD": TrigInDegrees = false; break;
            }
        }
    }

    public bool MatchesQuery(string query)
    {
        return query.Trim().ToUpperInvariant() switch
        {
            "SI" => IsSI,
            "ENG" or "ENGLISH" => !IsSI,
            "MASS" => MassBasis == "mass",
            "MOLAR" => MassBasis == "molar",
            "DEG" => TrigInDegrees,
            "RAD" => !TrigInDegrees,
            var q => string.Equals(q, TemperatureUnit, StringComparison.OrdinalIgnoreCase)
                  || string.Equals(q, PressureUnit, StringComparison.OrdinalIgnoreCase)
                  || string.Equals(q, EnergyUnit, StringComparison.OrdinalIgnoreCase)
        };
    }

    public override string ToString()
        => $"{(IsSI ? "SI" : "Eng")} {MassBasis} {TemperatureUnit} {PressureUnit} {EnergyUnit} {(TrigInDegrees ? "Deg" : "Rad")}";
}

/// <summary>
/// 7-component SI base dimension vector with linear scale and optional affine temperature offset.
/// Exponents: L (m), M (kg), T (s), I (A), Theta (K), N (mol), J (cd).
/// </summary>
public readonly record struct DimensionVector(
    int L, int M, int T, int I, int Theta, int N, int J,
    double ScaleToSI = 1.0,
    bool IsAffineTemperature = false,
    double OffsetToKelvin = 0.0)
{
    public static readonly DimensionVector Dimensionless = new(0, 0, 0, 0, 0, 0, 0, 1.0);

    public bool IsDimensionless => L == 0 && M == 0 && T == 0 && I == 0 && Theta == 0 && N == 0 && J == 0;

    public bool HasSameDimensions(DimensionVector other)
        => L == other.L && M == other.M && T == other.T && I == other.I
        && Theta == other.Theta && N == other.N && J == other.J;

    public DimensionVector Multiply(DimensionVector o)
        => new(L + o.L, M + o.M, T + o.T, I + o.I, Theta + o.Theta, N + o.N, J + o.J, ScaleToSI * o.ScaleToSI);

    public DimensionVector Divide(DimensionVector o)
        => new(L - o.L, M - o.M, T - o.T, I - o.I, Theta - o.Theta, N - o.N, J - o.J, ScaleToSI / o.ScaleToSI);

    public DimensionVector Power(int exp)
        => new(L * exp, M * exp, T * exp, I * exp, Theta * exp, N * exp, J * exp, Math.Pow(ScaleToSI, exp));

    public string FormatDimensions()
    {
        if (IsDimensionless) return "dimensionless";
        var parts = new List<string>();
        void Add(string sym, int exp)
        {
            if (exp == 0) return;
            parts.Add(exp == 1 ? sym : $"{sym}^{exp}");
        }
        Add("m", L); Add("kg", M); Add("s", T); Add("A", I); Add("K", Theta); Add("mol", N); Add("cd", J);
        return string.Join("*", parts);
    }
}

/// <summary>
/// Parses arbitrary EES compound unit strings (e.g., "W/m^2-K", "kJ/kg-K", "Btu/lbm-R",
/// "ft^2/s^2", "m/s^2", "C", "psia") into DimensionVectors and computes exact conversion factors.
/// </summary>
public static class DimensionalUnits
{
    private static readonly Dictionary<string, DimensionVector> BaseUnits =
        new(StringComparer.Ordinal)
        {
            // Dimensionless & Angles
            ["-"] = DimensionVector.Dimensionless,
            ["1"] = DimensionVector.Dimensionless,
            ["none"] = DimensionVector.Dimensionless,
            ["dimensionless"] = DimensionVector.Dimensionless,
            ["%"] = new(0, 0, 0, 0, 0, 0, 0, 0.01),
            ["rad"] = DimensionVector.Dimensionless,
            ["deg"] = new(0, 0, 0, 0, 0, 0, 0, Math.PI / 180.0),
            ["rev"] = new(0, 0, 0, 0, 0, 0, 0, 2.0 * Math.PI),

            // Length
            ["m"] = new(1, 0, 0, 0, 0, 0, 0, 1.0),
            ["km"] = new(1, 0, 0, 0, 0, 0, 0, 1000.0),
            ["cm"] = new(1, 0, 0, 0, 0, 0, 0, 0.01),
            ["mm"] = new(1, 0, 0, 0, 0, 0, 0, 0.001),
            ["um"] = new(1, 0, 0, 0, 0, 0, 0, 1e-6),
            ["nm"] = new(1, 0, 0, 0, 0, 0, 0, 1e-9),
            ["ft"] = new(1, 0, 0, 0, 0, 0, 0, 0.3048),
            ["in"] = new(1, 0, 0, 0, 0, 0, 0, 0.0254),
            ["yd"] = new(1, 0, 0, 0, 0, 0, 0, 0.9144),
            ["mi"] = new(1, 0, 0, 0, 0, 0, 0, 1609.344),
            ["mile"] = new(1, 0, 0, 0, 0, 0, 0, 1609.344),

            // Area & Volume
            ["ha"] = new(2, 0, 0, 0, 0, 0, 0, 1e4),
            ["acre"] = new(2, 0, 0, 0, 0, 0, 0, 4046.8564224),
            ["L"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["l"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["mL"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["ml"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["cc"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["gal"] = new(3, 0, 0, 0, 0, 0, 0, 0.003785411784),

            // Mass
            ["kg"] = new(0, 1, 0, 0, 0, 0, 0, 1.0),
            ["g"] = new(0, 1, 0, 0, 0, 0, 0, 1e-3),
            ["mg"] = new(0, 1, 0, 0, 0, 0, 0, 1e-6),
            ["tonne"] = new(0, 1, 0, 0, 0, 0, 0, 1000.0),
            ["lbm"] = new(0, 1, 0, 0, 0, 0, 0, 0.45359237),
            ["lb_m"] = new(0, 1, 0, 0, 0, 0, 0, 0.45359237),
            ["oz"] = new(0, 1, 0, 0, 0, 0, 0, 0.028349523125),
            ["slug"] = new(0, 1, 0, 0, 0, 0, 0, 14.5939029372),
            ["ton"] = new(0, 1, 0, 0, 0, 0, 0, 907.18474),

            // Time & Frequency
            ["s"] = new(0, 0, 1, 0, 0, 0, 0, 1.0),
            ["sec"] = new(0, 0, 1, 0, 0, 0, 0, 1.0),
            ["ms"] = new(0, 0, 1, 0, 0, 0, 0, 1e-3),
            ["us"] = new(0, 0, 1, 0, 0, 0, 0, 1e-6),
            ["min"] = new(0, 0, 1, 0, 0, 0, 0, 60.0),
            ["h"] = new(0, 0, 1, 0, 0, 0, 0, 3600.0),
            ["hr"] = new(0, 0, 1, 0, 0, 0, 0, 3600.0),
            ["day"] = new(0, 0, 1, 0, 0, 0, 0, 86400.0),
            ["yr"] = new(0, 0, 1, 0, 0, 0, 0, 31557600.0),
            ["Hz"] = new(0, 0, -1, 0, 0, 0, 0, 1.0),
            ["kHz"] = new(0, 0, -1, 0, 0, 0, 0, 1e3),
            ["MHz"] = new(0, 0, -1, 0, 0, 0, 0, 1e6),
            ["rpm"] = new(0, 0, -1, 0, 0, 0, 0, 2.0 * Math.PI / 60.0),

            // Temperature (Note: C/F behave as delta-K / delta-R inside compound units like W/m-C)
            ["K"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 0.0),
            ["C"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 273.15),
            ["°C"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 273.15),
            ["R"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 0.0),
            ["F"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 459.67 * 5.0 / 9.0),
            ["°F"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 459.67 * 5.0 / 9.0),
            ["DeltaK"] = new(0, 0, 0, 0, 1, 0, 0, 1.0),
            ["DeltaC"] = new(0, 0, 0, 0, 1, 0, 0, 1.0),
            ["DeltaF"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0),
            ["DeltaR"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0),

            // Force
            ["N"] = new(1, 1, -2, 0, 0, 0, 0, 1.0),
            ["kN"] = new(1, 1, -2, 0, 0, 0, 0, 1e3),
            ["MN"] = new(1, 1, -2, 0, 0, 0, 0, 1e6),
            ["lbf"] = new(1, 1, -2, 0, 0, 0, 0, 4.4482216152605),
            ["lb_f"] = new(1, 1, -2, 0, 0, 0, 0, 4.4482216152605),
            ["dyne"] = new(1, 1, -2, 0, 0, 0, 0, 1e-5),
            ["kgf"] = new(1, 1, -2, 0, 0, 0, 0, 9.80665),

            // Pressure
            ["Pa"] = new(-1, 1, -2, 0, 0, 0, 0, 1.0),
            ["kPa"] = new(-1, 1, -2, 0, 0, 0, 0, 1e3),
            ["MPa"] = new(-1, 1, -2, 0, 0, 0, 0, 1e6),
            ["GPa"] = new(-1, 1, -2, 0, 0, 0, 0, 1e9),
            ["bar"] = new(-1, 1, -2, 0, 0, 0, 0, 1e5),
            ["mbar"] = new(-1, 1, -2, 0, 0, 0, 0, 100.0),
            ["atm"] = new(-1, 1, -2, 0, 0, 0, 0, 101325.0),
            ["psi"] = new(-1, 1, -2, 0, 0, 0, 0, 6894.757293168),
            ["psia"] = new(-1, 1, -2, 0, 0, 0, 0, 6894.757293168),
            ["psig"] = new(-1, 1, -2, 0, 0, 0, 0, 6894.757293168),
            ["mmHg"] = new(-1, 1, -2, 0, 0, 0, 0, 133.322387415),
            ["torr"] = new(-1, 1, -2, 0, 0, 0, 0, 133.322368421),

            // Energy
            ["J"] = new(2, 1, -2, 0, 0, 0, 0, 1.0),
            ["kJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e3),
            ["MJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e6),
            ["GJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e9),
            ["Wh"] = new(2, 1, -2, 0, 0, 0, 0, 3600.0),
            ["kWh"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e6),
            ["cal"] = new(2, 1, -2, 0, 0, 0, 0, 4.184),
            ["kcal"] = new(2, 1, -2, 0, 0, 0, 0, 4184.0),
            ["Btu"] = new(2, 1, -2, 0, 0, 0, 0, 1055.05585262),
            ["BTU"] = new(2, 1, -2, 0, 0, 0, 0, 1055.05585262),
            ["eV"] = new(2, 1, -2, 0, 0, 0, 0, 1.602176634e-19),

            // Power
            ["W"] = new(2, 1, -3, 0, 0, 0, 0, 1.0),
            ["mW"] = new(2, 1, -3, 0, 0, 0, 0, 1e-3),
            ["kW"] = new(2, 1, -3, 0, 0, 0, 0, 1e3),
            ["MW"] = new(2, 1, -3, 0, 0, 0, 0, 1e6),
            ["GW"] = new(2, 1, -3, 0, 0, 0, 0, 1e9),
            ["hp"] = new(2, 1, -3, 0, 0, 0, 0, 745.69987158227),
            ["ton_ref"] = new(2, 1, -3, 0, 0, 0, 0, 3516.852842),

            // Velocity & Viscosity
            ["mph"] = new(1, 0, -1, 0, 0, 0, 0, 0.44704),
            ["knot"] = new(1, 0, -1, 0, 0, 0, 0, 0.5144444444),
            ["cP"] = new(-1, 1, -1, 0, 0, 0, 0, 1e-3),
            ["P"] = new(-1, 1, -1, 0, 0, 0, 0, 0.1),
            ["cSt"] = new(2, 0, -1, 0, 0, 0, 0, 1e-6),

            // Electrical & Amount of substance
            ["A"] = new(0, 0, 0, 1, 0, 0, 0, 1.0),
            ["mA"] = new(0, 0, 0, 1, 0, 0, 0, 1e-3),
            ["V"] = new(2, 1, -3, -1, 0, 0, 0, 1.0),
            ["mV"] = new(2, 1, -3, -1, 0, 0, 0, 1e-3),
            ["kV"] = new(2, 1, -3, -1, 0, 0, 0, 1e3),
            ["ohm"] = new(2, 1, -3, -2, 0, 0, 0, 1.0),
            ["kohm"] = new(2, 1, -3, -2, 0, 0, 0, 1e3),
            ["Mohm"] = new(2, 1, -3, -2, 0, 0, 0, 1e6),
            ["F_cap"] = new(-2, -1, 4, 2, 0, 0, 0, 1.0),
            ["uF"] = new(-2, -1, 4, 2, 0, 0, 0, 1e-6),
            ["H"] = new(2, 1, -2, -2, 0, 0, 0, 1.0),
            ["C_chg"] = new(0, 0, 1, 1, 0, 0, 0, 1.0),
            ["mol"] = new(0, 0, 0, 0, 0, 1, 0, 1.0),
            ["kmol"] = new(0, 0, 0, 0, 0, 1, 0, 1000.0),
            ["lbmol"] = new(0, 0, 0, 0, 0, 1, 0, 453.59237),
            ["cd"] = new(0, 0, 0, 0, 0, 0, 1, 1.0),
        };

    // Case-insensitive fallback map for convenience when exact case misses
    private static readonly Dictionary<string, DimensionVector> CaseInsensitiveUnits = BuildCaseInsensitive();

    private static Dictionary<string, DimensionVector> BuildCaseInsensitive()
    {
        var map = new Dictionary<string, DimensionVector>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in BaseUnits)
            map.TryAdd(kvp.Key, kvp.Value);
        return map;
    }

    /// <summary>
    /// Parses an EES compound unit string (e.g., "W/m^2-K", "kJ/kg-K", "m^2/s^2", "Btu/hr-ft^2-F").
    /// In EES notation, everything after '/' belongs to the denominator (so W/m^2-K means W / (m^2 * K)).
    /// </summary>
    public static bool TryParse(string unitStr, out DimensionVector result)
    {
        result = DimensionVector.Dimensionless;
        if (string.IsNullOrWhiteSpace(unitStr)) return false;

        string s = unitStr.Trim()
            .Replace("²", "^2")
            .Replace("³", "^3")
            .Replace("·", "*")
            .Replace("•", "*")
            .Replace("°", "");

        if (s.StartsWith('[') && s.EndsWith(']')) s = s[1..^1].Trim();
        if (string.IsNullOrEmpty(s)) return false;

        // Direct lookup first (preserves affine temperature flags)
        if (LookupAtom(s, out var direct))
        {
            result = direct;
            return true;
        }

        // Split on top-level '/' — EES convention: num / denom1 / denom2 ...
        var slashParts = SplitTopLevel(s, '/');
        if (slashParts.Count == 0) return false;

        if (!TryParseProduct(slashParts[0], out var acc)) return false;
        for (int i = 1; i < slashParts.Count; i++)
        {
            if (!TryParseProduct(slashParts[i], out var denom)) return false;
            acc = acc.Divide(denom);
        }

        // Compound units are never affine temperatures
        result = acc with { IsAffineTemperature = false, OffsetToKelvin = 0.0 };
        return true;
    }

    public static DimensionVector Parse(string unitStr)
    {
        if (TryParse(unitStr, out var v)) return v;
        throw new ArgumentException($"Unrecognized unit string '{unitStr}'.");
    }

    public static double ConvertFactor(string fromUnit, string toUnit)
    {
        var from = Parse(fromUnit);
        var to = Parse(toUnit);
        if (!from.HasSameDimensions(to))
        {
            throw new ArgumentException(
                $"Units '{fromUnit}' ({from.FormatDimensions()}) and '{toUnit}' ({to.FormatDimensions()}) are not compatible for conversion.");
        }
        return from.ScaleToSI / to.ScaleToSI;
    }

    public static double ConvertTemperature(string fromUnit, string toUnit, double value)
    {
        double kelvin = NormalizeTempUnit(fromUnit) switch
        {
            "K" => value,
            "C" => value + 273.15,
            "R" => value * 5.0 / 9.0,
            "F" => (value + 459.67) * 5.0 / 9.0,
            _ => throw new ArgumentException($"Unsupported temperature unit '{fromUnit}'. Expected C, K, F, or R.")
        };

        return NormalizeTempUnit(toUnit) switch
        {
            "K" => kelvin,
            "C" => kelvin - 273.15,
            "R" => kelvin * 9.0 / 5.0,
            "F" => kelvin * 9.0 / 5.0 - 459.67,
            _ => throw new ArgumentException($"Unsupported temperature unit '{toUnit}'. Expected C, K, F, or R.")
        };
    }

    private static string NormalizeTempUnit(string u) => u.Trim().Replace("°", "").ToUpperInvariant();

    private static bool TryParseProduct(string part, out DimensionVector result)
    {
        result = DimensionVector.Dimensionless;
        part = part.Trim();
        if (part.StartsWith('(') && part.EndsWith(')') && IsBalancedParens(part[1..^1]))
            part = part[1..^1].Trim();

        // Split on '*' or '-' (outside exponent signs like ^-2) or whitespace
        var factors = SplitFactors(part);
        if (factors.Count == 0) return false;

        var acc = DimensionVector.Dimensionless;
        foreach (var f in factors)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            if (!TryParsePower(f.Trim(), out var fv)) return false;
            acc = acc.Multiply(fv);
        }
        result = acc;
        return true;
    }

    private static bool TryParsePower(string factor, out DimensionVector result)
    {
        result = DimensionVector.Dimensionless;
        int exp = 1;
        string basePart = factor;

        int caret = factor.IndexOf('^');
        if (caret >= 0)
        {
            basePart = factor[..caret].Trim();
            string expPart = factor[(caret + 1)..].Trim();
            if (!int.TryParse(expPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out exp))
                return false;
        }
        else if (factor.Length > 1 && char.IsDigit(factor[^1]) && !double.TryParse(factor, out _))
        {
            // Support EES shorthand like m2, s2, ft3
            int split = factor.Length - 1;
            while (split > 0 && char.IsDigit(factor[split - 1])) split--;
            string maybeBase = factor[..split];
            string maybeExp = factor[split..];
            if (LookupAtom(maybeBase, out _) && int.TryParse(maybeExp, out int shorthandExp))
            {
                basePart = maybeBase;
                exp = shorthandExp;
            }
        }

        if (basePart.StartsWith('(') && basePart.EndsWith(')'))
        {
            if (!TryParse(basePart[1..^1], out var inner)) return false;
            result = inner.Power(exp);
            return true;
        }

        if (double.TryParse(basePart, NumberStyles.Any, CultureInfo.InvariantCulture, out double numScale))
        {
            result = new DimensionVector(0, 0, 0, 0, 0, 0, 0, Math.Pow(numScale, exp));
            return true;
        }

        if (!LookupAtom(basePart, out var atom)) return false;
        result = atom.Power(exp);
        return true;
    }

    private static bool LookupAtom(string name, out DimensionVector vec)
    {
        if (BaseUnits.TryGetValue(name, out vec)) return true;
        if (CaseInsensitiveUnits.TryGetValue(name, out vec)) return true;
        return false;
    }

    private static List<string> SplitTopLevel(string s, char sep)
    {
        var list = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') depth--;
            else if (s[i] == sep && depth == 0)
            {
                list.Add(s[start..i]);
                start = i + 1;
            }
        }
        list.Add(s[start..]);
        return list;
    }

    private static List<string> SplitFactors(string s)
    {
        var list = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (depth == 0 && (c == '*' || c == ' ' || (c == '-' && i > start && s[i - 1] != '^')))
            {
                if (i > start) list.Add(s[start..i]);
                start = i + 1;
            }
        }
        if (start < s.Length) list.Add(s[start..]);
        return list;
    }

    private static bool IsBalancedParens(string s)
    {
        int d = 0;
        foreach (char c in s)
        {
            if (c == '(') d++;
            else if (c == ')') { d--; if (d < 0) return false; }
        }
        return d == 0;
    }
}

public sealed record UnitCheckIssue(int Line, string Equation, string Message, string? Suggestion = null);

public sealed class UnitCheckReport
{
    public List<UnitCheckIssue> Issues { get; } = new();
    public int EquationsChecked { get; set; }
    public bool IsConsistent => Issues.Count == 0;
}

/// <summary>
/// Static dimensional-homogeneity checker over the AST (PLAN.md Phase 4).
/// Never interferes with numeric solving; reports exact 1-based line numbers
/// for every dimensional mismatch or scale factor warning.
/// </summary>
public static class UnitChecker
{
    public static UnitCheckReport Check(
        IEnumerable<EquationNode> equations,
        IReadOnlyDictionary<string, string> variableUnits)
    {
        var report = new UnitCheckReport();
        var dims = new Dictionary<string, DimensionVector>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in variableUnits)
        {
            if (DimensionalUnits.TryParse(kvp.Value, out var dv))
                dims[kvp.Key] = dv;
        }

        // Propagate inferred dimensions iteratively (up to 4 passes for chained definitions)
        var eqList = equations.ToList();
        for (int pass = 0; pass < 4; pass++)
        {
            bool changed = false;
            foreach (var eq in eqList)
            {
                if (eq.LeftHandSide is VariableNode lv && !dims.ContainsKey(lv.Name))
                {
                    var rhsDim = InferDimension(eq.RightHandSide, dims, null);
                    if (rhsDim.HasValue)
                    {
                        dims[lv.Name] = rhsDim.Value;
                        changed = true;
                    }
                }
            }
            if (!changed) break;
        }

        foreach (var eq in eqList)
        {
            report.EquationsChecked++;
            var localIssues = new List<UnitCheckIssue>();
            var lhs = InferDimension(eq.LeftHandSide, dims, localIssues, eq);
            var rhs = InferDimension(eq.RightHandSide, dims, localIssues, eq);

            foreach (var issue in localIssues)
                report.Issues.Add(issue);

            if (lhs.HasValue && rhs.HasValue && !lhs.Value.HasSameDimensions(rhs.Value))
            {
                report.Issues.Add(new UnitCheckIssue(
                    eq.Line,
                    eq.ToString(),
                    $"Dimensional mismatch at line {eq.Line}: LHS has dimensions [{lhs.Value.FormatDimensions()}] while RHS has [{rhs.Value.FormatDimensions()}].",
                    "Check missing physical constants or unit conversion factors."));
            }
        }

        return report;
    }

    private static DimensionVector? InferDimension(
        ExpressionNode node,
        Dictionary<string, DimensionVector> dims,
        List<UnitCheckIssue>? issues,
        EquationNode? contextEq = null)
    {
        switch (node)
        {
            case NumberNode num:
                if (!string.IsNullOrWhiteSpace(num.UnitAnnotation) &&
                    DimensionalUnits.TryParse(num.UnitAnnotation, out var nv))
                    return nv;
                return null; // Unannotated numeric constant is dimensionally polymorphic

            case VariableNode v:
                return dims.TryGetValue(v.Name, out var vd) ? vd : null;

            case UnaryOperationNode u:
                return InferDimension(u.Operand, dims, issues, contextEq);

            case BinaryOperationNode b:
                var ld = InferDimension(b.Left, dims, issues, contextEq);
                var rd = InferDimension(b.Right, dims, issues, contextEq);
                switch (b.Operator)
                {
                    case BinaryOperator.Add:
                    case BinaryOperator.Subtract:
                        if (ld.HasValue && rd.HasValue && !ld.Value.HasSameDimensions(rd.Value))
                        {
                            issues?.Add(new UnitCheckIssue(
                                b.Line > 0 ? b.Line : (contextEq?.Line ?? 0),
                                contextEq?.ToString() ?? b.ToString(),
                                $"Cannot add/subtract incompatible dimensions [{ld.Value.FormatDimensions()}] and [{rd.Value.FormatDimensions()}]."));
                            return null;
                        }
                        return ld ?? rd;

                    case BinaryOperator.Multiply:
                        if (ld.HasValue && rd.HasValue) return ld.Value.Multiply(rd.Value);
                        return ld ?? rd;

                    case BinaryOperator.Divide:
                        if (ld.HasValue && rd.HasValue) return ld.Value.Divide(rd.Value);
                        if (ld.HasValue) return ld.Value;
                        if (rd.HasValue) return DimensionVector.Dimensionless.Divide(rd.Value);
                        return null;

                    case BinaryOperator.Power:
                        if (ld.HasValue && b.Right is NumberNode expNum && Math.Abs(expNum.Value - Math.Round(expNum.Value)) < 1e-9)
                            return ld.Value.Power((int)Math.Round(expNum.Value));
                        return null;
                }
                return null;

            case FunctionCallNode fn:
                string name = fn.FunctionName.ToUpperInvariant();
                if (name == "CONVERT" && fn.Arguments.Count == 2)
                {
                    // CONVERT('from', 'to') has dimensionless ratio of same-dimension units (scales to target)
                    string? fStr = ExtractUnitArgText(fn.Arguments[0]);
                    string? tStr = ExtractUnitArgText(fn.Arguments[1]);
                    if (fStr != null && tStr != null &&
                        DimensionalUnits.TryParse(fStr, out var fd) &&
                        DimensionalUnits.TryParse(tStr, out var td))
                    {
                        if (!fd.HasSameDimensions(td))
                        {
                            issues?.Add(new UnitCheckIssue(
                                fn.Line > 0 ? fn.Line : (contextEq?.Line ?? 0),
                                contextEq?.ToString() ?? fn.ToString(),
                                $"Incompatible units in CONVERT('{fStr}', '{tStr}'): [{fd.FormatDimensions()}] vs [{td.FormatDimensions()}]."));
                        }
                        return td.Divide(fd);
                    }
                    return DimensionVector.Dimensionless;
                }
                if (name == "CONVERTTEMP" && fn.Arguments.Count == 3)
                {
                    string? tStr = ExtractUnitArgText(fn.Arguments[1]);
                    if (tStr != null && DimensionalUnits.TryParse(tStr, out var td)) return td;
                    return new DimensionVector(0, 0, 0, 0, 1, 0, 0);
                }
                if (name is "SIN" or "COS" or "TAN" or "EXP" or "LN" or "LOG" or "LOG10" or "SINH" or "COSH" or "TANH" or "ERF" or "ERFC")
                    return DimensionVector.Dimensionless;
                if (name == "SQRT" && fn.Arguments.Count == 1)
                {
                    var inner = InferDimension(fn.Arguments[0], dims, issues, contextEq);
                    if (inner.HasValue &&
                        inner.Value.L % 2 == 0 && inner.Value.M % 2 == 0 && inner.Value.T % 2 == 0 &&
                        inner.Value.I % 2 == 0 && inner.Value.Theta % 2 == 0 && inner.Value.N % 2 == 0 && inner.Value.J % 2 == 0)
                    {
                        return new DimensionVector(
                            inner.Value.L / 2, inner.Value.M / 2, inner.Value.T / 2,
                            inner.Value.I / 2, inner.Value.Theta / 2, inner.Value.N / 2, inner.Value.J / 2,
                            Math.Sqrt(inner.Value.ScaleToSI));
                    }
                    return null;
                }
                if (name is "ABS" or "MIN" or "MAX" or "ROUND" or "CEIL" or "FLOOR" or "TRUNC" && fn.Arguments.Count >= 1)
                    return InferDimension(fn.Arguments[0], dims, issues, contextEq);
                return null;

            default:
                return null;
        }
    }

    public static string? ExtractUnitArgText(ExpressionNode arg)
    {
        return arg switch
        {
            StringLiteralNode sl => sl.Value,
            VariableNode v => v.Name,
            NumberNode n => n.Value.ToString(CultureInfo.InvariantCulture),
            BinaryOperationNode b => $"{ExtractUnitArgText(b.Left)}{(b.Operator switch { BinaryOperator.Divide => "/", BinaryOperator.Multiply => "*", BinaryOperator.Power => "^", BinaryOperator.Subtract => "-", BinaryOperator.Add => "+", _ => "" })}{ExtractUnitArgText(b.Right)}",
            _ => null
        };
    }
}
