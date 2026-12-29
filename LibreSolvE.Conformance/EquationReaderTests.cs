using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LibreSolvE.Core;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.IO;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Equations are read by hand-written code. The grammar files say what is right: both have to give the same tree and the same messages.</summary>
public class EquationReaderTests
{
    /// <summary>The whole tree with the lines, or the message.</summary>
    internal static string Outcome(Func<string, EesFileNode> read, string text)
    {
        try
        {
            var told = new StringBuilder();
            Write(told, read(text));
            return told.ToString();
        }
        catch (Exception ex) { return "! " + ex.Message; }
    }

    private static void Write(StringBuilder told, object? value)
    {
        switch (value)
        {
            case null: told.Append("null "); break;
            case string text: told.Append('"').Append(text).Append("\" "); break;
            case AstNode node:
                told.Append(node.GetType().Name).Append('@').Append(node.Line).Append('(');
                foreach (var property in node.GetType().GetProperties().Where(p => p.Name != "Line" && p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    told.Append(property.Name).Append(':');
                    Write(told, property.GetValue(node));
                }
                told.Append(") ");
                break;
            case IEnumerable many:
                told.Append('[');
                foreach (object? one in many) Write(told, one);
                told.Append("] ");
                break;
            default: told.Append(FormattableString.Invariant($"{value} ")); break;
        }
    }

    private static void AssertSame(string text)
    {
        string right = Outcome(LseEngine.ParseByGrammar, text), read = Outcome(LseEngine.ParseToAst, text);
        if (right != read) Assert.Fail($"--- text\n{text}\n--- grammar\n{right}\n--- read\n{read}");
    }

    internal static readonly string[] Texts =
    {
        "T = 50 [C]\nh = Enthalpy(Water, T=T, x=1.)\n-x^2^-3 + +y = 2*(3 - a)/4 || 'b''c'\n",
        "x = 7 y = 3", "x = 7; y = 3;; ;z=1", "x = 7 {c} y = 3", "x = 7 \"c\" y = 3 // end\nw=2", "y = 7x", "x := 3", "a + b", "= 4", "x = ", "",
        "X[1..3] = [10, 20 [ft], 3^2] [m]\nY[i, 1..N, 2, 3..4] = X[1]\ns = sum(X[1..3])\nA[1] = 1 [m]\nq = 5 [m] [s]",
        "x = 1..5\ny = 1.5.3\nz = 1.e5 + .5E-3 + 2e + 5.",
        "CALL f(a, , b,: x, , y)\ncall g(:x); CALL h(1)\nCALL k\n", "CALL g(:)\nx = = 1", "u = Convert( , %) + Convert(ft,m)\nv = f(,) + f(,a,,b,) + if(a,b,1,2,3)",
        "DUPLICATE i=1,3\n X[i] = i^2; Y[i]=2\n DUPLICATE j=1,2\n Z[i,j] = 1\n END\nEND\nEND\n", "duplicate i=1,2 x[i]=i end y=2", "DUPLICATE i=1,2\nx[i]=1\n",
        "FUNCTION f(x)\nIF (x>1) and (x<3) THEN f:=1 ELSE f:=2\nEND\n$TabStops 1\ny = f(2)\nPROCEDURE p(a:b,c)\nb:=a; c:=1\nEND p\nCALL p(1:b,c)",
        "FUNCTION f(x)\nf:=x\nEND f x = 5\ny = 2", "FUNCTION f(x)\nf:=x\nEND x = 5\ny = 2", "function f(x)\n case x\n 1:: f:=2\n end\nend\nz=f(1)", "FUNCTION f(x)\nf=(\nEND\n",
        "SUBPROGRAM s(a:b)\nb = a\nDUPLICATE i=1,2\nq[i]=i\nEND\nEND\nCALL s(1:x)\n", "MODULE m(a, b)\na = b\nEND\n\n\nx=1",
        "$UnitSystem SI C kPa {x\ny = 2\n$Include\n", "x = 5 {a {b} c} + 1\ny = {open", "x = \"never\nclosed", "x = 'a\nb'\ny = 'open", "x = 'a''", "x = ''\ny = 'a''b' + ''''",
        "x = (1 +\n 2\n)*3\ny = 2 +\n 3\nz = 4\n + 5\n", "x = 1 & \n + 2\ny = 3 &", "x = %\ny = %\n -z = 3\n", "w`` = dy\\dx + g|o + h&g + Excess% + F.a.b + R$ + L$1 + M#\n",
        "q = Lookup('a', 1, #col) + #x#\ncase = 5\nprint[1] = case + if", "p = Pressure(n-Octane, T=1, x=n-Octane)\nr = f(R1234ze(E)) + f(n-Octane) + h(C8H18,isooctane, T=2)\ne = Emissivity(Copper_Polished, T=300) + Enthalpy(R1234ze(E),T=1)",
        "x = 3 ! 4", "x = 3\ry = 4", "x = 3\r\ny = 4\r\n\r\nz = 5", "\u00A0x\t=\u00A03\n\n\n\ny = é", "x = a . b", "x = a : b", "x = 5 @\ny = = 3", "IF x = 5", "x = not 5", "x = 2**3^2*-1", "((((x)))) = f((1), ((2)))", "x[1 = 3\ny = 4\n", "x = a[1] [m]\ny = (3) [m]",
        "{$PDE d}\nLAP(u) = -f\n", "a = 1; b = 2 c = 3", "END", "ENDIF\nx = 1", "RETURN\nx=1"
    };

    [Fact]
    public void Texts_come_out_as_the_grammar_says()
    {
        foreach (string text in Texts) AssertSame(text);
        AssertSame(string.Join("\n", Texts.Take(1).Concat(Texts.Where(t => !Outcome(LseEngine.ParseByGrammar, t).StartsWith('!')))));
    }

    [Fact]
    public void Damaged_texts_come_out_as_the_grammar_says()
    {
        var chance = new Random(7);
        const string pieces = "+-*/^=()[],;:.'\"{}#$%&|<> \n\t0 1 5e a_ E END IF \u00A0\r";
        for (int i = 0; i < 3000; i++) AssertSame(Damaged(Texts[chance.Next(Texts.Length)], chance, pieces));
    }

    internal static string Damaged(string text, Random chance, string pieces)
    {
        var changed = new StringBuilder(text);
        for (int n = chance.Next(1, 4); n > 0 && changed.Length > 0; n--)
        {
            int at = chance.Next(changed.Length);
            switch (chance.Next(3))
            {
                case 0: changed.Remove(at, Math.Min(chance.Next(1, 4), changed.Length - at)); break;
                case 1: changed.Insert(at, pieces[chance.Next(pieces.Length)]); break;
                default: changed[at] = pieces[chance.Next(pieces.Length)]; break;
            }
        }
        return changed.ToString();
    }

    [Fact]
    public void The_examples_of_EES_come_out_as_the_grammar_says()
    {
        if (Environment.GetEnvironmentVariable("EES_CORPUS_DIR") is not { Length: > 0 } folder || !Directory.Exists(folder)) return;
        foreach (string file in Directory.GetFiles(folder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ees" or ".eez" or ".lse"))
        {
            string text;
            try { text = EesPreprocessor.Process(EesBinaryCodec.ReadFile(file).EquationsText, new EesPreprocessContext { BaseDirectory = folder }).ExpandedSource; }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }
            AssertSame(text);
        }
    }
}
