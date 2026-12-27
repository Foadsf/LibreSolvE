#!/usr/bin/env python3
"""Writes LibreSolvE.Core/Resources/incompressible_fluids.json.gz from CoolProp's incompressible fluids (MIT licence).

    python tools/build_incompressible_library.py

Density, heat capacity and conductivity are refitted as polynomials, viscosity as the exponential of one, in scaled temperature
u = (2T - Tmax - Tmin)/(Tmax - Tmin) and, for solutions, scaled concentration. The largest relative error of each fit is stored.
"""
import gzip, json, pathlib, sys
import numpy as np
import CoolProp.CoolProp as CP

ROOT = pathlib.Path(__file__).resolve().parent.parent
SKIP = ("Example", "Food")
P = 5e6


def value(output, T, name):
    try:
        v = CP.PropsSI(output, "T", T, "P", P, name)
    except ValueError:
        return np.nan
    return v if np.isfinite(v) and v > 0 else np.nan


def fit(points, values, degrees, log):
    ok = np.isfinite(values)
    if ok.sum() < 12:
        return None
    y = np.log(values[ok]) if log else values[ok]
    best = None
    for dx, dt in degrees:
        terms = [(i, j) for i in range(dx + 1) for j in range(dt + 1) if dx == 0 or i + j <= max(dx, dt)]
        if len(terms) * 2 > ok.sum():
            continue
        A = np.array([[x**i * u**j for i, j in terms] for x, u in points[ok]])
        c, *_ = np.linalg.lstsq(A, y, rcond=None)
        model = A @ c
        error = float(np.max(np.abs((np.exp(model) if log else model) / values[ok] - 1)))
        if best is None or error < 0.5 * best["error"]:
            best = {"terms": [[i, j, float(f"{v:.10g}")] for (i, j), v in zip(terms, c)], "error": float(f"{error:.2g}")}
        if best["error"] < 2e-6:
            break
    return best


def main():
    fluids = {}
    pure = [n for n in CP.get_global_param_string("incompressible_list_pure").split(",")]
    solutions = [n for n in CP.get_global_param_string("incompressible_list_solution").split(",")]
    for name in pure + solutions:
        if name.startswith(SKIP) or name in ("Air", "Water", "NBS"):
            continue
        solution = name in solutions
        base = f"INCOMP::{name}"
        xs = [0.0]
        try:
            if solution:
                probe = [x for x in np.linspace(0, 1, 101) if any(np.isfinite(value("D", T, f"{base}[{x:.4f}]")) for T in (273.15, 293.15, 313.15))]
                xs = list(np.linspace(min(probe), max(probe), 21))
            label = lambda x: f"{base}[{x:.6f}]" if solution else base
            tmin = min(CP.PropsSI("TMIN", label(x)) for x in xs)
            tmax = max(CP.PropsSI("TMAX", label(x)) for x in xs)
        except (ValueError, TypeError):
            print("skipped", name, file=sys.stderr)
            continue
        ts = np.linspace(tmin, tmax, 25)
        x0, x1 = min(xs), max(xs)
        scale = lambda x: (2 * x - x1 - x0) / (x1 - x0) if solution else 0.0
        points = np.array([[scale(x), (2 * T - tmax - tmin) / (tmax - tmin)] for x in xs for T in ts])
        record = {"solution": solution, "tmin": round(tmin, 4), "tmax": round(tmax, 4), "xmin": round(x0, 6), "xmax": round(x1, 6)}
        degrees = [(5, 3), (6, 4), (6, 6)] if solution else [(0, d) for d in range(1, 11)]
        for key, output, log in (("rho", "D", False), ("cp", "C", False), ("k", "L", False), ("mu", "V", True)):
            values = np.array([value(output, T, label(x)) for x in xs for T in ts])
            result = fit(points, values, degrees, log)
            if result and result["error"] < 0.02:
                record[key] = result
        if solution:
            freezing = np.array([value("T_FREEZE", 300.0, label(x)) for x in xs])
            result = fit(np.array([[0.0, scale(x)] for x in xs]), freezing, [(0, d) for d in range(1, 9)], False)
            if result and result["error"] < 0.001:
                record["tf"] = result
        if name == "LiBr":
            record.pop("mu", None)      # CoolProp has only a placeholder
        if "rho" in record and "cp" in record:
            fluids[name] = record
    out = ROOT / "LibreSolvE.Core/Resources/incompressible_fluids.json.gz"
    data = {"source": f"CoolProp {CP.get_global_param_string('version')}, incompressible fluids (MIT licence)", "fluids": fluids}
    out.write_bytes(gzip.compress(json.dumps(data, separators=(",", ":")).encode(), mtime=0))
    print(len(fluids), "fluids,", out.stat().st_size, "bytes")
    for n, r in fluids.items():
        print(n, r["tmin"], r["tmax"], r["xmin"], r["xmax"], {k: r[k]["error"] for k in ("rho", "cp", "k", "mu", "tf") if k in r})


if __name__ == "__main__":
    main()
