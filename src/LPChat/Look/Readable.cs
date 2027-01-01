// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;

namespace LPChat;

/// <summary>
/// How well a text can be read on what is behind it, measured as the rules for readable web pages do it.
/// </summary>
internal static class Readable
{
    /// <summary>The least contrast that a text has with its ground.</summary>
    public const float Least = 4.5f;

    /// <summary>A little more than that, because a color on the screen is rounded.</summary>
    private const float Enough = Least + 0.1f;

    /// <summary>How bright a color is to the eye, 0 to 1.</summary>
    private static float Light(Vector4 color)
    {
        static float Part(float v) => v <= 0.03928f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        return 0.2126f * Part(color.X) + 0.7152f * Part(color.Y) + 0.0722f * Part(color.Z);
    }

    /// <summary>From 1 for the same color to 21 for black on white.</summary>
    public static float Contrast(Vector4 a, Vector4 b)
    {
        var (x, y) = (Light(a), Light(b));
        return (MathF.Max(x, y) + 0.05f) / (MathF.Min(x, y) + 0.05f);
    }

    public static bool Reads(Vector4 text, Vector4 ground) => Contrast(text, ground) >= Enough;

    /// <summary>
    /// This color, or if it can't be read on that ground, one as near to it as can be: darker on a light ground,
    /// lighter on a dark one.
    /// </summary>
    public static Vector4 On(Vector4 ground, Vector4 color) => Stronger(ground, color, Missing(ground, color));

    /// <summary>How far a color has to go on that way before it can be read there, from 0 to 1.</summary>
    public static float Missing(Vector4 ground, Vector4 color)
    {
        if (Reads(color, ground))
            return 0;
        var (over, fits) = (0f, 1f);
        for (var i = 0; i < 10; i++)
        {
            var half = (over + fits) / 2;
            if (Reads(Stronger(ground, color, half), ground))
                fits = half;
            else
                over = half;
        }
        return fits;
    }

    /// <summary>A color after so much of the way to black on a light ground, or to white on a dark one.</summary>
    public static Vector4 Stronger(Vector4 ground, Vector4 color, float by) =>
        by == 0 ? color
        : Contrast(Black, ground) > Contrast(Theme.White, ground) ? Vector4.Lerp(color, Black, by)
        : Vector4.Lerp(color, Theme.White, by);

    public static readonly Vector4 Black = new(0, 0, 0, 1);
}
