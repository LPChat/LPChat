// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The round picture of a person: the one they have chosen, or their initials.
/// </summary>
internal static class Face
{
    /// <summary>Dot: their status at its edge. Ring: where they talk. Behind: what the dot is cut out of.</summary>
    public static void Draw(
        Shared shared,
        Vector2 middle,
        float size,
        string player,
        PersonLook? look,
        Vector4? dot = null,
        Talking? ring = null,
        Vector4? behind = null
    )
    {
        (Texture, Vector2, Vector2)? picture = null;
        look ??= shared.Voice.BlockedLook(player);
        if (look?.Face is { } face && shared.Textures.Of(face) is { } texture)
        {
            var (from, to) = Theme.Cover(face.Width, face.Height, Vector2.One);
            picture = (texture, from, to);
        }
        Theme.Bubble(middle, size, Who.Name(player), dot, ring, behind, picture);
    }
}
