using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Solver;

namespace LibreSolvE.Core.Analysis;

/// <param name="Residual">Null when the equation was not evaluated, as after a failure or for texts.</param>
public sealed record FlowEquation(int Line, string Text, IReadOnlyList<string> Variables, double? Residual, double? Relative);

/// <summary>A step of the calculation: the constants, the equations with one unknown, or equations that are solved together.</summary>
public sealed record FlowStep(string Name, BlockDiagnostic? Block, IReadOnlyList<FlowEquation> Equations, IReadOnlyList<string> Determines)
{
    /// <summary>All variables of the equations, those that the step determines first.</summary>
    public IReadOnlyList<string> Variables => Determines.Concat(Equations.SelectMany(e => e.Variables)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    public string Summary => Block == null ? $"{Equations.Count} {(Equations.Count == 1 ? "equation" : "equations")}"
        : $"{Block.Size} {(Block.Size == 1 ? "equation" : "equations")}, {Block.Iterations} {(Block.Iterations == 1 ? "iteration" : "iterations")}{(Block.Converged ? "" : ", NOT SOLVED")}";
}

/// <param name="Origin">Const, Single, the number of a block, or where a value came from that no equation gives.</param>
public sealed record FlowVariable(string Name, string Origin, string Value, string Unit);

/// <summary>
/// How a model is solved, step by step, as EES's Computational Flow window shows it. It is also there after a failed calculation, when it tells
/// which block was not solved.
/// </summary>
public sealed class ComputationalFlow
{
    public const string Constants = "Constants", Single = "Single unknown equations";
    public IReadOnlyList<FlowStep> Steps { get; }
    private readonly Dictionary<string, string> _origin = new(StringComparer.OrdinalIgnoreCase);
    private readonly LseExecutionResult _result;

    private ComputationalFlow(LseExecutionResult result)
    {
        _result = result;
        var blocks = result.SolveReport?.Blocks.OrderBy(b => b.BlockIndex).ToList() ?? new();
        var solvedIn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < blocks.Count; i++) foreach (string v in blocks[i].Variables) solvedIn[v] = i;
        var residuals = new Dictionary<object, EquationResidual>(ReferenceEqualityComparer.Instance);
        foreach (var r in result.SolveReport?.Residuals ?? new()) residuals.TryAdd(r.Source, r);

        var constant = new List<FlowEquation>();
        var single = new List<FlowEquation>();
        var inBlock = blocks.Select(_ => new List<FlowEquation>()).ToList();
        foreach (var (equation, left, right) in result.Executor?.EquationVariables ?? Enumerable.Empty<(Ast.EquationNode, IReadOnlyCollection<string>, IReadOnlyCollection<string>)>())
        {
            var variables = left.Concat(right).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var residual = residuals.GetValueOrDefault(equation);
            var entry = new FlowEquation(equation.Line, $"{equation.LeftHandSide} = {equation.RightHandSide}", variables, residual?.Residual, residual?.RelativeResidual);
            // An equation belongs to the block that determines the last of its variables.
            int block = variables.Select(v => solvedIn.GetValueOrDefault(v, -1)).DefaultIfEmpty(-1).Max();
            if (block >= 0) inBlock[block].Add(entry);
            else if (left.Count == 1 && right.Count == 0) constant.Add(entry);
            else single.Add(entry);
        }

        var steps = new List<FlowStep>();
        void Explicit(string name, string origin, List<FlowEquation> equations)
        {
            var own = equations.SelectMany(e => e.Variables).Where(v => !_origin.ContainsKey(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string v in own) _origin[v] = origin;
            if (equations.Count > 0) steps.Add(new FlowStep(name, null, equations, own));
        }
        foreach (var input in result.BoundInputs) _origin[input.Name] = input.Source;
        Explicit(Constants, "Const", constant);
        Explicit(Single, "Single", single);
        for (int i = 0; i < blocks.Count; i++)
        {
            foreach (string v in blocks[i].Variables) _origin[v] = $"Block {blocks[i].BlockIndex}";
            steps.Add(new FlowStep($"Block {blocks[i].BlockIndex}", blocks[i], inBlock[i], blocks[i].Variables));
        }
        Steps = steps;
    }

    public static ComputationalFlow Of(LseExecutionResult result) => new(result);

    public FlowVariable Variable(string name)
    {
        var store = _result.Store;
        string value = store == null ? "" : Session.ModelScope.IsText(name) ? store.GetAllStringVariables().FirstOrDefault(t => t.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { } text ? $"'{text}'" : ""
            : store.HasVariable(name) ? TextGrid.Number(store.GetVariable(name)) : "";
        return new FlowVariable(name, _origin.GetValueOrDefault(name, ""), value, store?.GetUnit(name) is { Length: > 0 } unit && unit != "-" ? unit : "");
    }

    /// <summary>The step that determines a variable; null when no equation does.</summary>
    public FlowStep? StepOf(string variable) => Steps.FirstOrDefault(s => s.Determines.Contains(variable, StringComparer.OrdinalIgnoreCase));
}
