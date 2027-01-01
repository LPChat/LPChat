// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// A small shape for each place somebody can talk in, for whoever can't go by the colours, and the megaphone of whoever
/// announces. A shape is white on a dark disc, so it can be seen on every ground.
/// </summary>
internal static class Shapes
{
    private static readonly Vector4 disc = Palette.Hex(0x10131c) with { W = 0.85f };

    /// <summary>
    /// Nearby a dot in a ring, for the party crossed swords, for a call a phone, for a venue or group a house. Size: of
    /// the disc.
    /// </summary>
    public static void Draw(ImDrawListPtr draw, Slot place, Vector2 middle, float size, float alpha = 1)
    {
        var unit = size / 16; // drawn on a 12 by 12 grid, and the disc is wider than that by 2 on every side
        var half = MathF.Max(0.6f, 0.8f * unit); // of the width of a line
        var ink = Theme.U32(Theme.White with { W = alpha });

        void Line(float x, float y, float toX, float toY) =>
            Round(
                draw,
                [middle + new Vector2(x - 6, y - 6) * unit, middle + new Vector2(toX - 6, toY - 6) * unit],
                half,
                ink
            );

        draw.AddCircleFilled(middle, size / 2, Theme.U32(disc with { W = disc.W * alpha }), 0);
        switch (place)
        {
            case Slot.Channel:
                Line(1.2f, 6, 6, 1.6f);
                Line(6, 1.6f, 10.8f, 6);
                Line(2.8f, 5, 2.8f, 10.4f);
                Line(2.8f, 10.4f, 9.2f, 10.4f);
                Line(9.2f, 10.4f, 9.2f, 5);
                break;
            case Slot.Party:
                Line(2, 2, 10, 10);
                Line(10, 2, 2, 10);
                Line(1.6f, 7.4f, 4.6f, 10.4f);
                Line(10.4f, 7.4f, 7.4f, 10.4f);
                break;
            case Slot.Call:
                Handset(draw, middle, unit, ink);
                break;
            default:
                draw.AddCircleFilled(middle, 2 * unit + half, ink, 0);
                draw.AddCircle(middle, 4.6f * unit, ink, 0, 2 * half);
                break;
        }
    }

    /// <summary>
    /// For whoever announces, with the same dark edge as the microphone. Middle: of all of it, with the two waves in
    /// front. Size: of the square that a microphone of this scale stands in. Voice: 0 to 1, how far out the waves are.
    /// At 0 they rest.
    /// </summary>
    public static void Megaphone(
        ImDrawListPtr draw,
        Vector2 middle,
        float size,
        Vector4 color,
        float alpha,
        float voice
    )
    {
        var unit = size / 24; // drawn on a grid 28 wide and 24 high
        var (half, edge) = (MathF.Max(0.65f, unit), MathF.Max(1, 1.4f * unit));
        voice = Math.Clamp(voice, 0, 1);
        Vector2 At(float x, float y) => middle + new Vector2(x - 14, y - 12) * unit;

        void Arc(Vector2 around, float radius, float from, float to, uint ink, float half)
        {
            draw.PathArcTo(around, radius * unit, from, to, 12);
            draw.PathStroke(ink, ImDrawFlags.None, 2 * half);
            foreach (var end in (ReadOnlySpan<float>)[from, to])
                draw.AddCircleFilled(
                    around + new Vector2(MathF.Cos(end), MathF.Sin(end)) * radius * unit,
                    half,
                    ink,
                    12
                );
        }

        void All(Vector4 paint, float half)
        {
            var ink = Theme.U32(paint with { W = paint.W * alpha });
            Round(draw, [At(5, 10.8f), At(19, 6), At(19, 18), At(5, 14)], half, ink);
            Arc(At(9.7f, 15.85f), 2.8f, 0.27f, 0.27f + MathF.PI, ink, half); // the handle
            Arc(At(19.2f, 12), 4.2f + 0.6f * voice, -0.735f, 0.735f, ink, half);
            Arc(At(19.2f, 12), 8 + 1.4f * voice, -0.735f, 0.735f, ink, half);
        }

        All(Theme.PearlEdge with { W = 0.9f }, half + edge);
        All(color, half);
    }

    /// <summary>
    /// What lies between these corners, clockwise, and this far around them, so all of its own corners are round. Two
    /// corners are a line with round ends.
    /// </summary>
    private static void Round(ImDrawListPtr draw, ReadOnlySpan<Vector2> corners, float radius, uint ink)
    {
        for (var i = 0; i < corners.Length; i++)
        {
            var at = corners[i];
            var from = Outwards(at - corners[(i + corners.Length - 1) % corners.Length]);
            var to = Outwards(corners[(i + 1) % corners.Length] - at);
            var (start, end) = (MathF.Atan2(from.Y, from.X), MathF.Atan2(to.Y, to.X));
            draw.PathArcTo(at, radius, start, end < start ? end + MathF.Tau : end, 6);
        }
        draw.PathFillConvex(ink);
    }

    /// <summary>Which way is out, seen from an edge that goes clockwise around something. One long.</summary>
    private static Vector2 Outwards(Vector2 edge) => Vector2.Normalize(new(edge.Y, -edge.X));

    // The handset of a phone, clockwise from where its inner side begins. It is bent between its two ends, which the
    // graphics can't fill in one go, so there it is filled in slices.
    private const int Slices = 6;

    private static readonly Vector2[] handset =
    [
        new(4.2f, 5.2f),
        .. Curve(new(4.2f, 5.2f), new(5.1f, 7), new(6.8f, 7.8f), Slices),
        new(8, 6.6f),
        new(10.6f, 7.8f),
        new(10.2f, 9.8f),
        .. Curve(new(10.2f, 9.8f), new(9.8f, 10.6f), new(9, 10.6f), 2),
        .. Curve(new(9, 10.6f), new(1.4f, 10), new(1.4f, 3), Slices + 4),
        .. Curve(new(1.4f, 3), new(1.4f, 2.2f), new(2.2f, 1.8f), 2),
        new(4.2f, 1.4f),
        new(5.4f, 4),
    ];

    private const int Mouthpiece = Slices + 7; // the last of its corners, which begin where the inner side ends
    private const int Earpiece = Mouthpiece + Slices; // the first of its corners, which go on to the very first

    /// <summary>From each of these points one step out of the handset.</summary>
    private static readonly Vector2[] around =
    [
        .. handset.Select(
            (at, i) =>
            {
                var from = Outwards(at - handset[(i + handset.Length - 1) % handset.Length]);
                var both = from + Outwards(handset[(i + 1) % handset.Length] - at);
                return both / Vector2.Dot(both, from);
            }
        ),
    ];

    private static IEnumerable<Vector2> Curve(Vector2 from, Vector2 control, Vector2 to, int steps) =>
        Enumerable
            .Range(1, steps)
            .Select(i => i / (float)steps)
            .Select(t => Vector2.Lerp(Vector2.Lerp(from, control, t), Vector2.Lerp(control, to, t), t));

    private static void Handset(ImDrawListPtr draw, Vector2 middle, float unit, uint ink)
    {
        Span<Vector2> at = stackalloc Vector2[handset.Length];
        for (var i = 0; i < at.Length; i++)
            at[i] = middle + (handset[i] - new Vector2(6)) * unit - around[i] / 2; // the outline below adds that much
        var flags = draw.Flags;
        // or a line would show between two pieces. The outline makes the edge smooth
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        foreach (var (first, last) in (ReadOnlySpan<(int, int)>)[(Slices, Mouthpiece), (Earpiece, at.Length)])
        {
            for (var i = first; i <= last; i++)
                draw.PathLineTo(at[i % at.Length]);
            draw.PathFillConvex(ink);
        }
        for (var i = 0; i < Slices; i++)
            draw.AddQuadFilled(at[i], at[i + 1], at[Earpiece - i - 1], at[Earpiece - i], ink);
        draw.Flags = flags;
        draw.AddPolyline(ref at[0], at.Length, ink, ImDrawFlags.Closed, 1);
    }
}
