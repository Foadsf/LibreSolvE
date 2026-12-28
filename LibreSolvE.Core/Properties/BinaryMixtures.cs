// LibreSolvE.Core/Properties/BinaryMixtures.cs
using System;
using System.Collections.Generic;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Pure-managed binary working-fluid thermodynamic property models matching F-Chart EES:
///   1. NH3H2O (Ammonia-Water): unit-system wrapper around <see cref="AmmoniaWater"/> (Ibrahim &amp; Klein 1993).
///   2. LiBrH2O (Lithium Bromide-Water): ASHRAE / Patek &amp; Klomfar (2006)
///      Duhring vapor pressure, enthalpy, specific heat, density, and crystallization limit.
/// All internal calculations use SI (K, Pa, kg/kg mass fraction, J/kg, m^3/kg); inputs and
/// outputs honor the active EES $UnitSystem.
/// </summary>
public static class BinaryMixtures
{
    private static readonly Dictionary<string, int> Nh3H2OKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["T"] = 1, ["P"] = 2, ["X"] = 3, ["H"] = 4, ["S"] = 5, ["U"] = 6, ["V"] = 7, ["Q"] = 8
    };

    /// <summary>Property-function form, e.g. Enthalpy(NH3H2O, T=, P=, x=), in the active unit system.
    /// EES itself offers only CALL NH3H2O, which always works in K, bar and kJ/kg.</summary>
    public static double EvaluateNh3H2O(string propUpper, Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        double perKgK = FromJPerKgK(1000.0, units), volume = FromM3PerKg(1.0, units);
        var known = new Dictionary<int, double>();
        foreach (var (name, value) in namedInputs)
        {
            if (!Nh3H2OKeys.TryGetValue(name, out int key)) throw new ArgumentException($"NH3H2O does not accept the input '{name}'.");
            known[key] = key switch
            {
                1 => ToKelvin(value, units),
                2 => ToPa(value, units) / 1e5,
                4 or 6 => ToJPerKg(value, units) / 1000.0,
                5 => value / perKgK,
                7 => value / volume,
                _ => value
            };
        }
        var st = AmmoniaWater.Solve(known);
        return propUpper switch
        {
            "TEMPERATURE" => FromKelvin(st.T, units),
            "PRESSURE" => FromPa(st.P * 1e5, units),
            "MASSFRACTION" => st.X,
            "QUALITY" => st.Q,
            "ENTHALPY" => FromJPerKg(st.H * 1000.0, units),
            "INTENERGY" => FromJPerKg(st.U * 1000.0, units),
            "ENTROPY" => st.S * perKgK,
            "VOLUME" => st.V * volume,
            "DENSITY" => 1.0 / (st.V * volume),
            "CP" or "SPECHEAT" => (AmmoniaWater.FromTPX(st.T + 0.01, st.P, st.X).H - AmmoniaWater.FromTPX(st.T - 0.01, st.P, st.X).H) / 0.02 * perKgK,
            _ => throw new ArgumentException($"Unsupported NH3H2O property '{propUpper}'.")
        };
    }

    // =========================================================================
    // LiBrH2O (Lithium Bromide-Water Absorption Chiller Solution - ASHRAE)
    // =========================================================================
    public static double EvaluateLiBrH2O(string propUpper, Dictionary<string, double> namedInputs, UnitSystemConfig units)
    {
        bool hasT = namedInputs.TryGetValue("T", out double tIn);
        bool hasP = namedInputs.TryGetValue("P", out double pIn);
        bool hasX = namedInputs.TryGetValue("X", out double xIn);
        // The mass fraction may be given as 0..1 or in percent.
        double x = xIn <= 1 ? 100 * xIn : xIn;
        double t = ToKelvin(tIn, units) - 273.15, p = ToPa(pIn, units) / 1000;
        if (hasT && hasX) p = LithiumBromide.Pressure(t, x);
        else if (hasP && hasX) t = LithiumBromide.Temperature(p, x);
        else if (hasT && hasP) x = LithiumBromide.Concentration(t, p);
        else throw new ArgumentException("LiBrH2O requires two state inputs among (T, P, x).");

        return propUpper switch
        {
            "TEMPERATURE" => FromKelvin(t + 273.15, units),
            "PRESSURE" => FromPa(1000 * p, units),
            "MASSFRACTION" => x / 100,
            "ENTHALPY" => FromJPerKg(1000 * LithiumBromide.Enthalpy(t, x), units),
            "CP" or "SPECHEAT" => FromJPerKgK(1000 * LithiumBromide.SpecificHeat(t, x), units),
            "VOLUME" => FromM3PerKg(LithiumBromide.Volume(t, x) / 1000, units),
            "DENSITY" => 1 / FromM3PerKg(LithiumBromide.Volume(t, x) / 1000, units),
            "VISCOSITY" when units.IsSI => LithiumBromide.Viscosity(t, x),
            "CONDUCTIVITY" when units.IsSI => LithiumBromide.Conductivity(t, x),
            _ => throw new ArgumentException($"Unsupported LiBrH2O property '{propUpper}'.")
        };
    }

    // --- Unit helpers matching ThermophysicalProperties ---
    private static double ToKelvin(double v, UnitSystemConfig u) => u.TemperatureUnit switch
    {
        "C" => v + 273.15,
        "F" => (v + 459.67) * 5.0 / 9.0,
        "R" => v * 5.0 / 9.0,
        _ => v
    };
    private static double FromKelvin(double k, UnitSystemConfig u) => u.TemperatureUnit switch
    {
        "C" => k - 273.15,
        "F" => k * 9.0 / 5.0 - 459.67,
        "R" => k * 9.0 / 5.0,
        _ => k
    };
    private static double ToPa(double v, UnitSystemConfig u) => u.PressureUnit switch
    {
        "kPa" => v * 1000.0,
        "bar" => v * 1.0e5,
        "MPa" => v * 1.0e6,
        "atm" => v * 101325.0,
        "psia" or "psi" => v * 6894.757293168,
        _ => v
    };
    private static double FromPa(double pa, UnitSystemConfig u) => u.PressureUnit switch
    {
        "kPa" => pa / 1000.0,
        "bar" => pa / 1.0e5,
        "MPa" => pa / 1.0e6,
        "atm" => pa / 101325.0,
        "psia" or "psi" => pa / 6894.757293168,
        _ => pa
    };
    private static double ToJPerKg(double v, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => v * 1000.0,
        "MJ" => v * 1.0e6,
        "Btu" => v * 2326.0,
        _ => v
    };
    private static double FromJPerKg(double j, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => j / 1000.0,
        "MJ" => j / 1.0e6,
        "Btu" => j / 2326.0,
        _ => j
    };
    private static double FromJPerKgK(double jk, UnitSystemConfig u) => u.EnergyUnit switch
    {
        "kJ" => jk / 1000.0,
        "MJ" => jk / 1.0e6,
        "Btu" => jk / 4186.8,
        _ => jk
    };
    private static double FromM3PerKg(double v, UnitSystemConfig u) => u.IsSI ? v : v * 16.01846337396;
}
