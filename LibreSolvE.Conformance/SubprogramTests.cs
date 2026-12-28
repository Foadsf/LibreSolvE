using LibreSolvE.Core;
using LibreSolvE.Core.Evaluation;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>SUBPROGRAM and MODULE bodies are equations like those of the main program, and PROCEDUREs may return texts.</summary>
public sealed class SubprogramTests
{
    private static VariableStore Solve(string model)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        return r.Store!;
    }

    private static string Fail(string model)
    {
        var r = LseEngine.Run(model);
        Assert.False(r.Succeeded);
        return r.FailureMessage!;
    }

    [Theory]
    [InlineData("SUBPROGRAM")]
    [InlineData("MODULE")]
    public void Fluid_and_unit_names_are_not_variables(string kind)
    {
        var s = Solve($"{kind} state(T : h, p)\nh = Enthalpy(Water, T=T, P=100)\np = 2*Convert(m, cm)\nEND\n$UnitSystem SI C kPa kJ mass\nCALL state(25 : h, p)\nh_2 = Enthalpy(Water, T=25, P=100)\n");
        Assert.Equal(s.GetVariable("h_2"), s.GetVariable("h"), 1e-9);
        Assert.Equal(200, s.GetVariable("p"), 1e-9);
    }

    [Fact]
    public void A_call_may_give_an_output_and_ask_for_an_input()
        => Assert.Equal(3, Solve("SUBPROGRAM sq(x : y)\ny = x^2 + x\nEND\n{$GUESS a = 2}\nCALL sq(a : 12)\n").GetVariable("a"), 1e-8);

    [Fact]
    public void Loops_arrays_and_sums()
    {
        var s = Solve("""
            SUBPROGRAM running(N, x[1..N] : y[1..N], total)
            y[1] = x[1]
            M = N - 1
            DUPLICATE i = 1, M
            y[i+1] = y[i] + x[i+1]
            END
            total = SUM(x[k], k=1,N)
            END
            DUPLICATE j = 1, 4
            a[j+2] = j^2
            END
            CALL running(4, a[3..6] : b[1..4], total)
            """);
        Assert.Equal(new double[] { 1, 5, 14, 30 }, Enumerable.Range(1, 4).Select(i => Math.Round(s.GetVariable($"b[{i}]"), 9)));
        Assert.Equal(30, s.GetVariable("total"), 1e-9);
    }

    [Fact]
    public void Calls_inside_loops_and_inside_other_subprograms_keep_their_variables_apart()
    {
        var s = Solve("""
            SUBPROGRAM inner(x : y)
            z = 2*x
            y = z + 1
            END
            SUBPROGRAM outer(x : y)
            z = x + 10
            CALL inner(z : w)
            y = w
            END
            z = -1
            DUPLICATE i = 1, 3
            CALL outer(i : r[i])
            END
            """);
        Assert.Equal(-1, s.GetVariable("z"));
        for (int i = 1; i <= 3; i++) Assert.Equal(2 * (i + 10) + 1, s.GetVariable($"r[{i}]"), 1e-9);
    }

    [Fact]
    public void An_integral_in_a_subprogram()
        => Assert.Equal(3 * Math.Exp(-2), Solve("SUBPROGRAM decay(y_0, k : y)\ndydt = -k*y\ny = y_0 + Integral(dydt, t, 0, 1)\nEND\nCALL decay(3, 2 : y)\n").GetVariable("y"), 1e-5);

    [Fact]
    public void Texts_go_in_and_come_out()
    {
        var s = Solve("""
            PROCEDURE choose(x : y, f$)
            y := 2*x
            IF (x > 1) THEN
            f$ := 'Water'
            ELSE
            f$ := 'R134a'
            ENDIF
            END
            SUBPROGRAM state(f$, T : h)
            h = Enthalpy(f$, T=T, P=100)
            END
            $UnitSystem SI C kPa kJ mass
            n = 1
            x = n + 1
            CALL choose(x : y, f$)
            CALL state(f$, 25 : h)
            h_2 = Enthalpy(Water, T=25, P=100)
            """);
        Assert.Equal("Water", s.GetStringVariable("f$"));
        Assert.Equal(4, s.GetVariable("y"));
        Assert.Equal(s.GetVariable("h_2"), s.GetVariable("h"), 1e-9);
    }

    [Fact]
    public void What_cannot_be_written_out_is_an_error()
    {
        Assert.Contains("calls itself", Fail("SUBPROGRAM f(x : y)\nCALL f(x : z)\ny = z\nEND\nCALL f(1 : y)\n"));
        Assert.Contains("parameters", Fail("SUBPROGRAM f(x : y)\ny = x\nEND\nCALL f(1, 2 : y)\n"));
        Assert.Contains("$UnitSystem", Fail("SUBPROGRAM f(x : y)\n$UnitSystem SI K kPa kJ mass\ny = x\nEND\n$UnitSystem SI C kPa kJ mass\nCALL f(1 : y)\n"));
        Assert.Contains("elements", Fail("SUBPROGRAM f(x[1..3] : y)\ny = x[1] + x[3]\nEND\na[1]=1\na[2]=2\nCALL f(a[1..2] : y)\n"));
        Assert.Contains("DUPLICATE", Fail("n^2 = 9\nDUPLICATE i = 1, n\na[i] = i\nEND\n"));
    }
}
