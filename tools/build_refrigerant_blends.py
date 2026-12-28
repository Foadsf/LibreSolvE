#!/usr/bin/env python3
"""Build LibreSolvE.Core/Resources/refrigerant_blends.json.gz: refrigerant blends that have no equation of state of their own.

    pip install numpy
    python tools/build_refrigerant_blends.py [output.json.gz [names]]

A blend is described by the multi-fluid Helmholtz model of Kunz and Wagner / Lemmon and Jacobsen,
    a_r(delta, tau) = sum x_i a_r,i(delta, tau) + sum x_i x_j F_ij a_r,ij(delta, tau),
with the equations of state of its components (helmholtz_fluids.json.gz) and the published binary parameters below, copied from
CoolProp's dev/mixtures (MIT licence). At a fixed composition the reducing temperature and density are constants, so the model is one
fundamental equation in delta and tau, which LibreSolvE evaluates like that of a pseudo-pure fluid. Only the bubble- and dew-point
pressures need the fugacities of the components; they are solved here and stored as correlations.
Transport properties and surface tension are mole-fraction averages at the same reduced state, marked as estimated.
"""
import cmath, gzip, json, math, os, sys
from concurrent.futures import ProcessPoolExecutor
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
RESOURCES = os.path.join(HERE, "..", "LibreSolvE.Core", "Resources")
FLUIDS = {f["name"].upper(): f for f in json.load(gzip.open(os.path.join(RESOURCES, "helmholtz_fluids.json.gz")))["fluids"]}

# Lemmon and Jacobsen, J. Phys. Chem. Ref. Data 33 (2004) 593: F, xi in K, zeta in m3/mol
LEMMON = {
    ("R32", "R125"): (1.0, 28.95, -6.008e-06, "R32-R125"),
    ("R32", "R134A"): (1.0, 7.909, -2.039e-06, "R32-R134a"),
    ("R125", "R134A"): (1.0, -0.4326, -3.453e-07, "HFC"),
    ("R125", "R143A"): (1.1697, 5.551, -4.452e-07, "HFC"),
    ("R134A", "R143A"): (0.5557, 2.324, 6.182e-07, "HFC"),
    ("R134A", "R152A"): (2.0, 4.202, 4.223e-06, "HFC"),
}
# F, beta_T, beta_v, gamma_T, gamma_v. Bell, J. Phys. Chem. Ref. Data 51 (2022) 013103 and 52 (2023) 013101;
# Bell and Lemmon, J. Chem. Eng. Data 61 (2016) 3752; Bell, J. Chem. Eng. Data (2025)
BELL = {
    ("R32", "R1234YF"): (1.0, 1.011011, 1.007852, 0.966965, 1.037663, "R32-R1234yf"),
    ("R32", "R1234ZE(E)"): (1.0, 1.005148, 0.999032, 0.946105, 1.029821, "R32-R1234ze(E)"),
    ("R125", "R1234YF"): (1.0, 0.999969, 0.998226, 0.998028, 1.006068, "R125-R1234yf"),
    ("R1234YF", "R134A"): (1.0, 1.000026, 1.000272, 0.987057, 1.003747, "R1234yf-R134a"),
    ("R1234YF", "R152A"): (1.0, 0.995987, 0.99971, 0.978058, 1.008608, "R1234yf-R152a"),
    ("R1234YF", "R1234ZE(E)"): (1.0, 0.998886, 0.999302, 0.999309, 0.99859, "R1234yf-R1234ze(E)"),
    ("R134A", "R1234ZE(E)"): (1.0, 0.998593, 0.998995, 0.992009, 0.998621, "R134a-R1234ze(E)"),
    ("R1234ZE(E)", "R227EA"): (1.0, 1.001247, 0.99929, 0.98918, 1.001581, "R1234ze(E)-R227ea"),
    ("R125", "R1234ZE(E)"): (0.0, 0.994388, 1.028287, 1.00124, 0.999334, None),
    ("R152A", "R1234ZE(E)"): (0.0, 1.011543, 0.896336, 1.00236, 0.932409, None),
    ("R134A", "R227EA"): (0.0, 1.00135, 1.0, 0.98915, 1.0, None),
    ("R115", "R22"): (0.0, 1.01422, 1.0, 0.94989, 1.0, None),
    ("R116", "R23"): (0.0, 0.99695, 1.0, 0.91114, 1.0, None),
    ("R1336MZZ(Z)", "R1130(E)"): (1.0, 0.9740, 1.1480, 0.9195, 0.9251, "R1336mzz(Z)-R1130(E)"),        # McLinden, NISTIR 8570
    ("R143A", "R32"): (0.0, 0.99734, 1.0, 0.97488, 1.0, None),
    ("R152A", "R32"): (0.0, 0.99966, 1.0, 0.99709, 1.0, None),
    ("R12", "R152A"): (0.0, 1.01876, 1.0, 0.94387, 1.0, None),
}
# n, t, d, l of the departure functions
DEPARTURE = {
    "R32-R125": ([-0.0072955, 0.078035, 0.61007, 0.64246, 0.014965, -0.34049, 0.085658, -0.064429],
                 [4.5, 0.57, 1.9, 1.2, 0.5, 2.6, 11.4, 4.5], [2, 5, 1, 3, 9, 2, 3, 6], [1, 1, 2, 2, 2, 3, 3, 3]),
    "R32-R134a": ([0.22909, 0.094074, 0.00039876, 0.021113], [1.9, 0.25, 0.07, 2.0], [1, 3, 8, 1], [1, 1, 1, 2]),
    "HFC": ([-0.013073, 0.018259, 0.0000081299, 0.0078496], [7.4, 0.35, 10.0, 5.3], [1, 3, 11, 2], [1, 1, 2, 3]),
    "R32-R1234yf": ([0.449487, -0.099708, 0.098897], [2.538296, 3.208604, 0.456509], [1, 2, 3], [1, 1, 1]),
    "R32-R1234ze(E)": ([0.295192, -0.737904, 0.542962, -0.201951], [0.500457, 3.104735, 3.201720, 2.567118], [1, 2, 3, 4], [1, 1, 1, 1]),
    "R125-R1234yf": ([-0.032013], [0.00803], [1], [1]),
    "R1234yf-R134a": ([0.051900, -0.011472], [2.477314, 0.070541], [1, 2], [1, 2]),
    "R1234yf-R152a": ([0.009165, 0.014392, -0.014246], [3.221227, 1.007082, 3.790953], [1, 2, 3], [1, 1, 1]),
    "R1234yf-R1234ze(E)": ([0.072640, -0.024746], [0.012645, 3.992829], [1, 2], [1, 2]),
    "R134a-R1234ze(E)": ([0.068889, -0.004831], [3.184446, 2.034344], [1, 2], [1, 2]),
    "R1336mzz(Z)-R1130(E)": ([-0.277036], [2.956973], [1], [1]),
    "R1234ze(E)-R227ea": ([-0.057178, 0.031318, -0.027496], [1.290298, 0.038796, 2.640532], [1, 2, 3], [1, 1, 1]),
}

# ASHRAE Standard 34: mass percentages
BLENDS = {
    "R404A": {"R125": 44, "R143A": 52, "R134A": 4},                                   # these three only to check the method
    "R407C": {"R32": 23, "R125": 25, "R134A": 52},
    "R410A": {"R32": 50, "R125": 50},
    "R423A": {"R134A": 52.5, "R227EA": 47.5},
    "R448A": {"R32": 26, "R125": 26, "R1234YF": 20, "R134A": 21, "R1234ZE(E)": 7},
    "R449A": {"R32": 24.3, "R125": 24.7, "R1234YF": 25.3, "R134A": 25.7},
    "R450A": {"R134A": 42, "R1234ZE(E)": 58},
    "R452A": {"R32": 11, "R125": 59, "R1234YF": 30},
    "R452B": {"R32": 67, "R125": 7, "R1234YF": 26},
    "R454B": {"R32": 68.9, "R1234YF": 31.1},
    "R454C": {"R32": 21.5, "R1234YF": 78.5},
    "R500": {"R12": 73.8, "R152A": 26.2},
    "R502": {"R22": 48.8, "R115": 51.2},
    "R508B": {"R23": 46, "R116": 54},
    "R513A": {"R1234YF": 56, "R134A": 44},
    "R514A": {"R1336MZZ(Z)": 74.7, "R1130(E)": 25.3},
    "R515A": {"R1234ZE(E)": 88, "R227EA": 12},
    # not in EES
    "R407A": {"R32": 20, "R125": 40, "R134A": 40},
    "R407B": {"R32": 10, "R125": 70, "R134A": 20},
    "R407D": {"R32": 15, "R125": 15, "R134A": 70},
    "R407E": {"R32": 25, "R125": 15, "R134A": 60},
    "R407F": {"R32": 30, "R125": 30, "R134A": 40},
    "R407H": {"R32": 32.5, "R125": 15, "R134A": 52.5},
    "R427A": {"R32": 15, "R125": 25, "R143A": 10, "R134A": 50},
    "R449B": {"R32": 25.2, "R125": 24.3, "R1234YF": 23.2, "R134A": 27.3},
    "R452C": {"R32": 12.5, "R125": 61, "R1234YF": 26.5},
    "R454A": {"R32": 35, "R1234YF": 65},
    "R456A": {"R32": 6, "R134A": 45, "R1234ZE(E)": 49},
    "R457A": {"R32": 18, "R1234YF": 70, "R152A": 12},
}
PRESSURE_POWERS = [0.5, 1, 1.5, 2, 2.5, 3.5, 5]             # the first: with a temperature glide the curves are steep at the critical point
CHECK_ONLY = {"R404A", "R407C", "R410A"}
R = 8.314462618


def rows(parts):
    """The terms n delta^d tau^t exp(-g delta^l - h tau^m - eta (delta - eps)^2 - beta (tau - gamma)^2) of a list of CoolProp terms"""
    out = []
    for p in parts:
        n = p["n"]; k = len(n)
        get = lambda name: p.get(name, [0.0] * k)
        kind = p["type"].replace("ResidualHelmholtz", "")
        if kind in ("Power", "Lemmon2005"):
            l, m = get("l"), get("m")
            out += [(n[i], p["d"][i], p["t"][i], 1.0 if l[i] else 0.0, l[i], 1.0 if m[i] else 0.0, m[i], 0, 0, 0, 0) for i in range(k)]
        elif kind == "Exponential":
            out += [(n[i], p["d"][i], p["t"][i], p["g"][i], p["l"][i], 0, 0, 0, 0, 0, 0) for i in range(k)]
        elif kind == "Gaussian":
            out += [(n[i], p["d"][i], p["t"][i], 0, 0, 0, 0, p["eta"][i], p["epsilon"][i], p["beta"][i], p["gamma"][i]) for i in range(k)]
        else:
            raise ValueError(kind)
    return out


class Mixture:
    def __init__(self, names):
        self.f = [FLUIDS[n] for n in names]
        k = len(names)
        self.tc = np.array([f["reducing"]["T"] for f in self.f]); self.rc = np.array([f["reducing"]["rhomolar"] for f in self.f])
        self.pairs = []
        for i in range(k):
            for j in range(k):
                pair = (names[i], names[j])
                vc = 1 / self.rc
                vm = 0.125 * (vc[i] ** (1 / 3) + vc[j] ** (1 / 3)) ** 3
                if pair in LEMMON:
                    F, xi, zeta, fn = LEMMON[pair]
                    gT = (self.tc[i] + self.tc[j] + xi) / (2 * math.sqrt(self.tc[i] * self.tc[j]))
                    gv = (vc[i] + vc[j] + zeta) / (2 * vm)
                    self.pairs.append((i, j, F, 1.0, 1.0, gT, gv, fn))
                elif pair in BELL:
                    F, bT, bv, gT, gv, fn = BELL[pair]
                    self.pairs.append((i, j, F, bT, bv, gT, gv, fn))
        if len(self.pairs) != k * (k - 1) // 2:
            raise ValueError(f"binary parameters are missing for {names}")
        # All terms in one array; the first index says which component, or which pair, they belong to
        table, self.a, self.b, self.F = [], [], [], []
        for i, f in enumerate(self.f):
            r = rows(f["alphar"]); table += r; self.a += [i] * len(r); self.b += [k] * len(r); self.F += [1.0] * len(r)
        for i, j, F, *_, fn in self.pairs:
            if fn and F:
                n, t, d, l = DEPARTURE[fn]
                r = rows([{"type": "ResidualHelmholtzPower", "n": n, "t": t, "d": d, "l": l}])
                table += r; self.a += [i] * len(r); self.b += [j] * len(r); self.F += [F] * len(r)
        self.t = np.array(table, float).T; self.F = np.array(self.F)

    def reducing(self, x):
        vc = 1 / self.rc
        T = np.sum(x * x * self.tc); v = np.sum(x * x * vc)
        for i, j, F, bT, bv, gT, gv, fn in self.pairs:
            T = T + 2 * x[i] * x[j] * bT * gT * (x[i] + x[j]) / (bT * bT * x[i] + x[j]) * math.sqrt(self.tc[i] * self.tc[j])
            v = v + 2 * x[i] * x[j] * bv * gv * (x[i] + x[j]) / (bv * bv * x[i] + x[j]) * 0.125 * (vc[i] ** (1 / 3) + vc[j] ** (1 / 3)) ** 3
        return T, 1 / v

    def residual(self, x, delta, tau, slope=False):
        """The residual Helmholtz energy, or its derivative to delta"""
        n, d, t, g, l, h, m, eta, eps, beta, gam = self.t
        one = np.append(x, 1.0)
        ld, lt = np.log(delta), np.log(tau)
        gl, off = g * np.exp(l * ld), delta - eps
        v = one[self.a] * one[self.b] * self.F * n * np.exp(d * ld + t * lt - gl - h * np.exp(m * lt) - eta * off ** 2 - beta * (tau - gam) ** 2)
        return np.sum(v * (d - l * gl - 2 * eta * delta * off)) / delta if slope else np.sum(v)

    def pressure(self, T, rho, x):
        Tr, rr = self.reducing(x)
        d = rho / rr
        return rho * R * T * (1 + d * self.residual(x, d, Tr / T, slope=True))

    def lnphi_rho(self, T, rho, x):
        """ln(f_i / x_i): d(n a_r)/dn_i at constant T and V by the complex step, which has no rounding error, plus ln(rho R T)"""
        out = []
        for i in range(len(x)):
            n = np.array(x, complex); n[i] += 1e-30j
            N = n.sum(); y = n / N; Tr, rr = self.reducing(y)
            out.append((N * self.residual(y, rho * N / rr, Tr / T)).imag / 1e-30)
        return np.array(out) + math.log(rho * R * T)

    def density(self, T, p, x, rho):
        """The density at T and p next to a guess"""
        for _ in range(60):
            q = self.pressure(T, rho, x)
            slope = (self.pressure(T, rho * (1 + 1e-6), x) - q) / (rho * 1e-6)
            if slope <= 0: return None
            step = max(-0.2 * rho, min(0.2 * rho, (p - q) / slope))
            rho += step
            if abs(step) < 1e-12 * rho: return rho
        return None

    def boundary(self, T, x, dew, p, w, rl, rv):
        """The bubble (or dew) pressure of the composition x; w is that of the other phase. Starts from a solution nearby."""
        for _ in range(300):
            liquid, vapour = (w, x) if dew else (x, w)
            rl, rv = self.density(T, p, liquid, rl), self.density(T, p, vapour, rv)
            if rl is None or rv is None or rl < rv * 1.05: return None
            K = np.exp(self.lnphi_rho(T, rl, liquid) - self.lnphi_rho(T, rv, vapour))
            new = x / K if dew else x * K
            s = new.sum()
            p2 = p / s if dew else p * s
            new = new / s
            error = abs(p2 / p - 1) + np.abs(new - w).max()
            p, w = p2, new
            if error < 1e-9: return p, w, rl, rv
        return None


def ancillary(a, T):
    th = max(0.0, 1 - T / a["T_r"]); s = sum(n * th ** t for n, t in zip(a["n"], a["t"]))
    if a["type"] == "rhoLnoexp": return a["reducing_value"] * (1 + s)
    return a["reducing_value"] * math.exp(a["T_r"] / T * s if a["using_tau_r"] else s)


def envelope(mix, x, T0):
    """Bubble and dew points from T0 up to where the two phases become alike"""
    out = {}
    for dew in (False, True):
        T, dT, rows, state = T0, 4.0, [], None
        while dT > 0.02:
            if state is None:
                ps = np.array([ancillary(f["ancillaries"].get("pL", f["ancillaries"].get("pS")), min(T, 0.98 * f["critical"]["T"])) for f in mix.f])
                p = 1 / np.sum(x / ps) if dew else np.sum(x * ps)
                w = x * p / ps if dew else x * ps / p
                w = w / w.sum()
                rl = 1 / np.sum(x / np.array([ancillary(f["ancillaries"]["rhoL"], min(T, 0.95 * f["critical"]["T"])) for f in mix.f]))
                guess = (p, w, rl, p / (R * T))
            elif len(rows) < 2: guess = state
            else:                                            # extrapolate ln p, the densities and the composition in 1/T
                (T1, a), (T2, b) = rows[-2], rows[-1]
                z = (1 / T - 1 / T2) / (1 / T2 - 1 / T1)
                e = lambda u, v: v * (v / u) ** z
                w = np.abs(b[1] * (b[1] / a[1]) ** z)
                guess = (e(a[0], b[0]), w / w.sum(), e(a[2], b[2]), e(a[3], b[3]))
            s = mix.boundary(T, x, dew, *guess)
            if s is None or (rows and not 0 < s[0] / rows[-1][1][0] < 3):
                if state is None: raise ValueError(f"no phase boundary at {T} K")
                T -= dT; dT /= 2; T += dT
                continue
            state = s; rows.append((T, s)); T += dT
        out[dew] = rows
    return out


def fit(theta, y, powers, weight=None):
    A = np.stack([theta ** t for t in powers], axis=-1)
    w = np.ones(len(y)) if weight is None else weight
    c, *_ = np.linalg.lstsq(A * w[:, None], y * w, rcond=None)
    return c, A @ c


def scaled(alpha0, s, shift, x, Tr):
    """The ideal part of a component at tau_i = s tau, times x"""
    out = []
    for e in alpha0:
        e = json.loads(json.dumps(e)); kind = e["type"].replace("IdealGasHelmholtz", "")
        if kind in ("Lead", "EnthalpyEntropyOffset"): e["a1"] *= x; e["a2"] *= x * s
        elif kind == "LogTau": shift += e["a"] * math.log(s); e["a"] *= x
        elif kind == "Power": e["n"] = [x * n * s ** t for n, t in zip(e["n"], e["t"])]
        elif kind == "PlanckEinstein": e["n"] = [x * n for n in e["n"]]; e["t"] = [t * s for t in e["t"]]
        elif kind == "PlanckEinsteinGeneralized": e["n"] = [x * n for n in e["n"]]; e["t"] = [t * s for t in e["t"]]
        elif kind == "PlanckEinsteinFunctionT": e["n"] = [x * n for n in e["n"]]; e["Tcrit"] = Tr
        elif kind == "CP0Constant": e["cp_over_R"] *= x; e["Tc"] = Tr
        elif kind in ("CP0PolyT", "CP0AlyLee"):
            if kind == "CP0PolyT": e["c"] = [x * c for c in e["c"]]
            else: e["c"] = [x * e["c"][0], x * e["c"][1], e["c"][2], x * e["c"][3], e["c"][4]]
            e["Tc"] = Tr
        else: raise ValueError(kind)
        out.append(e)
    out.append({"type": "IdealGasHelmholtzEnthalpyEntropyOffset", "a1": x * shift, "a2": 0.0})
    return out


def build(item):
    name, mass = item
    names = list(mass)
    mix = Mixture(names)
    M = np.array([f["M"] for f in mix.f]); w = np.array([mass[n] for n in names]) / sum(mass.values())
    x = w / M; x = x / x.sum()
    Mm = float(np.sum(x * M)); Tr, rr = map(float, mix.reducing(x))
    T0 = max(max(f["Ttriple"] for f in mix.f) + 1, 0.5 * Tr)
    env = envelope(mix, x, T0)
    # The critical point: both curves end close to it. Their densities meet there; rectilinear diameter and (Tc - T)^0.35.
    ends = []
    for dew in (False, True):
        r = env[dew]
        T = np.array([a for a, _ in r]); own = np.array([s[3] if dew else s[2] for _, s in r]); p = np.array([s[0] for _, s in r])
        ends.append((T, own, p))
    top = min(ends[0][0][-1], ends[1][0][-1])
    best = None
    for Tc in np.arange(top + 0.02, top + 12, 0.02):
        miss = 0
        guess = []
        for T, own, p in ends:
            k = (T > 0.9 * Tc) & (T < 0.997 * Tc)
            th = 1 - T[k] / Tc
            A = np.stack([np.ones(k.sum()), th ** 0.35, th, th ** 1.35], axis=-1)
            c, res, *_ = np.linalg.lstsq(A, own[k], rcond=None)
            miss += np.sum((A @ c - own[k]) ** 2); guess.append(c[0])
        miss = miss / rr ** 2 + ((guess[0] - guess[1]) / rr) ** 2
        if best is None or miss < best[0]: best = (miss, Tc, (guess[0] + guess[1]) / 2)
    Tc, rhoc = float(best[1]), float(best[2])
    # ln p against 1/T is nearly straight, so both pressures extrapolate well; the mean of the two is the critical pressure
    ex = []
    for T, own, p in ends:
        k = slice(-8, None); c = np.polyfit(1 / T[k], np.log(p[k]), 2); ex.append(math.exp(np.polyval(c, 1 / Tc)))
    pc = float(np.mean(ex))
    ends = [tuple(v[q[0] < 0.9995 * Tc] for v in q) for q in ends]
    anc = {}
    dev = {}
    for key, (T, own, p) in (("pL", ends[0]), ("pV", ends[1])):
        th = 1 - T / Tc
        c, _ = fit(th, np.log(p / pc) * T / Tc, PRESSURE_POWERS)
        anc[key] = {"type": key, "n": c.tolist(), "t": PRESSURE_POWERS, "reducing_value": pc, "T_r": Tc, "using_tau_r": True, "Tmin": float(T[0]), "Tmax": Tc}
        dev[key] = float(max(abs(ancillary(anc[key], t) / q - 1) for t, q in zip(T, p)))
    T, own, _ = ends[0]; th = 1 - T / Tc; e = [0.35, 0.7, 1.1, 1.6, 2.4]
    c, _ = fit(th, own / rhoc - 1, e); anc["rhoL"] = {"type": "rhoLnoexp", "n": c.tolist(), "t": e, "reducing_value": rhoc, "T_r": Tc, "using_tau_r": False}
    T, own, _ = ends[1]; th = 1 - T / Tc; e = [0.35, 0.7, 1.3, 2.4, 4.5, 8]
    c, _ = fit(th, np.log(own / rhoc), e); anc["rhoV"] = {"type": "rhoV", "n": c.tolist(), "t": e, "reducing_value": rhoc, "T_r": Tc, "using_tau_r": False}
    if all("surface_tension" in f["ancillaries"] for f in mix.f):
        a, n = [], []
        for xi, f in zip(x, mix.f):
            a += [xi * v for v in f["ancillaries"]["surface_tension"]["a"]]; n += f["ancillaries"]["surface_tension"]["n"]
        anc["surface_tension"] = {"Tc": Tc, "a": a, "n": n}

    alphar = []
    for xi, f in zip(x, mix.f):
        for e in f["alphar"]:
            e = json.loads(json.dumps(e)); e["n"] = [float(xi) * v for v in e["n"]]; alphar.append(e)
    for i, j, F, *_, fn in mix.pairs:
        if fn and F:
            n, t, d, l = DEPARTURE[fn]
            alphar.append({"type": "ResidualHelmholtzPower", "n": [float(x[i] * x[j] * F) * v for v in n], "t": t, "d": d, "l": l})
    alpha0 = []
    for xi, f in zip(map(float, x), mix.f):
        alpha0 += scaled(f["alpha0"], f["reducing"]["T"] / Tr, math.log(rr / f["reducing"]["rhomolar"]) + math.log(xi), xi, Tr)
    p07 = math.sqrt(ancillary(anc["pL"], 0.7 * Tc) * ancillary(anc["pV"], 0.7 * Tc))
    fluid = {
        "name": name, "aliases": [], "cas": name + ".mix", "M": Mm, "R": R, "Tmax": min(f["Tmax"] for f in mix.f), "pmax": min(f["pmax"] for f in mix.f),
        "Ttriple": float(ends[0][0][0]), "acentric": -math.log10(p07 / pc) - 1, "pseudo_pure": True,
        "composition": {f["name"]: [float(a), float(b)] for f, a, b in zip(mix.f, x, w)},
        "reducing": {"T": Tr, "rhomolar": rr, "p": pc}, "critical": {"T": Tc, "p": pc, "rhomolar": rhoc},
        "alpha0": alpha0, "alphar": alphar, "ancillaries": anc,
        "viscosity": {"type": "mixture", "estimated": True}, "conductivity": {"type": "mixture", "estimated": True}}
    nb = [float(np.interp(math.log(101325), np.log(q[2]), q[0])) for q in ends]
    at = lambda t: tuple(float(np.exp(np.interp(-1 / t, -1 / q[0], np.log(q[2])))) / 1000 for q in ends)
    note = f"{name:6} M={Mm * 1000:7.3f}  Tc={Tc:7.2f} K  pc={pc / 1e6:.3f} MPa  bubble/dew at 1 atm {nb[0] - 273.15:7.2f} {nb[1] - 273.15:7.2f} C  p(25 C)=" + (
        "%.1f/%.1f kPa" % at(298.15) if Tc > 300 else "-") + f"  fit {dev['pL'] * 100:.3f}/{dev['pV'] * 100:.3f} %  ends {ends[0][0][-1]:.1f} {ends[1][0][-1]:.1f}"
    return fluid, note


if __name__ == "__main__":
    os.environ["OPENBLAS_NUM_THREADS"] = "1"
    with ProcessPoolExecutor(4) as pool:
        done = list(pool.map(build, [b for b in BLENDS.items() if not sys.argv[2:] or b[0] in sys.argv[2:]]))
    for _, note in done: print(note)
    data = {"source": "Computed by tools/build_refrigerant_blends.py from CoolProp's component equations and binary parameters (MIT licence)",
            "fluids": [f for f, _ in done if f["name"] not in CHECK_ONLY]}
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(RESOURCES, "refrigerant_blends.json.gz")
    with open(out, "wb") as raw, gzip.GzipFile(fileobj=raw, mode="wb", mtime=0, filename="") as g:
        g.write(json.dumps(data, separators=(",", ":")).encode())
