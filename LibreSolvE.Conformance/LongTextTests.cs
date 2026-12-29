using System.Linq;
using System.Text;
using LibreSolvE.Core;
using LibreSolvE.Core.Ast;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>A long text is read in parts on several processors. It has to come out as if it had been read in one piece.</summary>
public class LongTextTests
{
    private static string Model(int equations, string tail = "")
    {
        var text = new StringBuilder("FUNCTION half(x)\nIF (x > 0) THEN\nhalf := x/2\nELSE\nhalf := 0\nENDIF\nEND\nDUPLICATE i=1,3\nX[i] = i^2\nEND\n");
        text.Append("y_0 = 1 [m] \"start; not = an end\"\n");
        for (int i = 1; i < equations; i++) text.Append(i % 3 == 0 ? $"y_{i} = y_{i - 1} +\n  half({i}) {{two; lines}}\n" : i % 3 == 1 ? $"y_{i} = (y_{i - 1} +\n 1); z_{i} = 'a;b'\n" : $"y_{i} - y_{i - 1} = SUM(X[1..3])/14\n");
        return text.Append(tail).ToString();
    }

    private static string Written(EesFileNode model) => string.Join("\n", model.Statements.Select(s => s.Line + " " + s).Concat(model.Functions.Select(f => f.Name)));

    [Fact]
    public void A_long_text_reads_the_same_as_its_statements_one_by_one()
    {
        // The short text is read in one piece, so it tells what the beginning of the long one has to be.
        var (brief, full) = (LseEngine.ParseToAst(Model(1200)), LseEngine.ParseToAst(Model(9000)));
        Assert.Equal(1 + 1200 + 400, brief.Statements.Count);
        Assert.Equal(1 + 9000 + 3000, full.Statements.Count);
        full.Statements.RemoveRange(brief.Statements.Count, full.Statements.Count - brief.Statements.Count);
        Assert.Equal(Written(brief), Written(full));
        Assert.Equal(brief.Functions.Count, full.Functions.Count);
    }

    [Fact]
    public void Every_statement_of_a_long_text_keeps_its_line()
    {
        string source = string.Join("\n", Enumerable.Range(1, 9000).Select(i => $"a_{i} = {i} + 0*({i} - 1)"));
        var model = LseEngine.ParseToAst(source);
        Assert.Equal(9000, model.Statements.Count);
        for (int i = 0; i < 9000; i++) Assert.Equal((i + 1, $"a_{i + 1}"), (model.Statements[i].Line, ((VariableNode)((EquationNode)model.Statements[i]).LeftHandSide).Name));
    }

    [Theory]
    [InlineData("q = = 3\n")]
    [InlineData("q = 7x\n")]
    [InlineData("END\n")]
    [InlineData("q = (3\n")]
    public void An_error_at_the_end_of_a_long_text_is_told_with_its_line(string wrong)
    {
        string good = Model(9000);
        string Message(string text) => Assert.ThrowsAny<System.Exception>(() => LseEngine.ParseToAst(text)).Message;
        string told = Message(good + wrong), alone = Message("p = 1\n" + wrong);
        int line = good.Count(c => c == '\n') + 1;
        // A bracket that stays open is missed at the end of the text, one line further.
        Assert.Equal(alone.Replace("ine 2", $"ine {line}").Replace("ine 3", $"ine {line + 1}"), told);
    }
}
