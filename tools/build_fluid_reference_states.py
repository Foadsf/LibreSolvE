#!/usr/bin/env python3
"""Write reference states computed by CoolProp itself, against which the tests check RealFluid.

    python tools/build_fluid_reference_states.py [output.tsv.gz]

Columns (SI, molar): kind fluid T p rho h s cp cv w viscosity conductivity; h and s use the published reference state.
Kinds: L and V are saturated liquid and vapour, S is a single-phase state. Unavailable values are nan.
"""
import gzip, math, sys
import CoolProp
from CoolProp import AbstractState
from CoolProp.CoolProp import FluidsList


def value(f):
    try:
        v = f()
        return v if math.isfinite(v) else math.nan
    except ValueError:
        return math.nan


def row(kind, name, st):
    vals = [st.T(), st.p(), st.rhomolar(), st.hmolar(), st.smolar()] + [
        value(f) for f in (st.cpmolar, st.cvmolar, st.speed_sound, st.viscosity, st.conductivity)]
    return "\t".join([kind, name] + [f"{v:.10g}" for v in vals])


def main(path):
    rows = []
    for name in sorted(FluidsList()):
        st = AbstractState("HEOS", name)
        Tt, Tc, pc, Tmax, pmax = st.Ttriple(), st.T_critical(), st.p_critical(), st.Tmax(), st.pmax()
        for x in (0.15, 0.5, 0.85, 0.97):
            for q, kind in ((0, "L"), (1, "V")):
                try:
                    st.update(CoolProp.QT_INPUTS, q, Tt + x * (Tc - Tt)); rows.append(row(kind, name, st))
                except ValueError:
                    pass
        for t, p in ((0.7, 0.01), (0.7, 3), (0.95, 0.2), (1.02, 1.5), (1.1, 0.5), (1.3, 4)):
            T, P = max(t * Tc, Tt * 1.02), min(p * pc, 0.9 * pmax)
            try:
                st.update(CoolProp.PT_INPUTS, P, min(T, Tmax)); rows.append(row("S", name, st))
            except ValueError:
                pass
    with open(path, "wb") as f, gzip.GzipFile(filename="", fileobj=f, mode="wb", mtime=0) as z:
        z.write(("\n".join(rows) + "\n").encode())
    print(len(rows), "states")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "LibreSolvE.Conformance/Data/coolprop_states.tsv.gz")
