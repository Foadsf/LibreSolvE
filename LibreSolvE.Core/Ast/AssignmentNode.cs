// LibreSolvE.Core/Ast/AssignmentNode.cs
namespace LibreSolvE.Core.Ast;

public class AssignmentNode : StatementNode
{
    /// <summary>Simple variable LHS (populated when target is a plain variable;
    /// for array targets like X[i], Variable holds a VariableNode for the base name).</summary>
    public VariableNode Variable { get; }

    /// <summary>Full LHS lvalue target (VariableNode or ArrayAccessNode).</summary>
    public ExpressionNode Target { get; }

    public ExpressionNode RightHandSide { get; }

    public AssignmentNode(VariableNode variable, ExpressionNode rhs)
    {
        Variable = variable;
        Target = variable;
        RightHandSide = rhs;
    }

    public AssignmentNode(ExpressionNode target, ExpressionNode rhs)
    {
        Target = target;
        Variable = target switch
        {
            VariableNode v => v,
            ArrayAccessNode a => new VariableNode(a.BaseName) { Line = a.Line },
            _ => new VariableNode(target.ToString() ?? "")
        };
        RightHandSide = rhs;
    }

    public override string ToString() => $"{Target} := {RightHandSide}";
}
