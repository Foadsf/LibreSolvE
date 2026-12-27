// LibreSolvE.Core/Solver/ComplexEquationSolver.cs
// Full canonical EES $Complex On engine using System.Numerics.Complex.
// Evaluates complex arithmetic (+, -, *, /, ^), polar literals (r<theta -> r*CIS(theta)),
// complex elementary functions (sqrt, exp, ln, log10, sin, cos, tan, sinh, cosh, tanh),
// complex accessors (Real, Imag, Magnitude/Abs, Angle, AngleRad, Conj, CIS),
// and solves simultaneous nonlinear complex systems F(z) = 0 by splitting into
// a 2n x 2n real/imaginary system solved with damped Newton-Levenberg-Marquardt.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Units;
using MathNet.Numerics.LinearAlgebra;
using MathVec = MathNet.Numerics.LinearAlgebra.Vector<double>;
using MathMat = MathNet.Numerics.LinearAlgebra.Matrix<double>;

namespace LibreSolvE.Core.Solver;

public static class ComplexEquationSolver
{
    public static bool TrySolveComplexSystem(
        List<EquationNode> equations,
        VariableStore store,
        UnitSystemConfig unitSystem,
        SolverSettings settings,
        out Dictionary<string, Complex> solvedComplex,
        out string? errorMessage)
    {
        solvedComplex = new Dictionary<string, Complex>(StringComparer.OrdinalIgnoreCase);
        errorMessage = null;

        // Seed known explicit variables from store
        var values = new Dictionary<string, Complex>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in store.GetAllVariableNames())
        {
            if (store.IsUserExplicitlySet(name))
                values[name] = new Complex(store.GetVariable(name), 0.0);
        }

        // Iterative explicit propagation for complex assignments (e.g., z1 = 1.663*CIS(45))
        var remaining = new List<EquationNode>(equations);
        bool progress = true;
        while (progress)
        {
            progress = false;
            var next = new List<EquationNode>();
            foreach (var eq in remaining)
            {
                if (eq.LeftHandSide is VariableNode lv &&
                    !values.ContainsKey(lv.Name) &&
                    AllVarsKnown(eq.RightHandSide, values, lv.Name))
                {
                    var v = EvalComplex(eq.RightHandSide, values, unitSystem);
                    if (IsFinite(v))
                    {
                        values[lv.Name] = v;
                        progress = true;
                        continue;
                    }
                }
                next.Add(eq);
            }
            remaining = next;
        }

        // Collect remaining unknown complex variables
        var unknownSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var eq in remaining)
        {
            CollectVars(eq.LeftHandSide, unknownSet);
            CollectVars(eq.RightHandSide, unknownSet);
        }
        unknownSet.Remove("i");
        unknownSet.Remove("j");
        unknownSet.Remove("pi");
        unknownSet.Remove("pi#");
        unknownSet.RemoveWhere(v => values.ContainsKey(v) || VariableStore.IsBuiltInConstant(v));

        var unknowns = unknownSet.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();

        if (remaining.Count > 0 && unknowns.Count > 0)
        {
            if (remaining.Count != unknowns.Count)
            {
                errorMessage = $"Complex system mismatch: {remaining.Count} equations for {unknowns.Count} unknowns ({string.Join(", ", unknowns)}).";
                return false;
            }

            int n = unknowns.Count;
            int m = 2 * n;
            var x = MathVec.Build.Dense(m);
            for (int k = 0; k < n; k++)
            {
                double g = settings.HasGuessValue(unknowns[k]) ? settings.GetGuessValue(unknowns[k]) : 1.0;
                x[2 * k] = g;
                x[2 * k + 1] = 0.5; // non-zero imaginary seed breaks real-axis symmetry for roots like z^5 + 9 + 9i = 0
            }

            MathVec EvalResiduals(MathVec vec)
            {
                for (int k = 0; k < n; k++)
                    values[unknowns[k]] = new Complex(vec[2 * k], vec[2 * k + 1]);
                var r = MathVec.Build.Dense(m);
                for (int i = 0; i < n; i++)
                {
                    var diff = EvalComplex(remaining[i].LeftHandSide, values, unitSystem)
                             - EvalComplex(remaining[i].RightHandSide, values, unitSystem);
                    r[2 * i] = double.IsFinite(diff.Real) ? diff.Real : 1e12;
                    r[2 * i + 1] = double.IsFinite(diff.Imaginary) ? diff.Imaginary : 1e12;
                }
                return r;
            }

            double tol = Math.Max(1e-11, settings.Tolerance);
            double lambda = 1e-4;
            var f = EvalResiduals(x);
            double bestNorm = f.InfinityNorm();
            bool converged = bestNorm < tol;

            // Try multi-start seeds if first start stalls (important for complex polynomial roots)
            double[] imagSeeds = { 0.5, -1.2, 2.0, -0.5 };
            for (int attempt = 0; attempt < imagSeeds.Length && !converged; attempt++)
            {
                if (attempt > 0)
                {
                    for (int k = 0; k < n; k++)
                    {
                        double g = settings.HasGuessValue(unknowns[k]) ? settings.GetGuessValue(unknowns[k]) : (attempt % 2 == 0 ? 1.5 : -1.5);
                        x[2 * k] = g;
                        x[2 * k + 1] = imagSeeds[attempt];
                    }
                    lambda = 1e-3;
                    f = EvalResiduals(x);
                    bestNorm = f.InfinityNorm();
                }

                for (int iter = 0; iter < Math.Max(150, settings.MaxIterations); iter++)
                {
                    if (bestNorm < tol) { converged = true; break; }

                    var J = MathMat.Build.Dense(m, m);
                    for (int j = 0; j < m; j++)
                    {
                        double h = Math.Max(1e-7, 1e-6 * Math.Abs(x[j]));
                        var xp = x.Clone();
                        xp[j] += h;
                        var fp = EvalResiduals(xp);
                        for (int i = 0; i < m; i++)
                            J[i, j] = (fp[i] - f[i]) / h;
                    }

                    MathVec? step = null;
                    try
                    {
                        var Jt = J.Transpose();
                        var A = Jt * J + lambda * MathMat.Build.DenseIdentity(m);
                        step = A.Solve(-(Jt * f));
                    }
                    catch (Exception caught) when (caught is not OperationCanceledException)
                    {
                        lambda *= 10.0;
                        continue;
                    }

                    if (step == null || step.Exists(v => !double.IsFinite(v)))
                    {
                        lambda *= 10.0;
                        continue;
                    }

                    // Line search with backtracking
                    double alpha = 1.0;
                    bool accepted = false;
                    for (int ls = 0; ls < 12; ls++)
                    {
                        var xCand = x + alpha * step;
                        var fCand = EvalResiduals(xCand);
                        double nCand = fCand.InfinityNorm();
                        if (nCand < bestNorm)
                        {
                            x = xCand;
                            f = fCand;
                            bestNorm = nCand;
                            lambda = Math.Max(1e-10, lambda * 0.3);
                            accepted = true;
                            break;
                        }
                        alpha *= 0.5;
                    }

                    if (!accepted)
                        lambda = Math.Min(1e8, lambda * 10.0);
                    if (bestNorm < tol) { converged = true; break; }
                }
            }

            if (!converged)
            {
                errorMessage = $"Complex solver did not converge (residual = {bestNorm:E3}).";
                return false;
            }
            for (int k = 0; k < n; k++)
                values[unknowns[k]] = new Complex(x[2 * k], x[2 * k + 1]);
        }

        // Write solved complex values back to VariableStore (real part + formatted complex string + _re/_im/_mag/_ang)
        foreach (var kvp in values)
        {
            solvedComplex[kvp.Key] = kvp.Value;
            store.SetSolvedVariable(kvp.Key, kvp.Value.Real);
            if (Math.Abs(kvp.Value.Imaginary) > 1e-12)
            {
                string sign = kvp.Value.Imaginary >= 0 ? "+" : "-";
                double deg = kvp.Value.Phase * 180.0 / Math.PI;
                store.SetUnit(kvp.Key, $"{sign} {Math.Abs(kvp.Value.Imaginary):G6}i  ({kvp.Value.Magnitude:G6}∠{deg:F2}°)");
            }
        }
        return true;
    }

    public static Complex EvalComplex(ExpressionNode node, Dictionary<string, Complex> vars, UnitSystemConfig unitSystem)
    {
        switch (node)
        {
            case NumberNode n:
                return new Complex(n.Value, 0.0);
            case VariableNode v:
            {
                if (string.Equals(v.Name, "i", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(v.Name, "j", StringComparison.OrdinalIgnoreCase))
                    return Complex.ImaginaryOne;
                if (string.Equals(v.Name, "pi", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(v.Name, "pi#", StringComparison.OrdinalIgnoreCase))
                    return new Complex(Math.PI, 0.0);
                if (vars.TryGetValue(v.Name, out var cv)) return cv;
                return Complex.Zero;
            }
            case UnaryOperationNode u:
            {
                var op = EvalComplex(u.Operand, vars, unitSystem);
                return u.Operator == UnaryOperator.Minus ? -op : op;
            }
            case BinaryOperationNode b:
            {
                var l = EvalComplex(b.Left, vars, unitSystem);
                var r = EvalComplex(b.Right, vars, unitSystem);
                return b.Operator switch
                {
                    BinaryOperator.Add => l + r,
                    BinaryOperator.Subtract => l - r,
                    BinaryOperator.Multiply => l * r,
                    BinaryOperator.Divide => l / r,
                    BinaryOperator.Power => Complex.Pow(l, r),
                    _ => Complex.Zero
                };
            }
            case FunctionCallNode fn:
            {
                string f = fn.FunctionName.ToUpperInvariant();
                if (fn.Arguments.Count == 1)
                {
                    var a = EvalComplex(fn.Arguments[0], vars, unitSystem);
                    double toRad = unitSystem.TrigInDegrees ? Math.PI / 180.0 : 1.0;
                    double fromRad = unitSystem.TrigInDegrees ? 180.0 / Math.PI : 1.0;
                    return f switch
                    {
                        "CIS" => Complex.FromPolarCoordinates(1.0, a.Real * toRad),
                        "REAL" => new Complex(a.Real, 0.0),
                        "IMAG" => new Complex(a.Imaginary, 0.0),
                        "MAGNITUDE" or "ABS" => new Complex(a.Magnitude, 0.0),
                        "ANGLE" => new Complex(a.Phase * fromRad, 0.0),
                        "ANGLEDEG" => new Complex(a.Phase * 180.0 / Math.PI, 0.0),
                        "ANGLERAD" => new Complex(a.Phase, 0.0),
                        "CONJ" => Complex.Conjugate(a),
                        "SQRT" => Complex.Sqrt(a),
                        "EXP" => Complex.Exp(a),
                        "LN" or "LOG" => Complex.Log(a),
                        "LOG10" => Complex.Log10(a),
                        "SIN" => Complex.Sin(a * toRad),
                        "COS" => Complex.Cos(a * toRad),
                        "TAN" => Complex.Tan(a * toRad),
                        "SINH" => Complex.Sinh(a),
                        "COSH" => Complex.Cosh(a),
                        "TANH" => Complex.Tanh(a),
                        _ => a
                    };
                }
                if (fn.Arguments.Count == 2 && f == "CONVERT")
                {
                    string fromU = UnitChecker.ExtractUnitArgText(fn.Arguments[0]) ?? "";
                    string toU = UnitChecker.ExtractUnitArgText(fn.Arguments[1]) ?? "";
                    return new Complex(DimensionalUnits.ConvertFactor(fromU, toU), 0.0);
                }
                if (fn.Arguments.Count == 3 && f == "CONVERTTEMP")
                {
                    string fromU = UnitChecker.ExtractUnitArgText(fn.Arguments[0]) ?? "";
                    string toU = UnitChecker.ExtractUnitArgText(fn.Arguments[1]) ?? "";
                    double val = EvalComplex(fn.Arguments[2], vars, unitSystem).Real;
                    return new Complex(DimensionalUnits.ConvertTemperature(fromU, toU, val), 0.0);
                }
                if (ThermophysicalProperties.IsPropertyFunction(fn.FunctionName) && fn.Arguments.Count >= 1)
                {
                    string fluid = fn.Arguments[0] switch
                    {
                        StringLiteralNode sl => sl.Value,
                        VariableNode vn => vn.Name,
                        _ => fn.Arguments[0].ToString() ?? "Water"
                    };
                    var named = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    for (int idx = 1; idx < fn.Arguments.Count; idx++)
                    {
                        if (fn.Arguments[idx] is NamedArgNode na)
                            named[na.Name] = EvalComplex(na.Value, vars, unitSystem).Real;
                    }
                    return new Complex(ThermophysicalProperties.Evaluate(fn.FunctionName, fluid, named, unitSystem), 0.0);
                }
                if (fn.Arguments.Count == 2 && f == "ATAN2")
                {
                    double y = EvalComplex(fn.Arguments[0], vars, unitSystem).Real;
                    double x = EvalComplex(fn.Arguments[1], vars, unitSystem).Real;
                    double ang = Math.Atan2(y, x);
                    return new Complex(unitSystem.TrigInDegrees ? ang * 180.0 / Math.PI : ang, 0.0);
                }
                return Complex.Zero;
            }
            default:
                return Complex.Zero;
        }
    }

    private static bool IsFinite(Complex c) => double.IsFinite(c.Real) && double.IsFinite(c.Imaginary);

    private static bool AllVarsKnown(ExpressionNode node, Dictionary<string, Complex> known, string target)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectVars(node, set);
        foreach (var v in set)
        {
            if (string.Equals(v, "i", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "j", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "pi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "pi#", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(v, target, StringComparison.OrdinalIgnoreCase)) return false;
            if (!known.ContainsKey(v)) return false;
        }
        return true;
    }

    private static void CollectVars(ExpressionNode node, HashSet<string> vars)
    {
        switch (node)
        {
            case VariableNode v: vars.Add(v.Name); break;
            case UnaryOperationNode u: CollectVars(u.Operand, vars); break;
            case BinaryOperationNode b: CollectVars(b.Left, vars); CollectVars(b.Right, vars); break;
            case NamedArgNode na: CollectVars(na.Value, vars); break;
            case FunctionCallNode fn:
            {
                string f = fn.FunctionName.ToUpperInvariant();
                if (f == "CONVERT") break;
                if (f == "CONVERTTEMP" && fn.Arguments.Count >= 3) { CollectVars(fn.Arguments[2], vars); break; }
                int start = ThermophysicalProperties.IsPropertyFunction(fn.FunctionName) ? 1 : 0;
                for (int idx = start; idx < fn.Arguments.Count; idx++) CollectVars(fn.Arguments[idx], vars);
                break;
            }
        }
    }
}
