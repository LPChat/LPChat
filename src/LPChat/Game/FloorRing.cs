// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Where the ring goes in this frame. View: from the world to the picture.
/// </summary>
public readonly record struct FloorView(Vector3 Feet, Matrix4x4 View, Vector2 Origin, Vector2 Size);

/// <summary>
/// The zone of Focus as rings on the floor: a red one where full volume ends, a thinner white one where the outside
/// volume begins. While the page with the distances is open there is a dashed one as well, for the farthest we hear.
/// Drawn on this player's screen only, behind all windows, the game's own too. View gives null when nothing may be
/// drawn: cutscenes, loading, group pose. In a match there are none, so that they give no advantage over the other
/// team.
/// </summary>
public sealed class FloorRing(
    VoiceSettings settings,
    RingShow show,
    Func<FloorView?> view,
    Func<Vector3, float, float?> ground,
    Func<IReadOnlyList<(Vector2 Min, Vector2 Max)>> windows
)
{
    private const float Idle = 0.45f; // how clear they are on that page while Focus is off
    private readonly RingLine inner = new();
    private readonly RingLine outer = new();
    private readonly RingLine range = new(dashed: true);
    private readonly ScreenLines lines = new();
    private readonly List<(Vector2 Min, Vector2 Max)> free = []; // what the game's windows leave of the picture

    /// <summary>What was drawn in the last frame. Lines: pieces of ring, 2 when both are whole.</summary>
    internal (float Strength, int Lines, FocusZone Zone) Shown { get; private set; }

    /// <summary>And of the farthest one: how clearly, how many dashes, how far.</summary>
    internal (float Strength, int Dashes, float Edge) Far { get; private set; }

    public void Draw(VoiceStatus status)
    {
        (Shown, Far) = (default, default);
        if (status.InMatch)
            return;
        var now = Environment.TickCount64;
        if (settings.Earmuffs && settings.EarmuffRingAlways)
            show.Keep(now); // with Focus off its switch isn't there either
        var page = show.OnPage(now);
        var strength = MathF.Max(show.Strength(now), page * (settings.Earmuffs ? 1 : Idle));
        if (strength <= 0 || view() is not { } floor)
            return;
        var cut = GameWindows.Cut((floor.Origin, floor.Origin + floor.Size), windows(), free);
        if (page > 0 && settings.Proximity)
        {
            range.Update(floor.Feet, settings.MaxDistance, ground);
            lines.Set(range, floor.View, floor.Origin, floor.Size);
            Paint(Theme.World.Grip, page, 3.2f, 3);
            Far = (page, lines.Lines.Count, settings.MaxDistance);
        }
        var zone = FocusZone.Of(settings);
        Shown = (strength, 0, zone);
        if (zone.End > zone.Full)
            Ring(outer, zone.End, Theme.White, 3.2f, 3);
        Ring(inner, zone.Full, Theme.FloorRed, 5.5f, 3);

        void Ring(RingLine ring, float edge, Vector4 color, float width, float rim)
        {
            ring.Update(floor.Feet, edge, ground);
            lines.Set(ring.Points, floor.View, floor.Origin, floor.Size);
            Paint(color, strength, width, rim);
            Shown = Shown with { Lines = Shown.Lines + lines.Lines.Count };
        }

        void Paint(Vector4 color, float strength, float width, float rim)
        {
            var draw = ImGui.GetBackgroundDrawList();
            if (!cut)
            {
                Lines(draw, color, strength, width, rim);
                return;
            }
            foreach (var (min, max) in free)
            {
                draw.PushClipRect(min, max);
                Lines(draw, color, strength, width, rim);
                draw.PopClipRect();
            }
        }

        void Lines(ImDrawListPtr draw, Vector4 color, float strength, float width, float rim)
        {
            var points = CollectionsMarshal.AsSpan(lines.Points);
            var unit = Theme.U;
            // a wider dark line under the coloured one: the edge that white needs on a bright floor, and red on a mid
            // one
            foreach (
                var (paint, wide) in new[]
                {
                    (Theme.World.Nav with { W = 0.85f * strength }, width + rim),
                    (color with { W = strength }, width),
                }
            )
            foreach (var (from, count, closed) in lines.Lines)
                draw.AddPolyline(
                    ref points[from],
                    count,
                    Theme.U32(paint),
                    closed ? ImDrawFlags.Closed : ImDrawFlags.None,
                    wide * unit
                );
        }
    }
}
