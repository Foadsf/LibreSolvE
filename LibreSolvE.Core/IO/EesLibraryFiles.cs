using System;
using System.IO;
using System.Text;
using LibreSolvE.Core.Analysis;

namespace LibreSolvE.Core.IO;

/// <summary>Readers for the two file types an EES installation keeps its libraries in: .LIB (EES source) and .LKT (lookup table).</summary>
public static class EesLibraryFiles
{
    private const int NameField = 31;

    static EesLibraryFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// The EES source in a .LIB file. A native file starts with a ShortString such as "$SB2-X10.250"; the length of the source is the
    /// uint32 at 0x1F and the source follows. Other files are plain text.
    /// </summary>
    public static string ReadLibrary(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        var ansi = Encoding.GetEncoding(1252);
        if (b.Length > 0x23 && b[1] == '$' && b[2] == 'S' && b[3] == 'B')
        {
            uint length = BitConverter.ToUInt32(b, 0x1F);
            if (length == 0 || 0x23 + (long)length > b.Length) throw new InvalidDataException($"'{path}' is not a readable EES library: its source has an impossible length.");
            return ansi.GetString(b, 0x23, (int)length).TrimEnd('\0');
        }
        return ansi.GetString(b).TrimEnd('\0');
    }

    public static bool IsNativeLookup(byte[] b) => b.Length > 0x24 && b[0] is 6 or 7 && b[1] == 'W' && char.IsAsciiDigit((char)b[2]);

    /// <summary>
    /// Reads a native .LKT file: a 16-byte version field, the column and row counts, then one record per column with its name (and
    /// units after a line feed) in 31 bytes, float80 values, one status byte per cell and 3 bytes of number format. In the variant
    /// with a negative column count, format 4 marks a column of strings, whose cells follow as uint32 length + ShortString.
    /// With a negative row count, 4 bytes per row precede the columns.
    /// </summary>
    public static LookupTable ReadLookup(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        if (!IsNativeLookup(b)) throw new InvalidDataException($"'{path}' is not a native EES lookup table.");
        var table = new LookupTable(Path.GetFileNameWithoutExtension(path));
        try
        {
            int pos = 0x10, cols = BitConverter.ToInt16(b, pos);
            pos += 2;
            if (cols < 0) { cols = -cols; pos += 16; }
            int rows = BitConverter.ToInt16(b, pos);
            pos += 2;
            if (rows < 0) { rows = -rows; pos += 4 * rows; }     // one entry per row follows
            if (cols == 0 || rows == 0) throw new InvalidDataException("no cells");
            for (int r = 0; r < rows; r++) table.Rows.Add(new double[cols]);

            for (int c = 0; c < cols; c++)
            {
                int length = b[pos];
                if (length >= NameField) throw new InvalidDataException($"column {c + 1} has no valid name");
                string name = Encoding.GetEncoding(1252).GetString(b, pos + 1, length);
                int unit = name.IndexOfAny(new[] { '\r', '\n' });
                table.Columns.Add((unit < 0 ? name : name[..unit]).Trim());
                table.Units.Add(unit < 0 ? "" : name[unit..].Trim());
                pos += NameField;
                for (int r = 0; r < rows; r++)
                {
                    double v = EesBinaryCodec.ReadFloat80(b, pos + 10 * r);
                    table.Rows[r][c] = b[pos + 10 * rows + r] == 0 || v == -9999 || !(Math.Abs(v) < 1e300) ? double.NaN : v;     // EES marks an empty cell with -9999, or in later versions with an enormous number
                }
                pos += 11 * rows;
                bool isText = b[pos] == 4;
                pos += 3;
                if (!isText) continue;
                for (int r = 0; r < rows; r++)
                {
                    int size = BitConverter.ToInt32(b, pos);
                    if (size < 0 || pos + 4 + (long)size > b.Length) throw new InvalidDataException($"column {c + 1} has a damaged text cell");
                    table.Text[(r, c)] = size > 1 ? Encoding.GetEncoding(1252).GetString(b, pos + 5, size - 1) : "";
                    pos += 4 + size;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            throw new InvalidDataException($"'{path}' could not be read as an EES lookup table: {ex.Message}", ex);
        }
        return table;
    }
}
