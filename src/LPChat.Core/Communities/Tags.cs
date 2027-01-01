// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>A tag to pick. Own: it isn't in our list, the player makes it up.</summary>
public sealed record TagFound(string Tag, bool Own = false);

/// <summary>
/// The tags of a venue or group and the invite to a venue's Discord, while somebody types them: what to offer, and at
/// once what can't be used.
/// </summary>
public static partial class Tags
{
    /// <summary>For a venue, in the order in which they are offered.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "Nightclub",
        "Tavern",
        "Caf\u00E9",
        "Spa",
        "Roleplay",
        VenuePage.Adult,
        "Bar",
        "Restaurant",
        "Casino",
        "Lounge",
        "Live DJ",
        "Live music",
        "Theater",
        "Art gallery",
        "Shop",
        "Library",
        "Games",
        "Photo spot",
        "Beginner friendly",
        "LGBTQ+ friendly",
    ];

    /// <summary>The same for a group.</summary>
    public static readonly IReadOnlyList<string> ForGroups =
    [
        "Raids",
        "Free Company",
        "Casual",
        "Roleplay",
        "Social",
        VenuePage.Adult,
        "Hardcore",
        "Beginner friendly",
        "Treasure maps",
        "PvP",
        "Savage",
        "Static",
        "Housing",
        "Crafting",
        "Glamour",
        "Gpose",
        "Dungeons",
        "Hunts",
        "Recruiting",
        "LGBTQ+ friendly",
        "Ultimate",
    ];

    private const int AtFirst = 6;
    private const int AtMost = 4;

    [GeneratedRegex(
        @"^(?:18 ?\+?|nsfw|adults?(?: only)?|21 ?\+?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex AdultRule();

    [GeneratedRegex(@"^[\p{L}\p{N} '&+-]+\z")]
    private static partial Regex LettersRule();

    /// <summary>What sounds as if it came from us or from the game's makers.</summary>
    [GeneratedRegex(
        @"lp-?chat|square ?enix|^(?:lp[ -]?chat|admin|staff|support|official|moderator|square[ -]?enix|gm)(?:[ -]|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex OursRule();

    [GeneratedRegex(
        @"^(?:https?://)?(?:(?:www|ptb|canary)\.)?(?:discord\.gg|discord(?:app)?\.com/invite)/",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex InviteStart();

    /// <summary>
    /// For comparing: without accents and capitals. Only for what went through <see cref="Names.Shown"/>, which leaves
    /// nothing that can't be taken apart.
    /// </summary>
    internal static string Flat(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => c is < '\u0300' or > '\u036F'))
            .ToLowerInvariant();

    // once, because the windows ask in every frame
    private static readonly string[] flatTags = [.. All.Select(Flat)];
    private static readonly string[] flatGroupTags = [.. ForGroups.Select(Flat)];

    public static bool Same(string a, string b) => Flat(Names.Shown(a)) == Flat(Names.Shown(b));

    /// <summary>
    /// As it is written: every other word for 18+ is that one, and what is in one of our lists is spelled as it is
    /// there.
    /// </summary>
    public static string Fix(string text)
    {
        var tag = Names.Shown(text);
        if (AdultRule().IsMatch(tag))
            return VenuePage.Adult;
        var flat = Flat(tag);
        return Array.IndexOf(flatTags, flat) is >= 0 and var i ? All[i]
            : Array.IndexOf(flatGroupTags, flat) is >= 0 and var g ? ForGroups[g]
            : tag;
    }

    /// <summary>Why this can't be a tag, for the player to read, or "".</summary>
    public static string Bad(string tag) =>
        tag.Length < 2 ? "Too short."
        : tag.Length > VenuePage.LongestTag ? $"Use {VenuePage.LongestTag} characters or less."
        : !LettersRule().IsMatch(tag) ? "Use only letters, numbers and spaces."
        : OursRule().IsMatch(tag) ? "That one can't be used."
        : "";

    /// <summary>
    /// What to offer: the first few while nothing is typed, then those of our list that have it in them, and last what
    /// was typed, as an own one. Says: what stands there instead. Wrong: it says why this can't be a tag.
    /// </summary>
    public static (IReadOnlyList<TagFound> Found, string Says, bool Wrong) Suggest(
        string text,
        IReadOnlyList<string> picked,
        CommunityKind kind = CommunityKind.Venue
    ) =>
        kind == CommunityKind.Group
            ? Suggest(text, picked, ForGroups, flatGroupTags, Fix, Bad)
            : Suggest(text, picked, All, flatTags, Fix, Bad);

    /// <summary>The same from any list. Flat: that list for comparing. Fix and bad: as the two above.</summary>
    internal static (IReadOnlyList<TagFound> Found, string Says, bool Wrong) Suggest(
        string text,
        IReadOnlyList<string> picked,
        IReadOnlyList<string> all,
        string[] flat,
        Func<string, string> fix,
        Func<string, string> bad
    )
    {
        var typed = Names.Shown(text);
        var has = picked.Select(p => Flat(Names.Shown(p))).ToHashSet();

        TagFound[] Left(int most, Func<int, bool> fits) =>
            [
                .. Enumerable
                    .Range(0, all.Count)
                    .Where(i => !has.Contains(flat[i]) && fits(i))
                    .Take(most)
                    .Select(i => new TagFound(all[i])),
            ];

        if (typed == "")
            return (Left(AtFirst, _ => true), "", false);
        var (tag, part) = (fix(typed), Flat(typed));
        if (has.Contains(Flat(tag)))
            return ([], "You already picked that one.", false);
        var found = Left(AtMost, i => all[i] == tag || flat[i].Contains(part, StringComparison.Ordinal));
        if (all.Contains(tag))
            return (found, "", false);
        var why = bad(tag);
        return why == "" ? ([.. found, new(tag, Own: true)], "", false)
            : found.Length > 0 ? (found, "", false)
            : ([], why, true);
    }

    /// <summary>With this one more. 18+ is always first.</summary>
    public static IReadOnlyList<string> With(IReadOnlyList<string> picked, string tag) =>
        picked.Count >= VenuePage.MostTags || Bad(tag) != "" || picked.Any(p => Same(p, tag))
            ? picked
            : [.. picked.Append(tag).OrderBy(t => t == VenuePage.Adult ? 0 : 1)];

    /// <summary>The code in an invite to a Discord, whichever way it was copied, or null if this isn't one.</summary>
    public static string? Invite(string text)
    {
        var code = InviteStart().Replace(text.Trim(), "");
        if (code.IndexOf('?') is >= 0 and var more)
            code = code[..more];
        code = code.TrimEnd('/');
        return VenuePage.IsInvite(code) ? code : null;
    }

    /// <summary>The page behind an invite, always at Discord. Null for anything that isn't a code.</summary>
    public static Uri? InvitePage(string? code) => VenuePage.IsInvite(code) ? new("https://discord.gg/" + code) : null;
}
