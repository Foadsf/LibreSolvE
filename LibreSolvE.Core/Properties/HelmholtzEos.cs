using System.Text.Json;

namespace LibreSolvE.Core.Properties;

/// <summary>Reduced Helmholtz energy and its derivatives: f(δ,τ), f_δ, f_τ, f_δδ, f_δτ, f_ττ.</summary>
internal struct HelmholtzTerms
{
    public double F, D, T, DD, DT, TT;
}

/// <summary>
/// A fundamental equation of state in reduced Helmholtz energy, α(δ,τ) = α⁰(δ,τ) + αʳ(δ,τ), as published for each fluid
/// (coefficients from CoolProp's MIT-licensed library, see tools/build_fluid_library.py).
/// The ideal part leaves out ln δ, which callers add analytically.
/// </summary>
internal sealed class HelmholtzEos
{
    /// <summary>n δ^d τ^t exp(−g δ^l − h τ^m), the form of most residual terms (g = h = 0 for polynomial terms).</summary>
    private readonly record struct PowerTerm(double N, double D, double T, double G, double L, double H, double M);

    /// <summary>n δ^d τ^t exp(−η(δ−ε)² − β(τ−γ)²), or the GaoB variant with exp(η(δ−ε)² + 1/(β(τ−γ)²+b)).</summary>
    private readonly record struct BellTerm(double N, double D, double T, double Eta, double Epsilon, double Beta, double Gamma, double B, bool GaoB);

    /// <summary>The non-analytic critical-region term of IAPWS-95 and Span-Wagner: n Δ^b δ ψ.</summary>
    private readonly record struct CriticalTerm(double N, double A, double B, double C, double D, double a, double b, double Beta);

    private readonly List<PowerTerm> _powers = new();
    private readonly List<BellTerm> _bells = new();
    private readonly List<CriticalTerm> _critical = new();

    // Ideal part: a·ln τ, Σ n τ^t, Σ n ln(c + d e^(θτ)), Σ n τ ln τ, Σ n ln sinh(θτ), Σ n ln cosh(θτ)
    private double _logTau;
    private readonly List<(double N, double T)> _idealPowers = new();
    private readonly List<(double N, double Theta, double C, double D)> _planck = new();
    private double _tauLogTau;
    private readonly List<(double N, double Theta)> _sinh = new();
    private readonly List<(double N, double Theta)> _cosh = new();

    public HelmholtzEos(JsonElement alpha0, JsonElement alphar)
    {
        foreach (var term in alpha0.EnumerateArray()) AddIdeal(term);
        foreach (var term in alphar.EnumerateArray()) AddResidual(term);
    }

    private static double[] Array(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(x => x.GetDouble()).ToArray();
    private static double[] ArrayOr(JsonElement e, string name, int n, double fill)
        => e.TryGetProperty(name, out _) ? Array(e, name) : Enumerable.Repeat(fill, n).ToArray();
    private static double Number(JsonElement e, string name) => e.GetProperty(name).GetDouble();

    private void AddIdeal(JsonElement e)
    {
        switch (e.GetProperty("type").GetString())
        {
            case "IdealGasHelmholtzLead":
            case "IdealGasHelmholtzEnthalpyEntropyOffset":
                _idealPowers.Add((Number(e, "a1"), 0));
                _idealPowers.Add((Number(e, "a2"), 1));
                break;
            case "IdealGasHelmholtzLogTau":
                _logTau += Number(e, "a");
                break;
            case "IdealGasHelmholtzPower":
                foreach (var (n, t) in Array(e, "n").Zip(Array(e, "t"))) _idealPowers.Add((n, t));
                break;
            case "IdealGasHelmholtzPlanckEinstein":
                foreach (var (n, t) in Array(e, "n").Zip(Array(e, "t"))) _planck.Add((n, -t, 1, -1));
                break;
            case "IdealGasHelmholtzPlanckEinsteinFunctionT":
                double tcrit = Number(e, "Tcrit");
                foreach (var (n, v) in Array(e, "n").Zip(Array(e, "v"))) _planck.Add((n, -v / tcrit, 1, -1));
                break;
            case "IdealGasHelmholtzPlanckEinsteinGeneralized":
                double[] gn = Array(e, "n"), gt = Array(e, "t"), gc = Array(e, "c"), gd = Array(e, "d");
                for (int i = 0; i < gn.Length; i++) _planck.Add((gn[i], gt[i], gc[i], gd[i]));
                break;
            // Heat-capacity forms, integrated twice from T0.
            case "IdealGasHelmholtzCP0Constant":
                AddConstantCp(Number(e, "cp_over_R"), Number(e, "Tc") / Number(e, "T0"));
                break;
            case "IdealGasHelmholtzCP0PolyT":
                double tc = Number(e, "Tc"), t0 = Number(e, "T0"), tau0 = tc / t0;
                foreach (var (c, t) in Array(e, "c").Zip(Array(e, "t")))
                {
                    if (t == 0) AddConstantCp(c, tau0);
                    else if (t == -1)
                    {
                        _tauLogTau -= c / tc;
                        _idealPowers.Add((c / tc * (Math.Log(tau0) + 1), 1));
                        _idealPowers.Add((-c * tau0 / tc, 0));
                    }
                    else
                    {
                        _idealPowers.Add((-c * Math.Pow(tc, t) / (t * (t + 1)), -t));
                        _idealPowers.Add((-c * Math.Pow(t0, t + 1) / (tc * (t + 1)), 1));
                        _idealPowers.Add((c * Math.Pow(t0, t) / t, 0));
                    }
                }
                break;
            case "IdealGasHelmholtzCP0AlyLee":
                double[] a = Array(e, "c");
                double tcAl = Number(e, "Tc");
                AddConstantCp(a[0], tcAl / Number(e, "T0"));
                double u0 = a[2] / Number(e, "T0"), w0 = a[4] / Number(e, "T0");
                if (a[1] != 0)
                {
                    _sinh.Add((a[1], a[2] / tcAl));
                    _idealPowers.Add((a[1] * (u0 / Math.Tanh(u0) - Math.Log(Math.Sinh(u0))), 0));
                    _idealPowers.Add((-a[1] * a[2] / tcAl / Math.Tanh(u0), 1));
                }
                if (a[3] != 0)
                {
                    _cosh.Add((-a[3], a[4] / tcAl));
                    _idealPowers.Add((-a[3] * (w0 * Math.Tanh(w0) - Math.Log(Math.Cosh(w0))), 0));
                    _idealPowers.Add((a[3] * a[4] / tcAl * Math.Tanh(w0), 1));
                }
                break;
            case var other:
                throw new InvalidDataException($"Unknown ideal-gas Helmholtz term '{other}'.");
        }
    }

    private void AddConstantCp(double c, double tau0)
    {
        _logTau += c;
        _idealPowers.Add((c * (1 - Math.Log(tau0)), 0));
        _idealPowers.Add((-c / tau0, 1));
    }

    private void AddResidual(JsonElement e)
    {
        string type = e.GetProperty("type").GetString()!;
        double[] n = Array(e, "n");
        int k = n.Length;
        double[] d = ArrayOr(e, "d", k, 1), t = ArrayOr(e, "t", k, 0), l = ArrayOr(e, "l", k, 0);
        switch (type)
        {
            case "ResidualHelmholtzPower":
                for (int i = 0; i < k; i++) _powers.Add(new(n[i], d[i], t[i], l[i] > 0 ? 1 : 0, l[i], 0, 0));
                break;
            case "ResidualHelmholtzExponential":
                double[] g = Array(e, "g");
                for (int i = 0; i < k; i++) _powers.Add(new(n[i], d[i], t[i], g[i], l[i], 0, 0));
                break;
            case "ResidualHelmholtzLemmon2005":
                double[] m = Array(e, "m");
                for (int i = 0; i < k; i++) _powers.Add(new(n[i], d[i], t[i], l[i] > 0 ? 1 : 0, l[i], m[i] > 0 ? 1 : 0, m[i]));
                break;
            case "ResidualHelmholtzDoubleExponential":
                double[] gd = Array(e, "gd"), ld = Array(e, "ld"), gt = Array(e, "gt"), lt = Array(e, "lt");
                for (int i = 0; i < k; i++) _powers.Add(new(n[i], d[i], t[i], gd[i], ld[i], gt[i], lt[i]));
                break;
            case "ResidualHelmholtzGaussian":
            case "ResidualHelmholtzGaoB":
                bool gao = type.EndsWith("GaoB");
                double[] eta = Array(e, "eta"), eps = Array(e, "epsilon"), beta = Array(e, "beta"), gamma = Array(e, "gamma"), b = ArrayOr(e, "b", k, 0);
                for (int i = 0; i < k; i++) _bells.Add(new(n[i], d[i], t[i], eta[i], eps[i], beta[i], gamma[i], b[i], gao));
                break;
            case "ResidualHelmholtzNonAnalytic":
                double[] A = Array(e, "A"), B = Array(e, "B"), C = Array(e, "C"), D = Array(e, "D"), aa = Array(e, "a"), bb = Array(e, "b"), be = Array(e, "beta");
                for (int i = 0; i < k; i++) _critical.Add(new(n[i], A[i], B[i], C[i], D[i], aa[i], bb[i], be[i]));
                break;
            default:
                throw new InvalidDataException($"Unknown residual Helmholtz term '{type}'.");
        }
    }

    /// <summary>α⁰ without ln δ, as a function of τ alone: value, first and second τ-derivative.</summary>
    public (double F, double T, double TT) Ideal(double tau)
    {
        double lnTau = Math.Log(tau);
        double f = _logTau * lnTau + _tauLogTau * tau * lnTau;
        double ft = _logTau / tau + _tauLogTau * (lnTau + 1);
        double ftt = -_logTau / (tau * tau) + _tauLogTau / tau;
        foreach (var (n, t) in _idealPowers)
        {
            if (t == 0) { f += n; continue; }
            double p = n * Math.Exp(t * lnTau);
            f += p;
            ft += t * p / tau;
            ftt += t * (t - 1) * p / (tau * tau);
        }
        foreach (var (n, theta, c, d) in _planck)
        {
            double e = d * Math.Exp(theta * tau), s = c + e;
            f += n * Math.Log(s);
            ft += n * theta * e / s;
            ftt += n * theta * theta * c * e / (s * s);
        }
        foreach (var (n, theta) in _sinh)
        {
            double x = theta * tau, sh = Math.Sinh(x);
            f += n * Math.Log(Math.Abs(sh));
            ft += n * theta / Math.Tanh(x);
            ftt -= n * theta * theta / (sh * sh);
        }
        foreach (var (n, theta) in _cosh)
        {
            double x = theta * tau, ch = Math.Cosh(x);
            f += n * Math.Log(ch);
            ft += n * theta * Math.Tanh(x);
            ftt += n * theta * theta / (ch * ch);
        }
        return (f, ft, ftt);
    }

    public HelmholtzTerms Residual(double delta, double tau)
    {
        var r = new HelmholtzTerms();
        double lnD = Math.Log(delta), lnT = Math.Log(tau);
        foreach (ref readonly var p in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_powers))
        {
            double gl = p.G == 0 ? 0 : p.G * (p.L == 1 ? delta : p.L == 2 ? delta * delta : Math.Exp(p.L * lnD));
            double hm = p.H == 0 ? 0 : p.H * Math.Exp(p.M * lnT);
            double v = p.N * Math.Exp(p.D * lnD + p.T * lnT - gl - hm);
            double a = p.D - p.L * gl, b = p.T - p.M * hm;            // δ v_δ / v and τ v_τ / v
            r.F += v; r.D += v * a / delta; r.T += v * b / tau;
            r.DD += v * (a * a - a - p.L * p.L * gl) / (delta * delta);
            r.DT += v * a * b / (delta * tau);
            r.TT += v * (b * b - b - p.M * p.M * hm) / (tau * tau);
        }
        foreach (ref readonly var q in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_bells))
        {
            double dd = delta - q.Epsilon, dt = tau - q.Gamma, v, ad, add, at, att;
            if (q.GaoB)
            {
                double w = q.Beta * dt * dt + q.B, wt = 2 * q.Beta * dt;
                v = q.N * Math.Exp(q.D * lnD + q.T * lnT + q.Eta * dd * dd + 1 / w);
                ad = q.D / delta + 2 * q.Eta * dd; add = -q.D / (delta * delta) + 2 * q.Eta;
                at = q.T / tau - wt / (w * w); att = -q.T / (tau * tau) - 2 * q.Beta / (w * w) + 2 * wt * wt / (w * w * w);
            }
            else
            {
                v = q.N * Math.Exp(q.D * lnD + q.T * lnT - q.Eta * dd * dd - q.Beta * dt * dt);
                ad = q.D / delta - 2 * q.Eta * dd; add = -q.D / (delta * delta) - 2 * q.Eta;
                at = q.T / tau - 2 * q.Beta * dt; att = -q.T / (tau * tau) - 2 * q.Beta;
            }
            r.F += v; r.D += v * ad; r.T += v * at;
            r.DD += v * (ad * ad + add); r.DT += v * ad * at; r.TT += v * (at * at + att);
        }
        foreach (var c in _critical) AddCritical(ref r, c, delta, tau);
        return r;
    }

    private static void AddCritical(ref HelmholtzTerms r, in CriticalTerm c, double delta, double tau)
    {
        double x = delta - 1;
        if (Math.Abs(x) < 1e-10) x = x < 0 ? -1e-10 : 1e-10;       // the derivatives are singular on δ = 1
        double x2 = x * x, t1 = tau - 1;
        double psi = Math.Exp(-c.C * x2 - c.D * t1 * t1);
        if (psi < 1e-300) return;
        double pa = Math.Pow(x2, c.a), pb = Math.Pow(x2, 1 / (2 * c.Beta));
        double theta = 1 - tau + c.A * pb;
        double big = theta * theta + c.B * pa;
        if (big <= 0) return;
        double bigB = Math.Pow(big, c.b);

        double dTheta = c.A * pb / (c.Beta * x), ddTheta = dTheta * (1 / c.Beta - 1) / x;
        double dBig = 2 * theta * dTheta + 2 * c.a * c.B * pa / x;
        double ddBig = 2 * dTheta * dTheta + 2 * theta * ddTheta + 2 * c.a * (2 * c.a - 1) * c.B * pa / x2;
        double bD = c.b * bigB / big * dBig;
        double bDD = c.b * bigB / big * (ddBig + (c.b - 1) / big * dBig * dBig);
        double bT = -2 * theta * c.b * bigB / big;
        double bTT = 2 * c.b * bigB / big + 4 * theta * theta * c.b * (c.b - 1) * bigB / (big * big);
        double bDT = -2 * c.b * bigB / big * dTheta - 2 * theta * c.b * (c.b - 1) * bigB / (big * big) * dBig;

        double pD = -2 * c.C * x * psi, pDD = (4 * c.C * c.C * x2 - 2 * c.C) * psi;
        double pT = -2 * c.D * t1 * psi, pTT = (4 * c.D * c.D * t1 * t1 - 2 * c.D) * psi, pDT = 4 * c.C * c.D * x * t1 * psi;

        r.F += c.N * bigB * delta * psi;
        r.D += c.N * (bigB * (psi + delta * pD) + bD * delta * psi);
        r.DD += c.N * (bigB * (2 * pD + delta * pDD) + 2 * bD * (psi + delta * pD) + bDD * delta * psi);
        r.T += c.N * delta * (bT * psi + bigB * pT);
        r.TT += c.N * delta * (bTT * psi + 2 * bT * pT + bigB * pTT);
        r.DT += c.N * (bigB * (pT + delta * pDT) + delta * bD * pT + bT * (psi + delta * pD) + bDT * delta * psi);
    }
}
