// LibreSolvE.Core/Pde/PdeDiscretizer.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Pde;

public sealed record SpatialAxisSpec(
    string Name,
    ExpressionNode MinExpr,
    ExpressionNode MaxExpr,
    ExpressionNode CountExpr,
    bool Periodic = false);

public sealed record TimeAxisSpec(
    string Name,
    ExpressionNode StartExpr,
    ExpressionNode EndExpr,
    double OutputStep,
    OdeIntegrationMethod Method);

public sealed record BoundaryConditionSpec(
    string AxisOrAll,          // e.g. "x", "y", or "boundary"
    string Side,               // "min", "max", "all", "periodic"
    string? TargetField,       // optional hint; inferred from BC equation if null
    EquationNode? Equation,    // parsed BC equation (null for periodic)
    List<string> PeriodicFields);

public sealed record InitialConditionSpec(
    string FieldName,
    ExpressionNode ValueExpr);

public sealed partial class PdeProblemSpec
{
    public List<SpatialAxisSpec> Axes { get; } = new();
    public TimeAxisSpec? Time { get; set; }
    public List<string> ExplicitFields { get; } = new();
    public List<BoundaryConditionSpec> BoundaryConditions { get; } = new();
    public List<InitialConditionSpec> InitialConditions { get; } = new();
    public bool HasPdeDirectives => Axes.Count > 0;
}

public sealed partial class PdeDiscretizationInfo
{
    public int Dimensions { get; init; }
    public bool IsTransient { get; init; }
    public IReadOnlyList<string> Fields { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Axes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> GridCounts { get; init; } = Array.Empty<int>();
    public int LoweredEquationCount { get; init; }
    public OdeIntegrationMethod? RequestedOdeMethod { get; init; }
}

/// <summary>
/// Writes partial differential equations in one, two or three dimensions, steady or in time, linear or not, as ordinary EES equations.
///
/// The directives are comments, so EES can still read the file:
///   {$PDE domain x=[0, 1] N=41}
///   {$PDE domain x=[0, 1] Nx=15, y=[0, 1] Ny=15}
///   {$PDE domain x=[0, 1] Nx=11, y=[0, 1] Ny=11, z=[0, 2] Nz=11}
///   {$PDE time t=[0, 0.5] dt=0.05 method=stiff}
///   {$PDE fields u, v}
///   {$BC x=0: u = 1, v = 0}
///   {$BC x=1: PD(u, x) = 0}
///   {$BC x=1: -k * PD(T, x) = h*(T - T_inf) + eps*sigma*(T^4 - T_inf^4)}
///   {$BC x=periodic: u, v}
///   {$BC boundary: u = 0, v = 0}
///   {$IC t=0: u = sin(pi*x), v = 1 - 0.5*x}
///
/// Operators inside the equations:
///   - PD(expr, x)                : 1st partial derivative (2nd-order central interior, 2nd-order one-sided boundary)
///   - PD(expr, x, 2)             : 2nd partial derivative (2nd-order central)
///   - PD(expr, x, y)             : mixed 2nd partial derivative d^2(expr)/(dx dy)
///   - PD(u, t)                   : time derivative (lowers to Method-of-Lines INTEGRAL + SDIRK4/RK45)
///   - PD_UPWIND(expr, vel, x)    : upwind advection derivative vel * d(expr)/dx (flux-split smooth)
///   - DIV(diffusivity, u, x)     : conservative finite-volume d/dx(D * du/dx); the axis may be left out in one dimension
///   - DIV_GRAD(diffusivity, u)   : conservative div(D * grad(u)) across all spatial axes
///   - LAP(expr)                  : canonical Laplacian sum_k d^2(expr)/dx_k^2 across all spatial axes
///
/// Lowers directly into pure EES AST equations (indexed arrays + Integral()) so the exact same
/// TarjanBlockSolver (SparseNewton-RCM), CoupledOdeSolver (sparse SDIRK4), UnitChecker, CLI, TUI, and GUI execute it.
/// </summary>
public static partial class PdeDiscretizer
{
    [GeneratedRegex(@"\{\s*\$(?<kind>PDE|BC|IC)\b(?<args>[^}]*)\}", RegexOptions.IgnoreCase)]
    private static partial Regex CommentDirRxPattern();
    private static readonly Regex CommentDirRx = CommentDirRxPattern();

    private const int MaxNodes = 250_000;

    private static readonly HashSet<string> PdeOperatorNames =
        new(StringComparer.OrdinalIgnoreCase) { "PD", "PD_UPWIND", "LAP", "DIV", "DIV_GRAD" };

    public static bool HasPdeDirectives(string sourceText) => CommentDirRx.IsMatch(sourceText);

    public static (EesFileNode LoweredAst, PdeDiscretizationInfo? Info) TryLower(
        EesFileNode original,
        string sourceText,
        Func<string, EesFileNode> parseSnippet,
        IReadOnlyDictionary<string, double>? overrides = null)
    {
        var spec = ParseDirectives(sourceText, parseSnippet);
        if (!spec.HasPdeDirectives)
            return (original, null);

        if (spec.Axes.Count > 3)
            throw new InvalidOperationException($"{{$PDE}} takes one, two or three spatial axes (got {spec.Axes.Count}).");

        // 1. Pre-evaluate scalar parameters (e.g., L = 1.0, Nx = 21) so domain bounds and grid sizes resolve cleanly
        var scalarStore = new VariableStore();
        var scalarReg = new FunctionRegistry();
        if (overrides != null)
            foreach (var kvp in overrides) scalarStore.SetVariable(kvp.Key, kvp.Value);
        var eval = new ExpressionEvaluatorVisitor(scalarStore, scalarReg, null, false);
        SeedScalarsFromAst(original, scalarStore, eval);

        // Resolve numeric grid counts and bounds
        int dim = spec.Axes.Count;
        var axisNames = spec.Axes.Select(a => a.Name).ToArray();
        var axisMins = new double[dim];
        var axisMaxs = new double[dim];
        var gridN = new int[dim];
        var axisSteps = new double[dim];
        var axisPeriodic = new bool[dim];

        for (int d = 0; d < dim; d++)
        {
            axisMins[d] = eval.Evaluate(spec.Axes[d].MinExpr);
            axisMaxs[d] = eval.Evaluate(spec.Axes[d].MaxExpr);
            gridN[d] = Math.Max(3, (int)Math.Round(eval.Evaluate(spec.Axes[d].CountExpr)));
            if (gridN[d] > 2000)
                throw new InvalidOperationException($"{{$PDE}} grid size N={gridN[d]} on axis '{axisNames[d]}' exceeds safety limit (2000).");
            axisPeriodic[d] = spec.Axes[d].Periodic ||
                spec.BoundaryConditions.Any(b => b.Side == "periodic" && string.Equals(b.AxisOrAll, axisNames[d], StringComparison.OrdinalIgnoreCase));
            axisSteps[d] = axisPeriodic[d]
                ? (axisMaxs[d] - axisMins[d]) / gridN[d]
                : (axisMaxs[d] - axisMins[d]) / (gridN[d] - 1);
            if (axisSteps[d] <= 0)
                throw new InvalidOperationException($"{{$PDE}} axis '{axisNames[d]}' requires max > min (got [{axisMins[d]}, {axisMaxs[d]}]).");
        }

        if (gridN.Aggregate(1L, (product, n) => product * n) > MaxNodes)
            throw new InvalidOperationException($"{{$PDE}} grid {string.Join(" x ", gridN)} has more than {MaxNodes} nodes. Use a coarser grid.");

        string? timeVar = spec.Time?.Name;

        // 2. Partition equations into PDE equations, auxiliary field equations, and scalar equations
        var pdeEqs = new List<EquationNode>();
        var otherEqs = new List<EquationNode>();
        var nonEqStmts = new List<StatementNode>();
        var detectedFields = new HashSet<string>(spec.ExplicitFields, StringComparer.OrdinalIgnoreCase);

        foreach (var stmt in original.Statements)
        {
            if (stmt is EquationNode eq)
            {
                if (ContainsPdeOperator(eq.LeftHandSide) || ContainsPdeOperator(eq.RightHandSide))
                {
                    pdeEqs.Add(eq);
                    CollectFieldCandidates(eq.LeftHandSide, detectedFields, axisNames, timeVar);
                    CollectFieldCandidates(eq.RightHandSide, detectedFields, axisNames, timeVar);
                }
                else
                {
                    otherEqs.Add(eq);
                }
            }
            else
            {
                nonEqStmts.Add(stmt);
            }
        }

        // Also include fields referenced in $IC or $BC periodic
        foreach (var ic in spec.InitialConditions) detectedFields.Add(ic.FieldName);
        foreach (var bc in spec.BoundaryConditions)
            foreach (var pf in bc.PeriodicFields) detectedFields.Add(pf);

        var axisSet = new HashSet<string>(axisNames, StringComparer.OrdinalIgnoreCase);
        if (timeVar != null && axisSet.Contains(timeVar))
            throw new InvalidOperationException($"{{$PDE}}: the time and an axis are both called '{timeVar}'. Capitals make no difference in a name.");
        foreach (var field in pdeEqs.SelectMany(eq => new[] { eq.LeftHandSide, eq.RightHandSide }).SelectMany(DifferentiatedNames).Concat(spec.InitialConditions.Select(ic => ic.FieldName)))
            if (axisSet.Contains(field) || string.Equals(field, timeVar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{{$PDE}}: '{field}' is an unknown field and also the name of {(axisSet.Contains(field) ? "an axis" : "the time")}. Capitals make no difference in a name, so call one of them something else, for example '{field}_f' or 'time'.");

        // Remove spatial axis names, time var, constants, and explicitly defined scalars from primary fields
        detectedFields.RemoveWhere(f =>
            axisSet.Contains(f) ||
            (timeVar != null && string.Equals(f, timeVar, StringComparison.OrdinalIgnoreCase)) ||
            VariableStore.IsBuiltInConstant(f));

        // Identify auxiliary field equations (equations whose RHS depends on a field variable or spatial coordinate x/y)
        var allFieldVars = new HashSet<string>(detectedFields, StringComparer.OrdinalIgnoreCase);
        var auxFieldEqs = new List<EquationNode>();
        var scalarEqs = new List<EquationNode>();

        // Multi-pass closure: if `k = 1 + 0.5*T` and `T` is a field, `k` becomes an auxiliary field
        var pending = new List<EquationNode>(otherEqs);
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var eq = pending[i];
                var vars = CollectAllVarNames(eq.LeftHandSide);
                vars.UnionWith(CollectAllVarNames(eq.RightHandSide));
                bool touchesFieldOrCoord = vars.Any(v => allFieldVars.Contains(v) || axisSet.Contains(v));
                if (touchesFieldOrCoord)
                {
                    auxFieldEqs.Insert(0, eq);
                    if (eq.LeftHandSide is VariableNode lv && !lv.Name.EndsWith('$'))
                        allFieldVars.Add(lv.Name);
                    pending.RemoveAt(i);
                    grew = true;
                }
            }
        }
        scalarEqs.AddRange(pending);

        // Primary PDE fields (fields governed by PDE equations)
        var primaryFields = detectedFields.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (primaryFields.Count == 0)
            throw new InvalidOperationException("{$PDE} could not infer any field variables. Use PD(u, x), LAP(u), or declare {$PDE fields u, v}.");

        // 3. Build lowered AST
        var lowered = new EesFileNode();
        lowered.Functions.AddRange(original.Functions);
        lowered.Procedures.AddRange(original.Procedures);
        lowered.Subprograms.AddRange(original.Subprograms);

        // Keep original directives & scalar equations
        foreach (var s in nonEqStmts) lowered.Statements.Add(s);
        foreach (var eq in scalarEqs) lowered.Statements.Add(eq);

        // Emit grid coordinate arrays and step sizes (dx, dy, x[1..Nx], y[1..Ny])
        for (int d = 0; d < dim; d++)
        {
            string a = axisNames[d];
            lowered.Statements.Add(new EquationNode(new VariableNode($"d{a}"), new NumberNode(axisSteps[d])));
            for (int i = 1; i <= gridN[d]; i++)
            {
                double coord = axisMins[d] + (i - 1) * axisSteps[d];
                lowered.Statements.Add(new EquationNode(new VariableNode($"{a}[{i}]"), new NumberNode(coord)));
            }
        }

        // Resolve IC expressions per primary field
        var icMap = new Dictionary<string, ExpressionNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var ic in spec.InitialConditions) icMap[ic.FieldName] = ic.ValueExpr;

        // Classify PDE equations into transient (`PD(u, t)` present) vs steady-state
        bool isTransient = spec.Time != null || pdeEqs.Any(eq => timeVar != null && ContainsTimeDerivative(eq, timeVar));
        var transientEqByField = new Dictionary<string, (EquationNode Eq, ExpressionNode MassCoeff, ExpressionNode RhsExpr)>(StringComparer.OrdinalIgnoreCase);
        var steadyPdeEqs = new List<EquationNode>();

        if (isTransient)
        {
            if (spec.Time == null)
                throw new InvalidOperationException("Time derivative PD(..., t) requires a {$PDE time t=[t0, t1]} directive.");

            foreach (var eq in pdeEqs)
            {
                if (TryExtractTimeDerivativeEquation(eq, spec.Time.Name, out string fName, out var massCoeff, out var rhsExpr))
                    transientEqByField[fName] = (eq, massCoeff, rhsExpr);
                else
                    steadyPdeEqs.Add(eq);
            }
        }
        else
        {
            steadyPdeEqs.AddRange(pdeEqs);
        }

        // Helper context for stencil expansion
        var ctx = new StencilContext(
            axisNames, axisSteps, gridN, axisPeriodic, allFieldVars, axisSet, timeVar);

        int totalLowered = 0;
        List<int[]> nodes = NodesOf(gridN);
        List<int[]> walls = nodes.Where(ctx.IsOnWall).ToList(), interior = nodes.Where(n => !ctx.IsOnWall(n)).ToList();

        void AddEverywhere(EquationNode eq, List<int[]> where)
        {
            foreach (int[] at in where)
                lowered.Statements.Add(new EquationNode(ctx.Expand(eq.LeftHandSide, at), ctx.Expand(eq.RightHandSide, at)) { Line = eq.Line });
            totalLowered += where.Count;
        }

        foreach (var aux in auxFieldEqs) AddEverywhere(aux, nodes);

        // One equation for every field at every node on a wall, also on edges and corners
        foreach (int[] at in walls)
            foreach (var field in primaryFields)
            {
                lowered.Statements.Add(BoundaryEquation(spec, ctx, field, at));
                totalLowered++;
            }

        if (isTransient && spec.Time != null)
        {
            double t0 = eval.Evaluate(spec.Time.StartExpr);
            double t1 = eval.Evaluate(spec.Time.EndExpr);

            // Method of lines at the other nodes
            foreach (var field in primaryFields)
            {
                if (!transientEqByField.TryGetValue(field, out var teq)) continue;
                ExpressionNode icExpr = icMap.TryGetValue(field, out var ic) ? ic : new NumberNode(0.0);

                foreach (int[] at in interior)
                {
                    var rhsNode = ctx.Expand(teq.RhsExpr, at);
                    var massNode = ctx.Expand(teq.MassCoeff, at);
                    ExpressionNode derivExpr = massNode is NumberNode mn && Math.Abs(mn.Value - 1.0) < 1e-15
                        ? rhsNode
                        : new BinaryOperationNode(rhsNode, BinaryOperator.Divide, massNode);

                    string index = StencilContext.IndexOf(at), dVar = $"d{field}_dt{index}", icVar = $"{field}_0{index}";
                    lowered.Statements.Add(new EquationNode(new VariableNode(icVar), ctx.Expand(icExpr, at)));
                    lowered.Statements.Add(new EquationNode(new VariableNode(dVar), derivExpr) { Line = teq.Eq.Line });
                    var intCall = new FunctionCallNode("Integral", new List<ExpressionNode>
                    {
                        new VariableNode(dVar), new VariableNode(spec.Time.Name), new NumberNode(t0), new NumberNode(t1)
                    });
                    lowered.Statements.Add(new EquationNode(
                        new VariableNode(field + index),
                        new BinaryOperationNode(new VariableNode(icVar), BinaryOperator.Add, intCall))
                    { Line = teq.Eq.Line });
                    totalLowered += 2;
                }
            }

            // Without an $IntegralTable of the user: the whole profile in one dimension, else the middle of the domain
            if (!nonEqStmts.OfType<DirectiveNode>().Any(d => d.Text.TrimStart().StartsWith("$IntegralTable", StringComparison.OrdinalIgnoreCase)))
            {
                string stepSuffix = spec.Time.OutputStep > 0 ? $":{spec.Time.OutputStep.ToString(CultureInfo.InvariantCulture)}" : "";
                string which = dim == 1 ? $"[1..{gridN[0]}]" : StencilContext.IndexOf(gridN.Select(n => (n + 1) / 2).ToArray());
                lowered.Statements.Add(new DirectiveNode($"$IntegralTable {spec.Time.Name}{stepSuffix}, {string.Join(", ", primaryFields.Select(f => f + which))}"));
            }
        }

        // Steady equations; next to time derivatives they make a differential-algebraic system
        foreach (var seq in steadyPdeEqs) AddEverywhere(seq, interior);

        var info = new PdeDiscretizationInfo
        {
            Dimensions = dim,
            IsTransient = isTransient,
            Fields = primaryFields,
            Axes = axisNames,
            GridCounts = gridN,
            LoweredEquationCount = totalLowered,
            RequestedOdeMethod = spec.Time?.Method
        };

        return (lowered, info);
    }

    /// <summary>Every node of the grid, the last index running fastest.</summary>
    private static List<int[]> NodesOf(int[] counts)
    {
        var nodes = new List<int[]> { Array.Empty<int>() };
        foreach (int count in counts)
            nodes = nodes.SelectMany(n => Enumerable.Range(1, count).Select(i => n.Append(i).ToArray())).ToList();
        return nodes;
    }

    // =========================================================================
    // Boundary conditions
    // =========================================================================

    private static EquationNode BoundaryEquation(PdeProblemSpec spec, StencilContext ctx, string field, int[] at)
    {
        // On an edge or in a corner several walls meet. A given value goes before a given gradient, then the first axis.
        (BoundaryConditionSpec Bc, int Axis)? chosen = null;
        string? missing = null;
        for (int d = 0; d < at.Length; d++)
        {
            if (ctx.Periodic[d] || (at[d] != 1 && at[d] != ctx.GridN[d])) continue;
            string side = at[d] == 1 ? "min" : "max";
            var bc = FindMatchingBc(spec, ctx.AxisNames[d], side, field);
            if (bc?.Equation == null) { missing ??= $"{ctx.AxisNames[d]}={side}"; continue; }
            if (chosen == null || (!IsDirichletFor(chosen.Value.Bc.Equation, field) && IsDirichletFor(bc.Equation, field))) chosen = (bc, d);
        }
        if (missing != null)
            throw new InvalidOperationException($"Missing boundary condition for field '{field}' at {missing}. Add {{$BC {missing}: {field} = ...}} or {{$BC boundary: {field} = ...}}.");

        EquationNode equation = chosen!.Value.Bc.Equation!;
        // PD(u, x) = 0 can be written as an explicit equation, which saves solving for the wall in every time step.
        return TryRewriteZeroNeumann(equation, field, ctx, at, chosen.Value.Axis)
            ?? new EquationNode(ctx.Expand(equation.LeftHandSide, at), ctx.Expand(equation.RightHandSide, at)) { Line = equation.Line };
    }

    private static EquationNode? TryRewriteZeroNeumann(EquationNode eq, string field, StencilContext ctx, int[] at, int d)
    {
        bool IsZero(ExpressionNode e) => e is NumberNode n && Math.Abs(n.Value) < 1e-15;
        bool IsGradient(ExpressionNode e) => e is FunctionCallNode fn && IsFirstDerivOf(fn, field, ctx.AxisNames[d]);
        if (!(IsGradient(eq.LeftHandSide) && IsZero(eq.RightHandSide)) && !(IsGradient(eq.RightHandSide) && IsZero(eq.LeftHandSide))) return null;

        // -3 u[1] + 4 u[2] - u[3] = 0, and its mirror image at the other end
        int inward = at[d] == 1 ? 1 : -1;
        VariableNode At(int steps) => new(field + StencilContext.IndexOf(StencilContext.Moved(at, d, at[d] + steps * inward)));
        var sum = new BinaryOperationNode(new BinaryOperationNode(new NumberNode(4.0), BinaryOperator.Multiply, At(1)), BinaryOperator.Subtract, At(2));
        return new EquationNode(At(0), new BinaryOperationNode(sum, BinaryOperator.Divide, new NumberNode(3.0))) { Line = eq.Line };
    }

    private static bool IsFirstDerivOf(FunctionCallNode fn, string field, string axis)
    {
        if (!string.Equals(fn.FunctionName, "PD", StringComparison.OrdinalIgnoreCase)) return false;
        if (fn.Arguments.Count < 2 || fn.Arguments.Count > 3) return false;
        if (fn.Arguments[0] is not VariableNode vn || !string.Equals(vn.Name, field, StringComparison.OrdinalIgnoreCase)) return false;
        if (fn.Arguments[1] is not VariableNode an || !string.Equals(an.Name, axis, StringComparison.OrdinalIgnoreCase)) return false;
        if (fn.Arguments.Count == 3 && !(fn.Arguments[2] is NumberNode ord && Math.Abs(ord.Value - 1.0) < 1e-9)) return false;
        return true;
    }

    private static bool IsDirichletFor(EquationNode? eq, string field)
        => eq != null && eq.LeftHandSide is VariableNode lv && string.Equals(lv.Name, field, StringComparison.OrdinalIgnoreCase)
           && !ContainsPdeOperator(eq.RightHandSide);

    private static BoundaryConditionSpec? FindMatchingBc(PdeProblemSpec spec, string axis, string side, string field)
    {
        // Prefer exact axis+side match targeting `field`, then `boundary` (all walls) match targeting `field`
        BoundaryConditionSpec? wallMatch = null;
        foreach (var bc in spec.BoundaryConditions)
        {
            if (bc.Side == "periodic" || bc.Equation == null) continue;
            bool locExact = string.Equals(bc.AxisOrAll, axis, StringComparison.OrdinalIgnoreCase) && bc.Side == side;
            bool locAll = bc.Side == "all";
            if (!locExact && !locAll) continue;

            bool fieldMatch = string.Equals(bc.TargetField, field, StringComparison.OrdinalIgnoreCase)
                              || (bc.TargetField == null && CollectAllVarNames(bc.Equation.LeftHandSide).Contains(field));
            if (!fieldMatch) continue;

            if (locExact) return bc;
            wallMatch ??= bc;
        }
        return wallMatch;
    }

    // =========================================================================
    // Directive Parser ({$PDE ...}, {$BC ...}, {$IC ...})
    // =========================================================================

    private static PdeProblemSpec ParseDirectives(string sourceText, Func<string, EesFileNode> parseSnippet)
    {
        var spec = new PdeProblemSpec();

        foreach (Match m in CommentDirRx.Matches(sourceText))
        {
            string kind = m.Groups["kind"].Value.ToUpperInvariant();
            string args = m.Groups["args"].Value.Trim();

            if (kind == "PDE")
            {
                if (args.StartsWith("domain", StringComparison.OrdinalIgnoreCase))
                {
                    string body = args["domain".Length..].Trim();
                    // Matches: `x=[0, 1] N=41` or `x=[0, L] Nx=21, y=[0, H] Ny=21`
                    var axisRx = new Regex(
                        @"(?<name>[A-Za-z][A-Za-z0-9_]*)\s*=\s*\[\s*(?<min>[^,\]]+)\s*,\s*(?<max>[^\]]+)\s*\]\s*(?:N[A-Za-z0-9_]*\s*=\s*(?<n>[A-Za-z0-9_+\-*/()]+))?(?:\s*(?<per>periodic))?",
                        RegexOptions.IgnoreCase);
                    foreach (Match am in axisRx.Matches(body))
                    {
                        string name = am.Groups["name"].Value.Trim();
                        var minExpr = ParseSingleExpr(am.Groups["min"].Value.Trim(), parseSnippet);
                        var maxExpr = ParseSingleExpr(am.Groups["max"].Value.Trim(), parseSnippet);
                        var nExpr = am.Groups["n"].Success
                            ? ParseSingleExpr(am.Groups["n"].Value.Trim(), parseSnippet)
                            : new NumberNode(21);
                        bool per = am.Groups["per"].Success;
                        spec.Axes.Add(new SpatialAxisSpec(name, minExpr, maxExpr, nExpr, per));
                    }
                }
                else if (args.StartsWith("time", StringComparison.OrdinalIgnoreCase))
                {
                    string body = args["time".Length..].Trim();
                    var tm = Regex.Match(body, @"(?<name>[A-Za-z][A-Za-z0-9_]*)\s*=\s*\[\s*(?<t0>[^,\]]+)\s*,\s*(?<t1>[^\]]+)\s*\]", RegexOptions.IgnoreCase);
                    if (tm.Success)
                    {
                        string tName = tm.Groups["name"].Value.Trim();
                        var t0 = ParseSingleExpr(tm.Groups["t0"].Value.Trim(), parseSnippet);
                        var t1 = ParseSingleExpr(tm.Groups["t1"].Value.Trim(), parseSnippet);
                        double dtOut = 0.0;
                        var dtM = Regex.Match(body, @"\bdt\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
                        if (dtM.Success) double.TryParse(dtM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out dtOut);

                        var method = OdeIntegrationMethod.Stiff; // L-stable implicit SDIRK4 is the default for PDEs
                        var methM = Regex.Match(body, @"\bmethod\s*=\s*([A-Za-z0-9_]+)", RegexOptions.IgnoreCase);
                        if (methM.Success)
                        {
                            method = methM.Groups[1].Value.ToUpperInvariant() switch
                            {
                                "RK45" or "EXPLICIT" => OdeIntegrationMethod.Rk45,
                                "RK4" => OdeIntegrationMethod.Rk4,
                                "AUTO" => OdeIntegrationMethod.Auto,
                                _ => OdeIntegrationMethod.Stiff
                            };
                        }
                        spec.Time = new TimeAxisSpec(tName, t0, t1, dtOut, method);
                    }
                }
                else if (args.StartsWith("fields", StringComparison.OrdinalIgnoreCase))
                {
                    string body = args["fields".Length..].Trim().TrimStart(':');
                    foreach (var tok in body.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        spec.ExplicitFields.Add(tok.Trim());
                }
            }
            else if (kind == "BC")
            {
                int colon = args.IndexOf(':');
                if (colon < 0) continue;
                string loc = args[..colon].Trim();
                string eqPart = args[(colon + 1)..].Trim();

                string axisOrAll = "boundary";
                string side = "all";

                if (!string.Equals(loc, "boundary", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(loc, "all", StringComparison.OrdinalIgnoreCase))
                {
                    var lm = Regex.Match(loc, @"^([A-Za-z][A-Za-z0-9_]*)\s*=\s*(.+)$");
                    if (!lm.Success) continue;
                    axisOrAll = lm.Groups[1].Value.Trim();
                    string sideVal = lm.Groups[2].Value.Trim();

                    if (string.Equals(sideVal, "periodic", StringComparison.OrdinalIgnoreCase))
                    {
                        var pFields = eqPart.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                        spec.BoundaryConditions.Add(new BoundaryConditionSpec(axisOrAll, "periodic", null, null, pFields));
                        continue;
                    }

                    side = ResolveSide(spec, axisOrAll, sideVal);
                }

                // Split multiple comma-separated BC equations OUTSIDE parentheses
                foreach (var eqText in SplitTopLevel(eqPart, ','))
                {
                    string trimmed = eqText.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    var parsed = parseSnippet(trimmed);
                    var eqNode = parsed.Statements.OfType<EquationNode>().FirstOrDefault()
                        ?? throw new InvalidOperationException($"Invalid {{$BC}} equation: '{trimmed}'.");
                    string? target = InferBcTargetField(eqNode);
                    spec.BoundaryConditions.Add(new BoundaryConditionSpec(axisOrAll, side, target, eqNode, new List<string>()));
                }
            }
            else if (kind == "IC")
            {
                int colon = args.IndexOf(':');
                string eqPart = colon >= 0 ? args[(colon + 1)..].Trim() : args;
                foreach (var eqText in SplitTopLevel(eqPart, ','))
                {
                    string trimmed = eqText.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    var parsed = parseSnippet(trimmed);
                    var eqNode = parsed.Statements.OfType<EquationNode>().FirstOrDefault()
                        ?? throw new InvalidOperationException($"Invalid {{$IC}} equation: '{trimmed}'.");
                    if (eqNode.LeftHandSide is VariableNode lv)
                        spec.InitialConditions.Add(new InitialConditionSpec(lv.Name, eqNode.RightHandSide));
                }
            }
        }

        return spec;
    }

    private static string ResolveSide(PdeProblemSpec spec, string axisName, string sideVal)
    {
        string low = sideVal.ToLowerInvariant();
        if (low is "min" or "left" or "bottom" or "start") return "min";
        if (low is "max" or "right" or "top" or "end") return "max";

        var ax = spec.Axes.FirstOrDefault(a => string.Equals(a.Name, axisName, StringComparison.OrdinalIgnoreCase));
        if (ax != null)
        {
            string minStr = (ax.MinExpr.ToString() ?? string.Empty).Trim();
            string maxStr = (ax.MaxExpr.ToString() ?? string.Empty).Trim();
            if (string.Equals(sideVal, minStr, StringComparison.OrdinalIgnoreCase)) return "min";
            if (string.Equals(sideVal, maxStr, StringComparison.OrdinalIgnoreCase)) return "max";
            if (double.TryParse(sideVal, NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
            {
                if (ax.MinExpr is NumberNode mn && Math.Abs(v - mn.Value) < 1e-12) return "min";
                if (ax.MaxExpr is NumberNode mx && Math.Abs(v - mx.Value) < 1e-12) return "max";
            }
        }
        return low == "0" ? "min" : "max";
    }

    private static string? InferBcTargetField(EquationNode eq)
    {
        if (eq.LeftHandSide is VariableNode lv) return lv.Name;
        // Look inside PD(field, ...) on LHS first
        string? fromPd = FindFirstPdField(eq.LeftHandSide) ?? FindFirstPdField(eq.RightHandSide);
        return fromPd;
    }

    private static string? FindFirstPdField(ExpressionNode expr)
    {
        switch (expr)
        {
            case FunctionCallNode fn when PdeOperatorNames.Contains(fn.FunctionName):
                if (fn.FunctionName.Equals("DIV", StringComparison.OrdinalIgnoreCase) ||
                    fn.FunctionName.Equals("DIV_GRAD", StringComparison.OrdinalIgnoreCase))
                    return fn.Arguments.Count >= 2 && fn.Arguments[1] is VariableNode dv ? dv.Name : null;
                return fn.Arguments.Count >= 1 && fn.Arguments[0] is VariableNode fv ? fv.Name : null;
            case UnaryOperationNode u:
                return FindFirstPdField(u.Operand);
            case BinaryOperationNode b:
                return FindFirstPdField(b.Left) ?? FindFirstPdField(b.Right);
            case FunctionCallNode fn:
                return fn.Arguments.Select(FindFirstPdField).FirstOrDefault(s => s != null);
            default:
                return null;
        }
    }

    private static ExpressionNode ParseSingleExpr(string exprText, Func<string, EesFileNode> parseSnippet)
    {
        var ast = parseSnippet($"tmp_pde_expr = {exprText}");
        var eq = ast.Statements.OfType<EquationNode>().FirstOrDefault()
            ?? throw new InvalidOperationException($"Failed to parse PDE expression '{exprText}'.");
        return eq.RightHandSide;
    }

    private static List<string> SplitTopLevel(string input, char sep)
    {
        var list = new List<string>();
        int paren = 0, bracket = 0;
        int start = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '(') paren++;
            else if (c == ')') paren = Math.Max(0, paren - 1);
            else if (c == '[') bracket++;
            else if (c == ']') bracket = Math.Max(0, bracket - 1);
            else if (c == sep && paren == 0 && bracket == 0)
            {
                list.Add(input[start..i]);
                start = i + 1;
            }
        }
        list.Add(input[start..]);
        return list;
    }

    // =========================================================================
    // Time-Derivative Extraction (`PD(u, t) = RHS` or `c * PD(u, t) = RHS`)
    // =========================================================================

    private static bool TryExtractTimeDerivativeEquation(
        EquationNode eq,
        string timeVar,
        out string fieldName,
        out ExpressionNode massCoeff,
        out ExpressionNode rhsExpr)
    {
        fieldName = string.Empty;
        massCoeff = new NumberNode(1.0);
        rhsExpr = eq.RightHandSide;

        // Pattern 1: PD(u, t) = RHS
        if (IsTimeDerivCall(eq.LeftHandSide, timeVar, out fieldName))
        {
            massCoeff = new NumberNode(1.0);
            rhsExpr = eq.RightHandSide;
            return true;
        }

        // Pattern 2: coeff * PD(u, t) = RHS  or  PD(u, t) * coeff = RHS
        if (eq.LeftHandSide is BinaryOperationNode bin && bin.Operator == BinaryOperator.Multiply)
        {
            if (IsTimeDerivCall(bin.Right, timeVar, out fieldName))
            {
                massCoeff = bin.Left;
                rhsExpr = eq.RightHandSide;
                return true;
            }
            if (IsTimeDerivCall(bin.Left, timeVar, out fieldName))
            {
                massCoeff = bin.Right;
                rhsExpr = eq.RightHandSide;
                return true;
            }
        }

        // Pattern 3: PD(u, t) + rest = RHS  =>  PD(u, t) = RHS - rest (e.g. Burgers: `PD(u, t) + u*PD(u, x) = nu*PD(u, x, 2)`)
        if (eq.LeftHandSide is BinaryOperationNode addSub &&
            (addSub.Operator == BinaryOperator.Add || addSub.Operator == BinaryOperator.Subtract))
        {
            if (IsTimeDerivCall(addSub.Left, timeVar, out fieldName))
            {
                massCoeff = new NumberNode(1.0);
                rhsExpr = addSub.Operator == BinaryOperator.Add
                    ? new BinaryOperationNode(eq.RightHandSide, BinaryOperator.Subtract, addSub.Right)
                    : new BinaryOperationNode(eq.RightHandSide, BinaryOperator.Add, addSub.Right);
                return true;
            }
            if (addSub.Operator == BinaryOperator.Add && IsTimeDerivCall(addSub.Right, timeVar, out fieldName))
            {
                massCoeff = new NumberNode(1.0);
                rhsExpr = new BinaryOperationNode(eq.RightHandSide, BinaryOperator.Subtract, addSub.Left);
                return true;
            }
            if (addSub.Left is BinaryOperationNode mulL && mulL.Operator == BinaryOperator.Multiply &&
                IsTimeDerivCall(mulL.Right, timeVar, out fieldName))
            {
                massCoeff = mulL.Left;
                rhsExpr = addSub.Operator == BinaryOperator.Add
                    ? new BinaryOperationNode(eq.RightHandSide, BinaryOperator.Subtract, addSub.Right)
                    : new BinaryOperationNode(eq.RightHandSide, BinaryOperator.Add, addSub.Right);
                return true;
            }
        }

        // Pattern 4: RHS = PD(u, t)
        if (IsTimeDerivCall(eq.RightHandSide, timeVar, out fieldName))
        {
            massCoeff = new NumberNode(1.0);
            rhsExpr = eq.LeftHandSide;
            return true;
        }

        return false;
    }

    private static bool IsTimeDerivCall(ExpressionNode node, string timeVar, out string fieldName)
    {
        fieldName = string.Empty;
        if (node is FunctionCallNode fn &&
            string.Equals(fn.FunctionName, "PD", StringComparison.OrdinalIgnoreCase) &&
            fn.Arguments.Count == 2 &&
            fn.Arguments[0] is VariableNode fv &&
            fn.Arguments[1] is VariableNode tv &&
            string.Equals(tv.Name, timeVar, StringComparison.OrdinalIgnoreCase))
        {
            fieldName = fv.Name;
            return true;
        }
        return false;
    }

    private static bool ContainsTimeDerivative(EquationNode eq, string timeVar)
        => ContainsTimeDerivExpr(eq.LeftHandSide, timeVar) || ContainsTimeDerivExpr(eq.RightHandSide, timeVar);

    private static bool ContainsTimeDerivExpr(ExpressionNode expr, string timeVar) => expr switch
    {
        FunctionCallNode fn when IsTimeDerivCall(fn, timeVar, out _) => true,
        FunctionCallNode fn => fn.Arguments.Any(a => ContainsTimeDerivExpr(a, timeVar)),
        BinaryOperationNode b => ContainsTimeDerivExpr(b.Left, timeVar) || ContainsTimeDerivExpr(b.Right, timeVar),
        UnaryOperationNode u => ContainsTimeDerivExpr(u.Operand, timeVar),
        _ => false
    };

    // =========================================================================
    // AST Utility Helpers
    // =========================================================================

    private static void SeedScalarsFromAst(EesFileNode file, VariableStore store, ExpressionEvaluatorVisitor eval)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            bool progress = false;
            foreach (var stmt in file.Statements)
            {
                if (stmt is not EquationNode eq) continue;
                if (eq.LeftHandSide is not VariableNode lv || lv.Name.EndsWith('$')) continue;
                if (store.IsExplicitlySet(lv.Name)) continue;
                if (ContainsPdeOperator(eq.RightHandSide)) continue;
                var rhsVars = CollectAllVarNames(eq.RightHandSide);
                if (rhsVars.Contains(lv.Name)) continue;
                if (rhsVars.All(v => store.IsExplicitlySet(v)))
                {
                    try
                    {
                        double val = eval.Evaluate(eq.RightHandSide);
                        if (double.IsFinite(val)) { store.SetVariable(lv.Name, val); progress = true; }
                    }
                    catch { }
                }
            }
            if (!progress) break;
        }
    }

    private static bool ContainsPdeOperator(ExpressionNode expr) => expr switch
    {
        FunctionCallNode fn when PdeOperatorNames.Contains(fn.FunctionName) => true,
        FunctionCallNode fn => fn.Arguments.Any(ContainsPdeOperator),
        BinaryOperationNode b => ContainsPdeOperator(b.Left) || ContainsPdeOperator(b.Right),
        UnaryOperationNode u => ContainsPdeOperator(u.Operand),
        NamedArgNode na => ContainsPdeOperator(na.Value),
        _ => false
    };

    private static void CollectFieldCandidates(ExpressionNode expr, HashSet<string> fields, string[] axes, string? timeVar)
    {
        switch (expr)
        {
            case FunctionCallNode fn when PdeOperatorNames.Contains(fn.FunctionName):
                string up = fn.FunctionName.ToUpperInvariant();
                if (up is "DIV" or "DIV_GRAD")
                {
                    if (fn.Arguments.Count >= 2 && fn.Arguments[1] is VariableNode dv) fields.Add(dv.Name);
                }
                else if (fn.Arguments.Count >= 1)
                {
                    if (fn.Arguments[0] is VariableNode fv) fields.Add(fv.Name);
                    else CollectFieldCandidates(fn.Arguments[0], fields, axes, timeVar);
                }
                foreach (var a in fn.Arguments) CollectFieldCandidates(a, fields, axes, timeVar);
                break;
            case FunctionCallNode fn:
                foreach (var a in fn.Arguments) CollectFieldCandidates(a, fields, axes, timeVar);
                break;
            case BinaryOperationNode b:
                CollectFieldCandidates(b.Left, fields, axes, timeVar);
                CollectFieldCandidates(b.Right, fields, axes, timeVar);
                break;
            case UnaryOperationNode u:
                CollectFieldCandidates(u.Operand, fields, axes, timeVar);
                break;
        }
    }

    /// <summary>The variables that stand in PD(...), LAP(...) and so on as the thing to differentiate.</summary>
    private static IEnumerable<string> DifferentiatedNames(ExpressionNode expr)
    {
        switch (expr)
        {
            case FunctionCallNode fn:
                int which = fn.FunctionName.ToUpperInvariant() is "DIV" or "DIV_GRAD" ? 1 : 0;
                if (PdeOperatorNames.Contains(fn.FunctionName) && fn.Arguments.Count > which && fn.Arguments[which] is VariableNode v) yield return v.Name;
                foreach (string name in fn.Arguments.SelectMany(DifferentiatedNames)) yield return name;
                break;
            case BinaryOperationNode b:
                foreach (string name in DifferentiatedNames(b.Left).Concat(DifferentiatedNames(b.Right))) yield return name;
                break;
            case UnaryOperationNode u:
                foreach (string name in DifferentiatedNames(u.Operand)) yield return name;
                break;
        }
    }

    private static HashSet<string> CollectAllVarNames(ExpressionNode expr)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(expr, set);
        return set;

        static void Walk(ExpressionNode n, HashSet<string> acc)
        {
            switch (n)
            {
                case VariableNode v:
                    if (!v.Name.EndsWith('$') && !VariableStore.IsBuiltInConstant(v.Name)) acc.Add(v.Name);
                    break;
                case UnaryOperationNode u: Walk(u.Operand, acc); break;
                case BinaryOperationNode b: Walk(b.Left, acc); Walk(b.Right, acc); break;
                case NamedArgNode na: Walk(na.Value, acc); break;
                case FunctionCallNode fn:
                    foreach (var a in fn.Arguments) Walk(a, acc);
                    break;
            }
        }
    }

    // =========================================================================
    // Stencils: finite differences and finite volumes on a grid with any number of axes
    // =========================================================================

    private sealed class StencilContext
    {
        public string[] AxisNames { get; }
        public double[] AxisSteps { get; }
        public int[] GridN { get; }
        public bool[] Periodic { get; }
        private readonly HashSet<string> _fields;
        private readonly HashSet<string> _axes;
        private readonly string? _timeVar;

        public StencilContext(
            string[] axisNames,
            double[] axisSteps,
            int[] gridN,
            bool[] periodic,
            HashSet<string> fields,
            HashSet<string> axes,
            string? timeVar)
        {
            AxisNames = axisNames;
            AxisSteps = axisSteps;
            GridN = gridN;
            Periodic = periodic;
            _fields = fields;
            _axes = axes;
            _timeVar = timeVar;
        }

        private int AxisIndex(string name)
        {
            for (int d = 0; d < AxisNames.Length; d++)
                if (string.Equals(AxisNames[d], name, StringComparison.OrdinalIgnoreCase)) return d;
            throw new InvalidOperationException($"Unknown spatial axis '{name}' in PDE operator. Declared axes: {string.Join(", ", AxisNames)}.");
        }

        private int Wrap(int idx, int n) => ((idx - 1 + n) % n) + 1;

        /// <summary>[i], [i,j] or [i,j,k]</summary>
        public static string IndexOf(int[] at) => "[" + string.Join(",", at.Select(i => i.ToString(CultureInfo.InvariantCulture))) + "]";

        public static int[] Moved(int[] at, int axis, int to)
        {
            var moved = (int[])at.Clone();
            moved[axis] = to;
            return moved;
        }

        public bool IsOnWall(int[] at)
        {
            for (int d = 0; d < at.Length; d++) if (!Periodic[d] && (at[d] == 1 || at[d] == GridN[d])) return true;
            return false;
        }

        /// <summary>The expression at a node of the grid.</summary>
        public ExpressionNode Expand(ExpressionNode expr, int[] at)
        {
            switch (expr)
            {
                case VariableNode v:
                    if (_timeVar != null && string.Equals(v.Name, _timeVar, StringComparison.OrdinalIgnoreCase)) return v;
                    if (_axes.Contains(v.Name)) return new VariableNode($"{v.Name}[{at[AxisIndex(v.Name)]}]") { Line = v.Line };
                    return _fields.Contains(v.Name) ? new VariableNode(v.Name + IndexOf(at)) { Line = v.Line } : v;
                case UnaryOperationNode u:
                    return new UnaryOperationNode(u.Operator, Expand(u.Operand, at)) { Line = u.Line };
                case BinaryOperationNode b:
                    return new BinaryOperationNode(Expand(b.Left, at), b.Operator, Expand(b.Right, at)) { Line = b.Line };
                case NamedArgNode na:
                    return new NamedArgNode(na.Name, Expand(na.Value, at)) { Line = na.Line };
                case FunctionCallNode fn:
                    return ExpandCall(fn, at);
                default:
                    return expr;
            }
        }

        private ExpressionNode ExpandCall(FunctionCallNode fn, int[] at)
        {
            void Need(int count, string form)
            {
                if (fn.Arguments.Count < count) throw new InvalidOperationException($"{form} needs at least {count} arguments.");
            }
            int AxisOf(int argument) => fn.Arguments[argument] is VariableNode v ? AxisIndex(v.Name) : throw new InvalidOperationException($"Argument {argument + 1} of {fn.FunctionName} must be the name of an axis.");
            ExpressionNode OverAllAxes(Func<int, ExpressionNode> part) => Enumerable.Range(0, AxisNames.Length).Select(part).Aggregate(Add);

            switch (fn.FunctionName.ToUpperInvariant())
            {
                case "PD":
                    Need(2, "PD(expression, axis [, order or second axis])");
                    int axis = AxisOf(1);
                    if (fn.Arguments.Count >= 3 && fn.Arguments[2] is VariableNode)
                        return AxisOf(2) is var other && other == axis
                            ? SecondDerivative(fn.Arguments[0], at, axis)
                            : FirstDerivative(at, axis, node => FirstDerivative(node, other, n => Expand(fn.Arguments[0], n)));
                    int order = fn.Arguments.Count >= 3 && fn.Arguments[2] is NumberNode on ? (int)Math.Round(on.Value) : 1;
                    return order switch
                    {
                        1 => FirstDerivative(at, axis, n => Expand(fn.Arguments[0], n)),
                        2 => SecondDerivative(fn.Arguments[0], at, axis),
                        _ => throw new InvalidOperationException($"PD order {order} is not supported (use 1 or 2).")
                    };

                case "LAP":
                    Need(1, "LAP(expression)");
                    return OverAllAxes(d => SecondDerivative(fn.Arguments[0], at, d));

                case "DIV":
                    Need(2, "DIV(D, u [, axis])");
                    if (fn.Arguments.Count < 3 && AxisNames.Length > 1) throw new InvalidOperationException("DIV(D, u, axis) needs the axis here; DIV_GRAD(D, u) takes all axes.");
                    return Diffusion(fn.Arguments[0], fn.Arguments[1], at, fn.Arguments.Count >= 3 ? AxisOf(2) : 0);

                case "DIV_GRAD":
                    Need(2, "DIV_GRAD(D, u)");
                    return OverAllAxes(d => Diffusion(fn.Arguments[0], fn.Arguments[1], at, d));

                case "PD_UPWIND":
                    Need(3, "PD_UPWIND(u, velocity, axis)");
                    return Upwind(fn.Arguments[0], Expand(fn.Arguments[1], at), at, AxisOf(2));
            }
            return new FunctionCallNode(fn.FunctionName, fn.Arguments.Select(a => Expand(a, at)).ToList()) { Line = fn.Line };
        }

        /// <summary>The nodes before and after this one, or null at a wall.</summary>
        private (int? Before, int? After) Neighbours(int i, int axis)
        {
            int n = GridN[axis];
            if (Periodic[axis]) return (Wrap(i - 1, n), Wrap(i + 1, n));
            return (i > 1 ? i - 1 : null, i < n ? i + 1 : null);
        }

        /// <summary>Second order: central, or with three points at a wall.</summary>
        private ExpressionNode FirstDerivative(int[] at, int axis, Func<int[], ExpressionNode> value)
        {
            double h = AxisSteps[axis];
            int i = at[axis];
            ExpressionNode At(int k) => value(Moved(at, axis, k));
            return Neighbours(i, axis) switch
            {
                ({ } before, { } after) => Div(Sub(At(after), At(before)), Num(2.0 * h)),
                (null, _) => Div(Sub(Sub(Mul(Num(4.0), At(i + 1)), Mul(Num(3.0), At(i))), At(i + 2)), Num(2.0 * h)),
                _ => Div(Add(Sub(Mul(Num(3.0), At(i)), Mul(Num(4.0), At(i - 1))), At(i - 2)), Num(2.0 * h))
            };
        }

        /// <summary>Second order: central, or (2, -5, 4, -1)/h² from the wall inward.</summary>
        private ExpressionNode SecondDerivative(ExpressionNode target, int[] at, int axis)
        {
            double h = AxisSteps[axis];
            int i = at[axis];
            ExpressionNode At(int k) => Expand(target, Moved(at, axis, k));
            var (before, after) = Neighbours(i, axis);
            if (before is { } b && after is { } a) return Div(Add(Sub(At(a), Mul(Num(2.0), At(i))), At(b)), Num(h * h));
            int inward = before == null ? 1 : -1;
            if (GridN[axis] < 4) throw new InvalidOperationException($"A second derivative at a wall needs at least 4 nodes along '{AxisNames[axis]}'.");
            return Div(Sub(Add(Sub(Mul(Num(2.0), At(i)), Mul(Num(5.0), At(i + inward))), Mul(Num(4.0), At(i + 2 * inward))), At(i + 3 * inward)), Num(h * h));
        }

        /// <summary>d/dx(D du/dx) as the difference of the fluxes halfway to the neighbours, so that nothing gets lost between cells.</summary>
        private ExpressionNode Diffusion(ExpressionNode diffusivity, ExpressionNode field, int[] at, int axis)
        {
            double h = AxisSteps[axis];
            int i = at[axis];
            ExpressionNode D(int k) => Expand(diffusivity, Moved(at, axis, k));
            ExpressionNode U(int k) => Expand(field, Moved(at, axis, k));
            var (before, after) = Neighbours(i, axis);
            if (before is not { } b || after is not { } a) // at a wall: D u'' + D' u'
                return Add(Mul(D(i), SecondDerivative(field, at, axis)), Mul(FirstDerivative(at, axis, n => Expand(diffusivity, n)), FirstDerivative(at, axis, n => Expand(field, n))));
            var outward = Mul(Mul(Num(0.5), Add(D(i), D(a))), Sub(U(a), U(i)));
            var inward = Mul(Mul(Num(0.5), Add(D(i), D(b))), Sub(U(i), U(b)));
            return Div(Sub(outward, inward), Num(h * h));
        }

        /// <summary>velocity * du/dx with the difference taken on the side the flow comes from.</summary>
        private ExpressionNode Upwind(ExpressionNode field, ExpressionNode velocity, int[] at, int axis)
        {
            double h = AxisSteps[axis];
            int i = at[axis];
            ExpressionNode U(int k) => Expand(field, Moved(at, axis, k));
            var (before, after) = Neighbours(i, axis);
            if (before is not { } b) return Mul(velocity, Div(Sub(U(i + 1), U(i)), Num(h)));
            if (after is not { } a) return Mul(velocity, Div(Sub(U(i), U(i - 1)), Num(h)));
            var size = new FunctionCallNode("Abs", new List<ExpressionNode> { velocity });
            return Add(
                Mul(Mul(Num(0.5), Add(velocity, size)), Div(Sub(U(i), U(b)), Num(h))),
                Mul(Mul(Num(0.5), Sub(velocity, size)), Div(Sub(U(a), U(i)), Num(h))));
        }

        private static NumberNode Num(double v) => new(v);
        private static BinaryOperationNode Add(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Add, b);
        private static BinaryOperationNode Sub(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Subtract, b);
        private static BinaryOperationNode Mul(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Multiply, b);
        private static BinaryOperationNode Div(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Divide, b);
    }
}
