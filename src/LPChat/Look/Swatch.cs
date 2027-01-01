// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>A round color to choose, among others.</summary>
internal static class Swatch
{
    private static readonly Vector4 onBright = Palette.Hex(0x15171f);

    /// <summary>
    /// At the cursor, and true when it was clicked. On: it is the one that is chosen, with a ring around it and a tick.
    /// Bright: a white tick wouldn't be seen on it. Icon: stands on it all the time.
    /// </summary>
    public static bool Draw(string id, string name, Vector4 color, float side, bool on, bool bright, Icon? icon = null)
    {
        var clicked = Theme.Hit(id, new(side));
        Theme.Tip(name);
        var (middle, over, draw) = (
            ImGui.GetItemRectMin() + new Vector2(side / 2),
            ImGui.IsItemHovered(),
            ImGui.GetWindowDrawList()
        );
        if (on)
        {
            Theme.Disc(middle, side / 2 + Theme.Px(4), Theme.Text);
            Theme.Disc(middle, side / 2 + Theme.Px(2), Theme.Card);
        }
        Theme.Disc(middle, side / 2, color);
        if (icon != null || on)
            Icons.Draw(
                draw,
                icon ?? Icon.Ok,
                middle - new Vector2(Theme.Px(10)),
                Theme.Px(20),
                icon != null ? Theme.Text
                    : bright ? onBright
                    : Theme.White
            );
        if (!on)
            // or black would be lost on a dark card, and white on a light one
            draw.AddCircle(middle, side / 2 - 0.5f, Theme.U32(Theme.Text with { W = over ? 0.7f : 0.18f }), 0, 1);
        return clicked;
    }
}
