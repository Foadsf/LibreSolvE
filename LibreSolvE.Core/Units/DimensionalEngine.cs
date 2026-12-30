// LibreSolvE.Core/Units/DimensionalEngine.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Properties;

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

    /// <summary>Reference states chosen with $Reference: fluid key → DFT, NBP, ASH or IIR.</summary>
    public Dictionary<string, string> ReferenceStates { get; } = new(StringComparer.OrdinalIgnoreCase);

    public UnitSystemConfig Copy()
    {
        var copy = new UnitSystemConfig { IsSI = IsSI, TemperatureUnit = TemperatureUnit, PressureUnit = PressureUnit, EnergyUnit = EnergyUnit, MassBasis = MassBasis, TrigInDegrees = TrigInDegrees };
        foreach (var (fluid, state) in ReferenceStates) copy.ReferenceStates[fluid] = state;
        return copy;
    }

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

    private static readonly System.Text.RegularExpressions.Regex Directive = new(@"(?im)^[ \t]*\$UnitSystem\b[^\r\n{""/]*?(?=[ \t]*(?:[\r\n{""/]|\z))");

    /// <summary>True when the equations choose the units themselves, which then counts more than what the file says.</summary>
    public static bool IsChosenIn(string equations) => Directive.IsMatch(equations);

    /// <summary>The equations with these units in their (last) $UnitSystem line, or in a new first line.</summary>
    public string WriteInto(string equations)
    {
        var last = Directive.Matches(equations).LastOrDefault();
        return last == null ? $"$UnitSystem {this}\n{equations}" : equations[..last.Index] + $"$UnitSystem {this}" + equations[(last.Index + last.Length)..];
    }

    public override string ToString()
        => $"{(IsSI ? "SI" : "Eng")} {MassBasis} {TemperatureUnit} {PressureUnit} {EnergyUnit} {(TrigInDegrees ? "Deg" : "Rad")}";
}

/// <summary>
/// 7-component SI base dimension vector with exact rational exponents, linear scale,
/// and optional affine temperature offset.
/// Exponents: L (m), M (kg), T (s), I (A), Theta (K), N (mol), J (cd).
/// Supports integer AND exact fractional powers (e.g., sqrt(g*L), R_h^(2/3)).
/// </summary>
public readonly struct DimensionVector : IEquatable<DimensionVector>
{
    public ExactRational RL { get; }
    public ExactRational RM { get; }
    public ExactRational RT { get; }
    public ExactRational RI { get; }
    public ExactRational RTheta { get; }
    public ExactRational RN { get; }
    public ExactRational RJ { get; }

    public int L => RL.ToIntRounded();
    public int M => RM.ToIntRounded();
    public int T => RT.ToIntRounded();
    public int I => RI.ToIntRounded();
    public int Theta => RTheta.ToIntRounded();
    public int N => RN.ToIntRounded();
    public int J => RJ.ToIntRounded();

    public double ScaleToSI { get; }
    public bool IsAffineTemperature { get; }
    public double OffsetToKelvin { get; }

    public static readonly DimensionVector Dimensionless = new(0, 0, 0, 0, 0, 0, 0, 1.0);

    public DimensionVector(
        int l, int m, int t, int i, int theta, int n, int j,
        double scaleToSI = 1.0,
        bool isAffineTemperature = false,
        double offsetToKelvin = 0.0)
        : this((ExactRational)l, (ExactRational)m, (ExactRational)t, (ExactRational)i, (ExactRational)theta, (ExactRational)n, (ExactRational)j,
               scaleToSI, isAffineTemperature, offsetToKelvin)
    { }

    public DimensionVector(
        ExactRational l, ExactRational m, ExactRational t, ExactRational i, ExactRational theta, ExactRational n, ExactRational j,
        double scaleToSI = 1.0,
        bool isAffineTemperature = false,
        double offsetToKelvin = 0.0)
    {
        RL = l; RM = m; RT = t; RI = i; RTheta = theta; RN = n; RJ = j;
        ScaleToSI = scaleToSI;
        IsAffineTemperature = isAffineTemperature;
        OffsetToKelvin = offsetToKelvin;
    }

    public DimensionVector WithNonAffine() => new(RL, RM, RT, RI, RTheta, RN, RJ, ScaleToSI, false, 0.0);

    public bool IsDimensionless
        => RL.IsZero && RM.IsZero && RT.IsZero && RI.IsZero && RTheta.IsZero && RN.IsZero && RJ.IsZero;

    public bool HasIntegerExponents
        => RL.IsInteger && RM.IsInteger && RT.IsInteger && RI.IsInteger && RTheta.IsInteger && RN.IsInteger && RJ.IsInteger;

    public ExactRational[] AsRationalArray() => new[] { RL, RM, RT, RI, RTheta, RN, RJ };

    public bool HasSameDimensions(DimensionVector other)
        => RL == other.RL && RM == other.RM && RT == other.RT && RI == other.RI
        && RTheta == other.RTheta && RN == other.RN && RJ == other.RJ;

    public bool HasSameScale(DimensionVector other, double relTol = 1e-5)
    {
        if (!HasSameDimensions(other)) return false;
        double denom = Math.Max(Math.Abs(ScaleToSI), Math.Abs(other.ScaleToSI));
        if (denom < 1e-30) return true;
        return Math.Abs(ScaleToSI - other.ScaleToSI) / denom <= relTol;
    }

    public DimensionVector Multiply(DimensionVector o)
        => new(RL + o.RL, RM + o.RM, RT + o.RT, RI + o.RI, RTheta + o.RTheta, RN + o.RN, RJ + o.RJ, ScaleToSI * o.ScaleToSI);

    public DimensionVector Divide(DimensionVector o)
        => new(RL - o.RL, RM - o.RM, RT - o.RT, RI - o.RI, RTheta - o.RTheta, RN - o.RN, RJ - o.RJ, ScaleToSI / o.ScaleToSI);

    public DimensionVector Power(int exp) => Power((ExactRational)exp);

    public DimensionVector Power(ExactRational exp)
        => new(RL * exp, RM * exp, RT * exp, RI * exp, RTheta * exp, RN * exp, RJ * exp, Math.Pow(ScaleToSI, exp.ToDouble()));

    public DimensionVector Sqrt() => Power(new ExactRational(1, 2));

    /// <summary>Converts a scalar value expressed in this unit to coherent SI base units.</summary>
    public double ToSI(double value)
        => IsAffineTemperature ? value * ScaleToSI + OffsetToKelvin : value * ScaleToSI;

    /// <summary>Converts a scalar value from coherent SI base units into this unit.</summary>
    public double FromSI(double siValue)
        => IsAffineTemperature ? (siValue - OffsetToKelvin) / ScaleToSI : siValue / ScaleToSI;

    public string FormatDimensions()
    {
        if (IsDimensionless) return "dimensionless";
        var parts = new List<string>();
        void Add(string sym, ExactRational exp)
        {
            if (exp.IsZero) return;
            parts.Add(exp == ExactRational.One ? sym : $"{sym}^{exp}");
        }
        Add("m", RL); Add("kg", RM); Add("s", RT); Add("A", RI); Add("K", RTheta); Add("mol", RN); Add("cd", RJ);
        return string.Join("*", parts);
    }

    public string FormatBaseSignature()
    {
        if (IsDimensionless) return "1";
        var parts = new List<string>();
        void Add(string sym, ExactRational exp)
        {
            if (exp.IsZero) return;
            parts.Add(exp == ExactRational.One ? sym : $"{sym}^{exp}");
        }
        Add("L", RL); Add("M", RM); Add("T", RT); Add("I", RI); Add("Θ", RTheta); Add("N", RN); Add("J", RJ);
        return string.Join("·", parts);
    }

    public bool Equals(DimensionVector other)
        => HasSameDimensions(other) && Math.Abs(ScaleToSI - other.ScaleToSI) < 1e-12
           && IsAffineTemperature == other.IsAffineTemperature && Math.Abs(OffsetToKelvin - other.OffsetToKelvin) < 1e-12;

    public override bool Equals(object? obj) => obj is DimensionVector d && Equals(d);
    public override int GetHashCode() => HashCode.Combine(RL, RM, RT, RI, RTheta, RN, RJ);
    public override string ToString() => FormatDimensions();
}

/// <summary>
/// Parses arbitrary EES compound unit strings (e.g., "W/m^2-K", "kJ/kg-K", "Btu/lbm-R",
/// "ft^2/s^2", "m/s^2", "C", "psia", "S/m", "Tesla") into DimensionVectors,
/// formats canonical derived engineering units, and computes exact conversion factors.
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
            ["dm"] = new(1, 0, 0, 0, 0, 0, 0, 0.1),
            ["cm"] = new(1, 0, 0, 0, 0, 0, 0, 0.01),
            ["mm"] = new(1, 0, 0, 0, 0, 0, 0, 0.001),
            ["um"] = new(1, 0, 0, 0, 0, 0, 0, 1e-6),
            ["nm"] = new(1, 0, 0, 0, 0, 0, 0, 1e-9),
            ["ft"] = new(1, 0, 0, 0, 0, 0, 0, 0.3048),
            ["in"] = new(1, 0, 0, 0, 0, 0, 0, 0.0254),
            ["yd"] = new(1, 0, 0, 0, 0, 0, 0, 0.9144),
            ["mi"] = new(1, 0, 0, 0, 0, 0, 0, 1609.344),
            ["mile"] = new(1, 0, 0, 0, 0, 0, 0, 1609.344),
            ["miles"] = new(1, 0, 0, 0, 0, 0, 0, 1609.344),
            ["Angstrom"] = new(1, 0, 0, 0, 0, 0, 0, 1e-10),
            ["micron"] = new(1, 0, 0, 0, 0, 0, 0, 1e-6),
            ["micrometer"] = new(1, 0, 0, 0, 0, 0, 0, 1e-6),
            ["millimeter"] = new(1, 0, 0, 0, 0, 0, 0, 1e-3),
            ["nanometer"] = new(1, 0, 0, 0, 0, 0, 0, 1e-9),
            ["meter"] = new(1, 0, 0, 0, 0, 0, 0, 1.0),
            ["metre"] = new(1, 0, 0, 0, 0, 0, 0, 1.0),
            ["inch"] = new(1, 0, 0, 0, 0, 0, 0, 0.0254),
            ["mil"] = new(1, 0, 0, 0, 0, 0, 0, 2.54e-5),
            ["yd"] = new(1, 0, 0, 0, 0, 0, 0, 0.9144),
            ["yard"] = new(1, 0, 0, 0, 0, 0, 0, 0.9144),
            ["fathom"] = new(1, 0, 0, 0, 0, 0, 0, 1.8288),
            ["rod"] = new(1, 0, 0, 0, 0, 0, 0, 5.0292),
            ["furlong"] = new(1, 0, 0, 0, 0, 0, 0, 201.168),
            ["league"] = new(1, 0, 0, 0, 0, 0, 0, 5556.0),

            // Area & Volume
            ["ha"] = new(2, 0, 0, 0, 0, 0, 0, 1e4),
            ["hectare"] = new(2, 0, 0, 0, 0, 0, 0, 1e4),
            ["acre"] = new(2, 0, 0, 0, 0, 0, 0, 4046.8564224),
            ["barn"] = new(2, 0, 0, 0, 0, 0, 0, 1e-28),
            ["L"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["l"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["liter"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["liters"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["litre"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["litres"] = new(3, 0, 0, 0, 0, 0, 0, 1e-3),
            ["mL"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["ml"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["milliliter"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["microliter"] = new(3, 0, 0, 0, 0, 0, 0, 1e-9),
            ["cc"] = new(3, 0, 0, 0, 0, 0, 0, 1e-6),
            ["gal"] = new(3, 0, 0, 0, 0, 0, 0, 0.003785411784),
            ["gallon"] = new(3, 0, 0, 0, 0, 0, 0, 0.003785411784),
            ["quart"] = new(3, 0, 0, 0, 0, 0, 0, 0.000946352946),
            ["pint"] = new(3, 0, 0, 0, 0, 0, 0, 0.000473176473),
            ["ozv"] = new(3, 0, 0, 0, 0, 0, 0, 2.95735296e-5),
            ["bbl"] = new(3, 0, 0, 0, 0, 0, 0, 0.158987294928),
            ["Bu"] = new(3, 0, 0, 0, 0, 0, 0, 0.03523907),
            ["cfm"] = new(3, 0, -1, 0, 0, 0, 0, 0.028316846592 / 60.0),
            ["gpm"] = new(3, 0, -1, 0, 0, 0, 0, 0.003785411784 / 60.0),
            ["gph"] = new(3, 0, -1, 0, 0, 0, 0, 0.003785411784 / 3600.0),
            ["lpm"] = new(3, 0, -1, 0, 0, 0, 0, 1e-3 / 60.0),

            // Mass
            ["kg"] = new(0, 1, 0, 0, 0, 0, 0, 1.0),
            ["kg_m"] = new(0, 1, 0, 0, 0, 0, 0, 1.0),
            ["kgm"] = new(0, 1, 0, 0, 0, 0, 0, 1.0),
            ["g"] = new(0, 1, 0, 0, 0, 0, 0, 1e-3),
            ["mg"] = new(0, 1, 0, 0, 0, 0, 0, 1e-6),
            ["ug"] = new(0, 1, 0, 0, 0, 0, 0, 1e-9),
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
            ["ns"] = new(0, 0, 1, 0, 0, 0, 0, 1e-9),
            ["min"] = new(0, 0, 1, 0, 0, 0, 0, 60.0),
            ["h"] = new(0, 0, 1, 0, 0, 0, 0, 3600.0),
            ["hr"] = new(0, 0, 1, 0, 0, 0, 0, 3600.0),
            ["day"] = new(0, 0, 1, 0, 0, 0, 0, 86400.0),
            ["yr"] = new(0, 0, 1, 0, 0, 0, 0, 31557600.0),
            ["Hz"] = new(0, 0, -1, 0, 0, 0, 0, 1.0),
            ["kHz"] = new(0, 0, -1, 0, 0, 0, 0, 1e3),
            ["MHz"] = new(0, 0, -1, 0, 0, 0, 0, 1e6),
            ["GHz"] = new(0, 0, -1, 0, 0, 0, 0, 1e9),
            ["rpm"] = new(0, 0, -1, 0, 0, 0, 0, 2.0 * Math.PI / 60.0),

            // Temperature (C/F behave as delta-K / delta-R inside compound units like W/m-C)
            ["K"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 0.0),
            ["degK"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 0.0),
            ["C"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 273.15),
            ["degC"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 273.15),
            ["°C"] = new(0, 0, 0, 0, 1, 0, 0, 1.0, true, 273.15),
            ["R"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 0.0),
            ["degR"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 0.0),
            ["F"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 459.67 * 5.0 / 9.0),
            ["degF"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 459.67 * 5.0 / 9.0),
            ["°F"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0, true, 459.67 * 5.0 / 9.0),
            ["DeltaK"] = new(0, 0, 0, 0, 1, 0, 0, 1.0),
            ["DeltaC"] = new(0, 0, 0, 0, 1, 0, 0, 1.0),
            ["DeltaF"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0),
            ["DeltaR"] = new(0, 0, 0, 0, 1, 0, 0, 5.0 / 9.0),

            // Force
            ["N"] = new(1, 1, -2, 0, 0, 0, 0, 1.0),
            ["mN"] = new(1, 1, -2, 0, 0, 0, 0, 1e-3),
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
            ["inHg"] = new(-1, 1, -2, 0, 0, 0, 0, 3386.3886666667),
            ["inH2O"] = new(-1, 1, -2, 0, 0, 0, 0, 249.08891),
            ["in.H2O"] = new(-1, 1, -2, 0, 0, 0, 0, 249.08891),
            ["mmH2O"] = new(-1, 1, -2, 0, 0, 0, 0, 9.80665),
            ["mH2O"] = new(-1, 1, -2, 0, 0, 0, 0, 9806.65),
            ["ftH2O"] = new(-1, 1, -2, 0, 0, 0, 0, 2989.06692),
            ["psf"] = new(-1, 1, -2, 0, 0, 0, 0, 47.88025898),
            ["ksi"] = new(-1, 1, -2, 0, 0, 0, 0, 6894757.293168),
            ["torr"] = new(-1, 1, -2, 0, 0, 0, 0, 133.322368421),

            // Energy
            ["J"] = new(2, 1, -2, 0, 0, 0, 0, 1.0),
            ["mJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e-3),
            ["kJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e3),
            ["MJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e6),
            ["GJ"] = new(2, 1, -2, 0, 0, 0, 0, 1e9),
            ["Wh"] = new(2, 1, -2, 0, 0, 0, 0, 3600.0),
            ["Whr"] = new(2, 1, -2, 0, 0, 0, 0, 3600.0),
            ["kWh"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e6),
            ["kWhr"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e6),
            ["MWh"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e9),
            ["MWhr"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e9),
            ["GWh"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e12),
            ["GWhr"] = new(2, 1, -2, 0, 0, 0, 0, 3.6e12),
            ["cal"] = new(2, 1, -2, 0, 0, 0, 0, 4.1868),
            ["kcal"] = new(2, 1, -2, 0, 0, 0, 0, 4186.8),
            ["Btu"] = new(2, 1, -2, 0, 0, 0, 0, 1055.05585262),
            ["BTU"] = new(2, 1, -2, 0, 0, 0, 0, 1055.05585262),
            ["kBtu"] = new(2, 1, -2, 0, 0, 0, 0, 1055055.85262),
            ["MBtu"] = new(2, 1, -2, 0, 0, 0, 0, 1055055852.62),
            ["MMBtu"] = new(2, 1, -2, 0, 0, 0, 0, 1055055852.62),
            ["therm"] = new(2, 1, -2, 0, 0, 0, 0, 105505585.262),
            ["therms"] = new(2, 1, -2, 0, 0, 0, 0, 105505585.262),
            ["quad"] = new(2, 1, -2, 0, 0, 0, 0, 1.05505585262e18),
            ["quads"] = new(2, 1, -2, 0, 0, 0, 0, 1.05505585262e18),
            ["eV"] = new(2, 1, -2, 0, 0, 0, 0, 1.602176634e-19),
            ["keV"] = new(2, 1, -2, 0, 0, 0, 0, 1.602176634e-16),
            ["MeV"] = new(2, 1, -2, 0, 0, 0, 0, 1.602176634e-13),
            ["erg"] = new(2, 1, -2, 0, 0, 0, 0, 1e-7),

            // Power
            ["W"] = new(2, 1, -3, 0, 0, 0, 0, 1.0),
            ["mW"] = new(2, 1, -3, 0, 0, 0, 0, 1e-3),
            ["kW"] = new(2, 1, -3, 0, 0, 0, 0, 1e3),
            ["MW"] = new(2, 1, -3, 0, 0, 0, 0, 1e6),
            ["GW"] = new(2, 1, -3, 0, 0, 0, 0, 1e9),
            ["hp"] = new(2, 1, -3, 0, 0, 0, 0, 745.69987158227),
            ["ton_ref"] = new(2, 1, -3, 0, 0, 0, 0, 3516.852842),
            ["tons"] = new(2, 1, -3, 0, 0, 0, 0, 3516.852842),

            // Velocity & Viscosity
            ["mph"] = new(1, 0, -1, 0, 0, 0, 0, 0.44704),
            ["kph"] = new(1, 0, -1, 0, 0, 0, 0, 1.0 / 3.6),
            ["knot"] = new(1, 0, -1, 0, 0, 0, 0, 0.5144444444),
            ["cP"] = new(-1, 1, -1, 0, 0, 0, 0, 1e-3),
            ["centipoise"] = new(-1, 1, -1, 0, 0, 0, 0, 1e-3),
            ["micropoise"] = new(-1, 1, -1, 0, 0, 0, 0, 1e-7),
            ["P"] = new(-1, 1, -1, 0, 0, 0, 0, 0.1),
            ["Poise"] = new(-1, 1, -1, 0, 0, 0, 0, 0.1),
            ["Reyn"] = new(-1, 1, -1, 0, 0, 0, 0, 6894.757),
            ["cSt"] = new(2, 0, -1, 0, 0, 0, 0, 1e-6),
            ["centiStoke"] = new(2, 0, -1, 0, 0, 0, 0, 1e-6),
            ["St"] = new(2, 0, -1, 0, 0, 0, 0, 1e-4),
            ["Stoke"] = new(2, 0, -1, 0, 0, 0, 0, 1e-4),

            // Non-dimensional & Percentage (canonical EES Convert(, %))
            ["%"] = new(0, 0, 0, 0, 0, 0, 0, 0.01),
            ["Percent"] = new(0, 0, 0, 0, 0, 0, 0, 0.01),
            ["ppm"] = new(0, 0, 0, 0, 0, 0, 0, 1e-6),
            ["ppb"] = new(0, 0, 0, 0, 0, 0, 0, 1e-9),
            ["space"] = new(0, 0, 0, 0, 0, 0, 0, 1.0),
            ["rev"] = new(0, 0, 0, 0, 0, 0, 0, 2.0 * Math.PI),
            ["revs"] = new(0, 0, 0, 0, 0, 0, 0, 2.0 * Math.PI),
            ["cycle"] = new(0, 0, 0, 0, 0, 0, 0, 2.0 * Math.PI),
            ["cycles"] = new(0, 0, 0, 0, 0, 0, 0, 2.0 * Math.PI),
            ["radian"] = new(0, 0, 0, 0, 0, 0, 0, 1.0),
            ["radians"] = new(0, 0, 0, 0, 0, 0, 0, 1.0),
            ["degree"] = new(0, 0, 0, 0, 0, 0, 0, Math.PI / 180.0),
            ["degrees"] = new(0, 0, 0, 0, 0, 0, 0, Math.PI / 180.0),
            ["Coulomb"] = new(0, 0, 1, 1, 0, 0, 0, 1.0),
            ["Faraday"] = new(0, 0, 1, 1, 0, 0, 0, 96485.3321),
            ["Farad"] = new(-2, -1, 4, 2, 0, 0, 0, 1.0),
            ["pF"] = new(-2, -1, 4, 2, 0, 0, 0, 1e-12),
            ["Amp"] = new(0, 0, 0, 1, 0, 0, 0, 1.0),
            ["Ampere"] = new(0, 0, 0, 1, 0, 0, 0, 1.0),
            ["Volt"] = new(2, 1, -3, -1, 0, 0, 0, 1.0),
            ["Henry"] = new(2, 1, -2, -2, 0, 0, 0, 1.0),
            ["Tesla"] = new(0, 1, -2, -1, 0, 0, 0, 1.0),
            ["Gauss"] = new(0, 1, -2, -1, 0, 0, 0, 1e-4),
            ["Weber"] = new(2, 1, -2, -1, 0, 0, 0, 1.0),
            ["kgmol"] = new(0, 0, 0, 0, 0, 1, 0, 1000.0),
            ["kgmole"] = new(0, 0, 0, 0, 0, 1, 0, 1000.0),
            ["kmole"] = new(0, 0, 0, 0, 0, 1, 0, 1000.0),
            ["lbmole"] = new(0, 0, 0, 0, 0, 1, 0, 453.59237),
            ["gmol"] = new(0, 0, 0, 0, 0, 1, 0, 1.0),
            ["gmole"] = new(0, 0, 0, 0, 0, 1, 0, 1.0),
            ["grain"] = new(0, 1, 0, 0, 0, 0, 0, 6.479891e-5),
            ["stone"] = new(0, 1, 0, 0, 0, 0, 0, 6.35029318),
            ["amu"] = new(0, 1, 0, 0, 0, 0, 0, 1.66053907e-27),
            ["mt"] = new(0, 1, 0, 0, 0, 0, 0, 1000.0),
            ["cps"] = new(0, 0, -1, 0, 0, 0, 0, 1.0),
            ["cpm"] = new(0, 0, -1, 0, 0, 0, 0, 1.0 / 60.0),
            ["second"] = new(0, 0, 1, 0, 0, 0, 0, 1.0),
            ["minute"] = new(0, 0, 1, 0, 0, 0, 0, 60.0),
            ["hour"] = new(0, 0, 1, 0, 0, 0, 0, 3600.0),
            ["days"] = new(0, 0, 1, 0, 0, 0, 0, 86400.0),
            ["week"] = new(0, 0, 1, 0, 0, 0, 0, 604800.0),
            ["weeks"] = new(0, 0, 1, 0, 0, 0, 0, 604800.0),
            ["year"] = new(0, 0, 1, 0, 0, 0, 0, 31556952.0),
            ["years"] = new(0, 0, 1, 0, 0, 0, 0, 31556952.0),
            ["fortnight"] = new(0, 0, 1, 0, 0, 0, 0, 1209600.0),

            // Electrical, Magnetic & Amount of substance
            ["A"] = new(0, 0, 0, 1, 0, 0, 0, 1.0),
            ["mA"] = new(0, 0, 0, 1, 0, 0, 0, 1e-3),
            ["uA"] = new(0, 0, 0, 1, 0, 0, 0, 1e-6),
            ["V"] = new(2, 1, -3, -1, 0, 0, 0, 1.0),
            ["mV"] = new(2, 1, -3, -1, 0, 0, 0, 1e-3),
            ["kV"] = new(2, 1, -3, -1, 0, 0, 0, 1e3),
            ["ohm"] = new(2, 1, -3, -2, 0, 0, 0, 1.0),
            ["kohm"] = new(2, 1, -3, -2, 0, 0, 0, 1e3),
            ["Mohm"] = new(2, 1, -3, -2, 0, 0, 0, 1e6),
            ["S"] = new(-2, -1, 3, 2, 0, 0, 0, 1.0),        // Siemens (conductance)
            ["mS"] = new(-2, -1, 3, 2, 0, 0, 0, 1e-3),
            ["uS"] = new(-2, -1, 3, 2, 0, 0, 0, 1e-6),
            ["Tesla"] = new(0, 1, -2, -1, 0, 0, 0, 1.0),    // Magnetic flux density
            ["T"] = new(0, 1, -2, -1, 0, 0, 0, 1.0),
            ["mT"] = new(0, 1, -2, -1, 0, 0, 0, 1e-3),
            ["Gauss"] = new(0, 1, -2, -1, 0, 0, 0, 1e-4),
            ["Wb"] = new(2, 1, -2, -1, 0, 0, 0, 1.0),       // Weber
            ["F_cap"] = new(-2, -1, 4, 2, 0, 0, 0, 1.0),
            ["uF"] = new(-2, -1, 4, 2, 0, 0, 0, 1e-6),
            ["nF"] = new(-2, -1, 4, 2, 0, 0, 0, 1e-9),
            ["H"] = new(2, 1, -2, -2, 0, 0, 0, 1.0),        // Henry
            ["mH"] = new(2, 1, -2, -2, 0, 0, 0, 1e-3),
            ["C_chg"] = new(0, 0, 1, 1, 0, 0, 0, 1.0),
            ["Coulomb"] = new(0, 0, 1, 1, 0, 0, 0, 1.0),
            ["mol"] = new(0, 0, 0, 0, 0, 1, 0, 1.0),
            ["mmol"] = new(0, 0, 0, 0, 0, 1, 0, 1e-3),
            ["kmol"] = new(0, 0, 0, 0, 0, 1, 0, 1000.0),
            ["lbmol"] = new(0, 0, 0, 0, 0, 1, 0, 453.59237),
            ["cd"] = new(0, 0, 0, 0, 0, 0, 1, 1.0),
        };

    // Case-insensitive fallback map for convenience when exact case misses
    private static readonly Dictionary<string, DimensionVector> CaseInsensitiveUnits = BuildCaseInsensitive();

    private static Dictionary<string, DimensionVector> BuildCaseInsensitive()
    {
        var map = new Dictionary<string, DimensionVector>(StringComparer.OrdinalIgnoreCase);
        // Priority order: put 's' (seconds) before 'S' (Siemens), 'm' before 'M', 'C' before 'c'
        foreach (var kvp in BaseUnits)
            map.TryAdd(kvp.Key, kvp.Value);
        return map;
    }

    /// <summary>The usual units of each kind of quantity, for the Units List.</summary>
    public static IReadOnlyList<(string Kind, string[] Units)> UnitsByKind() => new (string, string[])[]
    {
        ("Acceleration", new[] { "m/s^2", "ft/s^2" }), ("Angle", new[] { "deg", "rad" }), ("Area", new[] { "m^2", "cm^2", "mm^2", "km^2", "ft^2", "in^2" }),
        ("Conductivity", new[] { "W/m-K", "kW/m-K", "Btu/hr-ft-R" }), ("Current", new[] { "A", "mA" }), ("Density", new[] { "kg/m^3", "g/cm^3", "lbm/ft^3" }),
        ("Diffusivity", new[] { "m^2/s", "cm^2/s", "ft^2/s" }), ("Energy", new[] { "J", "kJ", "MJ", "kWh", "Btu", "cal", "kcal", "ft-lbf" }),
        ("Energy per mass", new[] { "J/kg", "kJ/kg", "Btu/lbm" }), ("Energy per mole", new[] { "kJ/kmol", "Btu/lbmol" }), ("Force", new[] { "N", "kN", "MN", "lbf" }), ("Frequency", new[] { "Hz", "kHz", "MHz", "1/s" }),
        ("Heat flux", new[] { "W/m^2", "kW/m^2", "Btu/hr-ft^2" }), ("Heat transfer coefficient", new[] { "W/m^2-K", "kW/m^2-K", "Btu/hr-ft^2-R" }), ("Length", new[] { "m", "mm", "cm", "km", "ft", "in", "mi" }),
        ("Mass", new[] { "kg", "g", "mg", "lbm" }), ("Mass flow rate", new[] { "kg/s", "kg/h", "g/s", "lbm/s", "lbm/hr" }), ("Power", new[] { "W", "kW", "MW", "hp", "Btu/hr" }),
        ("Pressure", new[] { "Pa", "kPa", "MPa", "bar", "atm", "psia", "psi" }), ("Resistance", new[] { "ohm", "kohm" }), ("Specific heat and entropy", new[] { "J/kg-K", "kJ/kg-K", "Btu/lbm-R" }),
        ("Specific volume", new[] { "m^3/kg", "ft^3/lbm" }), ("Temperature", new[] { "C", "K", "F", "R" }), ("Time", new[] { "s", "min", "hr", "day", "ms" }), ("Velocity", new[] { "m/s", "km/hr", "ft/s", "mph" }),
        ("Viscosity", new[] { "Pa-s", "kg/m-s", "lbm/ft-s" }), ("Voltage", new[] { "V", "mV", "kV" }), ("Volume", new[] { "m^3", "L", "cm^3", "ft^3", "gal", "in^3" }), ("Volume flow rate", new[] { "m^3/s", "m^3/h", "L/s", "ft^3/s", "gal/min" })
    };

    // Canonical human-readable derived unit table (coherent SI scale = 1.0)
    private static readonly (DimensionVector Dim, string Unit, (double Scale, string Prefixed)[]? Prefixes)[] CanonicalDerived =
    {
        (new(1, 0, 0, 0, 0, 0, 0), "m", new[] { (1e-3, "mm"), (1e-2, "cm"), (1e3, "km") }),
        (new(0, 1, 0, 0, 0, 0, 0), "kg", new[] { (1e-3, "g"), (1e-6, "mg") }),
        (new(0, 0, 1, 0, 0, 0, 0), "s", new[] { (1e-3, "ms"), (60.0, "min"), (3600.0, "h") }),
        (new(0, 0, -1, 0, 0, 0, 0), "Hz", new[] { (1e3, "kHz"), (1e6, "MHz") }),
        (new(0, 0, 0, 0, 1, 0, 0), "K", null),
        (new(2, 0, 0, 0, 0, 0, 0), "m^2", null),
        (new(3, 0, 0, 0, 0, 0, 0), "m^3", new[] { (1e-3, "L") }),
        (new(1, 0, -1, 0, 0, 0, 0), "m/s", null),
        (new(1, 0, -2, 0, 0, 0, 0), "m/s^2", null),
        (new(-3, 1, 0, 0, 0, 0, 0), "kg/m^3", null),
        (new(3, -1, 0, 0, 0, 0, 0), "m^3/kg", null),
        (new(0, 1, -1, 0, 0, 0, 0), "kg/s", null),
        (new(3, 0, -1, 0, 0, 0, 0), "m^3/s", null),
        (new(1, 1, -2, 0, 0, 0, 0), "N", new[] { (1e-3, "mN"), (1e3, "kN"), (1e6, "MN") }),
        (new(-1, 1, -2, 0, 0, 0, 0), "Pa", new[] { (1e3, "kPa"), (1e5, "bar"), (1e6, "MPa"), (1e9, "GPa") }),
        (new(2, 1, -2, 0, 0, 0, 0), "J", new[] { (1e3, "kJ"), (1e6, "MJ"), (1e9, "GJ") }),
        (new(2, 1, -3, 0, 0, 0, 0), "W", new[] { (1e-3, "mW"), (1e3, "kW"), (1e6, "MW"), (1e9, "GW") }),
        (new(2, 0, -2, 0, 0, 0, 0), "J/kg", new[] { (1e3, "kJ/kg") }),
        (new(2, 0, -2, 0, -1, 0, 0), "J/kg-K", new[] { (1e3, "kJ/kg-K") }),
        (new(-1, 1, -1, 0, 0, 0, 0), "Pa-s", new[] { (1e-3, "cP") }),
        (new(2, 0, -1, 0, 0, 0, 0), "m^2/s", new[] { (1e-6, "cSt") }),
        (new(1, 1, -3, 0, -1, 0, 0), "W/m-K", null),
        (new(0, 1, -3, 0, -1, 0, 0), "W/m^2-K", null),
        (new(0, 1, -3, 0, 0, 0, 0), "W/m^2", null),
        (new(0, 1, -2, 0, 0, 0, 0), "N/m", new[] { (1e-3, "mN/m") }),
        (new(2, 1, -3, -1, 0, 0, 0), "V", new[] { (1e-3, "mV"), (1e3, "kV") }),
        (new(2, 1, -3, -2, 0, 0, 0), "ohm", new[] { (1e3, "kohm"), (1e6, "Mohm") }),
        (new(-2, -1, 3, 2, 0, 0, 0), "S", null),
        (new(-3, -1, 3, 2, 0, 0, 0), "S/m", null),
        (new(0, 1, -2, -1, 0, 0, 0), "Tesla", new[] { (1e-3, "mT") }),
        (new(2, 1, -2, 0, 0, -1, 0), "kJ/kmol", new[] { (1e3, "kJ/mol") }),
        (new(2, 1, -2, 0, -1, -1, 0), "kJ/kmol-K", new[] { (1e3, "kJ/mol-K") }),
    };

    /// <summary>
    /// Formats a DimensionVector into a human-readable canonical engineering unit (e.g. "kN", "W/m^2-K", "kJ/kg-K").
    /// </summary>
    public static string FormatCanonicalUnit(DimensionVector dv)
    {
        if (dv.IsDimensionless)
            return Math.Abs(dv.ScaleToSI - 1.0) < 1e-6 ? "-" : $"({dv.ScaleToSI:G6})";

        if (dv.IsAffineTemperature && dv.HasSameDimensions(new DimensionVector(0, 0, 0, 0, 1, 0, 0)))
        {
            if (Math.Abs(dv.ScaleToSI - 1.0) < 1e-6 && Math.Abs(dv.OffsetToKelvin - 273.15) < 1e-3) return "C";
            if (Math.Abs(dv.ScaleToSI - 1.0) < 1e-6 && Math.Abs(dv.OffsetToKelvin) < 1e-3) return "K";
            if (Math.Abs(dv.ScaleToSI - 5.0 / 9.0) < 1e-6 && Math.Abs(dv.OffsetToKelvin) < 1e-3) return "R";
            if (Math.Abs(dv.ScaleToSI - 5.0 / 9.0) < 1e-6) return "F";
        }

        foreach (var entry in CanonicalDerived)
        {
            if (!dv.HasSameDimensions(entry.Dim)) continue;
            if (Math.Abs(dv.ScaleToSI - 1.0) < 1e-5) return entry.Unit;
            if (entry.Prefixes != null)
            {
                foreach (var (sc, pref) in entry.Prefixes)
                {
                    if (Math.Abs(dv.ScaleToSI / sc - 1.0) < 1e-5) return pref;
                }
            }
            return $"{entry.Unit}*{dv.ScaleToSI:G5}";
        }

        string raw = dv.FormatDimensions();
        return Math.Abs(dv.ScaleToSI - 1.0) < 1e-5 ? raw : $"{raw}*{dv.ScaleToSI:G5}";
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
        while (s.StartsWith('(') && s.EndsWith(')') && IsBalancedParens(s[1..^1]))
            s = s[1..^1].Trim();
        if (string.IsNullOrEmpty(s)) return false;

        // Direct lookup first (preserves affine temperature flags)
        if (LookupAtom(s, out var direct))
        {
            result = direct;
            return true;
        }

        // Split on top-level '*' and '/' left-to-right; hyphen '-' binds tighter than '/'
        // so `W/m^2-K` = W/(m^2*K) while `ft^3/lb_m*psia` = (ft^3/lb_m)*psia (canonical EES precedence).
        var terms = SplitTopLevelMulDiv(s);
        if (terms.Count == 0) return false;

        if (!TryParseProduct(terms[0].Term, out var acc)) return false;
        for (int i = 1; i < terms.Count; i++)
        {
            if (!TryParseProduct(terms[i].Term, out var rhs)) return false;
            acc = terms[i].Op == '/' ? acc.Divide(rhs) : acc.Multiply(rhs);
        }

        // Compound units are never affine temperatures
        result = acc.WithNonAffine();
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
            "K" or "DEGK" => value,
            "C" or "DEGC" => value + 273.15,
            "R" or "DEGR" => value * 5.0 / 9.0,
            "F" or "DEGF" => (value + 459.67) * 5.0 / 9.0,
            _ => throw new ArgumentException($"Unsupported temperature unit '{fromUnit}'. Expected C, K, F, or R.")
        };

        return NormalizeTempUnit(toUnit) switch
        {
            "K" or "DEGK" => kelvin,
            "C" or "DEGC" => kelvin - 273.15,
            "R" or "DEGR" => kelvin * 9.0 / 5.0,
            "F" or "DEGF" => kelvin * 9.0 / 5.0 - 459.67,
            _ => throw new ArgumentException($"Unsupported temperature unit '{toUnit}'. Expected C, K, F, or R.")
        };
    }

    private static string NormalizeTempUnit(string u) => u.Trim().Replace("°", "").ToUpperInvariant();

    private static bool TryParseProduct(string part, out DimensionVector result)
    {
        result = DimensionVector.Dimensionless;
        part = part.Trim();
        if (part.StartsWith('(') && part.EndsWith(')') && IsBalancedParens(part[1..^1]))
            return TryParse(part[1..^1], out result);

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
        ExactRational exp = ExactRational.One;
        string basePart = factor;

        int caret = FindTopLevelChar(factor, '^');
        if (caret >= 0)
        {
            basePart = factor[..caret].Trim();
            string expPart = factor[(caret + 1)..].Trim().Trim('(', ')');
            if (expPart.Contains('/'))
            {
                var nd = expPart.Split('/', 2);
                if (!long.TryParse(nd[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long num) ||
                    !long.TryParse(nd[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long den) || den == 0)
                    return false;
                exp = new ExactRational(num, den);
            }
            else if (int.TryParse(expPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intExp))
            {
                exp = intExp;
            }
            else if (double.TryParse(expPart, NumberStyles.Any, CultureInfo.InvariantCulture, out double dExp) &&
                     ExactRational.TryFromDouble(dExp, out var rExp))
            {
                exp = rExp;
            }
            else
            {
                return false;
            }
        }
        else if (factor.Length > 1 && char.IsDigit(factor[^1]) && !double.TryParse(factor, out _))
        {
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

        if (basePart.StartsWith('(') && basePart.EndsWith(')') && IsBalancedParens(basePart[1..^1]))
        {
            if (!TryParse(basePart[1..^1], out var inner)) return false;
            result = inner.Power(exp);
            return true;
        }

        if (double.TryParse(basePart, NumberStyles.Any, CultureInfo.InvariantCulture, out double numScale))
        {
            result = new DimensionVector(0, 0, 0, 0, 0, 0, 0, Math.Pow(numScale, exp.ToDouble()));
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

    private static List<(char Op, string Term)> SplitTopLevelMulDiv(string s)
    {
        var list = new List<(char Op, string Term)>();
        int depth = 0, start = 0;
        char currentOp = '*';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (depth == 0 && (c == '/' || c == '*'))
            {
                list.Add((currentOp, s[start..i]));
                currentOp = c;
                start = i + 1;
            }
        }
        list.Add((currentOp, s[start..]));
        return list;
    }

    private static int FindTopLevelChar(string s, char target)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && s[i] == target) return i;
        }
        return -1;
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

public enum UnitIssueSeverity
{
    Error,   // Incompatible physical dimensions (e.g., m + s) or dimensional transcendental argument
    Warning  // Compatible physical dimensions with unit scale mismatch (e.g., kN vs N, factor 1000)
}

public sealed record UnitCheckIssue(
    int Line,
    string Equation,
    string Message,
    string? Suggestion = null,
    UnitIssueSeverity Severity = UnitIssueSeverity.Error);

public sealed class UnitCheckReport
{
    public List<UnitCheckIssue> Issues { get; } = new();
    public Dictionary<string, DimensionVector> InferredDimensions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> InferredUnits { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int EquationsChecked { get; set; }
    /// <summary>The lines of equations that a $CheckUnits Off leaves out.</summary>
    public HashSet<int> UncheckedLines { get; } = new();
    /// <summary>As the Units column of EES's Residuals window: OK, ? for a problem, X for an equation that is not checked.</summary>
    public string StatusOf(int line) => UncheckedLines.Contains(line) ? "X" : Issues.Any(i => i.Line == line) ? "?" : "OK";
    public bool HasDimensionErrors => Issues.Any(i => i.Severity == UnitIssueSeverity.Error);
    public bool HasScaleWarnings => Issues.Any(i => i.Severity == UnitIssueSeverity.Warning);
    public bool IsConsistent => Issues.Count == 0;
}

/// <summary>
/// Canonical bidirectional static dimensional-homogeneity and unit-scale checker over the AST.
/// Features beyond EES:
///   - Exact rational exponents (sqrt, fractional powers)
///   - Forward AND backward dimensional propagation (`F = m * a` infers `a [m/s^2]`)
///   - Thermophysical property return units honoring active $UnitSystem
///   - Transcendental argument dimensionlessness verification
///   - Exact scale-factor mismatch warnings with computed CONVERT factor.
/// </summary>
public static class UnitChecker
{
    public static UnitCheckReport Check(
        IEnumerable<EquationNode> equations,
        IReadOnlyDictionary<string, string> variableUnits,
        UnitSystemConfig? unitSystem = null,
        Func<int, bool>? isUnchecked = null,
        IEnumerable<(string Name, string Unit)>? constants = null)
    {
        unitSystem ??= new UnitSystemConfig();
        var report = new UnitCheckReport();
        var dims = new Dictionary<string, DimensionVector>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in variableUnits)
        {
            if (DimensionalUnits.TryParse(kvp.Value, out var dv))
                dims[kvp.Key] = dv;
        }
        var fixedOnes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, unit) in constants ?? Array.Empty<(string, string)>())
            if (!dims.ContainsKey(name) && DimensionalUnits.TryParse(unit, out var of)) { dims[name] = of; fixedOnes.Add(name); }

        // Bidirectional iterative dimensional propagation (forward + backward algebra)
        var eqList = equations.ToList();
        var names = eqList.ConvertAll(NamesIn);
        var unknown = new int[eqList.Count];
        // m*g*z/1000 is in kJ although its units say J: such an equation cannot tell the units of a variable.
        var converts = eqList.ConvertAll(e => HasBareConversion(e.LeftHandSide) || HasBareConversion(e.RightHandSide));
        for (int pass = 0; pass < 8; pass++)
        {
            bool changed = false;
            for (int e = 0; e < eqList.Count; e++)
            {
                var eq = eqList[e];
                if (converts[e]) continue;
                // It tells nothing new when all its variables are known, or when none became known since the last time.
                if (names[e] is { } ofEquation)
                {
                    int open = ofEquation.Count(n => !dims.ContainsKey(n));
                    if (open == 0 || pass > 0 && open == unknown[e]) continue;
                    unknown[e] = open;
                }
                // Forward: `x = rhs`
                if (eq.LeftHandSide is VariableNode lv && !dims.ContainsKey(lv.Name))
                {
                    var rhsDim = InferDimension(eq.RightHandSide, dims, unitSystem, null);
                    if (rhsDim.HasValue)
                    {
                        dims[lv.Name] = rhsDim.Value;
                        changed = true;
                    }
                }
                // Reverse: `lhs = x`
                if (eq.RightHandSide is VariableNode rv && !dims.ContainsKey(rv.Name))
                {
                    var lhsDim = InferDimension(eq.LeftHandSide, dims, unitSystem, null);
                    if (lhsDim.HasValue)
                    {
                        dims[rv.Name] = lhsDim.Value;
                        changed = true;
                    }
                }
                // Backward algebraic inference: if LHS is known and RHS has exactly one unknown in a product/quotient/sum
                var lhsD = InferDimension(eq.LeftHandSide, dims, unitSystem, null);
                if (lhsD.HasValue && TryInferSingleUnknown(eq.RightHandSide, lhsD.Value, dims, unitSystem))
                    changed = true;
                var rhsD = InferDimension(eq.RightHandSide, dims, unitSystem, null);
                if (rhsD.HasValue && TryInferSingleUnknown(eq.LeftHandSide, rhsD.Value, dims, unitSystem))
                    changed = true;
            }
            if (!changed) break;
        }

        foreach (var kvp in dims)
        {
            if (fixedOnes.Contains(kvp.Key)) continue;
            report.InferredDimensions[kvp.Key] = kvp.Value;
            report.InferredUnits[kvp.Key] = variableUnits.TryGetValue(kvp.Key, out var orig) && !string.IsNullOrWhiteSpace(orig)
                ? orig
                : DimensionalUnits.FormatCanonicalUnit(kvp.Value);
        }

        foreach (var eq in eqList)
        {
            if (isUnchecked?.Invoke(eq.Line) == true) { report.UncheckedLines.Add(eq.Line); continue; }
            report.EquationsChecked++;
            var localIssues = new List<UnitCheckIssue>();
            var lhs = InferDimension(eq.LeftHandSide, dims, unitSystem, localIssues, eq);
            var rhs = InferDimension(eq.RightHandSide, dims, unitSystem, localIssues, eq);

            foreach (var issue in localIssues)
                report.Issues.Add(issue);

            if (lhs.HasValue && rhs.HasValue)
            {
                if (!lhs.Value.HasSameDimensions(rhs.Value))
                {
                    report.Issues.Add(new UnitCheckIssue(
                        eq.Line,
                        Evaluation.CallTrace.Readable(eq.ToString() ?? ""),
                        $"Dimensional mismatch at line {eq.Line}: LHS has dimensions [{lhs.Value.FormatDimensions()}] while RHS has [{rhs.Value.FormatDimensions()}].",
                        "Check missing physical constants or unit conversion factors.",
                        UnitIssueSeverity.Error));
                }
                else if (!lhs.Value.IsAffineTemperature && !rhs.Value.IsAffineTemperature &&
                         !lhs.Value.IsDimensionless && !lhs.Value.HasSameScale(rhs.Value))
                {
                    double factor = rhs.Value.ScaleToSI / lhs.Value.ScaleToSI;
                    string lu = DimensionalUnits.FormatCanonicalUnit(lhs.Value);
                    string ru = DimensionalUnits.FormatCanonicalUnit(rhs.Value);
                    report.Issues.Add(new UnitCheckIssue(
                        eq.Line,
                        Evaluation.CallTrace.Readable(eq.ToString() ?? ""),
                        $"Unit scale mismatch at line {eq.Line}: LHS is [{lu}] while RHS is [{ru}] (ratio {factor:G6}).",
                        $"Multiply RHS by CONVERT('{ru}', '{lu}') = {factor:G6}, or enable {{$UNITS auto}}.",
                        UnitIssueSeverity.Warning));
                }
            }
        }

        return report;
    }

    /// <summary>The names of the variables in an equation; null when it has parts whose names are not known in advance.</summary>
    private static List<string>? NamesIn(EquationNode equation)
    {
        var names = new List<string>();
        return Add(equation.LeftHandSide) && Add(equation.RightHandSide) ? names : null;

        bool Add(ExpressionNode node)
        {
            switch (node)
            {
                case VariableNode v: names.Add(v.Name); return true;
                case NumberNode or StringLiteralNode: return true;
                case UnaryOperationNode u: return Add(u.Operand);
                case BinaryOperationNode b: return Add(b.Left) && Add(b.Right);
                case NamedArgNode a: return Add(a.Value);
                case FunctionCallNode f:
                    foreach (var argument in f.Arguments) if (!Add(argument)) return false;
                    return true;
                default: return false;
            }
        }
    }

    /// <summary>Whether a product or quotient has a factor such as 1000 or 1E-6 without units.</summary>
    private static bool HasBareConversion(ExpressionNode node) => node switch
    {
        BinaryOperationNode { Operator: BinaryOperator.Multiply or BinaryOperator.Divide } b => IsPowerOfTen(b.Left) || IsPowerOfTen(b.Right) || HasBareConversion(b.Left) || HasBareConversion(b.Right),
        BinaryOperationNode { Operator: BinaryOperator.Add or BinaryOperator.Subtract } b => HasBareConversion(b.Left) || HasBareConversion(b.Right),
        UnaryOperationNode u => HasBareConversion(u.Operand),
        _ => false
    };

    private static bool IsPowerOfTen(ExpressionNode node)
        => node is NumberNode { UnitAnnotation: null or "", Value: > 0 } n && Math.Abs(Math.Log10(n.Value)) is >= 3 and var power && Math.Abs(power - Math.Round(power)) < 1e-12;

    private static bool TryInferSingleUnknown(
        ExpressionNode expr,
        DimensionVector targetDim,
        Dictionary<string, DimensionVector> dims,
        UnitSystemConfig unitSystem)
    {
        switch (expr)
        {
            case VariableNode v when !dims.ContainsKey(v.Name):
                dims[v.Name] = targetDim;
                return true;

            case UnaryOperationNode u:
                return TryInferSingleUnknown(u.Operand, targetDim, dims, unitSystem);

            case BinaryOperationNode b:
            {
                var ld = InferDimension(b.Left, dims, unitSystem, null);
                var rd = InferDimension(b.Right, dims, unitSystem, null);
                switch (b.Operator)
                {
                    case BinaryOperator.Multiply:
                        if (ld.HasValue && !rd.HasValue)
                            return TryInferSingleUnknown(b.Right, targetDim.Divide(ld.Value), dims, unitSystem);
                        if (rd.HasValue && !ld.HasValue)
                            return TryInferSingleUnknown(b.Left, targetDim.Divide(rd.Value), dims, unitSystem);
                        if (!ld.HasValue && !rd.HasValue && IsPureNumericExpr(b.Left))
                            return TryInferSingleUnknown(b.Right, targetDim, dims, unitSystem);
                        if (!ld.HasValue && !rd.HasValue && IsPureNumericExpr(b.Right))
                            return TryInferSingleUnknown(b.Left, targetDim, dims, unitSystem);
                        break;
                    case BinaryOperator.Divide:
                        if (ld.HasValue && !rd.HasValue)
                            return TryInferSingleUnknown(b.Right, ld.Value.Divide(targetDim), dims, unitSystem);
                        if (rd.HasValue && !ld.HasValue)
                            return TryInferSingleUnknown(b.Left, targetDim.Multiply(rd.Value), dims, unitSystem);
                        if (!ld.HasValue && !rd.HasValue && IsPureNumericExpr(b.Left))
                            return TryInferSingleUnknown(b.Right, DimensionVector.Dimensionless.Divide(targetDim), dims, unitSystem);
                        if (!ld.HasValue && !rd.HasValue && IsPureNumericExpr(b.Right))
                            return TryInferSingleUnknown(b.Left, targetDim, dims, unitSystem);
                        break;
                    case BinaryOperator.Add:
                    case BinaryOperator.Subtract:
                        if (ld.HasValue && !rd.HasValue)
                            return TryInferSingleUnknown(b.Right, targetDim, dims, unitSystem);
                        if (rd.HasValue && !ld.HasValue)
                            return TryInferSingleUnknown(b.Left, targetDim, dims, unitSystem);
                        break;
                    case BinaryOperator.Power:
                        if (!ld.HasValue && b.Right is NumberNode en && ExactRational.TryFromDouble(en.Value, out var re) && !re.IsZero)
                            return TryInferSingleUnknown(b.Left, targetDim.Power(ExactRational.One / re), dims, unitSystem);
                        break;
                }
                return false;
            }

            default:
                return false;
        }
    }

    private static DimensionVector? InferDimension(
        ExpressionNode node,
        Dictionary<string, DimensionVector> dims,
        UnitSystemConfig unitSystem,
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
                return InferDimension(u.Operand, dims, unitSystem, issues, contextEq);

            case BinaryOperationNode b:
                var ld = InferDimension(b.Left, dims, unitSystem, issues, contextEq);
                var rd = InferDimension(b.Right, dims, unitSystem, issues, contextEq);
                switch (b.Operator)
                {
                    case BinaryOperator.Add:
                    case BinaryOperator.Subtract:
                        if (ld.HasValue && rd.HasValue)
                        {
                            if (!ld.Value.HasSameDimensions(rd.Value))
                            {
                                issues?.Add(new UnitCheckIssue(
                                    b.Line > 0 ? b.Line : (contextEq?.Line ?? 0),
                                    contextEq?.ToString() ?? b.ToString() ?? "",
                                    $"Cannot add/subtract incompatible dimensions [{ld.Value.FormatDimensions()}] and [{rd.Value.FormatDimensions()}].",
                                    null,
                                    UnitIssueSeverity.Error));
                                return null;
                            }
                            if (!ld.Value.IsAffineTemperature && !rd.Value.IsAffineTemperature &&
                                !ld.Value.IsDimensionless && !ld.Value.HasSameScale(rd.Value))
                            {
                                string lu = DimensionalUnits.FormatCanonicalUnit(ld.Value);
                                string ru = DimensionalUnits.FormatCanonicalUnit(rd.Value);
                                issues?.Add(new UnitCheckIssue(
                                    b.Line > 0 ? b.Line : (contextEq?.Line ?? 0),
                                    contextEq?.ToString() ?? b.ToString() ?? "",
                                    $"Adding/subtracting different unit scales [{lu}] and [{ru}] without conversion.",
                                    $"Convert [{ru}] to [{lu}] (factor {rd.Value.ScaleToSI / ld.Value.ScaleToSI:G6}) or enable {{$UNITS auto}}.",
                                    UnitIssueSeverity.Warning));
                            }
                        }
                        if (b.Operator == BinaryOperator.Subtract && ld.HasValue && rd.HasValue &&
                            ld.Value.IsAffineTemperature && rd.Value.IsAffineTemperature)
                        {
                            return ld.Value.WithNonAffine(); // T1 - T2 is a temperature difference DeltaK/DeltaR
                        }
                        return ld ?? rd;

                    case BinaryOperator.Multiply:
                        if (ld.HasValue && rd.HasValue) return ld.Value.Multiply(rd.Value);
                        if (ld.HasValue && IsPureNumericExpr(b.Right)) return ld.Value;
                        if (rd.HasValue && IsPureNumericExpr(b.Left)) return rd.Value;
                        return null; // Unknown variable factor => product dimension is unknown until inferred!

                    case BinaryOperator.Divide:
                        if (ld.HasValue && rd.HasValue) return ld.Value.Divide(rd.Value);
                        if (ld.HasValue && IsPureNumericExpr(b.Right)) return ld.Value;
                        if (rd.HasValue && IsPureNumericExpr(b.Left)) return DimensionVector.Dimensionless.Divide(rd.Value);
                        return null;

                    case BinaryOperator.Power:
                        if (ld.HasValue)
                        {
                            double? expVal = TryEvalConstantExponent(b.Right);
                            if (expVal.HasValue && ExactRational.TryFromDouble(expVal.Value, out var rExp))
                                return ld.Value.Power(rExp);
                        }
                        return null;
                }
                return null;

            case FunctionCallNode fn:
                string name = fn.FunctionName.ToUpperInvariant();
                if (fn.ToldUnits is { } told)
                {
                    for (int i = 0; i < Math.Min(told.Arguments.Length, fn.Arguments.Count); i++)
                    {
                        if (InferDimension(fn.Arguments[i], dims, unitSystem, issues, contextEq) is not { } given
                            || told.Arguments[i] is not { } wantedUnit || !DimensionalUnits.TryParse(wantedUnit, out var wanted)) continue;
                        bool same = given.HasSameDimensions(wanted);
                        if (same && (given.IsDimensionless || given.HasSameScale(wanted) && (!given.IsAffineTemperature || !wanted.IsAffineTemperature || given.OffsetToKelvin == wanted.OffsetToKelvin))) continue;
                        issues?.Add(new UnitCheckIssue(
                            fn.Line > 0 ? fn.Line : (contextEq?.Line ?? 0),
                            contextEq?.ToString() ?? fn.ToString() ?? "",
                            $"{fn.FunctionName} expects its argument {fn.Arguments[i]} in [{wantedUnit}], but it is in [{DimensionalUnits.FormatCanonicalUnit(given)}].",
                            null,
                            same ? UnitIssueSeverity.Warning : UnitIssueSeverity.Error));
                    }
                    return told.Result != null && DimensionalUnits.TryParse(told.Result, out var result) ? result : null;
                }
                if (name == "CONVERT" && fn.Arguments.Count == 2)
                {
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
                                contextEq?.ToString() ?? fn.ToString() ?? "",
                                $"Incompatible units in CONVERT('{fStr}', '{tStr}'): [{fd.FormatDimensions()}] vs [{td.FormatDimensions()}].",
                                null,
                                UnitIssueSeverity.Error));
                        }
                        // Multiplying a value in [from] by CONVERT(from, to) converts its scale to [to]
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
                {
                    if (fn.Arguments.Count >= 1)
                    {
                        var argDim = InferDimension(fn.Arguments[0], dims, unitSystem, issues, contextEq);
                        if (argDim.HasValue && !argDim.Value.IsDimensionless)
                        {
                            issues?.Add(new UnitCheckIssue(
                                fn.Line > 0 ? fn.Line : (contextEq?.Line ?? 0),
                                contextEq?.ToString() ?? fn.ToString() ?? "",
                                $"Transcendental function {fn.FunctionName}() requires a dimensionless argument, got [{argDim.Value.FormatDimensions()}].",
                                "Normalize the argument by a matching reference scale.",
                                UnitIssueSeverity.Error));
                        }
                    }
                    return DimensionVector.Dimensionless;
                }
                if (name == "SQRT" && fn.Arguments.Count == 1)
                {
                    var inner = InferDimension(fn.Arguments[0], dims, unitSystem, issues, contextEq);
                    return inner?.Sqrt();
                }
                if (name is "ABS" or "MIN" or "MAX" or "ROUND" or "CEIL" or "FLOOR" or "TRUNC" && fn.Arguments.Count >= 1)
                    return InferDimension(fn.Arguments[0], dims, unitSystem, issues, contextEq);

                // Thermophysical property return units matching active $UnitSystem
                if (ThermophysicalProperties.IsPropertyFunction(fn.FunctionName))
                    return GetThermophysicalReturnDimension(name, unitSystem);

                return null;

            default:
                return null;
        }
    }

    private static bool IsPureNumericExpr(ExpressionNode node) => node switch
    {
        NumberNode n => string.IsNullOrWhiteSpace(n.UnitAnnotation),
        UnaryOperationNode u => IsPureNumericExpr(u.Operand),
        BinaryOperationNode b => IsPureNumericExpr(b.Left) && IsPureNumericExpr(b.Right),
        VariableNode v => string.Equals(v.Name, "pi", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(v.Name, "pi#", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(v.Name, "e#", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static double? TryEvalConstantExponent(ExpressionNode node)
    {
        return node switch
        {
            NumberNode n => n.Value,
            UnaryOperationNode u when u.Operator == UnaryOperator.Minus => -TryEvalConstantExponent(u.Operand),
            UnaryOperationNode u when u.Operator == UnaryOperator.Plus => TryEvalConstantExponent(u.Operand),
            BinaryOperationNode b when b.Operator == BinaryOperator.Divide =>
                TryEvalConstantExponent(b.Left) is double a && TryEvalConstantExponent(b.Right) is double d && Math.Abs(d) > 1e-15
                    ? a / d : null,
            _ => null
        };
    }

    private static DimensionVector? GetThermophysicalReturnDimension(string funcUpper, UnitSystemConfig us)
    {
        string massUnit = us.MassBasis == "molar"
            ? (us.IsSI ? "kmol" : "lbmol")
            : (us.IsSI ? "kg" : "lbm");
        string tempUnit = us.TemperatureUnit;
        string pUnit = us.PressureUnit;
        string eUnit = us.EnergyUnit;
        string lenUnit = us.IsSI ? "m" : "ft";

        string? unitStr = funcUpper switch
        {
            "ENTHALPY" or "H" or "INTENERGY" or "U" or "ENTHALPY_VAPORIZATION" or "ENTHALPY_FUSION"
                or "ENTHALPY_FORMATION" or "ENTHALPY_JANAF" or "GIBBSFREEENERGY" or "HELMHOLTZFREEENERGY"
                or "EXERGY" or "HIGHERHEATINGVALUE" or "HHV" or "LOWERHEATINGVALUE" or "LHV" => $"{eUnit}/{massUnit}",
            "ENTROPY" or "S" or "ENTROPY_JANAF" or "CP" or "SPECHEAT" or "CV" => $"{eUnit}/{massUnit}-{(us.IsSI ? "K" : "R")}",
            "PRESSURE" or "P" or "P_SAT" or "P_CRIT" or "P_TRIPLE" or "FUGACITY" => pUnit,
            "TEMPERATURE" or "T" or "T_SAT" or "T_CRIT" or "T_TRIPLE" or "T_NBP" or "DEWPOINT" or "WETBULB" => tempUnit,
            "VOLUME" or "V" or "V_CRIT" => $"{lenUnit}^3/{massUnit}",
            "DENSITY" or "RHO" => $"{massUnit}/{lenUnit}^3",
            "VISCOSITY" or "MU" => us.IsSI ? "Pa-s" : "lbm/ft-s",
            "KINEMATICVISCOSITY" or "THERMALDIFFUSIVITY" => us.IsSI ? "m^2/s" : "ft^2/s",
            "CONDUCTIVITY" or "K" => us.IsSI ? "W/m-K" : "Btu/hr-ft-R",
            "SOUNDSPEED" => us.IsSI ? "m/s" : "ft/s",
            "SURFACETENSION" => us.IsSI ? "N/m" : "lbf/ft",
            "VOLEXPCOEF" => us.IsSI ? "1/K" : "1/R",
            "ISOTHERMALCOMPRESS" => $"1/{pUnit}",
            "JOULETHOMSON" => us.IsSI ? "K/Pa" : "R/psia",
            "MOLARMASS" => "kg/kmol",
            "QUALITY" or "X" or "PRANDTL" or "RELHUM" or "HUMRAT" or "COMPRESSIBILITYFACTOR"
                or "ISENTROPICEXPONENT" or "ACENTRICFACTOR" => "-",
            _ => null
        };
        return unitStr != null && DimensionalUnits.TryParse(unitStr, out var dv) ? dv : null;
    }

    public static string? ExtractUnitArgText(ExpressionNode arg)
    {
        return arg switch
        {
            StringLiteralNode sl => sl.Value,
            VariableNode v => v.Name,
            NumberNode n => n.Value.ToString(CultureInfo.InvariantCulture),
            BinaryOperationNode b => FormatBinaryUnitArg(b),
            _ => null
        };
    }

    private static string? FormatBinaryUnitArg(BinaryOperationNode b)
    {
        string? left = ExtractUnitArgText(b.Left);
        string? right = ExtractUnitArgText(b.Right);
        if (left == null || right == null) return null;
        string op = b.Operator switch
        {
            BinaryOperator.Divide => "/",
            BinaryOperator.Multiply => "*",
            BinaryOperator.Power => "^",
            BinaryOperator.Subtract => "-",
            BinaryOperator.Add => "+",
            _ => ""
        };
        if (b.Operator == BinaryOperator.Power && b.Left is BinaryOperationNode)
            left = $"({left})";
        if (b.Operator == BinaryOperator.Divide && b.Right is BinaryOperationNode rb &&
            rb.Operator is BinaryOperator.Multiply or BinaryOperator.Divide or BinaryOperator.Subtract)
            right = $"({right})";
        return $"{left}{op}{right}";
    }
}
