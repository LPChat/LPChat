// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Where somebody talks, or that they announce. It has one colour, the same in every list, around pictures, on our own
/// microphone and over heads. In colorblind mode a small shape says the same.
/// </summary>
internal readonly record struct Talking(Slot Place, bool Announcing = false)
{
    public static implicit operator Talking(Slot place) => new(place);

    public Vector4 Color => Announcing ? Theme.Announcing : Theme.Voice(Place);

    /// <summary>
    /// The shape, in colorblind mode. It lies on the edge of what has the colour, so nothing moves when it comes.
    /// </summary>
    public void Shape(Vector2 middle, float size = 17)
    {
        if (!Theme.Shapes)
            return;
        var draw = ImGui.GetWindowDrawList();
        if (!Announcing)
        {
            Shapes.Draw(draw, Place, middle, Theme.Px(size));
            return;
        }
        Theme.Disc(middle, Theme.Px(size + 2) / 2, Theme.PearlEdge with { W = 0.9f });
        Shapes.Megaphone(draw, middle, Theme.Px(size * 0.75f), Theme.White, 1, 0);
    }

    /// <summary>
    /// A dot for a list without pictures. In colorblind mode the shape is in it, or there is the megaphone instead.
    /// </summary>
    public void Dot(Vector2 middle)
    {
        if (!Theme.Shapes)
            Theme.Disc(middle, Theme.Px(5), Color);
        else if (Announcing) // it has a dark edge of its own, so it can be seen on every window
            Shapes.Megaphone(ImGui.GetWindowDrawList(), middle, Theme.Px(15), Theme.World.Orange, 1, 0);
        else
        {
            Theme.Disc(middle, Theme.Px(9.5f), Color);
            Shape(middle, 15);
        }
    }
}
