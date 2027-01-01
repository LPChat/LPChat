// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace LPChat;

/// <summary>
/// The shapes that a custom ID and the name of a venue or group are made of: letters of Noto Sans Bold, out of the font
/// file in this plugin, and a star and a dot of our own. Every measure is in parts of the letter size. Shapes begin at
/// the left end of the baseline and go upwards.
/// </summary>
internal sealed class IdLetters
{
    public const char Star = '\u2726';
    public const char Dot = '.';
    private const char Last = '\u2212'; // of those in the file

    private const int Steps = 8; // straight pieces for each curve
    private const float StarWide = 0.816f;
    private static readonly Vector2 starMiddle = new(0.41f, 0.3475f);
    private const float StarReach = 0.3725f; // from its middle to each of its four points
    private const float StarWaist = 0.0795f; // how far its curves are drawn towards the middle
    private const float StarPoint = 0.018f; // half of how wide a point is at its end
    private const float DotWide = 0.286f;
    private const float DotRadius = 0.088f;

    private static readonly Lazy<IdLetters> own = new(() =>
    {
        using var file = typeof(IdLetters).Assembly.GetManifestResourceStream("LPChat.NotoSansBold.ttf")!;
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return new(bytes.ToArray());
    });

    public static IdLetters Own => own.Value;

    private readonly Dictionary<char, (float Wide, Lazy<Vector2[][]> Shape)> letters = [];
    private readonly Dictionary<(char, char), float> kerning = [];

    /// <summary>From the baseline to the top of a line, and to its bottom.</summary>
    public (float Above, float Below) Line { get; }

    public float Wide(char letter) => letters[letter].Wide;

    /// <summary>Whether all of this can be written with them. The star is only for custom IDs.</summary>
    public bool Has(string text)
    {
        foreach (var letter in text)
            if (letter == Star || !letters.ContainsKey(letter))
                return false;
        return true;
    }

    /// <summary>Closed lines from point to point. What lies inside of an odd number of them is filled.</summary>
    public Vector2[][] Shape(char letter) => letters[letter].Shape.Value;

    /// <summary>How much further apart than usual these two stand, or closer if it is below 0.</summary>
    public float Kerning(char left, char right) => kerning.GetValueOrDefault((left, right));

    /// <summary>
    /// File: a TrueType font whose letters are plain outlines, with a table of kerning in the old and simple form.
    /// </summary>
    public IdLetters(byte[] file)
    {
        var tables = new Dictionary<string, int>();
        for (var i = 0; i < U16(file, 4); i++)
            tables[System.Text.Encoding.ASCII.GetString(file, 12 + 16 * i, 4)] = (int)U32(file, 12 + 16 * i + 8);
        float em = U16(file, tables["head"] + 18);
        var longPlaces = U16(file, tables["head"] + 50) == 1;
        Line = (S16(file, tables["hhea"] + 4) / em, -S16(file, tables["hhea"] + 6) / em);
        var wides = U16(file, tables["hhea"] + 34);

        int Place(int glyph) =>
            tables["glyf"]
            + (longPlaces ? (int)U32(file, tables["loca"] + 4 * glyph) : 2 * U16(file, tables["loca"] + 2 * glyph));

        var numbers = new Dictionary<int, char>();
        for (var c = ' '; c <= Last; c++)
        {
            if (Glyph(file, tables["cmap"], c) is not (> 0 and var glyph))
                continue;
            numbers[glyph] = c;
            letters[c] = (
                U16(file, tables["hmtx"] + 4 * Math.Min(glyph, wides - 1)) / em,
                new(() => Place(glyph + 1) > Place(glyph) ? Read(file, Place(glyph), em) : [])
            );
        }
        letters[Star] = (StarWide, new(() => [StarShape()]));
        letters[Dot] = (DotWide, new(() => [DotShape()]));
        if (!tables.TryGetValue("kern", out var kern))
            return;
        for (var i = 0; i < U16(file, kern + 10); i++)
        {
            var pair = kern + 18 + 6 * i;
            if (
                numbers.TryGetValue(U16(file, pair), out var left)
                && numbers.TryGetValue(U16(file, pair + 2), out var to)
            )
                kerning[(left, to)] = S16(file, pair + 4) / em;
        }
    }

    private static int U16(byte[] file, int at) => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));

    private static int S16(byte[] file, int at) => BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(at));

    private static uint U32(byte[] file, int at) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));

    /// <summary>The number of the outline for this letter, or 0 if there is none.</summary>
    private static int Glyph(byte[] file, int cmap, char letter)
    {
        var table = cmap + (int)U32(file, cmap + 8);
        var twice = U16(file, table + 6);
        for (var i = 0; i < twice; i += 2)
        {
            if (U16(file, table + 14 + i) < letter)
                continue;
            var (from, delta) = (U16(file, table + 16 + twice + i), U16(file, table + 16 + 2 * twice + i));
            if (letter < from)
                return 0;
            var place = table + 16 + 3 * twice + i;
            if (U16(file, place) is not (> 0 and var offset))
                return letter + delta & 0xFFFF;
            return U16(file, place + offset + 2 * (letter - from)) is > 0 and var glyph ? glyph + delta & 0xFFFF : 0;
        }
        return 0;
    }

    /// <summary>One outline: lines and curves with one point beside the line, as TrueType has them.</summary>
    private static Vector2[][] Read(byte[] file, int at, float em)
    {
        var lines = S16(file, at);
        var ends = new int[lines];
        for (var i = 0; i < lines; i++)
            ends[i] = U16(file, at + 10 + 2 * i);
        var count = lines == 0 ? 0 : ends[^1] + 1;
        at += 10 + 2 * lines;
        at += 2 + U16(file, at);
        var flags = new byte[count];
        for (var i = 0; i < count; i++)
        {
            flags[i] = file[at++];
            if ((flags[i] & 8) != 0)
                for (var again = file[at++]; again > 0; again--)
                    flags[i + 1] = flags[i++];
        }
        var points = new Vector2[count];
        for (var axis = 0; axis < 2; axis++)
        {
            var (small, same, value) = (2 << axis, 16 << axis, 0);
            for (var i = 0; i < count; i++)
            {
                if ((flags[i] & small) != 0)
                    value += (flags[i] & same) != 0 ? file[at++] : -file[at++];
                else if ((flags[i] & same) == 0)
                {
                    value += S16(file, at);
                    at += 2;
                }
                points[i][axis] = value / em;
            }
        }
        var shape = new Vector2[lines][];
        for (var i = 0; i < lines; i++)
            shape[i] = Smooth(
                points.AsSpan((i == 0 ? 0 : ends[i - 1] + 1)..(ends[i] + 1)),
                flags.AsSpan((i == 0 ? 0 : ends[i - 1] + 1)..(ends[i] + 1))
            );
        return shape;
    }

    /// <summary>Two points beside the line in a row have one on the line halfway between them.</summary>
    private static Vector2[] Smooth(ReadOnlySpan<Vector2> points, ReadOnlySpan<byte> flags)
    {
        static bool On(byte flag) => (flag & 1) != 0;

        var line = new List<Vector2>();
        var n = points.Length;
        var from =
            On(flags[0]) ? points[0]
            : On(flags[^1]) ? points[^1]
            : (points[0] + points[^1]) / 2;
        line.Add(from);
        for (var i = On(flags[0]) ? 1 : 0; i < n + (On(flags[0]) ? 1 : 0); i++)
        {
            if (On(flags[i % n]))
            {
                line.Add(from = points[i % n]);
                continue;
            }
            var (beside, next) = (points[i % n], (i + 1) % n);
            var to = On(flags[next]) ? points[next] : (beside + points[next]) / 2;
            Curve(line, from, beside, to);
            from = to;
        }
        return [.. line];
    }

    private static void Curve(List<Vector2> line, Vector2 from, Vector2 beside, Vector2 to)
    {
        for (var i = 1; i <= Steps; i++)
        {
            var t = i / (float)Steps;
            line.Add((1 - t) * (1 - t) * from + 2 * (1 - t) * t * beside + t * t * to);
        }
    }

    /// <summary>Four points that are a little blunt, and between them curves that bend inwards.</summary>
    private static Vector2[] StarShape()
    {
        ReadOnlySpan<Vector2> ways = [new(1, 0), new(0, -1), new(-1, 0), new(0, 1)];
        var line = new List<Vector2>();
        for (var i = 0; i < 4; i++)
        {
            var (one, two) = (ways[i], ways[(i + 1) % 4]);
            var from = starMiddle + one * StarReach + two * StarPoint;
            line.Add(from);
            Curve(line, from, starMiddle + (one + two) * StarWaist, starMiddle + two * StarReach + one * StarPoint);
        }
        return [.. line];
    }

    private static Vector2[] DotShape()
    {
        var line = new Vector2[24];
        for (var i = 0; i < line.Length; i++)
        {
            var (sin, cos) = MathF.SinCos(-i * MathF.Tau / line.Length);
            line[i] = new Vector2(DotWide / 2, DotRadius) + new Vector2(cos, sin) * DotRadius;
        }
        return line;
    }
}
