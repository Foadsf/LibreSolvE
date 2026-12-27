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
        return $"({Left} {sym} {Right})";
    }
}
