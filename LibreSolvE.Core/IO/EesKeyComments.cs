using System.Buffers.Binary;

namespace LibreSolvE.Core.IO;

/// <summary>
/// The comments of the key variables, near the end of an .EES file: the number of variables, the size of a text and the text. Its first
/// line is empty and line n is the comment of variable n; a zero byte ends it. A file that EES wrote without variables has the number only.
/// </summary>
internal static class EesKeyComments
{
    private static readonly byte[] AfterNone = { 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF };

    /// <summary>Where the number of variables stands, and the size of the text with the 4 bytes that say it.</summary>
    private static (int At, int Size)? Find(ReadOnlySpan<byte> rest, int variables)
    {
        int none = rest.LastIndexOf(AfterNone);
        for (int at = rest.Length - 8; variables > 0 && at >= 0; at--)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(rest[at..]) != variables) continue;
            int size = BinaryPrimitives.ReadInt32LittleEndian(rest[(at + 4)..]);
            if (size < 2 * variables + 3 || size > rest.Length - at - 8) continue;
            var text = rest.Slice(at + 8, size);
            if (text[^1] == 0 && text.Count("\r\n"u8) == variables + 1) return (at, 4 + size);
        }
        return none >= 0 ? (none, 0) : null;
    }

    /// <summary>The comments by the numbers of the variables from 0; empty when there are none.</summary>
    public static string[] Read(ReadOnlySpan<byte> rest, int variables)
    {
        if (Find(rest, variables) is not { Size: > 0 } place) return Array.Empty<string>();
        return EesBinaryCodec.DecodeText(rest.Slice(place.At + 8, place.Size - 5)).Split("\r\n").Skip(1).Take(variables).ToArray();
    }

    /// <summary>The same bytes with other comments, one for each variable. They stay as they are when the place of the comments is not found.</summary>
    /// <param name="before">The number of variables that the file had.</param>
    public static byte[] Replace(byte[] rest, int before, IReadOnlyList<string> comments)
    {
        if (Find(rest, before) is not { } place || comments.Count == 0) return rest;
        byte[] text = EesBinaryCodec.EncodeCp1252("\r\n" + string.Concat(comments.Select(c => c.ReplaceLineEndings(" ") + "\r\n")) + "\0"), head = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(head, comments.Count);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), text.Length);
        return rest[..place.At].Concat(head).Concat(text).Concat(rest[(place.At + 4 + place.Size)..]).ToArray();
    }
}
