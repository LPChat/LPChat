// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>
/// What fills the top from edge to edge and fades out into what is below it: a picture, or as long as there is none a
/// plain color.
/// </summary>
internal static class Fade
{
    /// <summary>Until here all of it can be seen. A part of its height.</summary>
    private const float Whole = 0.38f;

    // How much of it can be seen further down.
    private static readonly (float Down, float Seen)[] steps = [(Whole, 1), (0.58f, 0.667f), (0.78f, 0.267f), (1, 0)];

    /// <summary>A picture is as wide as there is room, and what doesn't fit then is cut off above and below.</summary>
    public static void Draw(
        Vector2 at,
        Vector2 size,
        Vector4 color,
        float rounding,
        (Texture Texture, float Width, float Height)? picture = null
    )
    {
        var (draw, middle) = (ImGui.GetWindowDrawList(), MathF.Round(size.Y * Whole));
        var end = at + new Vector2(size.X, middle);
        if (picture is not var (texture, width, height))
        {
            draw.AddRectFilled(at, end, Theme.U32(color), rounding, ImDrawFlags.RoundCornersTop);
            for (var i = 1; i < steps.Length; i++)
            {
                var (upper, lower) = (Theme.U32(Seen(color, i - 1)), Theme.U32(Seen(color, i)));
                draw.AddRectFilledMultiColor(
                    at + new Vector2(0, Down(i - 1)),
                    at + new Vector2(size.X, Down(i)),
                    upper,
                    upper,
                    lower,
                    lower
                );
            }
            return;
        }
        var (from, to) = Theme.Cover(width, height, size);
        draw.AddImageRounded(
            texture.Id,
            at,
            end,
            from,
            new(to.X, Across(middle)),
            Theme.U32(Theme.White),
            rounding,
            ImDrawFlags.RoundCornersTop
        );
        // ImGui has no picture with another color at each corner, so its corners are written one by one
        draw.PushTextureID(texture.Id);
        for (var i = 1; i < steps.Length; i++)
        {
            var (upper, lower) = (Theme.U32(Seen(Theme.White, i - 1)), Theme.U32(Seen(Theme.White, i)));
            var (top, bottom) = (Down(i - 1), Down(i));
            draw.PrimReserve(6, 4);
            var first = (ushort)draw.VtxCurrentIdx; // only now, because in a long list it can begin at 0 again
            foreach (var corner in (ReadOnlySpan<int>)[0, 1, 2, 0, 2, 3])
                draw.PrimWriteIdx((ushort)(first + corner));
            draw.PrimWriteVtx(at + new Vector2(0, top), new(from.X, Across(top)), upper);
            draw.PrimWriteVtx(at + new Vector2(size.X, top), new(to.X, Across(top)), upper);
            draw.PrimWriteVtx(at + new Vector2(size.X, bottom), new(to.X, Across(bottom)), lower);
            draw.PrimWriteVtx(at + new Vector2(0, bottom), new(from.X, Across(bottom)), lower);
        }
        draw.PopTextureID();

        // where step i ends, in pixels
        float Down(int i) => MathF.Round(size.Y * steps[i].Down);

        // which part of the picture is so many pixels down
        float Across(float down) => from.Y + (to.Y - from.Y) * down / size.Y;
    }

    private static Vector4 Seen(Vector4 color, int i) => color with { W = color.W * steps[i].Seen };
}
