// LibreSolvE.GUI/ViewModels/IntegralTableViewModel.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LibreSolvE.GUI.ViewModels;

public class IntegralTableViewModel : ViewModelBase
{
    private int _rowCount;
    public int RowCount { get => _rowCount; set => SetProperty(ref _rowCount, value); }

    private string _formattedTable = "No Integral Table data yet.\nRun an ODE model with Integral(...) and $IntegralTable (e.g. Lorenz Attractor).";
    public string FormattedTable { get => _formattedTable; set => SetProperty(ref _formattedTable, value); }

    public void UpdateFromIntegralTable(Dictionary<string, List<double>>? integralTable)
    {
        if (integralTable == null || integralTable.Count == 0)
        {
            RowCount = 0;
            FormattedTable = "No Integral Table data yet.\nRun an ODE model with Integral(...) and $IntegralTable (e.g. Lorenz Attractor).";
            return;
        }

        var cols = integralTable.Keys.ToList();
        int rows = integralTable.Values.Max(v => v.Count);
        RowCount = rows;

        var sb = new StringBuilder();
        sb.AppendLine(string.Join("  ", cols.Select(c => $"{c,14}")));
        sb.AppendLine(new string('─', cols.Count * 16));

        int maxDisplay = Math.Min(rows, 500);
        int step = rows > 500 ? Math.Max(1, rows / 500) : 1;
        for (int r = 0; r < rows; r += step)
        {
            sb.AppendLine(string.Join("  ", cols.Select(c =>
                r < integralTable[c].Count
                    ? $"{integralTable[c][r],14:G7}"
                    : $"{"—",14}")));
        }
        if (rows > maxDisplay)
            sb.AppendLine($"\n(Displayed ~{maxDisplay} sampled rows out of {rows} total integration points)");

        FormattedTable = sb.ToString();
    }
}
