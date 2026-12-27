#!/usr/bin/env python3
"""Build LibreSolvE.Core/Resources/helmholtz_fluids.json.gz from CoolProp's fluid library (MIT licence).

    pip install CoolProp numpy
    python tools/build_fluid_library.py [output.json.gz]

Kept verbatim from CoolProp: the published Helmholtz equations of state, the saturation ancillaries, the surface
tension correlations and every transport correlation that is stored as coefficients.

CoolProp implements some transport correlations in C++ or by extended corresponding states. For those, and for
fluids without any transport model, residual-entropy scaling (Bell et al. 2019, Yang et al. 2022) is fitted here:
    eta = exp(poly(ln T)) + rhoN^(2/3) sqrt(m kB T) s+^(-2/3) (exp(c1 s+ + c2 s+^1.5 + c3 s+^2 + c4 s+^2.5) - 1)
Where a polynomial in density and temperature is clearly better, that is used for the residual part:
    eta = exp(poly(ln T)) + F  or  exp(poly(ln T) + F),  F = sum c_ij (rho/rho_c)^i (T_c/T)^j,  i = 1..6, j = 0..2
The Olchowy-Sengers critical enhancement of the conductivity is subtracted before fitting and added on evaluation.
A fitted model records its mean and maximum deviation from its source; "estimated" marks a fluid with no source.
"""
import gzip, json, math, sys
import numpy as np
import CoolProp
from CoolProp import AbstractState
from CoolProp.CoolProp import FluidsList, get_fluid_param_string

KB, NA = 1.380649e-23, 6.02214076e23
DROP = {"SUPERANCILLARY", "critical_region_splines", "hL", "hLV", "sL", "sLV", "melting_line", "description"}


def strip(o):
    if isinstance(o, dict):
        return {k: strip(v) for k, v in o.items()
                if k not in DROP and not k.startswith(("BibTeX", "_")) and not k.endswith("_units") and "error" not in k}
    return [strip(v) for v in o] if isinstance(o, list) else o


def exact(model, kind):
    """True when every part of the correlation is plain coefficients of a form the C# code evaluates."""
    if not model or "type" in model or "hardcoded" in model:
        return False
    if kind == "viscosity":
        return (model["dilute"].get("type") in ("collision_integral", "powers_of_T")
                and model["higher_order"].get("type") == "modified_Batschinski_Hildebrand"
                and model.get("initial_density", {}).get("type") in (None, "Rainwater-Friend"))
    return (model["dilute"].get("type") in ("ratio_of_polynomials", "eta0_and_poly")
            and model["residual"].get("type") in ("polynomial", "polynomial_and_exponential")
            and model["critical"].get("type") in ("None", "simplified_Olchowy_Sengers"))


def terms(s):
    return np.stack([s, s ** 1.5, s ** 2, s ** 2.5], axis=-1)


def density_terms(delta, tau):
    return np.stack([delta ** i * tau ** j for i in range(1, 7) for j in range(3)], axis=-1)


def scale(kind, T, rho, m):
    return (rho * NA) ** (2 / 3) * (np.sqrt(m * KB * T) if kind == "viscosity" else KB * np.sqrt(KB * T / m))


def tau_sr(st, T, rho):
    st.update(CoolProp.DmolarT_INPUTS, rho, T)
    return st.smolar_residual() / st.gas_constant()


def grid(st):
    """Stable single-phase states from the dilute gas to the compressed liquid."""
    Tc, Tt, Tmax = st.T_critical(), st.Ttriple(), min(st.Tmax(), 3 * st.T_critical())
    out = []
    for T in np.concatenate([np.linspace(Tt * 1.02, Tc * 0.985, 16), np.linspace(Tc * 1.05, Tmax, 10)]):
        limits = None
        if T < Tc:
            try:
                st.update(CoolProp.QT_INPUTS, 0, T); rl = st.rhomolar()
                st.update(CoolProp.QT_INPUTS, 1, T); limits = (st.rhomolar(), rl)
            except ValueError:
                continue
        if limits:                                  # the saturation curve itself
            out += [(T, r, -tau_sr(st, T, r)) for r in limits]
        for p in np.geomspace(1e4, min(6e7, st.pmax()), 14):
            try:
                st.update(CoolProp.PT_INPUTS, p, T)
            except ValueError:
                continue
            if limits and limits[0] * 1.0001 < st.rhomolar() < limits[1] * 0.9999:
                continue
            out.append((T, st.rhomolar(), -st.smolar_residual() / st.gas_constant()))
    return np.array(out)


def critical_enhancement(st, crit, mu):
    """Simplified Olchowy-Sengers (1989) enhancement at the current state, as in FluidTransport.Critical."""
    Tc, rc, pc, T, rho = st.T_critical(), st.rhomolar_critical(), st.p_critical(), st.T(), st.rhomolar()
    slope = st.first_partial_deriv(CoolProp.iP, CoolProp.iDmolar, CoolProp.iT)
    cp, cv, tref = st.cpmolar(), st.cvmolar(), crit.get("T_ref", 1.5 * Tc)
    ref = AbstractState("HEOS", st.fluid_names()[0]); ref.specify_phase(CoolProp.iphase_supercritical)
    ref.update(CoolProp.DmolarT_INPUTS, rho, tref)
    chi = pc * rho / rc ** 2
    x = chi / slope - chi / ref.first_partial_deriv(CoolProp.iP, CoolProp.iDmolar, CoolProp.iT) * tref / T
    if not x > 0:
        return 0.0
    zeta = crit.get("zeta0", 1.94e-10) * (x / crit.get("GAMMA", 0.0496)) ** (crit.get("nu", 0.63) / crit.get("gamma", 1.239))
    z, d = zeta * crit.get("qD", 2e9), rho / rc
    om = 2 / math.pi * ((cp - cv) / cp * math.atan(z) + cv / cp * z)
    om0 = 2 / math.pi * (1 - math.exp(-1 / (1 / z + z * z / (3 * d * d))))
    return rho * cp * crit.get("R0", 1.03) * KB * T / (6 * math.pi * mu * zeta) * (om - om0)


def sample(name, kind, crit):
    """(dilute T, dilute value, state grid, values) of CoolProp's own model, or None."""
    st = AbstractState("HEOS", name)
    get = st.viscosity if kind == "viscosity" else st.conductivity
    Ts = np.geomspace(max(st.Ttriple(), 0.3 * st.T_critical()), min(st.Tmax(), max(3 * st.T_critical(), 1000)), 30)
    dil = []
    for T in Ts:
        try:
            st.specify_phase(CoolProp.iphase_gas); st.update(CoolProp.DmolarT_INPUTS, 1e-6, T); dil.append((T, get()))
        except ValueError:
            pass
        finally:
            st.unspecify_phase()
    if len(dil) < 10:
        return None
    g, keep, val = grid(st), [], []
    for row in g:
        try:
            st.update(CoolProp.DmolarT_INPUTS, row[1], row[0]); v = get()
            if crit is not None:
                v -= critical_enhancement(st, crit, st.viscosity())
        except ValueError:
            continue
        if math.isfinite(v) and v > 0:
            keep.append(row); val.append(v)
    return (np.array(dil), np.array(keep), np.array(val)) if len(keep) > 40 else None


def fit(name, kind, m, crit):
    """(best fit, entropy-scaling coefficients), or None. crit: parameters of the enhancement to separate, None for no enhancement."""
    s = sample(name, kind, crit)
    if s is None:
        return None
    dil, g, val = s
    c0 = np.polynomial.polynomial.polyfit(np.log(dil[:, 0]), np.log(dil[:, 1]), 5)
    d0 = np.exp(np.polynomial.polynomial.polyval(np.log(g[:, 0]), c0))
    T, rho, sp = g.T
    ok = sp > 1e-3
    T, rho, sp, val, d0 = T[ok], rho[ok], sp[ok], val[ok], d0[ok]
    K = scale(kind, T, rho, m) * sp ** (-2 / 3)
    res = np.maximum((val - d0) / K, -0.9)
    A, b = terms(sp), np.log1p(res)
    c = np.zeros(4)
    w = K * np.exp(b) / val                     # weights the fit by relative error of the total property
    for _ in range(3):
        c = np.linalg.lstsq(A * w[:, None], b * w, rcond=None)[0]
        dev = np.abs((d0 + K * np.expm1(A @ c)) / val - 1)
        w = K * np.exp(np.clip(A @ c, -5, 50)) / val
    entropy = {"type": "entropy_scaling", "dilute": list(c0), "residual": list(c),
               "mean_dev": round(float(dev.mean()), 4), "max_dev": round(float(np.percentile(dev, 99)), 4)}
    st = AbstractState("HEOS", name)
    B = density_terms(rho / st.rhomolar_critical(), st.T_critical() / T)
    best = entropy
    for kind_of_fit in ("density_fit", "log_density_fit"):
        if kind_of_fit == "density_fit":
            c = np.linalg.lstsq(B / val[:, None], (val - d0) / val, rcond=None)[0]
            dev = np.abs((d0 + B @ c) / val - 1)
        else:
            c = np.linalg.lstsq(B, np.log(val / d0), rcond=None)[0]
            dev = np.abs(d0 * np.exp(B @ c) / val - 1)
        if dev.mean() < (0.8 if best is entropy else 1) * best["mean_dev"]:
            best = {"type": kind_of_fit, "T_c": st.T_critical(), "rho_c": st.rhomolar_critical(), "dilute": list(c0), "residual": list(c),
                    "mean_dev": round(float(dev.mean()), 4), "max_dev": round(float(np.percentile(dev, 99)), 4)}
    if crit is not None:
        best["critical"] = crit | {"type": "simplified_Olchowy_Sengers"}
    return best, entropy["residual"]


def chung_dilute(st, kind):
    """Chung et al. (1988) dilute-gas viscosity, and the Eucken conductivity that follows from it."""
    M, Tc, w = st.molar_mass() * 1e3, st.T_critical(), st.acentric_factor()
    vc = 1e6 / st.rhomolar_critical(); out = []
    for T in np.geomspace(max(st.Ttriple(), 0.3 * Tc), 3 * Tc, 25):
        ts = 1.2593 * T / Tc
        om = 1.16145 * ts ** -0.14874 + 0.52487 * math.exp(-0.7732 * ts) + 2.16178 * math.exp(-2.43787 * ts)
        eta = 4.0785e-6 * (1 - 0.2756 * w) * math.sqrt(M * T) / (vc ** (2 / 3) * om)
        if kind == "viscosity":
            out.append((T, eta)); continue
        st.specify_phase(CoolProp.iphase_gas); st.update(CoolProp.DmolarT_INPUTS, 1e-6, T); cp0 = st.cp0molar(); st.unspecify_phase()
        out.append((T, eta / st.molar_mass() * (max(cp0, 2.5 * 8.314462618) + 1.25 * 8.314462618)))
    return np.array(out)


def main(path):
    fluids, universal = [], {"viscosity": [], "conductivity": []}
    for name in sorted(FluidsList()):
        j = json.loads(get_fluid_param_string(name, "JSON"))[0]
        e, info = j["EOS"][0], j["INFO"]
        rec = {"name": info["NAME"], "aliases": sorted(set(info.get("ALIASES", []))), "cas": info.get("CAS", ""), "formula": info.get("FORMULA", ""),
               "M": e["molar_mass"], "R": e["gas_constant"], "Ttriple": e["Ttriple"], "Tmax": e["T_max"], "pmax": e["p_max"],
               "acentric": e["acentric"], "pseudo_pure": bool(e["pseudo_pure"]),
               "reducing": {k: e["STATES"]["reducing"][k] for k in ("T", "p", "rhomolar")},
               "critical": {k: j["STATES"]["critical"][k] for k in ("T", "p", "rhomolar")},
               "alpha0": strip(e["alpha0"]), "alphar": strip(e["alphar"]), "ancillaries": strip(j["ANCILLARIES"])}
        m, transport = e["molar_mass"] / NA, j.get("TRANSPORT") or {}
        for kind in ("viscosity", "conductivity"):
            model = transport.get(kind)
            model = model[0] if isinstance(model, list) and model else model
            if exact(model, kind):
                rec[kind] = strip(model)
                continue
            crit = (model or {}).get("critical") or {}
            crit = strip(crit) if crit.get("type") == "simplified_Olchowy_Sengers" else {}
            choices = [f for c in ((None, crit) if kind == "conductivity" else (None,)) if model and (f := fit(name, kind, m, c))]
            rec[kind], curve = min(choices, key=lambda f: f[0]["mean_dev"], default=(None, None))
            if curve:
                universal[kind].append(curve)
        fluids.append(rec)

    # Fluids without a model: the median residual curve of the fitted fluids, on a Chung dilute gas.
    s = np.linspace(0.05, 6, 80)
    for kind, curves in universal.items():
        curve = np.median([terms(s) @ np.array(c) for c in curves], axis=0)
        typical = list(np.linalg.lstsq(terms(s), curve, rcond=None)[0])
        for rec in fluids:
            if rec[kind]:
                continue
            d = chung_dilute(AbstractState("HEOS", rec["name"]), kind)
            rec[kind] = {"type": "entropy_scaling", "estimated": True, "residual": typical,
                         "dilute": list(np.polynomial.polynomial.polyfit(np.log(d[:, 0]), np.log(d[:, 1]), 5))}

    text = json.dumps({"source": f"CoolProp {CoolProp.__version__}, https://www.coolprop.org, MIT licence", "fluids": fluids},
                      separators=(",", ":"))
    with open(path, "wb") as f, gzip.GzipFile(filename="", fileobj=f, mode="wb", mtime=0) as z:
        z.write(text.encode())
    for rec in fluids:
        print(f"{rec['name']:22}", *(f"{k[:4]}: " + ("exact" if "mean_dev" not in rec[k] and not rec[k].get("estimated") else "ESTIMATED" if rec[k].get("estimated")
              else f"{rec[k]['type'][:7]} mean {rec[k]['mean_dev']:.1%} p99 {rec[k]['max_dev']:.1%}") + "  " for k in ("viscosity", "conductivity")))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "LibreSolvE.Core/Resources/helmholtz_fluids.json.gz")
