using System.Diagnostics;
using LibreSolvE.Core.Solver;
using Xunit;
using Xunit.Abstractions;
using Entry = LibreSolvE.Core.Solver.SparseLinearSolver.SparseEntry;

namespace LibreSolvE.Conformance;

public class SparseLinearSolverTests
{
    private readonly ITestOutputHelper _output;
    public SparseLinearSolverTests(ITestOutputHelper output) => _output = output;

    /// <summary>The largest error for a solution that was chosen beforehand, or null when no solution was given.</summary>
    private static double? Error(int n, List<Entry> a, Func<int, double> solution, Func<int, List<Entry>, double[], double[]?> solve)
    {
        var b = new double[n];
        foreach (var e in a) b[e.Row] += e.Value * solution(e.Col);
        return solve(n, a, b) is { } x ? x.Select((v, i) => Math.Abs(v - solution(i))).Max() : null;
    }

    private static double[]? Fronts(int n, List<Entry> a, double[] b) =>
        MultifrontalLu.Analyse(n, a) is { } plan && MultifrontalLu.Factor(plan, a) is { IsAccurate: true } lu ? lu.Solve(b) : null;

    private static List<Entry> Grid(int nx, int ny, int nz, double wind = 0)
    {
        var a = new List<Entry>();
        int At(int i, int j, int k) => (i * ny + j) * nz + k;
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
                for (int k = 0; k < nz; k++)
                {
                    int p = At(i, j, k);
                    a.Add(new Entry(p, p, 6));
                    if (i > 0) a.Add(new Entry(p, At(i - 1, j, k), -1 - wind));
                    if (i < nx - 1) a.Add(new Entry(p, At(i + 1, j, k), -1 + wind));
                    if (j > 0) a.Add(new Entry(p, At(i, j - 1, k), -1));
                    if (j < ny - 1) a.Add(new Entry(p, At(i, j + 1, k), -1));
                    if (k > 0) a.Add(new Entry(p, At(i, j, k - 1), -1));
                    if (k < nz - 1) a.Add(new Entry(p, At(i, j, k + 1), -1));
                }
        return a;
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 1, 90)]
    [InlineData(1, 30, 31)]
    [InlineData(12, 13, 11)]
    public void Fronts_solve_grids_in_one_two_and_three_dimensions(int nx, int ny, int nz)
    {
        double? error = Error(nx * ny * nz, Grid(nx, ny, nz, 0.7), i => Math.Sin(i) + 2, Fronts);
        Assert.True(error < 1e-10, $"error {error:E2}");
    }

    /// <summary>Random structure, random size of the numbers over 12 decades, and zeros on most of the diagonal.</summary>
    [Fact]
    public void Fronts_solve_matrices_without_any_order_in_them()
    {
        var random = new Random(5);
        for (int trial = 0; trial < 150; trial++)
        {
            int n = random.Next(1, 160);
            int[] shuffled = Enumerable.Range(0, n).OrderBy(_ => random.Next()).ToArray();
            double Number() => (random.NextDouble() + 0.1) * (random.Next(2) * 2 - 1);
            var scale = Enumerable.Range(0, n).Select(_ => Math.Pow(10, random.Next(-6, 7))).ToArray();
            var a = new List<Entry>();
            for (int r = 0; r < n; r++)
            {
                a.Add(new Entry(r, shuffled[r], 4 * Number() * scale[r]));
                for (int k = random.Next(4); k > 0; k--) a.Add(new Entry(r, random.Next(n), Number() * scale[r]));
            }
            // Compared with the residual, as some of these matrices are nearly singular
            var b = new double[n];
            foreach (var e in a) b[e.Row] += e.Value * (e.Col + 1);
            double[]? x = Fronts(n, a, b);
            if (x == null)
            {
                // Refused: then it has to be a matrix that dense elimination finds hard as well
                var dense = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(n, n);
                foreach (var e in a) dense[e.Row, e.Col] += e.Value / scale[e.Row];
                Assert.True(dense.ConditionNumber() > 1e7, $"trial {trial}, n = {n}, condition {dense.ConditionNumber():E1}");
                continue;
            }
            var size = new double[n];
            foreach (var e in a) { b[e.Row] -= e.Value * x[e.Col]; size[e.Row] += Math.Abs(e.Value * x[e.Col]); }
            for (int r = 0; r < n; r++) Assert.True(Math.Abs(b[r]) <= 1e-8 * size[r], $"trial {trial}, row {r}");
        }
    }

    [Fact]
    public void A_singular_matrix_is_refused()
    {
        const int n = 200;
        var a = new List<Entry>();
        for (int i = 0; i < n; i++) // u'' with a gradient at both ends: a constant can be added
        {
            a.Add(new Entry(i, i, i is 0 or n - 1 ? 1 : 2));
            if (i > 0) a.Add(new Entry(i, i - 1, -1));
            if (i < n - 1) a.Add(new Entry(i, i + 1, -1));
        }
        double[] b = Enumerable.Range(0, n).Select(i => i == 7 ? 1.0 : 0).ToArray();
        Assert.Null(Fronts(n, a, b));

        a.RemoveAll(e => e.Col == 100); // a column without a number
        Assert.Null(MultifrontalLu.Analyse(n, a));
    }

    /// <summary>
    /// A grid in which every node has two unknowns with a zero on the diagonal of one: most pivots have to be taken from another
    /// row, and some fronts have none that is large enough.
    /// </summary>
    [Fact]
    public void Unknowns_without_a_good_pivot_wait_for_a_later_front()
    {
        const int m = 11, cells = m * m * m;
        var random = new Random(8);
        var a = new List<Entry>();
        foreach (var e in Grid(m, m, m)) // [ A B ; C 0 ]: a saddle point, as with a pressure
        {
            a.Add(new Entry(e.Row, e.Col, e.Row == e.Col ? 1e-9 : e.Value));
            if (random.Next(2) == 0 || e.Row == e.Col) a.Add(new Entry(e.Row, cells + e.Col, e.Row == e.Col ? 1e-4 : random.NextDouble()));
            if (e.Row == e.Col) a.Add(new Entry(cells + e.Row, e.Col, 1));
            else if (random.Next(3) == 0) a.Add(new Entry(cells + e.Row, e.Col, random.NextDouble() * 5));
        }
        var b = new double[2 * cells];
        foreach (var e in a) b[e.Row] += e.Value;
        double[]? x = Fronts(2 * cells, a, b);
        Assert.NotNull(x);
        var size = new double[2 * cells];
        foreach (var e in a) { b[e.Row] -= e.Value * x![e.Col]; size[e.Row] += Math.Abs(e.Value * x[e.Col]); }
        Assert.True(b.Select((r, i) => Math.Abs(r) / size[i]).Max() < 1e-8);
    }

    /// <summary>The nonzeros moved to places that the plan does not have: it has to be made again.</summary>
    [Fact]
    public void Another_structure_is_noticed()
    {
        SparseLinearSolver.Structure? structure = null;
        const int m = 14, n = m * m * m;
        var random = new Random(3);
        for (int round = 0; round < 2; round++)
        {
            var a = Grid(m, m, m);
            if (round == 1) for (int k = 0; k < 40; k++) a.Add(new Entry(random.Next(n), random.Next(n), 0.1));
            double? error = Error(n, a, i => i % 5, (_, entries, b) => SparseLinearSolver.Factor(n, entries, ref structure)?.Solve(b));
            Assert.True(error < 1e-10, $"round {round}: error {error:E2}");
        }
    }

    [Fact]
    public void The_same_plan_serves_other_values()
    {
        SparseLinearSolver.Structure? structure = null;
        foreach (double wind in new[] { 0.0, 0.3, -0.9 })
        {
            var a = Grid(14, 14, 14, wind);
            double? error = Error(14 * 14 * 14, a, i => i % 7 - 3, (n, entries, b) => SparseLinearSolver.Factor(n, entries, ref structure)?.Solve(b));
            Assert.True(error < 1e-10, $"wind {wind}: error {error:E2}");
        }
    }

    [Fact]
    public void A_grid_of_27000_nodes_takes_seconds()
    {
        const int m = 30;
        var a = Grid(m, m, m, 0.2);
        var clock = Stopwatch.StartNew();
        double? error = Error(m * m * m, a, i => Math.Cos(i), Fronts);
        _output.WriteLine($"{m}³: {clock.ElapsedMilliseconds} ms, error {error:E1}");
        Assert.True(error < 1e-9, $"error {error:E2}");
        Assert.True(clock.Elapsed.TotalSeconds < 30, $"{clock.Elapsed.TotalSeconds:F1} s");
    }
}
