# LibreSolvE

[![License: LGPL v3](https://img.shields.io/badge/License-LGPL_v3-blue.svg)](https://www.gnu.org/licenses/lgpl-3.0)
[![Version](https://img.shields.io/badge/Version-2.3.0-0ea5e9.svg)](https://github.com/Foadsf/LibreSolvE/releases)

**LibreSolvE** is a Free, Libre, and Open Source (FLOSS) Engineering Equation Solver: a strict, canonical superset of F-Chart's **Engineering Equation Solver (EES)** specification with **CLI (`lse`)**, **Terminal Workbench (`lse-tui`)**, and **Desktop Studio GUI (`lse-gui`)**, shipped as **monolithic portable single-file executables** (no installation, no unpacking, no runtime dependencies).

## Key Capabilities (EES Parity & Beyond)

- **Native F-Chart `.EES` Binary Support (Lossless Read, Run, Modify & Write)**:
  - Open, solve, edit, convert, and save native F-Chart `.EES` v8..v10.561+ binary files directly in `lse`, `lse-tui`, and `lse-gui` (`EesBinaryCodec`: CP1252/RTF equations, 6-byte UnitSystem, x87 80-bit `float80` Stop Criteria and 338-byte Variable Info records, with lossless preservation of original binary trailer sections on modify & re-save)
  - `lse convert-ees model.ees -o model.lse` and `lse export-ees model.lse -o model.ees`
- **Canonical EES Grammar (`GRAMMAR.ebnf` + ANTLR4) & Preprocessor**:
  - Nested `{ ... }` and `" ... "` comments (`//` and `/* */` strictly rejected per EES Manual Ch. 1 Rule 3)
  - Scope-dependent `=` (simultaneous equations at main scope & `SUBPROGRAM`/`MODULE`) vs `:=` (sequential inside `FUNCTION`/`PROCEDURE`)
  - Context-disambiguated inline `[unit]` annotations (`T = 50 [C]`, `U = 60 [W/m^2-K]`) coexisting cleanly with multi-dimensional arrays (`T[i]`, `Y[i,j]`), array slices (`X[1..n]`, `A[1..N,1..N]`), array literals (`C[1..3]=[10,20,30]`), and native EES identifier notation (`dy\dx`, `w`` `, `g|o`, `Flywheel.angle`, `h&g`)
  - Newline statement termination (`NL_SEMI`) plus `&` line continuation
  - Full control flow & compile-time directives: `DUPLICATE i=1,N ... END`, `FUNCTION`, `PROCEDURE`, `SUBPROGRAM`, `MODULE`, `CALL` (including string & array-range parameters), `IF-THEN-ELSEIF-ELSE-ENDIF`, `CASE ... :: ... ENDCASE`, `REPEAT-UNTIL`, `GOTO`, `PRINT`, `CALL ERROR`, `SUM`, `PRODUCT`, `$IF`/`$IFNOT`/`$ELSEIF`/`$ELSE`/`$ENDIF`, `$DoLast`/`$EndDoLast`, `$RunMacroAfter`/`$EndMacro`, `$Common`, `$Constant`, `$Reference`, and recursive `$Include` (text or binary `.EES`)
  - Bidirectional superset extensions strictly inside EES comments: `{$PLOT}`, `{$PROPPLOT}`, `{$PDE}`, `{$BC}`, `{$IC}`, `{$BUCKINGHAM}`/`{$PI}`, `{$UNITS auto}`, `{$GUESS}`, `{$BOUNDS}`, `{$PARAMETRIC}`, `{$SOLVER}`
- **High-Performance Sparse & Nonlinear PDE Engine**:
  - Maximum cardinality bipartite matching + **Tarjan's Strongly Connected Components (SCC)** block-triangular decomposition with block dependency DAG (`DependsOnBlocks`), condition-number monitoring (`ConditionLog10 > 12` warning), and automatic fallback retry
  - **Curtis-Powell-Reid graph-colored sparse Jacobian**, **Broyden rank-1 updates**, bounds-aware finite differences with zero-derivative step widening, dual residual/change stopping criterion, **Reverse Cuthill-McKee (RCM) Banded LU**, and BiCGSTAB/MILU0 (450+ coupled nonlinear unknowns solved in milliseconds)
  - Canonical 1D & 2D Nonlinear PDE systems via Method of Lines (`{$PDE}`, `{$BC}`, `{$IC}`, `PD`, `LAP`, `DIV`, `DIV_GRAD`, `PD_UPWIND`) with **L-stable variable-step Implicit BDF1/BDF2** and automatic RK45-to-BDF2 stiffness handoff
  - Coupled Multi-Variable ODE / DAE Integrator (`Integral`, `$IntegralAutoStep`, `$IntegralTable`, `IntegralValue`) supporting RK45, RK4, BDF2, and EES-faithful **Adaptive Trapezoidal + 4th-order Richardson extrapolation** (`--ode-method trap`)
- **Exact Rational Dimensions, Auto-Units & Buckingham Pi Theorem**:
  - Exact rational exponents (`ExactRational`) over the 7 SI base dimensions, bidirectional forward/backward unit inference, fractional powers, transcendental argument checking, scale-factor vs dimension diagnostics
  - Automatic coherent-SI conversion mode (`{$UNITS auto}`, `$AutoUnits`, `--auto-units`)
  - Exact **Buckingham Pi Theorem** engine (`{$BUCKINGHAM}`/`{$PI}` and `lse pi`) using Gauss-Jordan RREF over Q with automatic recognition of 18+ canonical dimensionless groups (Re, Pr, Nu, Fr, We, Ma, St, Bi, Fo, Gr, Ra, Eu, Pe, etc.)
- **Complete Pure-Managed Thermophysical, Materials & Constants Databases (Zero Native DLLs)**:
  - **130 substances**: IAPWS-IF97 Water/Steam, 28 Real Fluids & Refrigerants (HFC/HFO/HC/ORC/Cryogenic), 19 JANAF Combustion Gases with exact enthalpy of formation / HHV / LHV, ASHRAE `AirH2O` Psychrometrics (with inverse pairs), 36 temperature-dependent Thermal Oils (`Therminol`, `Dowtherm`, `Syltherm`, `Marlotherm`, `Paratherm`, `Fluorinert`), Aqueous Brines (`EG_30/50`, `PG_30/50`, `NaCl_20`, `LiBr_50`, `LiCl_30`, `CaCl2_20`, `MgCl2_20`, `K2CO3_30`, `EA_30`, `MA_30`, `GLYC_40`, `NH3W_20`) & Molten Salts (`SolarSalt`, `HITEC_Salt`, `FLiNaK`), and 38 Engineering Solids, Metals, Building Materials & Insulations
  - **53 unit-system-aware SI/Eng Built-In Constants** (`lse info constants`: `g#`, `gc#`, `g_c#`, `R#`, `NA#`, `F#`, `Po#`, `To#`, `T_zero#`, `Vo#`, `C1#`, `C2#`, `C3#`, `sigma#`, `h#`, `k#`, `C#`, `e#`, `G_sc#`, `h_fg_water#`, enthalpies of formation, etc.) and complete EES unit definitions (`Convert( , %)`, `inH2O`, `inHg`, `cfm`, `liter`, `Btu`, `therm`, `quad`, etc.)
  - **60+ EES property & string functions** across all 18 EES state input pairs plus EES Solid-Liquid property functions (`rho_`, `cp_`, `k_`, `mu_`, `alpha_`, `beta_`, `Pr_`, `v_`, `h_`, `s_`), `Exergy`, `Gibbs`/`GibbsFreeEnergy`, `HelmholtzFreeEnergy`, `Fugacity`, `JouleThomson`, `VolExpCoef`, `IsothermalCompress`, `SurfaceTension`, `NormalBoilingPt`, `FreezingPt`, `Phase$`, `FluidType$`, `LowerCase$`, `UpperCase$`, `Copy$`, `StringLen`, `StringPos`, `StringVal`, and `$UnitSystem molar` basis
  - Native **Thermodynamic Property Plots** (`{$PROPPLOT T-s|P-h|h-s|P-v|Psychrometric}`) with saturation vapor domes, isobars/isotherms, and numbered cycle state overlays, plus `lse prop` and categorized `lse info fluids|functions|constants`
- **Built-In Heat Transfer, Fluid Mechanics, Gas Dynamics & Complex Libraries**:
  - Colebrook-White `Moody_f` / `MoodyChart`, Crane TP-410 minor losses (`K_45deg_elbow`, `K_90deg_elbow`, `K_tee_line`, `K_tee_branch`, `K_gate_valve`), `Nu_Pipe_DittusBoelter`, `Nu_Pipe_Gnielinski`, `Nu_FlatPlate`, `Nu_Cylinder`, `Nu_Sphere`, `LMTD`, `HX_Effectiveness_{CounterFlow,ParallelFlow,ShellTube,CrossFlow}`, `ViewFactor_ParallelPlates`, `Blackbody` / `Blackbody_Fraction`
  - Compressible gas dynamics (`Isentropic_{T,P,Rho,Area}_ratio`, `NormalShock_{M2,P,T,P0}_ratio`, `PrandtlMeyer`) and Complex/Phasor algebra (`CIS`, `Cmplx_{Mag,Angle,Real,Imag,MulRe,MulIm,DivRe,DivIm}`)
- **Engineering Analysis, AST-Cached Performance, Reports & Migration**:
  - Parsed-AST caching (`LseEngine.Prepare` / `RunPrepared`) and multi-core parallel Parametric Sweeps (`Parallel.For` with warm-start continuation fallback)
  - All 6 EES `Minmaxu` optimization algorithms (`GoldenSection`, `Quadratic`/Brent, `Direct`, `NelderMead`, `VariableMetricBfgs`, `Genetic`) via `--maximize` / `--minimize` / `--opt-algo`, 1D & 2D Parametric Sweeps, Curve Fitting (`lse fit` for linear, poly2..5, exp, power, log with R^2/RMSE), RSS Uncertainty Propagation, Lookup Tables, Unicode Formatted Equations, Self-Contained HTML Engineering Reports with embedded SVG plots (`--report`) & LaTeX export, lossless native `.EES` import/export (`lse convert-ees` / `lse export-ees`), and `lse import-ris` for `.ris` files
- **EES-Familiar Studio GUI (`lse-gui`) & Terminal Workbench (`lse-tui`)**:
  - Desktop Studio GUI combining a classic EES menu bar (`File`, `Options`, `Calculate`, `Tables`, `Plots`, `Windows`) and full EES keyboard shortcuts (`F2` Solve, `F3` Parametric, `F4` Min/Max, `F6` Residuals/Blocks, `F7` Check Units, `F8` Variable Info, `F9` Solution, `F10` Formatted Equations, `F11` Arrays Table, `F12` Plots, `Ctrl+G` Update Guesses) with a clean Light/Dark Alabaster Studio layout, lossless native `.EES` Open/Edit/Save, searchable `fx Reference` across all 130 fluids, 53 constants & functions, `Calculator` scratchpad, and interactive ScottPlot 5 `Curve Fit` & 1D/2D/vapor-dome plots
  - Interactive Terminal Workbench (`lse-tui`) with native `.EES` loading, Unicode Braille 1D/PDE plots, `F6` Fluid Property Lookup dialog, and `F9` Buckingham Pi Analyzer dialog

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

# Solve a native binary F-Chart .EES file directly, or convert/export round-trip
lse BasicEqn.EES --blocks
lse convert-ees BasicEqn.EES -o BasicEqn.lse
lse export-ees BasicEqn.lse -o BasicEqn_out.ees

# Multi-variable N-D optimization with any of the 6 EES Minmaxu algorithms
lse model.lse --maximize "eta:P_boiler=2000..15000,T_superheat=350..600" --opt-algo direct

# Solve an ODE using EES-faithful Adaptive Trapezoidal-Richardson extrapolation
lse ode.lse --ode-method trap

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
