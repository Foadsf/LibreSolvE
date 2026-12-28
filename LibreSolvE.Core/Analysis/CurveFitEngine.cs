// LibreSolvE.Core/Analysis/CurveFitEngine.cs
// Reusable Curve Fitting & Linear/Polynomial/Exponential/Power/Log Regression engine
// matching EES TCurveFitDlg & TLinearRegressionDlg (coefficients, equation string, R^2, RMSE, predicted curve).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MathNet.Numerics;

namespace LibreSolvE.Core.Analysis;

public sealed class CurveFitPlotResult
{
    public string Model { get; set; } = "linear";
    public string Equation { get; set; } = "";
    public double[] Coefficients { get; set; } = Array.Empty<double>();
    public double RSquared { get; set; }
    public double Rmse { get; set; }
    public double[] CurveX { get; set; } = Array.Empty<double>();
    public double[] CurveY { get; set; } = Array.Empty<double>();
    /// <summary>The standard error of each coefficient; NaN where there are no more points than coefficients.</summary>
    public double[] Errors { get; set; } = Array.Empty<double>();
    /// <summary>The mean of what the points lie above the curve.</summary>
    public double Bias { get; set; }
    public int Points { get; set; }
    public int Iterations { get; set; }
}

public static class CurveFitEngine
{
    public static CurveFitPlotResult Fit(double[] x, double[] y, string model = "linear", int curvePoints = 120)
    {
        if (x == null || y == null || x.Length < 2 || x.Length != y.Length)
            throw new ArgumentException("X and Y arrays must have identical length >= 2.");

        string m = (model ?? "linear").Trim().ToLowerInvariant();
        Func<double, double> eval;
        double[] coeffs;
        string eq;

        switch (m)
        {
            case "poly2":
            case "quadratic":
                coeffs = MathNet.Numerics.Fit.Polynomial(x, y, 2);
                eval = v => coeffs[0] + coeffs[1] * v + coeffs[2] * v * v;
                eq = $"y = {coeffs[0]:G6} + {coeffs[1]:G6}*x + {coeffs[2]:G6}*x^2";
                break;
            case "poly3":
            case "cubic":
                coeffs = MathNet.Numerics.Fit.Polynomial(x, y, 3);
                eval = v => coeffs[0] + coeffs[1] * v + coeffs[2] * v * v + coeffs[3] * v * v * v;
                eq = $"y = {coeffs[0]:G6} + {coeffs[1]:G6}*x + {coeffs[2]:G6}*x^2 + {coeffs[3]:G6}*x^3";
                break;
            case "poly4" or "poly5" or "poly6":
                int order = m[^1] - '0';
                if (x.Length <= order) throw new ArgumentException($"A polynomial of order {order} needs at least {order + 1} points.");
                coeffs = MathNet.Numerics.Fit.Polynomial(x, y, order);
                eval = v => { double sum = 0; for (int k = order; k >= 0; k--) sum = sum * v + coeffs[k]; return sum; };
                eq = $"y = {coeffs[0]:G6} + {coeffs[1]:G6}*x" + string.Concat(Enumerable.Range(2, order - 1).Select(k => $" + {coeffs[k]:G6}*x^{k}"));
                break;
            case "exp":
            case "exponential":
                var (aExp, rExp) = MathNet.Numerics.Fit.Exponential(x, y);
                coeffs = new[] { aExp, rExp };
                eval = v => aExp * Math.Exp(rExp * v);
                eq = $"y = {aExp:G6} * exp({rExp:G6} * x)";
                break;
            case "power":
                var (aPow, bPow) = MathNet.Numerics.Fit.Power(x, y);
                coeffs = new[] { aPow, bPow };
                eval = v => aPow * Math.Pow(v, bPow);
                eq = $"y = {aPow:G6} * x^({bPow:G6})";
                break;
            case "log":
            case "logarithmic":
                var (aLog, bLog) = MathNet.Numerics.Fit.Logarithm(x, y);
                coeffs = new[] { aLog, bLog };
                eval = v => aLog + bLog * Math.Log(v);
                eq = $"y = {aLog:G6} + {bLog:G6} * ln(x)";
                break;
            case "linear":
            default:
                var (intercept, slope) = MathNet.Numerics.Fit.Line(x, y);
                coeffs = new[] { intercept, slope };
                eval = v => intercept + slope * v;
                eq = $"y = {intercept:G6} + {slope:G6}*x";
                m = "linear";
                break;
        }

        double meanY = y.Average();
        double ssRes = 0.0, ssTot = 0.0;
        for (int i = 0; i < x.Length; i++)
        {
            double pred = eval(x[i]);
            double err = y[i] - pred;
            ssRes += err * err;
            double dev = y[i] - meanY;
            ssTot += dev * dev;
        }
        double r2 = ssTot > 1e-30 ? 1.0 - ssRes / ssTot : 1.0;
        double rmse = Math.Sqrt(ssRes / x.Length);

        double xMin = x.Min();
        double xMax = x.Max();
        int nPts = Math.Max(20, curvePoints);
        var cx = new double[nPts];
        var cy = new double[nPts];
        for (int i = 0; i < nPts; i++)
        {
            double xv = xMin + (xMax - xMin) * i / (nPts - 1);
            cx[i] = xv;
            cy[i] = eval(xv);
        }

        return new CurveFitPlotResult
        {
            Model = m,
            Equation = eq,
            Coefficients = coeffs,
            RSquared = r2,
            Rmse = rmse,
            CurveX = cx,
            CurveY = cy
        };
    }

    public static double[] ParseNumberList(string text)
    {
        return (text ?? "")
            .Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture))
            .ToArray();
    }
}
