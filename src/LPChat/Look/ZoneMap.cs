// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Seen from above: how far the player hears, and with focus where it gets quieter. Uses the same numbers as the sound
/// and the ring on the floor, from <see cref="FocusZone"/>.
/// </summary>
internal static class ZoneMap
{
    private const float High = 250;

    /// <param name="most">No higher than this: then all of it is smaller.</param>
    public static void Draw(VoiceSettings settings, float wide, bool focus, float most = float.MaxValue)
    {
        using var _ = Theme.OnDark();
        var high = MathF.Min(High * MathF.Min(wide / Theme.Px(360), 1) * Theme.U, most);
        var scale = high / High; // one pixel of the drawing
        var (at, size, draw) = (
            ImGui.GetCursorScreenPos(),
            new Vector2(wide, MathF.Round(high)),
            ImGui.GetWindowDrawList()
        );
        ImGui.Dummy(size);
        Theme.Trace("map", on: false);
        draw.AddRectFilled(at, at + size, Theme.U32(Theme.Map), Theme.Px(8));
        var (zone, middle) = (FocusZone.Of(settings), at + size / 2);
        // One scale for every setting, so that a circle grows with its setting. What is near has more room than what is
        // far: 80 yalms fit in, and one yalm can still be seen.
        float Out(float yalms) => 116 * MathF.Sqrt(MathF.Max(0, yalms) / 80) * scale;
        if (settings.Proximity)
        {
            var radius = Out(settings.MaxDistance);
            draw.AddCircleFilled(middle, radius, Theme.U32(Theme.GripDots with { W = 0.08f }), 64);
            var dash = MathF.Tau / MathF.Max(12, MathF.Round(MathF.Tau * radius / (9 * scale)));
            for (var angle = 0f; angle < MathF.Tau - dash / 2; angle += dash)
            {
                draw.PathArcTo(middle, radius, angle, angle + dash * 0.45f, 3);
                draw.PathStroke(Theme.U32(Theme.GripDots), ImDrawFlags.None, 2 * scale);
            }
        }
        if (focus)
        {
            draw.AddCircleFilled(middle, Out(zone.End), Theme.U32(Theme.White with { W = 0.06f }), 64);
            draw.AddCircle(middle, Out(zone.End), Theme.U32(Theme.White), 64, 2 * scale);
            draw.AddCircleFilled(middle, Out(zone.Full), Theme.U32(Theme.Ring with { W = 0.15f }), 64);
            draw.AddCircle(middle, Out(zone.Full), Theme.U32(Theme.Ring), 64, 3 * scale);
        }
        foreach (var p in (Vector2[])[new(-3, -4), new(6, 3), new(-10, 7), new(9, -9), new(17, 10)])
            draw.AddCircleFilled(
                middle + Vector2.Normalize(p) * Out(p.Length()),
                4.5f * scale,
                Theme.U32(Theme.Dim),
                12
            );
        draw.AddCircleFilled(middle, 6 * scale, Theme.U32(Theme.Live), 16);
        Theme.Put(middle + new Vector2(-Theme.Wide("You", Size.Small) / 2, 8 * scale), "You", Theme.Text, Size.Small);
    }

    /// <summary>
    /// What the rings on the floor mean, beside the mouse while it rests on the switch.
    /// </summary>
    public static void Tip(VoiceSettings settings)
    {
        Theme.BeginTip(12, 10);
        Draw(settings, Theme.Px(266), true);
        Theme.Gap(8);
        var zone = FocusZone.Of(settings);
        var (inner, outer) = Texts.Rings;
        Line(inner + ":", Theme.RingWord, $"clear within {Theme.Yalms(zone.Full)}");
        Line(outer + ":", Theme.Text, $"fades out by {Theme.Yalms(zone.End)}");
        Theme.EndTip();

        static void Line(string what, Vector4 color, string text)
        {
            var at = ImGui.GetCursorScreenPos();
            Theme.Put(at, what, color, Size.Small, bold: true);
            var left = Theme.Wide(what + " ", Size.Small, bold: true);
            Theme.Put(at + new Vector2(left, 0), text, Theme.Text, Size.Small);
            ImGui.Dummy(new(left + Theme.Wide(text, Size.Small), Theme.High(Size.Small)));
        }
    }
}
