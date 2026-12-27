// LibreSolvE.Conformance/NativeEesCompatibilityTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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
        string payload = asRtf ? EesFileCodec.PlainTextToRtf(combined) : combined.Replace("\n", "\r\n");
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

    [Fact]
    public void BinaryEes_V12Rtf_ReadRunModifyAndLosslessRoundTrip()
    {
        // Tail encodes implicit Eng / F / psia / mass + synthetic diagram/plot binary workspace payload
        byte[] tail = new byte[] { 0x01, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE, 0xEF, 0x42, 0x99, 0x11, 0x77 };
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
            Assert.True(EesFileCodec.IsBinaryEes(originalBytes));
            var env = EesFileCodec.Load(tmpPath);
            Assert.Equal(EesContainerKind.BinaryEes, env.Kind);
            Assert.Equal("X12.196", env.EesVersion);
            Assert.True(env.BinaryPayloadWasRtf);
            Assert.Contains("Eng", env.ImplicitUnitSystemDirective);

            // 2. Run directly via LseEngine.RunFile
            var res1 = LseEngine.RunFile(tmpPath);
            Assert.True(res1.Succeeded, res1.FailureMessage);
            double h500 = res1.Store!.GetVariable("h");
            Assert.InRange(h500, 1275.0, 1285.0); // Steam at 100 psia, 500 F ~ 1279.1 Btu/lbm

            // 3. Modify equations and save losslessly back to binary .EES
            env.EquationsText = env.EquationsText.Replace("T = 500 [F]", "T = 700 [F]");
            EesFileCodec.Save(env, tmpPath);

            // 4. Reload and verify binary header, workspace tail, metadata, and new physics
            byte[] savedBytes = File.ReadAllBytes(tmpPath);
            Assert.True(EesFileCodec.IsBinaryEes(savedBytes));
            var env2 = EesFileCodec.Load(tmpPath);
            Assert.Equal("X12.196", env2.EesVersion);
            Assert.Equal(tail, env2.BinaryTail);
            Assert.Equal("{$NC$0}{$PX$144}{$ST$ON}", env2.BinaryTrailingMetaComments);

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
        byte[] tail = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x10, 0x20, 0x30, 0x40, 0x55, 0xAA };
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

            var env = EesFileCodec.Load(eezPath);
            Assert.Equal(EesContainerKind.CompressedEez, env.Kind);
            Assert.Equal("X11.926", env.EesVersion);
            Assert.Equal("Ex9_5.EES", env.EezInnerEntryName);
            Assert.False(env.BinaryPayloadWasRtf);

            var res1 = LseEngine.RunFile(eezPath);
            Assert.True(res1.Succeeded, res1.FailureMessage);
            Assert.InRange(res1.Store!.GetVariable("h"), 2850.0, 2860.0);

            // Modify & re-save as .EEZ
            env.EquationsText = env.EquationsText.Replace("T = 200 [C]", "T = 300 [C]");
            EesFileCodec.Save(env, eezPath);

            var env2 = EesFileCodec.Load(eezPath);
            Assert.Equal(EesContainerKind.CompressedEez, env2.Kind);
            Assert.Equal("Ex9_5.EES", env2.EezInnerEntryName);
            Assert.Equal(tail, env2.BinaryTail);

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

    [Fact]
    public void BinaryMixtures_Nh3H2O_And_LiBrH2O_ThermodynamicParity()
    {
        string code = """
            $UnitSystem SI C kPa kJ mass
            "Ammonia-Water (Patek & Klomfar 1995)"
            P_cond = Pressure(NH3H2O, T=40, x=0.99, Q=0)
            P_evap = Pressure(NH3H2O, T=-10, x=0.99, Q=0.975)
            h_cond = Enthalpy(NH3H2O, T=40, x=0.99, Q=0)
            h_evap = Enthalpy(NH3H2O, T=-10, x=0.99, Q=0.975)
            x_abs  = MassFraction(NH3H2O, T=40, P=P_evap, Q=0)
            T_sup  = Temperature(NH3H2O, P=P_evap, h=h_evap + 140, x=0.99)
            CALL NH3H2O(128, 40, P_evap, 0 : T_p, P_p, x_p, h_p, s_p, u_p, v_p, q_p)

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
    public void BinaryEes_TailVariableInfoDecoder_ExtractsGuessesBoundsUnitsAndTables()
    {
        // Build a synthetic binary .EES tail with the exact F-Chart 30-byte sentinel at tail[2046..2075]
        // and a 338-byte Variable Info record at tail[2076] encoding x: guess=2.5, lower=1.0, upper=10.0, units='m'
        byte[] tail = new byte[2076 + 338 + 128];
        tail[0] = 0; // SI, C, kPa, mass
        byte[] sentinel10 = { 0xC7, 0x79, 0x07, 0xEA, 0xE3, 0x1B, 0x3C, 0xA4, 0x12, 0xB3 };
        Array.Copy(sentinel10, 0, tail, 2046, 10);
        Array.Copy(sentinel10, 0, tail, 2056, 10);
        Array.Copy(sentinel10, 0, tail, 2066, 10);

        static void WriteExt80(byte[] buf, int off, double val)
        {
            if (val == 0.0) return;
            ushort sign = val < 0 ? (ushort)0x8000 : (ushort)0;
            double av = Math.Abs(val);
            int e2 = (int)Math.Floor(Math.Log2(av));
            double norm = av / Math.Pow(2.0, e2); // in [1, 2)
            ulong mant = (ulong)(norm * (1UL << 63));
            ushort se = (ushort)(sign | (ushort)(e2 + 16383));
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(off, 8), mant);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 8, 2), se);
        }

        int rec = 2076;
        tail[rec] = 1;
        tail[rec + 1] = (byte)'x';
        WriteExt80(tail, rec + 31, 3.0);  // stored
        WriteExt80(tail, rec + 41, 2.5);  // guess
        WriteExt80(tail, rec + 51, 1.0);  // lower (selects positive root of x^2 = 9!)
        WriteExt80(tail, rec + 61, 10.0); // upper
        tail[rec + 77] = 1;
        tail[rec + 78] = (byte)'m';

        // Embedded "Table 1" marker after record
        int tPos = rec + 338 + 62;
        byte[] tBytes = Encoding.ASCII.GetBytes("Table 1");
        tail[tPos] = (byte)tBytes.Length;
        Array.Copy(tBytes, 0, tail, tPos + 1, tBytes.Length);

        byte[] eesBytes = BuildSyntheticFChartBinaryEes("X12.203", "x^2 = 9\n", asRtf: true, tail);
        var env = EesFileCodec.LoadFromBytes(eesBytes, "root.ees");

        Assert.Single(env.VariableInfos);
        var vi = env.VariableInfos[0];
        Assert.Equal("x", vi.Name);
        Assert.Equal(2.5, vi.Guess, 6);
        Assert.Equal(1.0, vi.Lower, 6);
        Assert.Equal(10.0, vi.Upper, 6);
        Assert.Equal("m", vi.Units);
        Assert.Contains("Table 1", env.EmbeddedTableNames);

        var opts = new LseRunOptions();
        env.ApplyToRunOptions(opts);
        var res = LseEngine.Run(env.GetEffectiveSource(), opts);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(3.0, res.Store!.GetVariable("x"), 6); // positive root guaranteed by decoded lower=1.0
        Assert.Equal("m", res.Store.GetUnit("x"));
    }
}
