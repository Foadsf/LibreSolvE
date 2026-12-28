using LibreSolvE.Core.Evaluation;
using Xunit;

namespace LibreSolvE.Conformance;

public class VariableNameOrderTests
{
    [Fact]
    public void Numbers_are_ordered_by_value()
    {
        string[] expected = { "a", "A_1", "a_10", "B2x", "b10", "T[1,2]", "T[1,10]", "T[2,1]", "T[10,1]", "T_2" };
        Assert.Equal(expected, expected.Reverse().OrderBy(n => n, VariableNameOrder.Instance));
        Assert.Equal(0, VariableNameOrder.Instance.Compare("T[1]", "T[1]"));
        Assert.True(VariableNameOrder.Instance.Compare("x", "x1") < 0);
        Assert.True(VariableNameOrder.Instance.Compare("x10", "x9y") > 0);
    }
}
