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
/// Canonical Continuum PDE-to-EES Discretizer (1D and 2D steady-state &amp; transient nonlinear PDE systems).
///
/// Supports 100% EES-compatible comment-channel directives:
///   {$PDE domain x=[0, 1] N=41}
///   {$PDE domain x=[0, 1] Nx=15, y=[0, 1] Ny=15}
///   {$PDE time t=[0, 0.5] dt=0.05 method=stiff}
///   {$PDE fields u, v}
///   {$BC x=0: u = 1, v = 0}
///   {$BC x=1: PD(u, x) = 0}
///   {$BC x=1: -k * PD(T, x) = h*(T - T_inf) + eps*sigma*(T^4 - T_inf^4)}
///   {$BC x=periodic: u, v}
///   {$BC boundary: u = 0, v = 0}
///   {$IC t=0: u = sin(pi*x), v = 1 - 0.5*x}
///
/// And canonical mathematical differential operators inside standard EES equations:
///   - PD(expr, x)                : 1st partial derivative (2nd-order central interior, 2nd-order one-sided boundary)
///   - PD(expr, x, 2)             : 2nd partial derivative (2nd-order central)
///   - PD(expr, x, y)             : mixed 2nd partial derivative d^2(expr)/(dx dy)
///   - PD(u, t)                   : time derivative (lowers to Method-of-Lines INTEGRAL + SDIRK4/RK45)
///   - PD_UPWIND(expr, vel, x)    : upwind advection derivative vel * d(expr)/dx (flux-split smooth)
///   - DIV(diffusivity, u, x)     : conservative finite-volume d/dx(D * du/dx) with face midpoint averaging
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

        if (spec.Axes.Count is < 1 or > 2)
            throw new InvalidOperationException($"{{$PDE}} currently supports 1D or 2D spatial domains (got {spec.Axes.Count} axes).");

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

        // Remove spatial axis names, time var, constants, and explicitly defined scalars from primary fields
        var axisSet = new HashSet<string>(axisNames, StringComparer.OrdinalIgnoreCase);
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

        // Emit auxiliary field equations at every grid node
        int totalLowered = 0;
        if (dim == 1)
        {
            int nx = gridN[0];
            foreach (var aux in auxFieldEqs)
            {
                for (int i = 1; i <= nx; i++)
                {
                    var l = ctx.ExpandExpr1D(aux.LeftHandSide, i);
                    var r = ctx.ExpandExpr1D(aux.RightHandSide, i);
                    lowered.Statements.Add(new EquationNode(l, r) { Line = aux.Line });
                    totalLowered++;
                }
            }

            // Determine boundary conditions on left (i=1) and right (i=nx) per field
            bool periodicX = axisPeriodic[0];
            int iStart = periodicX ? 1 : 2;
            int iEnd = periodicX ? nx : nx - 1;

            if (isTransient && spec.Time != null)
            {
                double t0 = eval.Evaluate(spec.Time.StartExpr);
                double t1 = eval.Evaluate(spec.Time.EndExpr);

                // Emit boundary conditions for each field at i=1 and i=nx (unless periodic)
                if (!periodicX)
                {
                    foreach (var field in primaryFields)
                    {
                        EmitBoundaryNode1D(lowered, spec, ctx, field, 1, "min", ref totalLowered);
                        EmitBoundaryNode1D(lowered, spec, ctx, field, nx, "max", ref totalLowered);
                    }
                }

                // Emit MOL equations at interior (or all if periodic) nodes
                foreach (var field in primaryFields)
                {
                    if (!transientEqByField.TryGetValue(field, out var teq))
                        continue;

                    ExpressionNode icExpr = icMap.TryGetValue(field, out var ic) ? ic : new NumberNode(0.0);

                    for (int i = iStart; i <= iEnd; i++)
                    {
                        var rhsNode = ctx.ExpandExpr1D(teq.RhsExpr, i);
                        var massNode = ctx.ExpandExpr1D(teq.MassCoeff, i);
                        ExpressionNode derivExpr = massNode is NumberNode mn && Math.Abs(mn.Value - 1.0) < 1e-15
                            ? rhsNode
                            : new BinaryOperationNode(rhsNode, BinaryOperator.Divide, massNode);

                        string dVar = $"d{field}_dt[{i}]";
                        string icVar = $"{field}_0[{i}]";
                        lowered.Statements.Add(new EquationNode(new VariableNode(icVar), ctx.ExpandExpr1D(icExpr, i)));
                        lowered.Statements.Add(new EquationNode(new VariableNode(dVar), derivExpr) { Line = teq.Eq.Line });

                        var intCall = new FunctionCallNode("Integral", new List<ExpressionNode>
                        {
                            new VariableNode(dVar),
                            new VariableNode(spec.Time.Name),
                            new NumberNode(t0),
                            new NumberNode(t1)
                        });
                        var stateEq = new EquationNode(
                            new VariableNode($"{field}[{i}]"),
                            new BinaryOperationNode(new VariableNode(icVar), BinaryOperator.Add, intCall))
                        { Line = teq.Eq.Line };
                        lowered.Statements.Add(stateEq);
                        totalLowered += 2;
                    }
                }

                // Algebraic steady equations coupled to transient system (DAE-PDE)
                foreach (var seq in steadyPdeEqs)
                {
                    for (int i = iStart; i <= iEnd; i++)
                    {
                        lowered.Statements.Add(new EquationNode(
                            ctx.ExpandExpr1D(seq.LeftHandSide, i),
                            ctx.ExpandExpr1D(seq.RightHandSide, i))
                        { Line = seq.Line });
                        totalLowered++;
                    }
                }

                // Emit $IntegralTable if user did not specify one
                if (!nonEqStmts.OfType<DirectiveNode>().Any(d => d.Text.TrimStart().StartsWith("$IntegralTable", StringComparison.OrdinalIgnoreCase)))
                {
                    string stepSuffix = spec.Time.OutputStep > 0
                        ? $":{spec.Time.OutputStep.ToString(CultureInfo.InvariantCulture)}"
                        : "";
                    string cols = string.Join(", ", primaryFields.Select(f => $"{f}[1..{nx}]"));
                    lowered.Statements.Add(new DirectiveNode($"$IntegralTable {spec.Time.Name}{stepSuffix}, {cols}"));
                }
            }
            else
            {
                // Steady-state 1D nonlinear BVP system
                if (!periodicX)
                {
                    foreach (var field in primaryFields)
                    {
                        EmitBoundaryNode1D(lowered, spec, ctx, field, 1, "min", ref totalLowered);
                        EmitBoundaryNode1D(lowered, spec, ctx, field, nx, "max", ref totalLowered);
                    }
                }

                foreach (var seq in steadyPdeEqs)
                {
                    for (int i = iStart; i <= iEnd; i++)
                    {
                        lowered.Statements.Add(new EquationNode(
                            ctx.ExpandExpr1D(seq.LeftHandSide, i),
                            ctx.ExpandExpr1D(seq.RightHandSide, i))
                        { Line = seq.Line });
                        totalLowered++;
                    }
                }
            }
        }
        else // dim == 2
        {
            int nx = gridN[0], ny = gridN[1];
            bool periodicX = axisPeriodic[0], periodicY = axisPeriodic[1];

            foreach (var aux in auxFieldEqs)
            {
                for (int i = 1; i <= nx; i++)
                {
                    for (int j = 1; j <= ny; j++)
                    {
                        lowered.Statements.Add(new EquationNode(
                            ctx.ExpandExpr2D(aux.LeftHandSide, i, j),
                            ctx.ExpandExpr2D(aux.RightHandSide, i, j))
                        { Line = aux.Line });
                        totalLowered++;
                    }
                }
            }

            int iStart = periodicX ? 1 : 2, iEnd = periodicX ? nx : nx - 1;
            int jStart = periodicY ? 1 : 2, jEnd = periodicY ? ny : ny - 1;

            // Emit boundary equations at all boundary cells (each corner gets exactly ONE equation!)
            for (int i = 1; i <= nx; i++)
            {
                for (int j = 1; j <= ny; j++)
                {
                    bool onXMin = !periodicX && i == 1;
                    bool onXMax = !periodicX && i == nx;
                    bool onYMin = !periodicY && j == 1;
                    bool onYMax = !periodicY && j == ny;
                    if (!onXMin && !onXMax && !onYMin && !onYMax) continue;

                    foreach (var field in primaryFields)
                    {
                        EmitBoundaryNode2D(lowered, spec, ctx, field, i, j, onXMin, onXMax, onYMin, onYMax, ref totalLowered);
                    }
                }
            }

            if (isTransient && spec.Time != null)
            {
                double t0 = eval.Evaluate(spec.Time.StartExpr);
                double t1 = eval.Evaluate(spec.Time.EndExpr);

                foreach (var field in primaryFields)
                {
                    if (!transientEqByField.TryGetValue(field, out var teq)) continue;
                    ExpressionNode icExpr = icMap.TryGetValue(field, out var ic) ? ic : new NumberNode(0.0);

                    for (int i = iStart; i <= iEnd; i++)
                    {
                        for (int j = jStart; j <= jEnd; j++)
                        {
                            var rhsNode = ctx.ExpandExpr2D(teq.RhsExpr, i, j);
                            var massNode = ctx.ExpandExpr2D(teq.MassCoeff, i, j);
                            ExpressionNode derivExpr = massNode is NumberNode mn && Math.Abs(mn.Value - 1.0) < 1e-15
                                ? rhsNode
                                : new BinaryOperationNode(rhsNode, BinaryOperator.Divide, massNode);

                            string dVar = $"d{field}_dt[{i},{j}]";
                            string icVar = $"{field}_0[{i},{j}]";
                            lowered.Statements.Add(new EquationNode(new VariableNode(icVar), ctx.ExpandExpr2D(icExpr, i, j)));
                            lowered.Statements.Add(new EquationNode(new VariableNode(dVar), derivExpr) { Line = teq.Eq.Line });

                            var intCall = new FunctionCallNode("Integral", new List<ExpressionNode>
                            {
                                new VariableNode(dVar),
                                new VariableNode(spec.Time.Name),
                                new NumberNode(t0),
                                new NumberNode(t1)
                            });
                            lowered.Statements.Add(new EquationNode(
                                new VariableNode($"{field}[{i},{j}]"),
                                new BinaryOperationNode(new VariableNode(icVar), BinaryOperator.Add, intCall))
                            { Line = teq.Eq.Line });
                            totalLowered += 2;
                        }
                    }
                }

                foreach (var seq in steadyPdeEqs)
                {
                    for (int i = iStart; i <= iEnd; i++)
                        for (int j = jStart; j <= jEnd; j++)
                        {
                            lowered.Statements.Add(new EquationNode(
                                ctx.ExpandExpr2D(seq.LeftHandSide, i, j),
                                ctx.ExpandExpr2D(seq.RightHandSide, i, j))
                            { Line = seq.Line });
                            totalLowered++;
                        }
                }

                if (!nonEqStmts.OfType<DirectiveNode>().Any(d => d.Text.TrimStart().StartsWith("$IntegralTable", StringComparison.OrdinalIgnoreCase)))
                {
                    string stepSuffix = spec.Time.OutputStep > 0
                        ? $":{spec.Time.OutputStep.ToString(CultureInfo.InvariantCulture)}"
                        : "";
                    int midX = (nx + 1) / 2, midY = (ny + 1) / 2;
                    string cols = string.Join(", ", primaryFields.Select(f => $"{f}[{midX},{midY}]"));
                    lowered.Statements.Add(new DirectiveNode($"$IntegralTable {spec.Time.Name}{stepSuffix}, {cols}"));
                }
            }
            else
            {
                // Steady-state 2D nonlinear elliptic PDE system
                foreach (var seq in steadyPdeEqs)
                {
                    for (int i = iStart; i <= iEnd; i++)
                    {
                        for (int j = jStart; j <= jEnd; j++)
                        {
                            lowered.Statements.Add(new EquationNode(
                                ctx.ExpandExpr2D(seq.LeftHandSide, i, j),
                                ctx.ExpandExpr2D(seq.RightHandSide, i, j))
                            { Line = seq.Line });
                            totalLowered++;
                        }
                    }
                }
            }
        }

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

    // =========================================================================
    // Boundary Emission (1D & 2D, with explicit Neumann fast-path for clean MOL)
    // =========================================================================

    private static void EmitBoundaryNode1D(
        EesFileNode lowered,
        PdeProblemSpec spec,
        StencilContext ctx,
        string field,
        int i,
        string side,
        ref int count)
    {
        string axis = ctx.AxisNames[0];
        var bc = FindMatchingBc(spec, axis, side, field);
        if (bc?.Equation == null)
            throw new InvalidOperationException($"Missing boundary condition for field '{field}' at {axis} ({side}). Add {{$BC {axis}={(side == "min" ? "min" : "max")}: {field} = ...}}.");

        // Fast explicit rewrite for pure zero-Neumann `PD(u, x) = 0` so MOL stays 100% explicit O(N)
        if (TryRewriteZeroNeumann1D(bc.Equation, field, axis, i, ctx.GridN[0], out var explicitNeumann))
        {
            lowered.Statements.Add(explicitNeumann);
            count++;
            return;
        }

        lowered.Statements.Add(new EquationNode(
            ctx.ExpandExpr1D(bc.Equation.LeftHandSide, i),
            ctx.ExpandExpr1D(bc.Equation.RightHandSide, i))
        { Line = bc.Equation.Line });
        count++;
    }

    private static void EmitBoundaryNode2D(
        EesFileNode lowered,
        PdeProblemSpec spec,
        StencilContext ctx,
        string field,
        int i,
        int j,
        bool onXMin,
        bool onXMax,
        bool onYMin,
        bool onYMax,
        ref int count)
    {
        string ax = ctx.AxisNames[0], ay = ctx.AxisNames[1];
        BoundaryConditionSpec? bcX = onXMin ? FindMatchingBc(spec, ax, "min", field)
                                   : onXMax ? FindMatchingBc(spec, ax, "max", field) : null;
        BoundaryConditionSpec? bcY = onYMin ? FindMatchingBc(spec, ay, "min", field)
                                   : onYMax ? FindMatchingBc(spec, ay, "max", field) : null;

        // At corners, prefer Dirichlet BC over Neumann/Robin; otherwise prefer X wall
        BoundaryConditionSpec? chosen = null;
        if (bcX != null && bcY != null)
            chosen = IsDirichletFor(bcX.Equation, field) ? bcX : (IsDirichletFor(bcY.Equation, field) ? bcY : bcX);
        else
            chosen = bcX ?? bcY;

        if (chosen?.Equation == null)
        {
            string where = onXMin ? $"{ax}=min" : onXMax ? $"{ax}=max" : onYMin ? $"{ay}=min" : $"{ay}=max";
            throw new InvalidOperationException($"Missing 2D boundary condition for field '{field}' at {where}. Add {{$BC {where}: ...}} or {{$BC boundary: ...}}.");
        }

        lowered.Statements.Add(new EquationNode(
            ctx.ExpandExpr2D(chosen.Equation.LeftHandSide, i, j),
            ctx.ExpandExpr2D(chosen.Equation.RightHandSide, i, j))
        { Line = chosen.Equation.Line });
        count++;
    }

    private static bool TryRewriteZeroNeumann1D(EquationNode eq, string field, string axis, int i, int nx, out EquationNode rewritten)
    {
        rewritten = null!;
        bool lhsIsPd = eq.LeftHandSide is FunctionCallNode fnL && IsFirstDerivOf(fnL, field, axis)
                       && eq.RightHandSide is NumberNode nR && Math.Abs(nR.Value) < 1e-15;
        bool rhsIsPd = eq.RightHandSide is FunctionCallNode fnR && IsFirstDerivOf(fnR, field, axis)
                       && eq.LeftHandSide is NumberNode nL && Math.Abs(nL.Value) < 1e-15;
        if (!lhsIsPd && !rhsIsPd) return false;

        // 2nd-order one-sided zero derivative:
        //   i=1:  (-3*u[1] + 4*u[2] - u[3]) = 0  => u[1] = (4*u[2] - u[3]) / 3
        //   i=nx: (3*u[nx] - 4*u[nx-1] + u[nx-2]) = 0 => u[nx] = (4*u[nx-1] - u[nx-2]) / 3
        int n1 = i == 1 ? 2 : nx - 1;
        int n2 = i == 1 ? 3 : nx - 2;
        var num = new BinaryOperationNode(
            new BinaryOperationNode(new NumberNode(4.0), BinaryOperator.Multiply, new VariableNode($"{field}[{n1}]")),
            BinaryOperator.Subtract,
            new VariableNode($"{field}[{n2}]"));
        rewritten = new EquationNode(
            new VariableNode($"{field}[{i}]"),
            new BinaryOperationNode(num, BinaryOperator.Divide, new NumberNode(3.0)))
        { Line = eq.Line };
        return true;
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
    // Stencil Expansion Engine (1D & 2D Finite Difference / Finite Volume)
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

        public ExpressionNode ExpandExpr1D(ExpressionNode expr, int i)
        {
            switch (expr)
            {
                case NumberNode or StringLiteralNode:
                    return expr;

                case VariableNode v:
                    if (_timeVar != null && string.Equals(v.Name, _timeVar, StringComparison.OrdinalIgnoreCase))
                        return v;
                    if (_axes.Contains(v.Name) || _fields.Contains(v.Name))
                        return new VariableNode($"{v.Name}[{i}]") { Line = v.Line };
                    return v;

                case UnaryOperationNode u:
                    return new UnaryOperationNode(u.Operator, ExpandExpr1D(u.Operand, i)) { Line = u.Line };

                case BinaryOperationNode b:
                    return new BinaryOperationNode(ExpandExpr1D(b.Left, i), b.Operator, ExpandExpr1D(b.Right, i)) { Line = b.Line };

                case NamedArgNode na:
                    return new NamedArgNode(na.Name, ExpandExpr1D(na.Value, i)) { Line = na.Line };

                case FunctionCallNode fn:
                    return ExpandCall1D(fn, i);

                default:
                    return expr;
            }
        }

        private ExpressionNode ExpandCall1D(FunctionCallNode fn, int i)
        {
            string up = fn.FunctionName.ToUpperInvariant();
            double dx = AxisSteps[0];
            int nx = GridN[0];
            bool per = Periodic[0];

            if (up == "PD")
            {
                if (fn.Arguments.Count < 2)
                    throw new InvalidOperationException("PD(expr, axis [, order]) requires at least 2 arguments.");
                var target = fn.Arguments[0];
                string ax = fn.Arguments[1] is VariableNode av ? av.Name : throw new InvalidOperationException("PD 2nd arg must be axis name.");
                _ = AxisIndex(ax);
                int order = fn.Arguments.Count >= 3 && fn.Arguments[2] is NumberNode on ? (int)Math.Round(on.Value) : 1;

                if (order == 1)
                {
                    if (per)
                    {
                        var fp = ExpandExpr1D(target, Wrap(i + 1, nx));
                        var fm = ExpandExpr1D(target, Wrap(i - 1, nx));
                        return Div(Sub(fp, fm), Num(2.0 * dx));
                    }
                    if (i == 1)
                    {
                        // 2nd-order forward: (-3*f1 + 4*f2 - f3) / (2*dx)
                        var f1 = ExpandExpr1D(target, 1);
                        var f2 = ExpandExpr1D(target, 2);
                        var f3 = ExpandExpr1D(target, 3);
                        return Div(Sub(Sub(Mul(Num(4.0), f2), Mul(Num(3.0), f1)), f3), Num(2.0 * dx));
                    }
                    if (i == nx)
                    {
                        // 2nd-order backward: (3*fn - 4*f_{n-1} + f_{n-2}) / (2*dx)
                        var fn0 = ExpandExpr1D(target, nx);
                        var fn1 = ExpandExpr1D(target, nx - 1);
                        var fn2 = ExpandExpr1D(target, nx - 2);
                        return Div(Add(Sub(Mul(Num(3.0), fn0), Mul(Num(4.0), fn1)), fn2), Num(2.0 * dx));
                    }
                    return Div(Sub(ExpandExpr1D(target, i + 1), ExpandExpr1D(target, i - 1)), Num(2.0 * dx));
                }

                if (order == 2)
                {
                    int ip = per ? Wrap(i + 1, nx) : Math.Min(nx, i + 1);
                    int im = per ? Wrap(i - 1, nx) : Math.Max(1, i - 1);
                    var fp = ExpandExpr1D(target, ip);
                    var fc = ExpandExpr1D(target, i);
                    var fm = ExpandExpr1D(target, im);
                    return Div(Add(Sub(fp, Mul(Num(2.0), fc)), fm), Num(dx * dx));
                }

                throw new InvalidOperationException($"PD order {order} is not supported (use 1 or 2).");
            }

            if (up == "LAP")
            {
                var target = fn.Arguments[0];
                int ip = per ? Wrap(i + 1, nx) : Math.Min(nx, i + 1);
                int im = per ? Wrap(i - 1, nx) : Math.Max(1, i - 1);
                var fp = ExpandExpr1D(target, ip);
                var fc = ExpandExpr1D(target, i);
                var fm = ExpandExpr1D(target, im);
                return Div(Add(Sub(fp, Mul(Num(2.0), fc)), fm), Num(dx * dx));
            }

            if (up == "DIV" || up == "DIV_GRAD")
            {
                // Conservative FVM: d/dx(D * du/dx) = (D_{i+1/2}*(u_{i+1}-u_i) - D_{i-1/2}*(u_i-u_{i-1})) / dx^2
                if (fn.Arguments.Count < 2)
                    throw new InvalidOperationException($"{up}(D, u [, axis]) requires diffusivity and field expressions.");
                var diffExpr = fn.Arguments[0];
                var uExpr = fn.Arguments[1];
                int ip = per ? Wrap(i + 1, nx) : Math.Min(nx, i + 1);
                int im = per ? Wrap(i - 1, nx) : Math.Max(1, i - 1);

                var dC = ExpandExpr1D(diffExpr, i);
                var dP = ExpandExpr1D(diffExpr, ip);
                var dM = ExpandExpr1D(diffExpr, im);
                var dHalfP = Mul(Num(0.5), Add(dC, dP));
                var dHalfM = Mul(Num(0.5), Add(dC, dM));

                var uC = ExpandExpr1D(uExpr, i);
                var uP = ExpandExpr1D(uExpr, ip);
                var uM = ExpandExpr1D(uExpr, im);

                var fluxP = Mul(dHalfP, Sub(uP, uC));
                var fluxM = Mul(dHalfM, Sub(uC, uM));
                return Div(Sub(fluxP, fluxM), Num(dx * dx));
            }

            if (up == "PD_UPWIND")
            {
                // Flux-split smooth upwind: 0.5*(v+|v|)*(u_i - u_{i-1})/dx + 0.5*(v-|v|)*(u_{i+1} - u_i)/dx
                if (fn.Arguments.Count < 3)
                    throw new InvalidOperationException("PD_UPWIND(u, vel, axis) requires 3 arguments.");
                var uExpr = fn.Arguments[0];
                var vel = ExpandExpr1D(fn.Arguments[1], i);
                int ip = per ? Wrap(i + 1, nx) : Math.Min(nx, i + 1);
                int im = per ? Wrap(i - 1, nx) : Math.Max(1, i - 1);

                var uC = ExpandExpr1D(uExpr, i);
                var uP = ExpandExpr1D(uExpr, ip);
                var uM = ExpandExpr1D(uExpr, im);
                var absV = new FunctionCallNode("Abs", new List<ExpressionNode> { vel });
                var vPos = Mul(Num(0.5), Add(vel, absV));
                var vNeg = Mul(Num(0.5), Sub(vel, absV));
                return Add(
                    Mul(vPos, Div(Sub(uC, uM), Num(dx))),
                    Mul(vNeg, Div(Sub(uP, uC), Num(dx))));
            }

            return new FunctionCallNode(fn.FunctionName, fn.Arguments.Select(a => ExpandExpr1D(a, i)).ToList()) { Line = fn.Line };
        }

        public ExpressionNode ExpandExpr2D(ExpressionNode expr, int i, int j)
        {
            switch (expr)
            {
                case NumberNode or StringLiteralNode:
                    return expr;

                case VariableNode v:
                    if (_timeVar != null && string.Equals(v.Name, _timeVar, StringComparison.OrdinalIgnoreCase))
                        return v;
                    if (string.Equals(v.Name, AxisNames[0], StringComparison.OrdinalIgnoreCase))
                        return new VariableNode($"{v.Name}[{i}]") { Line = v.Line };
                    if (string.Equals(v.Name, AxisNames[1], StringComparison.OrdinalIgnoreCase))
                        return new VariableNode($"{v.Name}[{j}]") { Line = v.Line };
                    if (_fields.Contains(v.Name))
                        return new VariableNode($"{v.Name}[{i},{j}]") { Line = v.Line };
                    return v;

                case UnaryOperationNode u:
                    return new UnaryOperationNode(u.Operator, ExpandExpr2D(u.Operand, i, j)) { Line = u.Line };

                case BinaryOperationNode b:
                    return new BinaryOperationNode(ExpandExpr2D(b.Left, i, j), b.Operator, ExpandExpr2D(b.Right, i, j)) { Line = b.Line };

                case NamedArgNode na:
                    return new NamedArgNode(na.Name, ExpandExpr2D(na.Value, i, j)) { Line = na.Line };

                case FunctionCallNode fn:
                    return ExpandCall2D(fn, i, j);

                default:
                    return expr;
            }
        }

        private ExpressionNode ExpandCall2D(FunctionCallNode fn, int i, int j)
        {
            string up = fn.FunctionName.ToUpperInvariant();
            double dx = AxisSteps[0], dy = AxisSteps[1];
            int nx = GridN[0], ny = GridN[1];
            bool px = Periodic[0], py = Periodic[1];

            if (up == "PD")
            {
                var target = fn.Arguments[0];
                string ax1 = fn.Arguments[1] is VariableNode av1 ? av1.Name : throw new InvalidOperationException("PD 2nd arg must be axis name.");
                int d1 = AxisIndex(ax1);

                // Mixed derivative PD(u, x, y)
                if (fn.Arguments.Count == 3 && fn.Arguments[2] is VariableNode av2)
                {
                    int d2 = AxisIndex(av2.Name);
                    if (d1 == d2)
                        return ExpandSecondDeriv2D(target, i, j, d1);

                    int ip = px ? Wrap(i + 1, nx) : Math.Min(nx, i + 1);
                    int im = px ? Wrap(i - 1, nx) : Math.Max(1, i - 1);
                    int jp = py ? Wrap(j + 1, ny) : Math.Min(ny, j + 1);
                    int jm = py ? Wrap(j - 1, ny) : Math.Max(1, j - 1);
                    var fpp = ExpandExpr2D(target, ip, jp);
                    var fpm = ExpandExpr2D(target, ip, jm);
                    var fmp = ExpandExpr2D(target, im, jp);
                    var fmm = ExpandExpr2D(target, im, jm);
                    return Div(Add(Sub(Sub(fpp, fpm), fmp), fmm), Num(4.0 * dx * dy));
                }

                int order = fn.Arguments.Count >= 3 && fn.Arguments[2] is NumberNode on ? (int)Math.Round(on.Value) : 1;
                if (order == 1) return ExpandFirstDeriv2D(target, i, j, d1);
                if (order == 2) return ExpandSecondDeriv2D(target, i, j, d1);
                throw new InvalidOperationException($"PD order {order} is not supported (use 1 or 2).");
            }

            if (up == "LAP")
            {
                var target = fn.Arguments[0];
                return Add(ExpandSecondDeriv2D(target, i, j, 0), ExpandSecondDeriv2D(target, i, j, 1));
            }

            if (up == "DIV")
            {
                var diffExpr = fn.Arguments[0];
                var uExpr = fn.Arguments[1];
                string ax = fn.Arguments.Count >= 3 && fn.Arguments[2] is VariableNode av ? av.Name : AxisNames[0];
                return ExpandDiv2D(diffExpr, uExpr, i, j, AxisIndex(ax));
            }

            if (up == "DIV_GRAD")
            {
                var diffExpr = fn.Arguments[0];
                var uExpr = fn.Arguments[1];
                return Add(ExpandDiv2D(diffExpr, uExpr, i, j, 0), ExpandDiv2D(diffExpr, uExpr, i, j, 1));
            }

            if (up == "PD_UPWIND")
            {
                var uExpr = fn.Arguments[0];
                var vel = ExpandExpr2D(fn.Arguments[1], i, j);
                string ax = fn.Arguments[2] is VariableNode av ? av.Name : AxisNames[0];
                int d = AxisIndex(ax);
                double h = AxisSteps[d];
                var uC = ExpandExpr2D(uExpr, i, j);
                ExpressionNode uP, uM;
                if (d == 0)
                {
                    uP = ExpandExpr2D(uExpr, px ? Wrap(i + 1, nx) : Math.Min(nx, i + 1), j);
                    uM = ExpandExpr2D(uExpr, px ? Wrap(i - 1, nx) : Math.Max(1, i - 1), j);
                }
                else
                {
                    uP = ExpandExpr2D(uExpr, i, py ? Wrap(j + 1, ny) : Math.Min(ny, j + 1));
                    uM = ExpandExpr2D(uExpr, i, py ? Wrap(j - 1, ny) : Math.Max(1, j - 1));
                }
                var absV = new FunctionCallNode("Abs", new List<ExpressionNode> { vel });
                return Add(
                    Mul(Mul(Num(0.5), Add(vel, absV)), Div(Sub(uC, uM), Num(h))),
                    Mul(Mul(Num(0.5), Sub(vel, absV)), Div(Sub(uP, uC), Num(h))));
            }

            return new FunctionCallNode(fn.FunctionName, fn.Arguments.Select(a => ExpandExpr2D(a, i, j)).ToList()) { Line = fn.Line };
        }

        private ExpressionNode ExpandFirstDeriv2D(ExpressionNode target, int i, int j, int axis)
        {
            double h = AxisSteps[axis];
            int n = GridN[axis];
            bool per = Periodic[axis];
            int idx = axis == 0 ? i : j;

            ExpressionNode At(int k) => axis == 0 ? ExpandExpr2D(target, k, j) : ExpandExpr2D(target, i, k);

            if (per) return Div(Sub(At(Wrap(idx + 1, n)), At(Wrap(idx - 1, n))), Num(2.0 * h));
            if (idx == 1) return Div(Sub(Sub(Mul(Num(4.0), At(2)), Mul(Num(3.0), At(1))), At(3)), Num(2.0 * h));
            if (idx == n) return Div(Add(Sub(Mul(Num(3.0), At(n)), Mul(Num(4.0), At(n - 1))), At(n - 2)), Num(2.0 * h));
            return Div(Sub(At(idx + 1), At(idx - 1)), Num(2.0 * h));
        }

        private ExpressionNode ExpandSecondDeriv2D(ExpressionNode target, int i, int j, int axis)
        {
            double h = AxisSteps[axis];
            int n = GridN[axis];
            bool per = Periodic[axis];
            int idx = axis == 0 ? i : j;

            ExpressionNode At(int k) => axis == 0 ? ExpandExpr2D(target, k, j) : ExpandExpr2D(target, i, k);
            int ip = per ? Wrap(idx + 1, n) : Math.Min(n, idx + 1);
            int im = per ? Wrap(idx - 1, n) : Math.Max(1, idx - 1);
            return Div(Add(Sub(At(ip), Mul(Num(2.0), At(idx))), At(im)), Num(h * h));
        }

        private ExpressionNode ExpandDiv2D(ExpressionNode diffExpr, ExpressionNode uExpr, int i, int j, int axis)
        {
            double h = AxisSteps[axis];
            int n = GridN[axis];
            bool per = Periodic[axis];
            int idx = axis == 0 ? i : j;
            int ip = per ? Wrap(idx + 1, n) : Math.Min(n, idx + 1);
            int im = per ? Wrap(idx - 1, n) : Math.Max(1, idx - 1);

            ExpressionNode DAt(int k) => axis == 0 ? ExpandExpr2D(diffExpr, k, j) : ExpandExpr2D(diffExpr, i, k);
            ExpressionNode UAt(int k) => axis == 0 ? ExpandExpr2D(uExpr, k, j) : ExpandExpr2D(uExpr, i, k);

            var dC = DAt(idx);
            var dHalfP = Mul(Num(0.5), Add(dC, DAt(ip)));
            var dHalfM = Mul(Num(0.5), Add(dC, DAt(im)));
            var uC = UAt(idx);
            return Div(Sub(Mul(dHalfP, Sub(UAt(ip), uC)), Mul(dHalfM, Sub(uC, UAt(im)))), Num(h * h));
        }

        private static NumberNode Num(double v) => new(v);
        private static BinaryOperationNode Add(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Add, b);
        private static BinaryOperationNode Sub(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Subtract, b);
        private static BinaryOperationNode Mul(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Multiply, b);
        private static BinaryOperationNode Div(ExpressionNode a, ExpressionNode b) => new(a, BinaryOperator.Divide, b);
    }
}
