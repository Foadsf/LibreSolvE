// LibreSolvE.Core/Solver/SparseLinearSolver.cs
using System;
using System.Collections.Generic;
using System.Linq;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;
using MathNet.Numerics.LinearAlgebra.Double.Solvers;
using MathNet.Numerics.LinearAlgebra.Solvers;

namespace LibreSolvE.Core.Solver;

/// <summary>
/// Linear equations with few nonzeros, as they come from large blocks and from differential equations. By the work it takes:
/// dense LU for up to 64 unknowns, LU inside a band after reverse Cuthill-McKee ordering, or multifrontal LU.
/// An iterative method is left for matrices whose factors would not fit in memory.
/// </summary>
public static class SparseLinearSolver
{
    public readonly record struct SparseEntry(int Row, int Col, double Value);

    /// <summary>
    /// Solves A * x = b where A is n x n given as sparse non-zero triplets.
    /// Returns null if singular or numerically invalid.
    /// </summary>
    public static double[]? Solve(int n, IReadOnlyList<SparseEntry> entries, double[] b, ref Structure? structure, double? diagonalDamping = null)
    {
        return Factor(n, entries, ref structure, diagonalDamping)?.Solve(b);
    }

    /// <summary>A matrix prepared for solving with several right-hand sides.</summary>
    public abstract class Factorization
    {
        /// <summary>Null when the result is not finite.</summary>
        public abstract double[]? Solve(double[] b);
    }

    /// <summary>What was found out about the places of the nonzeros. It serves all matrices with the same structure.</summary>
    public sealed class Structure
    {
        internal int N;
        internal int[] Rcm = Array.Empty<int>();
        internal MultifrontalLu.Plan? Fronts;
        internal bool FrontsKnown;
    }

    // In multiplications: about 0.1 s, and the largest factors that are still kept (2 GB)
    private const double SmallWork = 5e7;
    private const long LargestSize = 250_000_000;

    /// <summary>
    /// Factors the matrix once. Pass null as <paramref name="structure"/> the first time, and keep it for other matrices with the same
    /// structure. Returns null for a singular matrix.
    /// </summary>
    public static Factorization? Factor(int n, IReadOnlyList<SparseEntry> entries, ref Structure? structure, double? diagonalDamping = null)
    {
        if (n <= 64) return DenseLu.Create(n, entries, diagonalDamping);

        if (structure?.N != n) structure = new Structure { N = n, Rcm = ComputeRcmOrdering(n, entries) };
        var perm = structure.Rcm;
        var invPerm = new int[n];
        for (int newIdx = 0; newIdx < n; newIdx++) invPerm[perm[newIdx]] = newIdx;

        int lowerBw = 0, upperBw = 0;
        for (int k = 0; k < entries.Count; k++)
        {
            int r = invPerm[entries[k].Row];
            int c = invPerm[entries[k].Col];
            if (r > c) lowerBw = Math.Max(lowerBw, r - c);
            else if (c > r) upperBw = Math.Max(upperBw, c - r);
        }

        double bandWork = (double)n * (lowerBw + 1) * (lowerBw + upperBw + 1);
        bool bandFits = (long)n * (2 * lowerBw + upperBw + 1) <= LargestSize;
        if (bandWork > SmallWork || !bandFits)
        {
            IReadOnlyList<SparseEntry> matrix = diagonalDamping > 0 ? WithDamping(n, entries, diagonalDamping.Value) : entries;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool old = structure.FrontsKnown;
                if (!old) (structure.Fronts, structure.FrontsKnown) = (MultifrontalLu.Analyse(n, matrix), true);
                if (structure.Fronts == null) return null;
                if (structure.Fronts.Size > LargestSize || (bandFits && structure.Fronts.Work > bandWork)) break;
                if (MultifrontalLu.Factor(structure.Fronts, matrix) is { } fronts && fronts.IsAccurate) return new Multifrontal(fronts);
                structure.FrontsKnown = false;
                if (!old) break; // else the large numbers may have moved to other places: look again
            }
        }
        if (bandFits && bandWork < 2e10 && BandedLu.Create(n, entries, perm, invPerm, lowerBw, upperBw, diagonalDamping) is { } banded) return banded;
        return bandFits && bandWork < 2e10 ? null : new Iterative(n, entries, diagonalDamping);
    }

    private static List<SparseEntry> WithDamping(int n, IReadOnlyList<SparseEntry> entries, double damping)
    {
        var diagonal = new double[n];
        foreach (var e in entries) if (e.Row == e.Col) diagonal[e.Row] += e.Value;
        var all = new List<SparseEntry>(entries.Count + n);
        all.AddRange(entries);
        for (int i = 0; i < n; i++) all.Add(new SparseEntry(i, i, Damped(diagonal[i], damping) - diagonal[i]));
        return all;
    }

    private sealed class Multifrontal(MultifrontalLu fronts) : Factorization
    {
        public override double[]? Solve(double[] b) => fronts.Solve(b);
    }

    /// <summary>y -= factor * x</summary>
    internal static void SubtractScaled(Span<double> y, ReadOnlySpan<double> x, double factor)
    {
        int i = 0, width = System.Numerics.Vector<double>.Count;
        if (y.Length >= width)
        {
            var f = new System.Numerics.Vector<double>(factor);
            for (; i <= y.Length - width; i += width)
            {
                var target = y.Slice(i, width);
                (new System.Numerics.Vector<double>(target) - f * new System.Numerics.Vector<double>(x.Slice(i, width))).CopyTo(target);
            }
        }
        for (; i < y.Length; i++) y[i] -= factor * x[i];
    }

    private static double Damped(double diagonal, double damping) => diagonal + (diagonal >= 0 ? 1.0 : -1.0) * damping * Math.Max(1.0, Math.Abs(diagonal));

    private sealed class DenseLu : Factorization
    {
        private readonly int _n;
        private readonly double[] _a;       // by rows: L below the diagonal, U on and above it
        private readonly int[] _pivots;

        private DenseLu(int n, double[] a, int[] pivots) => (_n, _a, _pivots) = (n, a, pivots);

        public static DenseLu? Create(int n, IReadOnlyList<SparseEntry> entries, double? damping)
        {
            var a = new double[n * n];
            for (int k = 0; k < entries.Count; k++) a[entries[k].Row * n + entries[k].Col] += entries[k].Value;
            if (damping > 0)
                for (int i = 0; i < n; i++) a[i * n + i] = Damped(a[i * n + i], damping.Value);

            var pivots = new int[n];
            for (int k = 0; k < n; k++)
            {
                int p = k;
                double largest = Math.Abs(a[k * n + k]);
                for (int i = k + 1; i < n; i++)
                {
                    double v = Math.Abs(a[i * n + k]);
                    if (v > largest || double.IsNaN(v)) { largest = v; p = i; }
                }
                if (largest == 0 || !double.IsFinite(largest)) return null;
                pivots[k] = p;
                var top = a.AsSpan(k * n, n);
                if (p != k)
                {
                    var other = a.AsSpan(p * n, n);
                    for (int j = 0; j < n; j++) (top[j], other[j]) = (other[j], top[j]);
                }
                for (int i = k + 1; i < n; i++)
                {
                    double factor = a[i * n + k];
                    if (factor == 0) continue;
                    a[i * n + k] = factor /= top[k];
                    SubtractScaled(a.AsSpan(i * n + k + 1, n - k - 1), top[(k + 1)..], factor);
                }
            }
            return new DenseLu(n, a, pivots);
        }

        public override double[]? Solve(double[] b)
        {
            var x = (double[])b.Clone();
            for (int k = 0; k < _n; k++)
                if (_pivots[k] != k) (x[k], x[_pivots[k]]) = (x[_pivots[k]], x[k]);
            for (int i = 1; i < _n; i++)
            {
                double sum = x[i];
                for (int j = 0; j < i; j++) sum -= _a[i * _n + j] * x[j];
                x[i] = sum;
            }
            for (int i = _n - 1; i >= 0; i--)
            {
                double sum = x[i];
                for (int j = i + 1; j < _n; j++) sum -= _a[i * _n + j] * x[j];
                x[i] = sum / _a[i * _n + i];
                if (!double.IsFinite(x[i])) return null;
            }
            return x;
        }
    }

    /// <summary>
    /// Banded LU with partial pivoting, after LAPACK's DGBTRF. Row r, column c is kept at offset c - r + kl of row r; each row has room
    /// for the fill-in of the row exchanges.
    /// </summary>
    private sealed class BandedLu : Factorization
    {
        private readonly int _n, _kl, _ku, _width;
        private readonly double[] _a;
        private readonly int[] _perm, _pivots;

        private BandedLu(int n, int kl, int ku, double[] a, int[] perm, int[] pivots)
            => (_n, _kl, _ku, _width, _a, _perm, _pivots) = (n, kl, ku, 2 * kl + ku + 1, a, perm, pivots);

        public static BandedLu? Create(int n, IReadOnlyList<SparseEntry> entries, int[] perm, int[] invPerm, int kl, int ku, double? damping)
        {
            int width = 2 * kl + ku + 1;
            var a = new double[n * width];
            for (int k = 0; k < entries.Count; k++)
            {
                int r = invPerm[entries[k].Row], c = invPerm[entries[k].Col];
                a[r * width + c - r + kl] += entries[k].Value;
            }
            if (damping > 0)
                for (int i = 0; i < n; i++) a[i * width + kl] = Damped(a[i * width + kl], damping.Value);

            var pivots = new int[n];
            for (int k = 0; k < n; k++)
            {
                int lastRow = Math.Min(n - 1, k + kl), pivot = k;
                double largest = Math.Abs(a[k * width + kl]);
                for (int i = k + 1; i <= lastRow; i++)
                {
                    double v = Math.Abs(a[i * width + k - i + kl]);
                    if (v > largest || double.IsNaN(v)) { largest = v; pivot = i; }
                }
                if (largest < 1e-18 || !double.IsFinite(largest)) return null;
                pivots[k] = pivot;

                int count = Math.Min(n - 1, k + kl + ku) - k + 1;
                var top = a.AsSpan(k * width + kl, count);
                if (pivot != k)
                {
                    var other = a.AsSpan(pivot * width + k - pivot + kl, count);
                    for (int j = 0; j < count; j++) (top[j], other[j]) = (other[j], top[j]);
                }
                while (count > 1 && top[count - 1] == 0) count--;
                for (int i = k + 1; i <= lastRow; i++)
                {
                    int at = i * width + k - i + kl;
                    double factor = a[at];
                    if (factor == 0) continue;
                    a[at] = factor /= top[0];
                    SubtractScaled(a.AsSpan(at + 1, count - 1), top[1..count], factor);
                }
            }
            return new BandedLu(n, kl, ku, a, perm, pivots);
        }

        public override double[]? Solve(double[] b)
        {
            var y = new double[_n];
            for (int i = 0; i < _n; i++) y[i] = b[_perm[i]];
            for (int k = 0; k < _n; k++)
            {
                if (_pivots[k] != k) (y[k], y[_pivots[k]]) = (y[_pivots[k]], y[k]);
                double v = y[k];
                if (v == 0) continue;
                for (int i = Math.Min(_n - 1, k + _kl); i > k; i--) y[i] -= _a[i * _width + k - i + _kl] * v;
            }
            var x = new double[_n];
            for (int k = _n - 1; k >= 0; k--)
            {
                int row = k * _width + _kl, count = Math.Min(_n - 1, k + _kl + _ku) - k;
                double sum = y[k];
                for (int j = 1; j <= count; j++) sum -= _a[row + j] * y[k + j];
                y[k] = sum / _a[row];
                if (!double.IsFinite(y[k])) return null;
                x[_perm[k]] = y[k];
            }
            return x;
        }
    }

    /// <summary>For matrices whose factors are too large to keep.</summary>
    private sealed class Iterative(int n, IReadOnlyList<SparseEntry> entries, double? damping) : Factorization
    {
        private DenseLu? _dense;

        public override double[]? Solve(double[] b)
            => (_dense == null ? SolveBiCgStab(n, entries, b, damping) : null)
                ?? (n <= 2000 ? (_dense ??= DenseLu.Create(n, entries, damping))?.Solve(b) : null);
    }

    /// <summary>
    /// Reverse Cuthill-McKee ordering on symmetrized adjacency graph A + A^T.
    /// </summary>
    private static int[] ComputeRcmOrdering(int n, IReadOnlyList<SparseEntry> entries)
    {
        var adj = new HashSet<int>[n];
        for (int i = 0; i < n; i++) adj[i] = new HashSet<int>();
        for (int k = 0; k < entries.Count; k++)
        {
            int r = entries[k].Row, c = entries[k].Col;
            if (r != c)
            {
                adj[r].Add(c);
                adj[c].Add(r);
            }
        }

        var adjSorted = new int[n][];
        for (int i = 0; i < n; i++)
        {
            var arr = adj[i].ToArray();
            Array.Sort(arr, (a, b) => adj[a].Count.CompareTo(adj[b].Count));
            adjSorted[i] = arr;
        }

        var visited = new bool[n];
        var order = new List<int>(n);
        var queue = new Queue<int>();

        while (order.Count < n)
        {
            // Pick unvisited node with minimum degree (pseudo-peripheral start)
            int start = -1, minDeg = int.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (!visited[i] && adjSorted[i].Length < minDeg)
                {
                    minDeg = adjSorted[i].Length;
                    start = i;
                }
            }
            if (start < 0) break;

            visited[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                order.Add(u);
                foreach (int v in adjSorted[u])
                {
                    if (!visited[v])
                    {
                        visited[v] = true;
                        queue.Enqueue(v);
                    }
                }
            }
        }

        order.Reverse();
        return order.ToArray();
    }

    private static double[]? SolveBiCgStab(int n, IReadOnlyList<SparseEntry> entries, double[] b, double? diagonalDamping)
    {
        try
        {
            var tuples = new List<Tuple<int, int, double>>(entries.Count + n);
            var diagSum = new double[n];
            foreach (var e in entries)
            {
                tuples.Add(Tuple.Create(e.Row, e.Col, e.Value));
                if (e.Row == e.Col) diagSum[e.Row] += e.Value;
            }
            if (diagonalDamping.HasValue && diagonalDamping.Value > 0)
            {
                double lam = diagonalDamping.Value;
                for (int i = 0; i < n; i++)
                {
                    double sign = diagSum[i] >= 0 ? 1.0 : -1.0;
                    tuples.Add(Tuple.Create(i, i, sign * lam * Math.Max(1.0, Math.Abs(diagSum[i]))));
                }
            }

            var A = SparseMatrix.OfIndexed(n, n, tuples);
            var rhsVec = DenseVector.OfArray(b);
            var solVec = DenseVector.Create(n, 0.0);

            var monitor = new Iterator<double>(
                new IterationCountStopCriterion<double>(Math.Max(500, n * 2)),
                new ResidualStopCriterion<double>(1e-11));

            IPreconditioner<double> precond;
            try { precond = new MILU0Preconditioner(); }
            catch (Exception caught) when (caught is not OperationCanceledException) { precond = new DiagonalPreconditioner(); }

            var solver = new BiCgStab();
            solver.Solve(A, rhsVec, solVec, monitor, precond);

            var res = A * solVec - rhsVec;
            double relRes = res.L2Norm() / Math.Max(1.0, rhsVec.L2Norm());
            if (!double.IsFinite(relRes) || relRes > 1e-6)
            {
                // Retry with simple diagonal preconditioner
                solVec.Clear();
                var mon2 = new Iterator<double>(
                    new IterationCountStopCriterion<double>(Math.Max(800, n * 3)),
                    new ResidualStopCriterion<double>(1e-11));
                solver.Solve(A, rhsVec, solVec, mon2, new DiagonalPreconditioner());
                res = A * solVec - rhsVec;
                relRes = res.L2Norm() / Math.Max(1.0, rhsVec.L2Norm());
                if (!double.IsFinite(relRes) || relRes > 1e-5) return null;
            }

            var arr = solVec.ToArray();
            return arr.All(double.IsFinite) ? arr : null;
        }
        catch (Exception caught) when (caught is not OperationCanceledException)
        {
            return null;
        }
    }
}
