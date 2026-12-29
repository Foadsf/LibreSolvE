// LibreSolvE.Core/Evaluation/FunctionRegistry.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Units;
using MathNet.Numerics;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// Manages built-in mathematical, statistical, and engineering functions with
/// full EES Chapter 4 compatibility (including $UnitSystem Deg/Rad trig support).
/// </summary>
public class FunctionRegistry
{
    public delegate double FunctionDelegate(double[] args);

    private readonly Dictionary<string, FunctionInfo> _functions =
        new(StringComparer.OrdinalIgnoreCase);

    public UnitSystemConfig UnitSystem { get; set; } = new();
    /// <summary>The results of Uncertainty Propagation for UncertaintyOf and Uncert.ParDif; empty while it is calculating, null in other calculations.</summary>
    internal IReadOnlyList<Analysis.UncertaintyResult>? Uncertainties { get; set; }

    private readonly Random _rng = new(42);

    public FunctionRegistry()
    {
        RegisterBuiltInFunctions();
    }

    public class FunctionInfo
    {
        public string Name { get; }
        public int MinArgs { get; }
        public int MaxArgs { get; }
        public string Category { get; }
        public string Signature { get; }
        /// <summary>What the function gives, in a few words; may be empty.</summary>
        public string Description { get; }
        public FunctionDelegate Implementation { get; }

        public FunctionInfo(string name, int minArgs, int maxArgs, FunctionDelegate implementation,
            string category = "Math", string signature = "", string description = "")
        {
            Name = name;
            MinArgs = minArgs;
            MaxArgs = maxArgs;
            Category = category;
            Signature = string.IsNullOrEmpty(signature) ? $"{name}(...)" : signature;
            Description = description.Length > 0 ? description : FunctionDescriptions.Of(name);
            Implementation = implementation ?? throw new ArgumentNullException(nameof(implementation));
        }
    }

    public void RegisterFunction(string name, int minArgs, int maxArgs, FunctionDelegate implementation,
        string category = "Math", string signature = "", string description = "")
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Function name cannot be empty.", nameof(name));
        _functions[name] = new FunctionInfo(name, minArgs, maxArgs, implementation, category, signature, description);
    }

    public bool HasFunction(string name) => _functions.ContainsKey(name);

    public IReadOnlyCollection<FunctionInfo> GetAllFunctions() => _functions.Values;

    public FunctionInfo GetFunctionInfo(string name)
    {
        if (_functions.TryGetValue(name, out var info)) return info;
        throw new KeyNotFoundException($"There is no function '{name}'. If it is part of an EES library, {IO.UserlibLoader.Hint}");
    }

    public double EvaluateFunction(string name, double[] args)
    {
        var info = GetFunctionInfo(name);
        int argCount = args?.Length ?? 0;
        if (argCount < info.MinArgs)
            throw new ArgumentException($"Function '{name}' requires at least {info.MinArgs} argument(s), got {argCount}.");
        if (info.MaxArgs >= 0 && argCount > info.MaxArgs)
            throw new ArgumentException($"Function '{name}' accepts at most {info.MaxArgs} argument(s), got {argCount}.");

        try
        {
            return info.Implementation(args ?? Array.Empty<double>());
        }
        catch (UnitsNet.UnitNotFoundException unitEx)
        {
            throw new ArgumentException($"Unit error evaluating '{name}': {unitEx.Message}", unitEx);
        }
        catch (Exception ex) when (ex is not ArgumentException)
        {
            throw new InvalidOperationException($"Error evaluating function '{name}': {ex.Message}", ex);
        }
    }

    private double ToRad(double angle) => UnitSystem.TrigInDegrees ? angle * Math.PI / 180.0 : angle;
    private double FromRad(double rad) => UnitSystem.TrigInDegrees ? rad * 180.0 / Math.PI : rad;

    private void RegisterBuiltInFunctions()
    {
        // --- Trigonometric (respecting $UnitSystem Deg/Rad) ---
        RegisterFunction("SIN", 1, 1, a => Math.Sin(ToRad(a[0])), "Trig", "SIN(x)");
        RegisterFunction("COS", 1, 1, a => Math.Cos(ToRad(a[0])), "Trig", "COS(x)");
        RegisterFunction("TAN", 1, 1, a => Math.Tan(ToRad(a[0])), "Trig", "TAN(x)");
        RegisterFunction("SEC", 1, 1, a => 1.0 / Math.Cos(ToRad(a[0])), "Trig", "SEC(x)");
        RegisterFunction("CSC", 1, 1, a => 1.0 / Math.Sin(ToRad(a[0])), "Trig", "CSC(x)");
        RegisterFunction("COT", 1, 1, a => 1.0 / Math.Tan(ToRad(a[0])), "Trig", "COT(x)");
        RegisterFunction("ASIN", 1, 1, a => FromRad(Math.Asin(a[0])), "Trig", "ASIN(x)");
        RegisterFunction("ARCSIN", 1, 1, a => FromRad(Math.Asin(a[0])), "Trig", "ARCSIN(x)");
        RegisterFunction("ACOS", 1, 1, a => FromRad(Math.Acos(a[0])), "Trig", "ACOS(x)");
        RegisterFunction("ARCCOS", 1, 1, a => FromRad(Math.Acos(a[0])), "Trig", "ARCCOS(x)");
        RegisterFunction("ATAN", 1, 1, a => FromRad(Math.Atan(a[0])), "Trig", "ATAN(x)");
        RegisterFunction("ARCTAN", 1, 1, a => FromRad(Math.Atan(a[0])), "Trig", "ARCTAN(x)");
        RegisterFunction("ATAN2", 2, 2, a => FromRad(Math.Atan2(a[0], a[1])), "Trig", "ATAN2(y, x)");
        RegisterFunction("ARCTAN2", 2, 2, a => FromRad(Math.Atan2(a[0], a[1])), "Trig", "ARCTAN2(y, x)");

        // Always-degree trig helpers
        RegisterFunction("SIND", 1, 1, a => Math.Sin(a[0] * Math.PI / 180.0), "Trig", "SIND(deg)");
        RegisterFunction("COSD", 1, 1, a => Math.Cos(a[0] * Math.PI / 180.0), "Trig", "COSD(deg)");
        RegisterFunction("TAND", 1, 1, a => Math.Tan(a[0] * Math.PI / 180.0), "Trig", "TAND(deg)");

        // --- Hyperbolic ---
        RegisterFunction("SINH", 1, 1, a => Math.Sinh(a[0]), "Hyperbolic", "SINH(x)");
        RegisterFunction("COSH", 1, 1, a => Math.Cosh(a[0]), "Hyperbolic", "COSH(x)");
        RegisterFunction("TANH", 1, 1, a => Math.Tanh(a[0]), "Hyperbolic", "TANH(x)");
        RegisterFunction("ASINH", 1, 1, a => Math.Asinh(a[0]), "Hyperbolic", "ASINH(x)");
        RegisterFunction("ARCSINH", 1, 1, a => Math.Asinh(a[0]), "Hyperbolic", "ARCSINH(x)");
        RegisterFunction("ACOSH", 1, 1, a => Math.Acosh(a[0]), "Hyperbolic", "ACOSH(x)");
        RegisterFunction("ARCCOSH", 1, 1, a => Math.Acosh(a[0]), "Hyperbolic", "ARCCOSH(x)");
        RegisterFunction("ATANH", 1, 1, a => Math.Atanh(a[0]), "Hyperbolic", "ATANH(x)");
        RegisterFunction("ARCTANH", 1, 1, a => Math.Atanh(a[0]), "Hyperbolic", "ARCTANH(x)");

        // --- Exponential & Logarithmic ---
        RegisterFunction("EXP", 1, 1, a => Math.Exp(a[0]), "Math", "EXP(x)");
        RegisterFunction("LN", 1, 1, a =>
        {
            if (a[0] <= 0) throw new ArgumentOutOfRangeException(nameof(a), "LN argument must be positive.");
            return Math.Log(a[0]);
        }, "Math", "LN(x)");
        RegisterFunction("LOG", 1, 1, a =>
        {
            if (a[0] <= 0) throw new ArgumentOutOfRangeException(nameof(a), "LOG argument must be positive.");
            return Math.Log(a[0]);
        }, "Math", "LOG(x)");
        RegisterFunction("LOG10", 1, 1, a =>
        {
            if (a[0] <= 0) throw new ArgumentOutOfRangeException(nameof(a), "LOG10 argument must be positive.");
            return Math.Log10(a[0]);
        }, "Math", "LOG10(x)");
        RegisterFunction("LOG2", 1, 1, a =>
        {
            if (a[0] <= 0) throw new ArgumentOutOfRangeException(nameof(a), "LOG2 argument must be positive.");
            return Math.Log2(a[0]);
        }, "Math", "LOG2(x)");

        // --- Power & Roots ---
        RegisterFunction("SQRT", 1, 1, a =>
        {
            if (a[0] < 0) throw new ArgumentOutOfRangeException(nameof(a), "SQRT argument cannot be negative.");
            return Math.Sqrt(a[0]);
        }, "Math", "SQRT(x)");
        RegisterFunction("CBRT", 1, 1, a => Math.Cbrt(a[0]), "Math", "CBRT(x)");
        RegisterFunction("POW", 2, 2, a => Math.Pow(a[0], a[1]), "Math", "POW(base, exp)");

        // --- Special Engineering Functions (Bessel, Error, Gamma) ---
        RegisterFunction("ERF", 1, 1, a => SpecialFunctions.Erf(a[0]), "Special", "ERF(x)");
        RegisterFunction("ERFC", 1, 1, a => SpecialFunctions.Erfc(a[0]), "Special", "ERFC(x)");
        RegisterFunction("GAMMA", 1, 1, a => SpecialFunctions.Gamma(a[0]), "Special", "GAMMA(x)");
        RegisterFunction("GAMMALN", 1, 1, a => SpecialFunctions.GammaLn(a[0]), "Special", "GAMMALN(x)");
        RegisterFunction("FACTORIAL", 1, 1, a => SpecialFunctions.Factorial(Math.Max(0, (int)Math.Round(a[0]))), "Special", "FACTORIAL(n)");
        RegisterFunction("GAMMA_", 1, 1, a => SpecialFunctions.Gamma(a[0]), "Special", "GAMMA_(x)");
        RegisterFunction("CHI_SQUARE", 2, 2, a => a[0] <= 0 ? 0 : SpecialFunctions.GammaLowerRegularized(a[1] / 2, a[0] / 2), "Special", "CHI_SQUARE(x, k)", "Cumulative chi-square distribution with k degrees of freedom");
        RegisterFunction("PROBABILITY", 4, 4, a => 0.5 * (SpecialFunctions.Erf((a[1] - a[2]) / (a[3] * Math.Sqrt(2))) - SpecialFunctions.Erf((a[0] - a[2]) / (a[3] * Math.Sqrt(2)))),
            "Special", "PROBABILITY(x1, x2, mu, sigma)", "Probability of a value between x1 and x2 in a normal distribution");
        RegisterFunction("SQUAREWAVE", 4, 4, a => a[0] - Math.Truncate(a[0] / a[1]) * a[1] <= a[1] / 2 ? a[2] : a[3], "Math", "SQUAREWAVE(time, period, value1, value2)");
        RegisterFunction("RANDG", 2, 3, a =>
        {
            var r = a.Length >= 3 && a[2] > 0 ? new Random((int)Math.Round(a[2])) : _rng;
            return a[0] + a[1] * Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        }, "Math", "RANDG(mean, sigma [, seed])", "Random number from a normal distribution");
        RegisterFunction("BESSELJ", 2, 2, a => SpecialFunctions.BesselJ(a[0], a[1]), "Special", "BESSELJ(n, x)");
        RegisterFunction("BESSELY", 2, 2, a => SpecialFunctions.BesselY(a[0], a[1]), "Special", "BESSELY(n, x)");
        RegisterFunction("BESSELI", 2, 2, a => SpecialFunctions.BesselI(a[0], a[1]), "Special", "BESSELI(n, x)");
        RegisterFunction("BESSELK", 2, 2, a => SpecialFunctions.BesselK(a[0], a[1]), "Special", "BESSELK(n, x)");
        RegisterFunction("BESSEL_J0", 1, 1, a => SpecialFunctions.BesselJ(0, a[0]), "Special", "BESSEL_J0(x)");
        RegisterFunction("BESSEL_J1", 1, 1, a => SpecialFunctions.BesselJ(1, a[0]), "Special", "BESSEL_J1(x)");
        RegisterFunction("BESSEL_Y0", 1, 1, a => SpecialFunctions.BesselY(0, a[0]), "Special", "BESSEL_Y0(x)");
        RegisterFunction("BESSEL_Y1", 1, 1, a => SpecialFunctions.BesselY(1, a[0]), "Special", "BESSEL_Y1(x)");
        RegisterFunction("BESSEL_I0", 1, 1, a => SpecialFunctions.BesselI(0, a[0]), "Special", "BESSEL_I0(x)");
        RegisterFunction("BESSEL_I1", 1, 1, a => SpecialFunctions.BesselI(1, a[0]), "Special", "BESSEL_I1(x)");
        RegisterFunction("BESSEL_K0", 1, 1, a => SpecialFunctions.BesselK(0, a[0]), "Special", "BESSEL_K0(x)");
        RegisterFunction("BESSEL_K1", 1, 1, a => SpecialFunctions.BesselK(1, a[0]), "Special", "BESSEL_K1(x)");

        // --- Rounding, Sign, Modulo, Step ---
        RegisterFunction("ABS", 1, 1, a => Math.Abs(a[0]), "Math", "ABS(x)");
        RegisterFunction("SIGN", 1, 1, a => Math.Sign(a[0]), "Math", "SIGN(x)");
        RegisterFunction("MOD", 2, 2, a => a[0] % a[1], "Math", "MOD(x, y)");
        RegisterFunction("CEIL", 1, 1, a => Math.Ceiling(Settle(a[0])), "Math", "CEIL(x)");
        RegisterFunction("FLOOR", 1, 1, a => Math.Floor(Settle(a[0])), "Math", "FLOOR(x)");
        RegisterFunction("ROUND", 1, 2, a => a.Length > 1
            ? Math.Round(a[0], (int)a[1], MidpointRounding.AwayFromZero)
            : Math.Round(a[0], MidpointRounding.AwayFromZero), "Math", "ROUND(x [, digits])");
        RegisterFunction("TRUNC", 1, 1, a => Math.Truncate(Settle(a[0])), "Math", "TRUNC(x)");
        RegisterFunction("STEP", 1, 1, a => a[0] >= 0.0 ? 1.0 : 0.0, "Logic", "STEP(x)");

        // --- Statistical & Aggregates ---
        RegisterFunction("MIN", 1, -1, a => a.Min(), "Statistics", "MIN(x1, x2, ...)");
        RegisterFunction("MAX", 1, -1, a => a.Max(), "Statistics", "MAX(x1, x2, ...)");
        RegisterFunction("AVERAGE", 1, -1, a => a.Average(), "Statistics", "AVERAGE(x1, x2, ...)");
        RegisterFunction("SUM", 1, -1, a => a.Sum(), "Statistics", "SUM(x1, x2, ...) | SUM(expr, i=1, N)");
        RegisterFunction("PRODUCT", 1, -1, a => a.Aggregate(1.0, (acc, v) => acc * v), "Statistics", "PRODUCT(x1, ...) | PRODUCT(expr, i=1, N)");
        RegisterFunction("STDDEV", 2, -1, a =>
        {
            double mean = a.Average();
            double sumSq = a.Sum(v => (v - mean) * (v - mean));
            return Math.Sqrt(sumSq / (a.Length - 1));
        }, "Statistics", "STDDEV(x1, x2, ...)");

        // --- Conditional IF (supports BOTH canonical EES 5-arg IF(A,B,X,Y,Z) and 3-arg IF(cond,t,f)) ---
        RegisterFunction("IF", 3, 5, a =>
        {
            if (a.Length == 5)
            {
                if (a[0] < a[1]) return a[2];
                if (Math.Abs(a[0] - a[1]) <= 1e-15 * Math.Max(1.0, Math.Abs(a[1]))) return a[3];
                return a[4];
            }
            if (a.Length == 3)
                return a[0] != 0.0 ? a[1] : a[2];
            throw new ArgumentException("IF expects either 5 arguments IF(A,B,X,Y,Z) (canonical EES) or 3 arguments IF(cond,trueVal,falseVal).");
        }, "Logic", "IF(A, B, X, Y, Z) | IF(cond, trueVal, falseVal)");

        RegisterFunction("RANDOM", 2, 3, a =>
        {
            var r = a.Length >= 3 && a[2] > 0 ? new Random((int)Math.Round(a[2])) : _rng;
            return a[0] + r.NextDouble() * (a[1] - a[0]);
        }, "Math", "RANDOM(low, high [, seed])");
        RegisterFunction("CIS", 1, 1, a => Math.Cos(ToRad(a[0])), "Complex", "CIS(angle)");
        RegisterFunction("REAL", 1, 1, a => a[0], "Complex", "REAL(z)");
        RegisterFunction("IMAG", 1, 1, a => 0.0, "Complex", "IMAG(z)");
        RegisterFunction("CONJ", 1, 1, a => a[0], "Complex", "CONJ(z)");
        RegisterFunction("MAGNITUDE", 1, 2, a => a.Length == 2 ? Math.Sqrt(a[0] * a[0] + a[1] * a[1]) : Math.Abs(a[0]), "Complex", "MAGNITUDE(z)");
        RegisterFunction("ANGLE", 1, 2, a => a.Length == 2 ? FromRad(Math.Atan2(a[1], a[0])) : (a[0] >= 0 ? 0.0 : FromRad(Math.PI)), "Complex", "ANGLE(z)");
        RegisterFunction("ANGLERAD", 1, 2, a => a.Length == 2 ? Math.Atan2(a[1], a[0]) : (a[0] >= 0 ? 0.0 : Math.PI), "Complex", "ANGLERAD(z)");
        RegisterFunction("RGB", 3, 3, a => Math.Clamp((int)Math.Round(a[0]), 0, 255) + 256.0 * Math.Clamp((int)Math.Round(a[1]), 0, 255) + 65536.0 * Math.Clamp((int)Math.Round(a[2]), 0, 255), "Diagram", "RGB(r, g, b)");

        // Placeholders for special evaluator-dispatched functions
        RegisterFunction("CONVERT", 2, 2, _ => throw new NotImplementedException("Dispatched by evaluator."), "Units", "CONVERT('from', 'to')");
        RegisterFunction("CONVERTTEMP", 3, 3, _ => throw new NotImplementedException("Dispatched by evaluator."), "Units", "CONVERTTEMP('from', 'to', val)");
        RegisterFunction("UNITSYSTEM", 1, 1, _ => throw new NotImplementedException("Dispatched by evaluator."), "Units", "UNITSYSTEM('SI')");
        RegisterFunction("INTEGRAL", 2, 5, _ => throw new NotImplementedException("Dispatched by ODE engine."), "Calculus", "INTEGRAL(integrand, var, low, high [, step])");
        RegisterFunction("INTEGRALVALUE", 2, 2, _ => throw new NotImplementedException("Dispatched by evaluator."), "Calculus", "INTEGRALVALUE(t, 'Var')");

        // Built-in Fluid Mechanics, Heat Transfer, Gas Dynamics & Complex/Phasor Libraries
        EngineeringLibraries.RegisterAll(this);
    }

    /// <summary>
    /// A value within a few rounding errors of an integer is that integer. 24*0.0254/0.0381 is 16 in the 80-bit arithmetic of EES
    /// and 15.999999999999998 in doubles, where Floor would lose a whole tube.
    /// </summary>
    private static double Settle(double x) => Math.Abs(x - Math.Round(x)) <= 8 * 2.220446049250313e-16 * Math.Abs(x) ? Math.Round(x) : x;
}
