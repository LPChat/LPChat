// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat;

/// <summary>The star of a contact: filled and gold for a favorite, and only its outline for everybody else.</summary>
internal static class Favorite
{
    public static string Words(bool on) => on ? "Remove from favorites" : "Add to favorites";

    public static Icon Of(bool on) => on ? Icon.StarOn : Icon.Star;

    public const float Wide = 30;

    public static void Draw(Shared shared, string id, string player, float high = 34)
    {
        var on = shared.Voice.IsFavorite(player);
        if (Theme.Ico(id, Of(on), on ? Theme.Gold : Theme.Dim, Words(on), Wide, high))
            shared.SetFavorite(player, !on);
    }
}
