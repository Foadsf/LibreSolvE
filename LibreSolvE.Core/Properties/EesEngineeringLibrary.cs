// LibreSolvE.Core/Properties/EesEngineeringLibrary.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Built-in EES Engineering Library routines:
///   - HX(Type$, NTU, C_dot_1, C_dot_2, Mode$)  [Nellis &amp; Klein / Incropera &amp; DeWitt effectiveness-NTU]
///   - CALL NASA(Species$, T : cp, h, s)         [JANAF / NASA 7-coeff thermochemical properties]
///   - CALL NH3H2O(Code, In1, In2, In3 : T, P, x, h, s, u, v, Qu) [Ibrahim-Klein NH3-H2O binary mixture]
///   - CALL CURVEFIT1D(Model$, X[..], Y[..] : a[..], rms, bias, R2, a_err[..])
/// </summary>
public static class EesEngineeringLibrary
{
    // =========================================================================
    // 1. Heat Exchanger Effectiveness-NTU Library: HX(Type$, val, C1, C2, Mode$)
    // =========================================================================

    public static double EvaluateHX(string hxType, double arg1, double c1, double c2, string mode)
    {
        string type = (hxType ?? "counterflow").Trim().ToLowerInvariant().Replace(" ", "_").Replace("-", "_");
        string m = (mode ?? "epsilon").Trim().ToLowerInvariant();
        double cMin = Math.Min(Math.Abs(c1), Math.Abs(c2));
        double cMax = Math.Max(Math.Abs(c1), Math.Abs(c2));
        double cr = cMax <= 1e-30 ? 0.0 : Math.Clamp(cMin / cMax, 0.0, 1.0);

        if (m is "epsilon" or "eff" or "effectiveness")
            return ComputeHxEffectiveness(type, Math.Max(0.0, arg1), cr, c1, c2);

        if (m is "ntu")
        {
            double targetEff = Math.Clamp(arg1, 0.0, 0.999999);
            if (targetEff <= 0.0) return 0.0;
            // Invert effectiveness(NTU) via monotonic bracketed bisection
            double lo = 0.0, hi = 1.0;
            while (hi < 1e4 && ComputeHxEffectiveness(type, hi, cr, c1, c2) < targetEff)
                hi *= 2.0;
            for (int iter = 0; iter < 80; iter++)
            {
                double mid = 0.5 * (lo + hi);
                double eMid = ComputeHxEffectiveness(type, mid, cr, c1, c2);
                if (Math.Abs(eMid - targetEff) < 1e-12) return mid;
                if (eMid < targetEff) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }

        // Default: treat arg1 as NTU and return effectiveness
        return ComputeHxEffectiveness(type, Math.Max(0.0, arg1), cr, c1, c2);
    }

    private static double ComputeHxEffectiveness(string type, double ntu, double cr, double c1, double c2)
    {
        if (ntu <= 0.0) return 0.0;
        if (cr < 1e-10 || type.Contains("condens") || type.Contains("evap") || type.Contains("boiler"))
            return 1.0 - Math.Exp(-ntu);

        if (type.Contains("counter"))
        {
            if (Math.Abs(1.0 - cr) < 1e-7) return ntu / (1.0 + ntu);
            double e = Math.Exp(-ntu * (1.0 - cr));
            return (1.0 - e) / (1.0 - cr * e);
        }

        if (type.Contains("parallel") || type.Contains("co_flow") || type.Contains("coflow"))
        {
            return (1.0 - Math.Exp(-ntu * (1.0 + cr))) / (1.0 + cr);
        }

        if (type is "crossflow_both_unmixed_exact") return CrossflowBothUnmixedExact(ntu, cr);
        // EES uses the approximation tabulated by Incropera and DeWitt, up to 2 % below the exact series.
        if (type.Contains("crossflow_both_unmixed") || type == "crossflow" || type.Contains("unmixed_unmixed"))
            return 1.0 - Math.Exp(Math.Pow(ntu, 0.22) / cr * (Math.Exp(-cr * Math.Pow(ntu, 0.78)) - 1.0));

        if (type.Contains("crossflow_one_unmixed") || type.Contains("mixed_unmixed") || type.Contains("unmixed_mixed"))
        {
            // C_max mixed, C_min unmixed vs C_min mixed, C_max unmixed
            bool cMaxMixed = type.Contains("cmax_mixed") || (c1 <= c2);
            if (cMaxMixed)
                return (1.0 / cr) * (1.0 - Math.Exp(-cr * (1.0 - Math.Exp(-ntu))));
            return 1.0 - Math.Exp(-(1.0 / cr) * (1.0 - Math.Exp(-cr * ntu)));
        }

        if (type.Contains("crossflow_both_mixed") || type.Contains("mixed_mixed"))
        {
            double denom = 1.0 / (1.0 - Math.Exp(-ntu)) + cr / (1.0 - Math.Exp(-ntu * cr)) - 1.0 / ntu;
            return 1.0 / denom;
        }

        if (type.Contains("shell"))
        {
            int nShells = 1;
            if (type.EndsWith("_2")) nShells = 2;
            else if (type.EndsWith("_3")) nShells = 3;
            else if (type.EndsWith("_4")) nShells = 4;

            double ntu1 = ntu / nShells;
            double s = Math.Sqrt(1.0 + cr * cr);
            double e1 = 2.0 / (1.0 + cr + s * (1.0 + Math.Exp(-ntu1 * s)) / (1.0 - Math.Exp(-ntu1 * s)));
            if (nShells == 1) return e1;
            if (Math.Abs(1.0 - cr) < 1e-7) return nShells * e1 / (1.0 + (nShells - 1) * e1);
            double r = (1.0 - e1 * cr) / (1.0 - e1);
            double rn = Math.Pow(r, nShells);
            return (rn - 1.0) / (rn - cr);
        }

        // Default fallback: counterflow
        if (Math.Abs(1.0 - cr) < 1e-7) return ntu / (1.0 + ntu);
        double ex = Math.Exp(-ntu * (1.0 - cr));
        return (1.0 - ex) / (1.0 - cr * ex);
    }

    private static double CrossflowBothUnmixedExact(double ntu, double cr)
    {
        // Mason (1955) / Baclic exact infinite series for unmixed-unmixed crossflow:
        // eps = (1 / (Cr * NTU)) * sum_{n=0..inf} [ (1 - e^{-NTU} sum_{k=0..n} NTU^k/k!) * (1 - e^{-Cr*NTU} sum_{k=0..n} (Cr*NTU)^k/k!) ]
        double a = ntu;
        double b = cr * ntu;
        if (a > 40.0 || b > 40.0)
            return 1.0 - Math.Exp((Math.Pow(ntu, 0.22) / cr) * (Math.Exp(-cr * Math.Pow(ntu, 0.78)) - 1.0));

        double ea = Math.Exp(-a), eb = Math.Exp(-b);
        double ta = 1.0, tb = 1.0;
        double sa = 1.0, sb = 1.0;
        double sum = (1.0 - ea * sa) * (1.0 - eb * sb);
        for (int n = 1; n <= 80; n++)
        {
            ta *= a / n; sa += ta;
            tb *= b / n; sb += tb;
            double pA = Math.Max(0.0, 1.0 - ea * sa);
            double pB = Math.Max(0.0, 1.0 - eb * sb);
            double term = pA * pB;
            sum += term;
            if (term < 1e-15 * Math.Max(1.0, sum)) break;
        }
        return Math.Clamp(sum / Math.Max(1e-15, b), 0.0, 1.0);
    }

    // =========================================================================
    // 2. NASA / JANAF External Procedure: CALL NASA(Species$, T : cp, h, s)
    // =========================================================================

    /// <summary>T in K, cp and s in kJ/kmol-K and h in kJ/kmol whatever the unit system is, as in EES.</summary>
    public static (double Cp, double H, double S) EvaluateNasa(string species, double T)
    {
        string name = species.Trim().Trim('\'', '"');
        if (!NasaCeaDatabase.TryGetSpecies(name, out var found)) throw new ArgumentException($"NASA: there is no substance '{name}' in the database.");
        var (cp, h, s) = NasaCeaDatabase.EvaluateMolarSI(found, T);
        return (cp, h, s); // J/mol is kJ/kmol
    }

    // =========================================================================
    // 3. CURVEFIT1D Procedure: CALL CURVEFIT1D(Model$, X[], Y[] : a[], rms, bias, R2, a_err[])
    // =========================================================================

    public static (double[] Coeffs, double Rms, double Bias, double R2, double[] CoeffErrors) EvaluateCurveFit1D(
        string modelSpec, double[] xs, double[] ys)
    {
        string m = (modelSpec ?? "poly2").Trim().ToLowerInvariant();
        if (m.StartsWith("poly") && int.TryParse(m[4..], out int deg))
        {
            int d = Math.Clamp(deg, 1, Math.Min(10, xs.Length - 1));
            double[] c = MathNet.Numerics.Fit.Polynomial(xs, ys, d);
            var pred = xs.Select(x =>
            {
                double s = 0, xp = 1;
                for (int k = 0; k < c.Length; k++) { s += c[k] * xp; xp *= x; }
                return s;
            }).ToArray();
            double mean = ys.Average();
            double ssRes = 0, ssTot = 0, sumErr = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                double err = ys[i] - pred[i];
                ssRes += err * err;
                sumErr += err;
                double dv = ys[i] - mean;
                ssTot += dv * dv;
            }
            int dof = Math.Max(1, xs.Length - c.Length);
            double rms = Math.Sqrt(ssRes / xs.Length);
            double bias = sumErr / xs.Length;
            double r2 = ssTot < 1e-30 ? 1.0 : 1.0 - ssRes / ssTot;
            double sigma2 = ssRes / dof;

            // Standard errors from sqrt(sigma^2 * diag((X^T X)^-1))
            var errs = new double[c.Length];
            try
            {
                var X = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(xs.Length, c.Length);
                for (int i = 0; i < xs.Length; i++)
                {
                    double xp = 1.0;
                    for (int k = 0; k < c.Length; k++) { X[i, k] = xp; xp *= xs[i]; }
                }
                var cov = (X.Transpose() * X).Inverse() * sigma2;
                for (int k = 0; k < c.Length; k++)
                    errs[k] = Math.Sqrt(Math.Max(0.0, cov[k, k]));
            }
            catch
            {
                for (int k = 0; k < c.Length; k++) errs[k] = rms;
            }
            return (c, rms, bias, r2, errs);
        }

        var fit = CurveFitter.Fit(xs, ys, m);
        var defaultErrs = fit.Coefficients.Select(_ => fit.Rmse).ToArray();
        return (fit.Coefficients, fit.Rmse, 0.0, fit.RSquared, defaultErrs);
    }
}
