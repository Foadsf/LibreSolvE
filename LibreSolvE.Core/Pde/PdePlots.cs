using System.Globalization;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Pde;

/// <summary>Plots of the fields of a solved partial differential equation.</summary>
public static class PdePlots
{
    private static readonly string[] Inks = { "#0000FF", "#FF0000", "#008000", "#800080", "#000000", "#800000" };

    /// <summary>One dimension: all fields along the axis. Two: a contour plot of every field. Three: cuts through the middle, normal to each axis.</summary>
    public static List<PlotData> Of(LseExecutionResult result)
    {
        var plots = new List<PlotData>();
        if (result is not { Succeeded: true, PdeInfo: { } pde, Store: { } store }) return plots;
        double[] Along(int axis) => Enumerable.Range(1, pde.GridCounts[axis]).Select(i => store.GetVariable($"{pde.Axes[axis]}[{i}]")).ToArray();

        if (pde.Dimensions == 1)
        {
            var profile = new PlotData { Settings = new PlotSettings { Title = string.Join(", ", pde.Fields), XLabel = pde.Axes[0], YLabel = string.Join(", ", pde.Fields), ShowLegend = pde.Fields.Count > 1 } };
            double[] x = Along(0);
            for (int f = 0; f < pde.Fields.Count; f++)
                profile.Series.Add(new PlotSeries
                {
                    Name = pde.Fields[f], XValues = x.ToList(), Color = Inks[f % Inks.Length], LineWidth = 1.6,
                    YValues = Enumerable.Range(1, x.Length).Select(i => store.GetVariable($"{pde.Fields[f]}[{i}]")).ToList()
                });
            plots.Add(profile);
            return plots;
        }

        foreach (string field in pde.Fields)
        {
            if (pde.Dimensions == 2)
            {
                plots.Add(Contour(store, field, field, pde.Axes[0], pde.Axes[1], Along(0), Along(1), (i, j) => $"{field}[{i},{j}]"));
                continue;
            }
            for (int normal = 2; normal >= 0; normal--)
            {
                int cut = (pde.GridCounts[normal] + 1) / 2, across = normal == 0 ? 1 : 0, up = normal == 2 ? 1 : 2;
                string title = $"{field} at {pde.Axes[normal]} = {Along(normal)[cut - 1].ToString("G4", CultureInfo.InvariantCulture)}";
                plots.Add(Contour(store, title, field, pde.Axes[across], pde.Axes[up], Along(across), Along(up), (i, j) =>
                {
                    var at = new int[3];
                    (at[normal], at[across], at[up]) = (cut, i, j);
                    return $"{field}[{at[0]},{at[1]},{at[2]}]";
                }));
            }
        }
        return plots;
    }

    private static PlotData Contour(VariableStore store, string title, string field, string xName, string yName, double[] x, double[] y, Func<int, int, string> name)
    {
        var z = new double[x.Length, y.Length];
        for (int i = 0; i < x.Length; i++)
            for (int j = 0; j < y.Length; j++) z[i, j] = store.GetVariable(name(i + 1, j + 1));
        double least = z.Cast<double>().Min(), most = z.Cast<double>().Max();
        // Rounding of a field that is constant should not become a picture.
        if (most - least <= 1e-9 * Math.Max(1e-300, Math.Max(Math.Abs(least), Math.Abs(most)))) (least, most) = (least - 0.5, least + 0.5);
        double step = PlotScene.NiceStep((most - least) / 10);
        return new PlotData
        {
            Settings = new PlotSettings { Title = title, XLabel = xName, YLabel = yName },
            Grid = new PlotGrid(x[0], x[^1], y[0], y[^1], z, Math.Floor(least / step) * step, Math.Ceiling(most / step) * step, step) { Name = field }
        };
    }
}
