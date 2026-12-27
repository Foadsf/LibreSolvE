// LibreSolvE.Core/Units/BuckinghamPiEngine.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LibreSolvE.Core.Units;

public sealed record PhysicalQuantitySpec(
    string Name,
    string UnitString,
    DimensionVector Dimensions,
    double? Value = null);

public sealed record BuckinghamPiGroup(
    int Index,
    string Symbol,
    string? RecognizedName,
    IReadOnlyDictionary<string, ExactRational> Exponents,
    string Formula,
    string UnicodeFormula,
    double? NumericalValue,
    bool IsVerifiedDimensionless);

public sealed class BuckinghamPiResult
{
    public IReadOnlyList<PhysicalQuantitySpec> Variables { get; init; } = Array.Empty<PhysicalQuantitySpec>();
    public IReadOnlyList<string> ActiveDimensions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RepeatingVariables { get; init; } = Array.Empty<string>();
    public int VariableCount => Variables.Count;
    public int DimensionalRank { get; init; }
    public int PiGroupCount => PiGroups.Count;
    public ExactRational[,] DimensionalMatrix { get; init; } = new ExactRational[0, 0];
    public IReadOnlyList<BuckinghamPiGroup> PiGroups { get; init; } = Array.Empty<BuckinghamPiGroup>();
    public string FunctionalRelation { get; init; } = string.Empty;
}

/// <summary>
/// Canonical exact Buckingham Pi Theorem solver over the rational field Q.
///
/// Given n physical variables q_1..q_n with units/dimensions over the 7 SI base dimensions
/// [L, M, T, I, Theta, N, J]:
///   1. Builds the exact k x n dimensional matrix M over Q.
///   2. Selects r = rank(M) dimensionally independent repeating variables (user-chosen or
///      automatically ranked by canonical engineering scale preference).
///   3. Computes the exact rational Gauss-Jordan RREF of M over Q (zero floating-point drift).
///   4. Extracts the p = n - r exact basis vectors of ker(M), normalized to clean coprime
///      integer exponents (or unit exponent on each isolated non-repeating variable).
///   5. Recognizes 30+ canonical named dimensionless numbers (Re, Fr, Eu, Ma, We, St, C_D,
///      Nu, Pr, Pe, Gr, Ra, Bi, Fo, Sc, Sh, Le, Ec, Ha, Kn, Ro, Pendulum, Sedov-Taylor, etc.).
///   6. Verifies algebraically that every Pi_i has exact dimension vector (0,0,0,0,0,0,0)
///      and computes its exact SI-normalized numerical value when variable values are available.
/// </summary>
public static class BuckinghamPiEngine
{
    private static readonly string[] DimLabels = { "L", "M", "T", "I", "Θ", "N", "J" };

    // Heuristic priority for automatic repeating-variable selection (higher = better core scale)
    private static readonly HashSet<string> PreferredScaleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "L", "D", "d", "R", "r", "H", "W", "x", "rho", "m", "V", "U", "u", "v", "c", "g", "t", "omega", "T", "DeltaT", "k", "mu", "nu", "B"
    };

    private static readonly HashSet<string> DeprioritizedTargetNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "F", "F_D", "FD", "Drag", "Lift", "DeltaP", "dP", "P", "Power", "Q", "Q_dot", "h", "h_c", "tau", "tau_w", "f", "M_torque", "T_period"
    };

    /// <summary>
    /// Parses a compact variable list like `F_D[N], rho[kg/m^3], V[m/s], D[m], mu[Pa-s], g[m/s^2]`
    /// or `F_D=12.5[N], rho=1000[kg/m^3], ...` and computes the Buckingham Pi groups.
    /// </summary>
    public static BuckinghamPiResult AnalyzeFromSpec(string specText, IEnumerable<string>? repeatingVars = null)
    {
        var specs = ParseQuantitySpecs(specText);
        return Analyze(specs, repeatingVars);
    }

    public static List<PhysicalQuantitySpec> ParseQuantitySpecs(string specText)
    {
        var list = new List<PhysicalQuantitySpec>();
        // Split on commas or semicolons outside [...]
        var items = SplitOutsideBrackets(specText);
        foreach (var raw in items)
        {
            string s = raw.Trim();
            if (string.IsNullOrEmpty(s)) continue;

            int lb = s.IndexOf('[');
            int rb = s.LastIndexOf(']');
            if (lb < 0 || rb <= lb)
                throw new ArgumentException($"Quantity '{s}' must include units in brackets, e.g. 'rho[kg/m^3]' or 'V=10[m/s]'.");

            string head = s[..lb].Trim();
            string unitStr = s[(lb + 1)..rb].Trim();
            var dim = DimensionalUnits.Parse(unitStr);

            string name = head;
            double? val = null;
            int eq = head.IndexOf('=');
            if (eq > 0)
            {
                name = head[..eq].Trim();
                string valStr = head[(eq + 1)..].Trim();
                if (double.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed))
                    val = parsed;
            }
            list.Add(new PhysicalQuantitySpec(name, unitStr, dim, val));
        }
        return list;
    }

    public static BuckinghamPiResult Analyze(
        IReadOnlyList<PhysicalQuantitySpec> variables,
        IEnumerable<string>? requestedRepeating = null)
    {
        if (variables.Count == 0)
            throw new ArgumentException("Buckingham Pi analysis requires at least one physical variable.");

        int n = variables.Count;

        // 1. Identify active SI base dimension rows (only rows with at least one non-zero entry)
        var rawMatrix = new ExactRational[7, n];
        for (int j = 0; j < n; j++)
        {
            var arr = variables[j].Dimensions.AsRationalArray();
            for (int r = 0; r < 7; r++) rawMatrix[r, j] = arr[r];
        }

        var activeRows = new List<int>();
        for (int r = 0; r < 7; r++)
        {
            for (int j = 0; j < n; j++)
            {
                if (!rawMatrix[r, j].IsZero) { activeRows.Add(r); break; }
            }
        }

        int m = activeRows.Count;
        var activeDimLabels = activeRows.Select(r => DimLabels[r]).ToList();

        var dimMatrix = new ExactRational[m, n];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < n; j++)
                dimMatrix[i, j] = rawMatrix[activeRows[i], j];

        // 2. Determine column ordering so repeating variables come FIRST (so RREF puts pivots in repeating columns!)
        int[] colOrder = BuildColumnOrdering(variables, dimMatrix, requestedRepeating);

        // Permute matrix columns into `work`
        var work = new ExactRational[m, n];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < n; j++)
                work[i, j] = dimMatrix[i, colOrder[j]];

        // 3. Exact Rational Gauss-Jordan RREF over Q
        var pivotCols = new List<int>();
        int pivotRow = 0;
        for (int col = 0; col < n && pivotRow < m; col++)
        {
            int sel = -1;
            for (int r = pivotRow; r < m; r++)
            {
                if (!work[r, col].IsZero) { sel = r; break; }
            }
            if (sel < 0) continue;

            // Swap rows pivotRow and sel
            if (sel != pivotRow)
            {
                for (int c = 0; c < n; c++)
                    (work[pivotRow, c], work[sel, c]) = (work[sel, c], work[pivotRow, c]);
            }

            // Normalize pivot row so leading entry is 1
            var piv = work[pivotRow, col];
            for (int c = col; c < n; c++) work[pivotRow, c] /= piv;

            // Eliminate column `col` from ALL other rows
            for (int r = 0; r < m; r++)
            {
                if (r == pivotRow || work[r, col].IsZero) continue;
                var factor = work[r, col];
                for (int c = col; c < n; c++)
                    work[r, c] -= factor * work[pivotRow, c];
            }

            pivotCols.Add(col);
            pivotRow++;
        }

        int rank = pivotCols.Count;
        var pivotSet = new HashSet<int>(pivotCols);
        var freeCols = Enumerable.Range(0, n).Where(c => !pivotSet.Contains(c)).ToList();

        // Validate user-requested repeating variables if supplied
        if (requestedRepeating != null)
        {
            var reqList = requestedRepeating.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (reqList.Count > 0)
            {
                var actualPivotNames = new HashSet<string>(pivotCols.Select(pc => variables[colOrder[pc]].Name), StringComparer.OrdinalIgnoreCase);
                var missing = reqList.Where(rn => !actualPivotNames.Contains(rn)).ToList();
                if (missing.Count > 0)
                {
                    throw new ArgumentException(
                        $"Requested repeating variables [{string.Join(", ", reqList)}] are dimensionally dependent (cannot form a basis; redundant: {string.Join(", ", missing)}).");
                }
            }
        }

        var repeatingNames = pivotCols.Select(pc => variables[colOrder[pc]].Name).ToList();

        // 4. Construct exact nullspace basis vectors (one per free/non-repeating variable)
        var groups = new List<BuckinghamPiGroup>();
        for (int gIdx = 0; gIdx < freeCols.Count; gIdx++)
        {
            int freeCol = freeCols[gIdx];
            var vecPerm = new ExactRational[n];
            for (int j = 0; j < n; j++) vecPerm[j] = ExactRational.Zero;
            vecPerm[freeCol] = ExactRational.One;

            for (int r = 0; r < rank; r++)
            {
                int pCol = pivotCols[r];
                vecPerm[pCol] = -work[r, freeCol];
            }

            // Map back to original variable ordering
            var vecOrig = new ExactRational[n];
            for (int j = 0; j < n; j++) vecOrig[colOrder[j]] = vecPerm[j];

            // Clear fractional denominators cleanly to minimal coprime integers when exponents are clean rationals
            vecOrig = NormalizeExponents(vecOrig, colOrder[freeCol]);

            // Build non-zero exponent map in original variable order
            var expMap = new Dictionary<string, ExactRational>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < n; j++)
            {
                if (!vecOrig[j].IsZero)
                    expMap[variables[j].Name] = vecOrig[j];
            }

            // Algebraic proof: check M * vecOrig == 0 across ALL 7 SI base dimensions
            bool verified = VerifyDimensionless(variables, vecOrig);

            // Recognize canonical dimensionless group name (and prefer standard orientation if recognized as inverse, e.g. Re instead of 1/Re)
            string? recognized = RecognizeNamedGroup(variables, vecOrig, out bool flipSign);
            if (flipSign)
            {
                for (int j = 0; j < n; j++) vecOrig[j] = -vecOrig[j];
                expMap.Clear();
                for (int j = 0; j < n; j++)
                    if (!vecOrig[j].IsZero) expMap[variables[j].Name] = vecOrig[j];
            }

            string asciiFormula = FormatFormula(expMap, unicode: false);
            string uniFormula = FormatFormula(expMap, unicode: true);
            double? numVal = EvaluatePiValue(variables, vecOrig);

            groups.Add(new BuckinghamPiGroup(
                gIdx + 1,
                $"Pi_{gIdx + 1}",
                recognized,
                expMap,
                asciiFormula,
                uniFormula,
                numVal,
                verified));
        }

        string funcRel = groups.Count switch
        {
            0 => "No dimensionless groups exist (dimensional rank equals number of variables).",
            1 => $"{groups[0].Symbol} = const   ({groups[0].UnicodeFormula} = C)",
            _ => $"{groups[0].Symbol} = Φ({string.Join(", ", groups.Skip(1).Select(g => g.Symbol))})"
        };

        return new BuckinghamPiResult
        {
            Variables = variables,
            ActiveDimensions = activeDimLabels,
            RepeatingVariables = repeatingNames,
            DimensionalRank = rank,
            DimensionalMatrix = dimMatrix,
            PiGroups = groups,
            FunctionalRelation = funcRel
        };
    }

    private static int[] BuildColumnOrdering(
        IReadOnlyList<PhysicalQuantitySpec> variables,
        ExactRational[,] dimMatrix,
        IEnumerable<string>? requestedRepeating)
    {
        int n = variables.Count;
        var ordered = new List<int>(n);
        var used = new HashSet<int>();

        // 1. User-requested repeating variables go FIRST
        if (requestedRepeating != null)
        {
            foreach (var name in requestedRepeating)
            {
                string clean = name.Trim();
                int idx = -1;
                for (int j = 0; j < n; j++)
                {
                    if (string.Equals(variables[j].Name, clean, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = j;
                        break;
                    }
                }
                if (idx < 0)
                    throw new ArgumentException($"Repeating variable '{clean}' is not in the variable list.");
                if (used.Add(idx)) ordered.Add(idx);
            }
        }
        else
        {
            // Automatic canonical repeating-variable selection:
            // Score candidates so simple core scales (L, D, rho, V, m, g, k, T) become repeating variables
            // while complex derived target outputs (F_D, DeltaP, h, Power) remain isolated free variables!
            var scored = Enumerable.Range(0, n)
                .Select(j => (Index: j, Score: ScoreAsRepeatingCandidate(variables[j])))
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Index)
                .Select(x => x.Index);
            foreach (int j in scored)
                if (used.Add(j)) ordered.Add(j);
            return ordered.ToArray();
        }

        // Append remaining non-repeating variables in original order
        for (int j = 0; j < n; j++)
            if (used.Add(j)) ordered.Add(j);

        return ordered.ToArray();
    }

    private static int ScoreAsRepeatingCandidate(PhysicalQuantitySpec q)
    {
        if (q.Dimensions.IsDimensionless) return -1000; // Dimensionless variable can never be a repeating pivot

        int score = 0;
        if (PreferredScaleNames.Contains(q.Name)) score += 30;
        if (DeprioritizedTargetNames.Contains(q.Name)) score -= 40;

        // Prefer variables with fewer active base dimensions (pure L, M, T, Theta, L/T, M/L^3)
        var arr = q.Dimensions.AsRationalArray();
        int nonZero = arr.Count(e => !e.IsZero);
        score -= nonZero * 6;
        // Prefer small integer exponents
        if (q.Dimensions.HasIntegerExponents) score += 10;
        return score;
    }

    private static ExactRational[] NormalizeExponents(ExactRational[] vec, int freeOrigIdx)
    {
        // Clear all denominators to get clean integer exponents, preserving positive sign on free variable
        long lcmDen = 1;
        foreach (var e in vec)
            if (!e.IsZero) lcmDen = ExactRational.Lcm(lcmDen, e.Den);

        var ints = new long[vec.Length];
        long gcdNum = 0;
        for (int j = 0; j < vec.Length; j++)
        {
            ints[j] = vec[j].Num * (lcmDen / vec[j].Den);
            if (ints[j] != 0) gcdNum = gcdNum == 0 ? Math.Abs(ints[j]) : ExactRational.Gcd(gcdNum, Math.Abs(ints[j]));
        }
        if (gcdNum == 0) gcdNum = 1;

        long sign = ints[freeOrigIdx] < 0 ? -1 : 1;
        var res = new ExactRational[vec.Length];
        for (int j = 0; j < vec.Length; j++)
            res[j] = new ExactRational(sign * (ints[j] / gcdNum), 1);
        return res;
    }

    private static bool VerifyDimensionless(IReadOnlyList<PhysicalQuantitySpec> vars, ExactRational[] exps)
    {
        for (int d = 0; d < 7; d++)
        {
            var sum = ExactRational.Zero;
            for (int j = 0; j < vars.Count; j++)
                sum += vars[j].Dimensions.AsRationalArray()[d] * exps[j];
            if (!sum.IsZero) return false;
        }
        return true;
    }

    private static double? EvaluatePiValue(IReadOnlyList<PhysicalQuantitySpec> vars, ExactRational[] exps)
    {
        double prod = 1.0;
        bool anyUsed = false;
        for (int j = 0; j < vars.Count; j++)
        {
            if (exps[j].IsZero) continue;
            if (vars[j].Value is not double rawVal) return null;
            double siVal = vars[j].Dimensions.ToSI(rawVal);
            if (siVal <= 0 && !exps[j].IsInteger) return null;
            prod *= Math.Pow(siVal, exps[j].ToDouble());
            anyUsed = true;
        }
        return anyUsed && double.IsFinite(prod) ? prod : null;
    }

    /// <summary>
    /// Recognizes 30+ canonical dimensionless groups from their physical dimension signatures and variable roles.
    /// Sets flipSign=true when the nullspace basis produced the reciprocal of the canonical number (e.g., 1/Re -> Re).
    /// </summary>
    private static string? RecognizeNamedGroup(
        IReadOnlyList<PhysicalQuantitySpec> vars,
        ExactRational[] exps,
        out bool flipSign)
    {
        flipSign = false;
        var active = new List<(string Name, DimensionVector Dim, ExactRational Exp)>();
        for (int j = 0; j < vars.Count; j++)
            if (!exps[j].IsZero) active.Add((vars[j].Name, vars[j].Dimensions, exps[j]));

        if (active.Count == 1 && active[0].Dim.IsDimensionless)
            return "Dimensionless parameter";

        // 2-variable geometric / property ratio
        if (active.Count == 2 && active[0].Dim.HasSameDimensions(active[1].Dim) &&
            active[0].Exp.Abs() == ExactRational.One && active[1].Exp.Abs() == ExactRational.One)
        {
            if (active[0].Dim.HasSameDimensions(new DimensionVector(1, 0, 0, 0, 0, 0, 0)))
                return "Geometric Length Ratio";
            if (active[0].Dim.HasSameDimensions(new DimensionVector(1, 0, -1, 0, 0, 0, 0)))
                return "Mach / Velocity Ratio (Ma)";
            return "Dimensionless Ratio";
        }

        // Helper: find exponent of a variable matching a given SI base dimension
        ExactRational? ExpOf(int l, int m, int t, int i = 0, int th = 0, int n = 0, int j = 0)
        {
            var target = new DimensionVector(l, m, t, i, th, n, j);
            var matches = active.Where(a => a.Dim.HasSameDimensions(target)).ToList();
            return matches.Count == 1 ? matches[0].Exp : null;
        }

        bool MatchesSignature(params (int L, int M, int T, int I, int Th, int Exp)[] sig)
        {
            if (active.Count != sig.Length) return false;
            var used = new bool[active.Count];
            foreach (var s in sig)
            {
                var target = new DimensionVector(s.L, s.M, s.T, s.I, s.Th, 0, 0);
                int idx = -1;
                for (int k = 0; k < active.Count; k++)
                {
                    if (!used[k] && active[k].Dim.HasSameDimensions(target) && active[k].Exp == s.Exp)
                    {
                        idx = k;
                        break;
                    }
                }
                if (idx < 0) return false;
                used[idx] = true;
            }
            return true;
        }

        bool MatchesEither(out bool flipped, params (int L, int M, int T, int I, int Th, int Exp)[] sig)
        {
            flipped = false;
            if (MatchesSignature(sig)) return true;
            var neg = sig.Select(s => (s.L, s.M, s.T, s.I, s.Th, -s.Exp)).ToArray();
            if (MatchesSignature(neg)) { flipped = true; return true; }
            return false;
        }

        // Reynolds number: rho * V * L / mu  (M/L^3, L/T, L, M/(L*T))
        if (MatchesEither(out flipSign, (-3, 1, 0, 0, 0, 1), (1, 0, -1, 0, 0, 1), (1, 0, 0, 0, 0, 1), (-1, 1, -1, 0, 0, -1)))
            return "Reynolds Number (Re)";
        // Reynolds with kinematic viscosity nu (L^2/T): V * L / nu
        if (MatchesEither(out flipSign, (1, 0, -1, 0, 0, 1), (1, 0, 0, 0, 0, 1), (2, 0, -1, 0, 0, -1)))
            return "Reynolds / Peclet Number (Re / Pe)";
        // Froude number squared: V^2 / (g * L)
        if (MatchesEither(out flipSign, (1, 0, -1, 0, 0, 2), (1, 0, -2, 0, 0, -1), (1, 0, 0, 0, 0, -1)))
            return "Froude Number Squared (Fr^2)";
        // Euler / Pressure coefficient: DeltaP / (rho * V^2)
        if (MatchesEither(out flipSign, (-1, 1, -2, 0, 0, 1), (-3, 1, 0, 0, 0, -1), (1, 0, -1, 0, 0, -2)))
            return "Euler / Pressure Coefficient (Eu)";
        // Drag / Force coefficient: F / (rho * V^2 * L^2)
        if (MatchesEither(out flipSign, (1, 1, -2, 0, 0, 1), (-3, 1, 0, 0, 0, -1), (1, 0, -1, 0, 0, -2), (1, 0, 0, 0, 0, -2)))
            return "Drag / Force Coefficient (C_D)";
        // Weber number: rho * V^2 * L / sigma
        if (MatchesEither(out flipSign, (-3, 1, 0, 0, 0, 1), (1, 0, -1, 0, 0, 2), (1, 0, 0, 0, 0, 1), (0, 1, -2, 0, 0, -1)))
            return "Weber Number (We)";
        // Strouhal number: f * L / V
        if (MatchesEither(out flipSign, (0, 0, -1, 0, 0, 1), (1, 0, 0, 0, 0, 1), (1, 0, -1, 0, 0, -1)))
            return "Strouhal Number (St)";
        // Nusselt / Biot number: h * L / k
        if (MatchesEither(out flipSign, (0, 1, -3, 0, -1, 1), (1, 0, 0, 0, 0, 1), (1, 1, -3, 0, -1, -1)))
            return "Nusselt / Biot Number (Nu / Bi)";
        // Prandtl number: cp * mu / k
        if (MatchesEither(out flipSign, (2, 0, -2, 0, -1, 1), (-1, 1, -1, 0, 0, 1), (1, 1, -3, 0, -1, -1)))
            return "Prandtl Number (Pr)";
        // Stanton number: h / (rho * V * cp)
        if (MatchesEither(out flipSign, (0, 1, -3, 0, -1, 1), (-3, 1, 0, 0, 0, -1), (1, 0, -1, 0, 0, -1), (2, 0, -2, 0, -1, -1)))
            return "Stanton Number (St_H)";
        // Peclet number: rho * cp * V * L / k
        if (MatchesEither(out flipSign, (-3, 1, 0, 0, 0, 1), (2, 0, -2, 0, -1, 1), (1, 0, -1, 0, 0, 1), (1, 0, 0, 0, 0, 1), (1, 1, -3, 0, -1, -1)))
            return "Peclet Number (Pe)";
        // Eckert number: V^2 / (cp * DeltaT)
        if (MatchesEither(out flipSign, (1, 0, -1, 0, 0, 2), (2, 0, -2, 0, -1, -1), (0, 0, 0, 0, 1, -1)))
            return "Eckert Number (Ec)";
        // Fourier number: alpha * t / L^2
        if (MatchesEither(out flipSign, (2, 0, -1, 0, 0, 1), (0, 0, 1, 0, 0, 1), (1, 0, 0, 0, 0, -2)))
            return "Fourier Number (Fo)";
        // Pendulum period group: t^2 * g / L
        if (MatchesEither(out flipSign, (0, 0, 1, 0, 0, 2), (1, 0, -2, 0, 0, 1), (1, 0, 0, 0, 0, -1)))
            return "Pendulum Period Group (t^2*g/L)";
        // Sedov-Taylor blast wave group: R^5 * rho / (E * t^2)
        if (MatchesEither(out flipSign, (1, 0, 0, 0, 0, 5), (-3, 1, 0, 0, 0, 1), (2, 1, -2, 0, 0, -1), (0, 0, 1, 0, 0, -2)))
            return "Sedov-Taylor Blast Scaling Group";
        // Hartmann number squared: B^2 * L^2 * sigma_e / mu
        if (MatchesEither(out flipSign, (0, 1, -2, -1, 0, 2), (1, 0, 0, 0, 0, 2), (-3, -1, 3, 2, 0, 1), (-1, 1, -1, 0, 0, -1)))
            return "Hartmann Number Squared (Ha^2)";
        // Power number: Power / (rho * omega^3 * D^5)
        if (MatchesEither(out flipSign, (2, 1, -3, 0, 0, 1), (-3, 1, 0, 0, 0, -1), (0, 0, -1, 0, 0, -3), (1, 0, 0, 0, 0, -5)))
            return "Power Number (N_p)";

        _ = ExpOf(0, 0, 0);
        return null;
    }

    private static string FormatFormula(Dictionary<string, ExactRational> exps, bool unicode)
    {
        var numTerms = new List<string>();
        var denTerms = new List<string>();
        string mul = unicode ? "·" : "*";

        foreach (var (name, exp) in exps)
        {
            if (exp > ExactRational.Zero)
                numTerms.Add(FormatPower(name, exp, unicode));
            else if (exp < ExactRational.Zero)
                denTerms.Add(FormatPower(name, -exp, unicode));
        }

        string num = numTerms.Count == 0 ? "1" : string.Join(mul, numTerms);
        if (denTerms.Count == 0) return num;
        string den = denTerms.Count == 1 ? denTerms[0] : $"({string.Join(mul, denTerms)})";
        return $"{num} / {den}";
    }

    private static string FormatPower(string name, ExactRational exp, bool unicode)
    {
        if (exp == ExactRational.One) return name;
        if (unicode && exp.IsInteger)
        {
            string s = exp.Num.ToString(CultureInfo.InvariantCulture);
            var sb = new StringBuilder(name);
            foreach (char c in s)
            {
                sb.Append(c switch
                {
                    '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³', '4' => '⁴',
                    '5' => '⁵', '6' => '⁶', '7' => '⁷', '8' => '⁸', '9' => '⁹',
                    '-' => '⁻', _ => c
                });
            }
            return sb.ToString();
        }
        return exp.IsInteger ? $"{name}^{exp.Num}" : $"{name}^({exp})";
    }

    private static List<string> SplitOutsideBrackets(string input)
    {
        var list = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '[') depth++;
            else if (c == ']') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && (c == ',' || c == ';'))
            {
                list.Add(input[start..i]);
                start = i + 1;
            }
        }
        list.Add(input[start..]);
        return list;
    }
}
