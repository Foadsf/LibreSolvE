# Canonical EES Syntax Audit: Real EES vs LibreSolvE vs EngineeringSuite

This document records the canonical diagnosis of syntax and semantic deviations
across our two FLOSS EES-inspired repositories (`Foadsf/LibreSolvE` and
`Foadsf/engineeringsuite`), verified directly against F-Chart's primary
documentation:

- `EES-manual.pdf` (F-Chart Software, 237 pp., Ch. 1, 2, 4, 5, 6, 7)
- `Appendix_G.pdf` (Klein & Nellis, Numerical Solution to ODEs, Section G.5)
- `mep460.pdf` and `MIT_EES_intro1.pdf` (modern EES teaching corpora)

---

## 1. Master Deviation Matrix

| # | Construct | Real EES Specification (Primary Source) | `LibreSolvE` (v0.3-alpha) | `Foadsf/engineeringsuite` (`.ris`) | Canonical Resolution in `LibreSolvE` v1.0 |
|---|---|---|---|---|---|
| 1 | **Comments** | `{ ... }` (nestable, hidden in Formatted Eqns) and `" ... "` (shown in Formatted Eqns). No `/* */` (`EES-manual.pdf` Ch. 1 Rule 3). `//` to the end of the line since EES 9.988. | `COMMENT_BRACE` broke on nested `{ { ... } }`; examples 007–024 contained invalid `//`. | Uses Java/C `/* ... */` and `/** ... */` (`examples/*.ris`). | Recursive nested `{ ... }` and `" ... "` in `EesLexer.g4`; `//` accepted as in current EES; examples 007–024 migrated; `lse import-ris` converts `/* */` → `{ }`. |
| 2 | **Assignment `:=` vs Equality `=`** | Main scope & `MODULE`/`SUBPROGRAM` use `=` only (`:=` is syntax error). `FUNCTION`/`PROCEDURE` use `:=` sequentially (`EES-manual.pdf` Ch. 5). | Rejected `:=` at main scope, but lacked `FUNCTION`/`PROCEDURE`; examples 007–024 still used `:=` at main scope. | Uses `=` only; lacks `FUNCTION`/`PROCEDURE`. | Full `FUNCTION`, `PROCEDURE`, `SUBPROGRAM`, `MODULE`, `CALL` with strict scope enforcement (`:=` valid in functions/procedures, rejected at main scope). All examples migrated. |
| 3 | **Unary minus & power precedence** | `-2^2 = -(2^2) = -4`; `2^-3 = 0.125`; `^` and `**` right-associative. | `UnaryMinusExpr` sat ABOVE `PowExpr`, parsing `-2^2` as `(-2)^2 = +4`! Also lacked unary `+`. | Delegated to Symja/Matheclipse. | Fixed precedence in `EesParser.g4`: `unaryExpr : (PLUS\|MINUS) unaryExpr \| powerExpr; powerExpr : primary (POW unaryExpr)?;`. |
| 4 | **Inline units `[unit]` vs Arrays `X[i]`** | `50 [C]`, `0.1 [kg/s]` attach to numeric literals; `X[5]`, `Y[i,j]`, `err[1..M]` attach to identifiers (`EES-manual.pdf` p. 29; `mep460`). | `UNIT_ANNOTATION : '[' ~[\r\n\]]+ ']' -> channel(HIDDEN)` swallowed ALL brackets, breaking `X[5]` arrays! | No unit annotations; uses `[...]` for Symja math functions (`Log[x]`)! | Context-aware lexer predicate `{_lastNonHiddenType == NUMBER}?` emits `UNIT_ANNOTATION` onto `NumberNode` ONLY after `NUMBER`; `ID[...]` cleanly lexes `LBRACK ... RBRACK` for arrays & ranges `X[1..N]`. |
| 5 | **Thermophysical property calls** | `h = Enthalpy(R134a, T=50, P=700)` or `Enthalpy('Water', T=100, P=101.325)` with named `key=expr` args (`EES-manual.pdf` p. 12). | Parser could not parse `key=expr` named arguments; zero property functions implemented. | Procedural dot-call mutating first arg: `Air.Enthalpy(Result_H, Input_T)` (`04_Thermodynamics.ris`). | Named keyword arguments in `EesParser.g4`; Helmholtz equations of state, NASA Glenn polynomials and ASHRAE psychrometrics; `lse import-ris` translates `Fluid.Prop(out, T)` → `out = Prop('Fluid', T=T)`. |
| 6 | **Math function syntax & names** | `ln(x)`, `log10(x)`, `sin(x)`, `arcsin(x)`, `if(A,B,X,Y,Z)` (5-arg), `step(x)`, `erf(x)`, `erfc(x)`, `pi` built-in (`EES-manual.pdf` Ch. 4). | Only 3-arg `IF`, missing `arcsin/arccos/arctan`, `erf/erfc`, `step`, `sum/product`, `pi` constant. | Mathematica/Symja brackets `Log[DeltaT1/DeltaT2]` (`08_HeatExchangerLMTD.ris`). | Complete EES Ch. 4 math library (both 5-arg EES `IF` and 3-arg convenience `IF`, `ArcSin`/`ASin`, `$UnitSystem Deg/Rad` support, `SUM`/`PRODUCT`, `ERF`/`ERFC`/`STEP`/`BESSEL*`, `pi`/`g#`/`R#`). `lse import-ris` translates `Log[...]` → `LN(...)`. |
| 7 | **`$IntegralAutoStep` directive** | **CONFIRMED REAL EES**: `$IntegralAutoStep Vary=1 Min=5 Max=2000 Reduce=1e-1 Increase=1e-3` (`Appendix_G.pdf` §G.5). | Previously misclassified as "UNCONFIRMED" in `COMPATIBILITY.md` because `Appendix_G.pdf` had not been checked. | No ODE solver or `$Integral*` directives. | Confirmed & whitelisted in `COMPATIBILITY.md`; wired directly into coupled RK45 adaptive ODE integrator. |
| 8 | **`Integral(...)` initial conditions** | `y = y_ini + Integral(dydt, t, 0, t_sim [, Dt])` (`Appendix_G.pdf` Eq. G-23 & §G.5). | Relied on non-EES magic `x_initial` naming convention and failed on coupled multi-ODE systems. | Not supported. | Supports canonical `y = y0 + Integral(...)` AND `y = Integral(...)` (with optional `y_initial` fallback) for arbitrary coupled multi-variable ODE/DAE systems! |
| 9 | **`PLOT` statement** | No `PLOT` statement exists in EES (plotting is GUI-driven). | Previously in main grammar; moved to comment channel `{$PLOT ...}` in v0.3-alpha, but examples 008–019 still had bare `PLOT`. | Separate Mathematics tab only. | Bare top-level `PLOT` remains a strict syntax error; `{$PLOT ...}` works in comments across CLI, TUI, and GUI; examples 008–019 migrated. |
| 10 | **Guess values & bounds** | Variable Info dialog / `.var` file / `$VarInfo` directive (`EES-manual.pdf` Ch. 2 & 7). | CLI flags only; no in-file syntax. | Non-standard footer `@$@%@EndOfEquationData@$@%@` (`08_HeatExchangerLMTD.ris`). | Supports EES `$VarInfo` directive AND comment-channel `{$GUESS var=val}` / `{$BOUNDS var=[lo,hi]}` + interactive GUI/TUI Variable Info editor; `lse import-ris` converts footer guesses to `{$GUESS ...}`. |
| 11 | **Control flow & array loops** | `DUPLICATE i=1,N ... END`, `IF/THEN/ELSE/ENDIF`, `REPEAT/UNTIL`, `GOTO`, `CALL ERROR(...)`, `SUM`, `PRODUCT` (`EES-manual.pdf` Ch. 5 & `Appendix_G.pdf`). | Not implemented. | Not implemented. | Fully implemented in `EesLexer.g4`, `EesParser.g4`, AST, and `StatementExecutor`. |
| 12 | **`CONVERT` / `CONVERTTEMP` quotes** | Single quotes around unit names are optional: both `Convert('ft', 'm')` and `Convert(ft^2/s^2, Btu/lbm)` are valid (`EES-manual.pdf` p. 116 & p. 143). | Required single-quoted string literals only. | Not supported. | Both quoted (`CONVERT('ft','m')`) and unquoted (`CONVERT(ft^2/s^2, Btu/lbm)`) forms supported seamlessly! |

---

## 2. Migrating `Foadsf/engineeringsuite` (`.ris`) Files Canonically

LibreSolvE ships a built-in converter:

```bash
lse import-ris path/to/model.ris -o model.lse
```

It canonically transforms every `engineeringsuite` deviation into strict EES-compatible `.lse`:
1. `/* ... */` and `/** ... */` comments → `{ ... }` / `" ... "`
2. `Log[...]`, `Sin[...]`, `Cos[...]`, `Exp[...]`, `Sqrt[...]` → `LN(...)`, `SIN(...)`, `COS(...)`, `EXP(...)`, `SQRT(...)`
3. `Fluid.Property(outVar, inVar)` → `outVar = Property('Fluid', T=inVar)`
4. `@$@%@EndOfEquationData@$@%@` initial-guess footer → `{$GUESS var = val}` comment directives (invisible to real EES, parsed by LibreSolvE).
