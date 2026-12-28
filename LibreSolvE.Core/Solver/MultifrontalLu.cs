using System.Numerics;

namespace LibreSolvE.Core.Solver;

/// <summary>
/// Direct solver for large sparse matrices without a narrow band, such as those of partial differential equations in
/// two and three dimensions. The unknowns are eliminated in an order that keeps the factors sparse (minimum degree);
/// each step works on a small dense matrix, a front (Duff and Reid, ACM TOMS 9, 1983).
///
/// Rows are exchanged inside a front. An unknown without a pivot that is large enough there is left to the next front.
/// Every solution is corrected with the residual of the original matrix; one that cannot be made accurate is refused.
/// </summary>
internal sealed class MultifrontalLu
{
    /// <summary>What depends on the places of the nonzeros and hardly on their values; matrices of the same structure can share it.</summary>
    internal sealed class Plan
    {
        internal int N;
        internal int[] RowOfColumn = Array.Empty<int>();
        /// <summary>For every front: its pivots, then the unknowns that it changes.</summary>
        internal int[][] Unknowns = Array.Empty<int[]>();
        internal int[] PivotCounts = Array.Empty<int>();
        internal int[][] Children = Array.Empty<int[]>();
        internal int[] FrontOf = Array.Empty<int>();
        /// <summary>Multiplications for one factorization.</summary>
        public double Work { get; internal set; }
        public long Size { get; internal set; }
    }

    private const int Panel = 32;

    private readonly Plan _plan;
    private readonly int _n;
    private readonly int[] _rowStart, _column;
    private readonly double[] _value, _rowScale, _columnScale;
    private readonly double[][] _upper, _lower;     // of every front: its pivot rows; the columns under them
    private readonly int[][] _rows, _columns;       // of every front, in the order of elimination
    private readonly int[] _eliminated;             // how many pivots every front has
    private bool _replaced;

    private MultifrontalLu(Plan plan, int[] rowStart, int[] column, double[] value, double[] rowScale, double[] columnScale)
    {
        (_plan, _n, _rowStart, _column, _value, _rowScale, _columnScale) = (plan, plan.N, rowStart, column, value, rowScale, columnScale);
        int fronts = plan.Unknowns.Length;
        (_upper, _lower, _rows, _columns, _eliminated) = (new double[fronts][], new double[fronts][], new int[fronts][], new int[fronts][], new int[fronts]);
    }

    // ------------------------------------------------------------------ analysis

    /// <summary>Null when the matrix is singular whatever the values of its nonzeros are.</summary>
    public static Plan? Analyse(int n, IReadOnlyList<SparseLinearSolver.SparseEntry> entries)
    {
        var (start, column, value) = Compress(n, entries);
        var (rowScale, columnScale) = Scales(n, start, column, value);
        int[]? rowOfColumn = Match(n, start, column, value, rowScale, columnScale);
        if (rowOfColumn == null) return null;

        // The pattern of A + Aᵀ after the matched entries were put on the diagonal
        var columnOfRow = new int[n];
        for (int c = 0; c < n; c++) columnOfRow[rowOfColumn[c]] = c;
        var neighbours = new List<int>[n];
        for (int i = 0; i < n; i++) neighbours[i] = new List<int>();
        for (int r = 0; r < n; r++)
            for (int k = start[r]; k < start[r + 1]; k++)
            {
                int i = columnOfRow[r], j = column[k];
                if (i == j) continue;
                neighbours[i].Add(j);
                neighbours[j].Add(i);
            }
        var plan = new Plan { N = n, RowOfColumn = rowOfColumn };
        Order(plan, neighbours);
        return plan;
    }

    private static (int[] Start, int[] Column, double[] Value) Compress(int n, IReadOnlyList<SparseLinearSolver.SparseEntry> entries)
    {
        var start = new int[n + 1];
        for (int k = 0; k < entries.Count; k++) start[entries[k].Row + 1]++;
        for (int r = 0; r < n; r++) start[r + 1] += start[r];
        var at = (int[])start.Clone();
        var column = new int[entries.Count];
        var value = new double[entries.Count];
        for (int k = 0; k < entries.Count; k++)
        {
            int to = at[entries[k].Row]++;
            (column[to], value[to]) = (entries[k].Col, entries[k].Value);
        }
        return (start, column, value);
    }

    /// <summary>Factors that bring the largest number of every row and column near 1. Powers of two, so that scaling does not round.</summary>
    private static (double[] Row, double[] Column) Scales(int n, int[] start, int[] column, double[] value)
    {
        static double Inverse(double largest) => largest > 0 && double.IsFinite(largest) ? Math.Pow(2, -Math.Round(Math.Log2(largest))) : 1;
        double[] row = new double[n], col = new double[n];
        for (int r = 0; r < n; r++)
        {
            double largest = 0;
            for (int k = start[r]; k < start[r + 1]; k++) largest = Math.Max(largest, Math.Abs(value[k]));
            row[r] = Inverse(largest);
            for (int k = start[r]; k < start[r + 1]; k++) col[column[k]] = Math.Max(col[column[k]], Math.Abs(value[k]) * row[r]);
        }
        for (int c = 0; c < n; c++) col[c] = Inverse(col[c]);
        return (row, col);
    }

    /// <summary>Gives every column a row of its own in which it has a nonzero, a large one where possible.</summary>
    private static int[]? Match(int n, int[] start, int[] column, double[] value, double[] rowScale, double[] columnScale)
    {
        int[] rowOfColumn = new int[n], columnOfRow = new int[n], seen = new int[n], next = new int[n], path = new int[n];
        Array.Fill(rowOfColumn, -1);
        Array.Fill(columnOfRow, -1);
        Array.Fill(seen, -1);
        int matched = 0, round = 0;
        foreach (double least in new[] { 0.3, 0.01, 1e-5, 0 })
        {
            bool Usable(int r, int k) => Math.Abs(value[k]) * rowScale[r] * columnScale[column[k]] is var v && v > 0 && v >= least;
            for (int first = 0; first < n && matched < n; first++)
            {
                if (columnOfRow[first] >= 0) continue;
                // Follow a chain of rows that can move to another column, until a free column is found.
                round++;
                int depth = 0;
                path[0] = first;
                next[first] = start[first];
                bool found = false;
                while (depth >= 0 && !found)
                {
                    int r = path[depth];
                    bool deeper = false;
                    if (next[r] == start[r])
                        for (int k = start[r]; k < start[r + 1]; k++)
                            if (rowOfColumn[column[k]] < 0 && Usable(r, k))
                            {
                                int c = column[k];
                                for (int d = depth; d >= 0; d--)
                                {
                                    int before = columnOfRow[path[d]];
                                    (rowOfColumn[c], columnOfRow[path[d]]) = (path[d], c);
                                    c = before;
                                }
                                found = true;
                                break;
                            }
                    while (!found && next[r] < start[r + 1])
                    {
                        int k = next[r]++, c = column[k];
                        if (seen[c] == round || !Usable(r, k)) continue;
                        seen[c] = round;
                        int other = rowOfColumn[c];
                        if (other < 0) continue;
                        path[++depth] = other;
                        next[other] = start[other];
                        deeper = true;
                        break;
                    }
                    if (!found && !deeper) depth--;
                }
                if (found) matched++;
            }
        }
        return matched == n ? rowOfColumn : null;
    }

    /// <summary>
    /// Minimum degree on the quotient graph: an eliminated unknown becomes an element, which stands for the clique of the
    /// unknowns that it connected. Degrees are the upper bounds of Amestoy, Davis and Duff (SIAM J. Matrix Anal. 17, 1996).
    /// </summary>
    private static void Order(Plan plan, List<int>[] variables)
    {
        int n = plan.N;
        var elements = new List<int>[n];
        var members = new int[n][]; // of an element, when it was made
        int[] degree = new int[n], outside = new int[n], stampOfOutside = new int[n], mark = new int[n], parent = new int[n];
        int[] head = new int[n], after = new int[n], before = new int[n];
        var eliminated = new bool[n];
        Array.Fill(mark, -1); Array.Fill(stampOfOutside, -1); Array.Fill(parent, -1); Array.Fill(head, -1);

        void Insert(int i)
        {
            int d = degree[i];
            (before[i], after[i]) = (-1, head[d]);
            if (head[d] >= 0) before[head[d]] = i;
            head[d] = i;
        }
        void Remove(int i)
        {
            if (before[i] >= 0) after[before[i]] = after[i]; else head[degree[i]] = after[i];
            if (after[i] >= 0) before[after[i]] = before[i];
        }

        for (int i = 0; i < n; i++)
        {
            elements[i] = new List<int>();
            var distinct = new List<int>(variables[i].Count);
            foreach (int j in variables[i]) if (mark[j] != i) { mark[j] = i; distinct.Add(j); }
            variables[i] = distinct;
            degree[i] = distinct.Count;
        }
        Array.Fill(mark, -1);
        for (int i = n - 1; i >= 0; i--) Insert(i);

        var order = new int[n];
        int least = 0;
        for (int step = 0; step < n; step++)
        {
            while (head[least] < 0) least++;
            int p = head[least];
            Remove(p);
            order[step] = p;
            eliminated[p] = true;

            var reached = new List<int>();
            mark[p] = step;
            foreach (int j in variables[p]) if (!eliminated[j] && mark[j] != step) { mark[j] = step; reached.Add(j); }
            foreach (int e in elements[p])
            {
                foreach (int j in members[e]) if (!eliminated[j] && mark[j] != step) { mark[j] = step; reached.Add(j); }
                parent[e] = p; // absorbed
            }
            members[p] = reached.ToArray();
            variables[p] = elements[p] = null!;

            // How many unknowns of every other element lie outside the new one. None of them is eliminated: that absorbs the element.
            foreach (int i in reached)
            {
                elements[i].RemoveAll(e => parent[e] >= 0);
                foreach (int e in elements[i])
                {
                    if (stampOfOutside[e] != step) { stampOfOutside[e] = step; outside[e] = members[e].Length; }
                    outside[e]--;
                }
            }
            foreach (int i in reached)
            {
                Remove(i);
                variables[i].RemoveAll(j => mark[j] == step || eliminated[j]);
                long d = variables[i].Count + reached.Count - 1;
                foreach (int e in elements[i]) d += outside[e];
                elements[i].RemoveAll(e =>
                {
                    if (outside[e] != 0) return false;
                    if (parent[e] < 0) parent[e] = p; // it lies entirely inside the new one
                    return true;
                });
                elements[i].Add(p);
                degree[i] = (int)Math.Min(d, Math.Min(n - step - 2, (long)degree[i] + reached.Count - 1));
                degree[i] = Math.Max(degree[i], 0);
                Insert(i);
                least = Math.Min(least, degree[i]);
            }
        }

        Gather(plan, order, members, parent);
    }

    /// <summary>Joins an unknown to the front of its child when they have (nearly) the same unknowns, so that the fronts become larger and fewer.</summary>
    private static void Gather(Plan plan, int[] order, int[][] members, int[] parent)
    {
        int n = plan.N;
        var step = new int[n];
        for (int k = 0; k < n; k++) step[order[k]] = k;
        // Exact parents: the first unknown to be eliminated after e among its members
        for (int e = 0; e < n; e++)
        {
            int first = -1;
            foreach (int j in members[e]) if (first < 0 || step[j] < step[first]) first = j;
            parent[e] = first;
        }
        var pivots = new List<int>?[n]; // by the last pivot of the front
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new List<int>();
        foreach (int p in order)
        {
            var mine = new List<int> { p };
            int largest = -1;
            foreach (int c in children[p]) if (largest < 0 || members[c].Length > members[largest].Length) largest = c;
            if (largest >= 0)
            {
                int added = members[p].Length + 1 - members[largest].Length; // zeros that are stored in every row of the child
                int size = pivots[largest]!.Count;
                if (added == 0 || (added <= 4 && size <= 16) || (long)added * size < 24)
                {
                    pivots[largest]!.Add(p);
                    mine = pivots[largest]!;
                    pivots[largest] = null;
                    children[p].Remove(largest);
                    children[p].AddRange(children[largest]);
                }
            }
            pivots[p] = mine;
            if (parent[p] >= 0) children[parent[p]].Add(p);
        }

        var last = order.Where(p => pivots[p] != null).ToArray();
        var number = new int[n];
        for (int f = 0; f < last.Length; f++) number[last[f]] = f;
        plan.Unknowns = new int[last.Length][];
        plan.PivotCounts = new int[last.Length];
        plan.Children = new int[last.Length][];
        plan.FrontOf = new int[n];
        for (int f = 0; f < last.Length; f++)
        {
            List<int> mine = pivots[last[f]]!;
            plan.PivotCounts[f] = mine.Count;
            plan.Unknowns[f] = mine.Concat(members[last[f]]).ToArray();
            plan.Children[f] = children[last[f]].Select(c => number[c]).ToArray();
            foreach (int i in mine) plan.FrontOf[i] = f;
            double m = plan.Unknowns[f].Length, rest = m - mine.Count;
            plan.Work += (m * m * m - rest * rest * rest) / 3;
            plan.Size += (long)(m * m - rest * rest);
        }
    }

    // ------------------------------------------------------------------ factorization

    /// <summary>Null when a number is not finite, or when the matrix has nonzeros in places that the plan does not know.</summary>
    public static MultifrontalLu? Factor(Plan plan, IReadOnlyList<SparseLinearSolver.SparseEntry> entries)
    {
        int n = plan.N;
        var (start, column, value) = Compress(n, entries);
        foreach (double v in value) if (!double.IsFinite(v)) return null;
        var (rowScale, columnScale) = Scales(n, start, column, value);
        var lu = new MultifrontalLu(plan, start, column, value, rowScale, columnScale);

        // An entry belongs to the front that eliminates its row or its column first.
        var columnOfRow = new int[n];
        for (int c = 0; c < n; c++) columnOfRow[plan.RowOfColumn[c]] = c;
        var entriesOf = new List<(int Row, int Column, double Value)>[plan.Unknowns.Length];
        for (int f = 0; f < entriesOf.Length; f++) entriesOf[f] = new List<(int, int, double)>();
        for (int r = 0; r < n; r++)
            for (int k = start[r]; k < start[r + 1]; k++)
            {
                int i = columnOfRow[r], j = column[k];
                entriesOf[Math.Min(plan.FrontOf[i], plan.FrontOf[j])].Add((i, j, value[k] * rowScale[r] * columnScale[j]));
            }

        var updates = new double[]?[plan.Unknowns.Length];
        int[] rowPlace = new int[n], columnPlace = new int[n], left = new int[plan.Unknowns.Length];
        for (int f = 0; f < plan.Unknowns.Length; f++)
        {
            // Pivots of this front, those that its children left, and the unknowns that are only changed
            int[] own = plan.Unknowns[f], rows = own, columns = own;
            int pivots = plan.PivotCounts[f];
            foreach (int child in plan.Children[f])
            {
                if (left[child] == 0) continue;
                rows = Insert(rows, pivots, lu._rows[child].AsSpan(lu._eliminated[child], left[child]));
                columns = Insert(columns, pivots, lu._columns[child].AsSpan(lu._eliminated[child], left[child]));
                pivots += left[child];
            }
            if (rows == own) (rows, columns) = ((int[])own.Clone(), (int[])own.Clone());
            int m = rows.Length;
            for (int i = 0; i < m; i++) (rowPlace[rows[i]], columnPlace[columns[i]]) = (i, i);

            if ((long)m * m > Array.MaxLength) return null;
            var front = new double[m * m];
            foreach (var (i, j, v) in entriesOf[f])
            {
                int r = rowPlace[i], c = columnPlace[j];
                if (r >= m || c >= m || rows[r] != i || columns[c] != j) return null;
                front[r * m + c] += v;
            }
            foreach (int child in plan.Children[f])
            {
                int[] theirRows = lu._rows[child], theirColumns = lu._columns[child];
                int skip = lu._eliminated[child], size = theirRows.Length - skip;
                double[] update = updates[child]!;
                updates[child] = null;
                for (int i = 0; i < size; i++)
                {
                    int row = rowPlace[theirRows[skip + i]] * m, from = i * size;
                    for (int j = 0; j < size; j++) front[row + columnPlace[theirColumns[skip + j]]] += update[from + j];
                }
            }
            bool last = pivots == m;
            int done = Eliminate(front, m, pivots, rows, columns, last, ref lu._replaced), rest = m - done;
            (lu._rows[f], lu._columns[f], lu._eliminated[f]) = (rows, columns, done);
            left[f] = pivots - done;

            lu._upper[f] = front.AsSpan(0, done * m).ToArray();
            var lower = new double[rest * done];
            var remaining = new double[rest * rest];
            for (int i = 0; i < rest; i++)
            {
                front.AsSpan((done + i) * m, done).CopyTo(lower.AsSpan(i * done));
                front.AsSpan((done + i) * m + done, rest).CopyTo(remaining.AsSpan(i * rest));
            }
            lu._lower[f] = lower;
            updates[f] = remaining;
        }
        return lu;
    }

    private static int[] Insert(int[] list, int at, ReadOnlySpan<int> items)
    {
        var longer = new int[list.Length + items.Length];
        list.AsSpan(0, at).CopyTo(longer);
        items.CopyTo(longer.AsSpan(at));
        list.AsSpan(at).CopyTo(longer.AsSpan(at + items.Length));
        return longer;
    }

    private const double GoodPivot = 0.02, Nothing = 1e-14;

    /// <summary>
    /// LU of the first <paramref name="pivots"/> columns, in place, a panel at a time. A pivot has to be at least a fiftieth of the largest
    /// number in its column. Columns without one are put behind the others. Returns how many were eliminated: all of them in the last front.
    /// </summary>
    private static int Eliminate(double[] a, int m, int pivots, int[] rows, int[] columns, bool last, ref bool replaced)
    {
        void SwapColumns(int one, int other)
        {
            if (one == other) return;
            for (int i = 0; i < m; i++) (a[i * m + one], a[i * m + other]) = (a[i * m + other], a[i * m + one]);
            (columns[one], columns[other]) = (columns[other], columns[one]);
        }

        int done = 0, doneBefore = -1, candidates = pivots;
        while (true)
        {
            if (done == candidates)
            {
                if (candidates == pivots || done == doneBefore) return done;
                (doneBefore, candidates) = (done, pivots); // the others changed since they were refused
            }
            int from = done, to = Math.Min(candidates, from + Panel), untried = to;
            while (done < untried)
            {
                int k = done, best = k;
                double inside = 0, whole = 0;
                for (int i = k; i < m; i++)
                {
                    double v = Math.Abs(a[i * m + k]);
                    if (i < pivots && v > inside) (inside, best) = (v, i);
                    if (v > whole) whole = v;
                }
                bool nothing = whole < Nothing;
                if (!last && (nothing || inside < GoodPivot * whole))
                {
                    SwapColumns(k, --untried);
                    continue;
                }
                // The entry on the diagonal will do when it is not much smaller: the order was chosen for it.
                if (Math.Abs(a[k * m + k]) >= 0.1 * inside && Math.Abs(a[k * m + k]) >= GoodPivot * whole) best = k;
                if (best != k)
                {
                    Span<double> one = a.AsSpan(k * m, m), other = a.AsSpan(best * m, m);
                    for (int j = 0; j < m; j++) (one[j], other[j]) = (other[j], one[j]);
                    (rows[k], rows[best]) = (rows[best], rows[k]);
                }
                ref double pivot = ref a[k * m + k];
                if (nothing) (pivot, replaced) = (pivot < 0 ? -1e-11 : 1e-11, true);
                double inverse = 1 / pivot;
                ReadOnlySpan<double> top = a.AsSpan(k * m + k + 1, to - k - 1);
                for (int i = k + 1; i < m; i++)
                {
                    int row = i * m;
                    if (a[row + k] == 0) continue;
                    double factor = a[row + k] *= inverse;
                    for (int j = 0; j < top.Length; j++) a[row + k + 1 + j] -= factor * top[j];
                }
                done++;
            }

            if (to < m && done > from)
            {
                for (int k = from; k < done; k++)
                    for (int i = k + 1; i < done; i++)
                        if (a[i * m + k] != 0) SparseLinearSolver.SubtractScaled(a.AsSpan(i * m + to, m - to), a.AsSpan(k * m + to, m - to), a[i * m + k]);
                int below = done;
                if ((double)(m - to) * (m - below) * (below - from) > 2e6)
                    Parallel.For(0, (m - below + 15) / 16, block => { for (int i = below + block * 16; i < Math.Min(m, below + block * 16 + 16); i++) Update(a, m, i, from, below, to); });
                else
                    for (int i = below; i < m; i++) Update(a, m, i, from, below, to);
            }
            for (int refused = to - 1; refused >= done; refused--) SwapColumns(refused, --candidates);
        }
    }

    /// <summary>Row i minus its factors times the rows of the panel, four at a time.</summary>
    private static void Update(double[] a, int m, int i, int from, int to, int start)
    {
        int length = m - start, width = Vector<double>.Count, k = from;
        Span<double> row = a.AsSpan(i * m + start, length);
        for (; k + 4 <= to; k += 4)
        {
            double f0 = a[i * m + k], f1 = a[i * m + k + 1], f2 = a[i * m + k + 2], f3 = a[i * m + k + 3];
            if (f0 == 0 && f1 == 0 && f2 == 0 && f3 == 0) continue;
            ReadOnlySpan<double> u0 = a.AsSpan(k * m + start, length), u1 = a.AsSpan((k + 1) * m + start, length), u2 = a.AsSpan((k + 2) * m + start, length), u3 = a.AsSpan((k + 3) * m + start, length);
            Vector<double> v0 = new(f0), v1 = new(f1), v2 = new(f2), v3 = new(f3);
            int j = 0;
            for (; j <= length - width; j += width)
            {
                var sum = new Vector<double>(row.Slice(j, width)) - v0 * new Vector<double>(u0.Slice(j, width)) - v1 * new Vector<double>(u1.Slice(j, width))
                    - v2 * new Vector<double>(u2.Slice(j, width)) - v3 * new Vector<double>(u3.Slice(j, width));
                sum.CopyTo(row.Slice(j, width));
            }
            for (; j < length; j++) row[j] -= f0 * u0[j] + f1 * u1[j] + f2 * u2[j] + f3 * u3[j];
        }
        for (; k < to; k++) if (a[i * m + k] != 0) SparseLinearSolver.SubtractScaled(row, a.AsSpan(k * m + start, length), a[i * m + k]);
    }

    // ------------------------------------------------------------------ solution

    /// <summary>Solves for a known vector, to see whether too many pivots had to be replaced.</summary>
    public bool IsAccurate
    {
        get
        {
            if (!_replaced) return true;
            var ones = new double[_n];
            for (int r = 0; r < _n; r++)
                for (int k = _rowStart[r]; k < _rowStart[r + 1]; k++) ones[r] += _value[k];
            return Solve(ones) is { } x && x.All(v => Math.Abs(v - 1) < 1e-3);
        }
    }

    /// <summary>Null when no accurate solution was found; the matrix is then singular or nearly so.</summary>
    public double[]? Solve(double[] b)
    {
        double[] x = Substitute(b);
        double before = double.PositiveInfinity;
        for (int round = 0; ; round++)
        {
            var residual = new double[_n];
            double worst = 0, largest = 0;
            for (int c = 0; c < _n; c++) largest = Math.Max(largest, Math.Abs(x[c] / _columnScale[c]));
            for (int r = 0; r < _n; r++)
            {
                double sum = b[r], size = Math.Abs(b[r]);
                for (int k = _rowStart[r]; k < _rowStart[r + 1]; k++)
                {
                    double term = _value[k] * x[_column[k]];
                    sum -= term;
                    size += Math.Abs(term);
                }
                residual[r] = sum;
                if (!double.IsFinite(sum)) return null;
                // Where the solution is practically zero, a row has nothing but rounding errors: compare with the largest unknown
                // (Arioli, Demmel and Duff, SIAM J. Matrix Anal. 10, 1989). The largest number of a scaled row is about 1.
                double whole = largest / _rowScale[r];
                if (size < 1e-9 * whole) size += whole;
                if (size > 0) worst = Math.Max(worst, Math.Abs(sum) / size);
            }
            if (worst < 1e-12 || round == 8 || worst > 0.5 * before) return Math.Min(worst, before) < 1e-8 ? x : null;
            before = worst;
            double[] correction = Substitute(residual);
            for (int i = 0; i < _n; i++) x[i] += correction[i];
        }
    }

    private double[] Substitute(double[] b)
    {
        var y = new double[_n];
        for (int c = 0; c < _n; c++) y[c] = b[_plan.RowOfColumn[c]] * _rowScale[_plan.RowOfColumn[c]];
        for (int f = 0; f < _upper.Length; f++)
        {
            int[] rows = _rows[f];
            int m = rows.Length, done = _eliminated[f];
            double[] upper = _upper[f], lower = _lower[f];
            for (int k = 0; k < done; k++)
            {
                double v = y[rows[k]];
                if (v == 0) continue;
                for (int i = k + 1; i < done; i++) y[rows[i]] -= upper[i * m + k] * v;
                for (int i = done; i < m; i++) y[rows[i]] -= lower[(i - done) * done + k] * v;
            }
        }
        var x = new double[_n];
        for (int f = _upper.Length - 1; f >= 0; f--)
        {
            int[] rows = _rows[f], columns = _columns[f];
            int m = rows.Length;
            double[] upper = _upper[f];
            for (int k = _eliminated[f] - 1; k >= 0; k--)
            {
                double sum = y[rows[k]];
                for (int j = k + 1; j < m; j++) sum -= upper[k * m + j] * x[columns[j]];
                x[columns[k]] = sum / upper[k * m + k];
            }
        }
        for (int c = 0; c < _n; c++) x[c] *= _columnScale[c];
        return x;
    }
}
