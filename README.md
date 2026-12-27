# LibreSolvE

[![License: LGPL v3](https://img.shields.io/badge/License-LGPL_v3-blue.svg)](https://www.gnu.org/licenses/lgpl-3.0)
[![Version](https://img.shields.io/badge/Version-2.3.0-0ea5e9.svg)](https://github.com/Foadsf/LibreSolvE/releases)

**LibreSolvE** is a Free, Libre, and Open Source (FLOSS) Engineering Equation Solver: a strict, canonical superset of F-Chart's **Engineering Equation Solver (EES)** specification with **CLI (`lse`)**, **Terminal Workbench (`lse-tui`)**, and **Desktop Studio GUI (`lse-gui`)**, shipped as **monolithic portable single-file executables** (no installation, no unpacking, no runtime dependencies).

## Key Capabilities (EES Parity & Beyond)

- **Native F-Chart Binary `.EES` & Compressed `.EEZ` Support (Read, Run, Decode Variable Info & Lossless Modify)**:
  - Directly opens, solves, modifies, and losslessly saves real F-Chart binary `.EES` (both v10/v11 CP1252 and v12+ RTF Equations Window) and compressed `.EEZ` (PKZIP) files in CLI (`lse`, `extract-ees`, `patch-ees`, `export-ees`, `serve`), TUI (`lse-tui`), and GUI (`lse-gui`), decoding 338-byte binary Variable Info records (Guesses, Lower/Upper Bounds, Display Units) and preserving original 16-byte F-Chart version headers, metadata comments, and binary workspace tails (tables/plots/diagrams) byte-for-byte
  - Full real-EES directives & language parity: `$If`/`$IfNot`/`$Else`/`$EndIf`, `$Load NASA` / `CALL nasa`, `$Common` & string parameters (`S$`) inside `FUNCTION`/`PROCEDURE`, `$VarInfo` array ranges, `$AutoSetUnits`, built-in `#` physical constants (`Po#`, `g#`, `R#`, ...), real EES identifiers (`Area\Vol`, `h&g`, `g|o_CO2`, `DELTAG|o_1`), trailing-dot floats, compound parenthesized `Convert((ft^3/lb_m)*(psia), Btu/lb_m)`, binary absorption mixtures (`NH3H2O` Patek-Klomfar + `LiBrH2O` ASHRAE + `MassFraction`), array literal list assignments `X[1..N] = [v1, ...]`, and full string functions (`Concat$`, `SubString$`, `UpperCase$`, `LowerCase$`, `StringLen`, `StringPos`, `StringVal`)
- **Canonical EES Grammar (`GRAMMAR.ebnf` + ANTLR4)**:
  - Nested `{ ... }` and `" ... "` comments (`//` and `/* */` strictly rejected per EES Manual Ch. 1 Rule 3)
  - Scope-dependent `=` (simultaneous equations at main scope & `SUBPROGRAM`/`MODULE`) vs `:=` (sequential inside `FUNCTION`/`PROCEDURE`)
  - Context-disambiguated inline `[unit]` annotations (`T = 50 [C]`, `U = 60 [W/m^2-K]`) coexisting cleanly with multi-dimensional arrays (`T[i]`, `Y[i,j]`) and ranges (`T[1..N]`)
  - Newline statement termination (`NL_SEMI`) plus `&` line continuation
  - Full control flow: `DUPLICATE i=1,N ... END`, `FUNCTION`, `PROCEDURE`, `SUBPROGRAM`, `MODULE`, `CALL`, `IF-THEN-ELSE-ENDIF`, `REPEAT-UNTIL`, `GOTO`, `CALL ERROR`, `SUM`, `PRODUCT`
  - Bidirectional superset extensions strictly inside EES comments: `{$PLOT}`, `{$PROPPLOT}`, `{$PDE}`, `{$BC}`, `{$IC}`, `{$BUCKINGHAM}`/`{$PI}`, `{$UNITS auto}`, `{$GUESS}`, `{$BOUNDS}`, `{$PARAMETRIC}`, `{$SOLVER}`
- **High-Performance Sparse & Nonlinear PDE Engine**:
  - Maximum cardinality bipartite matching + **Tarjan's Strongly Connected Components (SCC)** block-triangular decomposition
  - Structural-sparsity Jacobian + **Reverse Cuthill-McKee (RCM) Banded LU** + BiCGSTAB/MILU0 for large sparse blocks (450+ coupled nonlinear unknowns solved in milliseconds)
  - Canonical 1D & 2D Nonlinear PDE systems via Method of Lines (`{$PDE}`, `{$BC}`, `{$IC}`, `PD`, `LAP`, `DIV`, `DIV_GRAD`, `PD_UPWIND`) with **L-stable variable-step Implicit BDF1/BDF2** and automatic RK45-to-BDF2 stiffness handoff
  - Coupled Multi-Variable ODE / DAE Integrator (`Integral`, `$IntegralAutoStep`, `$IntegralTable`, `IntegralValue`)
- **Exact Rational Dimensions, Auto-Units & Buckingham Pi Theorem**:
  - Exact rational exponents (`ExactRational`) over the 7 SI base dimensions, bidirectional forward/backward unit inference, fractional powers, transcendental argument checking, scale-factor vs dimension diagnostics
  - Automatic coherent-SI conversion mode (`{$UNITS auto}`, `$AutoUnits`, `--auto-units`)
  - Exact **Buckingham Pi Theorem** engine (`{$BUCKINGHAM}`/`{$PI}` and `lse pi`) using Gauss-Jordan RREF over Q with automatic recognition of 18+ canonical dimensionless groups (Re, Pr, Nu, Fr, We, Ma, St, Bi, Fo, Gr, Ra, Eu, Pe, etc.)
- **Complete Pure-Managed Thermophysical Properties (Zero Native DLLs)**:
  - **70+ substances**: IAPWS-IF97 Water/Steam, 28 Real Fluids & Refrigerants (HFC/HFO/HC/ORC/Cryogenic), 19 JANAF Combustion Gases with exact enthalpy of formation / HHV / LHV, ASHRAE `AirH2O` Psychrometrics (with inverse pairs), 12 temperature-dependent Oils/Brines/Molten Salts, and 17 Engineering Solids
  - **50 EES property functions** across all 18 EES state input pairs, including `Exergy`, `GibbsFreeEnergy`, `HelmholtzFreeEnergy`, `Fugacity`, `JouleThomson`, `VolExpCoef`, `IsothermalCompress`, `SurfaceTension`, `Phase$`, `Specheat`, and `$UnitSystem molar` basis
  - Native **Thermodynamic Property Plots** (`{$PROPPLOT T-s|P-h|h-s|P-v|Psychrometric}`) with saturation vapor domes, isobars/isotherms, and numbered cycle state overlays, plus `lse prop` and categorized `lse info fluids`
- **Built-In Heat Transfer, Fluid Mechanics, Gas Dynamics & Complex Libraries**:
  - Colebrook-White `Moody_f`, `Nu_Pipe_DittusBoelter`, `Nu_Pipe_Gnielinski`, `Nu_FlatPlate`, `Nu_Cylinder`, `Nu_Sphere`, `LMTD`, `HX_Effectiveness_{CounterFlow,ParallelFlow,ShellTube,CrossFlow}`, `ViewFactor_ParallelPlates`, `Blackbody_Fraction`
  - Compressible gas dynamics (`Isentropic_{T,P,Rho,Area}_ratio`, `NormalShock_{M2,P,T,P0}_ratio`, `PrandtlMeyer`) and Complex/Phasor algebra (`Cmplx_{Mag,Angle,Real,Imag,MulRe,MulIm,DivRe,DivIm}`)
- **Engineering Analysis, Reports & Migration**:
  - Multi-variable N-D bounded Nelder-Mead Optimization (`--maximize` / `--minimize`), 1D & 2D Parametric Sweeps, Curve Fitting (`lse fit` for linear, poly2..5, exp, power, log with R^2/RMSE), RSS Uncertainty Propagation, Lookup Tables, Unicode Formatted Equations, Self-Contained HTML Engineering Reports with embedded SVG plots (`--report`) & LaTeX export, and canonical `lse import-ris` converter for `Foadsf/engineeringsuite` `.ris` files
- **Studio GUI (`lse-gui`) & Terminal Workbench (`lse-tui`)**:
  - Desktop Studio GUI with clean Light-default Alabaster theme (optional Dark toggle), collapsible searchable examples sidebar, scroll-synchronized line-numbered editor with `+ Insert` flyout, interactive **Variable Info** grid (Guess / Lower / Upper / Units + `Update Guesses`), editable **Lookup Tables** workbench (CSV import + live `Lookup`/`Interpolate`), Auto-SI toggle, 1-click HTML Report export, ScottPlot 5 1D/2D heatmaps & vapor domes, and streamlined 5-tab workbench (`Solution`, `Plots`, `Math`, `Analyze`, `Thermo & Pi`)
  - Interactive Terminal Workbench (`lse-tui`) with Unicode Braille 1D/PDE plots, `F6` Fluid Property Lookup dialog, and `F9` Buckingham Pi Analyzer dialog

## Portable Monolithic Executables

Download directly from [GitHub Releases](https://github.com/Foadsf/LibreSolvE/releases): **no installer, no archive extraction, no .NET runtime needed**:

| Platform | CLI (`lse`) | TUI (`lse-tui`) | Desktop Studio GUI (`lse-gui`) |
|---|---|---|---|
| Windows x64 | `lse-win-x64.exe` | `lse-tui-win-x64.exe` | `lse-gui-win-x64.exe` |
| Windows ARM64 | `lse-win-arm64.exe` | `lse-tui-win-arm64.exe` | `lse-gui-win-arm64.exe` |
| Linux x64 (glibc) | `lse-linux-x64` | `lse-tui-linux-x64` | `lse-gui-linux-x64` |
| Linux ARM64 (glibc) | `lse-linux-arm64` | `lse-tui-linux-arm64` | `lse-gui-linux-arm64` |
| Linux x64 (musl/Alpine) | `lse-linux-musl-x64` | `lse-tui-linux-musl-x64` | - |
| Linux ARM64 (musl) | `lse-linux-musl-arm64` | `lse-tui-linux-musl-arm64` | - |
| macOS Intel (x64) | `lse-osx-x64` | `lse-tui-osx-x64` | `lse-gui-osx-x64` |
| macOS Apple Silicon (arm64) | `lse-osx-arm64` | `lse-tui-osx-arm64` | `lse-gui-osx-arm64` |

## Quick Start

```bash
# Natively run, extract, or losslessly modify real F-Chart binary .EES and .EEZ files
lse rankine.ees --set "P[2]=60"
lse extract-ees rankine.ees -o rankine_plain.ees
lse patch-ees rankine.ees rankine_plain.ees -o rankine_modified.ees
lse export-ees examples/025_RankineCycle_Steam_IAPWS97.lse -o rankine.eez

# Solve a Vapor Compression Cycle with P-h vapor dome & export standalone HTML report
lse examples/037_VaporCompressionCycle_R134a_PhDiagram.lse --blocks --report vcr_report.html

# Query any of 70+ thermodynamic substances from the CLI
lse prop Water T=500 P=8000

# Perform exact Buckingham Pi dimensional analysis
lse pi "DeltaP[Pa], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], L[m]"

# Fit an engineering correlation curve with R^2 and RMSE
lse fit "1,2,3,4,5" "2.1,5.9,11.8,20.2,30.1" --model poly2

# Multi-variable N-D optimization
lse model.lse --maximize "eta:P_boiler=2000..15000,T_superheat=350..600"

# Solve a 2D coupled nonlinear elliptic PDE (450 unknowns, RCM Banded LU)
lse examples/033_Coupled2DNonlinearEllipticPDE.lse --blocks

# Launch the interactive Terminal Workbench (Unicode Braille plots, F6 Thermo, F9 Pi)
lse-tui examples/031_BurgersNonlinearPDE_ColeHopf.lse

# Launch the Desktop Studio GUI (Fluent Studio, ScottPlot 5, Thermo/Pi tab)
lse-gui examples/037_VaporCompressionCycle_R134a_PhDiagram.lse
```

## Documentation

- [`GRAMMAR.ebnf`](GRAMMAR.ebnf): Formal ISO/IEC 14977 EBNF grammar specification
- [`COMPATIBILITY.md`](COMPATIBILITY.md): Normative bidirectional EES compatibility contract
- [`SYNTAX_AUDIT.md`](SYNTAX_AUDIT.md): Canonical audit of deviations across real EES, LibreSolvE, and EngineeringSuite

## License

GNU Lesser General Public License v3.0 ([`LICENSE`](LICENSE)).
