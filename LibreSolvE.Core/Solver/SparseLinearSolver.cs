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
/// High-performance pure-managed sparse linear solver for large coupled PDE/DAE Jacobians.
/// Combines:
///   1. Reverse Cuthill-McKee (RCM) bandwidth reduction + exact Banded LU with partial pivoting
///      (O(n * bw^2), immune to non-symmetry / indefiniteness in coupled nonlinear PDEs)
///   2. Preconditioned BiCGSTAB (MILU0 / Diagonal) fallback for wide-bandwidth sparse graphs
///   3. Dense LU fallback for small systems (n <= 64).
/// </summary>
public static class SparseLinearSolver
{
    public readonly record struct SparseEntry(int Row, int Col, double Value);

    /// <summary>
    /// Solves A * x = b where A is n x n given as sparse non-zero triplets.
    /// Returns null if singular or numerically invalid.
    /// </summary>
    public static double[]? Solve(int n, IReadOnlyList<SparseEntry> entries, double[] b, double? diagonalDamping = null)
    {
        if (n == 0) return Array.Empty<double>();
        if (n <= 64)
            return SolveDense(n, entries, b, diagonalDamping);

        // Compute RCM permutation to minimize matrix bandwidth for structured/unstructured PDE stencils
        var perm = ComputeRcmOrdering(n, entries);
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

        // Exact Banded LU with partial pivoting is fast and exact whenever bandwidth is moderate
        long bandOps = (long)n * (lowerBw + 1) * (lowerBw + upperBw + 1);
        if (bandOps <= 80_000_000L && (lowerBw + upperBw + 1) <= Math.Max(220, n / 2))
        {
            var xBand = SolveBandedLu(n, entries, b, perm, invPerm, lowerBw, upperBw, diagonalDamping);
            if (xBand != null) return xBand;
        }

        // Iterative BiCGSTAB with MILU0 (and Diagonal fallback) for huge / wide-bandwidth systems
        var xIter = SolveBiCgStab(n, entries, b, diagonalDamping);
        if (xIter != null) return xIter;

        // Final fallback for moderate n
        if (n <= 600)
            return SolveDense(n, entries, b, diagonalDamping);

        return null;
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

    /// <summary>
    /// LAPACK-style DGBTRF/DGBTRS banded LU with partial pivoting in flat row-major band storage.
    /// Storage for row r, col c: col offset = c - r + kl, width = 2*kl + ku + 1 (extra kl for pivoting fill-in).
    /// </summary>
    private static double[]? SolveBandedLu(
        int n,
        IReadOnlyList<SparseEntry> entries,
        double[] b,
        int[] perm,
        int[] invPerm,
        int kl,
        int ku,
        double? diagonalDamping)
    {
        int width = 2 * kl + ku + 1;
        int diagCol = kl;
        var ab = new double[(long)n * width];
        var rhs = new double[n];

        for (int i = 0; i < n; i++)
            rhs[i] = b[perm[i]];

        for (int k = 0; k < entries.Count; k++)
        {
            int r = invPerm[entries[k].Row];
            int c = invPerm[entries[k].Col];
            ab[(long)r * width + (c - r + diagCol)] += entries[k].Value;
        }

        if (diagonalDamping.HasValue && diagonalDamping.Value > 0)
        {
            double lam = diagonalDamping.Value;
            for (int i = 0; i < n; i++)
            {
                double d = ab[(long)i * width + diagCol];
                double sign = d >= 0 ? 1.0 : -1.0;
                ab[(long)i * width + diagCol] = d + sign * lam * Math.Max(1.0, Math.Abs(d));
            }
        }

        // Gaussian elimination with partial pivoting inside band
        for (int k = 0; k < n; k++)
        {
            int maxRow = Math.Min(n - 1, k + kl);
            int pivRow = k;
            double maxVal = Math.Abs(ab[(long)k * width + diagCol]);

            for (int i = k + 1; i <= maxRow; i++)
            {
                double v = Math.Abs(ab[(long)i * width + (k - i + diagCol)]);
                if (v > maxVal)
                {
                    maxVal = v;
                    pivRow = i;
                }
            }

            if (maxVal < 1e-18 || !double.IsFinite(maxVal))
                return null;

            // Swap row k and pivRow (only columns j = k .. min(n-1, k + kl + ku))
            int maxCol = Math.Min(n - 1, k + kl + ku);
            if (pivRow != k)
            {
                for (int j = k; j <= maxCol; j++)
                {
                    long idxK = (long)k * width + (j - k + diagCol);
                    long idxP = (long)pivRow * width + (j - pivRow + diagCol);
                    (ab[idxK], ab[idxP]) = (ab[idxP], ab[idxK]);
                }
                (rhs[k], rhs[pivRow]) = (rhs[pivRow], rhs[k]);
            }

            double pivot = ab[(long)k * width + diagCol];
            long rowKBase = (long)k * width;
            // Find tightest active upper column in pivot row k to avoid touching trailing zeros
            int activeMaxCol = maxCol;
            while (activeMaxCol > k && ab[rowKBase + (activeMaxCol - k + diagCol)] == 0.0)
                activeMaxCol--;

            for (int i = k + 1; i <= maxRow; i++)
            {
                long rowIBase = (long)i * width;
                double aIk = ab[rowIBase + (k - i + diagCol)];
                if (aIk == 0.0) continue;
                double factor = aIk / pivot;
                ab[rowIBase + (k - i + diagCol)] = 0.0;
                int shiftI = diagCol - i;
                int shiftK = diagCol - k;
                for (int j = k + 1; j <= activeMaxCol; j++)
                {
                    double kv = ab[rowKBase + j + shiftK];
                    if (kv != 0.0)
                        ab[rowIBase + j + shiftI] -= factor * kv;
                }
                rhs[i] -= factor * rhs[k];
            }
        }

        // Back substitution
        var xPerm = new double[n];
        for (int k = n - 1; k >= 0; k--)
        {
            int maxCol = Math.Min(n - 1, k + kl + ku);
            long rowKBase = (long)k * width;
            double sum = rhs[k];
            for (int j = k + 1; j <= maxCol; j++)
                sum -= ab[rowKBase + (j - k + diagCol)] * xPerm[j];

            double diag = ab[rowKBase + diagCol];
            double val = sum / diag;
            if (!double.IsFinite(val)) return null;
            xPerm[k] = val;
        }

        var x = new double[n];
        for (int i = 0; i < n; i++) x[perm[i]] = xPerm[i];
        return x;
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

    private static double[]? SolveDense(int n, IReadOnlyList<SparseEntry> entries, double[] b, double? diagonalDamping)
    {
        try
        {
            var A = Matrix<double>.Build.Dense(n, n);
            for (int k = 0; k < entries.Count; k++)
                A[entries[k].Row, entries[k].Col] += entries[k].Value;

            if (diagonalDamping.HasValue && diagonalDamping.Value > 0)
            {
                double lam = diagonalDamping.Value;
                for (int i = 0; i < n; i++)
                {
                    double d = A[i, i];
                    double sign = d >= 0 ? 1.0 : -1.0;
                    A[i, i] = d + sign * lam * Math.Max(1.0, Math.Abs(d));
                }
            }

            var rhs = Vector<double>.Build.DenseOfArray(b);
            var lu = A.LU();
            var sol = lu.Solve(rhs).ToArray();
            return sol.All(double.IsFinite) ? sol : null;
        }
        catch (Exception caught) when (caught is not OperationCanceledException)
        {
            return null;
        }
    }
}
