# LibreSolvE / EES Compatibility Contract

**Status:** Normative specification. Code is measured against this contract and
`GRAMMAR.ebnf`, never the other way around. Section 11 says how far it is met.

**Evidence base:**
- `EES-manual.pdf` (F-Chart Software, 1992–2000, 237 pp.)
- `Appendix_G.pdf` (Klein & Nellis, Numerical Solution to ODEs, §G.1–G.5)
- `mep460.pdf` and `MIT_EES_intro1.pdf` (modern EES course decks)

---

## 1. The Bidirectional Superset Contract

> **Direction A:** every EES file within the supported feature set must parse and run in
> LibreSolvE and give the same values.
>
> **Direction B:** a model written with EES's own syntax must stay an EES model. What
> LibreSolvE adds inside equations files rides in comments, which EES ignores.

- `{$PLOT x, y1, y2 WITH TITLE "..." XLABEL "..." YLABEL "..."}`
- `{$GUESS x = 1.5, y = 2.0}`, `{$BOUNDS x = [0, 100]}`
- `{$PARAMETRIC T = 300..600:11}`
- `{$SOLVER Newton|LevenbergMarquardt|NelderMead tol=1e-10 maxiter=500}`
- `{$PDE ...}`, `{$BC ...}`, `{$IC ...}`

A few additions are not in comments, and a model that uses them does not run in EES: the
operators `PD`, `LAP`, `DIV` of section 8, `$AutoUnits`, the three-argument `IF`, and the
functions that `lse info functions` lists beyond EES's.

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

Two equations on one line need a separator between them: `;`, a comment or a new line.
`x = 1 y = 2` is a syntax error.

---

## 3. Rule: Assignment Operators Are Scope-Dependent

- Main scope, `SUBPROGRAM`, and `MODULE`: `=` defines simultaneous
  order-independent equations; `:=` is a **syntax error** (`ParsingException`).
- `FUNCTION` and `PROCEDURE` bodies: statements execute sequentially; `:=` is
  the canonical assignment operator (`=` also permitted inside functions/procedures
  per `EES-manual.pdf` Ch. 5 p. 144).

- `SUBPROGRAM` and `MODULE` bodies are equations like those of the main program: loops, arrays,
  integrals, texts and further calls work in them. A `$UnitSystem` that differs from the main
  program's is an error there; `FUNCTION` and `PROCEDURE` may have their own.
- The limits of `DUPLICATE` must be known before solving, as in EES. `$DoLast` is the way around it.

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
| `$Include` | Confirmed: text, `.EES`, `.EEZ`, `.LIB`, with or without quotes, `$USERLIB\\...`; `.EMF` macros are passed over; a missing file is an error | `EES-manual.pdf` Ch. 7 p. 157 |
| `$Export` / `$Import` | Confirmed: `.csv`, `.txt` and other data files, and the clipboard | `EES-manual.pdf` Ch. 7 pp. 158–159 |
| `$SaveTable` / `$CopyToLookup` / `$StopCriteria` | Confirmed | EES v10.561 |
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
| `$RunMacroAfter` / `$EndMacro` | Confirmed: an `.emf` file, or the commands up to `$EndMacro` | EES v10.561 |
| `$Reference` | Confirmed | EES v10.561 (`$reference.ees`) |
| `$CheckUnits` | Confirmed | EES v10.561 |

**Files that a model writes.** The engine (`LseEngine`) only calculates. The command line and the
two apps carry out `$Export`, `$SaveTable` and `$RunMacroAfter` after a solve and report every file
they write. A model can write only data files (`.csv`, `.dat`, `.tab`, `.txt`, `.log`, `.var`), and a macro
inside a model cannot delete or replace other files or start a program. `lse --no-files` writes nothing.
A path on a Windows drive, or in a folder that does not exist, is taken next to the model.

**Macros.** `lse macro file.emf [model]`, or File > Play Macro in the apps, plays an EES macro:
opening and saving, solving, tables, Min/Max, uncertainty, lookup tables, plots, property plots,
`REPEAT`/`UNTIL`, `IF`, `GOTO`, the clipboard, `EXCEL.` on `.xlsx` files and `WORD.` on `.docx` files. A macro starts a
program only after you agree (`--allow-run` on the command line). Printing, MATLAB, the serial
port and Diagram window controls are not supported, and the macro says so.

---

## 6a. Native F-Chart Binary `.EES` and Compressed `.EEZ` Container Support

LibreSolvE natively opens, solves, modifies, and losslessly saves real F-Chart binary files across Core (`EesBinaryCodec`, `LseEngine.RunFile`), CLI (`lse`, `extract-ees`, `patch-ees`, `export-ees`, `serve`), TUI (`lse-tui`), and GUI (`lse-gui`):

- **Binary `.EES` (v10/v11 plain CP1252 and v12+ RTF Equations Window)**: Automatically detects the 16-byte Delphi `ShortString[15]` version header (`X12.196`, `X11.926`, etc.), decodes the `uint32 LE` RTF or CP1252 Equations Window payload, extracts implicit unit-system defaults (including Deg/Rad angle mode) and 338-byte binary Variable Info records (Guesses, Lower/Upper Bounds, Display Units) plus embedded Table titles from the binary tail, and preserves the original 16-byte header, trailing F-Chart metadata tags (`{$NC$...}`, `{$PX$...}`, `{$ST$...}`), and binary workspace tail (plots, tables, diagrams) byte-for-byte on save.
- **Compressed `.EEZ` (PKZIP)**: Transparently extracts and re-compresses the inner binary `.EES` entry while preserving its original archive member name and binary workspace tail.
- **Built-in `#` Physical Constants, NASA/JANAF, Binary Mixtures & Real-EES Syntax**: Supports `#` physical constants (`Po#`, `g#`, `R#`, `sigma#`, `T_o#`, `c#`, `h#`, `k#`, `VM#`, `N_A#`, `e#`, `F#`) honoring active `$UnitSystem`, real EES identifier characters (`\`, internal `&`, superscript `|` such as `g|o_CO2` and `DELTAG|o_1`, `%`, `@`, `?`, `!`), trailing-dot floats (`1.`, `10.`), parenthesized compound units in `Convert((ft^3/lb_m)*(psia), Btu/lb_m)`, array literal list assignments (`X[1..N] = [v1, v2, ...]`), `$Common` and string parameters (`S$`) in `FUNCTION`/`PROCEDURE`, `$Load NASA` / `CALL nasa(S$, T : cp, h, s)`, binary absorption mixtures `NH3H2O` (Ziegler & Trepp 1984 with the coefficients of Ibrahim & Klein 1993, incl. `MassFraction` and `CALL NH3H2O`) and `LiBrH2O` (ASHRAE), and EES's string functions (`Concat$`, `SubString$`, `LowerCase$`, `UpperCase$`, `String$`, `StringLen`, `StringPos`, `StringVal`, `UnitSystem$`).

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

LibreSolvE solves systems of steady and transient nonlinear PDEs in one, two and three
space dimensions in two ways, which share the sparse Newton solver and the stiff SDIRK4 integrator:

1. **100% Pure EES Syntax (Zero Superset Directives)**:
   - Steady-state 1D/2D nonlinear elliptic PDEs via nested `DUPLICATE` loops
     and multi-dimensional arrays (`T[i,j]`), solved with structural-sparsity
     Jacobians and RCM bandwidth-reduced Banded LU / BiCGSTAB (`SparseLinearSolver`).
   - Transient 1D/2D nonlinear parabolic/hyperbolic PDEs via Method of Lines
     (`DUPLICATE` + `Integral(...)`) with `$IntegralTable t:dt, T[1..N]` range
     expansion and the L-stable SDIRK4 method, which has no CFL limit.
2. **Canonical Continuum PDE Superset (Comment-Channel `{$PDE}`, `{$BC}`, `{$IC}`)**:
   - Declare 1D, 2D or 3D domains (`{$PDE domain x=[0,1] Nx=15, y=[0,1] Ny=15, z=[0,1] Nz=15}`),
     optional time integration (`{$PDE time t=[0,0.5] dt=0.05 method=stiff}`; the older name `BDF2` still selects this method),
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

## 10. Properties

| Substances | Source |
|---|---|
| 136 real fluids and mixtures | Helmholtz equations of state from CoolProp 8.0.0; IAPWS-95 for water |
| 107 liquids and brines | CoolProp's incompressible correlations |
| 2041 ideal gases | NASA Glenn polynomials, with enthalpies of formation |
| Moist air, LiBr-water, ammonia-water | ASHRAE; Patek and Klomfar |
| Solids | Handbook values |

- As in EES, a chemical formula is the ideal gas and a spelled-out name the real fluid:
  `N2` against `Nitrogen`. Reference states follow EES's documentation.
- Any two independent properties fix the state. `$UnitSystem` selects SI or English units,
  mass or molar basis.
- A property without data for the substance is an error, not an estimate.

---

## 11. Agreement with EES

Measured with `lse verify-ees` on EES's 143 example files, against the solution that EES saved
in each, at a relative tolerance of 0.001 and without EES's libraries. The verdict for each
file is in `LibreSolvE.Conformance/Data/ees-corpus-baseline.txt`, and a test fails when one
gets worse. A verdict is only about F2; stored Parametric Tables are compared separately.

| Files | Result | Reason |
|---|---|---|
| 72 | Every variable agrees | |
| 18 | At least one variable differs | Property correlations of another EES version (air transport, copper, JANAF constants), looser convergence in EES, ammonia-water vapour (`Absorp.ees`: EES's vapour enthalpy is about 5 kJ/kg above the published formula, while its entropy and volume agree with it), and `nozzle.EES`, whose guess values are linked to another variable in a way that is not read from the file |
| 25 | Not solved with F2 | 17 need a Parametric Table (F3), 4 need Min/Max (F4), 3 take an input from Excel, `$Input` or a table of texts, 1 needs EES's compact heat exchanger library |
| 22 | Nothing to compare | The file holds no solution |
| 6 | Saved values are not a solution | They do not satisfy the file's own equations |

The four Min/Max examples were checked against known answers: the shooting problem gives
y'(0) = 11.95236 (exact), the rotating disk 0.5102 and -0.6159 (White), and the regression
equals linear least squares.

Of the worked examples in EES's function help, 50 agree, 19 differ and 28 give no value;
with EES's libraries it is 66, 14 and 17. All 50 of EES's `.LIB` files parse.

**Limits.** An integration stops with an error, not with a partial result, after 2,000,000
fixed steps. A result whose equations are not satisfied is reported as not solved.

**Not supported**

- Diagram windows are kept in the file but not drawn. Their inputs are read.
- Tables and plots that a macro or an edit changes are not written back into a saved `.EES` file, and `.LKT` files are read but not written.
- External DLLs (`.DLL`, `.DLF`, `.DLP`): they are 32-bit Windows programs. The signatures of EES's own DLL routines (`H_LIBR('SI', T, X)`, `COMPRESS`, `AB_PR` and others) are missing.
- Viscosity and conductivity of ammonia-water.
- The window app does not work with screen readers on Linux, a limit of Avalonia 11.

Of the 6,449 runs of the 47 stored Parametric Tables, 6,324 solve; most of the others need a library
(`compact_HX.EES`) or Excel, or their equations contradict the table (`SteamCyclePlot.EES`). 21,518 of the
26,934 computed cells equal the stored ones. The others are mostly in tables that EES filled in several loops over
the engine and compressor cycles, use random numbers (`Beer.EES`, `curvefit.ees`), were stored with other
equations (`DFQ_1.ees`, `DualAxes.EES`), or lie on another solution branch (`nozzle.EES`).

Speed has not been compared with EES, because EES was not run for this comparison.

---

## 12. License

**LGPL-3.0** (`LICENSE`).
