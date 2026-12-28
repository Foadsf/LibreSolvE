// LibreSolvE.Core/Ast/EesFileNode.cs
using System.Collections.Generic;
using System.Linq;

namespace LibreSolvE.Core.Ast;

public class EesFileNode : AstNode
{
    public List<StatementNode> Statements { get; } = new();
    public List<FunctionDefNode> Functions { get; } = new();
    public List<ProcedureDefNode> Procedures { get; } = new();
    public List<SubprogramDefNode> Subprograms { get; } = new();
    /// <summary>Routines in Windows DLLs that this model calls.</summary>
    public Dictionary<string, LibreSolvE.Core.External.ExternalRoutine> Externals { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    public override string ToString() => string.Join("\n", Statements.Select(s => s.ToString()));
}
