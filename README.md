# LibreSolvE

[![License: LGPL v3](https://img.shields.io/badge/License-LGPL_v3-blue.svg)](https://www.gnu.org/licenses/lgpl-3.0)
[![Version](https://img.shields.io/badge/Version-2.5.0-0ea5e9.svg)](https://github.com/Foadsf/LibreSolvE/releases)

**LibreSolvE** is a Free, Libre, and Open Source (FLOSS) Engineering Equation Solver: a superset of F-Chart's **Engineering Equation Solver (EES)** specification. It is **one portable program, `lse`**, for each platform: window app, terminal app and command line in a single file, with nothing to install.

## Key capabilities

- **EES files as they are.** Opens and solves binary `.EES` and compressed `.EEZ` files with their guesses, limits, units, unit system, lookup tables, Parametric Tables and Diagram window inputs. Saving changes only what you edited: plots, tables and diagrams are written back byte for byte. `$Include` puts the equations of an `.EES`, `.EEZ`, `.LIB` or text file into a model.
- **EES's language.** Equations in any order, `FUNCTION`, `PROCEDURE`, `SUBPROGRAM`, `MODULE`, `DUPLICATE`, arrays, strings, complex numbers, inline `[units]`, comments with `{ }`, `" "` and `//`, and the `$` directives in [`COMPATIBILITY.md`](COMPATIBILITY.md). EES's own `.LIB` and `.LKT` libraries load from an EES `Userlib` folder that you choose with File > Load Library, `lse --library <folder>` or `LSE_USERLIB_DIR`. An error in a function names its line and the chain of calls that led there.
- **Equations.** Nonlinear systems are split into the smallest blocks that can be solved in turn, each with a sparse Newton method and fallbacks. Loops of substitutions that need good guess values elsewhere are reduced to the few variables that close them. A result that does not satisfy the equations is reported as a failure, never as a solution.
- **Differential equations.** `Integral` for coupled ODE and DAE systems, with an adaptive Runge-Kutta pair, a stiff implicit SDIRK4 method, and EES's trapezoidal method with Richardson extrapolation. Systems of nonlinear partial differential equations in one, two or three space dimensions, steady or in time, with `{$PDE ...}`.
- **Units.** Dimensional checks of every equation with exact rational exponents, inference of missing units, optional automatic conversion (`$AutoUnits`), and Buckingham Pi analysis.
- **Properties.** 136 real fluids and mixtures with Helmholtz equations of state (IAPWS-95 for water), 107 liquids and brines, 2041 ideal gases from the NASA Glenn database, moist air, LiBr-water and ammonia-water, and solids, all without native DLLs. Models that call their own Windows DLLs run too, on Linux with Wine.
- **Analysis.** Parametric Tables (F3), Min/Max with golden section, quadratic, DIRECT, simplex, variable metric and genetic methods (F4), Min/Max Tables (F5), uncertainty propagation (F6) and its table (F7), curve fits, plots, and HTML and LaTeX reports. In the Report window you write your own report around values, tables, equations and plots that follow the solution, and save it as PDF or HTML. The plots stored in an `.EES` file are drawn in all three front ends; `lse plots` saves them as SVG.
- **Preferences.** Library folders, the unit system of new models, EES's Default Info by first letter, font, theme and autosave are kept for the next start. After a crash the apps offer the autosaved copy. File > Load Library uses a folder of EES libraries at once.
- **Macros and files.** EES macros (`.emf`) are written and played in the macro window of the apps (File > Open or Create Macro) and play with `lse macro`. `$Export`, `$Import`, `$SaveTable`, `$CopyToLookup`, `$StopCriteria` and `$RunMacroAfter` are carried out. Macros read and write `.xlsx` and `.docx` files directly, without Excel or Word.
- **Three front ends, one engine.** The window app and the terminal app have EES's menus and function keys. Texts and drawings on plots are edited with the mouse. Key variables, colours in tables and the unit check of single equations are there as in EES. Both open, use and edit Diagram windows (in the terminal: Ctrl+D, then F4) with groups, order, rotation and undo; the window app also aligns, and adds polygons and pictures. Both create and edit Parametric tables, Lookup tables and arrays, show the Computational Flow and purge unused variables. Numbers have EES's formats, times and dates among them, in the Solution window, tables, plots and diagrams. Variable Info has the settings of `$VarInfo` lines too. The command line writes text, JSON and CSV.

| Key | Command | Key | Command |
|---|---|---|---|
| `F2` | Solve | `F8` | Check units |
| `F3`, `Shift+F3` | Solve table, some of its runs | `F9` | Variable information |
| `F4` | Min/Max | `F10` | Formatted equations |
| `F5` | Min/Max table | `F11` | Residuals |
| `F6` | Uncertainty propagation | `F12` | Find next |
| `F7` | Uncertainty table | `Esc` | Stop a calculation |

## How well it matches EES

LibreSolvE was compared with the solutions that EES itself saved in EES's 143 example files, at a relative tolerance of 0.001 and without EES's own libraries. 82 files agree in every variable, 19 differ in at least one, 25 are not solved by a plain Solve, 13 hold no solution to compare with, and in 4 the saved values do not satisfy the file's own equations. In 21 of the 25, a Parametric Table or Min/Max supplies an input, so they are solved with F3 or F4 instead. [`COMPATIBILITY.md`](COMPATIBILITY.md) gives the reason for each group and lists what is missing.

Speed has not been compared with EES. `lse bench 10000`, a coupled grid of 10,000 equations, takes about 1.4 s on a laptop. Half of the EES examples solve in less than 8 ms once the program runs, and the slowest takes 0.2 s.

## One portable program

Download the file for your computer from [GitHub Releases](https://github.com/Foadsf/LibreSolvE/releases). There is no installer, no archive and no .NET runtime to install.

| Platform | Program |
|---|---|
| Windows x64 | `lse-win-x64.exe` |
| Windows ARM64 | `lse-win-arm64.exe` |
| Linux x64 (glibc) | `lse-linux-x64` |
| Linux ARM64 (glibc) | `lse-linux-arm64` |
| Alpine Linux (musl) x64 | `lse-linux-musl-x64` |
| Alpine Linux (musl) ARM64, without the window app | `lse-linux-musl-arm64` |
| macOS Intel | `lse-osx-x64` |
| macOS Apple Silicon | `lse-osx-arm64` |

How it is started decides what opens. You can rename the file; the table calls it `lse`.

| Start | Opens |
|---|---|
| Double click, or Enter, in a file manager | The window app |
| `lse` in a terminal | The terminal app |
| `lse model.ees`, with a relative or absolute path | Nothing: solves the file and prints the solution |
| `lse --gui [model.ees]` | The window app, from anywhere |
| `lse --tui [model.ees]` | The terminal app, from anywhere |
| On Windows, a model dropped on the program or opened with it | The window app with that model |

- On Linux and macOS, allow the file to run first: `chmod +x lse-linux-x64`.
- Alpine needs two packages: `apk add libstdc++ icu-libs`.
- For "Open With" on Linux, use the command `lse --gui`.
- macOS runs a double-clicked program in a Terminal window. LibreSolvE recognises that, opens the window app and leaves the Terminal window free to close.
- Before Windows 11 24H2, a console window can appear for a moment at a double click.
- The first start puts two graphics libraries (10 MB) in a `.net` folder: in your home folder, or in the temporary folder on Windows.

## Quick Start

```bash
# Natively run, extract, or losslessly modify real F-Chart binary .EES and .EEZ files
lse rankine.ees --set "P[2]=60"
lse extract-ees rankine.ees -o rankine_plain.ees
lse patch-ees rankine.ees rankine_plain.ees -o rankine_modified.ees
lse export-ees examples/025_RankineCycle_Steam_IAPWS97.lse -o rankine.eez

# Solve a Vapor Compression Cycle with P-h vapor dome & export standalone HTML report
lse examples/037_VaporCompressionCycle_R134a_PhDiagram.lse --blocks --report vcr_report.html

# Look up properties from the command line
lse prop Water T=500 P=8000

# Perform exact Buckingham Pi dimensional analysis
lse pi "DeltaP[Pa], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], L[m]"

# Fit an engineering correlation curve with R^2 and RMSE
lse fit "1,2,3,4,5" "2.1,5.9,11.8,20.2,30.1" --model poly2

# Solve a Parametric Table stored in an EES file, and compare a solution with the one EES saved
lse Rankine.ees --solve-table
lse verify-ees Rankine.ees --verbose

# Solve a native binary F-Chart .EES file directly, or convert/export round-trip
lse BasicEqn.EES --blocks
lse convert-ees BasicEqn.EES -o BasicEqn.lse
lse export-ees BasicEqn.lse -o BasicEqn_out.ees

# Vary two variables to maximize a third
lse model.lse --maximize "eta:P_boiler=2000..15000,T_superheat=350..600" --opt-algo direct

# Solve an ODE with EES's trapezoidal method and Richardson extrapolation
lse ode.lse --ode-method trap

# Solve a 2D coupled nonlinear elliptic PDE (450 unknowns)
lse examples/033_Coupled2DNonlinearEllipticPDE.lse --blocks

# Solve a nonlinear 3D conduction problem (2,431 grid points) and save its plots
lse examples/040_3DRoomConduction_VariableConductivity.lse --plot-dir plots

# Save the plots stored in an EES file, and play an EES macro on a model
lse plots Rankine.ees -o plots
lse macro cycle.emf model.ees

# List the functions and procedures in a Windows DLL that was compiled for EES
lse dll my_functions.dll

# Open a model in the terminal app
lse --tui examples/031_BurgersNonlinearPDE_ColeHopf.lse

# Open a model in the window app
lse --gui examples/037_VaporCompressionCycle_R134a_PhDiagram.lse
```

## Documentation

- [`GRAMMAR.ebnf`](GRAMMAR.ebnf): Formal ISO/IEC 14977 EBNF grammar specification
- [`COMPATIBILITY.md`](COMPATIBILITY.md): Normative bidirectional EES compatibility contract
- [`SYNTAX_AUDIT.md`](SYNTAX_AUDIT.md): Canonical audit of deviations across real EES, LibreSolvE, and EngineeringSuite

## Build

```bash
dotnet publish LibreSolvE.CLI -c Release -r linux-x64 -o out
```

This makes the one program, `out/lse`. Other platforms are `win-x64`, `win-arm64`, `linux-arm64`, `linux-musl-x64`, `linux-musl-arm64`, `osx-x64` and `osx-arm64`.

## Tests

```bash
dotnet test LibreSolvE.Conformance -c Release
```

EES's example files belong to F-Chart and are not in this repository. Eighteen tests need them and are reported as skipped until `EES_CORPUS_DIR` points at the `Userlib/Examples` folder of an EES installation.

## License

GNU Lesser General Public License v3.0 ([`LICENSE`](LICENSE)).

The fluid data from CoolProp and NASA are covered by [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
