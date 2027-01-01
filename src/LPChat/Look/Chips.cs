// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Lays out small things beside each other, like tags, and goes on in the next line where there is no more room. High:
/// of a line, in pixels of this screen.
/// </summary>
internal sealed class Chips(float high, float gap = 6)
{
    private readonly Vector2 start = ImGui.GetCursorScreenPos();
    private readonly float room = Theme.Room;
    private readonly float between = Theme.Px(gap);
    private float x;
    private float y;

    public static float TagHigh => Theme.High(Size.Small) + Theme.Px(6);

    /// <summary>Where the next thing goes. Tall: how high it is, so that it stands in the middle of the line.</summary>
    public Vector2 Next(float wide, float tall)
    {
        if (x > 0 && x + wide > room + 1)
            (x, y) = (0, y + high + between);
        var at = start + new Vector2(x, y + MathF.Round((high - tall) / 2));
        x += wide + between;
        return at;
    }

    /// <summary>The page goes on below all of them.</summary>
    public void End()
    {
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new(room, x > 0 ? y + high : 0));
    }

    /// <summary>A tag of a venue, only to be read.</summary>
    public void Tag(string text)
    {
        var (adult, side) = (text == VenuePage.Adult, Theme.Px(10));
        var shown = Theme.Cut(text, room - 2 * side, Size.Small, adult);
        var size = new Vector2(Theme.Wide(shown, Size.Small, adult) + 2 * side, TagHigh);
        var at = Next(size.X, size.Y);
        ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(adult ? Theme.Adult : Theme.Up2), size.Y / 2);
        Theme.Put(at + new Vector2(side, Theme.Px(3)), shown, adult ? Theme.White : Theme.Text, Size.Small, adult);
        if (shown != text)
            Theme.TipHere(at, size, text);
    }

    /// <summary>One that can be picked, or one that is: then it has an x, and a click takes it away.</summary>
    public bool Button(string id, string text, bool picked)
    {
        var (side, cross) = (Theme.Px(picked ? 13 : 11), picked ? Theme.Px(14) : 0);
        var words = room - 2 * side - (picked ? cross + Theme.Px(6) : 0);
        var shown = Theme.Cut(picked ? text : "+ " + text, words, Size.Small, picked);
        var size = new Vector2(
            Theme.Wide(shown, Size.Small, picked) + room - words,
            MathF.Min(high, Theme.High(Size.Small) + Theme.Px(10))
        );
        ImGui.SetCursorScreenPos(Next(size.X, size.Y));
        var hit = Theme.Hit(id, size);
        var (at, over, draw) = (ImGui.GetItemRectMin(), ImGui.IsItemHovered(), ImGui.GetWindowDrawList());
        var ink =
            picked ? Theme.OnGold
            : over ? Theme.Text
            : Theme.Dim;
        draw.AddRectFilled(
            at,
            at + size,
            Theme.U32(
                picked
                    ? over
                        ? Theme.GoldHover
                        : Theme.Gold
                    : over
                        ? Theme.Up3
                        : Theme.Up2
            ),
            size.Y / 2
        );
        Theme.Put(at + new Vector2(side, (size.Y - Theme.High(Size.Small)) / 2), shown, ink, Size.Small, picked);
        if (picked)
            Icons.Draw(draw, Icon.X, at + new Vector2(size.X - side - cross, (size.Y - cross) / 2), cross, ink);
        return hit;
    }
}
