// LibreSolvE.Core/Ast/BinaryOperationNode.cs
namespace LibreSolvE.Core.Ast;

public enum BinaryOperator { Add, Subtract, Multiply, Divide, Power, Concat }

public class BinaryOperationNode : ExpressionNode
{
    public ExpressionNode Left { get; }
    public BinaryOperator Operator { get; }
    public ExpressionNode Right { get; }

    public BinaryOperationNode(ExpressionNode left, BinaryOperator op, ExpressionNode right)
    {
        Left = left;
        Operator = op;
        Right = right;
    }

    public override string ToString()
    {
        string sym = Operator switch
        {
            BinaryOperator.Add => "+",
            BinaryOperator.Subtract => "-",
            BinaryOperator.Multiply => "*",
            BinaryOperator.Divide => "/",
            BinaryOperator.Power => "^",
            BinaryOperator.Concat => "||",
            _ => Operator.ToString()
        };
        // Brackets only where the order of the operations needs them.
        int rank = Rank(this);
        return $"{Side(Left, Operator == BinaryOperator.Power ? rank + 1 : rank)} {sym} {Side(Right, rank + 1)}";
    }

    /// <summary>How strongly the outermost operation of an expression binds, from 0 for || to 5 for a name or a number.</summary>
    private static int Rank(ExpressionNode node) => node switch
    {
        BinaryOperationNode b => b.Operator switch { BinaryOperator.Concat => 0, BinaryOperator.Add or BinaryOperator.Subtract => 1, BinaryOperator.Multiply or BinaryOperator.Divide => 2, _ => 4 },
        UnaryOperationNode => 3,
        NumberNode { Value: < 0 } => 3,
        _ => 5
    };

    /// <summary>An operand; a sign in the middle of an expression always stands in brackets.</summary>
    internal static string Side(ExpressionNode node, int atLeast) => Rank(node) < atLeast || Rank(node) == 3 && atLeast > 1 ? $"({node})" : node.ToString()!;
}
