using System.Globalization;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;

namespace LibreSolvE.Conformance;

/// <summary>One call of each mathematical, text and table function in EES's help, with the value its definition gives.</summary>
public class EesFunctionTests
{
    [Fact]
    public void A_procedure_sees_what_another_wrote_to_a_table_and_the_common_variables()
    {
        // Results of a CALL are kept for its other outputs. They must not outlive the table cell or $Common variable they came from.
        var r = LseEngine.Run("procedure write(k:w)\nLookup('T',1,'A')=k\nw=k\nend\nprocedure read(x,w:a,b)\n$Common c\na=x*Lookup('T',1,'A')+c\nb=2*a\nend\nk^3+k=30\ncall write(k:w)\nc=k+1\ncall read(2,w:a,b)\ncall read(2,w:a2,b2)");
        Assert.True(r.Succeeded, r.FailureMessage);
        var s = r.Store!;
        Assert.Equal(3, s.GetVariable("k"), 1e-8);
        Assert.Equal(10, s.GetVariable("a"), 1e-7);
        Assert.Equal(20, s.GetVariable("b"), 1e-7);
        Assert.Equal(20, s.GetVariable("b2"), 1e-7);
    }

    [Theory]
    [InlineData("function g(x)\n$Common c\ng=x+c\nend\nfunction f(x)\nf=2*g(x)\nend\ny=f(1)\nc^3+c=30", 8)]                          // nested: c still comes from the main program
    [InlineData("procedure p(x:y)\n$Common c, none\ny=x+c\nend\ncall p(1:y)\nc^3+c=30", 4)]                                          // 'none' is not in the main program
    [InlineData("procedure p(x:y)\n$Common c\ny=x+c\nend\ncall p(1:y)\nc=y/2+1", 4)]                                                 // in both directions: solved together
    [InlineData("function f(x)\n$Common B[1..2]\nf=x+B[1]+B[2]\nend\ny=f(1)\nB[1]=B[2]-1\nB[2]^3+B[2]=30", 6)]
    [InlineData("subprogram s(x:z)\nz^3+z=x\nend\nfunction g(x)\n$Common c\ng=x*c\nend\nprocedure p(x:y)\ncall s(x:z)\ny=g(z)\nend\ncall p(30:y)\nc+ln(c)=2", 4.671436796992834)]
    public void A_call_waits_for_its_common_variables(string model, double y)
    {
        var r = LseEngine.Run(model);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(y, r.Store!.GetVariable("y"), 1e-6);
    }

    [Fact]
    public void The_variables_of_an_unsolved_model_are_known()
        => Assert.Equal(new[] { "cp", "m", "Q" }, LseEngine.Run("cp=4.18\nQ=m*cp*10").VariableNames);

    [Fact]
    public void Uncertainties_can_be_used_in_equations()
    {
        const string model = "x=3\nz=2\ny=x^2*z\nU=UncertaintyOf(y)\nUx=UncertaintyOf(x)\nq=y+1\nUq=UncertaintyOf(q)\n$IF Uncertainty\nPD=Uncert.ParDif(y,x)\nPC=Uncert.Percent(y,x)\n$ENDIF";
        var session = new LibreSolvE.Core.Session.ModelSession(LibreSolvE.Core.IO.EesBinaryCodec.ReadBytes(System.Text.Encoding.UTF8.GetBytes(model)), "model.ees");
        Assert.Equal(0, session.Solve().Store!.GetVariable("U"));
        var results = session.Propagate(new[] { "y" }, LibreSolvE.Core.Analysis.InputUncertainty.ParseList("x=0.1, z=0.2"));
        Assert.Single(results);
        var s = session.Solution!.Store!;
        double u = Math.Sqrt(1.2 * 1.2 + 1.8 * 1.8);
        Assert.Equal(u, s.GetVariable("U"), 1e-6);
        Assert.Equal(u, s.GetVariable("Uq"), 1e-6);
        Assert.Equal(0.1, s.GetVariable("Ux"), 1e-12);
        Assert.Equal(12, s.GetVariable("PD"), 1e-6);
        Assert.Equal(100 * 1.44 / (u * u), s.GetVariable("PC"), 1e-5);
        Assert.Contains("only in Uncertainty Propagation", LseEngine.Run("x=1\ny=x\nz=Uncert.ParDif(y,x)").FailureMessage);
    }

    [Theory]
    [InlineData("procedure p(x:y)\nif x>5 then call warning('just so')\ny=x\nend\ncall p(6:y)", "just so")]
    [InlineData("function f(x)\nif x>5 then call warning('big XXXF1 value',x)\nf=x\nend\ny=f(6)", "big 6.0 value")]
    [InlineData("$UnitSystem SI C kPa kJ mass\nprocedure p(x:y)\ny=viscosity(R113,T=x,x=0)\nend\ncall p(20:y)", "estimate")]
    public void What_a_procedure_warns_of_is_shown(string model, string note)
        => Assert.Contains(LseEngine.Run(model).Notes, n => n.Contains(note));

    [Fact]
    public void Times_molecular_data_and_ammonia_water_composition()
    {
        var r = LseEngine.Run("$UnitSystem SI C kPa kJ mass\nt1=9:30:15\nt2=time('9:30:15 AM')\na=sigma_lj(CH4)*1e10\nb=ek_lj(CH4)\nd=dipole(R32)\ne=dipole(Nitrogen)\nh=enthalpy(NH3H2O,T=50,P=1000,x=0.7)\nx=massfraction(NH3H2O,T=50,P=1000,h=h)");
        Assert.True(r.Succeeded, r.FailureMessage);
        var s = r.Store!;
        Assert.Equal(9 + 30 / 60.0 + 15 / 3600.0, s.GetVariable("t1"), 1e-9);
        Assert.Equal(s.GetVariable("t2"), s.GetVariable("t1"), 1e-6);
        Assert.InRange(s.GetVariable("a"), 3.6, 3.9);      // Hirschfelder et al.: 3.8 and 149 K
        Assert.InRange(s.GetVariable("b"), 140, 180);
        Assert.Equal(1.97, s.GetVariable("d"));
        Assert.Equal(0, s.GetVariable("e"));
        Assert.Equal(0.7, s.GetVariable("x"), 1e-8);
    }

    private static LookupTableStore Tables()
    {
        var store = new LookupTableStore();
        var matrix = new LookupTable("L", new[] { "A", "B", "C" });
        foreach (var row in new[] { new[] { double.NaN, 10.0, 20.0 }, new[] { 1.0, 5, 6 }, new[] { 2.0, 7, 9 }, new[] { 3.0, 11, 15 } }) matrix.Rows.Add(row);
        var squares = new LookupTable("Q", new[] { "X", "Y" });
        for (int x = 0; x <= 4; x++) squares.Rows.Add(new double[] { x, x * x });
        store.AddTable(matrix);
        store.AddTable(squares);
        return store;
    }

    private static readonly string[] Calls =
    {
        "y=ABS(-2) ## 2",
        "$COMPLEX ON\ny=ANGLE(3+4*i) ## 53.1301",
        "$COMPLEX ON\ny=ANGLEDEG(1+1*i) ## 45",
        "$COMPLEX ON\ny=ANGLERAD(1+1*i) ## 0.785398",
        "y=ARCCOS(0.5) ## 60",
        "y=ARCCOSH(2) ## 1.316958",
        "y=ARCSIN(0.5) ## 30",
        "y=ARCSINH(1) ## 0.8813736",
        "y=ARCTAN(1) ## 45",
        "y=ARCTANH(0.5) ## 0.5493061",
        "X[1]=1\nX[2]=2\nX[3]=6\ny=AVERAGE(X[1..3]) ## 3",
        "y=AVGLOOKUP('Q','Y') ## 6",
        "y=AVGLOOKUP('Q','Y',2,3) ## 2.5",
        "y=SUMLOOKUP('Q','Y',2,3) ## 5",
        "y=MAXLOOKUP('Q','Y',1,3) ## 4",
        "y=MINLOOKUP('Q','Y',2,3) ## 1",
        "y=STDDEVLOOKUP('Q','Y') ## 6.595453",
        "y=BESSEL_J0(1) ## 0.7651977",
        "y=BESSEL_J1(1) ## 0.4400506",
        "y=BESSEL_I0(1) ## 1.266066",
        "y=BESSEL_I1(1) ## 0.5651591",
        "y=BESSEL_K0(1) ## 0.4210244",
        "y=BESSEL_K1(1) ## 0.6019072",
        "y=BESSEL_Y0(1) ## 0.08825696",
        "y=BESSEL_Y1(1) ## -0.7812128",
        "y=BESSELJ(2,1) ## 0.1149035",
        "y=BESSELI(2,1) ## 0.1357477",
        "y=BESSELK(2,1) ## 1.624839",
        "y=BESSELY(2,1) ## -1.650683",
        "y=CEIL(1.2) ## 2",
        "y=CHI_SQUARE(2,2) ## 0.6321206",
        "y=CONVERT(m,ft) ## 3.28084",
        "y=CONVERTTEMP(C,K,25) ## 298.15",
        "y=COS(60) ## 0.5",
        "y=COSH(1) ## 1.543081",
        "y=DATE('01/01/2000') ## 36526",
        "y=DIFFERENTIATE('Q','Y','X',X=2) ## 4",
        "y=DIFFERENTIATE1('Q','Y','X',X=1.5) ## 3",
        "y=DIFFERENTIATE2('Q','Y','X',X=1.5) ## 3",
        "y=ERF(1) ## 0.8427008",
        "y=ERFC(1) ## 0.1572992",
        "y=EXP(1) ## 2.718282",
        "y=FACTORIAL(5) ## 120",
        "y=FACTORIAL(-1) ## 1",
        "y=FLOOR(1.8) ## 1",
        "y=GAMMA_(5) ## 24",
        "y=IF(1,2,5,6,7) ## 5",
        "y$=IF$(1,2,'a','b','c') ## a",
        "$COMPLEX ON\nw=3+4*i\nq=IMAG(w)\nr=REAL(w)\ny=MAGNITUDE(w) ## 5",
        "y=INTEGRAL(x,x,0,2) ## 2",
        "f=INTEGRAL(2*t,t,0,3,0.01)\n$IntegralTable t:0.5, f\ny=INTEGRALVALUE(2,f) ## 4",
        "f=INTEGRAL(2*t,t,0,3,0.01)\n$IntegralTable t:0.5, f\ny=INTEGRALVALUE(2,'f') ## 4",
        "y=INTERPOLATE('Q','X','Y',X=2.5) ## 6.25",
        "y=INTERPOLATE1('Q','X','Y',X=2.5) ## 6.5",
        "y=INTERPOLATE2('Q','X','Y',X=2.5) ## 6.25",
        "y=INTERPOLATE3('Q','X','Y',X=2.5) ## 6.25",
        "y=INTERPOLATE2DM('L',10,1.5) ## 6",
        "y=INTERPOLATE2DM('L',15,2) ## 8",
        "y=LN(10) ## 2.302585",
        "y=LOG10(1000) ## 3",
        "y=LOOKUP('Q',3,'Y') ## 4",
        "y=LOOKUP('Q',2.5,2) ## 2.5",
        "y=LOOKUP('L',2,2.5) ## 5.5",
        "y=LOOKUPCELLEMPTY('L',1,1) ## 0",
        "y=LOOKUPCOL('L',3,8) ## 2.5",
        "y=LOOKUPCOL1('L',1,15) ## 2.5",
        "y=LOOKUPROW('Q','Y',9) ## 4",
        "y=LOOKUPROW1('L','A',1.5) ## 2.5",
        "y=LOOKUPROW1('L',1,1.5) ## 2.5",
        "y=LOOP# ## 1",
        "$COMPLEX ON\ny=MAGNITUDE(3+4*i) ## 5",
        "y=MAX(1,5,2) ## 5",
        "y=MIN(4,1,2) ## 1",
        "y=MOD(7,4) ## 3",
        "y=NARRAYROWS('Main') ## 0",
        "X[1..4]=[1,2,3,4]\ny=NARRAYROWS('Main') ## 4",
        "X[1..4]=[1,2,3,4]\ny=NARRAYCOLUMNS('Main') ## 1",
        "y=NLOOKUPCOLUMNS('Q') ## 2",
        "y=NLOOKUPROWS('Q') ## 5",
        "y=PI ## 3.141593",
        "y=PRODUCT(j,j=1,5) ## 120",
        "y=PROBABILITY(-1,1,0,1) ## 0.6826895",
        "$COMPLEX ON\ny=REAL(3+4*i) ## 3",
        "y=RGB(0,255,0) ## 65280",
        "y=ROUND(2.6) ## 3",
        "y=SIN(30) ## 0.5",
        "y=SIGN(-3) ## -1",
        "y=SINH(1) ## 1.175201",
        "y=SQRT(16) ## 4",
        "y=SQUAREWAVE(0.7,1,5,6) ## 6",
        "y=SQUAREWAVE(0.2,1,5,6) ## 5",
        "y=STDDEV(1,2,3,4) ## 1.290994",
        "y=STEP(0) ## 1",
        "y=STEP(-1) ## 0",
        "y=SUM(j^2,j=1,3) ## 14",
        "y=TAN(45) ## 1",
        "y=TANH(1) ## 0.7615942",
        "y=TRUNC(2.7) ## 2",
        "y=UNITSYSTEM('SI') ## 1",
        "y=UNITSYSTEM('kPa') ## 1",
        "y=UNITSYSTEM('C') ## 0",
        "y$=CHANGEFILEEXT$('MyFile.EES','.EES64') ## MyFile.EES64",
        "y$=CHR$(65) ## A",
        "y$=CONCAT$('ab','cd') ## abcd",
        "y$=COPY$('abcdef',2,3) ## bcd",
        "y$=LOOKUPCOLNAME$('Q',2) ## Y",
        "y$=LOWERCASE$('ABC') ## abc",
        "y$=UPPERCASE$('abc') ## ABC",
        "y$=SHORTFILENAME$('C:\\a\\b.EES') ## b.EES",
        "y$=STRING$(2.5) ## 2.5",
        "y=STRINGLEN('abcd') ## 4",
        "y=STRINGPOS('cd','abcd') ## 3",
        "y=STRINGVAL('2.5') ## 2.5",
        "y$=TRIM$('  ab ') ## ab",
        "x=5 [Btu/hr-ft^2-F]\ny$=UNITSOF$(x) ## Btu/hr-ft^2-F",
        "y$=UNITSYSTEM$('Temperature') ## K",
        "y=ACENTRICFACTOR(Water) ## 0.3443",
        "y=MOLARMASS_SOLN(PG,C=20) ## 21.26",
        "y$=PHASE$(Steam,T=400,P=100) ## superheated",
        "y$=FLUIDTYPE$(Steam) ## real",
        "y=SOUNDSPEED(Air,T=300) ## 347.2",
    };

    [Fact]
    public void EveryFunction_HasTheDefinedValue()
    {
        var wrong = new List<string>();
        foreach (string call in Calls)
        {
            var parts = call.Split(" ## ");
            var result = LseEngine.Run("$UnitSystem SI K kPa kJ mass deg\n" + parts[0], new LseRunOptions { LookupTables = Tables() });
            string actual = !result.Succeeded ? "failed: " + result.FailureMessage : result.Store!.HasStringVariable("y$") ? result.Store.GetStringVariable("y$") : result.Store.GetVariable("y").ToString("R", CultureInfo.InvariantCulture);
            bool same = actual == parts[1] || double.TryParse(actual, CultureInfo.InvariantCulture, out double a) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out double e) && Math.Abs(a - e) <= 1e-4 * Math.Max(1e-9, Math.Abs(e));
            if (!same) wrong.Add($"{parts[0]}: {actual}, not {parts[1]}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void FileFunctions()
    {
        string folder = Directory.CreateTempSubdirectory("lse-files-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "data.txt"), "a\nb\nc\n");
            var r = LseEngine.Run("e = FileExists('data.txt')\nm = FileExists('none.txt')\nn = NFileRows('data.txt')\nt = TimeStamp('data.txt')\nu = TimeStamp('none.txt')\nd$ = EESFileDir$", new LseRunOptions { BaseDirectory = folder });
            Assert.True(r.Succeeded, r.FailureMessage);
            Assert.Equal((1, 0, 3, -1), (r.Store!.GetVariable("e"), r.Store.GetVariable("m"), r.Store.GetVariable("n"), r.Store.GetVariable("u")));
            Assert.True(r.Store.GetVariable("t") > 0);
            Assert.StartsWith(folder, r.Store.GetStringVariable("d$"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TextEquations_InAnyOrder_AndNeverDroppedSilently()
    {
        var r = LseEngine.Run("a$ = Concat$(b$, '!')\nb$ = UpperCase$(c$)\nc$ = 'x'");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal("X!", r.Store!.GetStringVariable("a$"));
        foreach (string source in new[] { "a$ = NoSuchText$('x')", "a$ = Concat$(b$, 'x')" }) Assert.False(LseEngine.Run(source).Succeeded, source);
    }
}
