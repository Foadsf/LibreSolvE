// LibreSolvE.Core/Analysis/EngineeringAnalysis.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Analysis;

// =============================================================================
// 1. Lookup Table Store (LOOKUP, INTERPOLATE, INTERPOLATE1, INTERPOLATE2, DIFFERENTIATE)
// =============================================================================
public sealed class LookupTable
{
    public string Name { get; }
    public List<string> Columns { get; } = new();
    public List<double[]> Rows { get; } = new();

    public LookupTable(string name) => Name = name;

    public LookupTable(string name, IEnumerable<string> columns)
    {
        Name = name;
        Columns.AddRange(columns);
    }

    public int GetColumnIndex(string colRef)
    {
        if (int.TryParse(colRef, out int oneBased) && oneBased >= 1 && oneBased <= Columns.Count)
            return oneBased - 1;
        string clean = colRef.TrimStart('#');
        int idx = Columns.FindIndex(c => string.Equals(c, clean, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) throw new KeyNotFoundException($"Column '{colRef}' not found in table '{Name}'.");
        return idx;
    }
}

public sealed class LookupTableStore
{
    private readonly Dictionary<string, LookupTable> _tables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A store with the same tables, so that one can be replaced without affecting this store.</summary>
    public LookupTableStore ShallowCopy()
    {
        var copy = new LookupTableStore();
        foreach (var t in _tables.Values) copy.AddTable(t);
        return copy;
    }

    public void RegisterTable(LookupTable table) => _tables[table.Name] = table;
    public void AddTable(LookupTable table) => _tables[table.Name] = table;
    public bool HasTables => _tables.Count > 0;
    public IReadOnlyCollection<LookupTable> GetAllTables() => _tables.Values;

    public void SetCell(string tableName, double row1Based, string colRef, double value)
    {
        if (!TryGetTable(tableName, out var tbl))
        {
            tbl = new LookupTable(tableName);
            _tables[tableName] = tbl;
        }
        int colIdx;
        if (int.TryParse(colRef, out int oneBased) && oneBased >= 1)
        {
            colIdx = oneBased - 1;
            while (tbl.Columns.Count <= colIdx) tbl.Columns.Add($"Col{tbl.Columns.Count + 1}");
        }
        else
        {
            string clean = colRef.TrimStart('#');
            colIdx = tbl.Columns.FindIndex(c => string.Equals(c, clean, StringComparison.OrdinalIgnoreCase));
            if (colIdx < 0)
            {
                colIdx = tbl.Columns.Count;
                tbl.Columns.Add(clean);
            }
        }
        int rowIdx = Math.Max(0, (int)Math.Round(row1Based) - 1);
        while (tbl.Rows.Count <= rowIdx)
            tbl.Rows.Add(new double[tbl.Columns.Count]);
        if (tbl.Rows[rowIdx].Length < tbl.Columns.Count)
        {
            var resized = new double[tbl.Columns.Count];
            Array.Copy(tbl.Rows[rowIdx], resized, tbl.Rows[rowIdx].Length);
            tbl.Rows[rowIdx] = resized;
        }
        tbl.Rows[rowIdx][colIdx] = value;
    }

    public double AggregateColumn(string tableName, string colRef, string op)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        int col = tbl.GetColumnIndex(colRef);
        var vals = tbl.Rows.Select(r => r[col]).Where(double.IsFinite).ToList();
        if (vals.Count == 0) return 0.0;
        return op switch
        {
            "SUM" => vals.Sum(),
            "MIN" => vals.Min(),
            "MAX" => vals.Max(),
            "AVG" => vals.Average(),
            _ => vals.Sum()
        };
    }

    public double FindRowByValue(string tableName, string colRef, double targetVal)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        int col = tbl.GetColumnIndex(colRef);
        for (int i = 0; i < tbl.Rows.Count - 1; i++)
        {
            double y0 = tbl.Rows[i][col], y1 = tbl.Rows[i + 1][col];
            if ((targetVal >= Math.Min(y0, y1)) && (targetVal <= Math.Max(y0, y1)))
            {
                double frac = Math.Abs(y1 - y0) > 1e-15 ? (targetVal - y0) / (y1 - y0) : 0.0;
                return (i + 1) + frac;
            }
        }
        return tbl.Rows.Count;
    }

    public bool TryGetTable(string name, out LookupTable table)
    {
        if (_tables.TryGetValue(name, out table!)) return true;
        // Auto-load from CSV/LKT file if path exists
        if (File.Exists(name))
        {
            table = LoadCsv(name);
            _tables[name] = table;
            return true;
        }
        table = null!;
        return false;
    }

    public static LookupTable LoadCsv(string path, string? tableName = null)
    {
        var tbl = new LookupTable(tableName ?? Path.GetFileNameWithoutExtension(path));
        var lines = File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return tbl;

        var sep = lines[0].Contains('\t') ? '\t' : ',';
        var firstCols = lines[0].Split(sep).Select(s => s.Trim().Trim('"')).ToList();
        bool hasHeader = !firstCols.All(c => double.TryParse(c, NumberStyles.Any, CultureInfo.InvariantCulture, out _));
        int dataStart = hasHeader ? 1 : 0;

        if (hasHeader)
            tbl.Columns.AddRange(firstCols);
        else
            for (int i = 0; i < firstCols.Count; i++) tbl.Columns.Add($"Col{i + 1}");

        for (int r = dataStart; r < lines.Count; r++)
        {
            var parts = lines[r].Split(sep);
            var row = new double[tbl.Columns.Count];
            for (int c = 0; c < Math.Min(parts.Length, row.Length); c++)
                double.TryParse(parts[c].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out row[c]);
            tbl.Rows.Add(row);
        }
        return tbl;
    }

    public int GetRowCount(string tableName)
        => TryGetTable(tableName, out var t) ? t.Rows.Count : 0;

    public int GetColCount(string tableName)
        => TryGetTable(tableName, out var t) ? t.Columns.Count : 0;

    public double Lookup(string tableName, double row1Based, string colRef)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        int col = tbl.GetColumnIndex(colRef);
        if (tbl.Rows.Count == 0) throw new InvalidOperationException($"Table '{tableName}' is empty.");

        double r0 = Math.Clamp(row1Based - 1.0, 0.0, tbl.Rows.Count - 1);
        int i0 = (int)Math.Floor(r0);
        int i1 = Math.Min(i0 + 1, tbl.Rows.Count - 1);
        double frac = r0 - i0;
        if (frac == 0.0) return tbl.Rows[i0][col]; // An empty next row must not turn this one into NaN
        return tbl.Rows[i0][col] * (1.0 - frac) + tbl.Rows[i1][col] * frac;
    }

    public double Interpolate(string tableName, string yCol, string xCol, double xVal, int order = 3, int? startRow1Based = null, int? endRow1Based = null)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        int xi = tbl.GetColumnIndex(xCol);
        int yi = tbl.GetColumnIndex(yCol);
        int r0 = startRow1Based.HasValue ? Math.Clamp(startRow1Based.Value - 1, 0, Math.Max(0, tbl.Rows.Count - 1)) : 0;
        int r1 = endRow1Based.HasValue ? Math.Clamp(endRow1Based.Value - 1, r0, Math.Max(0, tbl.Rows.Count - 1)) : tbl.Rows.Count - 1;

        var rawPts = new List<(double X, double Y)>();
        for (int r = r0; r <= r1 && r < tbl.Rows.Count; r++)
        {
            double xv = tbl.Rows[r][xi], yv = tbl.Rows[r][yi];
            if (double.IsFinite(xv) && double.IsFinite(yv))
                rawPts.Add((xv, yv));
        }
        // Deduplicate identical X points (keep first) so Lagrange denominator is never zero
        var pts = rawPts
            .OrderBy(p => p.X)
            .GroupBy(p => Math.Round(p.X, 12))
            .Select(g => g.First())
            .ToList();
        if (pts.Count < 2) throw new InvalidOperationException($"Table '{tableName}' needs at least 2 distinct rows to interpolate.");

        int nPts = Math.Min(pts.Count, Math.Max(2, order + 1));
        int bestStart = 0;
        double bestDist = double.PositiveInfinity;
        for (int s = 0; s <= pts.Count - nPts; s++)
        {
            double mid = 0.5 * (pts[s].X + pts[s + nPts - 1].X);
            double d = Math.Abs(mid - xVal);
            if (d < bestDist) { bestDist = d; bestStart = s; }
        }

        // Lagrange polynomial interpolation of degree (nPts - 1)
        double sum = 0.0;
        for (int i = 0; i < nPts; i++)
        {
            double term = pts[bestStart + i].Y;
            for (int j = 0; j < nPts; j++)
            {
                if (i == j) continue;
                term *= (xVal - pts[bestStart + j].X) / (pts[bestStart + i].X - pts[bestStart + j].X);
            }
            sum += term;
        }
        return sum;
    }

    public double Differentiate(string tableName, string yCol, string xCol, double xVal, int? startRow1Based = null, int? endRow1Based = null)
    {
        double h = Math.Max(1e-6, 1e-5 * Math.Abs(xVal));
        double yp = Interpolate(tableName, yCol, xCol, xVal + h, 3, startRow1Based, endRow1Based);
        double ym = Interpolate(tableName, yCol, xCol, xVal - h, 3, startRow1Based, endRow1Based);
        return (yp - ym) / (2.0 * h);
    }

    /// <summary>
    /// EES Interpolate2DM(TableName, ColKeyVal, RowKeyVal):
    /// 2D bilinear interpolation on a matrix-layout Lookup Table where Row 1 (cols 2..N) stores
    /// column keys (e.g. temperature T) and Col 1 (rows 2..M) stores row keys (e.g. wavelength lambda).
    /// </summary>
    public double Interpolate2DM(string tableName, double colKeyVal, double rowKeyVal)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        if (tbl.Rows.Count < 2 || tbl.Columns.Count < 2)
            throw new InvalidOperationException($"Matrix table '{tableName}' needs at least 2 rows and 2 columns.");

        var colKeys = new List<(int ColIdx, double Key)>();
        for (int c = 1; c < tbl.Columns.Count; c++)
        {
            if (c < tbl.Rows[0].Length && double.IsFinite(tbl.Rows[0][c]))
                colKeys.Add((c, tbl.Rows[0][c]));
        }
        colKeys.Sort((a, b) => a.Key.CompareTo(b.Key));

        var rowKeys = new List<(int RowIdx, double Key)>();
        for (int r = 1; r < tbl.Rows.Count; r++)
        {
            if (tbl.Rows[r].Length > 0 && double.IsFinite(tbl.Rows[r][0]))
                rowKeys.Add((r, tbl.Rows[r][0]));
        }
        rowKeys.Sort((a, b) => a.Key.CompareTo(b.Key));

        if (colKeys.Count == 0 || rowKeys.Count == 0)
            throw new InvalidOperationException($"Matrix table '{tableName}' has no valid numeric row/column headers.");

        // Bracket column key (clamp gracefully to domain boundaries for spectral integrals)
        int c0 = 0, c1 = 0;
        double tc = 0.0;
        if (colKeyVal <= colKeys[0].Key) { c0 = c1 = 0; tc = 0.0; }
        else if (colKeyVal >= colKeys[^1].Key) { c0 = c1 = colKeys.Count - 1; tc = 0.0; }
        else
        {
            for (int i = 0; i < colKeys.Count - 1; i++)
            {
                if (colKeyVal >= colKeys[i].Key && colKeyVal <= colKeys[i + 1].Key)
                {
                    c0 = i; c1 = i + 1;
                    double denom = colKeys[c1].Key - colKeys[c0].Key;
                    tc = Math.Abs(denom) > 1e-15 ? (colKeyVal - colKeys[c0].Key) / denom : 0.0;
                    break;
                }
            }
        }

        // Bracket row key
        int r0 = 0, r1 = 0;
        double tr = 0.0;
        if (rowKeyVal <= rowKeys[0].Key) { r0 = r1 = 0; tr = 0.0; }
        else if (rowKeyVal >= rowKeys[^1].Key) { r0 = r1 = rowKeys.Count - 1; tr = 0.0; }
        else
        {
            for (int i = 0; i < rowKeys.Count - 1; i++)
            {
                if (rowKeyVal >= rowKeys[i].Key && rowKeyVal <= rowKeys[i + 1].Key)
                {
                    r0 = i; r1 = i + 1;
                    double denom = rowKeys[r1].Key - rowKeys[r0].Key;
                    tr = Math.Abs(denom) > 1e-15 ? (rowKeyVal - rowKeys[r0].Key) / denom : 0.0;
                    break;
                }
            }
        }

        int ri0 = rowKeys[r0].RowIdx, ri1 = rowKeys[r1].RowIdx;
        int ci0 = colKeys[c0].ColIdx, ci1 = colKeys[c1].ColIdx;
        double z00 = tbl.Rows[ri0][ci0];
        double z01 = tbl.Rows[ri0][ci1];
        double z10 = tbl.Rows[ri1][ci0];
        double z11 = tbl.Rows[ri1][ci1];

        double zTop = z00 + tc * (z01 - z00);
        double zBot = z10 + tc * (z11 - z10);
        return zTop + tr * (zBot - zTop);
    }

    /// <summary>
    /// EES Interpolate2D(TableName, zCol, xCol, yCol, xCol=xVal, yCol=yVal):
    /// 2D bilinear interpolation on structured 3-column tables (e.g. compressor maps),
    /// with inverse-distance fallback for scattered (x, y, z) data.
    /// </summary>
    public double Interpolate2D(string tableName, string zCol, string xCol, string yCol, double xVal, double yVal)
    {
        if (!TryGetTable(tableName, out var tbl))
            throw new KeyNotFoundException($"Lookup table '{tableName}' not found.");
        int zi = tbl.GetColumnIndex(zCol);
        int xi = tbl.GetColumnIndex(xCol);
        int yi = tbl.GetColumnIndex(yCol);

        var pts = new List<(double X, double Y, double Z)>();
        foreach (var row in tbl.Rows)
        {
            if (xi < row.Length && yi < row.Length && zi < row.Length &&
                double.IsFinite(row[xi]) && double.IsFinite(row[yi]) && double.IsFinite(row[zi]))
                pts.Add((row[xi], row[yi], row[zi]));
        }
        if (pts.Count == 0)
            throw new InvalidOperationException($"Table '{tableName}' has no valid (x, y, z) points for Interpolate2D.");

        // Group into distinct X-slices for exact structured-grid bilinear interpolation
        var xGroups = pts
            .GroupBy(p => Math.Round(p.X, 9))
            .Select(g => (X: g.First().X, Slice: g.OrderBy(p => p.Y).ToList()))
            .OrderBy(g => g.X)
            .ToList();

        if (xGroups.Count >= 2 && xGroups.All(g => g.Slice.Count >= 2))
        {
            static double Interp1D(List<(double X, double Y, double Z)> slice, double yTarget)
            {
                if (yTarget <= slice[0].Y)
                {
                    if (slice.Count == 1) return slice[0].Z;
                    double dy = slice[1].Y - slice[0].Y;
                    return Math.Abs(dy) > 1e-15 ? slice[0].Z + (yTarget - slice[0].Y) / dy * (slice[1].Z - slice[0].Z) : slice[0].Z;
                }
                if (yTarget >= slice[^1].Y)
                {
                    int k = slice.Count - 1;
                    double dy = slice[k].Y - slice[k - 1].Y;
                    return Math.Abs(dy) > 1e-15 ? slice[k].Z + (yTarget - slice[k].Y) / dy * (slice[k].Z - slice[k - 1].Z) : slice[k].Z;
                }
                for (int i = 0; i < slice.Count - 1; i++)
                {
                    if (yTarget >= slice[i].Y && yTarget <= slice[i + 1].Y)
                    {
                        double dy = slice[i + 1].Y - slice[i].Y;
                        double t = Math.Abs(dy) > 1e-15 ? (yTarget - slice[i].Y) / dy : 0.0;
                        return slice[i].Z + t * (slice[i + 1].Z - slice[i].Z);
                    }
                }
                return slice[0].Z;
            }

            int ix0 = 0, ix1 = 1;
            if (xVal <= xGroups[0].X) { ix0 = 0; ix1 = 1; }
            else if (xVal >= xGroups[^1].X) { ix0 = xGroups.Count - 2; ix1 = xGroups.Count - 1; }
            else
            {
                for (int i = 0; i < xGroups.Count - 1; i++)
                {
                    if (xVal >= xGroups[i].X && xVal <= xGroups[i + 1].X)
                    {
                        ix0 = i; ix1 = i + 1;
                        break;
                    }
                }
            }
            double z0 = Interp1D(xGroups[ix0].Slice, yVal);
            double z1 = Interp1D(xGroups[ix1].Slice, yVal);
            double dx = xGroups[ix1].X - xGroups[ix0].X;
            double tx = Math.Abs(dx) > 1e-15 ? (xVal - xGroups[ix0].X) / dx : 0.0;
            return z0 + tx * (z1 - z0);
        }

        // Scattered fallback: normalized inverse-distance-squared weighting
        double xSpan = Math.Max(1e-9, pts.Max(p => p.X) - pts.Min(p => p.X));
        double ySpan = Math.Max(1e-9, pts.Max(p => p.Y) - pts.Min(p => p.Y));
        double wSum = 0.0, wzSum = 0.0;
        foreach (var p in pts)
        {
            double dx = (xVal - p.X) / xSpan;
            double dy = (yVal - p.Y) / ySpan;
            double d2 = dx * dx + dy * dy;
            if (d2 < 1e-18) return p.Z;
            double wt = 1.0 / (d2 * d2);
            wSum += wt;
            wzSum += wt * p.Z;
        }
        return wzSum / wSum;
    }
}

// =============================================================================
// 2. Comment-Channel Superset Directives ({$GUESS}, {$BOUNDS}, {$PARAMETRIC}, {$SOLVER})
// =============================================================================
public sealed record ParametricSweepSpec(string Variable, double Start, double End, int Steps, bool IsLogSpaced = false);

public sealed record ContourGridResult(
    string XVariable,
    string YVariable,
    string ZVariable,
    double[] XValues,
    double[] YValues,
    double[,] ZMatrix,
    int ConvergedCells,
    int TotalCells);

public sealed record BuckinghamDirectiveSpec(
    string RawVariablesSpec,
    List<string> RepeatingVariables);

public sealed class SupersetDirectives
{
    public List<string> PlotCommands { get; } = new();
    public Dictionary<string, double> Guesses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (double? Min, double? Max)> Bounds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ParametricSweepSpec> ParametricSweeps { get; } = new();
    public List<BuckinghamDirectiveSpec> BuckinghamSpecs { get; } = new();
    public Dictionary<string, string> DisplayUnits { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoUnits { get; set; }
    public SolverType? RequestedSolver { get; set; }
    public OdeIntegrationMethod? RequestedOdeMethod { get; set; }
    public double? RequestedTolerance { get; set; }
    public int? RequestedMaxIterations { get; set; }
}

public static class SupersetDirectiveParser
{
    private static readonly Regex CommentDirRegex =
        new(@"\{\s*\$(?<kind>[A-Za-z]+)\b(?<args>[^}]*)\}", RegexOptions.Compiled);

    public static SupersetDirectives Extract(string sourceText)
    {
        var result = new SupersetDirectives();
        result.PlotCommands.AddRange(PlotDirectiveParser.ExtractPlotCommands(sourceText));

        foreach (Match m in CommentDirRegex.Matches(sourceText))
        {
            string kind = m.Groups["kind"].Value.ToUpperInvariant();
            string args = m.Groups["args"].Value.Trim();

            switch (kind)
            {
                case "GUESS":
                    foreach (Match kv in Regex.Matches(args, @"([A-Za-z][A-Za-z0-9_\[\],]*)\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)"))
                    {
                        if (double.TryParse(kv.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                            result.Guesses[kv.Groups[1].Value] = val;
                    }
                    break;

                case "BOUNDS":
                    foreach (Match kv in Regex.Matches(args, @"([A-Za-z][A-Za-z0-9_\[\],]*)\s*=\s*\[\s*([^,\]]*)\s*,\s*([^\]]*)\s*\]"))
                    {
                        double? lo = double.TryParse(kv.Groups[2].Value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double l) ? l : null;
                        double? hi = double.TryParse(kv.Groups[3].Value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double h) ? h : null;
                        result.Bounds[kv.Groups[1].Value] = (lo, hi);
                    }
                    break;

                case "PARAMETRIC":
                    foreach (Match sw in Regex.Matches(args, @"([A-Za-z][A-Za-z0-9_]*)\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)\s*\.\.\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)(?:\s*:\s*([0-9]+))?"))
                    {
                        if (double.TryParse(sw.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double s) &&
                            double.TryParse(sw.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double e))
                        {
                            int steps = sw.Groups[4].Success && int.TryParse(sw.Groups[4].Value, out int n) ? Math.Max(2, n) : 11;
                            result.ParametricSweeps.Add(new ParametricSweepSpec(sw.Groups[1].Value, s, e, steps));
                        }
                    }
                    break;

                case "SOLVER":
                    if (args.Contains("NelderMead", StringComparison.OrdinalIgnoreCase)) result.RequestedSolver = SolverType.NelderMead;
                    else if (args.Contains("Levenberg", StringComparison.OrdinalIgnoreCase) || args.Contains("LM", StringComparison.OrdinalIgnoreCase)) result.RequestedSolver = SolverType.LevenbergMarquardt;
                    else if (args.Contains("Newton", StringComparison.OrdinalIgnoreCase)) result.RequestedSolver = SolverType.HybridNewton;

                    var tolM = Regex.Match(args, @"tol\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.IgnoreCase);
                    if (tolM.Success && double.TryParse(tolM.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double tol))
                        result.RequestedTolerance = tol;
                    var iterM = Regex.Match(args, @"maxiter\s*=\s*([0-9]+)", RegexOptions.IgnoreCase);
                    if (iterM.Success && int.TryParse(iterM.Groups[1].Value, out int mi))
                        result.RequestedMaxIterations = mi;
                    var odeM = Regex.Match(args, @"(?:ode|time_method)\s*=\s*([A-Za-z0-9_]+)", RegexOptions.IgnoreCase);
                    if (odeM.Success)
                    {
                        result.RequestedOdeMethod = odeM.Groups[1].Value.ToUpperInvariant() switch
                        {
                            "BDF" or "BDF2" or "STIFF" or "IMPLICIT" => OdeIntegrationMethod.Bdf2,
                            "RK45" or "DOPRI" or "EXPLICIT" => OdeIntegrationMethod.Rk45,
                            "RK4" => OdeIntegrationMethod.Rk4,
                            _ => OdeIntegrationMethod.Auto
                        };
                    }
                    break;

                case "UNITS":
                    if (Regex.IsMatch(args, @"\bauto\b", RegexOptions.IgnoreCase))
                        result.AutoUnits = true;
                    foreach (Match du in Regex.Matches(args, @"([A-Za-z][A-Za-z0-9_]*)\s*=\s*\[?([A-Za-z0-9_/\^\-\*\u00B0]+)\]?"))
                    {
                        string k = du.Groups[1].Value;
                        if (string.Equals(k, "mode", StringComparison.OrdinalIgnoreCase)) continue;
                        result.DisplayUnits[k] = du.Groups[2].Value;
                    }
                    break;

                case "BUCKINGHAM":
                case "PI":
                {
                    var repList = new List<string>();
                    string varPart = args;
                    var repM = Regex.Match(args, @"\brepeating\s*=\s*\[([^\]]+)\]", RegexOptions.IgnoreCase);
                    if (repM.Success)
                    {
                        repList.AddRange(repM.Groups[1].Value
                            .Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim()));
                        varPart = (args[..repM.Index] + " " + args[(repM.Index + repM.Length)..]).Trim();
                    }
                    result.BuckinghamSpecs.Add(new BuckinghamDirectiveSpec(varPart, repList));
                    break;
                }
            }
        }
        return result;
    }
}

// =============================================================================
// 3. Formatted Equations Renderer (Unicode Math & LaTeX - matches/surpasses EES)
// =============================================================================
public static class FormattedEquationRenderer
{
    private static readonly Dictionary<string, string> GreekLower = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π",
        ["rho"] = "ρ", ["sigma"] = "σ", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "φ",
        ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω", ["infinity"] = "∞"
    };

    private static readonly Dictionary<string, string> GreekUpper = new(StringComparer.Ordinal)
    {
        ["GAMMA"] = "Γ", ["DELTA"] = "Δ", ["THETA"] = "Θ", ["LAMBDA"] = "Λ",
        ["XI"] = "Ξ", ["PI"] = "Π", ["SIGMA"] = "Σ", ["PHI"] = "Φ", ["PSI"] = "Ψ", ["OMEGA"] = "Ω"
    };

    private static readonly Dictionary<char, char> Subscripts = new()
    {
        ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄',
        ['5'] = '₅', ['6'] = '₆', ['7'] = '₇', ['8'] = '₈', ['9'] = '₉',
        ['a'] = 'ₐ', ['e'] = 'ₑ', ['h'] = 'ₕ', ['i'] = 'ᵢ', ['j'] = 'ⱼ',
        ['k'] = 'ₖ', ['l'] = 'ₗ', ['m'] = 'ₘ', ['n'] = 'ₙ', ['o'] = 'ₒ',
        ['p'] = 'ₚ', ['r'] = 'ᵣ', ['s'] = 'ₛ', ['t'] = 'ₜ', ['u'] = 'ᵤ',
        ['v'] = 'ᵥ', ['x'] = 'ₓ', ['+'] = '₊', ['-'] = '₋'
    };

    private static readonly Dictionary<char, char> Superscripts = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴',
        ['5'] = '⁵', ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹',
        ['+'] = '⁺', ['-'] = '⁻', ['n'] = 'ⁿ'
    };

    public static List<string> RenderUnicode(EesFileNode file)
    {
        var lines = new List<string>();
        foreach (var fn in file.Functions)
            lines.Add($"function {FormatIdent(fn.Name)}({string.Join(", ", fn.Parameters.Select(FormatIdent))})");
        foreach (var pr in file.Procedures)
            lines.Add($"procedure {FormatIdent(pr.Name)}({string.Join(", ", pr.Inputs.Select(FormatIdent))} : {string.Join(", ", pr.Outputs.Select(FormatIdent))})");

        foreach (var stmt in file.Statements)
        {
            if (stmt is EquationNode eq)
                lines.Add($"{FormatExpr(eq.LeftHandSide)} = {FormatExpr(eq.RightHandSide)}");
            else if (stmt is DuplicateNode dup)
                lines.Add($"∀ {FormatIdent(dup.IndexVar)} ∈ [{FormatExpr(dup.Start)} .. {FormatExpr(dup.End)}]  ({dup.Body.Count} equations)");
            else if (stmt is CallStatementNode call)
                lines.Add($"call {FormatIdent(call.TargetName)}({string.Join(", ", call.Inputs.Select(FormatExpr))} : {string.Join(", ", call.Outputs.Select(FormatExpr))})");
            else if (stmt is DirectiveNode dir)
            {
                string dt = dir.Text.Trim();
                // $VarInfo and $TabStops are GUI/layout metadata, not mathematical equations (EES F10 parity)
                if (!dt.StartsWith("$VarInfo", StringComparison.OrdinalIgnoreCase) &&
                    !dt.StartsWith("$TabStops", StringComparison.OrdinalIgnoreCase))
                    lines.Add($"▸ {dt}");
            }
        }
        return lines;
    }

    public static string FormatIdent(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        bool isDot = false, isBar = false, isHat = false;
        string work = name;
        if (work.EndsWith("_dot", StringComparison.OrdinalIgnoreCase)) { isDot = true; work = work[..^4]; }
        else if (work.EndsWith("_bar", StringComparison.OrdinalIgnoreCase)) { isBar = true; work = work[..^4]; }
        else if (work.EndsWith("_hat", StringComparison.OrdinalIgnoreCase)) { isHat = true; work = work[..^4]; }

        // Handle DELTA prefix (e.g. DeltaT -> ΔT)
        if (work.StartsWith("DELTA", StringComparison.OrdinalIgnoreCase) && work.Length > 5)
            work = "Δ" + work[5..];

        string basePart = work;
        string subPart = "";
        int us = work.IndexOf('_');
        if (us > 0)
        {
            basePart = work[..us];
            subPart = work[(us + 1)..];
        }

        if (GreekUpper.TryGetValue(basePart, out var gu)) basePart = gu;
        else if (GreekLower.TryGetValue(basePart, out var gl)) basePart = gl;

        if (isDot) basePart += "\u0307";
        if (isBar) basePart += "\u0304";
        if (isHat) basePart += "\u0302";

        if (!string.IsNullOrEmpty(subPart))
        {
            if (GreekLower.TryGetValue(subPart, out var gs))
                basePart += "_" + gs;
            else if (subPart.All(c => Subscripts.ContainsKey(c)))
                basePart += ToSubscript(subPart);
            else
                basePart += "_" + subPart;
        }
        return basePart;
    }

    private static string ToSubscript(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
            sb.Append(Subscripts.TryGetValue(c, out char sc) ? sc : c);
        return sb.ToString();
    }

    private static string ToSuperscript(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
            sb.Append(Superscripts.TryGetValue(c, out char sc) ? sc : c);
        return sb.ToString();
    }

    private static string FormatExpr(ExpressionNode node, int parentPrec = 0)
    {
        switch (node)
        {
            case NumberNode n:
                string ns = n.Value.ToString("G8", CultureInfo.InvariantCulture);
                return n.UnitAnnotation is null ? ns : $"{ns} [{n.UnitAnnotation}]";
            case VariableNode v:
                return FormatIdent(v.Name);
            case StringLiteralNode sl:
                return $"'{sl.Value}'";
            case ArrayAccessNode a:
                return $"{FormatIdent(a.BaseName)}{ToSubscript(string.Join(",", a.Indices.Select(i => FormatExpr(i))))}";
            case ArrayRangeNode r:
                return $"{FormatIdent(r.BaseName)}[{FormatExpr(r.Start)}..{FormatExpr(r.End)}]";
            case NamedArgNode na:
                return $"{FormatIdent(na.Name)}={FormatExpr(na.Value)}";
            case UnaryOperationNode u:
                return u.Operator == UnaryOperator.Minus ? $"-{FormatExpr(u.Operand, 3)}" : $"+{FormatExpr(u.Operand, 3)}";
            case BinaryOperationNode b:
            {
                int prec = b.Operator switch
                {
                    BinaryOperator.Add or BinaryOperator.Subtract => 1,
                    BinaryOperator.Multiply or BinaryOperator.Divide => 2,
                    BinaryOperator.Power => 4,
                    _ => 1
                };
                string res;
                if (b.Operator == BinaryOperator.Power && b.Right is NumberNode expNum &&
                    Math.Abs(expNum.Value - Math.Round(expNum.Value)) < 1e-9 && Math.Abs(expNum.Value) < 100)
                {
                    res = $"{FormatExpr(b.Left, 4)}{ToSuperscript(((int)Math.Round(expNum.Value)).ToString())}";
                }
                else
                {
                    string sym = b.Operator switch
                    {
                        BinaryOperator.Add => " + ",
                        BinaryOperator.Subtract => " − ",
                        BinaryOperator.Multiply => " · ",
                        BinaryOperator.Divide => " / ",
                        BinaryOperator.Power => "^",
                        BinaryOperator.Concat => " ‖ ",
                        _ => " "
                    };
                    res = $"{FormatExpr(b.Left, prec)}{sym}{FormatExpr(b.Right, prec)}";
                }
                return prec < parentPrec ? $"({res})" : res;
            }
            case FunctionCallNode fn:
            {
                string up = fn.FunctionName.ToUpperInvariant();
                if (up == "SQRT" && fn.Arguments.Count == 1) return $"√({FormatExpr(fn.Arguments[0])})";
                if (up == "PD" && fn.Arguments.Count >= 2)
                {
                    string f = FormatExpr(fn.Arguments[0]);
                    string ax = FormatExpr(fn.Arguments[1]);
                    if (fn.Arguments.Count == 3 && fn.Arguments[2] is NumberNode ord && Math.Abs(ord.Value - 2.0) < 1e-9)
                        return $"∂²{f}/∂{ax}²";
                    if (fn.Arguments.Count == 3 && fn.Arguments[2] is VariableNode ax2)
                        return $"∂²{f}/(∂{ax}∂{FormatExpr(ax2)})";
                    return $"∂{f}/∂{ax}";
                }
                if (up == "LAP" && fn.Arguments.Count == 1)
                    return $"∇²{FormatExpr(fn.Arguments[0])}";
                if (up == "DIV" && fn.Arguments.Count >= 3)
                    return $"∂/∂{FormatExpr(fn.Arguments[2])}({FormatExpr(fn.Arguments[0])}·∂{FormatExpr(fn.Arguments[1])}/∂{FormatExpr(fn.Arguments[2])})";
                if (up == "DIV_GRAD" && fn.Arguments.Count >= 2)
                    return $"∇·({FormatExpr(fn.Arguments[0])}·∇{FormatExpr(fn.Arguments[1])})";
                if (up == "PD_UPWIND" && fn.Arguments.Count >= 3)
                    return $"{FormatExpr(fn.Arguments[1])}·∂{FormatExpr(fn.Arguments[0])}/∂{FormatExpr(fn.Arguments[2])} [upwind]";
                if (up == "INTEGRAL" && fn.Arguments.Count >= 4)
                    return $"∫[{FormatExpr(fn.Arguments[2])}→{FormatExpr(fn.Arguments[3])}] ({FormatExpr(fn.Arguments[0])}) d{FormatExpr(fn.Arguments[1])}";
                if (up == "SUM" && fn.Arguments.Count == 3 && fn.Arguments[1] is NamedArgNode na)
                    return $"∑({na.Name}={FormatExpr(na.Value)}..{FormatExpr(fn.Arguments[2])}) {FormatExpr(fn.Arguments[0])}";
                return $"{fn.FunctionName}({string.Join(", ", fn.Arguments.Select(a => FormatExpr(a)))})";
            }
            default:
                return node.ToString() ?? "";
        }
    }
}

// =============================================================================
// 4. Canonical engineeringsuite (.ris) -> EES (.lse) Converter
// =============================================================================
public static class RisConverter
{
    public static string ConvertToEes(string risContent)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{ Converted canonically from EngineeringSuite (.ris) to EES-compatible (.lse) }");

        string eqPart = risContent;
        string guessPart = "";
        int marker = risContent.IndexOf("@$@%@EndOfEquationData@$@%@", StringComparison.Ordinal);
        if (marker >= 0)
        {
            eqPart = risContent[..marker];
            guessPart = risContent[(marker + "@$@%@EndOfEquationData@$@%@".Length)..];
            int endGuess = guessPart.IndexOf("@$@%@EndOfInitialVariableValueData@$@%@", StringComparison.Ordinal);
            if (endGuess >= 0) guessPart = guessPart[..endGuess];
        }

        // 1. Convert /** ... */ and /* ... */ comments to EES " ... " / { ... }
        string converted = Regex.Replace(eqPart, @"/\*\*(.*?)\*/", m => $"\"{m.Groups[1].Value.Replace("\"", "'").Trim()}\"", RegexOptions.Singleline);
        converted = Regex.Replace(converted, @"/\*(.*?)\*/", m => $"{{{m.Groups[1].Value.Trim()}}}", RegexOptions.Singleline);

        // 2. Convert Mathematica/Symja square-bracket math calls: Log[x], Sin[x], Cos[x], Exp[x], Sqrt[x]
        string[] symjaFuncs = { "Log", "Log10", "Sin", "Cos", "Tan", "Exp", "Sqrt", "Abs", "Sinh", "Cosh", "Tanh" };
        foreach (string fn in symjaFuncs)
        {
            string targetFn = fn == "Log" ? "LN" : fn.ToUpperInvariant();
            converted = ReplaceBracketFunction(converted, fn, targetFn);
        }

        // 3. Convert procedural thermo dot-calls: `Air.Enthalpy(Result_H, Input_T)` -> `Result_H = Enthalpy('Air', T=Input_T)`
        converted = Regex.Replace(
            converted,
            @"(?m)^(\s*)([A-Za-z][A-Za-z0-9_]*)\.([A-Za-z][A-Za-z0-9_]*)\s*\(\s*([^,)]+)\s*,\s*([^)]+)\s*\)",
            m =>
            {
                string indent = m.Groups[1].Value;
                string fluid = m.Groups[2].Value;
                string prop = m.Groups[3].Value switch
                {
                    "InternalEnergy" => "IntEnergy",
                    "Speed_of_Sound" => "SoundSpeed",
                    var p => p
                };
                string outVar = m.Groups[4].Value.Trim();
                string inVar = m.Groups[5].Value.Trim();
                return $"{indent}{outVar} = {prop}('{fluid}', T={inVar})";
            });

        // 4. Replace bare `e` Euler constant if used inside sinh(e) -> EXP(1)
        converted = Regex.Replace(converted, @"\bsinh\(\s*e\s*\)", "SINH(EXP(1))", RegexOptions.IgnoreCase);

        sb.AppendLine(converted.Trim());

        // 5. Convert initial value guesses to comment-channel {$GUESS ...}
        var guesses = new List<string>();
        foreach (var line in guessPart.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(line.Trim(), @"^([A-Za-z][A-Za-z0-9_]*)\s*=\s*([-+]?[0-9]*\.?[0-9]+(?:[eE][-+]?[0-9]+)?)$");
            if (m.Success) guesses.Add($"{m.Groups[1].Value}={m.Groups[2].Value}");
        }
        if (guesses.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{{$GUESS {string.Join(", ", guesses)}}}");
        }

        return sb.ToString();
    }

    private static string ReplaceBracketFunction(string input, string fnName, string targetName)
    {
        var pattern = new Regex($@"\b{Regex.Escape(fnName)}\[", RegexOptions.IgnoreCase);
        while (true)
        {
            var m = pattern.Match(input);
            if (!m.Success) break;
            int openIdx = m.Index + m.Length - 1;
            int depth = 1;
            int closeIdx = -1;
            for (int i = openIdx + 1; i < input.Length; i++)
            {
                if (input[i] == '[') depth++;
                else if (input[i] == ']') { depth--; if (depth == 0) { closeIdx = i; break; } }
            }
            if (closeIdx < 0) break;
            string inner = input[(openIdx + 1)..closeIdx];
            input = input[..m.Index] + targetName + "(" + inner + ")" + input[(closeIdx + 1)..];
        }
        return input;
    }
}

// =============================================================================
// 5. Parametric Table, Uncertainty Propagation & Optimization Runners
// =============================================================================
public sealed class ParametricTableResult
{
    public string SweepVariable { get; set; } = "";
    public List<string> Columns { get; } = new();
    public List<Dictionary<string, double>> Rows { get; } = new();
    /// <summary>Text cells by row and column, for string variables.</summary>
    public Dictionary<(int Row, string Column), string> Text { get; } = new();
    /// <summary>Why a run failed, by row index.</summary>
    public SortedDictionary<int, string> Failures { get; } = new();
    public int ConvergedRuns { get; set; }
    public int TotalRuns => Rows.Count;

    public string ToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Columns));
        for (int r = 0; r < Rows.Count; r++)
            sb.AppendLine(string.Join(",", Columns.Select(c =>
                Rows[r].TryGetValue(c, out double v) ? v.ToString("G10", CultureInfo.InvariantCulture) : Text.GetValueOrDefault((r, c), ""))));
        return sb.ToString();
    }
}

public sealed record UncertaintyContribution(string InputVariable, double NominalValue, double Uncertainty, double Sensitivity, double PercentContribution);

public sealed class UncertaintyResult
{
    public string TargetVariable { get; set; } = "";
    public double NominalValue { get; set; }
    public double TotalUncertainty { get; set; }
    public List<UncertaintyContribution> Contributions { get; } = new();
}

public sealed class OptimizationResult
{
    public bool Converged { get; set; }
    public bool IsMaximize { get; set; }
    public string ObjectiveVariable { get; set; } = "";
    public double OptimalObjective { get; set; }
    public string AlgorithmUsed { get; set; } = "";
    public Dictionary<string, double> OptimalDecisionVariables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Evaluations { get; set; }
}
