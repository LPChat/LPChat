// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using static LPChat.Core.LineUser;

namespace LPChat.Core;

/// <summary>
/// A day of the week on which a venue opens, as it was typed. If To isn't later than From it runs past midnight.
/// </summary>
public sealed record OpeningDay(DayOfWeek Day, TimeOnly From, TimeOnly To);

/// <summary>
/// When a venue is open, every week, in the time zone (by its Windows name) of whoever typed it. Skip: when the opening
/// begins that was cancelled.
/// </summary>
public sealed record OpeningHours(string Zone, IReadOnlyList<OpeningDay> Week, DateTimeOffset? Skip = null);

/// <summary>
/// Where a venue is, in the numbers of the game. District: 0 to 4, see <see cref="Districts"/>. Apartment is 0 for a
/// house, Plot for an apartment; Subdivision counts for apartments only.
/// </summary>
public sealed record VenueAddress(
    int World,
    int District,
    int Ward,
    int Plot,
    int Apartment = 0,
    bool Subdivision = false
)
{
    public static readonly IReadOnlyList<string> Districts =
    [
        "Mist",
        "The Lavender Beds",
        "The Goblet",
        "Shirogane",
        "Empyreum",
    ];

    public const int Wards = 30;
    public const int Plots = 60;
    public const int Apartments = 90;
    public bool IsApartment => Apartment > 0;
}

/// <summary>
/// What a venue shows about itself. Hours, Address and Flyer are null, and the texts empty, where nobody has filled
/// anything in. Discord: only the code of the invite. Only for the owner and staff: EditedBy and EditedAt, who changed
/// something here last, and NoFlyer, that it can't have a flyer any more. A group only has a bio and tags.
/// </summary>
public sealed partial record VenuePage(
    OpeningHours? Hours,
    VenueAddress? Address,
    string Bio,
    IReadOnlyList<string> Tags,
    string Discord,
    ServerPicture? Flyer
)
{
    public static readonly VenuePage None = new(null, null, "", [], "", null);
    public const int MostTags = 5;
    public const int ShortBio = 200; // of a group
    public const int LongestBio = 1000; // of a venue
    public const int LongestTag = 20;
    public const string Adult = "18+";
    public string EditedBy { get; init; } = "";
    public DateTimeOffset? EditedAt { get; init; }
    public bool NoFlyer { get; init; }

    /// <summary>
    /// These two only while the owner is a supporter. Look: how the name looks, or null for like any other.
    /// </summary>
    public ServerPicture? Banner { get; init; }
    public NameLook? Look { get; init; }

    /// <summary>A number of <see cref="LightColors"/>.</summary>
    public int? NameColor => Look?.Color;
    public bool ForAdults => Tags.Contains(Adult);

    [GeneratedRegex(@"^[A-Za-z0-9-]{2,32}\z")]
    private static partial Regex InviteRule();

    /// <summary>Whether this is the code of a Discord invite.</summary>
    public static bool IsInvite(string? code) => code != null && InviteRule().IsMatch(code);

    /// <summary>What counts of it for a group, whatever else a message says.</summary>
    private VenuePage OfGroup() =>
        None with
        {
            Bio = Bio,
            Tags = Tags,
            Banner = Banner,
            Look = Look,
            EditedBy = EditedBy,
            EditedAt = EditedAt,
        };

    internal static VenuePage Read(JsonElement message, CommunityKind kind)
    {
        var page = Read(message);
        return kind == CommunityKind.Group ? page.OfGroup() : page;
    }

    /// <summary>From the `page` in a message, without what can't be so.</summary>
    internal static VenuePage Read(JsonElement message)
    {
        if (Part(message, "page") is not { } page)
            return None;
        var about = Part(page, "about");
        return new(
            Part(page, "hours") is { } hours ? HoursIn(hours) : null,
            Part(page, "place") is { } place ? AddressIn(place) : null,
            about is { } a ? Names.Lines(Str(a, "bio", 4 * LongestBio), LongestBio, 50) : "",
            about is { } t
                ?
                [
                    .. Each(t, "tags")
                        .Take(MostTags)
                        .Where(tag => tag.ValueKind == JsonValueKind.String)
                        .Select(tag => Names.Shown(tag.GetString(), LongestTag))
                        .Where(tag => tag != "")
                        .Distinct()
                        .OrderBy(tag => tag == Adult ? 0 : 1),
                ]
                : [],
            about is { } d && Str(d, "discord") is var invite && IsInvite(invite) ? invite : "",
            ServerPicture.Read(page, "flyer")
        )
        {
            Banner = ServerPicture.Read(page, "banner"),
            Look = NameLook.Read(page, Part(page, "look")),
            EditedBy = Part(page, "edited") is { } edited ? Names.Character(Str(edited, "by")) : "",
            EditedAt = Part(page, "edited") is { } at ? TimeOf(at, "at") : null,
            NoFlyer = Yes(page, "noFlyer"),
        };
    }

    private static OpeningHours? HoursIn(JsonElement hours)
    {
        static TimeOnly? At(JsonElement d, string name) =>
            TimeOnly.TryParseExact(Str(d, name), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t
                : null; // however this PC writes a time

        OpeningDay[] week =
        [
            .. Each(hours, "week")
                .Take(MostOpenings)
                .Where(d => d.ValueKind == JsonValueKind.Object)
                .Select(d =>
                    Number(d, "d", 0, 6) is { } day && At(d, "a") is { } from && At(d, "z") is { } to
                        ? new OpeningDay((DayOfWeek)day, from, to)
                        : null
                )
                .OfType<OpeningDay>(),
        ];
        return week.Length == 0 ? null : new(Names.Shown(Str(hours, "zone")), week, TimeOf(hours, "skip"));
    }

    public const int MostOpenings = 14;

    private static VenueAddress? AddressIn(JsonElement place) =>
        Number(place, "world", 1, 65_535) is { } world
        && Number(place, "district", 0, 4) is { } district
        && Number(place, "ward", 1, VenueAddress.Wards) is { } ward
            ? Number(place, "apartment", 1, VenueAddress.Apartments) is { } room
                ? new(world, district, ward, 0, room, Yes(place, "sub"))
                : Number(place, "plot", 1, VenueAddress.Plots) is { } plot
                    ? new(world, district, ward, plot)
                    : null
            : null;
}

/// <summary>
/// What somebody with the code of a venue or group, or with an invite, is told before they join. Member: they are in it
/// already, and then only Id is known.
/// </summary>
public sealed record BeforeJoining(
    string Code,
    string Id,
    bool Member,
    string Name,
    CommunityKind Kind,
    bool Closed,
    VenuePage Page
)
{
    /// <summary>Only its VIPs, DJs and staff get into its channels right now.</summary>
    public bool VipsOnly { get; init; }

    /// <summary>What it was asked with, if that wasn't a code.</summary>
    public Invite? Invite { get; init; }
}
