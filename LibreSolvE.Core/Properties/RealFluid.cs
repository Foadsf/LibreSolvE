using System.Text.Json;

namespace LibreSolvE.Core.Properties;

/// <summary>Where a fluid's specific enthalpy and entropy are pinned (kJ/kg and kJ/kg-K, as EES documents them).</summary>
internal sealed record FluidReference(FluidReference.Kind At, double T = 0, double PkPa = 0, double H = 0, double S = 0)
{
    internal enum Kind { Published, SaturatedLiquidAtT, NormalBoilingPoint, Gas, IdealGas }

    public static readonly FluidReference Published = new(Kind.Published);
    public static readonly FluidReference Iir = new(Kind.SaturatedLiquidAtT, 273.15, H: 200, S: 1);
    public static readonly FluidReference Ashrae = new(Kind.SaturatedLiquidAtT, 233.15);
    public static readonly FluidReference NormalBoiling = new(Kind.NormalBoilingPoint);
}

/// <summary>
/// A pure or pseudo-pure fluid with a Helmholtz equation of state. Everything is SI and molar inside;
/// the public states are per kilogram. Instances are immutable apart from a one-entry saturation cache.
/// </summary>
internal sealed class RealFluid
{
    /// <summary>Densities (mol/m³) and pressures of the coexisting phases; the pressures differ only for blends.</summary>
    internal sealed record Saturation(double T, double PLiquid, double PVapor, double RhoLiquid, double RhoVapor);

    private sealed record Ancillary(double[] N, double[] T, double Reducing, double Tr, bool Exponential, bool TauFactor, double TMin)
    {
        public double At(double t)
        {
            double theta = Math.Max(0, 1 - t / Tr), sum = 0;
            for (int i = 0; i < N.Length; i++) sum += N[i] * Math.Pow(theta, T[i]);
            return Exponential ? Reducing * Math.Exp(TauFactor ? Tr / t * sum : sum) : Reducing * (1 + sum);
        }
    }

    public string Name { get; }
    public IReadOnlyList<string> Aliases { get; }
    public string Cas { get; }
    public double MolarMass { get; }              // kg/mol
    public double R { get; }                      // J/mol-K
    public double Tc { get; }
    public double Pc { get; }
    /// <summary>The Lennard-Jones length (m) and energy over Boltzmann's constant (K) of the viscosity correlation, where it has them.</summary>
    internal (double Sigma, double Energy)? LennardJones { get; }
    public double RhoC { get; }                   // mol/m³
    public double TTriple { get; }
    public double TMax { get; }
    public double PMax { get; }
    public double Acentric { get; }
    public bool PseudoPure { get; }
    public FluidTransport Transport { get; }

    private readonly double _tr, _rhor;
    private readonly HelmholtzEos _eos;
    private readonly Ancillary _pL, _pV, _rhoL, _rhoV;
    private readonly (double A, double N)[] _sigma = [];
    private readonly double _sigmaTc;
    private readonly double _hShift, _sShift;     // default reference state, J/mol and J/mol-K
    private Saturation? _lastSaturation;
    private readonly Lazy<double> _pTriple, _pLowest;

    public RealFluid(JsonElement e, FluidReference? reference)
    {
        Name = e.GetProperty("name").GetString()!;
        Aliases = e.GetProperty("aliases").EnumerateArray().Select(a => a.GetString()!).ToArray();
        Cas = e.GetProperty("cas").GetString() ?? "";
        double Get(string n) => e.GetProperty(n).GetDouble();
        MolarMass = Get("M"); R = Get("R"); TMax = Get("Tmax"); PMax = Get("pmax"); Acentric = Get("acentric");
        PseudoPure = e.GetProperty("pseudo_pure").GetBoolean();
        var red = e.GetProperty("reducing");
        _tr = red.GetProperty("T").GetDouble(); _rhor = red.GetProperty("rhomolar").GetDouble();
        var crit = e.GetProperty("critical");
        Tc = crit.GetProperty("T").GetDouble(); Pc = crit.GetProperty("p").GetDouble(); RhoC = crit.GetProperty("rhomolar").GetDouble();
        _eos = new HelmholtzEos(e.GetProperty("alpha0"), e.GetProperty("alphar"));

        var anc = e.GetProperty("ancillaries");
        _pL = Load(anc.TryGetProperty("pL", out var pl) ? pl : anc.GetProperty("pS"));
        _pV = Load(anc.TryGetProperty("pV", out var pv) ? pv : anc.GetProperty("pS"));
        _rhoL = Load(anc.GetProperty("rhoL")); _rhoV = Load(anc.GetProperty("rhoV"));
        // Some equations start well above the triple point; their ancillaries say where.
        TTriple = Math.Max(Get("Ttriple"), Math.Min(_pV.TMin, 0.9 * Tc));
        if (anc.TryGetProperty("surface_tension", out var st))
        {
            _sigmaTc = st.GetProperty("Tc").GetDouble();
            _sigma = st.GetProperty("a").EnumerateArray().Zip(st.GetProperty("n").EnumerateArray(), (a, n) => (a.GetDouble(), n.GetDouble())).ToArray();
        }
        var viscosity = e.GetProperty("viscosity");
        if (viscosity.TryGetProperty("sigma_eta", out var sigma) && viscosity.TryGetProperty("epsilon_over_k", out var epsilon) && sigma.GetDouble() > 0) LennardJones = (sigma.GetDouble(), epsilon.GetDouble());
        Transport = new FluidTransport(this, e.GetProperty("viscosity"), e.GetProperty("conductivity"), e.TryGetProperty("composition", out var parts) ? parts : null);
        _pTriple = new(() => Saturate(TTriple).PVapor);
        _pLowest = new(() => Saturate(TMin).PVapor);
        (_hShift, _sShift) = Shift(reference ?? (Tc > 273.15 ? FluidReference.Iir : FluidReference.Published));

        static Ancillary Load(JsonElement a) => new(
            a.GetProperty("n").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
            a.GetProperty("t").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
            a.GetProperty("reducing_value").GetDouble(), a.GetProperty("T_r").GetDouble(),
            a.GetProperty("type").GetString() != "rhoLnoexp", a.GetProperty("using_tau_r").GetBoolean(),
            a.TryGetProperty("Tmin", out var low) ? low.GetDouble() : 0);
    }

    public double PTriple => _pTriple.Value;
    public double TMin => PseudoPure ? 0.9 * TTriple : 0.97 * TTriple;

    /// <summary>
    /// The change in h (J/kg) and s (J/kg-K) when the reference state is <paramref name="reference"/> instead of the default.
    /// </summary>
    public (double H, double S) ShiftFromDefault(FluidReference reference)
    {
        var (h, s) = Shift(reference);
        return ((h - _hShift) / MolarMass, (s - _sShift) / MolarMass);
    }

    private (double H, double S) Shift(FluidReference r)
    {
        if (r.At == FluidReference.Kind.Published) return (0, 0);
        double t = r.T, p = r.PkPa * 1000, h, s;
        switch (r.At)
        {
            case FluidReference.Kind.SaturatedLiquidAtT:
            case FluidReference.Kind.NormalBoilingPoint:
                if (r.At == FluidReference.Kind.NormalBoilingPoint) t = SaturationTemperature(101325);
                (h, s) = Caloric(t, Saturate(t).RhoLiquid);
                break;
            case FluidReference.Kind.Gas:
                (h, s) = Caloric(t, DensityAt(t, p));
                break;
            default:
                double tau = _tr / t;
                var (a0, a0t, _) = _eos.Ideal(tau);
                h = R * t * (1 + tau * a0t);
                s = R * (tau * a0t - a0 - Math.Log(p / (R * t) / _rhor));
                break;
        }
        return (r.H * 1000 * MolarMass - h, r.S * 1000 * MolarMass - s);

        (double, double) Caloric(double tt, double rho)
        {
            var q = Raw(tt, rho);
            return (q.H, q.S);
        }
    }

    // ---- One-phase evaluation ----

    internal readonly record struct Point(double T, double Rho, double P, double DpDrho, double DpDt, double H, double S, double Cv, double Cp, double W)
    {
        public double U => H - P / Rho;
    }

    /// <summary>Properties at (T, ρ) with the equation of state's own reference state.</summary>
    private Point Raw(double t, double rho)
    {
        double tau = _tr / t, delta = rho / _rhor;
        var (a0, a0t, a0tt) = _eos.Ideal(tau);
        var r = _eos.Residual(delta, tau);
        double rt = R * t, d1 = delta * r.D, d2 = delta * delta * r.DD, x = 1 + d1 - delta * tau * r.DT;
        double dpdrho = rt * (1 + 2 * d1 + d2), p = rho * rt * (1 + d1), dpdt = rho * R * x;
        double cv = -R * tau * tau * (a0tt + r.TT);
        double cp = cv + R * x * x / (1 + 2 * d1 + d2);
        double w2 = cp / cv * dpdrho / MolarMass;
        return new Point(t, rho, p, dpdrho, dpdt,
            rt * (1 + tau * (a0t + r.T) + d1), R * (tau * (a0t + r.T) - a0 - Math.Log(delta) - r.F),
            cv, cp, w2 > 0 ? Math.Sqrt(w2) : double.NaN);
    }

    internal Point At(double t, double rho)
    {
        var q = Raw(t, rho);
        return q with { H = q.H + _hShift, S = q.S + _sShift };
    }

    private (double P, double DpDrho) Pressure(double t, double rho)
    {
        double delta = rho / _rhor;
        var r = _eos.Residual(delta, _tr / t);
        double rt = R * t;
        return (rho * rt * (1 + delta * r.D), rt * (1 + 2 * delta * r.D + delta * delta * r.DD));
    }

    /// <summary>(∂p/∂ρ)_T, for the critical enhancement of the thermal conductivity.</summary>
    internal double PressureSlope(double t, double rho) => Pressure(t, rho).DpDrho;
    internal double IdealCp(double t)
    {
        double tau = _tr / t;
        return R * (1 - tau * tau * _eos.Ideal(tau).TT);
    }
    /// <summary>cp, h and s (per kg) of the ideal gas, in this fluid's default reference state.</summary>
    internal (double Cp, double H, double S) IdealGasCaloric(double t, double p)
    {
        double tau = _tr / t;
        var (a0, a0t, a0tt) = _eos.Ideal(tau);
        double h = R * t * (1 + tau * a0t) + _hShift, s = R * (tau * a0t - a0 - Math.Log(p / (R * t) / _rhor)) + _sShift;
        return (R * (1 - tau * tau * a0tt) / MolarMass, h / MolarMass, s / MolarMass);
    }

    /// <summary>Viscosity and conductivity in the limit of zero density.</summary>
    internal (double Viscosity, double Conductivity) DiluteTransport(double t)
        => Transport.At(new Point(t, 1e-9 * RhoC, 0, R * t, 0, 0, 0, IdealCp(t) - R, IdealCp(t), 0));

    internal (double Delta, double Tau) Reduced(double t, double rho) => (rho / _rhor, _tr / t);
    internal double ResidualEntropy(double t, double rho)
    {
        double tau = _tr / t;
        var r = _eos.Residual(rho / _rhor, tau);
        return tau * r.T - r.F;                       // s_r / R at (T, ρ)
    }

    public double Fugacity(double t, double rho, double p)
    {
        double delta = rho / _rhor, z = p / (rho * R * t);
        var r = _eos.Residual(delta, _tr / t);
        return p * Math.Exp(r.F + delta * r.D - Math.Log(z));
    }

    public double SurfaceTension(double t)
    {
        if (Name.Equals("WATER", StringComparison.OrdinalIgnoreCase)) return t < Tc ? 0.2358 * Math.Pow(1 - t / Tc, 1.256) * (1 - 0.625 * (1 - t / Tc)) : 0;   // IAPWS R1-76 (2014)
        double sum = 0;
        if (t < _sigmaTc)
            foreach (var (a, n) in _sigma) sum += a * Math.Pow(1 - t / _sigmaTc, n);
        return sum;
    }
    public bool HasSurfaceTension => _sigma.Length > 0;

    // ---- Saturation ----

    public Saturation Saturate(double t)
    {
        var last = _lastSaturation;
        if (last != null && last.T == t) return last;
        if (t >= Tc) return new(t, Pc, Pc, RhoC, RhoC);
        double rl = Math.Max(_rhoL.At(t), RhoC), rv = Math.Min(_rhoV.At(t), RhoC);
        Saturation result;
        if (PseudoPure)
        {
            double pl = _pL.At(t), pv = _pV.At(t);
            result = new(t, pl, pv, Newton(t, pl, rl), Newton(t, pv, rv));
        }
        else
        {
            result = MaxwellEqualArea(t, rl, rv);
        }
        _lastSaturation = result;
        return result;

        double Newton(double tt, double p, double rho)
        {
            for (int i = 0; i < 30; i++)
            {
                var (pp, slope) = Pressure(tt, rho);
                if (!(slope > 0)) return rho;
                double step = Math.Clamp((p - pp) / slope, -0.2 * rho, 0.2 * rho);
                rho += step;
                if (Math.Abs(step) < 1e-12 * rho) break;
            }
            return rho;
        }
    }

    /// <summary>Equal pressure and Gibbs energy in both phases, by Akasaka's (2008) Newton iteration on the densities.</summary>
    private Saturation MaxwellEqualArea(double t, double rl, double rv)
    {
        double tau = _tr / t, dl = rl / _rhor, dv = rv / _rhor;
        if (dv < 1e-5)
        {
            // Nearly ideal vapour: the liquid's Gibbs energy fixes the vapour density, which fixes the pressure.
            for (int i = 0; i < 50; i++)
            {
                var l = _eos.Residual(dl, tau);
                var v = _eos.Residual(dv, tau);
                double next = Math.Exp(dl * l.D + l.F + Math.Log(dl) - dv * v.D - v.F);
                dl += (next * (1 + next * v.D) - dl * (1 + dl * l.D)) / (1 + 2 * dl * l.D + dl * dl * l.DD);
                bool done = Math.Abs(next - dv) < 1e-13 * next;
                dv = next;
                if (done) break;
            }
            double pv = Pressure(t, dv * _rhor).P;
            if (pv > 0 && dv < 1e-3 && dl > 1) return new(t, pv, pv, dl * _rhor, dv * _rhor);
            dl = rl / _rhor; dv = rv / _rhor;
        }
        double bestError = double.MaxValue, bestL = dl, bestV = dv;
        for (int i = 0; i < 60; i++)
        {
            var l = _eos.Residual(dl, tau);
            var v = _eos.Residual(dv, tau);
            double jl = dl * (1 + dl * l.D), jv = dv * (1 + dv * v.D);
            double kl = dl * l.D + l.F + Math.Log(dl), kv = dv * v.D + v.F + Math.Log(dv);
            double jld = 1 + 2 * dl * l.D + dl * dl * l.DD, jvd = 1 + 2 * dv * v.D + dv * dv * v.DD;
            double kld = 2 * l.D + dl * l.DD + 1 / dl, kvd = 2 * v.D + dv * v.DD + 1 / dv;
            double error = Math.Abs(kv - kl) + Math.Abs(jv - jl) / Math.Max(jv, 1e-300);
            if (error < bestError) { bestError = error; bestL = dl; bestV = dv; }
            if (error < 1e-13) break;
            double det = jvd * kld - jld * kvd;
            if (det == 0 || !double.IsFinite(det)) break;
            double stepL = ((kv - kl) * jvd - (jv - jl) * kvd) / det, stepV = ((kv - kl) * jld - (jv - jl) * kld) / det;
            double damp = Math.Min(1, Math.Min(0.3 * dl / Math.Abs(stepL), 0.5 * dv / Math.Abs(stepV)));
            if (!double.IsFinite(damp)) damp = 1;
            double nextL = dl + damp * stepL, nextV = dv + damp * stepV;
            if (nextL < RhoC / _rhor || nextV > RhoC / _rhor) break;     // collapsing onto the trivial root near Tc
            dl = nextL; dv = nextV;
            if (Math.Abs(stepL) < 1e-15 * dl && Math.Abs(stepV) < 1e-14 * dv) { bestL = dl; bestV = dv; break; }
        }
        // Accept the best iterate only while it is close to an equilibrium; otherwise the published ancillaries stand.
        if (bestError > 1e-4) { bestL = rl / _rhor; bestV = rv / _rhor; }
        double p = bestError > 1e-4 ? _pV.At(t) : Pressure(t, bestV * _rhor).P;
        return new(t, p, p, bestL * _rhor, bestV * _rhor);
    }

    /// <summary>The bubble-point (default) or dew-point temperature at a pressure.</summary>
    public double SaturationTemperature(double p, bool dew = false)
    {
        if (p >= Pc) return Tc;
        var last = _lastSaturation;
        if (last != null && last.PLiquid == p && last.PVapor == p) return last.T;
        // ln p is close to linear in 1/T, so secant steps in those variables converge in a few iterations.
        double F(double t) => Math.Log((dew ? Saturate(t).PVapor : Saturate(t).PLiquid) / p);
        var anc = dew ? _pV : _pL;
        double lo = Math.Max(0.5 * TTriple, 1), hi = Tc;
        for (int i = 0; i < 60 && hi - lo > 1e-7 * hi; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (anc.At(mid) < p) lo = mid; else hi = mid;
        }
        double t0 = 0.5 * (lo + hi), t1 = Math.Min(t0 * 1.0002, 0.5 * (t0 + Tc)), f0 = F(t0), f1 = F(t1);
        for (int i = 0; i < 25 && Math.Abs(f1) > 1e-13 && f1 != f0; i++)
        {
            double x = 1 / t1 - f1 * (1 / t1 - 1 / t0) / (f1 - f0), t2 = Math.Clamp(1 / x, 0.9 * t1, 0.5 * (t1 + Tc));
            (t0, f0) = (t1, f1);
            t1 = t2; f1 = F(t1);
            if (Math.Abs(t1 - t0) < 1e-13 * t1) break;
        }
        return t1;
    }

    // ---- Flash calculations ----

    /// <summary>Density (mol/m³) at temperature and pressure, choosing the stable phase.</summary>
    public double DensityAt(double t, double p, double guess = 0)
    {
        double lo, hi, rho;
        if (t < Tc)
        {
            var sat = Saturate(t);
            if (p >= sat.PLiquid)
            {
                lo = sat.RhoLiquid * (1 - 1e-9); hi = lo * 1.02; rho = sat.RhoLiquid;
                while (Pressure(t, hi).P < p && hi < 6 * RhoC) { lo = hi; hi *= 1.03; }
            }
            else
            {
                lo = 0; hi = sat.RhoVapor * (1 + 1e-9);
                rho = Math.Min(p / (R * t), hi * 0.999);
            }
        }
        else
        {
            lo = 0; hi = Math.Min(p / (R * t), RhoC); rho = hi;
            while (Pressure(t, hi).P < p && hi < 8 * RhoC) { lo = hi; hi *= 1.25; }
        }
        if (guess > lo && guess < hi) rho = guess;
        else if (rho <= lo || rho >= hi) rho = 0.5 * (lo + hi);
        for (int i = 0; i < 100; i++)
        {
            var (pp, slope) = Pressure(t, rho);
            if (pp > p) hi = rho; else lo = rho;
            double next = rho + (p - pp) / slope;
            if (!(next > lo && next < hi) || slope <= 0) next = 0.5 * (lo + hi);
            if (Math.Abs(next - rho) <= 1e-13 * rho) return next;
            rho = next;
        }
        return rho;
    }

    internal enum Coordinate { H, S, U, V }

    private static double Pick(in Point q, Coordinate c) => c switch
    {
        Coordinate.H => q.H,
        Coordinate.S => q.S,
        Coordinate.U => q.U,
        _ => 1 / q.Rho
    };

    public ThermophysicalProperties.FluidState FromTP(double t, double p) => Single(At(CheckT(t), DensityAt(t, CheckP(p))));

    public ThermophysicalProperties.FluidState FromTX(double t, double x) => Mixture(Saturate(CheckT(t)), x);

    public ThermophysicalProperties.FluidState FromPX(double p, double x)
    {
        CheckP(p);
        if (!PseudoPure) return Mixture(Saturate(SaturationTemperature(p)), x) with { P = p };
        double tb = SaturationTemperature(p), td = SaturationTemperature(p, dew: true);
        var l = Single(At(tb, Saturate(tb).RhoLiquid));
        var v = Single(At(td, Saturate(td).RhoVapor));
        return Blend(l, v, x) with { P = p };
    }

    /// <summary>State from pressure and one of h, s, u (J/kg based) or v (m³/kg).</summary>
    public ThermophysicalProperties.FluidState FromP(double p, Coordinate c, double value)
        => TryFromP(p, c, value, out var state) == 0 ? state : throw OutOfRange($"{c}={value:G6} at P={p:G6} Pa");

    /// <summary>0 when the state exists; −1 or +1 when it lies below or above the temperature range.</summary>
    private int TryFromP(double p, Coordinate c, double value, out ThermophysicalProperties.FluidState state)
    {
        CheckP(p);
        double y = value * MolarMass, tLo = TMin, tHi = 1.5 * TMax, start;
        if (p < _pLowest.Value)
        {
            start = TTriple;                                 // vapour below the lowest saturation pressure
        }
        else if (p < Pc)
        {
            double tb = SaturationTemperature(p), td = PseudoPure ? SaturationTemperature(p, dew: true) : tb;
            double rl = Saturate(tb).RhoLiquid, rv = Saturate(td).RhoVapor;
            Point l = At(tb, rl), v = At(td, rv);
            double yl = Pick(l, c), yv = Pick(v, c);
            if (y >= yl && y <= yv)
            {
                state = Blend(Single(l), Single(v), (y - yl) / (yv - yl)) with { P = p };
                return 0;
            }
            if (y < yl) { tHi = tb; start = tb; } else { tLo = td; start = Math.Min(td * 1.05, tHi); }
        }
        else
        {
            start = Tc;
        }
        double t = start, rho = 0;
        Point q = default;
        for (int i = 0; i < 100; i++)
        {
            rho = DensityAt(t, p, rho);
            q = At(t, rho);
            double f = Pick(q, c) - y;
            if (f > 0) tHi = t; else tLo = t;
            double vBeta = q.DpDt / (rho * rho * q.DpDrho);                      // (∂v/∂T)_p
            double slope = c switch { Coordinate.H => q.Cp, Coordinate.S => q.Cp / t, Coordinate.U => q.Cp - p * vBeta, _ => vBeta };
            double next = t - f / slope;
            if (!(next > tLo && next < tHi)) next = 0.5 * (tLo + tHi);
            if (Math.Abs(next - t) <= 1e-13 * t) break;
            if (tHi - tLo <= 1e-12 * tHi)
            {
                state = default;
                if (t <= TMin * (1 + 1e-9)) return -1;
                if (t >= 1.5 * TMax * (1 - 1e-9)) return 1;
                break;
            }
            t = next;
        }
        state = Single(q) with { P = p };
        return 0;
    }

    /// <summary>State from temperature and one of h, s, u, v.</summary>
    public ThermophysicalProperties.FluidState FromT(double t, Coordinate c, double value)
    {
        CheckT(t);
        double y = value * MolarMass, lo = 1e-9 * RhoC, hi = 3.6 * RhoC;
        if (t < Tc)
        {
            var sat = Saturate(t);
            double yl = Pick(At(t, sat.RhoLiquid), c), yv = Pick(At(t, sat.RhoVapor), c);
            if (y >= yl && y <= yv) return Mixture(sat, (y - yl) / (yv - yl));
            if (y > yv) hi = sat.RhoVapor; else { lo = sat.RhoLiquid; hi = Math.Max(1.4 * lo, 2.6 * RhoC); }
        }
        if (c == Coordinate.V) return Single(At(t, 1 / y));
        double x = Brent(z => Pick(At(t, Math.Exp(z)), c) - y, Math.Log(lo), Math.Log(hi), $"{c}={value:G6} at T={t:G6} K");
        return Single(At(t, Math.Exp(x)));
    }

    /// <summary>State from specific volume and one of h, s, u.</summary>
    public ThermophysicalProperties.FluidState FromV(double v, Coordinate c, double value)
    {
        double rho = 1 / (v * MolarMass);
        double t = Search(z => ValueAt(z) - value, TMin, 1.5 * TMax, value, $"{c}={value:G6} at v={v:G6} m³/kg");
        return StateAt(t);

        double ValueAt(double z)
        {
            var q = StateAt(z);
            return c switch { Coordinate.H => q.H, Coordinate.S => q.S, _ => q.U };
        }
        ThermophysicalProperties.FluidState StateAt(double z)
        {
            if (z < Tc)
            {
                var sat = Saturate(z);
                if (rho < sat.RhoLiquid && rho > sat.RhoVapor)
                    return Mixture(sat, (1 / rho - 1 / sat.RhoLiquid) / (1 / sat.RhoVapor - 1 / sat.RhoLiquid));
            }
            return Single(At(z, rho));
        }
    }

    /// <summary>State from entropy and h or u: along an isentrope both rise steadily with pressure.</summary>
    public ThermophysicalProperties.FluidState FromS(double s, Coordinate c, double value)
    {
        double lnP = Search(z =>
        {
            int side = TryFromP(Math.Exp(z), Coordinate.S, s, out var q);
            return side != 0 ? side * 1e12 : (c == Coordinate.H ? q.H : q.U) - value;
        }, Math.Log(Math.Max(1e-4 * PTriple, 1e-3)), Math.Log(2 * PMax), value, $"s={s:G6}, {c}={value:G6}");
        return FromP(Math.Exp(lnP), Coordinate.S, s);
    }

    /// <summary>State from h and u, whose difference is pv.</summary>
    public ThermophysicalProperties.FluidState FromHU(double h, double u)
    {
        double lnP = Search(z => TryFromP(Math.Exp(z), Coordinate.H, h, out var q) is var side && side != 0 ? side * 1e12 : q.U - u,
            Math.Log(Math.Max(1e-4 * PTriple, 1e-3)), Math.Log(2 * PMax), u, $"h={h:G6}, u={u:G6}");
        return FromP(Math.Exp(lnP), Coordinate.H, h);
    }

    /// <summary>State from quality and h, s, u or v, at the lowest saturation temperature that fits.</summary>
    public ThermophysicalProperties.FluidState FromX(double x, Coordinate c, double value)
    {
        double F(double t)
        {
            var q = FromTX(t, x);
            return (c switch { Coordinate.H => q.H, Coordinate.S => q.S, Coordinate.U => q.U, _ => q.V }) - value;
        }
        const int n = 60;
        double a = TTriple, fa = F(a), top = Tc * (1 - 1e-6);
        for (int i = 1; i <= n; i++)
        {
            double b = TTriple + (top - TTriple) * i / n, fb = F(b);
            if (fa == 0) return FromTX(a, x);
            if (fa * fb < 0) return FromTX(Brent(F, a, b, ""), x);
            (a, fa) = (b, fb);
        }
        throw OutOfRange($"{c}={value:G6} with x={x:G4}");
    }

    private double CheckT(double t) => t >= TMin && t <= 3 * TMax ? t
        : throw OutOfRange($"T={t:G6} K (valid from {TTriple:G5} to {TMax:G5} K)");
    private double CheckP(double p) => p > 0 && p <= 10 * PMax ? p
        : throw OutOfRange($"P={p:G6} Pa (valid up to {PMax:G5} Pa)");
    private ArgumentOutOfRangeException OutOfRange(string what) => new(null, $"{Name}: no state with {what}.");

    /// <summary>
    /// A root of a caloric equation (J/kg). The whole range normally brackets it; where the equation of state misbehaves
    /// beyond its limits, narrower brackets are tried from the top down.
    /// </summary>
    private double Search(Func<double, double> f, double lo, double hi, double value, string what)
    {
        double accept = 1e-7 * (Math.Abs(value) + R / MolarMass * Tc);
        double fLo = f(lo), fHi = f(hi);
        if (fLo * fHi <= 0)
        {
            double x = Brent(f, lo, hi, what);
            if (Math.Abs(f(x)) <= accept) return x;
        }
        const int n = 48;
        double b = hi, fb = fHi;
        for (int i = n - 1; i >= 0; i--)
        {
            double a = lo + (hi - lo) * i / n, fa = f(a);
            if (fa * fb <= 0)
            {
                double x = Brent(f, a, b, what);
                if (Math.Abs(f(x)) <= accept) return x;
            }
            (b, fb) = (a, fa);
        }
        throw OutOfRange(what);
    }

    private double Brent(Func<double, double> f, double a, double b, string what)
    {
        double fa = f(a), fb = f(b);
        if (fa == 0) return a;
        if (fb == 0) return b;
        if (!(fa * fb < 0)) throw OutOfRange(what);
        double c = a, fc = fa, d = b - a, e = d;
        for (int i = 0; i < 200; i++)
        {
            if (fb * fc > 0) { c = a; fc = fa; d = e = b - a; }
            if (Math.Abs(fc) < Math.Abs(fb)) { a = b; b = c; c = a; fa = fb; fb = fc; fc = fa; }
            double tol = 1e-14 * Math.Max(1, Math.Abs(b)), m = 0.5 * (c - b);
            if (Math.Abs(m) <= tol || fb == 0) break;
            if (Math.Abs(e) < tol || Math.Abs(fa) <= Math.Abs(fb)) { d = e = m; }
            else
            {
                double s = fb / fa, p, q;
                if (a == c) { p = 2 * m * s; q = 1 - s; }
                else
                {
                    double qq = fa / fc, r = fb / fc;
                    p = s * (2 * m * qq * (qq - r) - (b - a) * (r - 1));
                    q = (qq - 1) * (r - 1) * (s - 1);
                }
                if (p > 0) q = -q; else p = -p;
                if (2 * p < Math.Min(3 * m * q - Math.Abs(tol * q), Math.Abs(e * q))) { e = d; d = p / q; } else { d = e = m; }
            }
            a = b; fa = fb;
            b += Math.Abs(d) > tol ? d : Math.CopySign(tol, m);
            fb = f(b);
        }
        return b;
    }

    // ---- States per kilogram ----

    private ThermophysicalProperties.FluidState Single(in Point q)
    {
        double quality = q.T < Tc ? (q.Rho >= RhoC ? -100 : 100) : 100;
        return new(q.T, q.P, 1 / (q.Rho * MolarMass), q.H / MolarMass, q.U / MolarMass, q.S / MolarMass,
            q.Cp / MolarMass, q.Cv / MolarMass, quality, q.W);
    }

    /// <summary>Viscosity and conductivity; two-phase states are weighted by quality, as the other intensive properties are.</summary>
    public (double Viscosity, double Conductivity) TransportOf(in ThermophysicalProperties.FluidState st)
    {
        if (st.Quality is < 0 or > 1) return Transport.At(At(st.T, 1 / (st.V * MolarMass)));
        var sat = Saturate(st.T);
        var l = Transport.At(At(sat.T, sat.RhoLiquid));
        var v = Transport.At(At(sat.T, sat.RhoVapor));
        return st.Quality <= 0 ? l : st.Quality >= 1 ? v
            : (l.Viscosity + st.Quality * (v.Viscosity - l.Viscosity), l.Conductivity + st.Quality * (v.Conductivity - l.Conductivity));
    }

    private ThermophysicalProperties.FluidState Mixture(Saturation sat, double x)
        => Blend(Single(At(sat.T, sat.RhoLiquid)), Single(At(sat.T, sat.RhoVapor)), x);

    private static ThermophysicalProperties.FluidState Blend(in ThermophysicalProperties.FluidState l, in ThermophysicalProperties.FluidState v, double x)
    {
        x = Math.Clamp(x, 0, 1);
        double Mix(double a, double b) => x == 0 ? a : x == 1 ? b : a + x * (b - a);
        return new(Mix(l.T, v.T), Mix(l.P, v.P), Mix(l.V, v.V), Mix(l.H, v.H), Mix(l.U, v.U), Mix(l.S, v.S),
            Mix(l.Cp, v.Cp), Mix(l.Cv, v.Cv), x, Mix(l.SoundSpeed, v.SoundSpeed));
    }
}
