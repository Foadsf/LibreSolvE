// LibreSolvE.Core/Ast/ExtendedAstNodes.cs
using System.Collections.Generic;
using System.Linq;

namespace LibreSolvE.Core.Ast;

public enum UnaryOperator { Plus, Minus }
public enum ComparisonOperator { Equal, NotEqual, Less, Greater, LessOrEqual, GreaterOrEqual }
public enum LogicalOperator { And, Or }

public class UnaryOperationNode : ExpressionNode
{
    public UnaryOperator Operator { get; }
    public ExpressionNode Operand { get; }

    public UnaryOperationNode(UnaryOperator op, ExpressionNode operand)
    {
        Operator = op;
        Operand = operand;
    }

    public override string ToString() => (Operator == UnaryOperator.Minus ? "-" : "+") + BinaryOperationNode.Side(Operand, 4);
}

public class ArrayAccessNode : ExpressionNode
{
    public string BaseName { get; }
    public List<ExpressionNode> Indices { get; }

    public ArrayAccessNode(string baseName, List<ExpressionNode> indices)
    {
        BaseName = baseName;
        Indices = indices;
    }

    public override string ToString() => $"{BaseName}[{string.Join(", ", Indices)}]";
}

/// <summary>The second and further ranges in X[1..2,1..3].</summary>
public class IndexRangeNode : ExpressionNode
{
    public ExpressionNode Start { get; }
    public ExpressionNode End { get; }
    public IndexRangeNode(ExpressionNode start, ExpressionNode end) => (Start, End) = (start, end);
    public override string ToString() => $"{Start}..{End}";
}

public class ArrayRangeNode : ExpressionNode
{
    public string BaseName { get; }
    public ExpressionNode Start { get; }
    public ExpressionNode End { get; }
    public List<ExpressionNode> PrefixIndices { get; }
    public List<ExpressionNode> SuffixIndices { get; }

    public ArrayRangeNode(
        string baseName,
        ExpressionNode start,
        ExpressionNode end,
        List<ExpressionNode>? prefixIndices = null,
        List<ExpressionNode>? suffixIndices = null)
    {
        BaseName = baseName;
        Start = start;
        End = end;
        PrefixIndices = prefixIndices ?? new List<ExpressionNode>();
        SuffixIndices = suffixIndices ?? new List<ExpressionNode>();
    }

    /// <summary>The elements in order: X[1..2,1..2] is X[1,1], X[1,2], X[2,1] and X[2,2].</summary>
    public IEnumerable<string> ElementNames(System.Func<ExpressionNode, double> value)
    {
        int Whole(ExpressionNode e) => (int)System.Math.Round(value(e));
        var chosen = new List<IEnumerable<int>>();
        foreach (var p in PrefixIndices) chosen.Add(new[] { Whole(p) });
        int first = Whole(Start), last = Whole(End);
        chosen.Add(Enumerable.Range(first, System.Math.Max(0, last - first + 1)));
        foreach (var s in SuffixIndices)
            if (s is IndexRangeNode more) { int from = Whole(more.Start), to = Whole(more.End); chosen.Add(Enumerable.Range(from, System.Math.Max(0, to - from + 1))); }
            else chosen.Add(new[] { Whole(s) });
        IEnumerable<string> names = new[] { "" };
        foreach (var indices in chosen)
        {
            var all = indices.ToList();
            names = names.SelectMany(n => all.Select(i => (n.Length > 0 ? n + "," : "") + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList();
        }
        return names.Select(n => $"{BaseName}[{n}]");
    }

    public string FormatElementName(IReadOnlyList<int> prefixVals, int rangeIdx, IReadOnlyList<int> suffixVals)
    {
        if (prefixVals.Count == 0 && suffixVals.Count == 0)
            return $"{BaseName}[{rangeIdx}]";
        var parts = new List<string>(prefixVals.Count + 1 + suffixVals.Count);
        foreach (int p in prefixVals) parts.Add(p.ToString(System.Globalization.CultureInfo.InvariantCulture));
        parts.Add(rangeIdx.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (int s in suffixVals) parts.Add(s.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return $"{BaseName}[{string.Join(",", parts)}]";
    }

    public override string ToString()
    {
        var parts = new List<string>();
        foreach (var p in PrefixIndices) parts.Add(p.ToString()!);
        parts.Add($"{Start}..{End}");
        foreach (var s in SuffixIndices) parts.Add(s.ToString()!);
        return $"{BaseName}[{string.Join(", ", parts)}]";
    }
}

public class NamedArgNode : ExpressionNode
{
    public string Name { get; }
    public ExpressionNode Value { get; }

    public NamedArgNode(string name, ExpressionNode value)
    {
        Name = name;
        Value = value;
    }

    public override string ToString() => $"{Name}={Value}";
}

public class DuplicateNode : StatementNode
{
    public string IndexVar { get; }
    public ExpressionNode Start { get; }
    public ExpressionNode End { get; }
    public List<StatementNode> Body { get; }

    public DuplicateNode(string indexVar, ExpressionNode start, ExpressionNode end, List<StatementNode> body)
    {
        IndexVar = indexVar;
        Start = start;
        End = end;
        Body = body;
    }

    public override string ToString() => $"DUPLICATE {IndexVar}={Start},{End} ({Body.Count} stmts) END";
}

public class FunctionDefNode : StatementNode
{
    public string Name { get; }
    public List<string> Parameters { get; }
    public List<StatementNode> Body { get; }

    public FunctionDefNode(string name, List<string> parameters, List<StatementNode> body)
    {
        Name = name;
        Parameters = parameters;
        Body = body;
    }

    public override string ToString() => $"FUNCTION {Name}({string.Join(", ", Parameters)})";
}

public class ProcedureDefNode : StatementNode
{
    public string Name { get; }
    public List<string> Inputs { get; }
    public List<string> Outputs { get; }
    public List<StatementNode> Body { get; }

    public ProcedureDefNode(string name, List<string> inputs, List<string> outputs, List<StatementNode> body)
    {
        Name = name;
        Inputs = inputs;
        Outputs = outputs;
        Body = body;
    }

    public override string ToString() => $"PROCEDURE {Name}({string.Join(", ", Inputs)} : {string.Join(", ", Outputs)})";
}

public class SubprogramDefNode : StatementNode
{
    public string Kind { get; } // SUBPROGRAM or MODULE
    public string Name { get; }
    public List<string> Inputs { get; }
    public List<string> Outputs { get; }
    public List<StatementNode> Body { get; }

    public SubprogramDefNode(string kind, string name, List<string> inputs, List<string> outputs, List<StatementNode> body)
    {
        Kind = kind;
        Name = name;
        Inputs = inputs;
        Outputs = outputs;
        Body = body;
    }

    public override string ToString() => $"{Kind} {Name}({string.Join(", ", Inputs)} : {string.Join(", ", Outputs)})";
}

public class CallStatementNode : StatementNode
{
    public string TargetName { get; }
    public List<ExpressionNode> Inputs { get; }
    public List<ExpressionNode> Outputs { get; }

    public CallStatementNode(string targetName, List<ExpressionNode> inputs, List<ExpressionNode> outputs)
    {
        TargetName = targetName;
        Inputs = inputs;
        Outputs = outputs;
    }

    public override string ToString()
    {
        string ins = string.Join(", ", Inputs);
        return Outputs.Count > 0
            ? $"CALL {TargetName}({ins} : {string.Join(", ", Outputs)})"
            : $"CALL {TargetName}({ins})";
    }
}

public class IfStatementNode : StatementNode
{
    public ExpressionNode Condition { get; }
    public List<StatementNode> ThenBody { get; }
    public List<StatementNode> ElseBody { get; }

    public IfStatementNode(ExpressionNode condition, List<StatementNode> thenBody, List<StatementNode> elseBody)
    {
        Condition = condition;
        ThenBody = thenBody;
        ElseBody = elseBody;
    }

    public override string ToString() => $"IF ({Condition}) THEN ({ThenBody.Count}) ELSE ({ElseBody.Count})";
}

public class RepeatUntilNode : StatementNode
{
    public List<StatementNode> Body { get; }
    public ExpressionNode Condition { get; }

    public RepeatUntilNode(List<StatementNode> body, ExpressionNode condition)
    {
        Body = body;
        Condition = condition;
    }

    public override string ToString() => $"REPEAT ({Body.Count}) UNTIL ({Condition})";
}

public class LabeledStatementNode : StatementNode
{
    public int Label { get; }
    public StatementNode Statement { get; }

    public LabeledStatementNode(int label, StatementNode statement)
    {
        Label = label;
        Statement = statement;
    }

    public override string ToString() => $"{Label}: {Statement}";
}

public class GotoStatementNode : StatementNode
{
    public int TargetLabel { get; }

    public GotoStatementNode(int targetLabel)
    {
        TargetLabel = targetLabel;
    }

    public override string ToString() => $"GOTO {TargetLabel}";
}

public class ReturnStatementNode : StatementNode
{
    public override string ToString() => "RETURN";
}

public class ComparisonNode : ExpressionNode
{
    public ExpressionNode Left { get; }
    public ComparisonOperator Operator { get; }
    public ExpressionNode Right { get; }

    public ComparisonNode(ExpressionNode left, ComparisonOperator op, ExpressionNode right)
    {
        Left = left;
        Operator = op;
        Right = right;
    }

    public override string ToString() => $"({Left} {Operator} {Right})";
}

public class LogicalBinaryNode : ExpressionNode
{
    public ExpressionNode Left { get; }
    public LogicalOperator Operator { get; }
    public ExpressionNode Right { get; }

    public LogicalBinaryNode(ExpressionNode left, LogicalOperator op, ExpressionNode right)
    {
        Left = left;
        Operator = op;
        Right = right;
    }

    public override string ToString() => $"({Left} {Operator} {Right})";
}

public class LogicalNotNode : ExpressionNode
{
    public ExpressionNode Operand { get; }

    public LogicalNotNode(ExpressionNode operand)
    {
        Operand = operand;
    }

    public override string ToString() => $"(NOT {Operand})";
}

public class ArrayLiteralNode : ExpressionNode
{
    public List<ExpressionNode> Elements { get; }
    public ArrayLiteralNode(List<ExpressionNode> elements) { Elements = elements; }
    public override string ToString() => $"[{string.Join(", ", Elements)}]";
}

public class EmptyArgNode : ExpressionNode
{
    public static readonly EmptyArgNode Instance = new();
    public override string ToString() => string.Empty;
}

public sealed record CaseBranchNode(ExpressionNode? MatchValue, List<StatementNode> Body);

public class CaseStatementNode : StatementNode
{
    public ExpressionNode Selector { get; }
    public List<CaseBranchNode> Branches { get; }
    public CaseStatementNode(ExpressionNode selector, List<CaseBranchNode> branches)
    {
        Selector = selector;
        Branches = branches;
    }
    public override string ToString() => $"CASE ({Selector}) ({Branches.Count} branches)";
}

public class PrintStatementNode : StatementNode
{
    public string? TargetFile { get; }
    public List<ExpressionNode> Expressions { get; }
    public PrintStatementNode(string? targetFile, List<ExpressionNode> expressions)
    {
        TargetFile = targetFile;
        Expressions = expressions;
    }
    public override string ToString() => $"PRINT {TargetFile ?? ""} ({Expressions.Count} exprs)";
}

public class LookupAssignNode : StatementNode
{
    public FunctionCallNode TargetCall { get; }
    public ExpressionNode Value { get; }
    public LookupAssignNode(FunctionCallNode targetCall, ExpressionNode value)
    {
        TargetCall = targetCall;
        Value = value;
    }
    public override string ToString() => $"{TargetCall} := {Value}";
}
