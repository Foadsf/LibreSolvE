// LibreSolvE.Core/Analysis/EngineeringReportGenerator.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using LibreSolvE.Core.Plotting;
using MathNet.Numerics;
using MathNet.Numerics.LinearAlgebra;

namespace LibreSolvE.Core.Analysis;

public sealed record CurveFitResult(
    string ModelName,
    string Equation,
    double[] Coefficients,
    double RSquared,
    double Rmse);

/// <summary>
/// Built-in engineering curve fitting (Linear, Polynomial deg 1..5, Exponential, Power-Law, Logarithmic)
/// with exact R^2 and RMSE diagnostics, matching EES's Curve Fit tool.
/// </summary>
public static class CurveFitter
{
    public static CurveFitResult Fit(double[] xs, double[] ys, string model = "poly2")
    {
        if (xs.Length != ys.Length || xs.Length < 2)
            throw new ArgumentException("Curve fitting requires matching X and Y arrays with at least 2 points.");

        string m = model.Trim().ToLowerInvariant();
        if (m == "linear" || m == "poly1") return FitPoly(xs, ys, 1);
        if (m == "poly2" || m == "quadratic") return FitPoly(xs, ys, 2);
        if (m == "poly3" || m == "cubic") return FitPoly(xs, ys, 3);
        if (m == "poly4") return FitPoly(xs, ys, 4);
        if (m == "poly5") return FitPoly(xs, ys, 5);

        if (m == "exp" || m == "exponential")
        {
            // y = a * exp(b * x)  =>  ln(y) = ln(a) + b * x
            if (ys.Any(y => y <= 0)) throw new ArgumentException("Exponential fit requires positive Y values.");
            var lnY = ys.Select(v => Math.Log(v)).ToArray();
            var lin = FitPoly(xs, lnY, 1);
            double a = Math.Exp(lin.Coefficients[0]), b = lin.Coefficients[1];
            var pred = xs.Select(x => a * Math.Exp(b * x)).ToArray();
            var (r2, rmse) = Metrics(ys, pred);
            return new CurveFitResult("Exponential", $"y = {a:G6} * exp({b:G6} * x)", new[] { a, b }, r2, rmse);
        }

        if (m == "power")
        {
            // y = a * x^b => ln(y) = ln(a) + b * ln(x)
            if (xs.Any(x => x <= 0) || ys.Any(y => y <= 0))
                throw new ArgumentException("Power-law fit requires positive X and Y values.");
            var lin = FitPoly(xs.Select(v => Math.Log(v)).ToArray(), ys.Select(v => Math.Log(v)).ToArray(), 1);
            double a = Math.Exp(lin.Coefficients[0]), b = lin.Coefficients[1];
            var pred = xs.Select(x => a * Math.Pow(x, b)).ToArray();
            var (r2, rmse) = Metrics(ys, pred);
            return new CurveFitResult("Power-Law", $"y = {a:G6} * x^({b:G6})", new[] { a, b }, r2, rmse);
        }

        if (m == "log" || m == "logarithmic")
        {
            if (xs.Any(x => x <= 0)) throw new ArgumentException("Logarithmic fit requires positive X values.");
            var lin = FitPoly(xs.Select(v => Math.Log(v)).ToArray(), ys, 1);
            double a = lin.Coefficients[0], b = lin.Coefficients[1];
            var pred = xs.Select(x => a + b * Math.Log(x)).ToArray();
            var (r2, rmse) = Metrics(ys, pred);
            return new CurveFitResult("Logarithmic", $"y = {a:G6} + {b:G6} * ln(x)", new[] { a, b }, r2, rmse);
        }

        return FitPoly(xs, ys, 2);
    }

    private static CurveFitResult FitPoly(double[] xs, double[] ys, int degree)
    {
        int deg = Math.Min(degree, xs.Length - 1);
        double[] coeffs = MathNet.Numerics.Fit.Polynomial(xs, ys, deg);
        var pred = xs.Select(x =>
        {
            double s = 0, xp = 1;
            for (int k = 0; k < coeffs.Length; k++) { s += coeffs[k] * xp; xp *= x; }
            return s;
        }).ToArray();

        var (r2, rmse) = Metrics(ys, pred);
        var terms = new List<string>();
        for (int k = 0; k < coeffs.Length; k++)
        {
            string c = coeffs[k].ToString("G6", CultureInfo.InvariantCulture);
            terms.Add(k == 0 ? c : k == 1 ? $"{c}*x" : $"{c}*x^{k}");
        }
        return new CurveFitResult($"Polynomial (deg {deg})", "y = " + string.Join(" + ", terms), coeffs, r2, rmse);
    }

    private static (double R2, double Rmse) Metrics(double[] actual, double[] predicted)
    {
        double mean = actual.Average();
        double ssRes = 0, ssTot = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            double err = actual[i] - predicted[i];
            ssRes += err * err;
            double d = actual[i] - mean;
            ssTot += d * d;
        }
        double r2 = ssTot < 1e-30 ? 1.0 : 1.0 - ssRes / ssTot;
        double rmse = Math.Sqrt(ssRes / actual.Length);
        return (r2, rmse);
    }
}

/// <summary>
/// Generates self-contained, publication-ready HTML and LaTeX Engineering Reports
/// with formatted equations, solution tables, units audit, Tarjan SCC diagnostics,
/// Buckingham Pi groups, and embedded inline SVG plots.
/// </summary>
public static class EngineeringReportGenerator
{
    public static string GenerateHtmlReport(string title, string sourceCode, LseExecutionResult result)
    {
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'>");
        sb.AppendLine($"<title>LibreSolvE Report - {E(title)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:'Segoe UI',system-ui,sans-serif;max-width:1040px;margin:28px auto;padding:0 20px;color:#0f172a;background:#f8fafc;line-height:1.5}");
        sb.AppendLine("h1{color:#0c4a6e;border-bottom:2px solid #0284c7;padding-bottom:8px;margin-bottom:6px}");
        sb.AppendLine("h2{color:#1e3a5f;margin-top:26px;font-size:1.15rem;border-left:4px solid #0284c7;padding-left:10px}");
        sb.AppendLine(".kpi{display:grid;grid-template-columns:repeat(auto-fit,minmax(140px,1fr));gap:10px;margin:14px 0}");
        sb.AppendLine(".card{background:#fff;border:1px solid #cbd5e1;border-radius:8px;padding:10px 14px;min-width:140px;box-shadow:0 1px 2px rgba(0,0,0,.04)}");
        sb.AppendLine(".card .lbl{font-size:11px;color:#64748b;text-transform:uppercase;letter-spacing:.04em}");
        sb.AppendLine(".card .val{font-size:17px;font-weight:700;color:#0f172a}");
        sb.AppendLine(".ok{color:#047857}.err{color:#b91c1c}");
        sb.AppendLine("table{border-collapse:collapse;width:100%;background:#fff;border-radius:8px;overflow:hidden;border:1px solid #cbd5e1;margin:10px 0;font-size:13.5px}");
        sb.AppendLine("th{background:#0f172a;color:#e2e8f0;text-align:left;padding:8px 10px;font-weight:600}");
        sb.AppendLine("td{padding:6px 10px;border-top:1px solid #e2e8f0;font-family:'Cascadia Code',Consolas,monospace}");
        sb.AppendLine("tr:nth-child(even) td{background:#f8fafc}");
        sb.AppendLine("pre{background:#0f172a;color:#e2e8f0;padding:14px;border-radius:8px;overflow-x:auto;font-family:'Cascadia Code',Consolas,monospace;font-size:12.5px}");
        sb.AppendLine(".mathbox{background:#fff;border:1px solid #cbd5e1;border-radius:8px;padding:12px 16px;font-family:'Cambria Math','Segoe UI Symbol',serif;font-size:15px}");
        sb.AppendLine(".plotbox{background:#fff;border:1px solid #cbd5e1;border-radius:8px;padding:12px;margin:12px 0;text-align:center}");
        sb.AppendLine("</style></head><body>");

        sb.AppendLine($"<h1>LibreSolvE Engineering Report: {E(title)}</h1>");
        sb.AppendLine($"<p style='color:#475569;margin-top:0'>Generated {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC | Unit System: <code>{E(result.UnitSystem.ToString())}</code>" +
                      (result.AutoUnitsApplied ? " | <strong>Auto-SI Units Enabled</strong>" : "") + "</p>");

        sb.AppendLine("<div class='kpi'>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Status</div><div class='val {(result.Succeeded ? "ok" : "err")}'>{(result.Succeeded ? "CONVERGED" : "FAILED")}</div></div>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Solve Time</div><div class='val'>{result.ElapsedMs:F2} ms</div></div>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Variables</div><div class='val'>{result.Store?.GetAllVariableNames().Count() ?? 0}</div></div>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Tarjan Blocks</div><div class='val'>{result.SolveReport?.BlockCount ?? 0} (max {result.SolveReport?.MaxBlockSize ?? 0})</div></div>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Max Residual</div><div class='val'>{(result.SolveReport?.MaxResidual ?? 0.0):E2}</div></div>");
        sb.AppendLine($"<div class='card'><div class='lbl'>Units Audit</div><div class='val {(result.UnitReport?.IsConsistent != false ? "ok" : "err")}'>{(result.UnitReport?.IsConsistent != false ? "PASS" : $"{result.UnitReport.Issues.Count} Issue(s)")}</div></div>");
        sb.AppendLine("</div>");

        if (result.FormattedEquations.Count > 0)
        {
            sb.AppendLine("<h2>Formatted Equations</h2><div class='mathbox'>");
            sb.AppendLine(Formatting.MathSvg.Of(new Formatting.MathLayout().Page(result.Notation(), 900, 17)));
            sb.AppendLine("</div>");
        }

        if (result.Remarks.Any())
            sb.AppendLine("<h2>Remarks</h2><ul>" + string.Concat(result.Remarks.Select(m => $"<li>{E(m)}</li>")) + "</ul>");

        if (result.Store != null)
        {
            sb.AppendLine("<h2>Solution Table</h2><table><thead><tr><th>Variable</th><th style='text-align:right'>Value</th><th>Units</th><th>Source</th></tr></thead><tbody>");
            foreach (var name in result.Store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance))
            {
                double val = result.Store.GetVariable(name);
                string u = result.Store.GetUnit(name);
                string src = result.Store.IsUserExplicitlySet(name) ? "Explicit" : "Solved";
                sb.AppendLine($"<tr><td>{E(name)}</td><td style='text-align:right'>{val.ToString("G10", CultureInfo.InvariantCulture)}</td><td>{E(string.IsNullOrEmpty(u) ? "-" : u)}</td><td>{src}</td></tr>");
            }
            foreach (var kvp in result.Store.GetAllStringVariables().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"<tr><td>{E(kvp.Key)}</td><td style='text-align:right'>'{E(kvp.Value)}'</td><td>-</td><td>String</td></tr>");
            sb.AppendLine("</tbody></table>");
        }

        if (result.BuckinghamPiResults.Count > 0)
        {
            sb.AppendLine("<h2>Buckingham Pi Dimensional Analysis</h2>");
            foreach (var pi in result.BuckinghamPiResults)
            {
                sb.AppendLine($"<p><strong>n={pi.VariableCount}, r={pi.DimensionalRank} ({E(string.Join(", ", pi.ActiveDimensions))}) =&gt; p={pi.PiGroupCount}</strong> | Repeating: <code>{E(string.Join(", ", pi.RepeatingVariables))}</code> | Relation: <strong>{E(pi.FunctionalRelation)}</strong></p>");
                sb.AppendLine("<table><thead><tr><th>Group</th><th>Exact Formula</th><th>Recognized Number</th><th style='text-align:right'>SI Value</th><th>Check</th></tr></thead><tbody>");
                foreach (var g in pi.PiGroups)
                    sb.AppendLine($"<tr><td>{E(g.Symbol)}</td><td>{E(g.UnicodeFormula)}</td><td>{E(g.RecognizedName ?? "-")}</td><td style='text-align:right'>{(g.NumericalValue.HasValue ? g.NumericalValue.Value.ToString("G8", CultureInfo.InvariantCulture) : "-")}</td><td>{(g.IsVerifiedDimensionless ? "dim=1" : "FAIL")}</td></tr>");
                sb.AppendLine("</tbody></table>");
            }
        }

        if (result.Plots.Count > 0)
        {
            sb.AppendLine("<h2>Plots &amp; Property Diagrams</h2>");
            var svg = new SvgPlotRenderer();
            foreach (var plot in result.Plots)
                sb.AppendLine($"<div class='plotbox'>{svg.RenderToSvg(plot, 720, 420, false)}</div>");
        }

        sb.AppendLine($"<h2>Source Model</h2><pre>{E(sourceCode)}</pre>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public static string GenerateLatexSummary(string title, LseExecutionResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"% LibreSolvE LaTeX Engineering Summary: {title}");
        foreach (string remark in result.Remarks) sb.AppendLine("% " + remark.ReplaceLineEndings(" "));
        sb.AppendLine("% Needs \\usepackage{amsmath}");
        sb.AppendLine("\\begin{align*}");
        foreach (var entry in result.Notation())
            if (entry.Formula == null) sb.AppendLine($"  &\\text{{{Formatting.MathNotation.LatexEscape(entry.Note!.ReplaceLineEndings(" "))}}} \\\\");
            else sb.AppendLine($"  {Formatting.MathNotation.LatexAligned(entry.Formula, entry.Indent)} \\\\");
        sb.AppendLine("\\end{align*}");
        if (result.Store != null)
        {
            var names = result.Store.GetAllVariableNames().OrderBy(n => n, LibreSolvE.Core.Evaluation.VariableNameOrder.Instance).ToList();
            if (names.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("\\begin{tabular}{lll}");
                sb.AppendLine("\\hline");
                sb.AppendLine("Variable & Value & Units \\\\");
                sb.AppendLine("\\hline");
                foreach (var n in names)
                {
                    string vStr = result.Store.GetVariable(n).ToString("G8", CultureInfo.InvariantCulture);
                    string uStr = result.Store.GetUnit(n);
                    sb.AppendLine($"{n.Replace("_", "\\_")} & {vStr} & {(string.IsNullOrEmpty(uStr) ? "-" : uStr)} \\\\");
                }
                sb.AppendLine("\\hline");
                sb.AppendLine("\\end{tabular}");
            }
        }
        return sb.ToString();
    }
}
