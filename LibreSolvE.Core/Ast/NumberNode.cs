// LibreSolvE.Core/Ast/NumberNode.cs
using System.Globalization;

namespace LibreSolvE.Core.Ast;

public class NumberNode : ExpressionNode
{
    public double Value { get; }

    /// <summary>Inline EES unit annotation attached to this numeric literal
    /// (e.g., "C" from `50 [C]`, "W/m^2-K" from `60 [W/m^2-K]`), or null.</summary>
    public string? UnitAnnotation { get; }

    public NumberNode(double value, string? unitAnnotation = null)
    {
        Value = value;
        UnitAnnotation = string.IsNullOrWhiteSpace(unitAnnotation) ? null : unitAnnotation.Trim();
    }

    public override string ToString()
    {
        string num = Value.ToString(CultureInfo.InvariantCulture);
        return UnitAnnotation is null ? num : $"{num} [{UnitAnnotation}]";
    }
}
