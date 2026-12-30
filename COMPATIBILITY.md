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
- A `FUNCTION` or `PROCEDURE` can call a `SUBPROGRAM` or `MODULE`: its equations are then solved
  each time the call is reached. `$Common` works in all four, and `TableRun#` and `Loop#` are known everywhere.
- Line numbers in messages are those of your own text. An error inside an included file gives the line of the `$Include`,
  the file and the line in it.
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
| `$VarInfo` | Confirmed: all keywords, `T[]` and `T[1..5]`, `Guess=300 [K]`, expressions such as `Upper=a+10`, units from a text variable. `Display=D` shows the plain number | EES v10.561 (help, whose three examples are tests) |
| `$Constant` / `$TabStops` | Confirmed | Modern EES |
| `$OpenLookup` / `$SaveLookup` | Confirmed, with `/Rename` and the variable for the name; not `?` and `/Format` | `EES-manual.pdf` Ch. 4 p. 139 |
| `$Attributes` | Confirmed | `EES-manual.pdf` |
| `$IF` / `$IFNOT` / `$ELSEIF` / `$ELSE` / `$ENDIF` | Confirmed | EES v10.561 (`binspec` + official examples) |
| `$DoLast` / `$EndDoLast` | Confirmed | EES v10.561 (`DOLAST directive.EES`) |
| `$RunMacroAfter` / `$EndMacro` | Confirmed: an `.emf` file, or the commands up to `$EndMacro` | EES v10.561 |
| `$Reference` | Confirmed | EES v10.561 (`$reference.ees`) |
| `$CheckUnits` | Confirmed: `Off` and `On` apply to the equations after them. `AutoOn` and `AutoOff` change nothing, as LSE always checks | EES v10.561 |

**Read but without effect**, because they set something that LibreSolvE does not need or does otherwise: `$DefaultArraySize`,
`$DiagramUpdate`, `$Load`, `$Private`, `$Recompile`, `$Syntax`, and `$Arrays` inside a function. `$ConvertEESREFPROPUnits` gives
a remark, because REFPROP is not used.

**Units of a model.** Units chosen in the apps are written into the last `$UnitSystem` line of the model, or into a new first line of
a text file. Such a line counts more than the unit system stored in an `.EES` file.

**Files that a model writes.** The engine (`LseEngine`) only calculates. The command line and the
two apps carry out `$Export`, `$SaveTable` and `$RunMacroAfter` after a solve and report every file
they write. A model can write only data files (`.csv`, `.dat`, `.tab`, `.txt`, `.log`, `.var`), and a macro
inside a model cannot delete or replace other files or start a program. `lse --no-files` writes nothing.
A path on a Windows drive, or in a folder that does not exist, is taken next to the model.

**Libraries.** The functions, tables, fluids and DLLs in these folders count in every model, the first one that has a name wins:
those opened with File > Load Library or `--library`, those in `LSE_USERLIB_DIR`, those in the Preferences, `Userlib` next to the
model, and `Userlib` next to the program. Folders inside them count too.

**Preferences and Default Info.** The apps and `lse` share `LibreSolvE/preferences.json` in the user's data folder. Default Info gives
guess, limits and units by the first letter of a variable, for variables that the model says nothing about; it can change which root is
found, so `lse --no-preferences` leaves it out and `lse verify-ees` never uses it. The unit system chosen for new models is written into
them as a `$UnitSystem` line. EES's `.PRF`, `.DVI` and `.VAR` files are not read as preferences.

**Constants of the user.** `LibreSolvE/Constants.txt` in the same folder has the tab-separated format of EES's `Constants.txt`: name, description,
SI value and units, English value and units. The Constants window changes it. Its constants count in all models on that computer, so a model
that goes elsewhere should have them in `$Constant` lines. Those take the same: `$Constant k#=1.2 [W/m-K] 0.69 [Btu/hr-ft-R]` or
`$Constant fluid#$='Water'`. A `$Constant` line may give a built-in constant another value, as in EES; the Constants window does not, and `lse --no-preferences` leaves the file out.

**Axes and symbols of plots.** The power of ten and the slope of the numbers, grid lines at the small ticks, the zero line and "a symbol at
every N points" are read from `.EES` files and written into them. The slope on a top axis is not read, because older files have something else there.

**Autosave.** Changes that are not saved go to a copy every 5 minutes (Preferences, 0 for never). As in EES it lies next to the
model with `~` before its name, and it is removed when the model is saved or its changes are given up. The name also has the number of
the app that wrote it (`~pump.ees~4711.ees`), so that two apps with the same model keep a copy each. When an app finds a copy whose app
no longer runs, it asks whether to open it, and with "Decide later" it asks again the next time.

**Calls.** Outputs of a `CALL` can be left out, at the end or between commas: `CALL P(1: , y)`. `$RequiredOutputs` is accepted. The
variables of a module are listed as `Turbine\2.h`: the module, the number of the call, and the name. An error inside a function,
procedure or subprogram tells its line and from where it was called, like EES's TraceBack.

**Macros.** `lse macro file.emf [model]`, or File > Open or Create Macro and Play Macro in the apps, plays an EES macro:
opening and saving, solving, tables, Min/Max, uncertainty, lookup tables, plots, property plots,
`REPEAT`/`UNTIL`, `IF`, `GOTO`, the clipboard, `EXCEL.` on `.xlsx` files and `WORD.` on `.docx` files. A macro starts a
program only after you agree (`--allow-run` on the command line). `Print` commands print, or write a PDF.
The serial port commands work on a real port. MATLAB commands run in [GNU Octave](https://octave.org) or
[OctaLab](https://github.com/Foadsf/octalab) on this computer, and MATLAB itself is not needed.

**External functions and procedures.** EES models can call compiled routines in `.DLL`, `.DLF`, `.DLP` and `.FDL`
files, and most of those are 32-bit Windows programs, which no 64-bit program can load. LibreSolvE runs them in a small
separate program: directly on Windows, and with [Wine](https://www.winehq.org) on Linux and macOS (for 32-bit files, a Wine
that runs 32-bit programs). `$Include 'my.dll'` makes the routines of a file known; files beside an included library, in the
`Userlib` folder next to the model, or in another library folder are found by name. `lse dll my.dll` lists what is in a file. The units
that a routine states for its arguments and results take part in the unit check. A routine that fails or crashes stops the
calculation with its message, not the app. A call takes about 1 ms. A DLL is a
program that can do whatever you can, as in EES: solve models that use one only if you trust where it comes from. `LSE_WINE` names another Wine program, `LSE_DATA_FOLDER` another folder for the preferences and everything else that LibreSolvE keeps, and `LSE_WINEPREFIX`
another Wine folder; without it LibreSolvE uses a folder of its own.

---

## 6a. Native F-Chart Binary `.EES` and Compressed `.EEZ` Container Support

LibreSolvE natively opens, solves, modifies, and losslessly saves real F-Chart binary files across Core (`EesBinaryCodec`, `LseEngine.RunFile`), the command line (`lse`, `extract-ees`, `patch-ees`, `export-ees`, `serve`), the terminal app and the window app:

- **Binary `.EES` (v10/v11 plain CP1252 and v12+ RTF Equations Window)**: Automatically detects the 16-byte Delphi `ShortString[15]` version header (`X12.196`, `X11.926`, etc.), decodes the `uint32 LE` RTF or CP1252 Equations Window payload, extracts implicit unit-system defaults (including Deg/Rad angle mode) and 338-byte binary Variable Info records (Guesses, Lower/Upper Bounds, Display Units) plus embedded Table titles from the binary tail, and preserves the original 16-byte header, trailing F-Chart metadata tags (`{$NC$...}`, `{$PX$...}`, `{$ST$...}`), and binary workspace tail (plots, tables, diagrams) byte-for-byte on save.
- **Compressed `.EEZ` (PKZIP)**: Transparently extracts and re-compresses the inner binary `.EES` entry while preserving its original archive member name and binary workspace tail.
- **Built-in `#` Physical Constants, NASA/JANAF, Binary Mixtures & Real-EES Syntax**: Supports `#` physical constants (`Po#`, `g#`, `R#`, `sigma#`, `T_o#`, `c#`, `h#`, `k#`, `VM#`, `N_A#`, `e#`, `F#`) honoring active `$UnitSystem`, real EES identifier characters (`\`, internal `&`, superscript `|` such as `g|o_CO2` and `DELTAG|o_1`, `%`, `@`, `?`, `!`), trailing-dot floats (`1.`, `10.`), parenthesized compound units in `Convert((ft^3/lb_m)*(psia), Btu/lb_m)`, array literal list assignments (`X[1..N] = [v1, v2, ...]`), `$Common` and string parameters (`S$`) in `FUNCTION`/`PROCEDURE`, `$Load NASA` / `CALL nasa(S$, T : cp, h, s)`, binary absorption mixtures `NH3H2O` (Ziegler & Trepp 1984 with the coefficients of Ibrahim & Klein 1993, incl. `MassFraction` and `CALL NH3H2O`) and `LiBrH2O` (ASHRAE 1989), and EES's string functions (`Concat$`, `SubString$`, `LowerCase$`, `UpperCase$`, `String$`, `StringLen`, `StringPos`, `StringVal`, `UnitSystem$`).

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
| Moist air | ASHRAE |
| LiBr-water, 40 to 75 % | ASHRAE 1989 (P, T, h), Lee et al. (viscosity), DiGuilio et al. (conductivity) |
| Ammonia-water | Ziegler and Trepp, with the coefficients of Ibrahim and Klein |
| Solids | Handbook values |

- As in EES, a chemical formula is the ideal gas and a spelled-out name the real fluid:
  `N2` against `Nitrogen`. Reference states follow EES's documentation.
- Any two independent properties fix the state. `$UnitSystem` selects SI or English units,
  mass or molar basis.
- An unknown temperature, pressure or quality without a guess starts at an ordinary state (300 K, 1 atm, 0.5) where the
  default guess of 1 would leave a property function without a value.
- A property without data for the substance is an error, not an estimate.
- The routines that EES takes from its own DLLs are built in, with EES's arguments: `PWF`, `NH3H2O`, `NASA`, the library Gen_EOS
  (`Compress`, `EnthDep`, `EntrDep`, `FugCoef`), the library Peng_Robinson (`AB_PR`, `Z_G_PR`, `H_dep_PR`, `phi_i_PR` and the others)
  and the library LIBR (`P_LiBr('SI', T, X)`, `Q_LiBr` and the others). A test compares them with the DLLs of an EES installation.
  They agree to 0.04 %, which is EES's rounding of constants. The exception is ammonia-water with two phases: the
  composition of the phases differs by up to 0.006, and by more near ammonia's critical point, because the equilibrium in EES's
  procedure does not follow from its own Gibbs energy. `$Include 'nh3h2o.dlp'` gives EES's numbers.
- `ek_LJ` and `sigma_LJ` (Lennard-Jones) and `Dipole` come from published tables. `UncertaintyOf`, `Uncert.ParDif` and
  `Uncert.Percent` give the results of the last uncertainty propagation.
- `NASA` and `NH3H2O` use K, bar, kJ/kmol and kJ/kg whatever `$UnitSystem` says, as in EES.

---

## 11. Agreement with EES

Measured with `lse verify-ees` on EES's 143 example files, against the solution that EES saved
in each, at a relative tolerance of 0.001 and without EES's libraries. The verdict for each
file is in `LibreSolvE.Conformance/Data/ees-corpus-baseline.txt`, and a test fails when one
gets worse. A verdict is only about F2; stored Parametric Tables are compared separately.

| Files | Result | Reason |
|---|---|---|
| 82 | Every variable agrees | |
| 19 | At least one variable differs | Property correlations of another EES version (air transport, copper, JANAF constants), looser convergence in EES, ammonia-water with two phases (`Absorp.ees`; with `$Include 'nh3h2o.dlp'` it gives EES's saved solution in every digit shown), and `adiabatic_combustion.EES`, which shows what a poor guess does in EES |
| 25 | Not solved with F2 | 17 need a Parametric Table (F3), 4 need Min/Max (F4), 3 take an input from Excel, `$Input` or a table of texts, 1 needs EES's compact heat exchanger library |
| 13 | Nothing to compare | The file holds no solution |
| 4 | Saved values are not a solution | They do not satisfy the file's own equations |

The four Min/Max examples were checked against known answers: the shooting problem gives
y'(0) = 11.95236 (exact), the rotating disk 0.5102 and -0.6159 (White), and the regression
equals linear least squares.

Of the worked examples in EES's function help, 51 agree, 18 differ and 28 give no value;
with EES's libraries it is 68, 13 and 16. Some of the rest are slips in the help itself. The real differences are the enthalpy
of ethylene glycol brine (EES adds a heat of mixing: 97.1 against 73.6 kJ/kg at 20 % and 25 °C), Henry's constant (1.5 %),
and the viscosity and conductivity of air and steam (up to 2 %). All 50 of EES's `.LIB` files parse.

**Limits.** An integration stops with an error, not with a partial result, after 2,000,000
fixed steps. A result whose equations are not satisfied is reported as not solved, with the lines and how far they got. When equations
repeat each other and leave variables free, one solution is shown with a warning that there are more.

**Not supported**

- `.LKT` lookup files are read and written; `.PAR`, `.LKT64` and `.PAR64` files are not.
- Viscosity, conductivity and surface tension of ammonia-water.
- Real-fluid properties of HFE7200, HFE7500, RE245cb2, RE245fa2, R1216 and R1225ye(Z), for which no public equation of state was found,
  and of HFE7000 without EES's own files. The dipole moment of R113, R123, R124, R134a, R141b, R227ea, R236ea, R236fa, R245fa, R245ca,
  R365mfc, R1234yf and R1234ze(E). Each is an error that says so.
- The report that EES keeps inside an `.EES` file is not read. LSE keeps the text of its Report window in a file beside the model
  (`Rankine.report.md`).
- Texts and separators in EES's list of key variables, and the password of protected equations.
- `.VAR`, `.EPT` and `.UNC` files written by EES. Their layout is not published; LSE writes and reads its own, which are text.
- Distributable programs made by EES are not opened. LSE's own Make Distributable Program packs models together with LSE.
- A text file (`.lse`) holds the equations only. The apps ask before they save a model with tables or a Diagram window as text.
- Purge Unused Variables leaves an empty record in the `.EES` file where it removes one between others, because tables and
  plots refer to variables by position.
- The window app does not work with screen readers on Linux, a limit of Avalonia 11.

Of the 6,508 runs of the 50 stored Parametric Tables, 6,381 solve; most of the others need a library
(`compact_HX.EES`) or Excel, or their equations contradict the table (`SteamCyclePlot.EES`). 22,618 of the
27,333 computed cells equal the stored ones. The others are mostly in tables that EES filled in several loops over
the engine and compressor cycles, use random numbers (`Beer.EES`, `curvefit.ees`), were stored with other
equations (`DFQ_1.ees`, `DualAxes.EES`).

Speed has not been compared with EES, because EES was not run for this comparison. EES's documented limits are 6,000
equations (Commercial), 12,000 (Professional) and 24,000 (64-bit Professional). LSE has no such limit: on a laptop with
an Intel i5-8365U it reads and solves 24,000 equations in 2 to 4 s and 50,000 in about 4 s, the start of the program included.

---

## 12. License

**LGPL-3.0** (`LICENSE`).
