// LibreSolvE.Conformance/NativeEesCompatibilityTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>
/// Canonical verification that LibreSolvE is a strict superset of F-Chart EES:
///   - Native reading, running, and lossless modification of F-Chart binary .EES (v11 CP1252 & v12+ RTF) and compressed .EEZ (PKZIP)
///   - Real F-Chart conditional directives ($If / $IfNot / $Else / $EndIf), $Common, $VarInfo array ranges, $AutoSetUnits
///   - Real F-Chart syntax: compound parenthesized Convert(), # physical constants, backslash/& identifiers, trailing-dot floats,
///     array literal list assignments, and full EES string functions.
/// </summary>
public class NativeEesCompatibilityTests
{
    private static byte[] BuildSyntheticFChartBinaryEes(
        string version,
        string equations,
        bool asRtf,
        byte[] customTail,
        string trailingMeta = "{$NC$0}{$PX$144}{$ST$ON}")
    {
        var header = new byte[16];
        byte[] vBytes = Encoding.ASCII.GetBytes(version);
        header[0] = (byte)vBytes.Length;
        Array.Copy(vBytes, 0, header, 1, vBytes.Length);

        string combined = equations + trailingMeta;
        string payload = asRtf ? EesBinaryCodec.TextToRtf(combined) : combined.Replace("\n", "\r\n");
        byte[] payloadBytes = Encoding.Latin1.GetBytes(payload);
        uint payloadLen = (uint)(payloadBytes.Length + 1); // trailing NUL

        using var ms = new MemoryStream();
        ms.Write(header, 0, 16);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, payloadLen);
        ms.Write(lenBuf);
        ms.Write(payloadBytes, 0, payloadBytes.Length);
        ms.WriteByte(0);
        ms.Write(customTail, 0, customTail.Length);
        return ms.ToArray();
    }

    private static byte[] ReadZipEntry(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var ms = new MemoryStream();
        using (var es = zip.Entries.Single().Open()) es.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[] EesTail(byte[] ees) => ees[(20 + (int)BinaryPrimitives.ReadUInt32LittleEndian(ees.AsSpan(16, 4)))..];

    [Fact]
    public void BinaryEes_V12Rtf_ReadRunModifyAndLosslessRoundTrip()
    {
        // Tail encodes implicit Eng / F / psia / mass + synthetic diagram/plot binary workspace payload
        byte[] tail = new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00, 0x01, 0xDE, 0xAD, 0xBE, 0xEF, 0x42, 0x99, 0x11, 0x77 };
        string eqs = """
            "Synthetic F-Chart v12 binary .EES model"
            P = 100 [psia]
            T = 500 [F]
            h = Enthalpy(Steam, T=T, P=P)
            """;

        byte[] originalBytes = BuildSyntheticFChartBinaryEes("X12.196", eqs, asRtf: true, tail);
        string tmpPath = Path.Combine(Path.GetTempPath(), $"lse_test_{Guid.NewGuid():N}.ees");
        try
        {
            File.WriteAllBytes(tmpPath, originalBytes);

            // 1. Detect & Load natively
            Assert.True(EesBinaryCodec.IsBinaryEes(originalBytes));
            var env = EesBinaryCodec.ReadFile(tmpPath);
            Assert.Equal(EesContainerKind.BinaryEes, env.Container);
            Assert.Equal("X12.196", env.VersionTag);
            Assert.True(env.WasRtfEncoded);
            Assert.False(env.UnitSystem.IsSI);

            // 2. Run directly via LseEngine.RunFile
            var res1 = LseEngine.RunFile(tmpPath);
            Assert.True(res1.Succeeded, res1.FailureMessage);
            double h500 = res1.Store!.GetVariable("h");
            Assert.InRange(h500, 1275.0, 1285.0); // Steam at 100 psia, 500 F ~ 1279.1 Btu/lbm

            // 3. Modify equations and save losslessly back to binary .EES
            env.EquationsText = env.EquationsText.Replace("T = 500 [F]", "T = 700 [F]");
            EesBinaryCodec.WriteFile(env, tmpPath);

            // 4. Reload and verify binary header, workspace tail, metadata, and new physics
            byte[] savedBytes = File.ReadAllBytes(tmpPath);
            Assert.True(EesBinaryCodec.IsBinaryEes(savedBytes));
            var env2 = EesBinaryCodec.ReadFile(tmpPath);
            Assert.Equal("X12.196", env2.VersionTag);
            Assert.Equal(tail, EesTail(savedBytes));
            Assert.Equal("{$NC$0}{$PX$144}{$ST$ON}", env2.TrailingMetaComments);

            var res2 = LseEngine.RunFile(tmpPath);
            Assert.True(res2.Succeeded, res2.FailureMessage);
            double h700 = res2.Store!.GetVariable("h");
            Assert.InRange(h700, 1375.0, 1385.0); // Steam at 100 psia, 700 F ~ 1379.0 Btu/lbm
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void BinaryEes_V11PlainCp1252_AndCompressedEez_LosslessRoundTrip()
    {
        // Tail encodes SI / C / kPa / mass + opaque binary tables/plots
        byte[] tail = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x10, 0x20, 0x30, 0x40, 0x55, 0xAA };
        string eqs = """
            T = 200 [C]
            P = 500 [kPa]
            h = Enthalpy(Water, T=T, P=P)
            """;

        byte[] innerEes = BuildSyntheticFChartBinaryEes("X11.926", eqs, asRtf: false, tail);
        string eezPath = Path.Combine(Path.GetTempPath(), $"lse_test_{Guid.NewGuid():N}.eez");
        try
        {
            // Wrap as a real PKZIP .EEZ containing Ex9_5.EES
            using (var fs = File.Create(eezPath))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("Ex9_5.EES");
                using var es = entry.Open();
                es.Write(innerEes, 0, innerEes.Length);
            }

            var env = EesBinaryCodec.ReadFile(eezPath);
            Assert.Equal(EesContainerKind.CompressedEez, env.Container);
            Assert.Equal("X11.926", env.VersionTag);
            Assert.Equal("Ex9_5.EES", env.EezEntryName);
            Assert.False(env.WasRtfEncoded);

            var res1 = LseEngine.RunFile(eezPath);
            Assert.True(res1.Succeeded, res1.FailureMessage);
            Assert.InRange(res1.Store!.GetVariable("h"), 2850.0, 2860.0);

            // Modify & re-save as .EEZ
            env.EquationsText = env.EquationsText.Replace("T = 200 [C]", "T = 300 [C]");
            EesBinaryCodec.WriteFile(env, eezPath);

            var env2 = EesBinaryCodec.ReadFile(eezPath);
            Assert.Equal(EesContainerKind.CompressedEez, env2.Container);
            Assert.Equal("Ex9_5.EES", env2.EezEntryName);
            Assert.Equal(tail, EesTail(ReadZipEntry(eezPath)));

            var res2 = LseEngine.RunFile(eezPath);
            Assert.True(res2.Succeeded, res2.FailureMessage);
            Assert.InRange(res2.Store!.GetVariable("h"), 3060.0, 3070.0);
        }
        finally
        {
            if (File.Exists(eezPath)) File.Delete(eezPath);
        }
    }

    [Fact]
    public void RealFChart_RegenerativeRankine_EnglishUnits_CompoundConvert_And_CleanUnitCheck()
    {
        // Mirrors official F-Chart rankine.ees with parenthesized Convert((ft^3/lb_m)*(psia), Btu/lb_m),
        // $IfNot ParametricTable, and English Steam properties.
        string code = """
            $UnitSystem Eng F psia Btu mass
            $IfNot ParametricTable
              P[2] = 60 [psia]
            $EndIf
            P[1] = 1 [psia]
            x[1] = 0
            T[1] = Temperature(Steam, P=P[1], x=x[1])
            h[1] = Enthalpy(Steam, P=P[1], x=x[1])
            s[1] = Entropy(Steam, P=P[1], x=x[1])
            v[1] = Volume(Steam, P=P[1], x=x[1])

            W_p2 = v[1] * (P[1] - P[2]) * Convert((ft^3/lb_m)*(psia), Btu/lb_m)
            h[2] = h[1] - W_p2

            P[3] = P[2]
            x[3] = 0
            h[3] = Enthalpy(Steam, P=P[3], x=x[3])
            v[3] = Volume(Steam, P=P[3], x=x[3])

            P[4] = 600 [psia]
            W_p1 = -v[3] * (P[4] - P[3]) * Convert((ft^3/lb_m)*(psia), Btu/lb_m)
            h[4] = h[3] - W_p1

            P[5] = P[4]
            T[5] = 800 [F]
            h[5] = Enthalpy(Steam, T=T[5], P=P[5])
            s[5] = Entropy(Steam, T=T[5], P=P[5])

            P[6] = P[2]
            s[6] = s[5]
            h[6] = Enthalpy(Steam, P=P[6], s=s[6])

            P[7] = P[1]
            s[7] = s[5]
            h[7] = Enthalpy(Steam, P=P[7], s=s[7])

            x * h[6] + (1 - x) * h[2] = h[3]
            W_t1 = h[5] - h[6]
            W_t2 = h[6] - h[7]
            Q = h[5] - h[4]
            W_net = W_t1 + (1 - x) * W_t2 + W_p1 + (1 - x) * W_p2
            eta_thermal = W_net / Q
            """;

        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("eta_thermal"), 0.388, 0.396);
        Assert.InRange(res.Store.GetVariable("x"), 0.170, 0.180);
        Assert.InRange(res.Store.GetVariable("W_net"), 444.0, 452.0);
        // Zero false-positive unit errors from array subscripts like h[5] or W_p1!
        Assert.True(res.UnitReport == null || !res.UnitReport.HasDimensionErrors,
            string.Join("; ", res.UnitReport?.Issues.Select(i => i.Message) ?? Array.Empty<string>()));

        // Verify $IfNot ParametricTable suppresses P[2]=60 during ParametricSweep cleanly
        var sweep = LseEngine.RunParametricSweep(code, new ParametricSweepSpec("P[2]", 20, 140, 5));
        Assert.Equal(5, sweep.ConvergedRuns);
    }

    [Fact]
    public void EesLanguageSuperset_IfDirectives_Common_Constants_Identifiers_ArrayLiterals_And_Strings()
    {
        string code = """
            $UnitSystem SI C kPa kJ mass

            $If UnitSystem('SI')
              P_atm = Po#
              g_val = g#
            $Else
              P_atm = 999
              g_val = 999
            $EndIf

            { Real EES special identifier chars (\ and &) and trailing-dot floats }
            Area\Vol = 10.
            h&g_val = 2.5 * Area\Vol

            { $Common variable sharing into FUNCTION and PROCEDURE }
            k_scale = 3.0
            FUNCTION ScaledArea(a)
              $Common k_scale
              ScaledArea := k_scale * a + g#
            END

            PROCEDURE ComputeBoth(a : out1, out2)
              $Common k_scale
              out1 := a * k_scale
              out2 := a + Po#
            END

            y_fn = ScaledArea(Area\Vol)
            CALL ComputeBoth(4. : p_out1, p_out2)

            { Array literal list assignment + $VarInfo range }
            $VarInfo X[1..4] guess=1 lower=0 upper=100 units='m'
            X[1..4] = [10, 20, 30, 40] [m]
            X_sum = SUM(X[i], i=1, 4)

            { Real EES String Functions }
            s1$ = Concat$('Libre', 'SolvE')
            s2$ = SubString$(s1$, 6, 5)
            s3$ = UpperCase$(s2$)
            s4$ = LowerCase$(s2$)
            n_len = StringLen(s1$)
            n_pos = StringPos('Solv', s1$)
            n_val = StringVal('42.5')
            """;

        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var s = res.Store!;

        Assert.Equal(101.325, s.GetVariable("P_atm"), 3);
        Assert.Equal(9.80665, s.GetVariable("g_val"), 4);
        Assert.Equal(25.0, s.GetVariable("h&g_val"), 6);
        Assert.Equal(3.0 * 10.0 + 9.80665, s.GetVariable("y_fn"), 4);
        Assert.Equal(12.0, s.GetVariable("p_out1"), 6);
        Assert.Equal(105.325, s.GetVariable("p_out2"), 3);
        Assert.Equal(100.0, s.GetVariable("X_sum"), 6);

        // Unused # constants (like sigma#, h#, VM#) must NOT pollute the variable store!
        Assert.False(s.HasVariable("sigma#"));
        Assert.False(s.HasVariable("VM#"));

        Assert.Equal("LibreSolvE", s.GetStringVariable("s1$"));
        Assert.Equal("SolvE", s.GetStringVariable("s2$"));
        Assert.Equal("SOLVE", s.GetStringVariable("s3$"));
        Assert.Equal("solve", s.GetStringVariable("s4$"));
        Assert.Equal(10.0, s.GetVariable("n_len"), 6);
        Assert.Equal(6.0, s.GetVariable("n_pos"), 6);
        Assert.Equal(42.5, s.GetVariable("n_val"), 6);
    }

    [Fact]
    public void RealFChart_JanafChemicalEquilibrium_NasaProcedure_And_PipeSuperscriptIdentifiers()
    {
        string code = """
            $UnitSystem SI K bar kJ molar
            $Load NASA

            PROCEDURE h&g(S$, T : h, g)
              CALL nasa(S$, T : cp, h, s)
              h = Enthalpy(S$, T=T)
              g = GibbsFreeEnergy(S$, T=T, P=1 [bar])
            END

            FUNCTION hf(S$, T)
              CALL nasa(S$, T : cp, hf, s)
            END

            8 - b - c = 0
            18 - 2*d = 0
            2*a - 2*b - c - d - 2*f - g = 0
            a*3.76*2 - 2*e - g = 0
            a_stoic = 8 + 4.5
            a = a_stoic * 1.2
            P = 5 [bar]
            P_ref = 1 [bar]
            R = R#

            n_tot = b + c + d + e + f + g
            y_CO2 = b/n_tot; y_CO = c/n_tot; y_H2O = d/n_tot; y_N2 = e/n_tot;; y_O2 = f/n_tot; y_NO = g/n_tot

            CALL h&g('CO2', T : h_CO2, g|o_CO2)
            CALL h&g('CO', T : h_CO, g|o_CO)
            CALL h&g('N2', T : h_N2, g|o_N2)
            CALL h&g('O2', T : h_O2, g|o_O2)
            CALL h&g('NO', T : h_NO, g|o_NO)
            CALL h&g('H2O', T : h_H2O, g|o_H2O)

            DELTAG|o_1 = 0.5*g|o_O2 + g|o_CO - g|o_CO2
            DELTAG|o_2 = 2*g|o_NO - g|o_O2 - g|o_N2
            DELTAG|o_1 = -R*T*Ln(K_1)
            DELTAG|o_2 = -R*T*Ln(K_2)
            K_1 = y_CO/y_CO2 * Sqrt(y_O2*P/P_ref)
            K_2 = y_NO^2 / (y_O2*y_N2)

            h_f_C8H18 = -249952 [kJ/kmol]
            h_f_O2 = hf('O2', 300 [K])
            h_f_N2 = Enthalpy(N2, T=300 [K])
            HR = h_f_C8H18 + a*h_f_O2 + 3.76*a*h_f_N2
            HP = b*h_CO2 + c*h_CO + d*h_H2O + e*h_N2 + f*h_O2 + g*h_NO
            HR = HP
            """;

        var opts = new LseRunOptions();
        opts.SolverSettings.SetGuessValue("T", 2100.0);
        opts.SolverSettings.SetBounds("T", 500.0, 4000.0);
        foreach (var v in new[] { "b", "c", "d", "e", "f", "g", "K_1", "K_2" })
            opts.SolverSettings.SetBounds(v, 1e-12, null);
        opts.SolverSettings.SetGuessValue("b", 7.9);
        opts.SolverSettings.SetGuessValue("c", 0.05);
        opts.SolverSettings.SetGuessValue("f", 2.3);
        opts.SolverSettings.SetGuessValue("g", 0.3);

        var res = LseEngine.Run(code, opts);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("T"), 2000.0, 2350.0);
        Assert.Equal(9.0, res.Store.GetVariable("d"), 4);
        Assert.Equal(8.0, res.Store.GetVariable("b") + res.Store.GetVariable("c"), 4);
        Assert.InRange(res.Store.GetVariable("c"), 0.01, 0.25);
    }

    // Liquid volumes and enthalpies that EES's NH3H2O procedure gives (states of its absorption cycle example).
    [Theory]
    [InlineData(300.15, 13.5, 0.908539103419976, 60.449936, 0.42959503, 0.0015534699)]
    [InlineData(300.15, 13.5, 0.307368430847276, -75.581394, 0.32078984, 0.0011228607)]
    [InlineData(388.15, 13.5, 0.307368430847276, 312.13337, 1.4518303, 0.0012406668)]
    public void AmmoniaWater_LiquidStatesMatchEes(double T, double P, double x, double h, double s, double v)
    {
        var state = AmmoniaWater.FromTPX(T, P, x);
        Assert.Equal(h, state.H, 0.1);
        Assert.Equal(s, state.S, 0.0005);
        Assert.Equal(v, state.V, 3e-7);
    }

    [Theory]
    [InlineData(1.7)]
    [InlineData(13.5)]
    [InlineData(40)]
    public void AmmoniaWater_BubbleAndDewTemperaturesExistAtEveryComposition(double P)
    {
        foreach (double x in new[] { 0.0, 0.1, 0.3, 0.5, 0.9, 0.99, 1.0 })
        {
            double bubble = AmmoniaWater.BubbleTemperature(P, x), dew = AmmoniaWater.DewTemperature(P, x);
            Assert.True(x is 0 or 1 ? Math.Abs(dew - bubble) < 1e-6 : dew > bubble, $"P={P}, x={x}: {bubble} .. {dew}");
            Assert.Equal(P, AmmoniaWater.BubblePressure(bubble, x), P * 1e-6);
        }
    }

    [Fact]
    public void BinaryMixtures_Nh3H2O_And_LiBrH2O_ThermodynamicParity()
    {
        string code = """
            $UnitSystem SI C kPa kJ mass
            "Ammonia-Water (Ibrahim & Klein 1993)"
            P_cond = Pressure(NH3H2O, T=40, x=0.99, Q=0)
            P_evap = Pressure(NH3H2O, T=-10, x=0.99, Q=0.975)
            h_cond = Enthalpy(NH3H2O, T=40, x=0.99, Q=0)
            h_evap = Enthalpy(NH3H2O, T=-10, x=0.99, Q=0.975)
            x_abs  = MassFraction(NH3H2O, T=40, P=P_evap, Q=0)
            T_sup  = Temperature(NH3H2O, P=P_evap, h=h_evap + 140, x=0.99)
            CALL NH3H2O(128, 313.15, P_evap/100, 0 : T_p, P_p, x_p, h_p, s_p, u_p, v_p, q_p)

            "Lithium Bromide-Water (ASHRAE)"
            P_libr = Pressure(LiBrH2O, T=90, x=0.60)
            h_libr = Enthalpy(LiBrH2O, T=90, x=0.60)
            T_libr = Temperature(LiBrH2O, P=P_libr, x=0.60)
            """;

        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var s = res.Store!;

        Assert.InRange(s.GetVariable("P_cond"), 1500.0, 1580.0); // F-Chart: 1539.9 kPa
        Assert.InRange(s.GetVariable("P_evap"), 120.0, 145.0);   // F-Chart: 131.9 kPa
        Assert.InRange(s.GetVariable("h_cond"), 165.0, 200.0);   // F-Chart: 183.6 kJ/kg
        Assert.InRange(s.GetVariable("h_evap"), 1200.0, 1260.0); // F-Chart: 1234.4 kJ/kg
        Assert.InRange(s.GetVariable("x_abs"), 0.24, 0.32);      // F-Chart: 0.280
        Assert.InRange(s.GetVariable("T_sup"), 20.0, 45.0);      // Superheated vapor > -10 C
        Assert.Equal(s.GetVariable("x_abs"), s.GetVariable("x_p"), 4);
        Assert.Equal(90.0, s.GetVariable("T_libr"), 2);
        Assert.InRange(s.GetVariable("h_libr"), 200.0, 260.0);
    }

    [Fact]
    public void BinaryEes_UneditedDocument_IsReproducedByteForByte_AndEditsTouchOnlyWhatChanged()
    {
        var doc = new EesDocument { VersionTag = "X10.561", EquationsText = "x^2 = 9\ny = 2*x\n", RawPostVarTrailer = Encoding.ASCII.GetBytes("opaque tables, plots, diagram") };
        doc.Variables.Add(new EesVariableInfo { Name = "x", SolvedValue = 3, GuessValue = 2.5, LowerBound = 1, UpperBound = 10, Units = "m" });
        doc.Variables.Add(new EesVariableInfo { Name = "y", SolvedValue = 6, GuessValue = 1.0 / 3.0 });
        byte[] original = EesBinaryCodec.WriteBinary(doc);

        var loaded = EesBinaryCodec.ReadBinary(original);
        Assert.Equal(original, EesBinaryCodec.WriteBinary(loaded));

        // Changing one guess changes only the 10 bytes of that guess.
        loaded.Variables[0].GuessValue = 4;
        byte[] edited = EesBinaryCodec.WriteBinary(loaded);
        Assert.Equal(original.Length, edited.Length);
        Assert.InRange(original.Zip(edited, (a, b) => a == b ? 0 : 1).Sum(), 1, 10);

        // New variables are appended, because embedded tables refer to existing ones by position.
        loaded.Variables.Insert(0, new EesVariableInfo { Name = "aaa", SolvedValue = 1 });
        var reread = EesBinaryCodec.ReadBinary(EesBinaryCodec.WriteBinary(loaded));
        Assert.Equal(new[] { "x", "y", "aaa" }, reread.Variables.Select(v => v.Name));
        Assert.Equal(doc.RawPostVarTrailer, reread.RawPostVarTrailer);
        Assert.Equal(1.0 / 3.0, reread.Variables[1].GuessValue);

        // Variable Info drives the solve: the lower bound selects the positive root.
        var opts = new LseRunOptions();
        doc.ApplyToOptions(opts);
        var res = LseEngine.Run(doc.EquationsText, opts);
        Assert.Equal(3.0, res.Store!.GetVariable("x"), 6);
    }
}
