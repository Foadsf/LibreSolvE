// LibreSolvE.Core/Evaluation/StatementExecutor.Expansion.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// The equations of a model with its loops written out. The runs of a table, of an optimization and of an uncertainty
/// analysis share them, as long as every variable that a loop limit or an index asked for has the same value.
/// </summary>
internal sealed class ExpandedStatements
{
    public required IReadOnlyList<StatementNode> Statements { get; init; }

    /// <summary>The variables the expansion looked at; null stands for one that had no value yet.</summary>
    public required IReadOnlyDictionary<string, double?> LookedAt { get; init; }

    /// <summary>The variables of each side of the equations. Only read once it is here.</summary>
    public required IReadOnlyDictionary<ExpressionNode, HashSet<string>> Variables { get; init; }
}

public partial class StatementExecutor
{
    /// <summary>The expansion of an earlier run of the same model, and after <see cref="Execute"/> the one for later runs.</summary>
    internal ExpandedStatements? Expansion { get; set; }

    private IReadOnlyDictionary<ExpressionNode, HashSet<string>>? _sharedVariables;
    private readonly Dictionary<string, double?> _lookedAt = new(StringComparer.OrdinalIgnoreCase);
    private bool _expansionVaries;

    private double? KnownBefore(string name) => _variableStore.IsExplicitlySet(name) || _variableStore.IsSolvedSet(name) ? _variableStore.GetVariable(name) : null;

    private bool IsGiven(string name)
    {
        _lookedAt[name] = KnownBefore(name);
        return _variableStore.IsExplicitlySet(name);
    }

    /// <summary>The value of a loop limit or an index, noting what it depends on.</summary>
    private double IndexValue(ExpressionNode node)
    {
        foreach (string name in CollectVars(node)) _lookedAt[name] = KnownBefore(name);
        // A function can depend on more than its arguments: a table, a string, $Common.
        if (!_expansionVaries && CallsIn(node).Any()) _expansionVaries = true;
        return _evaluator.Evaluate(node);
    }

    private List<StatementNode> WriteOut(List<StatementNode> statements)
    {
        if (Expansion is { } earlier && earlier.LookedAt.All(v => Nullable.Equals(v.Value, KnownBefore(v.Key))))
        {
            _sharedVariables = earlier.Variables;
            return earlier.Statements.ToList();
        }

        var written = new List<StatementNode>();
        ExpandStatements(statements, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), written);
        // Routines in DLLs write their units into the equations, and $Common changes what a call depends on.
        bool shareable = Expansion == null && !_expansionVaries && _common.Count == 0 && _evaluator.Externals.Count == 0;
        if (!shareable) return written;

        var variables = new Dictionary<ExpressionNode, HashSet<string>>(ReferenceEqualityComparer.Instance);
        foreach (var equation in written.OfType<EquationNode>())
            foreach (var side in new[] { equation.LeftHandSide, equation.RightHandSide })
            {
                CollectVars(side);
                if (_varsIn.TryGetValue(side, out var known)) variables[side] = known;
            }
        Expansion = new ExpandedStatements { Statements = written.ToList(), LookedAt = new Dictionary<string, double?>(_lookedAt, StringComparer.OrdinalIgnoreCase), Variables = variables };
        return written;
    }
}
