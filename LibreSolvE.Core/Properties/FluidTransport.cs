using System.Text.Json;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Viscosity (Pa·s) and thermal conductivity (W/m-K) of a real fluid. Published correlations are evaluated as given;
/// the fitted and estimated forms are explained in tools/build_fluid_library.py.
/// </summary>
internal sealed class FluidTransport
{
    private const double Boltzmann = 1.380649e-23, Avogadro = 6.02214076e23;

    private readonly RealFluid _fluid;
    private readonly Func<RealFluid.Point, double> _viscosity;
    private readonly Func<RealFluid.Point, double, double> _conductivity;       // (state, viscosity)

    /// <summary>True when no measured correlation was available and corresponding states supply the value.</summary>
    public bool ViscosityEstimated { get; }
    public bool ConductivityEstimated { get; }

    public FluidTransport(RealFluid fluid, JsonElement viscosity, JsonElement conductivity, JsonElement? composition = null)
    {
        _fluid = fluid;
        if (composition is { } mixture)
        {
            ViscosityEstimated = ConductivityEstimated = true;
            var parts = new Lazy<(RealFluid Fluid, double X)[]>(() => mixture.EnumerateObject()
                .Select(p => (RealFluidLibrary.TryGet(RealFluidLibrary.Key(p.Name)!, out var f) ? f : throw new InvalidDataException(p.Name), p.Value[0].GetDouble())).ToArray());
            _viscosity = q => OfBlend(parts.Value, q).Viscosity;
            _conductivity = (q, _) => OfBlend(parts.Value, q).Conductivity;
            return;
        }
        ViscosityEstimated = viscosity.TryGetProperty("estimated", out _);
        ConductivityEstimated = conductivity.TryGetProperty("estimated", out _);
        bool water = fluid.Name == "Water";
        _viscosity = water ? WaterViscosity : viscosity.TryGetProperty("residual", out _) ? Fitted(viscosity, viscous: true) : Viscosity(viscosity);
        if (water) _conductivity = WaterConductivity;
        else if (conductivity.TryGetProperty("mean_dev", out _) || ConductivityEstimated)
        {
            var fitted = Fitted(conductivity, viscous: false);
            var enhancement = conductivity.TryGetProperty("critical", out var c) ? Enhancement(c) : null;
            _conductivity = enhancement == null ? (q, _) => fitted(q) : (q, mu) => fitted(q) + enhancement(q, mu);
        }
        else _conductivity = Conductivity(conductivity);
    }

    public (double Viscosity, double Conductivity) At(in RealFluid.Point q)
    {
        double mu = _viscosity(q);
        return (mu, _conductivity(q, mu));
    }

    /// <summary>
    /// A blend by corresponding states: its gas follows Wilke's mixing rule, and the effect of density is the mole-fraction average of
    /// what each component has at the same reduced temperature and density.
    /// </summary>
    private (double Viscosity, double Conductivity) OfBlend((RealFluid Fluid, double X)[] parts, in RealFluid.Point q)
    {
        int n = parts.Length;
        var (delta, tau) = _fluid.Reduced(q.T, q.Rho);
        var gas = new (double Viscosity, double Conductivity)[n];
        double viscosity = 0, conductivity = 0;
        // The reducing density of a blend is not its critical density, and liquids are sensitive to it: match the saturated liquids.
        double liquid = q.T < _fluid.Tc * 0.99 && delta > 1 ? _fluid.Reduced(q.T, _fluid.Saturate(q.T).RhoLiquid).Delta : 0;
        for (int i = 0; i < n; i++)
        {
            var f = parts[i].Fluid;
            gas[i] = f.DiluteTransport(q.T);
            if (!(delta > 0)) continue;
            var (rho1, t1) = f.Reduced(1, 1);                         // 1/rho_r and T_r
            double t = t1 / tau, own = liquid > 1 && t > f.TTriple && t < f.Tc ? 1 + (delta - 1) * (f.Reduced(t, f.Saturate(t).RhoLiquid).Delta - 1) / (liquid - 1) : delta, rho = own / rho1, size = Math.Pow(q.Rho / rho, 2.0 / 3), speed = Math.Sqrt(q.T / t), mass = Math.Sqrt(_fluid.MolarMass / f.MolarMass);
            var dense = f.Transport.At(f.At(t, rho));
            var dilute = f.DiluteTransport(t);
            viscosity += parts[i].X * size * speed * mass * (dense.Viscosity - dilute.Viscosity);
            conductivity += parts[i].X * size * speed / mass * (dense.Conductivity - dilute.Conductivity);
        }
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int j = 0; j < n; j++)
            {
                double m = parts[j].Fluid.MolarMass / parts[i].Fluid.MolarMass, a = 1 + Math.Sqrt(gas[i].Viscosity / gas[j].Viscosity) * Math.Pow(m, 0.25);
                sum += parts[j].X * a * a / Math.Sqrt(8 * (1 + 1 / m));
            }
            viscosity += parts[i].X * gas[i].Viscosity / sum;
            conductivity += parts[i].X * gas[i].Conductivity / sum;
        }
        return (viscosity, conductivity);
    }

    private static double[] Array(JsonElement e, string name)
        => e.TryGetProperty(name, out var a) ? a.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [];
    private static double Number(JsonElement e, string name, double missing = double.NaN)
        => e.TryGetProperty(name, out var v) ? v.GetDouble() : missing;

    /// <summary>Σ a_i x^t_i, where a single coefficient list may be broadcast.</summary>
    private static double Powers(double[] a, double[] t, double x)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * Math.Pow(x, t[i]);
        return sum;
    }

    // ---- Correlations stored as coefficients ----

    private Func<RealFluid.Point, double> Viscosity(JsonElement e)
    {
        double sigma = Number(e, "sigma_eta"), epsilon = Number(e, "epsilon_over_k");
        var dil = e.GetProperty("dilute");
        double[] da = Array(dil, "a"), dt = Array(dil, "t");
        double dc = Number(dil, "C") * Math.Sqrt(Number(dil, "molar_mass") * 1000) / (sigma * sigma * 1e18);
        bool collision = dil.GetProperty("type").GetString() == "collision_integral";
        double Dilute(double t)
        {
            if (!collision) return Powers(da, dt, t);
            double ln = Math.Log(t / epsilon), sum = 0;
            for (int i = 0; i < da.Length; i++) sum += da[i] * Math.Pow(ln, dt[i]);
            return dc * Math.Sqrt(t) / Math.Exp(sum);
        }

        double[] ib = [], it = [];
        if (e.TryGetProperty("initial_density", out var ini)) { ib = Array(ini, "b"); it = Array(ini, "t"); }

        var hi = e.GetProperty("higher_order");
        double tr = Number(hi, "T_reduce"), rr = Number(hi, "rhomolar_reduce");
        double[] a = Array(hi, "a"), d1 = Array(hi, "d1"), t1 = Array(hi, "t1"), gamma = Array(hi, "gamma"), l = Array(hi, "l");
        double[] f = Array(hi, "f"), d2 = Array(hi, "d2"), t2 = Array(hi, "t2");
        double[] g = Array(hi, "g"), h = Array(hi, "h"), p = Array(hi, "p"), qq = Array(hi, "q");
        return q =>
        {
            double eta0 = Dilute(q.T), delta = q.Rho / rr, tau = tr / q.T;
            double sum = eta0;
            if (ib.Length > 0) sum += eta0 * Avogadro * sigma * sigma * sigma * Powers(ib, it, q.T / epsilon) * q.Rho;
            for (int i = 0; i < a.Length; i++)
                sum += a[i] * Math.Pow(delta, d1[i]) * Math.Pow(tau, t1[i]) * (gamma[i] == 0 ? 1 : Math.Exp(gamma[i] * Math.Pow(delta, l[i])));
            double free = 0;
            for (int i = 0; i < f.Length; i++) free += f[i] * Math.Pow(delta, d2[i]) * Math.Pow(tau, t2[i]);
            if (free != 0)
            {
                double delta0 = Powers(g, h, tau) / Powers(p, qq, tau);
                sum += free * (1 / (delta0 - delta) - 1 / delta0);
            }
            return sum;
        };
    }

    private Func<RealFluid.Point, double, double> Conductivity(JsonElement e)
    {
        var dil = e.GetProperty("dilute");
        double[] da = Array(dil, "A"), db = Array(dil, "B"), dn = Array(dil, "n"), dm = Array(dil, "m"), dt = Array(dil, "t");
        double dtr = Number(dil, "T_reducing");
        bool ratio = dil.GetProperty("type").GetString() == "ratio_of_polynomials";

        var res = e.GetProperty("residual");
        bool polynomial = res.GetProperty("type").GetString() == "polynomial";
        double[] b = Array(res, polynomial ? "B" : "A"), t = Array(res, "t"), d = Array(res, "d"), gamma = Array(res, "gamma"), l = Array(res, "l");
        double rtr = Number(res, "T_reducing"), rrho = Number(res, "rhomass_reducing");

        var enhancement = Enhancement(e.GetProperty("critical"));
        return (q, mu) =>
        {
            var (delta, tau) = _fluid.Reduced(q.T, q.Rho);
            double k;
            if (ratio) k = Powers(da, dn, q.T / dtr) / Powers(db, dm, q.T / dtr);
            else
            {
                k = da[0] * _viscosity(q with { Rho = 0 }) * 1e6;
                for (int i = 1; i < da.Length; i++) k += da[i] * Math.Pow(tau, dt[i]);
            }
            double x = polynomial ? q.Rho * _fluid.MolarMass / rrho : delta, y = polynomial ? rtr / q.T : tau;
            for (int i = 0; i < b.Length; i++)
                k += b[i] * Math.Pow(x, d[i]) * Math.Pow(y, t[i]) * (polynomial || gamma[i] == 0 ? 1 : Math.Exp(-gamma[i] * Math.Pow(x, l[i])));
            return enhancement == null ? k : k + enhancement(q, mu);
        };
    }

    /// <summary>The simplified Olchowy-Sengers (1989) critical enhancement, or null when the correlation has none.</summary>
    private Func<RealFluid.Point, double, double>? Enhancement(JsonElement e)
    {
        if (e.GetProperty("type").GetString() == "None") return null;
        double qd = Number(e, "qD", 2e9), r0 = Number(e, "R0", 1.03), gamma = Number(e, "gamma", 1.239), nu = Number(e, "nu", 0.63);
        double gamma0 = Number(e, "GAMMA", 0.0496), zeta0 = Number(e, "zeta0", 1.94e-10), tref = Number(e, "T_ref", 1.5 * _fluid.Tc);
        return (q, mu) => q.Rho > 0 ? Critical(q, mu, qd, r0, gamma, nu, gamma0, zeta0, tref) : 0;
    }

    private double Critical(in RealFluid.Point q, double mu, double qd, double r0, double gamma, double nu, double gamma0, double zeta0, double tref)
    {
        double rc = _fluid.RhoC, chi = _fluid.Pc * q.Rho / (rc * rc);
        double excess = chi / q.DpDrho - chi / _fluid.PressureSlope(tref, q.Rho) * tref / q.T;
        if (!(excess > 0)) return 0;
        double zeta = zeta0 * Math.Pow(excess / gamma0, nu / gamma), z = zeta * qd, delta = q.Rho / rc;
        double omega = 2 / Math.PI * ((q.Cp - q.Cv) / q.Cp * Math.Atan(z) + q.Cv / q.Cp * z);
        double omega0 = 2 / Math.PI * (1 - Math.Exp(-1 / (1 / z + z * z / (3 * delta * delta))));
        return q.Rho * q.Cp * r0 * Boltzmann * q.T / (6 * Math.PI * mu * zeta) * (omega - omega0);
    }

    // ---- Fitted forms ----

    private Func<RealFluid.Point, double> Fitted(JsonElement e, bool viscous)
    {
        double[] dilute = Array(e, "dilute"), c = Array(e, "residual");
        double tc = Number(e, "T_c"), rc = Number(e, "rho_c"), m = _fluid.MolarMass / Avogadro;
        string type = e.GetProperty("type").GetString()!;
        double Dilute(double t)
        {
            double ln = Math.Log(t), sum = 0;
            for (int i = dilute.Length - 1; i >= 0; i--) sum = sum * ln + dilute[i];
            return Math.Exp(sum);
        }
        double Density(in RealFluid.Point q)
        {
            double delta = q.Rho / rc, tau = tc / q.T, power = 1, sum = 0;
            for (int i = 0; i < 6; i++)
            {
                power *= delta;
                sum += power * (c[3 * i] + tau * (c[3 * i + 1] + tau * c[3 * i + 2]));
            }
            return sum;
        }
        if (type == "density_fit") return q => Dilute(q.T) + Density(q);
        if (type == "log_density_fit") return q => Dilute(q.T) * Math.Exp(Density(q));
        return q =>
        {
            double value = Dilute(q.T);
            if (q.Rho <= 0) return value;
            double s = -_fluid.ResidualEntropy(q.T, q.Rho);
            if (s < 1e-6) return value;
            double scale = Math.Pow(q.Rho * Avogadro, 2.0 / 3)
                * (viscous ? Math.Sqrt(m * Boltzmann * q.T) : Boltzmann * Math.Sqrt(Boltzmann * q.T / m));
            double r = Math.Sqrt(s);
            return value + scale * Math.Pow(s, -2.0 / 3) * (Math.Exp(s * (c[0] + r * (c[1] + r * (c[2] + r * c[3])))) - 1);
        };
    }

    // ---- Water: IAPWS R12-08 (viscosity) and R15-11 (thermal conductivity) ----

    private static readonly double[] ViscosityH0 = { 1.67752, 2.20462, 0.6366564, -0.241605 };
    private static readonly (int I, int J, double H)[] ViscosityH1 =
    {
        (0, 0, 5.20094e-1), (1, 0, 8.50895e-2), (2, 0, -1.08374), (3, 0, -2.89555e-1), (0, 1, 2.22531e-1), (1, 1, 9.99115e-1),
        (2, 1, 1.88797), (3, 1, 1.26613), (5, 1, 1.20573e-1), (0, 2, -2.81378e-1), (1, 2, -9.06851e-1), (2, 2, -7.72479e-1),
        (3, 2, -4.89837e-1), (4, 2, -2.57040e-1), (0, 3, 1.61913e-1), (1, 3, 2.57399e-1), (0, 4, -3.25372e-2), (3, 4, 6.98452e-2),
        (4, 5, 8.72102e-3), (3, 6, -4.35673e-3), (5, 6, -5.93264e-4)
    };
    private static readonly double[] ConductivityL0 = { 2.443221e-3, 1.323095e-2, 6.770357e-3, -3.454586e-3, 4.096266e-4 };
    private static readonly double[,] ConductivityL1 =
    {
        { 1.60397357, -0.646013523, 0.111443906, 0.102997357, -0.0504123634, 0.00609859258 },
        { 2.33771842, -2.78843778, 1.53616167, -0.463045512, 0.0832827019, -0.00719201245 },
        { 2.19650529, -4.54580785, 3.55777244, -1.40944978, 0.275418278, -0.0205938816 },
        { -1.21051378, 1.60812989, -0.621178141, 0.0716373224, 0, 0 },
        { -2.7203370, 4.57586331, -3.18369245, 1.1168348, -0.19268305, 0.012913842 }
    };

    private double WaterViscosity(RealFluid.Point q)
    {
        double t = q.T / 647.096, rho = q.Rho * _fluid.MolarMass / 322, sum = 0, h0 = 0;
        for (int i = 0; i < 4; i++) h0 += ViscosityH0[i] / Math.Pow(t, i);
        foreach (var (i, j, h) in ViscosityH1) sum += h * Math.Pow(1 / t - 1, i) * Math.Pow(rho - 1, j);
        return 1e-4 * Math.Sqrt(t) / h0 * Math.Exp(rho * sum);
    }

    private double WaterConductivity(RealFluid.Point q, double mu)
    {
        double t = q.T / 647.096, rho = q.Rho * _fluid.MolarMass / 322, sum = 0, l0 = 0;
        for (int i = 0; i < 5; i++) l0 += ConductivityL0[i] / Math.Pow(t, i);
        for (int i = 0; i < 5; i++)
        {
            double inner = 0;
            for (int j = 5; j >= 0; j--) inner = inner * (rho - 1) + ConductivityL1[i, j];
            sum += Math.Pow(1 / t - 1, i) * inner;
        }
        double k = Math.Sqrt(t) / l0 * Math.Exp(rho * sum);

        // Critical enhancement
        const double tr = 1.5;
        double zeta = 22.064e6 / 322 / (q.DpDrho / _fluid.MolarMass);
        double zetaR = 22.064e6 / 322 / (_fluid.PressureSlope(tr * 647.096, q.Rho) / _fluid.MolarMass);
        double dChi = rho * (zeta - zetaR * tr / t);
        if (dChi > 0)
        {
            double y = 0.13 * Math.Pow(dChi / 0.06, 0.63 / 1.239) / 0.40, kappa = q.Cp / q.Cv;
            double z = y < 1.2e-7 ? 0 : 2 / (Math.PI * y) * ((1 - 1 / kappa) * Math.Atan(y) + y / kappa
                - (1 - Math.Exp(-1 / (1 / y + y * y / (3 * rho * rho)))));
            k += 177.8514 * rho * (q.Cp / _fluid.MolarMass / 461.51805) * t / (mu * 1e6) * z;
        }
        return k * 1e-3;
    }
}
