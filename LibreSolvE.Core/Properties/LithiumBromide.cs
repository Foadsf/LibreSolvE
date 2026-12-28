namespace LibreSolvE.Core.Properties;

/// <summary>
/// Solutions of lithium bromide in water, from the sources of EES's library LIBR: the ASHRAE Handbook of Fundamentals 1989 for pressure,
/// temperature and enthalpy, DiGuilio et al. (ASHRAE Trans. 96, 702, 1990) for the conductivity, Lee et al. (ASHRAE Trans. 96, 709, 1990)
/// for the viscosity, and the data of Uemura and Hasaba (1964) for the volume. T in °C, P in kPa, X in percent of mass, energies in kJ/kg.
/// </summary>
public static class LithiumBromide
{
    private static double Polynomial(double x, params double[] c)
    {
        double sum = 0;
        for (int i = c.Length - 1; i >= 0; i--) sum = sum * x + c[i];
        return sum;
    }

    // The Dühring lines: a solution at T has the vapour pressure of water at (T - B)/A.
    private static double A(double x) => Polynomial(x, -2.00755, 0.16976, -3.133362e-3, 1.97668e-5);
    private static double B(double x) => Polynomial(x, 124.937, -7.71649, 0.152286, -7.95090e-4);

    private static double WaterPressure(double t)
    {
        double k = t + 273.15;
        return Math.Pow(10, 7.05 - 1596.49 / k - 104095.5 / (k * k));
    }

    private static double WaterTemperature(double p)
    {
        const double D = 1596.49, E = 104095.5;
        double left = 7.05 - Math.Log10(p);
        return 2 * E / (Math.Sqrt(D * D + 4 * E * left) - D) - 273.15;
    }

    private static void Check(string what, double value, double low, double high, string unit)
    {
        if (!(value >= low && value <= high)) throw new ArgumentException($"{what} of {value:G5} {unit} is outside the range of the lithium bromide data, {low} to {high} {unit}.");
    }

    public static double Pressure(double t, double x) { Check("the concentration", x, 40, 75, "%"); return WaterPressure((t - B(x)) / A(x)); }
    public static double Temperature(double p, double x) { Check("the concentration", x, 40, 75, "%"); return B(x) + A(x) * WaterTemperature(p); }

    /// <summary>The concentration of the solution that is saturated at T and P.</summary>
    public static double Concentration(double t, double p)
    {
        double water = WaterTemperature(p), low = 40, high = 75;
        double Miss(double x) => B(x) + A(x) * water - t;
        if (Miss(low) > 0 || Miss(high) < 0) throw new ArgumentException($"no lithium bromide solution between 40 % and 75 % is saturated at {t:G5} °C and {p:G5} kPa.");
        for (int i = 0; i < 60; i++) { double mid = (low + high) / 2; if (Miss(mid) < 0) low = mid; else high = mid; }
        return (low + high) / 2;
    }

    private static double H0(double x) => Polynomial(x, -2024.33, 163.309, -4.88161, 6.302948e-2, -2.913705e-4);
    private static double H1(double x) => Polynomial(x, 18.2829, -1.1691757, 3.248041e-2, -4.034184e-4, 1.8520569e-6);
    private static double H2(double x) => Polynomial(x, -3.7008214e-2, 2.8877666e-3, -8.1313015e-5, 9.9116628e-7, -4.4441207e-9);

    public static double Enthalpy(double t, double x) { Check("the concentration", x, 40, 75, "%"); return H0(x) + t * (H1(x) + t * H2(x)); }
    public static double SpecificHeat(double t, double x) { Check("the concentration", x, 40, 75, "%"); return H1(x) + 2 * t * H2(x); }

    /// <summary>[cm^3/g]</summary>
    public static double Volume(double t, double x) => 1.01418 + 0.0002 * t - 0.00711 * x;

    /// <summary>[Pa-s]</summary>
    public static double Viscosity(double t, double x)
    {
        Check("the temperature", t, 24.85, 199.85, "°C");
        Check("the concentration", x, 45, 65, "%");
        double k = t + 273.15;
        return 1e-3 * Math.Exp(Polynomial(x, -494.122, 16.3967, -0.14511) + Polynomial(x, 28606.4, -934.568, 8.52755) / k + Polynomial(x, 70.3848, -2.35014, 0.0207809) * Math.Log(k));
    }

    /// <summary>[W/m-K]</summary>
    public static double Conductivity(double t, double x)
    {
        Check("the temperature", t, 16.85, 191.85, "°C");
        Check("the concentration", x, 30, 65, "%");
        double k = t + 273.16;
        return 1e-3 * Polynomial(x, Polynomial(k, -1407.5255, 11.051253, -1.4674147e-2), Polynomial(k, 38.985550, -0.24047484, 3.4807273e-4), Polynomial(k, -0.26502516, 1.5191536e-3, -2.3226242e-6));
    }

    /// <summary>
    /// Liquid and steam from a mixture with enthalpy h and concentration z at pressure p: the steam in percent of mass, the temperature, the
    /// concentration of the liquid and the enthalpies of both. A liquid below saturation gives a negative percentage, as in EES.
    /// </summary>
    public static double[] Flash(double h, double p, double z)
    {
        double Miss(double q)
        {
            double liquid = z / (1 - q), t = Temperature(p, liquid);
            return (1 - q) * Enthalpy(t, liquid) + q * (2500 + 1.878 * t) - h;
        }
        double low = Math.Max(1 - z / 40, -0.3), high = 1 - z / 75;
        if (Miss(low) > 0 || Miss(high) < 0) throw new ArgumentException($"no mixture of lithium bromide solution and steam at {p:G5} kPa has an enthalpy of {h:G5} kJ/kg and a concentration of {z:G5} %.");
        for (int i = 0; i < 60; i++) { double mid = (low + high) / 2; if (Miss(mid) < 0) low = mid; else high = mid; }
        double steam = (low + high) / 2, x = z / (1 - steam), at = Temperature(p, x);
        return new[] { 100 * steam, at, x, Enthalpy(at, x), 2500 + 1.878 * at };
    }

    // ------------------------------------------------------------------ as EES's library gives them, in SI or English units

    /// <summary>EES's functions T_LiBr, P_LiBr, X_LiBr, H_LiBr, V_LiBr, Visc_LiBr and Cond_LiBr.</summary>
    public static double Function(string name, string units, double first, double second)
    {
        bool si = IsSI(name, units);
        double T(double t) => si ? t : (t - 32) / 1.8;
        double P(double p) => si ? p : p * 6.894757293168;
        return name.ToUpperInvariant() switch
        {
            "P_LIBR" => Pressure(T(first), second) / (si ? 1 : 6.894757293168),
            "T_LIBR" => Temperature(P(first), second) is var t && si ? t : t * 1.8 + 32,
            "X_LIBR" => Concentration(T(first), P(second)),
            "H_LIBR" => Enthalpy(T(first), second) / (si ? 1 : 2.326),
            "V_LIBR" => Volume(T(first), second) * (si ? 1 : 0.016018463),
            "VISC_LIBR" => Viscosity(T(first), second) * (si ? 1 : 2419.0883),
            "COND_LIBR" => Conductivity(T(first), second) / (si ? 1 : 1.7307347),
            _ => throw new ArgumentException($"There is no function {name}.")
        };
    }

    /// <summary>Q_LiBr(Units$, H, P, Z : Q, T, Xl, hl, hv)</summary>
    public static double[] Procedure(string units, double h, double p, double z)
    {
        bool si = IsSI("Q_LiBr", units);
        double[] r = Flash(si ? h : h * 2.326, si ? p : p * 6.894757293168, z);
        return si ? r : new[] { r[0], r[1] * 1.8 + 32, r[2], r[3] / 2.326, r[4] / 2.326 };
    }

    private static bool IsSI(string name, string units) => units.Trim().ToUpperInvariant() switch
    {
        "SI" => true,
        "ENG" => false,
        _ => throw new ArgumentException($"{name} needs the units, 'SI' or 'Eng', as its first argument.")
    };
}
