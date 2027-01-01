// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The name of a person wherever a custom ID may stand in its place. Nothing else draws an ID, so none ever stands
/// anywhere without its star. Id: null draws the character name, see <see cref="Shared.IdOf"/>.
/// </summary>
internal static class PersonName
{
    /// <summary>
    /// The painted IDs, and names of venues and groups. Without them, and until one is painted, it stands there in
    /// plain letters.
    /// </summary>
    internal static IdPictures? Pictures { get; set; }

    /// <summary>
    /// One line at this place. If there isn't enough room the letters are cut, and never the star. True if they were.
    /// Color: only of a character name, because an ID has its own, but how opaque it is counts for both. Preview: as
    /// for
    /// <see cref="Painted.Put"/>.
    /// </summary>
    public static bool Put(
        Vector2 at,
        float width,
        string player,
        CustomId? id,
        Vector4 color,
        Size size = Size.Normal,
        bool bold = false,
        IdPictures.Preview? preview = null
    ) =>
        id == null
            ? Theme.PutCut(at, width, Who.Name(player), color, size, bold)
            : ((Painted)id).Put(at, width, color.W, size, preview);

    /// <summary>
    /// How long <see cref="Put"/> makes it. Most: how much room there is, if it may be cut.
    /// </summary>
    public static float Wide(
        string player,
        CustomId? id,
        Size size = Size.Normal,
        bool bold = false,
        float most = float.MaxValue
    ) =>
        id == null
            ? Theme.Wide(Theme.Cut(Who.Name(player), most, size, bold), size, bold)
            : ((Painted)id).Wide(size, most);

    /// <summary>What hovering over it says: name and world of whoever has an ID, and otherwise nothing.</summary>
    public static string Tip(string player, CustomId? id) => id == null ? "" : Who.Full(player);

    /// <summary>Whether this search finds them, by their character name and world or by their ID.</summary>
    public static bool Has(string player, CustomId? id, string search) =>
        search == ""
        || player.Contains(search, StringComparison.OrdinalIgnoreCase)
        || id?.Text.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}
