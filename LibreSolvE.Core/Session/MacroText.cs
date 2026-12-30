using LibreSolvE.Core.Analysis;

namespace LibreSolvE.Core.Session;

/// <summary>The macro commands for what a user does in the windows. The recorder writes them, <see cref="MacroRunner"/> plays them.</summary>
public static class MacroText
{
    private static string Quoted(string text) => $"'{text.Replace("'", "")}'";

    public static string Open(string path) => $"Open {Quoted(path)}";
    public static string Save(string path) => $"Save {Quoted(path)}";
    public static string SolveTable(string table, TableRunOptions? how = null)
        => $"SolveTable{(how?.Backwards == true ? " /R" : "")}{(how?.StopAtError == true ? " /S" : "")}{(how?.UpdateGuesses == true ? " /U" : "")} {Quoted(table)}"
            + (how is { FirstRow: var first, LastRow: var last } && (first > 1 || last < int.MaxValue) ? $" /Rows={first}..{last}" : "");

    /// <param name="table">The Parametric table for each run of which it is done; null for the model itself.</param>
    public static string Optimize(OptimizationSpec spec, string? table = null)
    {
        string method = spec.Algorithm switch
        {
            OptimizationAlgorithm.GoldenSection => " Method=Golden", OptimizationAlgorithm.Quadratic => " Method=Quadratic", OptimizationAlgorithm.Direct => " Method=Direct",
            OptimizationAlgorithm.VariableMetricBfgs => " Method=Variable", OptimizationAlgorithm.Genetic => " Method=Genetic", OptimizationAlgorithm.NelderMead => " Method=Nelder", _ => ""
        };
        // The command takes the limits from Variable Info.
        return string.Concat(spec.Bounds.Select(b => $"VarInfo {b.Variable} Lower={ModelFiles.Number(b.Lower)} Upper={ModelFiles.Number(b.Upper)}\n"))
            + $"{(spec.Maximize ? "Maximize" : "Minimize")}{(table == null ? "" : "Table")} {spec.ObjectiveVariable} {string.Join(' ', spec.Bounds.Select(b => b.Variable))}{method}{(table == null ? "" : $" Table={Quoted(table)}")}";
    }

    public static string Uncertainty(IEnumerable<string> calculated, IEnumerable<InputUncertainty> measured, string? table = null) =>
        $"Uncertainty{(table == null ? "" : $"Table {Quoted(table)}")} {string.Join(' ', calculated)} {string.Join(' ', measured.Select(m => $"{m.Variable}={(m.IsRelative ? 'R' : 'A')}{ModelFiles.Number(m.Value)}"))}";
}
