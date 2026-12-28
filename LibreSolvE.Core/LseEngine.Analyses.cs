using System.Globalization;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;

namespace LibreSolvE.Core;

/// <summary>Analyses that solve a model many times: sweeps, contours, Min/Max and uncertainty propagation.</summary>
public static partial class LseEngine
{
    /// <summary>
    /// The model without the equations that set <paramref name="freed"/>, to be solved for given values of those variables.
    /// Everything else (unit system, guesses, lookup tables, Diagram inputs) is as in an ordinary solve with <paramref name="options"/>.
    /// </summary>
    internal static PreparedLseModel PrepareFreeing(string source, IReadOnlyCollection<string> freed, LseRunOptions? options, Action<EesPreprocessContext> situation)
    {
        var opts = options?.Clone() ?? new LseRunOptions();
        var context = new EesPreprocessContext { BaseDirectory = opts.BaseDirectory, InitialUnitSystem = opts.InitialUnitSystem };
        context.InDiagramWindow = options?.PreprocessContext?.InDiagramWindow ?? false;
        if (options?.PreprocessContext != null)
            foreach (var (name, text) in options.PreprocessContext.StringVariables) context.StringVariables[name] = text;
        situation(context);
        opts.PreprocessContext = context;
        foreach (string name in freed)
            if (!System.Text.RegularExpressions.Regex.IsMatch(source, @"(?<![A-Za-z0-9_#$])" + System.Text.RegularExpressions.Regex.Escape(name.Split('[')[0]) + @"(?![A-Za-z0-9_#$])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidOperationException($"The equations have no variable {name}.");
        var model = Prepare(source, opts);
        model.Texts = context.StringVariables;
        var names = freed.Select(n => n.Replace(" ", "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        model.ExecAst.Statements.RemoveAll(s => s is EquationNode { LeftHandSide: VariableNode or ArrayAccessNode } e && names.Contains(e.LeftHandSide.ToString()!.Replace(" ", "")));
        return model;
    }

    private static Dictionary<string, double> With(LseRunOptions? options, params (string Name, double Value)[] values)
    {
        var all = new Dictionary<string, double>(options?.Overrides ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values) all[name] = value;
        return all;
    }

    private static double[] Spread(ParametricSweepSpec s)
    {
        int n = Math.Max(1, s.Steps);
        bool log = s.IsLogSpaced && s.Start > 0 && s.End > 0;
        return Enumerable.Range(0, n).Select(i => i == 0 ? s.Start : i == n - 1 ? s.End
            : log ? s.Start * Math.Pow(s.End / s.Start, (double)i / (n - 1)) : s.Start + (s.End - s.Start) * i / (n - 1)).ToArray();
    }

    public static ParametricTableResult RunParametricSweep(string sourceText, ParametricSweepSpec sweep, LseRunOptions? baseOptions = null)
        => Sweep(sourceText, sweep.Variable, new[] { sweep.Variable }, Spread(sweep).Select(v => new[] { v }).ToList(), baseOptions);

    /// <summary>All combinations of two variables, the outer one changing slowest.</summary>
    public static ParametricTableResult RunParametricSweep2D(string sourceText, ParametricSweepSpec outerSweep, ParametricSweepSpec innerSweep, LseRunOptions? baseOptions = null)
        => Sweep(sourceText, $"{outerSweep.Variable} x {innerSweep.Variable}", new[] { outerSweep.Variable, innerSweep.Variable },
            Spread(outerSweep).SelectMany(o => Spread(innerSweep).Select(i => new[] { o, i })).ToList(), baseOptions);

    private static ParametricTableResult Sweep(string sourceText, string title, string[] variables, List<double[]> runs, LseRunOptions? baseOptions)
    {
        var prepared = PrepareFreeing(sourceText, variables, baseOptions, c => c.InParametricTable = true);
        var results = new LseExecutionResult[runs.Count];
        LseExecutionResult SolveRun(int r, LseExecutionResult? neighbour)
        {
            var settings = prepared.BaseSettings.Clone();
            if (neighbour?.Store != null)
                foreach (string v in neighbour.Store.GetAllVariableNames()) settings.SetGuessValue(v, neighbour.Store.GetVariable(v));
            return RunPrepared(prepared, With(baseOptions, variables.Zip(runs[r]).ToArray()), settings);
        }
        Parallel.For(0, runs.Count, r => results[r] = SolveRun(r, null));
        // A run that fails from the model's guesses gets a second try from its nearest solved neighbour.
        for (int r = 1; r < runs.Count; r++)
            if (!results[r].Succeeded && results[r - 1].Succeeded) results[r] = SolveRun(r, results[r - 1]);
        for (int r = runs.Count - 2; r >= 0; r--)
            if (!results[r].Succeeded && results[r + 1].Succeeded) results[r] = SolveRun(r, results[r + 1]);

        var table = new ParametricTableResult { SweepVariable = title, Notes = results[0].Notes };
        table.Columns.AddRange(variables);
        for (int r = 0; r < runs.Count; r++)
        {
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (int v = 0; v < variables.Length; v++) row[variables[v]] = runs[r][v];
            if (results[r] is { Succeeded: true, Store: not null } run)
            {
                table.ConvergedRuns++;
                foreach (string name in run.Store.GetAllVariableNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    row[name] = run.Store.GetVariable(name);
                    if (!table.Columns.Contains(name, StringComparer.OrdinalIgnoreCase)) table.Columns.Add(name);
                }
            }
            else table.Failures[r] = results[r].FailureMessage ?? "Did not solve.";
            table.Rows.Add(row);
        }
        return table;
    }

    public static ContourGridResult RunContourGrid(
        string sourceText,
        string xVar, double xMin, double xMax,
        string yVar, double yMin, double yMax,
        string zVar, int nX = 12, int nY = 12,
        LseRunOptions? baseOptions = null)
    {
        int nx = Math.Clamp(nX, 3, 50), ny = Math.Clamp(nY, 3, 50);
        double[] xs = Spread(new(xVar, xMin, xMax, nx)), ys = Spread(new(yVar, yMin, yMax, ny));
        var prepared = PrepareFreeing(sourceText, new[] { xVar, yVar }, baseOptions, c => c.InParametricTable = true);
        var z = new double[ny, nx];
        int converged = 0;
        Parallel.For(0, nx * ny, cell =>
        {
            int iy = cell / nx, ix = cell % nx;
            var run = RunPrepared(prepared, With(baseOptions, (xVar, xs[ix]), (yVar, ys[iy])));
            bool ok = run.Succeeded && run.Store!.HasVariable(zVar);
            z[iy, ix] = ok ? run.Store!.GetVariable(zVar) : double.NaN;
            if (ok) Interlocked.Increment(ref converged);
        });
        return new ContourGridResult(xVar, yVar, zVar, xs, ys, z, converged, nx * ny);
    }

    public static UncertaintyResult RunUncertaintyAnalysis(string sourceText, string targetVariable, IReadOnlyDictionary<string, double> inputUncertainties, LseRunOptions? baseOptions = null)
        => RunUncertaintyAnalysis(sourceText, new[] { targetVariable }, inputUncertainties.Select(u => new InputUncertainty(u.Key, u.Value)).ToList(), baseOptions)[0];

    /// <summary>
    /// Propagates independent input uncertainties to each target (NIST TN 1297): U_y^2 = sum of (dy/dx * U_x)^2,
    /// with central differences over 1 % of each uncertainty.
    /// </summary>
    public static IReadOnlyList<UncertaintyResult> RunUncertaintyAnalysis(string sourceText, IReadOnlyList<string> targets, IReadOnlyList<InputUncertainty> inputs, LseRunOptions? baseOptions = null)
        => PropagateUncertainty(sourceText, targets, inputs, baseOptions).Results;

    [System.Text.RegularExpressions.GeneratedRegex(@"\bUncertaintyOf\s*\(\s*([A-Za-z][\w#]*(?:\[[^\]]*\])?)\s*\)|\bUncert\.(?:ParDif|Percent)\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex UncertaintyFunction();

    /// <summary>The uncertainties, and the solution, in which UncertaintyOf, Uncert.ParDif and Uncert.Percent have their values.</summary>
    internal static (IReadOnlyList<UncertaintyResult> Results, LseExecutionResult Solution) PropagateUncertainty(string sourceText, IReadOnlyList<string> targets, IReadOnlyList<InputUncertainty> inputs, LseRunOptions? baseOptions)
    {
        var pending = Array.Empty<UncertaintyResult>();
        int asked = targets.Count;
        if (targets.Count == 0 || inputs.Count == 0) throw new ArgumentException("Uncertainty propagation needs at least one calculated variable and one uncertain input.");
        var names = inputs.Select(i => i.Variable).ToList();
        var nominal = RunPrepared(PrepareFreeing(sourceText, Array.Empty<string>(), baseOptions, c => c.InUncertainty = true), With(baseOptions), null, null, false, null, pending);
        if (!nominal.Succeeded) throw new InvalidOperationException($"The model does not solve at its nominal inputs: {nominal.FailureMessage}");
        foreach (string name in names.Concat(targets))
            if (!nominal.Store!.HasVariable(name)) throw new InvalidOperationException($"The equations have no variable {name}.");

        // UncertaintyOf(X) in the equations: X is analysed too, also when nobody asked for it.
        var functions = UncertaintyFunction().Matches(sourceText);
        targets = targets.Concat(functions.Select(m => m.Groups[1].Value.Replace(" ", "")).Where(n => n.Length > 0 && nominal.Store!.HasVariable(n)))
            .Where((n, i) => i < asked || !names.Contains(n, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var model = PrepareFreeing(sourceText, names, baseOptions, c => c.InUncertainty = true);
        var at = names.Select(nominal.Store!.GetVariable).ToArray();
        var size = inputs.Select((u, i) => Math.Abs(u.IsRelative ? u.Value * at[i] : u.Value)).ToArray();
        var runs = new LseExecutionResult?[2 * names.Count];
        var steps = new double[runs.Length];
        Parallel.For(0, runs.Length, k =>
        {
            int input = k / 2;
            if (size[input] == 0) return;
            double h = Math.Max(0.01 * size[input], 1e-6 * Math.Abs(at[input])) * (k % 2 == 0 ? 1 : -1);
            var values = names.Zip(at).ToArray();
            values[input].Second += h;
            steps[k] = values[input].Second - at[input];
            var settings = model.BaseSettings.Clone();
            settings.Tolerance = Math.Min(settings.Tolerance, 1e-10);
            foreach (string v in nominal.Store!.GetAllVariableNames()) settings.SetGuessValue(v, nominal.Store.GetVariable(v));
            runs[k] = RunPrepared(model, With(baseOptions, values), settings, null, false, null, pending);
        });
        for (int k = 0; k < runs.Length; k++)
            if (runs[k] is { Succeeded: false } failed)
                throw new InvalidOperationException($"The model does not solve with {names[k / 2]} = {(at[k / 2] + steps[k]).ToString("G8", CultureInfo.InvariantCulture)}, so its influence is unknown: {failed.FailureMessage}");

        var results = targets.Select(target =>
        {
            var slopes = names.Select((_, i) => size[i] == 0 ? 0 : (runs[2 * i]!.Store!.GetVariable(target) - runs[2 * i + 1]!.Store!.GetVariable(target)) / (steps[2 * i] - steps[2 * i + 1])).ToArray();
            double total = slopes.Select((slope, i) => slope * size[i] * (slope * size[i])).Sum();
            var result = new UncertaintyResult { TargetVariable = target, NominalValue = nominal.Store!.GetVariable(target), TotalUncertainty = Math.Sqrt(total) };
            for (int i = 0; i < names.Count; i++)
                result.Contributions.Add(new UncertaintyContribution(names[i], at[i], size[i], slopes[i], total > 0 ? 100 * slopes[i] * size[i] * (slopes[i] * size[i]) / total : 0));
            return result;
        }).ToList();
        if (functions.Count > 0)
        {
            nominal = RunPrepared(PrepareFreeing(sourceText, Array.Empty<string>(), baseOptions, c => c.InUncertainty = true), With(baseOptions), null, null, false, null, results);
            if (!nominal.Succeeded) throw new InvalidOperationException($"The equations that use the uncertainties have no solution: {nominal.FailureMessage}");
        }
        return (results.Take(asked).ToList(), nominal);
    }

    public static OptimizationResult RunOptimization(string sourceText, OptimizationSpec spec, LseRunOptions? baseOptions = null)
        => OptimizationEngine.Optimize(sourceText, spec, baseOptions);

    public static OptimizationResult RunOptimization1D(string sourceText, string objectiveVar, string decisionVar, double lowerBound, double upperBound, bool maximize, LseRunOptions? baseOptions = null)
        => OptimizationEngine.Optimize(sourceText, new OptimizationSpec(objectiveVar, new[] { (decisionVar, lowerBound, upperBound) }, maximize), baseOptions);

    public static OptimizationResult RunOptimizationND(string sourceText, string objectiveVar, IReadOnlyList<(string Variable, double Lower, double Upper)> bounds, bool maximize, LseRunOptions? baseOptions = null)
        => OptimizationEngine.Optimize(sourceText, new OptimizationSpec(objectiveVar, bounds, maximize), baseOptions);

    /// <summary>
    /// EES's Min/Max Table: optimizes once per run of a Parametric Table, with the run's typed cells as inputs.
    /// The decision variables must be computed columns or not in the table.
    /// </summary>
    public static ParametricTableResult RunMinMaxTable(EesDocument doc, string path, EesParametricTable table, OptimizationSpec spec, LseRunOptions? options = null)
    {
        foreach (var (name, _, _) in spec.Bounds)
            if (table.InputColumns.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"{name} is an input of table '{table.Name}', so it cannot be varied to optimize {spec.ObjectiveVariable}.");
        return PerRun(doc, path, table, spec.Bounds.Select(b => b.Variable).Append(spec.ObjectiveVariable), options, (source, opts) =>
        {
            var best = OptimizationEngine.Optimize(source, spec, opts);
            if (!best.Converged) throw new InvalidOperationException(best.FailureMessage ?? "No optimum found.");
            return best.OptimalDecisionVariables.Append(new(spec.ObjectiveVariable, best.OptimalObjective));
        });
    }

    /// <summary>EES's Uncertainty Propagation Table: the uncertainty of each target, in a column U_name, for every run of a Parametric Table.</summary>
    public static ParametricTableResult RunUncertaintyTable(EesDocument doc, string path, EesParametricTable table, IReadOnlyList<string> targets, IReadOnlyList<InputUncertainty> inputs, LseRunOptions? options = null)
        => PerRun(doc, path, table, targets.SelectMany(t => new[] { t, "U_" + t }), options, (source, opts) =>
        {
            var (results, solution) = PropagateUncertainty(source, targets, inputs, opts);
            return table.ComputedColumns.Where(c => solution.Store!.HasVariable(c)).Select(c => new KeyValuePair<string, double>(c, solution.Store!.GetVariable(c)))
                .Concat(results.SelectMany(u => new KeyValuePair<string, double>[] { new(u.TargetVariable, u.NominalValue), new("U_" + u.TargetVariable, u.TotalUncertainty) }));
        });

    private static ParametricTableResult PerRun(EesDocument doc, string path, EesParametricTable table, IEnumerable<string> outputs, LseRunOptions? options, Func<string, LseRunOptions, IEnumerable<KeyValuePair<string, double>>> analyse)
    {
        var (source, opts) = PrepareDocument(doc, path, options);
        var result = new ParametricTableResult { TableName = table.Name, SweepVariable = string.Join(", ", table.InputColumns) };
        result.Columns.AddRange(table.InputColumns);
        result.Columns.AddRange(outputs.Where(o => !result.Columns.Contains(o, StringComparer.OrdinalIgnoreCase)).ToList());
        for (int r = 0; r < table.Rows.Count; r++)
        {
            opts.SolverSettings.Cancellation.ThrowIfCancellationRequested();
            var run = opts.Clone();
            var row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            run.PreprocessContext = new EesPreprocessContext { InDiagramWindow = opts.PreprocessContext?.InDiagramWindow ?? false };
            foreach (var (name, text) in opts.PreprocessContext?.StringVariables ?? new()) run.PreprocessContext.StringVariables[name] = text;
            for (int c = 0; c < table.Columns.Count; c++)
            {
                if (!table.IsInput[r][c]) continue;
                if (table.Text[r][c] is { Length: > 0 } text) { run.PreprocessContext.StringVariables[table.Columns[c]] = text; result.Text[(r, table.Columns[c])] = text; }
                else if (double.IsFinite(table.Rows[r][c])) row[table.Columns[c]] = table.Rows[r][c];
            }
            run.Overrides = new Dictionary<string, double>(opts.Overrides ?? new(), StringComparer.OrdinalIgnoreCase) { ["TableRun#"] = r + 1 };
            foreach (var (name, value) in row) run.Overrides[name] = value;
            result.Rows.Add(row);
            try
            {
                foreach (var (name, value) in analyse(source, run)) row[name] = value;
                result.ConvergedRuns++;
            }
            catch (Exception failure) when (failure is not OperationCanceledException) { result.Failures[r] = failure.Message; }
        }
        return result;
    }
}
