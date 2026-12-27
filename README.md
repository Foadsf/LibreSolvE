# LibreSolvE

[![License: LGPL v3](https://img.shields.io/badge/License-LGPL_v3-blue.svg)](https://www.gnu.org/licenses/lgpl-3.0)
[![Version](https://img.shields.io/badge/Version-1.0.0-0ea5e9.svg)](https://github.com/Foadsf/LibreSolvE/releases)

**LibreSolvE** is a Free, Libre, and Open Source (FLOSS) Engineering Equation Solver — a strict, canonical superset of F-Chart's **Engineering Equation Solver (EES)** specification with **CLI (`lse`)**, **Terminal Workbench (`lse-tui`)**, and **Desktop Studio GUI (`lse-gui`)**, shipped as **monolithic portable single-file executables** (no installation, no unpacking, no runtime dependencies).

## Key Capabilities (EES Parity & Beyond)

- **Canonical EES Grammar (`GRAMMAR.ebnf` + ANTLR4)**:
  - Nested `{ ... }` and `" ... "` comments (`//` and `/* */` strictly rejected per EES Manual Ch. 1 Rule 3)
  - Scope-dependent `=` (simultaneous equations at main scope & `SUBPROGRAM`/`MODULE`) vs `:=` (sequential inside `FUNCTION`/`PROCEDURE`)
  - Context-disambiguated inline `[unit]` annotations (`T = 50 [C]`, `U = 60 [W/m^2-K]`) coexisting cleanly with multi-dimensional arrays (`T[i]`, `Y[i,j]`) and ranges (`T[1..N]`)
  - Full control flow: `DUPLICATE i=1,N ... END`, `FUNCTION`, `PROCEDURE`, `SUBPROGRAM`, `MODULE`, `CALL`, `IF-THEN-ELSE-ENDIF`, `REPEAT-UNTIL`, `GOTO`, `CALL ERROR`, `SUM`, `PRODUCT`
  - Bidirectional superset extensions strictly inside EES comments: `{$PLOT ...}`, `{$GUESS ...}`, `{$BOUNDS ...}`, `{$PARAMETRIC ...}`, `{$SOLVER ...}`
- **High-Performance Structural Solver**:
  - Maximum cardinality bipartite matching + **Tarjan's Strongly Connected Components (SCC)** block-triangular decomposition
  - Direct O(1) explicit blocks, 1D hybrid Newton-Secant, and coupled Damped Newton-Raphson + Levenberg-Marquardt (plus optional Nelder-Mead)
  - Full per-block & per-equation residual diagnostics
- **Coupled Multi-Variable ODE / DAE Integrator**:
  - `y = y0 + Integral(dy_dt, t, t0, t1 [, step])` with classic RK4 (fixed step) and **Dormand-Prince RK45** (adaptive step honoring `$IntegralAutoStep`)
  - `$IntegralTable` with variable-named or numeric output step interpolation and `IntegralValue(t, 'Var')`
- **Pure-Managed Thermophysical Properties (Zero Native DLLs)**:
  - **IAPWS-IF97** Water/Steam (`Water`, `Steam`, `Steam_IAPWS`)
  - **Refrigerants & Real Fluids** (`R134a`, `R410a`, `R22`, `R32`, `Propane`, `Butane`, `Ammonia`, `CO2`)
  - **Ideal Gases** (`Air`, `N2`, `O2`, `H2`, `He`, `Ar`, `CH4`, `CO`), **Psychrometrics** (`AirH2O`), and **Solids/Liquids** (`Copper`, `Aluminum`, `Steel`, `Silicon`, `Mercury`, `EngineOil`)
  - Canonical EES named keyword calls: `Enthalpy(Water, T=500, P=8000)`, `Volume(R134a, T=50, P=700)`, `HumRat(AirH2O, T=25, P=101.325, R=0.5)`
- **Static Dimensional Analysis & Units Engine**:
  - 7-component SI dimensional algebra, exact 1-based line-numbered mismatch reporting (`UnitChecker`), quoted & unquoted `CONVERT(ft^2/s^2, Btu/lbm)`, `CONVERTTEMP`, `$UnitSystem` (including `Deg`/`Rad` trig modes)
- **Engineering Analysis & Migration**:
  - Parametric Table sweeps, Lookup Table interpolation (`LOOKUP`, `INTERPOLATE`, `INTERPOLATE1`, `INTERPOLATE2`, `DIFFERENTIATE`), RSS Uncertainty Propagation, 1D Min/Max Optimization, Unicode Formatted Equations, and canonical `lse import-ris` converter for `Foadsf/engineeringsuite` `.ris` files!

## Portable Monolithic Executables

Download directly from [GitHub Releases](https://github.com/Foadsf/LibreSolvE/releases) — **no installer, no archive extraction, no .NET runtime needed**:

| Platform | CLI (`lse`) | TUI (`lse-tui`) | Desktop Studio GUI (`lse-gui`) |
|---|---|---|---|
| Windows x64 | `lse-win-x64.exe` | `lse-tui-win-x64.exe` | `lse-gui-win-x64.exe` |
| Windows ARM64 | `lse-win-arm64.exe` | `lse-tui-win-arm64.exe` | `lse-gui-win-arm64.exe` |
| Linux x64 (glibc) | `lse-linux-x64` | `lse-tui-linux-x64` | `lse-gui-linux-x64` |
| Linux ARM64 (glibc) | `lse-linux-arm64` | `lse-tui-linux-arm64` | `lse-gui-linux-arm64` |
| Linux x64 (musl/Alpine) | `lse-linux-musl-x64` | `lse-tui-linux-musl-x64` | — |
| Linux ARM64 (musl) | `lse-linux-musl-arm64` | `lse-tui-linux-musl-arm64` | — |
| macOS Intel (x64) | `lse-osx-x64` | `lse-tui-osx-x64` | `lse-gui-osx-x64` |
| macOS Apple Silicon (arm64) | `lse-osx-arm64` | `lse-tui-osx-arm64` | `lse-gui-osx-arm64` |

## Quick Start

```bash
# Solve an EES / LibreSolvE model with Tarjan block diagnostics & formatted equations
lse examples/025_RankineCycle_Steam_IAPWS97.lse --blocks --formatted

# Run a 13-point parametric sweep and export CSV
lse examples/025_RankineCycle_Steam_IAPWS97.lse --parametric "P_boiler=2000..14000:13" --export-csv rankine.csv

# Convert an EngineeringSuite (.ris) file canonically to EES (.lse)
lse import-ris model.ris -o model.lse

# Launch the interactive Terminal Workbench (with Unicode Braille plotting!)
lse-tui examples/016_LorenzAttractor.lse

# Launch the Desktop Studio GUI (Dark/Light Fluent Studio + ScottPlot 5)
lse-gui examples/025_RankineCycle_Steam_IAPWS97.lse
```

## Documentation

- [`GRAMMAR.ebnf`](GRAMMAR.ebnf) — Formal ISO/IEC 14977 EBNF grammar specification
- [`COMPATIBILITY.md`](COMPATIBILITY.md) — Normative bidirectional EES compatibility contract
- [`SYNTAX_AUDIT.md`](SYNTAX_AUDIT.md) — Canonical audit of deviations across real EES, LibreSolvE, and EngineeringSuite

## License

GNU Lesser General Public License v3.0 ([`LICENSE`](LICENSE)).
