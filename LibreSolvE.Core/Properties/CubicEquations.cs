namespace LibreSolvE.Core.Properties;

/// <summary>
/// The equations of state of Soave (Chem. Eng. Science 27, 1197, 1972) and Peng and Robinson (Ind. Eng. Chem. Fundam. 15, 59, 1976) in
/// reduced form, with the arguments and results of EES's libraries Gen_EOS and Peng_Robinson.
/// </summary>
public static class CubicEquations
{
    /// <summary>The largest or the smallest positive root of z^3 + b z^2 + c z + d.</summary>
    private static double Root(double b, double c, double d, bool largest)
    {
        double p = c - b * b / 3, q = 2 * b * b * b / 27 - b * c / 3 + d, shift = -b / 3;
        double disc = q * q / 4 + p * p * p / 27;
        double z;
        if (disc > 0)
        {
            double root = Math.Sqrt(disc);
            z = Math.Cbrt(-q / 2 + root) + Math.Cbrt(-q / 2 - root) + shift;
        }
        else
        {
            double r = 2 * Math.Sqrt(-p / 3), angle = p == 0 ? 0 : Math.Acos(Math.Clamp(3 * q / (p * r), -1, 1)) / 3;
            var roots = Enumerable.Range(0, 3).Select(k => r * Math.Cos(angle - 2 * Math.PI * k / 3) + shift).Where(x => x > 0).ToList();
            z = roots.Count == 0 ? double.NaN : largest ? roots.Max() : roots.Min();
        }
        for (int i = 0; i < 3; i++)
        {
            double slope = (3 * z + 2 * b) * z + c;
            if (Math.Abs(slope) < 1e-9) break;
            z -= (((z + b) * z + c) * z + d) / slope;
        }
        return z;
    }

    // ------------------------------------------------------------------ Soave

    private readonly record struct SoaveState(double Tr, double Z, double B, double AoverB, double Slope);

    /// <param name="w">The acentric factor; 0.1 when it is left out.</param>
    private static SoaveState Soave(double tr, double pr, double w)
    {
        if (!(tr > 0 && pr >= 0)) throw new ArgumentException("the reduced temperature and pressure must be positive.");
        double m = 0.480 + 1.574 * w - 0.176 * w * w, root = 1 + m * (1 - Math.Sqrt(tr)), alpha = root * root;
        double a = 0.42747 * alpha * pr / (tr * tr), b = 0.08664 * pr / tr;
        return new SoaveState(tr, Root(-1, a - b - b * b, -a * b, largest: true), b, 0.42747 / 0.08664 * alpha / tr, m * Math.Sqrt(tr) / root);
    }

    private static double Log(SoaveState s) => Math.Log(1 + s.B / s.Z);

    public static double Compressibility(double tr, double pr, double w = 0.1) => Soave(tr, pr, w).Z;

    /// <summary>(h of the ideal gas - h)/(R Tc)</summary>
    public static double EnthalpyDeparture(double tr, double pr, double w = 0.1)
    {
        var s = Soave(tr, pr, w);
        return tr * (1 - s.Z + s.AoverB * (1 + s.Slope) * Log(s));
    }

    /// <summary>(s of the ideal gas - s)/R at the same temperature and pressure</summary>
    public static double EntropyDeparture(double tr, double pr, double w = 0.1)
    {
        var s = Soave(tr, pr, w);
        return s.AoverB * s.Slope * Log(s) - Math.Log(s.Z - s.B);
    }

    public static double FugacityCoefficient(double tr, double pr, double w = 0.1)
    {
        var s = Soave(tr, pr, w);
        return Math.Exp(s.Z - 1 - Math.Log(s.Z - s.B) - s.AoverB * Log(s));
    }

    // ------------------------------------------------------------------ Peng and Robinson

    private const double Ka = 0.45724, Kb = 0.07780;
    private static readonly double Root2 = Math.Sqrt(2);

    private static double Kappa(double w) => 0.37464 + 1.54226 * w - 0.26992 * w * w;
    private static double PengLog(double z, double b) => Math.Log((z + (1 + Root2) * b) / (z + (1 - Root2) * b));

    /// <summary>AB_PR(Tr, Pr, w : A, B)</summary>
    public static (double A, double B) PengRobinson(double tr, double pr, double w)
    {
        double root = 1 + Kappa(w) * (1 - Math.Sqrt(tr));
        return (Ka * root * root * pr / (tr * tr), Kb * pr / tr);
    }

    public static double PengRobinsonZ(double a, double b, bool vapor) => Root(b - 1, a - 3 * b * b - 2 * b, -(a * b - b * b - b * b * b), vapor);

    /// <summary>(h of the ideal gas - h)/(R Tc) of a pure fluid</summary>
    public static double PengRobinsonEnthalpyDeparture(double tr, double w, double z, double b)
    {
        double k = Kappa(w), root = 1 + k * (1 - Math.Sqrt(tr));
        return tr * (1 - z) + Ka / Kb / (2 * Root2) * root * (root + k * Math.Sqrt(tr)) * PengLog(z, b);
    }

    /// <summary>(s of the ideal gas - s)/R of a pure fluid</summary>
    public static double PengRobinsonEntropyDeparture(double tr, double w, double z, double b)
    {
        double k = Kappa(w), root = 1 + k * (1 - Math.Sqrt(tr));
        return Ka / Kb / (2 * Root2) * root * k / Math.Sqrt(tr) * PengLog(z, b) - Math.Log(z - b);
    }

    public static double PengRobinsonFugacity(double z, double a, double b) => Math.Exp(z - 1 - Math.Log(z - b) - a / (2 * Root2 * b) * PengLog(z, b));

    /// <summary>N, then the given number of arrays with N values, then k[1..N,1..N]; other values may stand after N.</summary>
    private static (int N, double[] Scalars, double[][] Arrays, Func<int, int, double> K) Mixture(string name, double[] v, int scalars, int arrays)
    {
        int n = v.Length == 0 ? 0 : (int)Math.Round(v[0]), count = 1 + scalars + arrays * n + n * n;
        if (n < 1 || v.Length != count) throw new ArgumentException($"{name} for {n} components needs {count} values, with k[1..{n},1..{n}] as the last {n * n}, and got {v.Length}.");
        return (n, v[1..(1 + scalars)], Enumerable.Range(0, arrays).Select(i => v[(1 + scalars + i * n)..(1 + scalars + (i + 1) * n)]).ToArray(), (i, j) => v[count - n * n + i * n + j]);
    }

    private static (double A, double B, double[] Sums) Mix(int n, double[] y, double[] a, double[] b, Func<int, int, double> k)
    {
        var sums = Enumerable.Range(0, n).Select(i => Enumerable.Range(0, n).Sum(j => y[j] * (1 - k(i, j)) * Math.Sqrt(a[i] * a[j]))).ToArray();
        return (Enumerable.Range(0, n).Sum(i => y[i] * sums[i]), Enumerable.Range(0, n).Sum(i => y[i] * b[i]), sums);
    }

    /// <summary>AB_MIX_PR(N, y[1..N], A[1..N], B[1..N], k[1..N,1..N] : A, B)</summary>
    public static (double A, double B) PengRobinsonMixture(double[] values)
    {
        var (n, _, x, k) = Mixture("AB_MIX_PR", values, 0, 3);
        var (a, b, _) = Mix(n, x[0], x[1], x[2], k);
        return (a, b);
    }

    /// <summary>PHI_I_PR(N, i, Z, y[1..N], A[1..N], B[1..N], k[1..N,1..N])</summary>
    public static double PengRobinsonPartialFugacity(double[] values)
    {
        var (n, s, x, k) = Mixture("PHI_I_PR", values, 2, 3);
        int i = (int)Math.Round(s[0]) - 1;
        if (i < 0 || i >= n) throw new ArgumentException($"PHI_I_PR: there is no component {i + 1} of {n}.");
        double z = s[1];
        var (a, b, sums) = Mix(n, x[0], x[1], x[2], k);
        double share = x[2][i] / b;
        return Math.Exp(share * (z - 1) - Math.Log(z - b) - a / (2 * Root2 * b) * (2 * sums[i] / a - share) * PengLog(z, b));
    }

    /// <summary>DADT_MIX_PR(N, T, Tc[1..N], Pc[1..N], w[1..N], y[1..N], k[1..N,1..N]) [Pa-m^6/kmol^2-K], with T in K and Pc in Pa</summary>
    public static double PengRobinsonDaDt(double[] values)
    {
        const double R = 8314.462618;
        var (n, s, x, k) = Mixture("DADT_MIX_PR", values, 1, 4);
        double t = s[0], sum = 0;
        double[] a = new double[n], slope = new double[n];
        for (int i = 0; i < n; i++)
        {
            double tc = x[0][i], kappa = Kappa(x[2][i]), root = 1 + kappa * (1 - Math.Sqrt(t / tc)), ac = Ka * R * R * tc * tc / x[1][i];
            a[i] = ac * root * root;
            slope[i] = -ac * root * kappa / Math.Sqrt(t * tc);
        }
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) sum += x[3][i] * x[3][j] * (1 - k(i, j)) * (Math.Sqrt(a[j] / a[i]) * slope[i] + Math.Sqrt(a[i] / a[j]) * slope[j]) / 2;
        return sum;
    }
}
