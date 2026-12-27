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
}
