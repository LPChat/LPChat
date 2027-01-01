// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;

namespace LPChat.Core;

/// <summary>The only kind of picture that is taken from a voice server. Nothing decodes one before this.</summary>
internal static class PlainJpeg
{
    private const int Side = 1080;
    private const int MostBytes = 400_000;

    /// <summary>
    /// Whether it is what was announced: one plain JPEG with one scan, of that length and size, in grey or in colour,
    /// and nothing else in it or behind it. Only headers are read here.
    /// </summary>
    public static bool Is(ReadOnlySpan<byte> bytes, ServerPicture picture)
    {
        if (
            bytes.Length != picture.Bytes
            || bytes.Length is < 4 or > MostBytes
            || picture.Width is < 1 or > Side
            || picture.Height is < 1 or > Side
        )
            return false;
        if (!bytes.StartsWith([(byte)0xFF, (byte)0xD8]) || !bytes.EndsWith([(byte)0xFF, (byte)0xD9]))
            return false;
        static int Two(ReadOnlySpan<byte> x) => BinaryPrimitives.ReadUInt16BigEndian(x);
        var sized = false;
        for (var i = 2; i + 4 <= bytes.Length && bytes[i] == 0xFF; )
        {
            var (mark, next) = (bytes[i + 1], i + 2 + Two(bytes[(i + 2)..]));
            if (next < i + 4 || next > bytes.Length)
                return false;
            var part = bytes[(i + 4)..next];
            i = next;
            switch (mark)
            {
                case 0xC0
                    when !sized
                        && part.Length >= 6
                        && part[0] == 8
                        && Two(part[1..]) == picture.Height
                        && Two(part[3..]) == picture.Width
                        && part[5] is 1 or 3
                        && part.Length == 6 + 3 * part[5]:
                    sized = true;
                    break;
                case 0xE0 when part.Length == 14:
                    break; // the mark of a JPEG, without a small picture in it
                case 0xDB or 0xC4 or 0xDD:
                    break; // its tables
                case 0xDA:
                    return sized && OneScan(bytes[i..^2]);
                default:
                    return false;
            }
        }
        return false;
    }

    /// <summary>
    /// In the picture itself 0xFF is followed by a zero, or by one of the eight marks that count along. Anything else
    /// begins something new.
    /// </summary>
    private static bool OneScan(ReadOnlySpan<byte> scan)
    {
        while (scan.IndexOf((byte)0xFF) is >= 0 and var i)
        {
            if (i + 1 >= scan.Length || scan[i + 1] is not (0 or >= 0xD0 and <= 0xD7))
                return false;
            scan = scan[(i + 2)..];
        }
        return true;
    }
}
