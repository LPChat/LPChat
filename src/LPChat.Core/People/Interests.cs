// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// What players can say they like, while somebody types it: what to offer, and at once what can't be used. They can
/// make their own, with the rules of <see cref="Tags"/>. There is none for adults.
/// </summary>
public static class Interests
{
    public const int Most = 5;
    private const string CantBe = "That one can't be used.";

    /// <summary>In the order in which they are offered.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "Raiding",
        "Savage",
        "Ultimate",
        "Dungeons",
        "PvP",
        "Hunts",
        "Treasure maps",
        "Crafting",
        "Gathering",
        "Fishing",
        "Glamour",
        "Housing",
        "Gpose",
        "Art",
        "Music",
        "DJing",
        "Roleplay",
        "Venues",
        "Social",
        "Mahjong",
        "Triple Triad",
        "Gold Saucer",
        "Collecting",
        "Story",
    ];

    private static readonly string[] flat = [.. All.Select(Tags.Flat)];

    /// <summary>As it is written: what is in our list is spelled as it is there.</summary>
    public static string Fix(string text) =>
        Array.IndexOf(flat, Tags.Flat(Names.Shown(text))) is >= 0 and var i ? All[i] : Tags.Fix(text);

    /// <summary>Why this can't be one, for the player to read, or "".</summary>
    public static string Bad(string interest) => interest == VenuePage.Adult ? CantBe : Tags.Bad(interest);

    /// <summary>
    /// What to offer, see <see cref="Tags.Suggest(string, IReadOnlyList{string}, CommunityKind)"/>. Own: they may make
    /// their own.
    /// </summary>
    public static (IReadOnlyList<TagFound> Found, string Says, bool Wrong) Suggest(
        string text,
        IReadOnlyList<string> picked,
        bool own = true
    ) => Tags.Suggest(text, picked, All, flat, Fix, own ? Bad : _ => CantBe);

    /// <summary>With this one more, if it can be.</summary>
    public static IReadOnlyList<string> With(IReadOnlyList<string> picked, string interest) =>
        picked.Count >= Most || Bad(interest) != "" || picked.Any(p => Tags.Same(p, interest))
            ? picked
            : [.. picked, interest];

    /// <summary>From a card in a message, without what can't be so.</summary>
    internal static IReadOnlyList<string> Read(IEnumerable<string?> texts) =>
        [
            .. texts
                .Take(Most)
                .Select(text => Names.Shown(text, VenuePage.LongestTag))
                .Where(interest => interest != "" && Tags.Fix(interest) != VenuePage.Adult)
                .Distinct(),
        ];
}
