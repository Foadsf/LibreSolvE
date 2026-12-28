using System.Globalization;
using LibreSolvE.Core.Session;
using MathNet.Numerics.LinearAlgebra;

namespace LibreSolvE.Core.Analysis;

/// <summary>A least-squares fit of one variable to one or more others.</summary>
public sealed record RegressionResult(string Equation, IReadOnlyList<(string Term, double Value, double Error)> Terms, double Rms, double Bias, double RSquared, double[] Fitted);

/// <summary>EES's Linear Regression, and the Enter/Edit Equation form of its Curve Fit.</summary>
public static class Regression
{
    /// <summary>The forms of the Curve Fit window: the word for <see cref="CurveFitEngine.Fit"/>, and what it looks like.</summary>
    public static readonly IReadOnlyList<(string Word, string Form)> Forms = new[]
    {
        ("linear", "Linear: a0 + a1*x"), ("poly2", "Polynomial 2: a0 + a1*x + a2*x^2"), ("poly3", "Polynomial 3"), ("poly4", "Polynomial 4"), ("poly5", "Polynomial 5"), ("poly6", "Polynomial 6"),
        ("exponential", "Exponential: a0*exp(a1*x)"), ("power", "Power: a0*x^a1"), ("logarithmic", "Logarithmic: a0 + a1*ln(x)")
    };

    public static CurveFitPlotResult Fit(IReadOnlyList<double> xs, IReadOnlyList<double> ys, string form, string xName = "x", string yName = "y")
    {
        var (x, y) = Points(xs, ys);
        var fit = CurveFitEngine.Fit(x, y, form);
        double[] a = fit.Coefficients;
        Func<double, double[], double> model = fit.Model switch
        {
            "exp" or "exponential" => (v, c) => c[0] * Math.Exp(c[1] * v),
            "power" => (v, c) => c[0] * Math.Pow(v, c[1]),
            "log" or "logarithmic" => (v, c) => c[0] + c[1] * Math.Log(v),
            _ => (v, c) => { double sum = 0; for (int k = c.Length - 1; k >= 0; k--) sum = sum * v + c[k]; return sum; }
        };
        Complete(fit, x, y, a, model);
        fit.Equation = fit.Model switch
        {
            "exp" or "exponential" => $"{yName} = {Text(a[0])}*exp({Text(a[1])}*{xName})",
            "power" => $"{yName} = {Text(a[0])}*{xName}^({Text(a[1])})",
            "log" or "logarithmic" => $"{yName} = {Text(a[0])}{Signed(a[1])}*ln({xName})",
            _ => $"{yName} = {Text(a[0])}" + string.Concat(Enumerable.Range(1, a.Length - 1).Select(k => $"{Signed(a[k])}*{xName}" + (k > 1 ? $"^{k}" : "")))
        };
        return fit;
    }

    private static string Text(double v) => v.ToString("G7", CultureInfo.InvariantCulture);
    private static string Signed(double v) => (v < 0 ? " - " : " + ") + Text(Math.Abs(v));

    private static (double[] X, double[] Y) Points(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var both = xs.Zip(ys).Where(p => double.IsFinite(p.First + p.Second)).ToList();
        if (both.Count < 2) throw new InvalidOperationException("A curve fit needs at least two points.");
        return (both.Select(p => p.First).ToArray(), both.Select(p => p.Second).ToArray());
    }

    private static void Complete(CurveFitPlotResult fit, double[] x, double[] y, double[] a, Func<double, double[], double> model)
    {
        int n = x.Length, m = a.Length;
        double[] rest = new double[n];
        for (int i = 0; i < n; i++) rest[i] = y[i] - model(x[i], a);
        double sum = rest.Sum(r => r * r), mean = y.Average(), total = y.Sum(v => (v - mean) * (v - mean));
        (fit.Points, fit.Bias, fit.Rmse, fit.RSquared) = (n, rest.Average(), Math.Sqrt(sum / n), total > 0 ? 1 - sum / total : 1);
        fit.Errors = Enumerable.Repeat(double.NaN, m).ToArray();
        if (n > m) fit.Errors = StandardErrors(Slopes(x, a, model), sum / (n - m));
        if (fit.CurveX.Length > 0) return;
        double low = x.Min(), high = x.Max();
        fit.CurveX = Enumerable.Range(0, 121).Select(i => low + (high - low) * i / 120).ToArray();
        fit.CurveY = fit.CurveX.Select(v => model(v, a)).ToArray();
    }

    private static Matrix<double> Slopes(double[] x, double[] a, Func<double, double[], double> model)
    {
        var slopes = Matrix<double>.Build.Dense(x.Length, a.Length);
        for (int k = 0; k < a.Length; k++)
        {
            double step = 1e-6 * Math.Max(Math.Abs(a[k]), 1e-6);
            double[] up = (double[])a.Clone(), down = (double[])a.Clone();
            (up[k], down[k]) = (a[k] + step, a[k] - step);
            for (int i = 0; i < x.Length; i++) slopes[i, k] = (model(x[i], up) - model(x[i], down)) / (2 * step);
        }
        return slopes;
    }

    /// <summary>The square roots of the diagonal of s²·(JᵀJ)⁻¹, with the columns scaled so that x^6 and 1 can stand together.</summary>
    private static double[] StandardErrors(Matrix<double> slopes, double variance)
    {
        int m = slopes.ColumnCount;
        double[] size = Enumerable.Range(0, m).Select(k => slopes.Column(k).L2Norm()).ToArray();
        if (size.Any(s => !(s > 0) || !double.IsFinite(s))) return Enumerable.Repeat(double.NaN, m).ToArray();
        var scaled = Matrix<double>.Build.Dense(slopes.RowCount, m, (i, k) => slopes[i, k] / size[k]);
        var inverse = scaled.QR().R.SubMatrix(0, m, 0, m).Inverse();
        return Enumerable.Range(0, m).Select(k => Math.Sqrt(variance) * inverse.Row(k).L2Norm() / size[k]).ToArray();
    }

    /// <summary>Guesses as they are typed: <c>a0=1, a2=5 (0..10)</c>, with the limits in brackets.</summary>
    public static IReadOnlyList<(double Guess, double Lower, double Upper)> Guesses(string text, ModelScope scope)
    {
        var all = Enumerable.Repeat((Guess: 1.0, Lower: double.NegativeInfinity, Upper: double.PositiveInfinity), 7).ToArray();
        foreach (string part in text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = System.Text.RegularExpressions.Regex.Match(part, @"^(?i:a)([0-6])\s*=\s*(.+?)\s*(?:\((.*?)\.\.(.*)\))?$");
            if (!m.Success) throw new FormatException($"'{part}' is not a guess. Write a0=1, or a0=1 (0..10) with limits.");
            double Of(int group, double otherwise) => m.Groups[group].Value.Trim() is { Length: > 0 } s ? scope.Number(s) : otherwise;
            var one = (Guess: Of(2, 1), Lower: Of(3, double.NegativeInfinity), Upper: Of(4, double.PositiveInfinity));
            if (!(one.Lower <= one.Guess && one.Guess <= one.Upper)) throw new FormatException($"The guess of a{m.Groups[1].Value} must lie within its limits.");
            all[m.Groups[1].Value[0] - '0'] = one;
        }
        return all;
    }

    /// <summary>
    /// Fits <c>Y = F(X)</c> with the unknowns a0, a1, ... a6 by the method of Levenberg and Marquardt. The equation may
    /// use every function of the language, and variables that have a value in <paramref name="scope"/>.
    /// </summary>
    /// <param name="guesses">Guess and limits of each unknown, in order; those that are left out start at 1.</param>
    public static CurveFitPlotResult FitEquation(IReadOnlyList<double> xs, IReadOnlyList<double> ys, string equation, IReadOnlyList<(double Guess, double Lower, double Upper)> guesses, ModelScope scope, int iterations = 200, double tolerance = 1e-10)
    {
        var (x, y) = Points(xs, ys);
        int equals = equation.IndexOf('=');
        string right = (equals >= 0 ? equation[(equals + 1)..] : equation).Trim();
        if (right.Length == 0) throw new FormatException("Enter an equation such as Y=a0+a1*exp(a2*X).");
        var used = System.Text.RegularExpressions.Regex.Matches(right, @"(?i)(?<![\w.$#])a([0-6])(?![\w$#\[(])").Select(m => m.Groups[1].Value[0] - '0').Distinct().Order().ToArray();
        if (used.Length == 0) throw new FormatException("The equation has none of the unknown coefficients a0, a1, ... a6.");
        if (x.Length < used.Length) throw new InvalidOperationException($"{used.Length} coefficients need at least as many points; there are {x.Length}.");
        var store = scope.Store;
        var kept = used.Select(k => $"a{k}").Append("X").Select(n => (Name: n, Had: store.HasVariable(n), Value: store.HasVariable(n) ? store.GetVariable(n) : 0)).ToList();
        try
        {
            var evaluate = scope.Prepared(right);
            double Model(double v, double[] a)
            {
                store.SetVariable("X", v);
                for (int k = 0; k < used.Length; k++) store.SetVariable($"a{used[k]}", a[k]);
                try { return evaluate(); }
                catch (KeyNotFoundException) { throw; }
                catch (Exception ex) when (ex is ArithmeticException or InvalidOperationException or ArgumentException) { return double.NaN; }
            }
            var of = used.Select(k => k < guesses.Count ? guesses[k] : (Guess: 1.0, Lower: double.NegativeInfinity, Upper: double.PositiveInfinity)).ToArray();
            double[] a = of.Select(g => Math.Clamp(g.Guess, g.Lower, g.Upper)).ToArray();
            double Sum(double[] at) { double s = 0; for (int i = 0; i < x.Length; i++) { double d = y[i] - Model(x[i], at); s += d * d; } return double.IsFinite(s) ? s : double.PositiveInfinity; }
            double sum = Sum(a), damping = 1e-3;
            if (double.IsInfinity(sum)) throw new InvalidOperationException("The equation has no value at some of the points with these guesses.");
            int step = 0, settled = 0;
            for (; step < iterations && settled < 2 && sum > 0; step++)
            {
                var slopes = Slopes(x, a, Model);
                var rest = Vector<double>.Build.Dense(x.Length, i => y[i] - Model(x[i], a));
                var square = slopes.TransposeThisAndMultiply(slopes);
                var toward = slopes.TransposeThisAndMultiply(rest);
                bool better = false;
                while (damping < 1e12)
                {
                    var damped = square.Clone();
                    for (int k = 0; k < a.Length; k++) damped[k, k] += damping * Math.Max(square[k, k], 1e-30);
                    var move = damped.Solve(toward);
                    double[] next = a.Select((v, k) => Math.Clamp(v + move[k], of[k].Lower, of[k].Upper)).ToArray();
                    double reached = next.All(double.IsFinite) ? Sum(next) : double.PositiveInfinity;
                    if (reached <= sum)
                    {
                        settled = sum - reached <= tolerance * sum ? settled + 1 : 0;
                        (a, sum, better, damping) = (next, reached, true, Math.Max(damping / 10, 1e-12));
                        break;
                    }
                    damping *= 10;
                }
                if (!better) break;
            }
            var fit = new CurveFitPlotResult { Model = "equation", Coefficients = a, Iterations = step };
            Complete(fit, x, y, a, Model);
            string filled = System.Text.RegularExpressions.Regex.Replace(right, @"(?i)(?<![\w.$#])a([0-6])(?![\w$#\[(])", m => { double v = a[Array.IndexOf(used, m.Groups[1].Value[0] - '0')]; return v < 0 ? $"({Text(v)})" : Text(v); });
            fit.Equation = (equals >= 0 ? equation[..equals].Trim() : "Y") + " = " + filled;
            return fit;
        }
        finally
        {
            foreach (var (name, had, value) in kept) if (had) store.SetVariable(name, value); else store.RemoveVariable(name);
        }
    }

    /// <summary>Y as a sum of powers of the others and, if asked, their products.</summary>
    /// <param name="order">The highest power, 0..6 for each of the variables.</param>
    public static RegressionResult Linear(DataTable table, string dependent, IReadOnlyList<string> independent, IReadOnlyList<int> order, bool products, int firstRow = 1, int lastRow = 0)
    {
        int At(string name) => table.IndexOf(name) is >= 0 and var i ? i : throw new KeyNotFoundException($"Table '{table.Name}' has no column '{name}'.");
        if (independent.Count == 0) throw new InvalidOperationException("Choose at least one independent variable.");
        if (independent.Contains(dependent, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"{dependent} cannot be on both sides of the equation.");
        int y = At(dependent), last = lastRow > 0 ? Math.Min(lastRow, table.Rows.Count) : table.Rows.Count;
        int[] x = independent.Select(At).ToArray();
        var all = table.Rows.Skip(Math.Max(1, firstRow) - 1).Take(last - Math.Max(1, firstRow) + 1).ToList();
        var rows = all.Where(r => double.IsFinite(r[y].Number) && x.All(c => double.IsFinite(r[c].Number))).ToList();
        var terms = new List<(string Name, Func<DataCell[], double> Value)> { ("1", _ => 1) };
        for (int i = 0; i < x.Length; i++)
            for (int p = 1; p <= order[i]; p++)
            {
                int c = x[i], power = p;
                terms.Add((power == 1 ? independent[i] : $"{independent[i]}^{power}", r => Math.Pow(r[c].Number, power)));
            }
        if (products)
            for (int i = 0; i < x.Length; i++)
                for (int j = i + 1; j < x.Length; j++)
                    for (int p = 1; p <= order[i]; p++)
                        for (int q = 1; q <= order[j]; q++)
                        {
                            var (c, d, n, m) = (x[i], x[j], p, q);
                            string Power(string name, int e) => e == 1 ? name : $"{name}^{e}";
                            terms.Add(($"{Power(independent[i], n)}*{Power(independent[j], m)}", r => Math.Pow(r[c].Number, n) * Math.Pow(r[d].Number, m)));
                        }
        if (rows.Count < terms.Count) throw new InvalidOperationException($"{terms.Count} coefficients need at least as many rows; {rows.Count} rows hold all the variables.");
        var matrix = Matrix<double>.Build.Dense(rows.Count, terms.Count, (i, k) => terms[k].Value(rows[i]));
        var values = Vector<double>.Build.Dense(rows.Count, i => rows[i][y].Number);
        double[] size = Enumerable.Range(0, terms.Count).Select(k => Math.Max(matrix.Column(k).L2Norm(), 1e-300)).ToArray();
        var scaled = Matrix<double>.Build.Dense(rows.Count, terms.Count, (i, k) => matrix[i, k] / size[k]);
        var qr = scaled.QR(MathNet.Numerics.LinearAlgebra.Factorization.QRMethod.Thin);
        for (int k = 0; k < terms.Count; k++)
            if (Math.Abs(qr.R[k, k]) < 1e-11) throw new InvalidOperationException($"The term {terms[k].Name} depends on the others in these rows. Leave it out.");
        var solved = qr.Solve(values);
        double[] a = solved.Select((v, k) => v / size[k]).ToArray();
        var rest = values - matrix * Vector<double>.Build.Dense(a);
        double sum = rest.DotProduct(rest), mean = values.Average(), total = values.Sum(v => (v - mean) * (v - mean));
        double[] errors = rows.Count > terms.Count ? StandardErrors(matrix, sum / (rows.Count - terms.Count)) : Enumerable.Repeat(double.NaN, terms.Count).ToArray();
        string equation = $"{dependent} = {Text(a[0])}" + string.Concat(terms.Skip(1).Select((t, k) => $"{Signed(a[k + 1])}*{t.Name}"));
        double[] fitted = all.Select(r => terms.Select((t, k) => a[k] * t.Value(r)).Sum()).ToArray();
        return new RegressionResult(equation, terms.Select((t, k) => (t.Name, a[k], errors[k])).ToList(), Math.Sqrt(sum / rows.Count), rest.Average(), total > 0 ? 1 - sum / total : 1, fitted);
    }

    /// <summary>What the Stats button shows.</summary>
    public static string Statistics(IEnumerable<(string Term, double Value, double Error)> terms, double rms, double bias, double rSquared)
    {
        var text = new System.Text.StringBuilder();
        foreach (var (term, value, error) in terms) text.Append($"{term,-14} {Text(value),14}   ± {(double.IsNaN(error) ? "-" : error.ToString("G4", CultureInfo.InvariantCulture))}\n");
        return text.Append($"rms {Text(rms)}   bias {bias.ToString("G4", CultureInfo.InvariantCulture)}   R² {(rSquared * 100).ToString("F3", CultureInfo.InvariantCulture)}%").ToString();
    }

    public static string Statistics(CurveFitPlotResult fit) => Statistics(fit.Coefficients.Select((v, k) => ($"a{k}", v, k < fit.Errors.Length ? fit.Errors[k] : double.NaN)), fit.Rmse, fit.Bias, fit.RSquared);
}
