using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

/// <summary>A plot window: a plot that is stored in the file or made by a macro, with the changes made to it since.</summary>
public sealed partial class SessionPlot
{
    public string Name { get; set; }
    public PlotData Data { get; private set; }
    /// <summary>Which plot of the .EES file it is, from 0; -1 for a new one.</summary>
    internal int FileIndex { get; init; } = -1;
    private readonly Func<ModelSession?, PlotData> _make;
    private readonly List<Action<PlotData, ModelSession?>> _changes = new();
    /// <summary>Whose tables and solution the plot is drawn from.</summary>
    private readonly ModelSession? _session;

    public SessionPlot(string name, Func<PlotData> make) : this(name, null, _ => make()) { }

    internal SessionPlot(string name, ModelSession? session, Func<ModelSession?, PlotData> make)
    {
        (Name, _session, _make) = (name, session, make);
        Data = make(session);
    }

    private SessionPlot(SessionPlot other, ModelSession session)
    {
        (Name, FileIndex, _session, _make) = (other.Name, other.FileIndex, session, other._make);
        _changes.AddRange(other._changes);
        Data = other.Data.Copied();
    }

    /// <summary>The same plot in another session of the same model. What is changed in one does not show in the other.</summary>
    internal SessionPlot For(ModelSession session) => new(this, session);

    public void Change(Action<PlotData> change) => Change((data, _) => change(data));

    internal void Change(Action<PlotData, ModelSession?> change)
    {
        change(Data, _session);
        _changes.Add(change);
        _undone.Clear();
    }

    /// <summary>Makes the plot again from the tables as they are now. Curves without "automatic update" keep their points.</summary>
    public void Update()
    {
        PlotData data = _make(_session);
        foreach (var change in _changes) change(data, _session);
        Data = data;
    }

    public SessionPlot Copy(string name)
    {
        var copy = new SessionPlot(name, _session, _make);
        foreach (var change in _changes) copy.Change(change);
        return copy;
    }

    private static readonly string[] ColorNames = { "Black", "Blue", "Red", "Green", "Purple", "Maroon", "Yellow", "Lime", "Aqua", "Gray", "Fuchsia", "Navy", "Teal", "Silver", "Orange", "White" };

    public static int ColorCode(string name) => Array.FindIndex(ColorNames, c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : throw new FormatException($"'{name}' is not a colour of EES. They are {string.Join(", ", ColorNames)}.");
}

/// <summary>A surface through scattered points: multiquadric radial basis functions, the method EES uses for its contour plots.</summary>
internal static class ScatteredGrid
{
    public static PlotGrid Fit(IReadOnlyList<(double X, double Y, double Z)> points, int resolution, (double Min, double Max)? x, (double Min, double Max)? y)
    {
        var known = points.Where(p => double.IsFinite(p.X + p.Y + p.Z)).GroupBy(p => (p.X, p.Y)).Select(g => (g.Key.X, g.Key.Y, Z: g.Average(p => p.Z))).ToList();
        if (known.Count < 3) throw new InvalidOperationException("A contour plot needs at least three points.");
        double x0 = x?.Min ?? known.Min(p => p.X), x1 = x?.Max ?? known.Max(p => p.X), y0 = y?.Min ?? known.Min(p => p.Y), y1 = y?.Max ?? known.Max(p => p.Y);
        if (!(x1 > x0) || !(y1 > y0)) throw new InvalidOperationException("The points of a contour plot must spread in both directions.");
        // More points than this take long to fit and add nothing that can be seen.
        const int most = 1200;
        if (known.Count > most) known = known.Where((_, i) => (long)i * most / known.Count != (long)(i - 1) * most / known.Count || i == 0).ToList();
        int n = known.Count;
        double spacing = 1.0 / Math.Sqrt(n);
        double Basis(double dx, double dy) => Math.Sqrt((dx * dx + dy * dy) + spacing * spacing);
        var u = known.Select(p => ((p.X - x0) / (x1 - x0), (p.Y - y0) / (y1 - y0))).ToArray();
        double mean = known.Average(p => p.Z);
        var matrix = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(n, n, (i, j) => Basis(u[i].Item1 - u[j].Item1, u[i].Item2 - u[j].Item2));
        var weights = matrix.LU().Solve(MathNet.Numerics.LinearAlgebra.Vector<double>.Build.Dense(n, i => known[i].Z - mean));
        int m = Math.Clamp(resolution, 10, 100) + 1;
        var z = new double[m, m];
        Parallel.For(0, m, i =>
        {
            for (int j = 0; j < m; j++)
            {
                double sum = mean, a = (double)i / (m - 1), b = (double)j / (m - 1);
                for (int k = 0; k < n; k++) sum += weights[k] * Basis(a - u[k].Item1, b - u[k].Item2);
                z[i, j] = sum;
            }
        });
        return new PlotGrid(x0, x1, y0, y1, z, z.Cast<double>().Min(), z.Cast<double>().Max(), 0);
    }
}
