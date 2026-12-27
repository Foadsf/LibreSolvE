# LibreSolvE / EES Compatibility Contract

**Status:** Normative specification for LibreSolvE v1.0+. Code is measured
against this contract and `GRAMMAR.ebnf`, never the other way around.

**Evidence base:**
- `EES-manual.pdf` (F-Chart Software, 1992–2000, 237 pp.)
- `Appendix_G.pdf` (Klein & Nellis, Numerical Solution to ODEs, §G.1–G.5)
- `mep460.pdf` and `MIT_EES_intro1.pdf` (modern EES course decks)

---

## 1. The Bidirectional Superset Contract

> **Direction A (Binding):** Every `.lse` file accepted by LibreSolvE must
> parse and run unmodified in real EES, producing the same numerical values.
>
> **Direction B:** Every standard EES file within the supported feature set
> must parse and run in LibreSolvE, producing the same numerical values.

**Mechanism ("Superset through Comments"):** Anything LibreSolvE supports
beyond standard EES rides inside standard EES comments (`{ ... }` or `" ... "`),
which real EES ignores:
- `{$PLOT x, y1, y2 WITH TITLE "..." XLABEL "..." YLABEL "..."}`
- `{$GUESS x = 1.5, y = 2.0}`
- `{$BOUNDS x = [0, 100]}`
- `{$PARAMETRIC T = 300..600:11}`
- `{$SOLVER Newton|LevenbergMarquardt|NelderMead tol=1e-10 maxiter=500}`

---

## 2. Rule: Comments

> "Comments must be enclosed within braces `{ }` or within quote marks `" "`.
> Comments may span as many lines as needed. Comments within braces may be
> nested in which case only the outermost set of `{ }` are recognized.
> Comments within quotes will also be displayed in the Formatted Equations
> window." - `EES-manual.pdf`, Ch. 1, General Rules, item 3.

- `{ ... }` supports arbitrary nesting `{ outer { inner } }`.
- `" ... "` supports multi-line text and `""` escaped quotes.
- `//` starts a comment that ends with the line, as in EES since version 9.988.
- `/* ... */` is a syntax error.

---

## 3. Rule: Assignment Operators Are Scope-Dependent

- Main scope, `SUBPROGRAM`, and `MODULE`: `=` defines simultaneous
  order-independent equations; `:=` is a **syntax error** (`ParsingException`).
- `FUNCTION` and `PROCEDURE` bodies: statements execute sequentially; `:=` is
  the canonical assignment operator (`=` also permitted inside functions/procedures
  per `EES-manual.pdf` Ch. 5 p. 144).

---

## 4. Rule: Inline Units `[unit]` vs Array Subscripts `X[i]`

- Inline units attach to numeric literals: `T1 = 50 [C]`, `U = 60 [W/m^2-K]`
  (confirmed in `mep460.pdf` and `MIT_EES_intro1.pdf`). Legacy quoted-comment
  units (`T1 = 50 "[C]"`) remain valid EES comments and are also recognized.
- Array subscripts attach to identifiers: `X[5]`, `Y[6, 2]`, `y[j+1]`, and
  array ranges `err[1..M]` (`EES-manual.pdf` Ch. 2 p. 29; `Appendix_G.pdf`).
- Disambiguation: `EesLexer.g4` emits `UNIT_ANNOTATION` **only** when `[`
  immediately follows a `NUMBER` token (ignoring whitespace). After an `ID`,
  `[` always lexes as `LBRACK`.
- Dimensional analysis runs as a dedicated static pass over the AST with
  1-based source line reporting (`UnitChecker`); units never alter numeric
  solving unless explicit `CONVERT` / `CONVERTTEMP` is called.

---

## 5. Rule: `PLOT` Is Not an EES Statement

Bare top-level `PLOT ...` is a parser-level syntax error. Comment-embedded
`{$PLOT ...}` and `"$PLOT ..."` are extracted outside the grammar by
`PlotDirectiveParser` and rendered in CLI (SVG), TUI (Braille/ASCII), and GUI
(interactive ScottPlot 5).

---

## 6. Confirmed Directive Whitelist

| Directive | Status | Primary Source |
|---|---|---|
| `$UnitSystem` | Confirmed | `mep460.pdf`, `Appendix_G.pdf` §G.5 |
| `$IntegralTable` | Confirmed | `EES-manual.pdf` Ch. 4/7, `Appendix_G.pdf` §G.5 |
| `$IntegralAutoStep` | **Confirmed** | `Appendix_G.pdf` §G.5 (`$IntegralAutoStep Vary=1 Min=5 Max=2000 Reduce=1e-1 Increase=1e-3`) |
| `$Include` | Confirmed | `EES-manual.pdf` Ch. 7 p. 157 |
| `$Export` / `$Import` | Confirmed | `EES-manual.pdf` Ch. 7 pp. 158–159 |
| `$Common` | Confirmed | `EES-manual.pdf` Ch. 5 pp. 142–144 |
| `$Complex` | Confirmed | `EES-manual.pdf` Ch. 2 p. 24, Ch. 3 |
| `$Warnings` | Confirmed | `EES-manual.pdf` Ch. 3 |
| `$If` / `$IfNot` / `$Else` / `$EndIf` | Confirmed | Modern F-Chart EES (`UnitSystem(...)`, `ParametricTable`, `MinMax`, `Uncertainty`) |
| `$AutoSetUnits` / `$CheckUnits` | Confirmed | Modern F-Chart EES |
| `$VarInfo` | Confirmed | Modern EES (`mep460.pdf` / F-Chart Professional, incl. array ranges `T[1..N]`) |
| `$Constant` / `$TabStops` | Confirmed | Modern EES |
| `$OpenLookup` / `$SaveLookup` | Confirmed | `EES-manual.pdf` Ch. 4 p. 139 |
| `$Attributes` | Confirmed | `EES-manual.pdf` |
| `$IF` / `$IFNOT` / `$ELSEIF` / `$ELSE` / `$ENDIF` | Confirmed | EES v10.561 (`binspec` + official examples) |
| `$DoLast` / `$EndDoLast` | Confirmed | EES v10.561 (`DOLAST directive.EES`) |
| `$RunMacroAfter` / `$EndMacro` | Confirmed | EES v10.561 |
| `$Reference` | Confirmed | EES v10.561 (`$reference.ees`) |
| `$CheckUnits` | Confirmed | EES v10.561 |

---

## 6a. Native F-Chart Binary `.EES` and Compressed `.EEZ` Container Support

LibreSolvE natively opens, solves, modifies, and losslessly saves real F-Chart binary files across Core (`EesFileCodec`, `LseEngine.RunFile`), CLI (`lse`, `extract-ees`, `patch-ees`, `export-ees`, `serve`), TUI (`lse-tui`), and GUI (`lse-gui`):

- **Binary `.EES` (v10/v11 plain CP1252 and v12+ RTF Equations Window)**: Automatically detects the 16-byte Delphi `ShortString[15]` version header (`X12.196`, `X11.926`, etc.), decodes the `uint32 LE` RTF or CP1252 Equations Window payload, extracts implicit unit-system defaults (including Deg/Rad angle mode) and 338-byte binary Variable Info records (Guesses, Lower/Upper Bounds, Display Units) plus embedded Table titles from the binary tail, and preserves the original 16-byte header, trailing F-Chart metadata tags (`{$NC$...}`, `{$PX$...}`, `{$ST$...}`), and binary workspace tail (plots, tables, diagrams) byte-for-byte on save.
- **Compressed `.EEZ` (PKZIP)**: Transparently extracts and re-compresses the inner binary `.EES` entry while preserving its original archive member name and binary workspace tail.
- **Built-in `#` Physical Constants, NASA/JANAF, Binary Mixtures & Real-EES Syntax**: Supports `#` physical constants (`Po#`, `g#`, `R#`, `sigma#`, `T_o#`, `c#`, `h#`, `k#`, `VM#`, `N_A#`, `e#`, `F#`) honoring active `$UnitSystem`, real EES identifier characters (`\`, internal `&`, superscript `|` such as `g|o_CO2` and `DELTAG|o_1`, `%`, `@`, `?`, `!`), trailing-dot floats (`1.`, `10.`), parenthesized compound units in `Convert((ft^3/lb_m)*(psia), Btu/lb_m)`, array literal list assignments (`X[1..N] = [v1, v2, ...]`), `$Common` and string parameters (`S$`) in `FUNCTION`/`PROCEDURE`, `$Load NASA` / `CALL nasa(S$, T : cp, h, s)`, binary absorption mixtures `NH3H2O` (Patek & Klomfar 1995, incl. `MassFraction` and `CALL NH3H2O`) and `LiBrH2O` (ASHRAE), and full EES string functions (`Concat$`, `SubString$`, `LowerCase$`, `UpperCase$`, `String$`, `StringLen`, `StringPos`, `StringVal`, `UnitSystem$`).

---

## 7. Operator Precedence & Function Signatures

- Exponentiation (`^` and `**`) is **right-associative** and binds tighter than
  unary minus: `-2^2 = -4`, `2^-3 = 0.125`, `2^3^2 = 512`.
- `CONVERT` and `CONVERTTEMP` accept both quoted (`CONVERT('ft','m')`) and
  unquoted (`CONVERT(ft^2/s^2, Btu/lbm)`) unit strings (`EES-manual.pdf` p. 116, 143).
- `IF` supports both canonical 5-arg EES `IF(A, B, X, Y, Z)` and 3-arg
  `IF(cond, trueVal, falseVal)`.
- `Integral(integrand, var, lower, upper [, step])` supports both `y = y0 + Integral(...)`
  (`Appendix_G.pdf` Eq. G-23) and `y = Integral(...)` for coupled multi-ODE/DAE systems.
- Thermophysical property functions use canonical EES named keyword arguments:
  `Enthalpy(Water, T=100, P=101.325)` or `Enthalpy('R134a', T=T1, P=P1)`.
- Newline statement termination matches EES Ch. 1: newlines terminate equations
  at zero parenthesis/bracket depth after expression-ending tokens, while `&`
  continues a line.

---

## 8. Systems of Non-Linear Partial Differential Equations (Canonical Superset)

LibreSolvE solves systems of steady-state and transient non-linear PDEs through
two unified, canonical pathways that share the same SparseNewton-RCM and
L-stable Implicit BDF2 engines:

1. **100% Pure EES Syntax (Zero Superset Directives)**:
   - Steady-state 1D/2D/3D nonlinear elliptic PDEs via nested `DUPLICATE` loops
     and multi-dimensional arrays (`T[i,j]`), solved with structural-sparsity
     Jacobians and RCM bandwidth-reduced Banded LU / BiCGSTAB (`SparseLinearSolver`).
   - Transient 1D/2D nonlinear parabolic/hyperbolic PDEs via Method of Lines
     (`DUPLICATE` + `Integral(...)`) with `$IntegralTable t:dt, T[1..N]` range
     expansion and automatic L-stable variable-step Implicit BDF1/BDF2 (zero CFL barrier).
2. **Canonical Continuum PDE Superset (Comment-Channel `{$PDE}`, `{$BC}`, `{$IC}`)**:
   - Declare 1D or 2D domains (`{$PDE domain x=[0,1] Nx=15, y=[0,1] Ny=15}`),
     optional time integration (`{$PDE time t=[0,0.5] dt=0.05 method=BDF2}`),
     Dirichlet/Neumann/Robin/periodic BCs (`{$BC ...}`), and initial conditions (`{$IC ...}`).
   - Write coupled nonlinear PDEs directly with `PD(u, x)`, `PD(u, x, 2)`,
     `PD(u, x, y)`, `PD(u, t)`, `PD_UPWIND(u, vel, x)`, `DIV(D, u, x)`,
     `DIV_GRAD(D, u)`, and `LAP(u)`.
   - `PdeDiscretizer` lowers continuum equations into pure canonical EES ASTs
     with 2nd-order central/one-sided stencils and conservative FVM midpoint fluxes.

---

## 9. Canonical Dimensional Analysis, Auto-Units & Buckingham Pi Theorem

- **Exact Rational Dimensions**: 7-SI base vector `[L, M, T, I, Theta, N, J]` with
  exact rational exponents (`ExactRational`), supporting fractional powers (`SQRT`, `x^(2/3)`),
  bidirectional forward + backward inference (`F = m * a` infers `a [m/s^2]`),
  thermophysical property return units, transcendental argument checks, and
  separate Dimensional Errors vs Unit Scale Warnings (with exact `CONVERT` ratio).
- **Automatic Coherent-SI Unit Conversion (`{$UNITS auto}`, `$AutoUnits`, `--auto-units`)**:
  Automatically converts mixed SI/Imperial/Celsius/Fahrenheit inputs to coherent SI,
  solves explicit/implicit/ODE/PDE systems with zero manual `CONVERT()` calls, and
  converts outputs back to each variable's requested display unit (`$VarInfo ... units='...'`).
- **Exact Buckingham Pi Theorem (`{$BUCKINGHAM ...}`, `{$PI ...}`, `lse pi`)**:
  Exact Gauss-Jordan RREF over Q (zero floating-point drift), automatic or explicit
  repeating-variable basis selection, algebraic verification `dim(Pi_i) = 1`, automatic
  recognition of 18+ canonical dimensionless groups (Re, Fr, Eu, C_D, We, St, Nu/Bi, Pr,
  Pe, Ec, Fo, Ha, Pendulum, Sedov-Taylor, geometric ratios), and automatic SI numerical
  evaluation + binding of `Pi_1..Pi_p` into `VariableStore`.

---

## 10. Full Thermophysical & Thermodynamic Suite (Pure-Managed, Zero Native DLLs)

- **70+ Built-In Substances**: IAPWS-IF97 Water/Steam, ASHRAE Psychrometrics (`AirH2O`),
  28 Real Fluids/Refrigerants/HFOs/ORC fluids (`R134a`, `R410a`, `R22`, `R32`, `R1234yf`,
  `R1234ze`, `R245fa`, `R404a`, `R407c`, `Ammonia`/`R717`, `CO2`/`R744`, `Propane`,
  `Isobutane`, `Isopentane`, `Ethanol`, `Toluene`, ...), 19 JANAF/NASA Ideal & Combustion
  Gases (`Air`, `N2`, `O2`, `H2`, `He`, `Ar`, `CH4`, `C2H6`, `C3H8`, `C4H10`, `C8H18`,
  `CO`, `CO2_ig`, `H2O_ig`, `NO`, `NO2`, `SO2`, `H2S`), 12 temperature-dependent Thermal
  Oils/Brines/Molten Salts (`Therminol_VP1`, `Dowtherm_A`, `Syltherm_800`, `EG_50`, `PG_50`,
  `NaCl_20`, `SolarSalt`, `LiquidSodium`, `Mercury`), and 17 Engineering Solids.
- **50 Built-In Property Functions & All 18 EES State Pairs**: `Enthalpy`, `Entropy`,
  `IntEnergy`, `Volume`, `Density`, `Temperature`, `Pressure`, `Quality`, `Phase$`,
  `Cp`/`Specheat`, `Cv`, `SoundSpeed`, `CompressibilityFactor`, `IsentropicExponent`,
  `VolExpCoef`, `IsothermalCompress`, `JouleThomson`, `Fugacity`, `GibbsFreeEnergy`,
  `HelmholtzFreeEnergy`, `Exergy`, `Viscosity`, `KinematicViscosity`, `Conductivity`,
  `ThermalDiffusivity`, `Prandtl`, `SurfaceTension`, `T_sat`, `P_sat`, `T_nbp`,
  `T_crit`, `P_crit`, `V_crit`, `T_triple`, `P_triple`, `AcentricFactor`, `MolarMass`,
  `Enthalpy_vaporization`, `Enthalpy_fusion`, `Enthalpy_formation`, `Enthalpy_JANAF`,
  `Entropy_JANAF`, `HHV`/`HigherHeatingValue`, `LHV`/`LowerHeatingValue`, and full
  psychrometrics (`HumRat`, `RelHum`, `DewPoint`, `WetBulb`, inverse `(T,h)`, `(h,R)`, `(w,h)`).
- **Molar & Mass Basis**: Full `$UnitSystem SI/Eng mass/molar` support plus `Fluid$`
  string variables, instant CLI property tables (`lse prop Water T=500 P=8000`), and
  vapor-dome/cycle Property Plots (`{$PROPPLOT T-s|P-h|h-s|P-v|Psychrometric ...}`).

---

## 11. Native Binary `.EES` File Codec & Solver Parity

- **Binary `.EES` Read & Write (`EesBinaryCodec`)**: Reads and writes native F-Chart `.EES` v8..v10.561+ binary files (16-byte header + `uint32 eqLen`, Windows-1252 plaintext or RTF `{\rtf1...}` equations, 6-byte UnitSystem, x87 80-bit `float80` Stop Criteria and 338-byte Variable Info records with guesses, bounds, solved values, and units).
- **EES v10.561 Numerical & Optimization Parity**: Graph-colored sparse Jacobian, Broyden rank-1 updates, bounds-aware finite differences with 8x 10-fold zero-derivative widening, dual residual/change stopping criterion (`iter > 8`), condition-number monitoring (`> 12.0` decades), automatic block fallback retry, adaptive Trapezoidal-Richardson ODE integration (`--ode-method trap`), and all 6 EES `Minmaxu` optimization algorithms (`GoldenSection`, `Quadratic`, `Direct`, `NelderMead`, `VariableMetricBfgs`, `Genetic`).

---

## 12. License

**LGPL-3.0** (`LICENSE`).
