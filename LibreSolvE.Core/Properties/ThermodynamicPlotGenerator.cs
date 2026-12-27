// LibreSolvE.Core/Properties/ThermodynamicPlotGenerator.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

public sealed record PropertyPlotDirectiveSpec(
    string DiagramType,   // T-s, P-h, h-s, P-v, Psychrometric
    string FluidName,
    List<string> StateIds,
    string? Title,
    double? PressureOverride);

/// <summary>
/// Generates publication-grade EES Property Plots with exact saturation vapor domes
/// (x=0 liquid line, x=1 vapor line up to critical point) or ASHRAE psychrometric
/// saturation/RH curves, overlaid with thermodynamic cycle states (1 -> 2 -> 3 -> 4 -> 1).
///
/// Triggered via comment-channel directive (100% EES-compatible):
///   {$PROPPLOT T-s Water states=[1, 2, 3, 4] title="Rankine Cycle T-s Diagram"}
///   {$PROPPLOT P-h R134a states=[1, 2, 3, 4] title="Vapor-Compression P-h Diagram"}
///   {$PROPPLOT h-s Water states=[1, 2, 3, 4]}
///   {$PROPPLOT Psychrometric AirH2O states=[in, out]}
/// </summary>
public static class ThermodynamicPlotGenerator
{
    private static readonly Regex PropPlotRx =
        new(@"\{\s*\$PROPPLOT\s+(?<args>[^}]+)\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<PropertyPlotDirectiveSpec> ExtractDirectives(string sourceText)
    {
        var list = new List<PropertyPlotDirectiveSpec>();
        foreach (Match m in PropPlotRx.Matches(sourceText))
        {
            string args = m.Groups["args"].Value.Trim();
            string? title = null;
            var titleM = Regex.Match(args, @"title\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
            if (titleM.Success)
            {
                title = titleM.Groups[1].Value;
                args = (args[..titleM.Index] + " " + args[(titleM.Index + titleM.Length)..]).Trim();
            }

            var states = new List<string>();
            var stM = Regex.Match(args, @"states\s*=\s*\[([^\]]+)\]", RegexOptions.IgnoreCase);
            if (stM.Success)
            {
                states.AddRange(stM.Groups[1].Value
                    .Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim()));
                args = (args[..stM.Index] + " " + args[(stM.Index + stM.Length)..]).Trim();
            }

            double? pOver = null;
            var pM = Regex.Match(args, @"\bP\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
            if (pM.Success && double.TryParse(pM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double pv))
            {
                pOver = pv;
                args = (args[..pM.Index] + " " + args[(pM.Index + pM.Length)..]).Trim();
            }

            var toks = args.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length < 2) continue;

            list.Add(new PropertyPlotDirectiveSpec(toks[0].Trim(), toks[1].Trim().Trim('\'', '"'), states, title, pOver));
        }
        return list;
    }

    public static PlotData Generate(PropertyPlotDirectiveSpec spec, VariableStore store, UnitSystemConfig units)
    {
        string diag = spec.DiagramType.Trim().ToUpperInvariant().Replace("_", "-");
        if (diag is "PSYCHROMETRIC" or "PSYCHRO" or "T-W")
            return GeneratePsychrometricChart(spec, store, units);

        string fluid = spec.FluidName;
        double tMin = ThermophysicalProperties.GetTTriple(fluid.ToUpperInvariant() is "WATER" or "STEAM" or "STEAM_IAPWS" ? "WATER" : fluid.ToUpperInvariant()) + 1.0;
        double tCrit = ThermophysicalProperties.GetTCrit(fluid.ToUpperInvariant() is "WATER" or "STEAM" or "STEAM_IAPWS" ? "WATER" : fluid.ToUpperInvariant());
        double tMax = tCrit - 0.25;
        if (fluid.Equals("Water", StringComparison.OrdinalIgnoreCase) || fluid.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            tMax = 623.0; // IAPWS-IF97 Region 1/2 clean boundary

        int nPts = 72;
        var domeX = new List<double>(nPts * 2 + 4);
        var domeY = new List<double>(nPts * 2 + 4);

        // Cosine-clustered sampling near T_crit for a smooth saturation dome crest
        double SampleTemp(int idx)
        {
            double s = (double)idx / nPts;
            double curved = Math.Sin(s * Math.PI * 0.5);
            return tMin + (tMax - tMin) * curved;
        }

        // Saturated liquid curve (x = 0) ascending to near-critical
        for (int i = 0; i <= nPts; i++)
        {
            double tK = SampleTemp(i);
            var (x, y) = SamplePoint(diag, fluid, tK, 0.0, units);
            if (double.IsFinite(x) && double.IsFinite(y)) { domeX.Add(x); domeY.Add(y); }
        }
        // Saturated vapor curve (x = 1) descending back to tMin
        for (int i = nPts; i >= 0; i--)
        {
            double tK = SampleTemp(i);
            var (x, y) = SamplePoint(diag, fluid, tK, 1.0, units);
            if (double.IsFinite(x) && double.IsFinite(y)) { domeX.Add(x); domeY.Add(y); }
        }

        var (xLabel, yLabel, xPrefix, yPrefix) = diag switch
        {
            "T-S" => ($"Entropy s [{units.EnergyUnit}/kg-{units.TemperatureUnit}]", $"Temperature T [{units.TemperatureUnit}]", "s", "T"),
            "P-H" => ($"Enthalpy h [{units.EnergyUnit}/kg]", $"Pressure P [{units.PressureUnit}]", "h", "P"),
            "H-S" => ($"Entropy s [{units.EnergyUnit}/kg-{units.TemperatureUnit}]", $"Enthalpy h [{units.EnergyUnit}/kg]", "s", "h"),
            "P-V" => ("Specific Volume v [m^3/kg]", $"Pressure P [{units.PressureUnit}]", "v", "P"),
            _ => ($"Entropy s [{units.EnergyUnit}/kg-{units.TemperatureUnit}]", $"Temperature T [{units.TemperatureUnit}]", "s", "T")
        };

        var pd = new PlotData
        {
            Settings = new PlotSettings
            {
                Title = spec.Title ?? $"{fluid} {spec.DiagramType} Property Diagram",
                XLabel = xLabel,
                YLabel = yLabel
            }
        };

        pd.Series.Add(new PlotSeries
        {
            Name = $"{fluid} Vapor Dome",
            XValues = domeX,
            YValues = domeY
        });

        // Overlay cycle state points from VariableStore (matches T_1/s_1, T1/s1, or T[1]/s[1])
        if (spec.StateIds.Count > 0)
        {
            var cycX = new List<double>();
            var cycY = new List<double>();
            foreach (var stId in spec.StateIds)
            {
                if (TryGetStateVar(store, xPrefix, stId, out double xv) &&
                    TryGetStateVar(store, yPrefix, stId, out double yv))
                {
                    cycX.Add(xv);
                    cycY.Add(yv);
                }
            }
            if (cycX.Count >= 3)
            {
                // Close thermodynamic cycle loop back to state 1
                cycX.Add(cycX[0]);
                cycY.Add(cycY[0]);
            }
            if (cycX.Count > 0)
            {
                pd.Series.Add(new PlotSeries
                {
                    Name = $"Cycle ({string.Join("->", spec.StateIds)})",
                    XValues = cycX,
                    YValues = cycY
                });
            }
        }

        return pd;
    }

    private static PlotData GeneratePsychrometricChart(PropertyPlotDirectiveSpec spec, VariableStore store, UnitSystemConfig units)
    {
        double pVal = spec.PressureOverride ?? (units.PressureUnit.Equals("kPa", StringComparison.OrdinalIgnoreCase) ? 101.325 : 1.0);
        var pd = new PlotData
        {
            Settings = new PlotSettings
            {
                Title = spec.Title ?? $"Psychrometric Chart (P = {pVal:G6} {units.PressureUnit})",
                XLabel = $"Dry-Bulb Temperature T [{units.TemperatureUnit}]",
                YLabel = "Humidity Ratio w [kg_w/kg_da]"
            }
        };

        double[] rhCurves = { 1.0, 0.75, 0.50, 0.25 };
        foreach (double rh in rhCurves)
        {
            var xs = new List<double>();
            var ys = new List<double>();
            for (int tC = 0; tC <= 50; tC += 2)
            {
                double tDisp = DimensionalUnits.ConvertTemperature("C", units.TemperatureUnit, tC);
                double w = ThermophysicalProperties.Evaluate("HumRat", "AirH2O",
                    new Dictionary<string, double> { ["T"] = tDisp, ["P"] = pVal, ["R"] = rh }, units);
                if (w <= 0.045)
                {
                    xs.Add(tDisp);
                    ys.Add(w);
                }
            }
            pd.Series.Add(new PlotSeries { Name = $"RH = {rh * 100:F0}%", XValues = xs, YValues = ys });
        }

        if (spec.StateIds.Count > 0)
        {
            var sx = new List<double>();
            var sy = new List<double>();
            foreach (var id in spec.StateIds)
            {
                if (TryGetStateVar(store, "T", id, out double tv) && TryGetStateVar(store, "w", id, out double wv))
                { sx.Add(tv); sy.Add(wv); }
            }
            if (sx.Count > 0)
                pd.Series.Add(new PlotSeries { Name = "Process States", XValues = sx, YValues = sy });
        }

        return pd;
    }

    private static (double X, double Y) SamplePoint(string diag, string fluid, double tK, double quality, UnitSystemConfig units)
    {
        double tDisp = ThermophysicalProperties.FromKelvin(tK, units);
        var args = new Dictionary<string, double> { ["T"] = tDisp, ["x"] = quality };
        return diag switch
        {
            "T-S" => (ThermophysicalProperties.Evaluate("Entropy", fluid, args, units), tDisp),
            "P-H" => (ThermophysicalProperties.Evaluate("Enthalpy", fluid, args, units), ThermophysicalProperties.Evaluate("Pressure", fluid, args, units)),
            "H-S" => (ThermophysicalProperties.Evaluate("Entropy", fluid, args, units), ThermophysicalProperties.Evaluate("Enthalpy", fluid, args, units)),
            "P-V" => (ThermophysicalProperties.Evaluate("Volume", fluid, args, units), ThermophysicalProperties.Evaluate("Pressure", fluid, args, units)),
            _ => (ThermophysicalProperties.Evaluate("Entropy", fluid, args, units), tDisp)
        };
    }

    private static bool TryGetStateVar(VariableStore store, string propPrefix, string stateId, out double value)
    {
        string[] candidates =
        {
            $"{propPrefix}_{stateId}",
            $"{propPrefix}{stateId}",
            $"{propPrefix}[{stateId}]",
            $"{propPrefix}_db_{stateId}"
        };
        foreach (var c in candidates)
            if (store.TryGetVariable(c, out value)) return true;
        value = 0.0;
        return false;
    }
}
