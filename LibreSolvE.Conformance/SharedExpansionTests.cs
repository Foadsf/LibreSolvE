// LibreSolvE.Conformance/SharedExpansionTests.cs
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>The runs of a table share the equations with their loops written out. They must not see each other's values.</summary>
public class SharedExpansionTests
{
    private static LseExecutionResult Run(PreparedLseModel model, params (string Name, double Value)[] given)
        => LseEngine.RunPrepared(model, given.ToDictionary(g => g.Name, g => g.Value));

    [Fact]
    public void ALoopLimitThatChanges_IsWrittenOutAgain()
    {
        var model = LseEngine.Prepare("x[0]=1\nduplicate i=1,N\n x[i]=2*x[i-1]\nend\ny=x[N]\ns=sum(x[i],i=0,N)\n");
        var results = new double[40];
        Parallel.For(0, 40, i => results[i] = Run(model, ("N", 1 + i % 5)).Store!.GetVariable("s"));
        for (int i = 0; i < 40; i++) Assert.Equal((1 << (2 + i % 5)) - 1, results[i], 9);
        Assert.Equal(8, Run(model, ("N", 3)).Store!.GetVariable("y"), 9);
    }

    [Fact]
    public void AnIndexThatChanges_PicksAnotherElement()
    {
        var model = LseEngine.Prepare("a[1..3]=[10,20,30]\ny=a[k]\nz=a[1+abs(1-k)]\n");
        foreach (var (k, y, z) in new[] { (1.0, 10.0, 10.0), (3, 30, 30), (2, 20, 20), (1, 10, 10) })
        {
            var store = Run(model, ("k", k)).Store!;
            Assert.Equal(y, store.GetVariable("y"), 9);
            Assert.Equal(z, store.GetVariable("z"), 9);
        }
    }

    [Fact]
    public void OtherInputs_AreFreeToChange_AndUnknownsStayUnknown()
    {
        // In the second run x is given and p is solved for: the equations are the same, their roles are not.
        var model = LseEngine.Prepare("duplicate i=1,3\n x[i]=p*i\nend\nq=x[3]+p\n");
        Assert.Equal(8, Run(model, ("p", 2)).Store!.GetVariable("q"), 9);
        Assert.Equal(5, Run(model, ("q", 20)).Store!.GetVariable("p"), 9);
        Assert.Equal(4, Run(model, ("p", 1)).Store!.GetVariable("q"), 9);
    }

    [Fact]
    public void ALimitThatIsMissingInOneRun_DoesNotBreakTheNext()
    {
        var model = LseEngine.Prepare("duplicate i=1,N\n x[i]=i\nend\n");
        Assert.False(Run(model).SolveSucceeded);
        Assert.Equal(4, Run(model, ("N", 4)).Store!.GetVariable("x[4]"), 9);
    }
}
