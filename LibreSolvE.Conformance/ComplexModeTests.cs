using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>$Complex On and the other directives that change how a model is read or solved.</summary>
public class ComplexModeTests
{
    private static LseExecutionResult Run(string text, LseRunOptions? options = null)
    {
        var r = LseEngine.Run(text, options);
        Assert.True(r.Succeeded, r.FailureMessage);
        return r;
    }

    private static void Is(LseExecutionResult r, string name, double re, double im)
    {
        Assert.Equal(re, r.Store!.GetVariable(name + "_r"), 1e-6);
        Assert.Equal(im, r.Store!.GetVariable(name + "_i"), 1e-6);
        Assert.Equal(re, r.Store!.GetVariable(name), 1e-6);
    }

    [Theory]
    [InlineData("deg")]
    [InlineData("rad")]
    public void Polar_numbers_keep_the_unit_that_is_written(string angles)
    {
        // The four ways of EES's help to write the same number.
        var r = Run($"$Complex On\n$UnitSystem SI C kPa kJ mass {angles}\nY1=2 + 3 * i\nY2=3.605551275 < 56.30993247deg\nY3=3.605551275*cis(56.30993247deg)\nY4=3.605551275 <0.9827937232rad\nY5=5<(-30deg)\nV=100 [V] <0deg");
        foreach (string y in new[] { "Y1", "Y2", "Y3", "Y4" }) Is(r, y, 2, 3);
        Is(r, "Y5", 5 * Math.Cos(Math.PI / 6), -2.5);
        Is(r, "V", 100, 0);
    }

    [Fact]
    public void Loops_arrays_and_sums_work_with_complex_numbers()
    {
        var r = Run("$Complex On\nN=4\nduplicate k=1,N\n X[k]=k+k^2*i\n Y[k]^2=X[k]\nend\nS=sum(X[1..N])\nT=sum(X[k]*i,k=1,N)");
        Assert.Equal(10, r.Store!.GetVariable("S_r"), 1e-9);
        Assert.Equal(30, r.Store.GetVariable("S_i"), 1e-9);
        Is(r, "T", -30, 10);
        double re = r.Store.GetVariable("Y_r[3]"), im = r.Store.GetVariable("Y_i[3]");
        Assert.Equal(3, re * re - im * im, 1e-6);
        Assert.Equal(9, 2 * re * im, 1e-6);
    }

    [Fact]
    public void A_part_can_be_set_by_its_name_and_j_can_be_the_unit()
    {
        var r = Run("$Complex On j\nomega_i=0\nomega_r=3\nZ=R+omega*L*j\nR=4\nL=2\nI=10/Z\nm=abs(I)");
        Is(r, "Z", 4, 6);
        Is(r, "I", 40.0 / 52, -60.0 / 52);
        Is(r, "m", 10 / Math.Sqrt(52), 0);
    }

    [Fact]
    public void Procedures_get_real_parts_and_a_subprogram_can_be_complex_in_a_real_model()
    {
        var r = Run("procedure p(a,b:c,d)\nc=a+b\nd=a*b\nend\n$Complex On\nx=3+4*i\ncall p(x_r,x_i:q_r,q_i)\nq2=q^2\ncall p(1,2:e,f)\ng=e*i");
        Is(r, "q2", 49 - 144, 2 * 7 * 12);
        Is(r, "g", 0, 3);
        r = Run("subprogram cmul(a_r,a_i,b_r,b_i:c_r,c_i)\n$Complex On\nc=a*b/(1+0*i)\nend\ncall cmul(1,2,3,4:u,v)\nw=u+v\ni=7");
        Assert.Equal(-5, r.Store!.GetVariable("u"), 1e-9);
        Assert.Equal(10, r.Store.GetVariable("v"), 1e-9);
        Assert.Equal(7, r.Store.GetVariable("i"), 1e-9);
    }

    [Fact]
    public void Elementary_functions_and_properties_work_in_complex_models()
    {
        var r = Run("$Complex On\n$UnitSystem SI C kPa kJ mass rad\na=sin(1+i)\nb=arcsin(a)\nc=ln(-1)\nd=arctanh(tanh(0.3+0.2*i))\nT=50\nh=enthalpy(Water,T=T,P=101)\ng=if(T,20,1,2*i,3*i)\ne=min(3,2)\nk=2*i*convert(kJ/kg,m^2/s^2)");
        Is(r, "b", 1, 1);
        Is(r, "c", 0, Math.PI);
        Is(r, "d", 0.3, 0.2);
        Is(r, "g", 0, 3);
        Is(r, "e", 2, 0);
        Is(r, "k", 0, 2000);
        Assert.Equal(209.4, r.Store!.GetVariable("h"), 0.1);
    }

    [Fact]
    public void Units_are_checked_in_the_equations_as_they_are_written()
    {
        var good = Run("$Complex On\nV=3 [V]+4 [V]*i\nR=2 [ohm]\nI_1=V/R");
        Assert.False(good.UnitReport!.HasDimensionErrors);
        Assert.Equal("A", good.Store!.GetUnit("I_1_r"));
        var bad = Run("$Complex On\nV=3 [V]+4 [V]*i\nT=5 [K]\nx=V+T");
        Assert.True(bad.UnitReport!.HasDimensionErrors);
    }

    /// <summary>The columns of a table may be the parts, or X itself, which then is real.</summary>
    [Fact]
    public void Tables_run_in_complex_mode()
    {
        const string model = "$Complex On\n$Real w\nZ=R+w*0.1*i\nR=1\nm=abs(Z)";
        foreach (string column in new[] { "w_r", "w" })
        {
            var table = new EesParametricTable { Name = "T" };
            table.Columns.AddRange(new[] { column, "Z_i", "m" });
            foreach (double w in new[] { 10.0, 20.0 }) { table.Rows.Add(new[] { w, double.NaN, double.NaN }); table.IsInput.Add(new[] { true, false, false }); table.Text.Add(new string?[3]); }
            var solved = ParametricTableSolver.Solve(EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes(model)), "model.ees", table);
            Assert.Equal(2, solved.ConvergedRuns);
            Assert.Equal(2.0, solved.Rows[1]["Z_i"], 1e-9);
            Assert.Equal(Math.Sqrt(5), solved.Rows[1]["m"], 1e-9);
        }
    }

    [Fact]
    public void Trace_writes_the_iterations_to_a_Lookup_table()
    {
        var tables = new LookupTableStore();
        Run("$Trace /50 x, y, z\nx^3+y^2=77\nx/(y^2+1)=x+y\nz=x+y", new LseRunOptions { LookupTables = tables });
        Assert.True(tables.TryGetTable("TRACE", out var trace));
        Assert.Equal(new[] { "x", "y", "z" }, trace.Columns);
        Assert.InRange(trace.Rows.Count, 3, 50);
        Assert.NotEqual(trace.Rows[0][0], trace.Rows[^1][0]);
        Assert.Equal(Math.Cbrt(77), trace.Rows[^1][0], 1e-6);
    }

    [Fact]
    public void European_separators_are_read_after_Keyboard_EU()
    {
        var r = Run("$Keyboard EU\nx=max(1,5;2,5)  \"a, b; c\"\na$='1,5;2'\nX[1;2]=3,25 {1,2;}\n$Keyboard US\ny=max(1.5,3)");
        Assert.Equal(2.5, r.Store!.GetVariable("x"));
        Assert.Equal(3, r.Store.GetVariable("y"));
        Assert.Equal(3.25, r.Store.GetVariable("X[1,2]"));
        Assert.Equal("1,5;2", r.Store.GetStringVariable("a$"));
    }

    [Fact]
    public void MaxCalls_freezes_a_function_that_switches_back_and_forth()
    {
        const string body = "if x<2 then\nf:=3\nelse\nf:=1\nendif\nend\ny=f(y)+0*y";
        Assert.False(LseEngine.Run("function f(x)\n" + body).Succeeded);
        Assert.True(LseEngine.Run("function f(x)\n$MaxCalls=5\n" + body).Succeeded);
    }

    [Fact]
    public void Input_asks_for_a_value_which_counts_as_an_equation()
    {
        var asked = new List<string>();
        var answers = new Queue<string>(new[] { "x1", "3", "R134a", "4", "R32" });
        var session = new ModelSession(EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes("$Input x\n$INPUT R$\\Enter a refrigerant name\ny=x^2\nM=molarmass(R$)")), "model.ees")
        { AskValue = (name, prompt, last) => { asked.Add($"{name}|{prompt}|{last}"); return answers.TryDequeue(out var a) ? a : null; } };
        var first = session.Solve();
        Assert.True(first.Succeeded, first.FailureMessage);
        Assert.Equal(9, first.Store!.GetVariable("y"), 1e-9);
        Assert.Equal(new[] { "x|Enter a value for x|", "x|'x1' is not a number. Enter a value for x|", "R$|Enter a refrigerant name|" }, asked);
        Assert.Equal(16, session.Solve().Store!.GetVariable("y"), 1e-9);
        Assert.Equal("x|Enter a value for x|3", asked[3]);
        Assert.Equal("No value was entered for x.", Assert.Throws<InvalidOperationException>(() => session.Solve()).Message);
    }

    [Fact]
    public void Directives_say_how_the_solution_is_shown()
    {
        var shown = DisplayDirectives.Of(Run("$ShowWindow Parametric W$\nW$='Table 2'\n$HideWindow Warnings\n$Arrays Off\n$SumRow On\nx=1"));
        Assert.Equal(("Parametric", "Table 2", true, true), (shown.Window, shown.Tab, shown.SumRow, shown.ArraysInSolution));
        Assert.Contains("Warnings", shown.Hidden);
        Assert.Equal(1, shown.IndexIn(new[] { "Table 1", "table 2" }));
        Assert.Equal(1, DisplayDirectives.Of(Run("$ShowWindow Plot 2\nx=1")).IndexIn(new[] { "a", "b" }));
        var none = DisplayDirectives.Of(Run("x=1"));
        Assert.Equal((null, null, false, null), (none.Window, none.Tab, none.SumRow, none.ArraysInSolution));
        Assert.Equal(new[] { ("Alpha", 2), ("zeta", 0) }, Bookmarks.In("$Bookmark zeta\nx=1\n$bookmark Alpha \"first\"\ny=2").Select(b => (b.Name, b.Line)));
    }

    [Fact]
    public void SumRow_adds_the_sums_of_a_table()
    {
        var table = new EesParametricTable { Name = "T" };
        table.Columns.AddRange(new[] { "x", "y" });
        foreach (double x in new[] { 1.0, 2.0 }) { table.Rows.Add(new[] { x, double.NaN }); table.IsInput.Add(new[] { true, false }); table.Text.Add(new string?[2]); }
        string Text(string model) => TextGrid.Of(ParametricTableSolver.Solve(EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes(model)), "model.ees", table));
        Assert.Matches(@"Sum\s+3\s+5\s*$", Text("$SumRow On\ny=x^2"));
        Assert.DoesNotContain("Sum", Text("y=x^2"));
    }

    [Fact]
    public void An_unknown_directive_is_reported()
    {
        var r = Run("$Fooobar x\n$Bookmark here, there\n$Allow '//'\na$='http://x.y'\ny=1");
        Assert.Contains(r.Notes, n => n.Contains("$Fooobar"));
        Assert.DoesNotContain(r.Notes, n => n.Contains("$Bookmark") || n.Contains("$Allow"));
        Assert.Equal("http://x.y", r.Store!.GetStringVariable("a$"));
    }
}
