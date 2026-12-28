using System.Globalization;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.IO;

/// <summary>Brings curves that follow a table ("Automatic update" in EES) up to date after solving.</summary>
public static class EesPlotUpdate
{
    /// <param name="solution">The latest solution, for curves from the Arrays and Integral tables.</param>
    /// <param name="table">A Parametric Table that was solved, for curves from it.</param>
    public static List<PlotData> CurrentPlots(this EesDocument document, LseExecutionResult? solution = null, ParametricTableResult? table = null)
    {
        var plots = new List<PlotData>();
        foreach (EesPlot plot in document.Plots)
        {
            PlotData data = plot.ToPlotData();
            if (data.Series.Count == plot.Curves.Count && !plot.IsThreeDimensional)
                for (int i = 0; i < data.Series.Count; i++)
                    if (plot.Curves[i].FollowsTable && Points(plot.Curves[i], solution, OfTable(document, plot.Curves[i], table)) is { } points)
                    {
                        (data.Series[i].XValues, data.Series[i].YValues) = points;
                        data.Series[i].XErrors = data.Series[i].YErrors = null;
                    }
            plots.Add(data);
        }
        return plots;
    }

    /// <summary>The result, if it is of the Parametric Table that the curve belongs to.</summary>
    private static ParametricTableResult? OfTable(EesDocument document, EesPlotCurve curve, ParametricTableResult? table) =>
        table is { TableName: { } name } && curve.TableNumber <= document.ParametricTables.Count && !document.ParametricTables[curve.TableNumber - 1].Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? null : table;

    /// <summary>
    /// The column with this name. A plot may have kept the name that a variable had before T1 was written T[1] or
    /// QEvap was written Q_Evap, so without the name itself a single column that differs only in that way will do.
    /// </summary>
    private static string? Named(IEnumerable<string> columns, string name)
    {
        static string Bare(string s) => string.Concat(s.Where(c => c is not ('_' or '[' or ']')));
        var all = columns.ToList();
        if (all.Find(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } same) return same;
        var alike = all.Where(c => Bare(c).Equals(Bare(name), StringComparison.OrdinalIgnoreCase)).ToList();
        return alike.Count == 1 ? alike[0] : null;
    }

    /// <summary>The points from the table, or null when it does not hold all of them.</summary>
    private static (List<double> X, List<double> Y)? Points(EesPlotCurve curve, LseExecutionResult? solution, ParametricTableResult? table)
    {
        if (curve.LastRow < curve.FirstRow) return null;
        IEnumerable<int> rows = Enumerable.Range(curve.FirstRow, curve.LastRow - curve.FirstRow + 1);
        switch (curve.Source)
        {
            case EesPlotSource.Parametric when table != null:
                if (curve.LastRow > table.Rows.Count || curve.FirstRow < 1) return null;
                if (Named(table.Columns, curve.XName) is not { } xColumn || Named(table.Columns, curve.YName) is not { } yColumn) return null;
                double Cell(string column, int row) => table.Rows[row - 1].TryGetValue(column, out double v) ? v : double.NaN;
                return (rows.Select(r => Cell(xColumn, r)).ToList(), rows.Select(r => Cell(yColumn, r)).ToList());

            case EesPlotSource.Integral when solution is { Succeeded: true }:
                var integral = solution.IntegralTable;
                if (Named(integral.Keys, curve.XName) is not { } xName || Named(integral.Keys, curve.YName) is not { } yName) return null;
                var (x, y) = (integral[xName], integral[yName]);
                return (new List<double>(x), new List<double>(y)); // the number of steps may have changed

            case EesPlotSource.Arrays when solution is { Succeeded: true, Store: { } store }:
                VariableStore values = store;
                var points = Read(rows, (name, row) => values.TryGetVariable(name.Replace("[i", "[" + row.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase), out double v) ? v : double.NaN);
                return points.X.Exists(double.IsFinite) && points.Y.Exists(double.IsFinite) ? points : null;

            default:
                return null;
        }

        (List<double> X, List<double> Y) Read(IEnumerable<int> which, Func<string, int, double> cell)
        {
            var list = which.ToList();
            return (list.ConvertAll(r => cell(curve.XName, r)), list.ConvertAll(r => cell(curve.YName, r)));
        }
    }
}
