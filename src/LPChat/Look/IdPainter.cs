// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Paints a custom ID with its star, or the name of a venue or group, into a picture, with a glow that is really
/// blurred. It is done as a browser does it with text: every letter has two shadows of its own color, and lies over
/// those of the letter before it. If one color is above the other, star and letters are one shape, and its two shadows
/// are cast one after the other.
/// </summary>
internal static class IdPainter
{
    /// <summary>
    /// The dots from the upper left, with four bytes each: red, green, blue, and how opaque it is. The colors aren't
    /// multiplied with that. Left and Baseline: where the first letter begins. All around is room for the glow.
    /// </summary>
    internal sealed record Picture(byte[] Dots, int Width, int Height, int Left, int Baseline);

    /// <summary>A letter, star or dot, where it begins in design pixels, and its color.</summary>
    internal readonly record struct Sign(char Letter, float X, int Rgb);

    /// <summary>
    /// What stands in a row, and how wide that is in design pixels. Shown: how many letters of the text. If that aren't
    /// all of them, dots stand for the rest. The stars of an ID are always there, and every letter has the color that
    /// it has in the whole text. Size: of the letters, in design pixels.
    /// </summary>
    public static (Sign[] Signs, float Wide) Row(Painted id, int shown, float size)
    {
        var (own, signs, x, before) = (IdLetters.Own, new List<Sign>(), 0f, '\0');
        var beside = id.Stars switch // each star with a space
        {
            null => 0,
            Stars.Both => 4,
            _ => 2,
        };
        var last = Math.Max(1, id.Text.Length + beside - 1);

        void End(char next)
        {
            if (before == '\0')
                return;
            x += (own.Wide(before) + own.Kerning(before, next)) * size;
            // letters with colors of their own are laid out one by one
            if (!IsDown(id))
                x = MathF.Ceiling(x * Parts - 0.001f) / Parts;
        }

        void Add(char letter, int place)
        {
            End(letter);
            signs.Add(new(letter, x, id.Into is { } into ? Mixed(id.Color, into, place / (float)last) : id.Color));
            before = letter;
        }

        var first = 0;
        if (id.Stars is Stars.Left or Stars.Both)
        {
            Add(IdLetters.Star, 0);
            Add(' ', 1);
            first = 2;
        }
        for (var i = 0; i < Math.Min(shown, id.Text.Length); i++)
            Add(id.Text[i], first + i);
        if (shown < id.Text.Length)
            for (var i = 0; i < 3; i++)
                Add(IdLetters.Dot, first + shown);
        if (id.Stars is Stars.Right or Stars.Both)
        {
            Add(' ', last - 1);
            Add(IdLetters.Star, last);
        }
        End('\0');
        return ([.. signs], x);
    }

    private const float Parts = 64; // a browser lays out in so many parts of a design pixel

    /// <summary>Evenly between two colors, each of red, green and blue by itself.</summary>
    private static int Mixed(int from, int to, float part)
    {
        var mixed = 0;
        for (var shift = 16; shift >= 0; shift -= 8)
            mixed |= (int)MathF.Floor((from >> shift & 255) * (1 - part) + (to >> shift & 255) * part + 0.5f) << shift;
        return mixed;
    }

    /// <summary>
    /// How far a shadow spreads, as the standard deviation of its blur in design pixels, and how opaque it is.
    /// </summary>
    internal readonly record struct Shadow(float Spread, float Strength);

    /// <summary>The two shadows of a text, the closer one first.</summary>
    internal static (Shadow Near, Shadow Far) Shadows(Painted id)
    {
        static float Strength(float part) => MathF.Round(MathF.Min(1, part) * 255) / 255;

        var (glow, blur) = ((float)id.Glow, (float)id.Blur);
        return IsDown(id)
            ? (new(0.5f + blur * 0.05f, Strength(glow * 0.011f)), new(1 + blur * 0.13f, Strength(glow * 0.009f)))
            : (
                new((1 + blur * 0.09f) / 2, Strength(glow * 0.013f)),
                new((2 + blur * 0.21f) / 2, Strength(glow * 0.011f))
            );
    }

    private static bool IsDown(Painted id) => id is { Down: true, Into: not null };

    private const float ReachOf = 3; // so many standard deviations away nothing is left of a shadow

    // letters like J reach out of their own width, by less than this part of the size
    private const float Overhang = 0.1f;

    /// <summary>
    /// Size: of the letters, in design pixels. Unit: dots of the screen for each design pixel. Shown: as in
    /// <see cref="Row"/>.
    /// </summary>
    public static Picture Paint(Painted id, int shown, float size, float unit)
    {
        var ((signs, wide), (near, far), own) = (Row(id, shown, size), Shadows(id), IdLetters.Own);
        var letter = size * unit;
        var reach =
            id.Glow == 0 ? 0
            : IsDown(id) ? near.Spread + far.Spread
            : far.Spread;
        var room = (int)MathF.Ceiling(reach * unit * ReachOf + Overhang * letter) + 2;
        // the line that the colors run down in, in whole design pixels
        var (above, below) = (MathF.Round(own.Line.Above * size) * unit, MathF.Round(own.Line.Below * size) * unit);
        var baseline = room + (int)MathF.Ceiling(above);
        var canvas = new Canvas(
            2 * room + (int)MathF.Ceiling(wide * unit) + 1,
            baseline + (int)MathF.Ceiling(below) + room
        );
        if (IsDown(id))
        {
            var word = canvas.Plane();
            var box = default(Box);
            foreach (var sign in signs)
                box = box.With(canvas.Fill(word, own.Shape(sign.Letter), room + Snap(sign.X * unit), baseline, letter));
            canvas.Strengthen(word, box, 0); // the colors come later, so these letters count as black
            var (top, high) = (baseline - above, above + below);
            canvas.Over(word, box, y => Between(id.Color, id.Into!.Value, Down((y + 0.5f - top) / high)));
            if (id.Glow > 0)
            {
                var color = Color(Mixed(id.Color, id.Into!.Value, 0.6f));
                box = canvas.Under(box, color, near.Strength, near.Spread * unit);
                canvas.Under(box, color, far.Strength, far.Spread * unit);
            }
        }
        else
            foreach (var sign in signs)
            {
                if (own.Shape(sign.Letter).Length == 0)
                    continue; // a space
                var (plane, color) = (canvas.Plane(), Color(sign.Rgb));
                var box = canvas.Fill(plane, own.Shape(sign.Letter), room + Snap(sign.X * unit), baseline, letter);
                if (id.Glow > 0)
                {
                    canvas.Cast(plane, box, color, far.Strength, far.Spread * unit);
                    canvas.Cast(plane, box, color, near.Strength, near.Spread * unit);
                }
                canvas.Strengthen(plane, box, Light(sign.Rgb));
                canvas.Over(plane, box, _ => color);
                canvas.Back(plane, box);
            }
        return new(canvas.Bytes(Color(signs[0].Rgb)), canvas.Width, canvas.Height, room, baseline);
    }

    /// <summary>
    /// Where a letter begins, as in a browser: at a quarter of a dot, and then at the closest sample of
    /// <see cref="Canvas.Fill"/>.
    /// </summary>
    private static float Snap(float x) =>
        MathF.Floor(MathF.Floor(x * 4 + 0.5f) / 4 * Canvas.SamplesAcross + 0.5f) / Canvas.SamplesAcross;

    private static Vector3 Color(int rgb) => new Vector3(rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255) / 255;

    internal static Vector3 Between(int from, int to, float part) =>
        Vector3.Lerp(Color(from), Color(to), Math.Clamp(part, 0, 1));

    /// <summary>
    /// How much of the lower color there is, so far down in the line. Both have some room of their own, or neither
    /// would be seen in the letters.
    /// </summary>
    internal static float Down(float part) => (part - 0.32f) / 0.4f;

    /// <summary>From how colors are written down to how much light that is, and back: the curve of sRGB.</summary>
    private static float ToLight(float part) =>
        part <= 0.04045f ? part / 12.92f : MathF.Pow((part + 0.055f) / 1.055f, 2.4f);

    private static float FromLight(float light) =>
        light <= 0.0031308f ? light * 12.92f : 1.055f * MathF.Pow(light, 1 / 2.4f) - 0.055f;

    /// <summary>
    /// How light a color is for the eye, from 0 to 1. A browser only tells eight steps apart, first of red, green and
    /// blue and then of the three together.
    /// </summary>
    private static float Light(int rgb)
    {
        static int Step(int part)
        {
            var step = (part & 255) >> 5;
            return step << 5 | step << 2 | step >> 1;
        }

        return ((54 * Step(rgb >> 16) + 183 * Step(rgb >> 8) + 19 * Step(rgb)) / 256 >> 5) / 7f;
    }

    /// <summary>A part of the picture. Right and Bottom are the first column and row that don't belong to it.</summary>
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public Box With(Box other) =>
            Right == 0 ? other
            : other.Right == 0 ? this
            : new(
                Math.Min(Left, other.Left),
                Math.Min(Top, other.Top),
                Math.Max(Right, other.Right),
                Math.Max(Bottom, other.Bottom)
            );
    }

    /// <summary>What is painted so far, with the colors multiplied with how opaque they are.</summary>
    private sealed class Canvas(int width, int height)
    {
        public int Width => width;
        public int Height => height;

        private readonly Vector4[] dots = new Vector4[width * height];
        private readonly Stack<float[]> empty = new();

        /// <summary>
        /// How much of each dot is covered: nothing yet. Every letter needs three, so they are used again, see
        /// <see cref="Back"/>.
        /// </summary>
        public float[] Plane() => empty.TryPop(out var plane) ? plane : new float[width * height];

        /// <summary>Nobody needs this one any more. Box: outside of it nothing is covered.</summary>
        public void Back(float[] plane, Box box)
        {
            for (var y = box.Top; y < box.Bottom; y++)
                Array.Clear(plane, y * width + box.Left, box.Right - box.Left);
            empty.Push(plane);
        }

        private Box Grown(Box box, int by) =>
            new(
                Math.Max(0, box.Left - by),
                Math.Max(0, box.Top - by),
                Math.Min(width, box.Right + by),
                Math.Min(height, box.Bottom + by)
            );

        /// <summary>
        /// Adds how much of each dot a letter covers, the way Windows does it for a browser: by samples, of which those
        /// in the middle of a dot count for more, and which reach a little into the dots beside it. Gives the part of
        /// the plane that the letter is in.
        /// </summary>
        public Box Fill(float[] plane, Vector2[][] shape, float x, float baseline, float size)
        {
            if (shape.Length == 0)
                return default;
            var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
            foreach (var line in shape)
            foreach (var p in line)
                (min, max) = (Vector2.Min(min, p), Vector2.Max(max, p));
            var box = new Box(
                (int)MathF.Floor(x + min.X * size) - 1,
                (int)MathF.Floor(baseline - max.Y * size),
                (int)MathF.Ceiling(x + max.X * size) + 1,
                (int)MathF.Ceiling(baseline - min.Y * size)
            );
            var edges = new List<float>();
            for (var row = box.Top * Down.Length; row < box.Bottom * Down.Length; row++)
            {
                Crossings(edges, shape, (baseline - (row + 0.5f) / Down.Length) / size);
                var (weight, start) = (Down[row % Down.Length], row / Down.Length * width);
                for (var i = 0; i + 1 < edges.Count; i += 2)
                {
                    var to = (x + edges[i + 1] * size) * SamplesAcross - 0.5f;
                    for (var n = (int)MathF.Ceiling((x + edges[i] * size) * SamplesAcross - 0.5f); n < to; n++)
                    for (var dot = (n - 2) / SamplesAcross; dot * SamplesAcross <= n + 2; dot++)
                        if (n - dot * SamplesAcross + 2 is var at && at < Across.Length)
                            plane[start + dot] += weight * Across[at];
                }
            }
            return box;
        }

        public const int SamplesAcross = 6;

        /// <summary>
        /// What each sample counts, from two before the left edge of a dot to two behind its right one.
        /// </summary>
        private static ReadOnlySpan<float> Across =>
            [1 / 18f, 1 / 18f, 2 / 18f, 2 / 18f, 3 / 18f, 3 / 18f, 2 / 18f, 2 / 18f, 1 / 18f, 1 / 18f];

        private static ReadOnlySpan<float> Down => [4 / 36f, 9 / 36f, 10 / 36f, 9 / 36f, 4 / 36f];

        /// <summary>Where the edges of a shape are at this height, from the left: in, out, in, out.</summary>
        private static void Crossings(List<float> edges, Vector2[][] shape, float y)
        {
            edges.Clear();
            foreach (var line in shape)
                for (var i = 0; i < line.Length; i++)
                {
                    var (a, b) = (line[i], line[(i + 1) % line.Length]);
                    if (a.Y > y != b.Y > y)
                        edges.Add(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
                }
            edges.Sort();
        }

        /// <summary>
        /// Makes the edges of light letters a little stronger, as a browser does, or they look thinner than dark ones.
        /// Light: how light the letters are for the eye, from 0 to 1.
        /// </summary>
        public void Strengthen(float[] plane, Box box, float light)
        {
            var (ink, ground) = (ToLight(light), ToLight(1 - light));
            for (var y = box.Top; y < box.Bottom; y++)
            for (var i = y * width + box.Left; i < y * width + box.Right; i++)
            {
                var part = MathF.Min(1, plane[i]);
                part += (1 - part) * part * ground;
                plane[i] = (FromLight(ink * part + ground * (1 - part)) - (1 - light)) / (2 * light - 1);
            }
        }

        /// <summary>Lays a color over it, as opaque as the plane says.</summary>
        public void Over(float[] plane, Box box, Func<int, Vector3> color, float strength = 1)
        {
            for (var y = box.Top; y < box.Bottom; y++)
            {
                var ink = new Vector4(color(y), 1);
                for (var i = y * width + box.Left; i < y * width + box.Right; i++)
                    if (plane[i] > 0)
                        dots[i] = ink * (plane[i] * strength) + dots[i] * (1 - plane[i] * strength);
            }
        }

        /// <summary>The blurred shadow of a letter, over everything that is there.</summary>
        public void Cast(float[] plane, Box box, Vector3 color, float strength, float spread)
        {
            var (blurred, all) = Blurred(plane, box, spread < 2 ? Gauss(spread) : ThreeEven(spread));
            Over(blurred, all, _ => color, strength);
            Back(blurred, all);
        }

        /// <summary>The blurred shadow of all that is there, below it. Gives how far it goes.</summary>
        public Box Under(Box box, Vector3 color, float strength, float spread)
        {
            var plane = Plane();
            for (var y = box.Top; y < box.Bottom; y++)
            for (var i = y * width + box.Left; i < y * width + box.Right; i++)
                plane[i] = dots[i].W;
            var (blurred, all) = Blurred(plane, box, ThreeEven(spread));
            for (var y = all.Top; y < all.Bottom; y++)
            for (var i = y * width + all.Left; i < y * width + all.Right; i++)
                dots[i] += new Vector4(color, 1) * (blurred[i] * strength * (1 - dots[i].W));
            return all;
        }

        /// <summary>First along the rows and then down the columns.</summary>
        private (float[] Plane, Box Box) Blurred(float[] plane, Box box, float[] weights)
        {
            var all = Grown(box, weights.Length - 1);
            var (rows, blurred) = (Plane(), Plane());
            for (var y = box.Top; y < box.Bottom; y++)
            for (var x = box.Left; x < box.Right; x++)
            {
                if (plane[y * width + x] is not (> 0 and var here))
                    continue;
                for (
                    var i = Math.Max(all.Left, x - weights.Length + 1);
                    i < Math.Min(all.Right, x + weights.Length);
                    i++
                )
                    rows[y * width + i] += here * weights[Math.Abs(i - x)];
            }
            for (var y = box.Top; y < box.Bottom; y++)
            for (
                var to = Math.Max(all.Top, y - weights.Length + 1);
                to < Math.Min(all.Bottom, y + weights.Length);
                to++
            )
            {
                var weight = weights[Math.Abs(to - y)];
                for (var x = all.Left; x < all.Right; x++)
                    blurred[to * width + x] += rows[y * width + x] * weight;
            }
            Back(rows, all);
            return (blurred, all);
        }

        /// <summary>
        /// How much of a dot goes to itself, to the one beside it, and so on. In both directions it is 1. This is the
        /// curve of Gauss for whole dots, as far as that is more than a hundredth. A browser has it for the narrow
        /// shadows of letters.
        /// </summary>
        private static float[] Gauss(float spread)
        {
            const int Turns = 256;
            var weights = new List<float>();
            for (var weight = 1f; weight > 0.01f; )
            {
                weight = 0;
                for (var n = 0; n < Turns; n++)
                {
                    var turn = (n + 0.5f) * MathF.PI / Turns;
                    weight +=
                        MathF.Exp(spread * spread * (MathF.Cos(turn) - 1)) * MathF.Cos(weights.Count * turn) / Turns;
                }
                if (weight > 0.01f)
                    weights.Add(weight);
            }
            var sum = 0f;
            for (var i = 0; i < weights.Count; i++)
                sum += (i == 0 ? 1 : 2) * weights[i];
            for (var i = 0; i < weights.Count; i++)
                weights[i] /= sum;
            return [.. weights];
        }

        /// <summary>
        /// The same for every other shadow: three even blurs in a row, as the standard for filters describes it. With a
        /// very small spread that is none at all.
        /// </summary>
        private static float[] ThreeEven(float spread)
        {
            var wide = Math.Max(1, (int)MathF.Floor(spread * 3 * MathF.Sqrt(MathF.Tau) / 4 + 0.5f));
            float[] weights = [1];
            foreach (var by in new[] { wide, wide, wide % 2 == 0 ? wide + 1 : wide })
            {
                var wider = new float[weights.Length + by - 1];
                for (var i = 0; i < weights.Length; i++)
                for (var n = 0; n < by; n++)
                    wider[i + n] += weights[i] / by;
                weights = wider;
            }
            return weights[(weights.Length / 2)..];
        }

        /// <summary>
        /// As the graphics card wants it. Clear: the color of dots where nothing is. It can't be seen, but a color
        /// between two dots mustn't get dark at the edge.
        /// </summary>
        public byte[] Bytes(Vector3 clear)
        {
            var bytes = new byte[dots.Length * 4];
            for (var i = 0; i < dots.Length; i++)
            {
                var dot = dots[i];
                var color = dot.W > 0 ? new Vector3(dot.X, dot.Y, dot.Z) / dot.W : clear;
                for (var n = 0; n < 3; n++)
                    bytes[4 * i + n] = (byte)Math.Clamp(MathF.Round(color[n] * 255), 0, 255);
                bytes[4 * i + 3] = (byte)Math.Clamp(MathF.Round(dot.W * 255), 0, 255);
            }
            return bytes;
        }
    }
}
