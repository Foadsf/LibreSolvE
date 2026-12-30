using LibreSolvE.Core;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>$VarInfo as EES's help describes it.</summary>
public class VariableDirectiveTests
{
    private static LseExecutionResult Solve(string model)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        return r;
    }

    [Fact]
    public void Units_and_alternate_units_as_in_the_first_example_of_EES()
    {
        var r = Solve("$UnitSystem SI C kPa kJ mass\nT=100 [C]\nP=50 [kPa]\n$VarInfo h Units='kJ/kg'  AltUnits='Btu/lb_m'\nh=enthalpy(Steam,T=T,P=P)");
        Assert.Equal(2682, r.Store!.GetVariable("h"), 1.0);
        Assert.Equal("kJ/kg", r.Store.GetUnit("h"));
        string other = VariableLook.In(r, null)("h").Alternate!;
        Assert.EndsWith("[Btu/lb_m]", other);
        Assert.Equal(1153, double.Parse(other.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture), 1.0);
    }

    [Fact]
    public void A_name_with_empty_brackets_stands_for_the_whole_array_also_in_a_procedure()
    {
        var r = Solve("Procedure Calct(N:T[1..100])\n$VarInfo T[] Units='K'\nT[1]=300 [K]\nDuplicate i=2,N\nT[i]=T[i-1]+1 [K]\nEnd\nEnd\n$VarInfo T[] Units='K'\nN=24\nCall Calct(N:T[1..N])");
        Assert.Equal(323, r.Store!.GetVariable("T[24]"), 1e-9);
        Assert.All(Enumerable.Range(1, 24), i => Assert.Equal("K", r.Store.GetUnit($"T[{i}]")));
        r = Solve("$VarInfo x[] guess=-3 units='m'\nduplicate i=1,3\nx[i]^2=i\nend\nx_1^2=4");
        Assert.All(Enumerable.Range(1, 3), i => Assert.Equal((-Math.Sqrt(i), "m"), (Math.Round(r.Store!.GetVariable($"x[{i}]"), 9) is var v && Math.Abs(v + Math.Sqrt(i)) < 1e-8 ? -Math.Sqrt(i) : v, r.Store.GetUnit($"x[{i}]"))));
        Assert.Equal(2, r.Store!.GetVariable("x_1"), 1e-8);
    }

    [Fact]
    public void Expressions_give_the_guess_and_the_limits_as_in_the_third_example()
    {
        var r = Solve("a=2\n$varinfo x  Lower=a-10  Guess=a  Upper=a+10\nx=y^2+2\ny=x^3-362");
        Assert.InRange(r.Store!.GetVariable("x"), -8, 12);
        Assert.Equal(r.Store.GetVariable("x"), Math.Pow(r.Store.GetVariable("y"), 2) + 2, 1e-6);
    }

    [Theory]
    [InlineData("$VarInfo x guess=a*2+1\nsin(x)=0\na=9", 6)]                       // guess 19
    [InlineData("$VarInfo x upper=a+1, lower=a-1 guess=a\nsin(x)=0\na=9.5", 3)]   // any order, commas
    [InlineData("sin(x)=0\na^3+a=1010.0\n$VarInfo x guess=2*a-1", 6)]            // a is itself solved
    [InlineData("$VarInfo x guess=b[1]+b[2]\nsin(x)=0\nb[1]=10\nb[2]=9", 6)]
    [InlineData("$VarInfo x guess=max(18.9,2)\nsin(x)=0", 6)]
    public void The_solver_starts_from_the_value_of_the_expression(string model, int halfTurns)
        => Assert.Equal(halfTurns * Math.PI, Solve(model).Store!.GetVariable("x"), 1e-6);

    [Theory]
    [InlineData("$VarInfo x Guess=300 [K]\nx^2=90000", "K")]
    [InlineData("$VarInfo x Guess=300 [K] Units='C'\nx^2=90000", "C")]
    [InlineData("u$='kPa'\n$VarInfo x units=u$\nx=3", "kPa")]
    [InlineData("$VarInfo x units=u$\nx=3\nu$=concat$('k','Pa')", "kPa")]
    [InlineData("$VarInfo x[1..2] units='m'\nx[1]=1\nx[2]=2", null)]
    [InlineData("$VarInfo x Key='guess=5 units=''s''' Units='m' // units='s'\nx=3", "m")]
    [InlineData("$VarInfo x AltUnits='ft'\nx=3", "")]
    public void Units_come_from_a_text_a_text_variable_or_a_number(string model, string? unit)
    {
        var store = Solve(model).Store!;
        if (unit == null) Assert.Equal(("m", "m"), (store.GetUnit("x[1]"), store.GetUnit("x[2]")));
        else Assert.Equal(unit, store.GetUnit("x"));
    }

    [Theory]
    [InlineData("$VarInfo x[] guess=-3 units=K\n$VarInfo x[1] guess=3 units=C", 2, "C")]
    [InlineData("$VarInfo x[1] guess=3 units=C\n$VarInfo x[] guess=-3 units=K", -2, "K")]
    [InlineData("$VarInfo x[] guess=-3 units=K\n$VarInfo x[1] key='shown'", -2, "K")]
    [InlineData("$VarInfo x[] lower=0 upper=9\n$VarInfo x[1] guess=-3 lower=-9 upper=0", -2, null)]
    public void The_last_directive_counts_also_beside_one_for_the_whole_array(string directives, double expected, string? unit)
    {
        var r = LseEngine.Run(directives + "\nx[1]^2=4\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(expected, r.Store!.GetVariable("x[1]"), 1e-6);
        if (unit != null) Assert.Equal(unit, r.Store.GetUnit("x[1]"));
    }

    [Fact]
    public void An_entry_that_is_no_expression_is_an_error()
    {
        var r = LseEngine.Run("$VarInfo x guess=2*(\nx=3");
        Assert.False(r.Succeeded);
        Assert.Contains("2*(", r.FailureMessage);
    }

    [Fact]
    public void Units_in_a_directive_are_kept_in_a_solution_in_SI()
    {
        var options = new LseRunOptions { AutoUnits = true };
        var r = LseEngine.Run("$VarInfo p[] Units='kPa'\n$VarInfo q Guess=2 [bar]\np[1]=2 [bar]\nq=p[1]", options);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal((200, "kPa"), (Math.Round(r.Store!.GetVariable("p[1]"), 9), r.Store.GetUnit("p[1]")));
        Assert.Equal((2, "bar"), (Math.Round(r.Store.GetVariable("q"), 9), r.Store.GetUnit("q")));
    }

    [Theory]
    [InlineData("F1", 1234.567, "1234.6")]
    [InlineData("f0", 2.6, "3")]
    [InlineData("N3", 1234.567, "1230")]
    [InlineData("N5", 0.00123456, "0.0012346")]
    [InlineData("N4", 9.99996, "10.00")]
    [InlineData("N3", 1.5e12, "1.50E+12")]
    [InlineData("T1", 13.5, "13:30")]
    [InlineData("TS", 13.504167, "13:30:15")]
    [InlineData("D", 46385, "2026-12-29")]
    [InlineData("D1", 46385.75, "29/12/2026")]
    [InlineData("D4", 46385, "12/29/26")]
    [InlineData("D7", 46385, "29 December 2026")]
    [InlineData("D9", 36526, "2000-1-1")]
    [InlineData("H", 5, null)]
    [InlineData("D12", 5, null)]
    [InlineData("E3", 1234.567, "1.235E+03")]
    [InlineData("G4", 12345.67, "12.35E+03")]
    [InlineData("G4", 999.96, "1.000E+03")]
    [InlineData("G3", 0.000123456, "123E-06")]
    [InlineData("G3", -1.5, "-1.50E+00")]
    [InlineData("T3", 1.5, "1:30:00")]
    [InlineData("T3", 25.999999, "26:00:00")]
    [InlineData("A", 1.5, null)]
    public void Display_formats(string format, double value, string? shown) => Assert.Equal(shown, VariableLook.Format(value, format));

    [Fact]
    public void Style_and_key_reach_the_solution_window()
    {
        var look = VariableLook.In(Solve("$VarInfo x Display=F1 Style=Bold Key='the answer'\nx=2.04\ny=1"), null);
        Assert.Equal(("2.0", true, false, "the answer"), (look("x").Value, look("x").Bold, look("x").Boxed, look("x").Key));
        Assert.Equal((null, null), (look("y").Value, look("y").Key));
    }

    [Fact]
    public void A_file_keeps_its_units_beside_directives_about_something_else()
    {
        var doc = new EesDocument { EquationsText = "$VarInfo x guess=2\r\n$VarInfo z[1] units='s'\r\nx=3\r\nz[1]=1" };
        doc.Variables.AddRange(new[] { new EesVariableInfo { Name = "x", Units = "m" }, new EesVariableInfo { Name = "z[1]", Units = "h" } });
        var store = Solve(doc.ToLseSource()).Store!;
        Assert.Equal(("m", "s"), (store.GetUnit("x"), store.GetUnit("z[1]")));
    }

    /// <summary>The numbers that EES has for its formats, as its Variable Info window reads them.</summary>
    [Theory]
    [InlineData(0, 3, "E3")]
    [InlineData(1, 2, "F2")]
    [InlineData(2, 0, "H")]
    [InlineData(3, 3, "")]
    [InlineData(3, 5, "A5")]
    [InlineData(5, 4, "G4")]
    [InlineData(6, 0, "T")]
    [InlineData(7, 4, "N4")]
    [InlineData(8, 8, "D8")]
    public void The_formats_have_the_numbers_of_EES(byte style, byte digits, string text)
    {
        Assert.Equal(text, LibreSolvE.Core.Formatting.DisplayFormat.Say((style, digits)));
        Assert.True(LibreSolvE.Core.Formatting.DisplayFormat.TryRead(text, out var format));
        Assert.Equal((style, digits), format);
    }

    [Fact]
    public void A_hidden_variable_is_left_out_of_the_solution()
    {
        var look = VariableLook.In(Solve("$VarInfo x Display=H\nx=2\ny=1"), null);
        Assert.True(look("x").Hidden);
        Assert.False(look("y").Hidden);
    }
}
