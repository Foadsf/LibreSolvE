// LibreSolvE.Core/IO/EesFileCodec.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Analysis;

namespace LibreSolvE.Core.IO;

public enum EesContainerKind
{
    PlainText,
    BinaryEes,
    CompressedEez,
    EngineeringSuiteRis
}

/// <summary>
/// Decoded F-Chart binary Variable Info record (stored in 338-byte contiguous slots starting at tail[2076]
/// in v11/v12 .EES and .EEZ files).
/// </summary>
public sealed record EesVariableInfo(
    string Name,
    double StoredValue,
    double Guess,
    double Lower,
    double Upper,
    string Units);

/// <summary>
/// Preserves the native binary F-Chart .EES / .EEZ envelope alongside the editable Equations Window
/// text so LibreSolvE can natively read, solve, modify, and save real F-Chart .EES and .EEZ files
/// without corrupting their binary headers, plots, tables, or diagram windows.
/// </summary>
public sealed class EesDocumentEnvelope
{
    public required EesContainerKind Kind { get; init; }
    public required string EquationsText { get; set; }
    public string? SourcePath { get; init; }
    public string? EesVersion { get; init; }
    public string? ImplicitUnitSystemDirective { get; init; }

    // Decoded Variable Info (guesses, bounds, units) & table titles from the binary tail
    public List<EesVariableInfo> VariableInfos { get; init; } = new();
    public List<string> EmbeddedTableNames { get; init; } = new();

    // Preserved binary metadata for lossless round-trip modification of F-Chart .EES / .EEZ
    public byte[]? BinaryHeader16 { get; init; }
    public bool BinaryPayloadWasRtf { get; init; }
    public bool BinaryPayloadHadNullTerminator { get; init; }
    public byte[]? BinaryTail { get; init; }
    public string? BinaryTrailingMetaComments { get; init; }
    public string? EezInnerEntryName { get; init; }

    /// <summary>
    /// Returns the effective EES equations ready for LseEngine, injecting the binary file's
    /// implicit $UnitSystem if the Equations Window does not already declare one.
    /// </summary>
    public string GetEffectiveSource()
    {
        if (!string.IsNullOrWhiteSpace(ImplicitUnitSystemDirective) &&
            !Regex.IsMatch(EquationsText, @"(?mi)^\s*\$UnitSystem\b"))
        {
            return ImplicitUnitSystemDirective + "\n" + EquationsText;
        }
        return EquationsText;
    }

    /// <summary>
    /// Applies decoded F-Chart binary Variable Info (initial guesses, lower/upper bounds, display units)
    /// into LseRunOptions without overwriting explicit user overrides.
    /// </summary>
    public void ApplyToRunOptions(LseRunOptions options)
    {
        if (VariableInfos.Count == 0) return;
        options.VariableUnitDefaults ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var vi in VariableInfos)
        {
            if (string.IsNullOrWhiteSpace(vi.Name)) continue;
            bool hasExisting = options.SolverSettings.AllVariableSettings.TryGetValue(vi.Name, out var existing);

            // Prefer non-sentinel Guess; fallback to StoredValue if Guess is missing/sentinel (-9999)
            double guess = double.IsFinite(vi.Guess) && Math.Abs(vi.Guess + 9999.0) > 1e-6
                ? vi.Guess
                : (double.IsFinite(vi.StoredValue) && Math.Abs(vi.StoredValue + 9999.0) > 1e-6 ? vi.StoredValue : double.NaN);

            if (double.IsFinite(guess) && (!hasExisting || !existing!.HasGuessValue))
                options.SolverSettings.SetGuessValue(vi.Name, guess);

            double? lo = double.IsFinite(vi.Lower) ? vi.Lower : null;
            double? hi = double.IsFinite(vi.Upper) ? vi.Upper : null;
            if ((lo.HasValue || hi.HasValue) && (!hasExisting || (!existing!.HasLowerBound && !existing.HasUpperBound)))
                options.SolverSettings.SetBounds(vi.Name, lo, hi);

            if (!string.IsNullOrWhiteSpace(vi.Units) && vi.Units != "-" && !options.VariableUnitDefaults.ContainsKey(vi.Name))
                options.VariableUnitDefaults[vi.Name] = vi.Units;
        }
    }
}

/// <summary>
/// Native codec for F-Chart EES files:
///   - Binary .EES (v10/v11 plain-CP1252 and v12+ RTF Equations Window + binary workspace tail)
///   - Compressed .EEZ (PKZIP archive wrapping a native binary .EES)
///   - Plain-text .ees / .lse / .txt
///   - EngineeringSuite .ris (canonical conversion)
/// </summary>
public static class EesFileCodec
{
    // Pure-managed Windows-1252 (CP1252) codec: zero external CodePages package required,
    // works identically on Windows, Linux, macOS, and Alpine musl single-file binaries.
    private static readonly char[] Cp1252High =
    {
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178'
    };

    private static string DecodeWin1252(byte[] bytes, int offset, int count)
    {
        var chars = new char[count];
        for (int i = 0; i < count; i++)
        {
            byte b = bytes[offset + i];
            chars[i] = (b >= 0x80 && b <= 0x9F) ? Cp1252High[b - 0x80] : (char)b;
        }
        return new string(chars);
    }

    private static byte[] EncodeWin1252(string text)
    {
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c <= 0xFF && !(c >= 0x80 && c <= 0x9F))
            {
                bytes[i] = (byte)c;
            }
            else
            {
                int idx = Array.IndexOf(Cp1252High, c);
                bytes[i] = idx >= 0 ? (byte)(0x80 + idx) : (byte)'?';
            }
        }
        return bytes;
    }

    private static readonly Regex TrailingEesMetaRegex =
        new(@"((?:\{\$(?:NC|WD|ID|PX|ST|FO|DI|TB)\$[^}]*\}\s*)+)$", RegexOptions.Compiled);

    public static bool IsZipMagic(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04;

    /// <summary>
    /// Detects F-Chart's native binary .EES header:
    ///   Bytes 0..15 : Delphi ShortString[15] version (len 3..15, ASCII e.g. 'X12.196' or 'V10.561', zero-padded)
    ///   Bytes 16..19: uint32 little-endian byte length of the Equations Window payload
    /// </summary>
    public static bool IsBinaryEes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 24) return false;
        byte verLen = bytes[0];
        if (verLen < 3 || verLen > 15) return false;
        // Version string starts with a letter ('X', 'V', 'E', 'D', 'P') and contains a digit or dot
        byte first = bytes[1];
        if (!((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z'))) return false;
        bool hasDigit = false;
        for (int i = 1; i <= verLen; i++)
        {
            byte b = bytes[i];
            if (b >= '0' && b <= '9') hasDigit = true;
            if (b < 0x20 || b > 0x7E) return false;
        }
        if (!hasDigit) return false;
        uint eqLen = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(16, 4));
        if (eqLen == 0 || 20L + eqLen > bytes.Length) return false;
        return true;
    }

    public static EesDocumentEnvelope Load(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        return LoadFromBytes(raw, path);
    }

    public static EesDocumentEnvelope LoadFromBytes(byte[] raw, string? sourcePath = null)
    {
        // 1. Compressed F-Chart .EEZ (PKZIP containing inner .EES)
        if (IsZipMagic(raw))
        {
            using var ms = new MemoryStream(raw, writable: false);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            ZipArchiveEntry? eesEntry = null;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith(".ees", StringComparison.OrdinalIgnoreCase))
                {
                    eesEntry = entry;
                    break;
                }
            }
            eesEntry ??= zip.Entries.Count > 0 ? zip.Entries[0] : null;
            if (eesEntry == null)
                throw new InvalidDataException("Compressed .EEZ archive contains no .EES entry.");

            using var innerMs = new MemoryStream();
            using (var es = eesEntry.Open()) es.CopyTo(innerMs);
            var innerBytes = innerMs.ToArray();
            var innerEnv = LoadBinaryOrText(innerBytes, sourcePath);
            return new EesDocumentEnvelope
            {
                Kind = EesContainerKind.CompressedEez,
                EquationsText = innerEnv.EquationsText,
                SourcePath = sourcePath,
                EesVersion = innerEnv.EesVersion,
                ImplicitUnitSystemDirective = innerEnv.ImplicitUnitSystemDirective,
                VariableInfos = innerEnv.VariableInfos,
                EmbeddedTableNames = innerEnv.EmbeddedTableNames,
                BinaryHeader16 = innerEnv.BinaryHeader16,
                BinaryPayloadWasRtf = innerEnv.BinaryPayloadWasRtf,
                BinaryPayloadHadNullTerminator = innerEnv.BinaryPayloadHadNullTerminator,
                BinaryTail = innerEnv.BinaryTail,
                BinaryTrailingMetaComments = innerEnv.BinaryTrailingMetaComments,
                EezInnerEntryName = eesEntry.FullName
            };
        }

        return LoadBinaryOrText(raw, sourcePath);
    }

    private static EesDocumentEnvelope LoadBinaryOrText(byte[] raw, string? sourcePath)
    {
        if (IsBinaryEes(raw))
        {
            byte verLen = raw[0];
            string version = Encoding.ASCII.GetString(raw, 1, verLen);
            byte[] header16 = raw[..16];
            int eqLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(16, 4));
            byte[] eqBytes = raw.AsSpan(20, eqLen).ToArray();
            byte[] tail = raw.AsSpan(20 + eqLen).ToArray();

            bool hadNull = eqBytes.Length > 0 && eqBytes[^1] == 0;
            int textByteCount = eqBytes.Length;
            while (textByteCount > 0 && eqBytes[textByteCount - 1] == 0) textByteCount--;

            string rawPayload = DecodeWin1252(eqBytes, 0, textByteCount);
            bool isRtf = rawPayload.TrimStart().StartsWith(@"{\rtf", StringComparison.OrdinalIgnoreCase);
            string eqText = isRtf ? RtfToPlainText(rawPayload) : rawPayload.Replace("\r\n", "\n");

            // Separate trailing F-Chart hidden metadata tags ({$NC$...}{$ID$...}{$PX$144}{$ST$ON})
            // so the user edits clean EES equations while round-trip save preserves them verbatim.
            string? trailingMeta = null;
            var metaMatch = TrailingEesMetaRegex.Match(eqText.TrimEnd());
            if (metaMatch.Success)
            {
                trailingMeta = metaMatch.Groups[1].Value;
                eqText = eqText[..metaMatch.Index].TrimEnd();
            }

            string? implicitUnitSys = DecodeImplicitUnitSystem(tail);
            var (varInfos, tableNames) = DecodeBinaryVariableInfosAndTables(tail);
            return new EesDocumentEnvelope
            {
                Kind = EesContainerKind.BinaryEes,
                EquationsText = eqText,
                SourcePath = sourcePath,
                EesVersion = version,
                ImplicitUnitSystemDirective = implicitUnitSys,
                VariableInfos = varInfos,
                EmbeddedTableNames = tableNames,
                BinaryHeader16 = header16,
                BinaryPayloadWasRtf = isRtf,
                BinaryPayloadHadNullTerminator = hadNull,
                BinaryTail = tail,
                BinaryTrailingMetaComments = trailingMeta
            };
        }

        // Plain text (.ees, .lse, .txt) or EngineeringSuite (.ris)
        string text = DecodeTextWithBom(raw);
        if (sourcePath != null && sourcePath.EndsWith(".ris", StringComparison.OrdinalIgnoreCase))
        {
            return new EesDocumentEnvelope
            {
                Kind = EesContainerKind.EngineeringSuiteRis,
                EquationsText = RisConverter.ConvertToEes(text),
                SourcePath = sourcePath
            };
        }

        return new EesDocumentEnvelope
        {
            Kind = EesContainerKind.PlainText,
            EquationsText = text,
            SourcePath = sourcePath
        };
    }

    /// <summary>
    /// Saves an edited EesDocumentEnvelope back to disk, preserving binary .EES / .EEZ structure
    /// when modifying an existing F-Chart binary file, or writing clean UTF-8 text otherwise.
    /// </summary>
    public static void Save(EesDocumentEnvelope envelope, string targetPath)
    {
        bool targetIsEez = targetPath.EndsWith(".eez", StringComparison.OrdinalIgnoreCase);
        bool targetIsBinary = (envelope.Kind == EesContainerKind.BinaryEes || envelope.Kind == EesContainerKind.CompressedEez)
                              && envelope.BinaryHeader16 != null && envelope.BinaryTail != null
                              && (targetPath.EndsWith(".ees", StringComparison.OrdinalIgnoreCase) || targetIsEez);

        if (targetIsBinary)
        {
            byte[] eesBytes = SerializeBinaryEes(envelope);
            if (targetIsEez || (envelope.Kind == EesContainerKind.CompressedEez && !targetPath.EndsWith(".ees", StringComparison.OrdinalIgnoreCase)))
            {
                string entryName = envelope.EezInnerEntryName ?? Path.ChangeExtension(Path.GetFileName(targetPath), ".EES");
                using var fs = File.Create(targetPath);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                using var es = entry.Open();
                es.Write(eesBytes, 0, eesBytes.Length);
            }
            else
            {
                File.WriteAllBytes(targetPath, eesBytes);
            }
            return;
        }

        File.WriteAllText(targetPath, envelope.EquationsText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// Serializes modified equations back into a valid F-Chart binary .EES stream, preserving the
    /// original 16-byte version header, trailing F-Chart metadata comments, and binary workspace tail.
    /// </summary>
    public static byte[] SerializeBinaryEes(EesDocumentEnvelope envelope)
    {
        byte[] header16 = envelope.BinaryHeader16 ?? BuildDefaultHeader16("X12.196");
        byte[] tail = envelope.BinaryTail ?? BuildMinimalTail();

        string combined = envelope.EquationsText.Replace("\r\n", "\n");
        if (!string.IsNullOrEmpty(envelope.BinaryTrailingMetaComments))
            combined = combined.TrimEnd() + envelope.BinaryTrailingMetaComments;

        string payloadStr = envelope.BinaryPayloadWasRtf
            ? PlainTextToRtf(combined)
            : combined.Replace("\n", "\r\n");

        byte[] payloadBytes = EncodeWin1252(payloadStr);
        int totalPayloadLen = payloadBytes.Length + (envelope.BinaryPayloadHadNullTerminator ? 1 : 0);

        using var ms = new MemoryStream(20 + totalPayloadLen + tail.Length);
        ms.Write(header16, 0, 16);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)totalPayloadLen);
        ms.Write(lenBuf);
        ms.Write(payloadBytes, 0, payloadBytes.Length);
        if (envelope.BinaryPayloadHadNullTerminator)
            ms.WriteByte(0);
        ms.Write(tail, 0, tail.Length);
        return ms.ToArray();
    }

    /// <summary>
    /// Decodes the F-Chart binary tail's default unit system flags (observed on v11 & v12 files):
    ///   tail[0]: 0 = SI, 1 = Eng
    ///   tail[1]: 0 = C (or F), 1 = K (or R)
    ///   tail[2]: 0 = kPa (or psia), 1 = bar (or atm), 2 = MPa
    ///   tail[3]: 0 = mass, 1 = molar
    /// </summary>
    private static string? DecodeImplicitUnitSystem(byte[] tail)
    {
        if (tail.Length < 4) return null;
        bool isEng = tail[0] == 1;
        string sys = isEng ? "Eng" : "SI";
        string temp = isEng ? (tail[1] == 1 ? "R" : "F") : (tail[1] == 1 ? "K" : "C");
        string press = isEng
            ? (tail[2] == 1 ? "atm" : "psia")
            : (tail[2] == 1 ? "bar" : tail[2] == 2 ? "MPa" : "kPa");
        string energy = isEng ? "Btu" : "kJ";
        string basis = tail[3] == 1 ? "molar" : "mass";
        string trig = "";
        if (tail.Length >= 16)
        {
            double trigScale = ReadExt80(tail.AsSpan(6, 10));
            if (Math.Abs(trigScale - Math.PI / 180.0) < 1e-4) trig = " Deg";
            else if (Math.Abs(trigScale - 1.0) < 1e-4) trig = " Rad";
        }
        return $"$UnitSystem {sys} {temp} {press} {energy} {basis}{trig}";
    }

    // 10-byte sentinel repeated 3x right before the contiguous 338-byte Variable Info records at tail[2076]
    private static readonly byte[] VarInfoSentinel10 = { 0xC7, 0x79, 0x07, 0xEA, 0xE3, 0x1B, 0x3C, 0xA4, 0x12, 0xB3 };

    /// <summary>
    /// Decodes an 80-bit x87 IEEE extended-precision floating-point number (Delphi Extended).
    /// Values with magnitude >= 1e300 (F-Chart's +/-1e1000 sentinel bounds) map cleanly to +/-Infinity.
    /// </summary>
    internal static double ReadExt80(ReadOnlySpan<byte> b)
    {
        if (b.Length < 10) return double.NaN;
        ulong mant = BinaryPrimitives.ReadUInt64LittleEndian(b[..8]);
        ushort se = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(8, 2));
        double sign = (se & 0x8000) != 0 ? -1.0 : 1.0;
        int exp = se & 0x7FFF;
        if (exp == 0 && mant == 0) return 0.0;
        if (exp == 0x7FFF) return sign * double.PositiveInfinity;
        int e2 = exp - 16383;
        if (e2 > 996) return sign * double.PositiveInfinity; // > ~1e300 -> unbounded
        if (e2 < -1022) return 0.0;
        double frac = mant / (double)(1UL << 63);
        return sign * frac * Math.Pow(2.0, e2);
    }

    private static (List<EesVariableInfo> VarInfos, List<string> TableNames) DecodeBinaryVariableInfosAndTables(byte[] tail)
    {
        var varInfos = new List<EesVariableInfo>();
        var tableNames = new List<string>();
        if (tail.Length < 2076 + 110) return (varInfos, tableNames);

        // Verify the 10-byte F-Chart sentinel immediately preceding tail[2076]
        if (!tail.AsSpan(2066, 10).SequenceEqual(VarInfoSentinel10))
            return (varInfos, tableNames);

        int pos = 2076;
        const int Stride = 338;
        while (pos + 110 <= tail.Length)
        {
            byte nlen = tail[pos];
            if (nlen == 0 || nlen > 30) break;
            bool asciiOk = true;
            for (int k = 1; k <= nlen; k++)
            {
                byte ch = tail[pos + k];
                if (ch < 0x20 || ch > 0x7E) { asciiOk = false; break; }
            }
            if (!asciiOk) break;

            string name = Encoding.ASCII.GetString(tail, pos + 1, nlen).Trim();
            double stored = ReadExt80(tail.AsSpan(pos + 31, 10));
            double guess = ReadExt80(tail.AsSpan(pos + 41, 10));
            double lower = ReadExt80(tail.AsSpan(pos + 51, 10));
            double upper = ReadExt80(tail.AsSpan(pos + 61, 10));
            byte ulen = tail[pos + 77];
            string units = "";
            if (ulen > 0 && ulen <= 30 && pos + 78 + ulen <= tail.Length)
            {
                bool uOk = true;
                for (int k = 0; k < ulen; k++)
                {
                    byte ch = tail[pos + 78 + k];
                    if (ch < 0x20 || ch > 0x7E) { uOk = false; break; }
                }
                if (uOk) units = Encoding.ASCII.GetString(tail, pos + 78, ulen).Trim();
            }

            if (!string.IsNullOrWhiteSpace(name))
                varInfos.Add(new EesVariableInfo(name, stored, guess, lower, upper, units));

            pos += Stride;
        }

        // Scan immediately following table section for Pascal ShortString "Table N" titles
        if (pos + 64 < tail.Length)
        {
            int scanEnd = Math.Min(tail.Length - 8, pos + 2048);
            for (int p = pos; p < scanEnd; p++)
            {
                byte tl = tail[p];
                if (tl >= 5 && tl <= 30 && p + 1 + tl <= tail.Length &&
                    tail[p + 1] == (byte)'T' && tail[p + 2] == (byte)'a' &&
                    tail[p + 3] == (byte)'b' && tail[p + 4] == (byte)'l' && tail[p + 5] == (byte)'e')
                {
                    string tName = Encoding.ASCII.GetString(tail, p + 1, tl).Trim();
                    if (!tableNames.Contains(tName, StringComparer.OrdinalIgnoreCase))
                        tableNames.Add(tName);
                }
            }
        }

        return (varInfos, tableNames);
    }

    private static byte[] BuildDefaultHeader16(string version)
    {
        var h = new byte[16];
        byte[] asc = Encoding.ASCII.GetBytes(version);
        int len = Math.Min(asc.Length, 15);
        h[0] = (byte)len;
        Array.Copy(asc, 0, h, 1, len);
        return h;
    }

    private static byte[] BuildMinimalTail() => new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };

    /// <summary>
    /// Creates a new valid F-Chart binary .EES or compressed .EEZ envelope from plain-text EES equations,
    /// encoding any declared $UnitSystem into the binary workspace header bytes.
    /// </summary>
    public static EesDocumentEnvelope CreateBinaryEnvelope(string equationsText, bool compressed = false, string version = "X12.196")
    {
        var tail = BuildMinimalTail();
        var m = Regex.Match(equationsText, @"(?mi)^\s*\$UnitSystem\s+(.+)$");
        if (m.Success)
        {
            var tokens = new HashSet<string>(m.Groups[1].Value.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            if (tokens.Contains("Eng") || tokens.Contains("English")) tail[0] = 1;
            if (tokens.Contains("K") || tokens.Contains("R")) tail[1] = 1;
            if (tokens.Contains("bar") || tokens.Contains("atm")) tail[2] = 1;
            else if (tokens.Contains("MPa")) tail[2] = 2;
            if (tokens.Contains("molar")) tail[3] = 1;
        }

        return new EesDocumentEnvelope
        {
            Kind = compressed ? EesContainerKind.CompressedEez : EesContainerKind.BinaryEes,
            EquationsText = equationsText,
            EesVersion = version,
            ImplicitUnitSystemDirective = DecodeImplicitUnitSystem(tail),
            BinaryHeader16 = BuildDefaultHeader16(version),
            BinaryPayloadWasRtf = true,
            BinaryPayloadHadNullTerminator = true,
            BinaryTail = tail
        };
    }

    private static string DecodeTextWithBom(byte[] raw)
    {
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return DecodeWin1252(raw, 0, raw.Length);
        }
    }

    /// <summary>
    /// Lossless RTF-to-plain-text decoder for F-Chart EES v12+ RTF Equations Window blocks.
    /// Skips ignorable destinations (\*) and font/color tables while decoding \par, \tab, \'hh,
    /// \uN unicode escapes, and escaped braces/backslashes faithfully.
    /// </summary>
    public static string RtfToPlainText(string rtf)
    {
        var skipDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "object",
            "header", "footer", "generator", "listtable", "revtbl", "expandedcolortbl"
        };

        var sb = new StringBuilder(rtf.Length / 2);
        int i = 0, depth = 0;
        int? skipDepth = null;
        int ucSkip = 1;

        while (i < rtf.Length)
        {
            char c = rtf[i];
            if (c == '{')
            {
                depth++;
                i++;
                if (skipDepth == null)
                {
                    if (i + 1 < rtf.Length && rtf[i] == '\\' && rtf[i + 1] == '*')
                    {
                        skipDepth = depth;
                    }
                    else if (i < rtf.Length && rtf[i] == '\\')
                    {
                        int j = i + 1;
                        while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
                        string dest = rtf[(i + 1)..j];
                        if (skipDests.Contains(dest)) skipDepth = depth;
                    }
                }
            }
            else if (c == '}')
            {
                if (skipDepth == depth) skipDepth = null;
                depth = Math.Max(0, depth - 1);
                i++;
            }
            else if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;
                char nxt = rtf[i];
                if (nxt is '\\' or '{' or '}')
                {
                    if (skipDepth == null) sb.Append(nxt);
                    i++;
                }
                else if (nxt == '\'')
                {
                    if (i + 2 < rtf.Length && byte.TryParse(rtf.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
                    {
                        if (skipDepth == null) sb.Append(DecodeWin1252(new[] { b }, 0, 1));
                        i += 3;
                    }
                    else i++;
                }
                else if (nxt is '\r' or '\n')
                {
                    if (skipDepth == null) sb.Append('\n');
                    i++;
                }
                else if (nxt == '~')
                {
                    if (skipDepth == null) sb.Append(' ');
                    i++;
                }
                else if (nxt == '-' || nxt == '_')
                {
                    if (skipDepth == null && nxt == '_') sb.Append('-');
                    i++;
                }
                else if (char.IsAsciiLetter(nxt))
                {
                    int start = i;
                    while (i < rtf.Length && char.IsAsciiLetter(rtf[i])) i++;
                    string word = rtf[start..i];

                    int numStart = i;
                    if (i < rtf.Length && (rtf[i] == '-' || char.IsAsciiDigit(rtf[i])))
                    {
                        i++;
                        while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
                    }
                    string numStr = rtf[numStart..i];
                    if (i < rtf.Length && rtf[i] == ' ') i++; // optional delimiter space

                    if (word == "uc" && int.TryParse(numStr, out int ucn))
                    {
                        ucSkip = Math.Max(0, ucn);
                    }
                    else if (word == "u" && int.TryParse(numStr, out int codeUnit))
                    {
                        if (skipDepth == null)
                            sb.Append((char)(codeUnit < 0 ? codeUnit + 65536 : codeUnit));
                        // Skip fallback replacement chars
                        for (int k = 0; k < ucSkip && i < rtf.Length; k++)
                        {
                            if (rtf[i] == '\\' && i + 3 < rtf.Length && rtf[i + 1] == '\'') i += 4;
                            else i++;
                        }
                    }
                    else if (skipDepth == null)
                    {
                        if (word is "par" or "line") sb.Append('\n');
                        else if (word == "tab") sb.Append('\t');
                    }
                }
                else
                {
                    i++;
                }
            }
            else if (c is '\r' or '\n')
            {
                i++;
            }
            else
            {
                if (skipDepth == null) sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Encodes plain EES source text into clean F-Chart compatible RTF (ANSI CP1252, Arial).
    /// </summary>
    public static string PlainTextToRtf(string text)
    {
        var sb = new StringBuilder(text.Length + 128);
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\nouicompat{\fonttbl{\f0\fnil\fcharset0 Arial;}}");
        sb.Append("\r\n");
        sb.Append(@"{\colortbl ;\red0\green0\blue0;}\viewkind4\uc1\pard\cf1\f0\fs20 ");
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        for (int li = 0; li < lines.Length; li++)
        {
            foreach (char ch in lines[li])
            {
                if (ch == '\\') sb.Append(@"\\");
                else if (ch == '{') sb.Append(@"\{");
                else if (ch == '}') sb.Append(@"\}");
                else if (ch == '\t') sb.Append(@"\tab ");
                else if (ch >= 0x20 && ch <= 0x7E) sb.Append(ch);
                else
                {
                    byte[] b = EncodeWin1252(ch.ToString());
                    if (b.Length == 1 && b[0] != (byte)'?')
                        sb.Append($@"\'{b[0]:x2}");
                    else
                        sb.Append($@"\u{(short)ch}?");
                }
            }
            sb.Append(@"\par");
            sb.Append("\r\n");
        }
        sb.Append("}\r\n");
        return sb.ToString();
    }
}
