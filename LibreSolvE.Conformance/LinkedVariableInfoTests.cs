using LibreSolvE.Core;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Properties;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>A guess value or a limit can be the name of another variable, as in the Variable Info window of EES.</summary>
public class LinkedVariableInfoTests
{
    [Theory]
    [InlineData("{$GUESS x = s}\nx^2=4\ns=3", 2)]
    [InlineData("{$GUESS x = s}\nx^2=4\ns=-3", -2)]
    [InlineData("$VarInfo x guess=s\nx^2=4\ns^3+s=-30", -2)]                       // the source is itself the result of a later equation
    [InlineData("{$GUESS x = 5, x = s[1]}\nx^2=4\ns[1]^3+s[1]=-30", -2)]
    [InlineData("$VarInfo x[1] guess=-1 lower=a[1] upper=b[1]\nsin(x[1])=0\na[1]=5\nb[1]=7", 6.283185307)]
    [InlineData("{$BOUNDS x = [low, 1e300]}\n{$GUESS x = 9}\ncos(x)=0\nlow=7\n", 7.853981634)]
    public void A_variable_can_supply_the_guess_or_a_limit_of_another(string model, double expected)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        string x = model.Contains("x[1]") ? "x[1]" : "x";
        Assert.Equal(expected, r.Store!.GetVariable(x), 1e-6);
    }

    [Fact]
    public void Links_that_need_each_other_leave_the_numbers_in_force()
    {
        var r = LseEngine.Run("{$GUESS x = -5, x = y, y = 7}\nx^2=4\ny^2=x^2+5");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(-2, r.Store!.GetVariable("x"), 1e-6);
        Assert.Equal(3, r.Store.GetVariable("y"), 1e-6);
        r = LseEngine.Run("{$GUESS x = a, a = x}\nx^2=4\na^2=9");
        Assert.True(r.Succeeded, r.FailureMessage);
    }

    [Fact]
    public void Links_survive_saving_as_EES_and_editing_the_file()
    {
        var doc = new EesDocument { EquationsText = "x^2=4\r\ns=-3\r\nlo=-10" };
        doc.Variables.AddRange(new[] { new EesVariableInfo { Name = "x", GuessFrom = "s", LowerFrom = "lo", UpperBound = 50 }, new EesVariableInfo { Name = "s" }, new EesVariableInfo { Name = "lo" } });
        var read = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(doc));
        var x = read.Variables.Single(v => v.Name == "x");
        Assert.Equal(("s", "lo", null, 50.0), (x.GuessFrom, x.LowerFrom, x.UpperFrom, x.UpperBound));
        var solved = LseEngine.Run(read.ToLseSource());
        Assert.True(solved.Succeeded, solved.FailureMessage);
        Assert.Equal(-2, solved.Store!.GetVariable("x"), 1e-6);

        x.SetEntries("lo", "-infinity", "s");
        var again = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(read)).Variables.Single(v => v.Name == "x");
        Assert.Equal(("lo", null, null, "s"), (again.GuessFrom, again.LowerFrom, again.LowerBound, again.UpperFrom));
        x.SetEntries("2.5", "", "inf");
        again = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(read)).Variables.Single(v => v.Name == "x");
        Assert.Equal((null, 2.5, false), (again.GuessFrom, again.GuessValue, again.HasLimits));
    }

    [Fact]
    public void Resetting_the_guesses_leaves_limits_that_are_the_name_of_a_variable()
    {
        var options = new LseRunOptions { SolverSettings = new LibreSolvE.Core.Evaluation.SolverSettings() };
        options.SolverSettings.SetGuessValue("x", 9);
        options.SolverSettings.SetSources("x", null, "lo", null);
        var session = new LibreSolvE.Core.Session.ModelSession(new EesDocument { EquationsText = "cos(x)=0\nlo=7\n$UnitSystem Rad" }, "model.lse", options);
        session.ResetGuesses();
        Assert.True(session.Solve().Succeeded);
        Assert.True(session.Solution!.Store!.GetVariable("x") >= 7);
    }

    [Fact]
    public void An_entry_must_be_a_number_or_a_name_and_the_guess_within_the_limits()
    {
        var x = new EesVariableInfo { Name = "x", GuessValue = 1.23456789 };
        x.SetEntries("1.23457", "", "");
        Assert.Equal(1.23456789, x.GuessValue);
        Assert.Throws<FormatException>(() => x.SetEntries("2*s", "", ""));
        Assert.Throws<FormatException>(() => x.SetEntries("5", "6", "7"));
        Assert.Equal(1.23456789, x.GuessValue);
    }

    [Theory]
    [InlineData(300, 0.07169)]      // IAPWS R1-76, table 1
    [InlineData(473.15, 0.03767)]   // also the example in EES's help
    public void Surface_tension_of_water_is_the_IAPWS_one(double t, double expected) =>
        Assert.Equal(expected, RealFluidLibrary.TryGet("WATER", out var water) ? water.SurfaceTension(t) : 0, 1e-5);
}
