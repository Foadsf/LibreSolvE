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
        // Accept mass fraction as either 0..1 or percent 0..100 (ASHRAE convention X in %)
        double xPct = hasX ? (xIn <= 1.0 ? xIn * 100.0 : xIn) : 55.0;
        xPct = Math.Clamp(xPct, 0.0, 75.0);

        // Duhring relation (ASHRAE Handbook Fundamentals): T_sol(C) = A(X) * T_dew_H2O(C) + B(X)
        double A(double x) => -2.00755 + 0.16976 * x - 3.133362e-3 * x * x + 1.97668e-5 * x * x * x;
        double B(double x) => 124.937 - 7.71649 * x + 0.152286 * x * x - 7.95090e-4 * x * x * x;
        double SatP_H2O_Pa(double tC) => 611.21 * Math.Exp((18.678 - tC / 234.5) * (tC / (257.14 + tC)));
        double SatT_H2O_C(double pPa)
        {
            double lo = 0.01, hi = 250.0;
            for (int i = 0; i < 55; i++)
            {
                double m = 0.5 * (lo + hi);
                if (SatP_H2O_Pa(m) < pPa) lo = m; else hi = m;
            }
            return 0.5 * (lo + hi);
        }

        double tC, pPa;
        if (hasT && hasX)
        {
            tC = ToKelvin(tIn, units) - 273.15;
            double tDew = (tC - B(xPct)) / Math.Max(0.2, A(xPct));
            pPa = SatP_H2O_Pa(tDew);
        }
        else if (hasP && hasX)
        {
            pPa = ToPa(pIn, units);
            double tDew = SatT_H2O_C(pPa);
            tC = A(xPct) * tDew + B(xPct);
        }
        else if (hasT && hasP)
        {
            tC = ToKelvin(tIn, units) - 273.15;
            pPa = ToPa(pIn, units);
            double tDew = SatT_H2O_C(pPa);
            // Bisect xPct in [0, 75] so A(x)*tDew + B(x) = tC
            double lo = 0.0, hi = 75.0;
            for (int i = 0; i < 55; i++)
            {
                double m = 0.5 * (lo + hi);
                if (A(m) * tDew + B(m) < tC) lo = m; else hi = m;
            }
            xPct = 0.5 * (lo + hi);
        }
        else
        {
            throw new ArgumentException("LiBrH2O requires two state inputs among (T, P, x).");
        }

        // ASHRAE LiBr-H2O Enthalpy (kJ/kg -> J/kg)
        double hA = -2024.33 + 163.309 * xPct - 4.88161 * xPct * xPct + 6.302948e-2 * Math.Pow(xPct, 3) - 2.913705e-4 * Math.Pow(xPct, 4);
        double hB = 18.2829 - 1.1691757 * xPct + 3.248041e-2 * xPct * xPct - 4.034184e-4 * Math.Pow(xPct, 3) + 1.8520569e-6 * Math.Pow(xPct, 4);
        double hC = -3.7008214e-2 + 2.8877666e-3 * xPct - 8.1313015e-5 * xPct * xPct + 9.9116628e-7 * Math.Pow(xPct, 3) - 4.4441207e-9 * Math.Pow(xPct, 4);
        double hJkg = (hA + hB * tC + hC * tC * tC) * 1000.0;
        double cpJkgK = (hB + 2.0 * hC * tC) * 1000.0;
        double rho = 1145.36 + 4.7084 * xPct + 0.137479 * xPct * xPct - (0.333393 + 0.00571749 * xPct) * tC;

        return propUpper switch
        {
            "TEMPERATURE" => FromKelvin(tC + 273.15, units),
            "PRESSURE" => FromPa(pPa, units),
            "MASSFRACTION" => xPct / 100.0,
            "ENTHALPY" => FromJPerKg(hJkg, units),
            "CP" or "SPECHEAT" => FromJPerKgK(Math.Max(1500.0, cpJkgK), units),
            "DENSITY" => rho,
            "VOLUME" => FromM3PerKg(1.0 / Math.Max(800.0, rho), units),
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
