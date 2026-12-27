using System.Text;
using LibreSolvE.Core;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Conformance;

/// <summary>
/// The parts of the EES language that EES's own libraries use, and the files those libraries come in. The library files here are
/// written by the tests; expected property values are the worked examples in EES's help.
/// </summary>
public class EesLibraryAndLanguageTests
{
    private static LseRunResult Solve(string source, string? folder = null)
    {
        var result = LseRunner.Run(source, folder == null ? null : new LseRunOptions { BaseDirectory = folder });
        Assert.True(result.Succeeded, result.FailureMessage);
        return result;
    }

    private static double Value(string source, string variable, string? folder = null) => Solve(source, folder).Store!.GetVariable(variable);

    private static void Near(double expected, double actual, double relative = 1e-3) => Assert.InRange(actual, expected - Math.Abs(expected) * relative, expected + Math.Abs(expected) * relative);

    /// <summary>A folder with a Userlib folder that is removed again.</summary>
    private sealed class Library : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("lse-userlib-").FullName;
        public Library() => Directory.CreateDirectory(Path.Combine(Folder, "Userlib"));
        public void Text(string name, string source) => File.WriteAllText(Path.Combine(Folder, "Userlib", name), source);
        public void Bytes(string name, byte[] content) => File.WriteAllBytes(Path.Combine(Folder, "Userlib", name), content);
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private static byte[] NativeLibrary(string source)
    {
        byte[] text = Encoding.Latin1.GetBytes(source), file = new byte[0x23 + text.Length + 40];
        Encoding.ASCII.GetBytes("\u000b$SB2-X10.250").CopyTo(file, 0);
        BitConverter.GetBytes((uint)text.Length).CopyTo(file, 0x1F);
        text.CopyTo(file, 0x23);
        return file;
    }

    /// <summary>A .LKT file in the layout of EES 9 and later; a column has numbers or texts.</summary>
    private static byte[] NativeLookup(params (string Name, object[] Cells)[] columns)
    {
        var s = new MemoryStream();
        void Pad(string text, int size) { var b = new byte[size]; b[0] = (byte)text.Length; Encoding.Latin1.GetBytes(text).CopyTo(b, 1); s.Write(b); }
        Pad("W9.369", 16);
        s.Write(BitConverter.GetBytes((short)-columns.Length));
        s.Write(new byte[16]);
        int rows = columns[0].Cells.Length;
        s.Write(BitConverter.GetBytes((short)rows));
        foreach (var (name, cells) in columns)
        {
            Pad(name, 31);
            bool text = cells[0] is string;
            foreach (object cell in cells) { var b = new byte[10]; EesBinaryCodec.WriteFloat80(cell is double d ? d : 0, b, 0); s.Write(b); }
            foreach (object cell in cells) s.WriteByte((byte)(cell is -9999.0 ? 0 : 1));
            s.Write(new byte[] { (byte)(text ? 4 : 3), 3, 0 });
            if (!text) continue;
            foreach (string cell in cells) { s.Write(BitConverter.GetBytes(cell.Length + 1)); s.WriteByte((byte)cell.Length); s.Write(Encoding.Latin1.GetBytes(cell)); }
        }
        s.Write(new byte[8]);
        return s.ToArray();
    }

    private static readonly byte[] Unobtainium = NativeLookup(
        ("T\r[K]", new object[] { 200.0, 300.0, 400.0 }), ("rho", new object[] { 5000.0, 4900.0, -9999.0 }), ("c", new object[] { 0.4, 0.5, 0.6 }), ("k", new object[] { 10.0, 20.0, 30.0 }),
        ("u", new object[] { 40.0, 85.0, 140.0 }), ("s", new object[] { 0.2, 0.4, 0.6 }), ("E", new object[] { 200.0, 190.0, 180.0 }), ("beta", new object[] { 3e-5, 6e-5, 9e-5 }), ("IntK", new object[] { 0.0, 1500.0, 4000.0 }),
        ("ConstantID", new object[] { "MolarMass", "FreezingPt", "HHV" }), ("Constants", new object[] { 50.0, 1200.0, 1000.0 }));

    [Fact]
    public void Return_LeavesTheWholeFunction()
    {
        const string f = """
            FUNCTION f(x)
              f = 1
              IF (x > 0) THEN
                IF (x > 5) THEN
                  f = 2
                  RETURN
                ENDIF
                f = 3
              ENDIF
              f = f + 10
            END
            a = f(6)
            b = f(1)
            c = f(-1)
            """;
        var store = Solve(f).Store!;
        Assert.Equal((2, 13, 11), (store.GetVariable("a"), store.GetVariable("b"), store.GetVariable("c")));
    }

    [Fact]
    public void Goto_LeavesEnclosingBlocks()
        => Assert.Equal(15, Value("FUNCTION f(n)\n i = 0\n s = 0\n10: i = i + 1\n s = s + i\n IF (i < n) THEN\n  GOTO 10\n ENDIF\n f = s\nEND\ny = f(5)", "y"));

    [Fact]
    public void Rounding_IgnoresFloatingPointNoise()
        => Assert.Equal((16, 16, 16), (Value("y = Ceil(24*0.0254/0.0381)", "y"), Value("y = Floor(24*0.0254/0.0381)", "y"), Value("y = Trunc(24*0.0254/0.0381)", "y")));

    [Fact]
    public void KindsOfFluid()
    {
        var r = Solve("a = IsIdealGas('Steam')\nb = IsIdealGas('N2')\nc = IsIdealGas('Copper')\nd = IsIdealGas('PG')\nt$ = FluidType$('Steam')\nu$ = FluidType$('N2')");
        Assert.Equal((0, 1, -1, -2), (r.Store!.GetVariable("a"), r.Store.GetVariable("b"), r.Store.GetVariable("c"), r.Store.GetVariable("d")));
        Assert.Equal(("real", "ideal"), (r.Store.GetStringVariable("t$"), r.Store.GetStringVariable("u$")));
    }

    [Fact]
    public void KeywordsAsVariables_AndDoubledCommas()
        => Assert.Equal(9, Value("FUNCTION f(a,, b)\n AND = a + b\n END = AND*AND\n f = END\nEND\ny = f(1, 2)", "y"));

    [Fact]
    public void OwnUnitSystem_AppliesInsideTheFunctionOnly()
    {
        const string source = "FUNCTION f(T)\n$UnitSystem SI K Pa J mass\n f = Enthalpy(Steam, T=T, x=0)\nEND\n$UnitSystem SI C kPa kJ mass\na = f(373.15)\nb = Enthalpy(Steam, T=100, x=0)";
        var store = Solve(source).Store!;
        Near(419100, store.GetVariable("a"));
        Near(419.1, store.GetVariable("b"));
    }

    [Fact]
    public void Warnings_ReachTheResult_AndErrorsStopTheRun()
    {
        var r = Solve("FUNCTION f(x)\n f = x\n IF (x > 1) THEN CALL WARNING('x is XXXF1||too large', x)\nEND\ny = f(2)");
        Assert.Contains(r.FullResult!.Notes, n => n.Contains("x is 2.0") && n.Contains("too large"));
        var stopped = LseRunner.Run("FUNCTION f(x)\n f = x\n CALL ERROR('no such x')\nEND\ny = f(2)");
        Assert.False(stopped.Succeeded);
        Assert.Contains("no such x", stopped.FailureMessage);
    }

    [Fact]
    public void NativeLibraryFile_IsUsed_AndTakesPrecedenceOverBuiltIns()
    {
        using var library = new Library();
        library.Bytes("mine.LIB", NativeLibrary("FUNCTION helper(x)\n$Private\n helper = 2*x\nEND\nFUNCTION twice_plus(x)\n twice_plus = helper(x) + 1\nEND\nFUNCTION Ceil(x)\n Ceil = 77\nEND\n"));
        var store = Solve("a = twice_plus(3)\nb = Ceil(1.2)\n", library.Folder).Store!;
        Assert.Equal((7, 77), (store.GetVariable("a"), store.GetVariable("b")));
        Assert.Equal(5, Value("FUNCTION twice_plus(x)\n twice_plus = 5\nEND\na = twice_plus(3)\n", "a", library.Folder));      // the model's own definition wins
        Assert.False(LseRunner.Run("a = helper(3)\n", new LseRunOptions { BaseDirectory = library.Folder }).Succeeded);
    }

    [Fact]
    public void NativeLookupFile_NumbersTextsAndEmptyCells()
    {
        using var library = new Library();
        library.Bytes("Unobtainium.lkt", Unobtainium);
        var store = Solve("a = Interpolate('Unobtainium', 'T', 'c', T=250)\nc$ = 'c'\nb = Interpolate1('Unobtainium', 'T', c$, T=350)\nn = NLookupRows('Unobtainium')\ne = LookupCellEmpty('Unobtainium', 3, 'rho')\nt$ = Lookup$('Unobtainium', 2, 'ConstantID')\n", library.Folder).Store!;
        Near(0.45, store.GetVariable("a"), 1e-12);
        Near(0.55, store.GetVariable("b"), 1e-12);
        Assert.Equal(3, store.GetVariable("n"));
        Assert.Equal("FreezingPt", store.GetStringVariable("t$"));
        Assert.NotEqual(store.GetVariable("e"), Value("e = LookupCellEmpty('Unobtainium', 1, 'rho')\n", "e", library.Folder));
    }

    [Fact]
    public void SolidProperties_ComeFromTheLibraryTable()
    {
        using var library = new Library();
        library.Bytes("Unobtainium.lkt", Unobtainium);
        var store = Solve("""
            $UnitSystem SI K kPa kJ mass
            r = Density(Unobtainium, T=250)
            u = IntEnergy(Unobtainium, T=250)
            h = Enthalpy(Unobtainium, T=250, P=4950)
            E = YoungsModulus(Unobtainium, T=250)
            a = LinearExpCoef(Unobtainium, T=250)
            M = MolarMass(Unobtainium)
            T_m = FreezingPt(Unobtainium)
            q = HigherHeatingValue(Unobtainium)
            """, library.Folder).Store!;
        foreach (var (name, expected) in new[] { ("r", 4950.0), ("u", 62.5), ("h", 63.5), ("E", 195), ("a", 1.5e-5), ("M", 50), ("T_m", 1200), ("q", 20) }) Near(expected, store.GetVariable(name), 1e-9);
        Near(195 * 145.0377, Value("$UnitSystem Eng F psia mass\nE = YoungsModulus(Unobtainium, T=-9.67)", "E", library.Folder), 1e-6);
    }

    [Fact]
    public void WhatIsNotKnown_IsAnError()
    {
        foreach (var (source, expected) in new[]
        {
            ("y = Emissivity('Kryptonite', T=300)", "not known"), ("y = YoungsModulus('Copper', T=300)", "LSE_USERLIB_DIR"), ("y = Enthalpy_fusion(R134a)", "not known"),
            ("y = HigherHeatingValue(N2)", "not a fuel"), ("y = NoSuchFunction(z)", "NoSuchFunction"), ("CALL NoSuchProcedure(1 : y)", "NoSuchProcedure"), ("y = Sin('text')", "text")
        })
        {
            var r = LseRunner.Run(source);
            Assert.False(r.Succeeded, source);
            Assert.Contains(expected, r.FailureMessage);
        }
    }

    [Fact]
    public void PropertyProcedures()
    {
        var store = Solve("""
            $UnitSystem SI C kPa kJ mass
            T_1 = 25
            P_1 = 100
            RH_1 = 0.4
            CALL PsychProps(T=T_1, P=P_1, R=RH_1 : T_1, v_1, h_1, s_1, u_1, w_1, RH_1, B_1, D_1)
            CALL PsychProps(T=T_1, P=P_1, R=RH_1 : , , h_2)
            R$ = 'R134a'
            CALL RealThermoProps(R$, T=T_1, P=P_1 : T_1, P_1, v, h, s, u, x)
            """).Store!;
        foreach (var (name, expected) in new[] { ("v_1", 0.8668), ("h_1", 45.45), ("s_1", 5.775), ("u_1", -41.23), ("w_1", 0.007986), ("B_1", 16.16), ("D_1", 10.48), ("h_2", 45.45),
            ("v", 0.238), ("h", 276.4), ("s", 1.106), ("u", 252.6), ("x", 100) }) Near(expected, store.GetVariable(name), 5e-4);
    }

    [Fact]
    public void Thermochemistry()
    {
        var store = Solve("""
            $UnitSystem SI K kPa kJ molar
            a = Enthalpy_formation(CO2)
            b = Enthalpy_formation(H2O)
            c = HigherHeatingValue(CH4)
            d = LowerHeatingValue(CH4)
            e = HigherHeatingValue(C2H5OH)
            f = LowerHeatingValue(C2H5OH)
            g = HigherHeatingValue(C8H18,isooctane)
            k = IsentropicExponent(Steam_IAPWS, T=870, P=35000)
            r = Cp(Steam_IAPWS, T=870, P=35000)/Cv(Steam_IAPWS, T=870, P=35000)
            """).Store!;
        foreach (var (name, expected) in new[] { ("a", -393486.0), ("b", -285813), ("c", 890643), ("d", 802663), ("e", 1.367e6), ("f", 1.235e6), ("k", 1.331), ("r", 1.615) }) Near(expected, store.GetVariable(name), 1e-3);
        Near(5.496e6, store.GetVariable("g"), 2e-3);
        Near(25.35, ThermophysicalProperties.Evaluate("Enthalpy_fusion", "Nitrogen", new(), new()), 2e-3);
    }
}
