// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

internal enum PearlLook
{
    Off,
    On,
    Deaf,
    Calling,
    Offline,
}

/// <summary>
/// Our logo, small enough for the game's top bar: a pearl with three bars of sound in a ring, a wing and a tail. It is
/// painted dot by dot in the very size that is needed, because a scaled picture would be blurred. The shapes are on a
/// square of 900, of which the upper left corner is at (95, 60).
/// </summary>
internal static class Pearl
{
    private static readonly Vector2 corner = new(95, 60);
    private static readonly Vector2 middle = new(484, 548);
    private const float Square = 900;
    private const float PearlRadius = 240;
    private const float RingRadius = 318;
    private const float GapRadius = 344;
    private const int Samples = 6; // samples for each dot, in both directions
    private static readonly List<(Vector2 Min, Vector2 Max)> free = []; // what the game's windows leave of it

    /// <summary>Where the middle of the pearl is, from 0 to 1. It turns around this when somebody calls.</summary>
    public static readonly Vector2 Middle = (middle - corner) / Square;

    private static readonly Vector2[][] feathers =
    [
        Feather(new(500, 250), new(700, 281), new(880, 110), new(850, 320), new(730, 420)),
        Feather(new(660, 330), new(800, 385), new(935, 290), new(890, 450), new(770, 520)),
        Feather(new(740, 440), new(830, 500), new(915, 460), new(880, 590), new(750, 640)),
        Feather(new(190, 620), new(235, 770), new(170, 885), new(310, 890), new(420, 835)), // the tail
    ];

    // From and To are the middles of their round ends
    private static readonly (float X, float From, float To)[] bars =
    [
        (374, 496, 600),
        (484, 431, 665),
        (594, 496, 600),
    ];

    private const float BarRadius = 33;

    /// <summary>Two curves, to the tip and back.</summary>
    private static Vector2[] Feather(Vector2 from, Vector2 over, Vector2 tip, Vector2 back, Vector2 to)
    {
        static Vector2 On(Vector2 a, Vector2 b, Vector2 c, float t) =>
            (1 - t) * (1 - t) * a + 2 * (1 - t) * t * b + t * t * c;

        return
        [
            .. Enumerable.Range(0, 12).Select(i => On(from, over, tip, i / 12f)),
            .. Enumerable.Range(0, 13).Select(i => On(tip, back, to, i / 12f)),
        ];
    }

    private static bool Inside(Vector2[] shape, Vector2 point)
    {
        var inside = false;
        for (int i = 0, j = shape.Length - 1; i < shape.Length; j = i++)
        {
            var (a, b) = (shape[i], shape[j]);
            if (a.Y > point.Y != b.Y > point.Y && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// The dots, four bytes each, from the upper left. Faded: grey and faint, because we aren't connected. In
    /// colorblind mode the ring is empty then, and the pearl has no sound in it while our microphone is off.
    /// </summary>
    public static byte[] Paint(int size, PearlLook look, bool faded)
    {
        var (ring, pearl, bar) = Theme.PearlColors(look);
        var empty = faded && Theme.Shapes;
        if (Theme.Shapes && look is not (PearlLook.On or PearlLook.Calling))
            bar = pearl;

        Vector4? At(Vector2 point)
        {
            if (look == PearlLook.Deaf && (point.X + point.Y) / 2 is >= 150 and <= 890)
            {
                var beside = MathF.Abs(point.X - point.Y) / MathF.Sqrt(2);
                if (beside < 39)
                    return Theme.PearlSlash;
                if (beside < 75)
                    return Theme.PearlEdge;
            }
            var far = Vector2.Distance(point, middle);
            if (far >= GapRadius)
                return feathers.Any(feather => Inside(feather, point)) ? ring : null;
            if (look == PearlLook.Offline && Theme.Shapes && far < PearlRadius)
                return null; // in colorblind mode the grey alone doesn't say it, so the ring is empty
            if (far >= RingRadius)
                return Theme.PearlEdge;
            if (far >= PearlRadius)
                return ring;
            if (empty)
                return null;
            foreach (var (x, from, to) in bars)
                if (Vector2.Distance(point, new(x, Math.Clamp(point.Y, from, to))) < BarRadius)
                    return bar;
            return pearl;
        }

        var (dots, step) = (new byte[size * size * 4], Square / size / Samples);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var (sum, hits) = (Vector3.Zero, 0);
            for (var i = 0; i < Samples * Samples; i++)
            {
                if (
                    At(corner + new Vector2(x * Samples + i % Samples + 0.5f, y * Samples + i / Samples + 0.5f) * step)
                    is not { } c
                )
                    continue;
                sum += new Vector3(c.X, c.Y, c.Z);
                hits++;
            }
            if (hits == 0)
                continue;
            var color = sum / hits;
            if (faded)
                color = new(Vector3.Dot(color, new(0.2126f, 0.7152f, 0.0722f)));
            var at = (y * size + x) * 4;
            (dots[at], dots[at + 1], dots[at + 2]) = (
                (byte)MathF.Round(color.X * 255),
                (byte)MathF.Round(color.Y * 255),
                (byte)MathF.Round(color.Z * 255)
            );
            dots[at + 3] = (byte)MathF.Round((faded ? 0.4f : 1) * 255 * hits / (Samples * Samples));
        }
        return dots;
    }

    /// <summary>
    /// At: its upper left corner. Turn in radians, around the pearl. Aside: pushed to the side, in dots of the bar.
    /// </summary>
    public static void Draw(
        ImDrawListPtr draw,
        ImTextureID picture,
        Vector2 at,
        float size,
        (float Turn, float Aside) shake,
        float scale
    )
    {
        var around = at + Middle * size;
        var (sin, cos) = MathF.SinCos(shake.Turn);

        Vector2 To(float x, float y)
        {
            var p = at + new Vector2(x, y) * size - around;
            return around + new Vector2(p.X * cos - p.Y * sin + shake.Aside * scale, p.X * sin + p.Y * cos);
        }

        draw.AddImageQuad(picture, To(0, 0), To(1, 0), To(1, 1), To(0, 1));
    }

    /// <summary>
    /// On the game's screen, with what there is new at its corner, but not where one of the game's windows lies.
    /// </summary>
    public static void OnScreen(
        ImTextureID picture,
        Vector2 at,
        float size,
        (float Turn, float Aside) shake,
        float scale,
        string news,
        IReadOnlyList<(Vector2 Min, Vector2 Max)> windows
    )
    {
        var draw = ImGui.GetBackgroundDrawList();
        var reach = new Vector2(16 * scale); // the number, and how far it swings when somebody calls
        if (!GameWindows.Cut((at - reach, at + new Vector2(size) + reach), windows, free))
            Paint();
        else
            foreach (var (min, max) in free)
            {
                draw.PushClipRect(min, max);
                Paint();
                draw.PopClipRect();
            }

        void Paint()
        {
            Draw(draw, picture, at, size, shake, scale);
            if (news != "")
                Number(draw, at + new Vector2(size - 2 * scale, 5 * scale), 14 * scale, news);
        }
    }

    /// <summary>
    /// The red number at its corner. It is drawn where no window is, so not with a window's own drawing.
    /// </summary>
    public static void Number(ImDrawListPtr draw, Vector2 middle, float high, string text)
    {
        var font = Theme.Fonts?.Of(Size.Small) is { IsNull: false } ours ? ours : ImGui.GetFont();
        var letters = high * 0.82f;
        var wide = ImGui.CalcTextSizeA(font, letters, float.MaxValue, 0, text, out _);
        var half = new Vector2(MathF.Max(high, wide.X + high * 0.55f), high) / 2;
        draw.AddRectFilled(
            middle - half - new Vector2(high * 0.12f),
            middle + half + new Vector2(high * 0.12f),
            Theme.U32(Theme.PearlEdge),
            high
        );
        draw.AddRectFilled(middle - half, middle + half, Theme.U32(Theme.Badge), high);
        draw.AddText(font, letters, middle - wide / 2, Theme.U32(Theme.White), text);
    }
}
