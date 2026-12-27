// LibreSolvE.Core/Evaluation/EquationSolver.cs
using System;
using System.Collections.Generic;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Solver;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// Backwards-compatible wrapper delegating to the canonical TarjanBlockSolver.
/// </summary>
public class EquationSolver
{
    private readonly VariableStore _variableStore;
    private readonly FunctionRegistry _functionRegistry;
    private readonly List<EquationNode> _equations;
    private readonly SolverSettings _solverSettings;
    private readonly List<string> _variablesToSolve;

    public SolveReport? LastReport { get; private set; }

    public EquationSolver(VariableStore variableStore, List<EquationNode> equations)
        : this(variableStore, new FunctionRegistry(), equations, new SolverSettings(), null) { }

    public EquationSolver(VariableStore variableStore, FunctionRegistry functionRegistry, List<EquationNode> equations)
        : this(variableStore, functionRegistry, equations, new SolverSettings(), null) { }

    public EquationSolver(VariableStore variableStore, FunctionRegistry functionRegistry, List<EquationNode> equations, SolverSettings settings)
        : this(variableStore, functionRegistry, equations, settings, null) { }

    public EquationSolver(VariableStore variableStore, FunctionRegistry functionRegistry, List<EquationNode> equations, SolverSettings settings, List<string>? forcedVariablesToSolve)
    {
        _variableStore = variableStore ?? throw new ArgumentNullException(nameof(variableStore));
        _functionRegistry = functionRegistry ?? throw new ArgumentNullException(nameof(functionRegistry));
        _equations = equations ?? throw new ArgumentNullException(nameof(equations));
        _solverSettings = settings ?? new SolverSettings();
        _variablesToSolve = forcedVariablesToSolve ?? new List<string>();
    }

    public bool Solve()
    {
        var evaluator = new ExpressionEvaluatorVisitor(_variableStore, _functionRegistry, null, true);
        var solver = new TarjanBlockSolver(_variableStore, evaluator, _solverSettings);
        LastReport = solver.Solve(_equations, _variablesToSolve, CollectVars);
        return LastReport.Converged;
    }

    private static HashSet<string> CollectVars(ExpressionNode node)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(node, set);
        return set;
    }

    private static void Collect(AstNode node, HashSet<string> set)
    {
        switch (node)
        {
            case VariableNode v: set.Add(v.Name); break;
            case UnaryOperationNode u: Collect(u.Operand, set); break;
            case BinaryOperationNode b: Collect(b.Left, set); Collect(b.Right, set); break;
            case NamedArgNode na: Collect(na.Value, set); break;
            case FunctionCallNode fn:
                foreach (var a in fn.Arguments) Collect(a, set);
                break;
        }
    }
}
