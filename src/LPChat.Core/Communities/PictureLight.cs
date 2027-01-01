// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// The colors of a picture in a coarse grid, for a text that lies on it. A JPEG has the average of each of its blocks
/// at the beginning of the block, so they are read from the file and nothing has to draw the picture for them.
/// </summary>
public sealed class PictureLight
{
    private const int MostSide = 4096;
    private readonly Vector3[] cells;

    public int Columns { get; }
    public int Rows { get; }

    internal PictureLight(int columns, int rows, Vector3[] cells) =>
        (Columns, Rows, this.cells) = (columns, rows, cells);

    /// <summary>Red, green and blue, each 0 to 1.</summary>
    public Vector3 At(int column, int row) => cells[row * Columns + column];

    /// <summary>
    /// Takes a moment, so not on the game's thread. Null for anything but a plain JPEG with one scan, in grey or in
    /// color.
    /// </summary>
    public static PictureLight? Read(ReadOnlySpan<byte> jpeg)
    {
        try
        {
            return new Reader(jpeg).Read();
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null; // cut off, or not what it says it is
        }
    }

    /// <summary>One table of codes: how many there are of each length, and what they stand for.</summary>
    private sealed class Codes
    {
        private readonly int[] first = new int[17]; // the first code of this length
        private readonly int[] start = new int[17]; // and where its value is
        private readonly int[] count = new int[17];
        private readonly byte[] values;

        public Codes(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            this.values = values.ToArray();
            for (int length = 1, code = 0, at = 0; length <= 16; length++, code <<= 1)
            {
                (first[length], start[length], count[length]) = (code, at, counts[length - 1]);
                (code, at) = (code + counts[length - 1], at + counts[length - 1]);
            }
        }

        public int Next(ref Reader from)
        {
            for (int length = 1, code = 0; length <= 16; length++)
            {
                code = code << 1 | from.Bit();
                if (code - first[length] is >= 0 and var n && n < count[length])
                    return values[start[length] + n];
            }
            throw new InvalidDataException();
        }
    }

    /// <summary>Brightness, or one of the two parts of the color.</summary>
    private sealed class Part
    {
        public int Id;
        public int Blocks = 1; // in one cell of the grid
        public int Table;
        public Codes? Averages;
        public Codes? Details;
        public int Last; // each average is told as the difference from the one before
    }

    private ref struct Reader(ReadOnlySpan<byte> jpeg)
    {
        private readonly ReadOnlySpan<byte> bytes = jpeg;
        private int at = 2;
        private int held; // the byte whose bits are read now
        private int left; // how many of them are still to come

        private static int Two(ReadOnlySpan<byte> x) => x[0] << 8 | x[1];

        public PictureLight Read()
        {
            var (steps, averages, details) = (new int[4], new Codes?[4], new Codes?[4]);
            Part[] parts = [];
            var (wide, high, columns, rows, every) = (0, 0, 0, 0, 0);
            while (true)
            {
                if (bytes[at] != 0xFF)
                    throw new InvalidDataException();
                var (mark, end) = (bytes[at + 1], at + 2 + Two(bytes[(at + 2)..]));
                var part = bytes[(at + 4)..end];
                at = end;
                switch (mark)
                {
                    case 0xDB: // how coarse each value is. Only that of the average counts here
                        for (; part.Length > 0; part = part[(part[0] >> 4 == 0 ? 65 : 129)..])
                            steps[part[0] & 3] = part[0] >> 4 == 0 ? part[1] : Two(part[1..]);
                        break;
                    case 0xC4:
                        while (part.Length > 0)
                        {
                            var sum = 0;
                            foreach (var n in part[1..17])
                                sum += n;
                            (part[0] >> 4 == 0 ? averages : details)[part[0] & 3] = new(
                                part[1..17],
                                part[17..(17 + sum)]
                            );
                            part = part[(17 + sum)..];
                        }
                        break;
                    case 0xDD:
                        every = Two(part);
                        break;
                    case 0xC0:
                        (high, wide, parts) = (Two(part[1..]), Two(part[3..]), new Part[part[5]]);
                        if (wide is < 1 or > MostSide || high is < 1 or > MostSide || parts.Length is not (1 or 3))
                            throw new InvalidDataException();
                        var (across, down) = (1, 1);
                        for (var i = 0; i < parts.Length; i++)
                        {
                            var said = part[(6 + 3 * i)..];
                            var (x, y) = (said[1] >> 4, said[1] & 15);
                            if (x is < 1 or > 4 || y is < 1 or > 4)
                                throw new InvalidDataException();
                            if (parts.Length == 1)
                                (x, y) = (1, 1); // alone it has one block after the other
                            parts[i] = new()
                            {
                                Id = said[0],
                                Blocks = x * y,
                                Table = said[2] & 3,
                            };
                            (across, down) = (Math.Max(across, x), Math.Max(down, y));
                        }
                        (columns, rows) = ((wide + 8 * across - 1) / (8 * across), (high + 8 * down - 1) / (8 * down));
                        break;
                    case 0xDA:
                        if (parts.Length == 0 || part[0] != parts.Length)
                            throw new InvalidDataException();
                        for (var i = 0; i < parts.Length; i++)
                        {
                            if (part[1 + 2 * i] != parts[i].Id)
                                throw new InvalidDataException();
                            var tables = part[2 + 2 * i];
                            (parts[i].Averages, parts[i].Details) = (averages[tables >> 4 & 3], details[tables & 3]);
                        }
                        return new(columns, rows, Cells(columns * rows, parts, steps, every));
                    case 0xC1 or 0xC2 or 0xC3 or (>= 0xC5 and <= 0xCF) or 0xD9:
                        throw new InvalidDataException(); // another kind of JPEG, or its end
                }
            }
        }

        private Vector3[] Cells(int count, Part[] parts, int[] steps, int every)
        {
            var cells = new Vector3[count];
            Span<float> value = stackalloc float[3];
            for (var n = 0; n < count; n++)
            {
                if (every > 0 && n > 0 && n % every == 0)
                    StartAnew(parts);
                value.Clear();
                for (var i = 0; i < parts.Length; i++)
                {
                    for (var block = 0; block < parts[i].Blocks; block++)
                        value[i] += Average(parts[i]);
                    value[i] *= steps[parts[i].Table] / 8f / parts[i].Blocks;
                }
                var (light, blue, red) = (value[0] + 128, value[1], value[2]);
                cells[n] = Vector3.Clamp(
                    new Vector3(light + 1.402f * red, light - 0.344136f * blue - 0.714136f * red, light + 1.772f * blue)
                        / 255,
                    Vector3.Zero,
                    Vector3.One
                );
            }
            return cells;
        }

        /// <summary>The average of the next block. What else is in the block is only skipped.</summary>
        private int Average(Part part)
        {
            if (part.Averages is not { } averages || part.Details is not { } details)
                throw new InvalidDataException();
            var size = averages.Next(ref this);
            if (size > 0)
            {
                var said = Take(size);
                part.Last += said < 1 << size - 1 ? said - (1 << size) + 1 : said;
            }
            for (var k = 1; k < 64; k++)
            {
                var said = details.Next(ref this);
                if ((said & 15) == 0)
                {
                    if (said != 0xF0)
                        break; // nothing else in it
                    k += 15;
                    continue;
                }
                k += said >> 4;
                Take(said & 15);
            }
            return part.Last;
        }

        /// <summary>
        /// A mark between two parts of the picture, so that a fault in one of them doesn't reach the next.
        /// </summary>
        private void StartAnew(Part[] parts)
        {
            left = 0;
            if (bytes[at] != 0xFF || bytes[at + 1] is < 0xD0 or > 0xD7)
                throw new InvalidDataException();
            at += 2;
            foreach (var part in parts)
                part.Last = 0;
        }

        private int Take(int count)
        {
            if (count > 15)
                throw new InvalidDataException();
            var value = 0;
            for (var i = 0; i < count; i++)
                value = value << 1 | Bit();
            return value;
        }

        public int Bit()
        {
            if (left == 0)
            {
                (held, left) = (bytes[at++], 8);
                if (held == 0xFF && bytes[at++] != 0)
                    throw new InvalidDataException(); // a mark, where more of the picture has to be
            }
            return held >> --left & 1;
        }
    }
}
