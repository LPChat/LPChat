// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>What of a venue or group a report is about.</summary>
public enum ShownPart
{
    Page,
    Flyer,
    Banner,
}

/// <summary>
/// What a venue or group shows about itself, and the step before joining one. The tasks give the error code, or null
/// when it worked.
/// </summary>
public sealed partial class Communities
{
    /// <summary>Null: none any more. Skip goes with it, so this also cancels an opening or takes that back.</summary>
    public Task<string?> SetHours(CommunityView community, OpeningHours? hours) =>
        Do(
            "server-hours",
            new
            {
                serverId = community.Id,
                hours = hours == null
                    ? null
                    : new
                    {
                        zone = hours.Zone,
                        week = hours
                            .Week.Select(opening => new
                            {
                                d = (int)opening.Day,
                                a = opening.From.ToString("HH:mm", CultureInfo.InvariantCulture),
                                z = opening.To.ToString("HH:mm", CultureInfo.InvariantCulture),
                            })
                            .ToArray(),
                        skip = hours.Skip?.ToUnixTimeMilliseconds(),
                    },
            },
            "",
            ""
        );

    public Task<string?> SetAddress(CommunityView community, VenueAddress? address) =>
        Do(
            "server-place",
            new
            {
                serverId = community.Id,
                place = address == null ? null
                : address.IsApartment
                    ? new
                    {
                        world = address.World,
                        district = address.District,
                        ward = address.Ward,
                        apartment = address.Apartment,
                        sub = address.Subdivision,
                    }
                : (object)
                    new
                    {
                        world = address.World,
                        district = address.District,
                        ward = address.Ward,
                        plot = address.Plot,
                    },
            },
            "",
            ""
        );

    /// <summary>
    /// Replaces all three. Discord: the code of an invite, or "". GroupTags: this version knows the tags of a group.
    /// </summary>
    public Task<string?> SetAbout(CommunityView community, string bio, IReadOnlyList<string> tags, string discord) =>
        Do(
            "server-about",
            community.IsGroup
                ? new
                {
                    serverId = community.Id,
                    bio,
                    tags,
                    discord,
                    groupTags = true,
                }
                : (object)
                    new
                    {
                        serverId = community.Id,
                        bio,
                        tags,
                        discord,
                    },
            "",
            ""
        );

    /// <summary>Asks what a code leads to, before joining.</summary>
    public Task<string?> Look(string code, Action<BeforeJoining> told) =>
        Do("server-look", new { code }, "", "", answer => told(Before(answer, code)));

    private static BeforeJoining Before(JsonElement answer, string code) =>
        new(
            code,
            Str(answer, "serverId"),
            Yes(answer, "member"),
            Names.Shown(Str(answer, "name")),
            KindOf(answer),
            Yes(answer, "closed"),
            VenuePage.Read(answer, KindOf(answer))
        )
        {
            VipsOnly = Yes(answer, "vipsOnly") && KindOf(answer) == CommunityKind.Venue,
        };

    /// <summary>Asks what an invite leads to. It stays as it is.</summary>
    public Task<string?> Look(Invite invite, Action<BeforeJoining> told) =>
        With(invite, "place-invite-look", "", answer => told(Before(answer, "") with { Invite = invite }));

    /// <summary>As <see cref="Join(string, Action{string}, string)"/>, with an invite.</summary>
    public Task<string?> Join(Invite invite, Action<string>? led = null) =>
        With(invite, "place-invite-join", "joined", answer => led?.Invoke(Str(answer, "serverId")));

    private Task<string?> With(Invite invite, string what, string done, Action<JsonElement> then)
    {
        lock (sync)
        {
            Note = ("", "");
            return Ask(line.Active, what, new { inviteId = invite.Id }, (answer, error) =>
            {
                // the same code is used for a code that doesn't work, and the words for that don't fit here
                (Note, noteUntil) = (
                    (error == "invite-invalid" ? "invite-over" : error ?? done, invite.Name),
                    BanEnd()
                );
                if (answer is { } a)
                    then(a);
            });
        }
    }

    /// <summary>
    /// A report of what a venue or group shows, for whoever runs the server. Reason: one of <see
    /// cref="VenueReasons"/>. Text: what happened, in the player's own words. "" isn't sent.
    /// </summary>
    public Task<string?> Report(CommunityView community, ShownPart part, string reason, string text = "") =>
        Report("serverId", community.Id, part, reason, text);

    public Task<string?> Report(BeforeJoining community, string reason, string text = "") =>
        community.Invite is { } invite
            ? Report("inviteId", invite.Id, ShownPart.Page, reason, text)
            : Report("code", community.Code, ShownPart.Page, reason, text);

    /// <summary>`field` and `which`: the community, by its id, by its code or by an invite.</summary>
    private Task<string?> Report(string field, string which, ShownPart part, string reason, string text)
    {
        var report = new Dictionary<string, string>
        {
            [field] = which,
            ["about"] = NameOf(part),
            ["reason"] = reason,
        };
        if (text != "")
            report["text"] = text;
        return Do("report-venue", report, "", "");
    }

    private static string NameOf(ShownPart part) =>
        part switch
        {
            ShownPart.Flyer => "flyer",
            ShownPart.Banner => "banner",
            _ => "page",
        };

    // ---- what only supporters can change ----

    /// <summary>A code of its own in place of the random one. Back to a random one: <see cref="NewCode"/>.</summary>
    public Task<string?> SetCode(CommunityView community, string code) =>
        Do("server-code", new { serverId = community.Id, code }, "", "");

    /// <summary>
    /// Whether nobody has this code yet. It is asked while somebody types, so an error is only given back and not noted
    /// for the whole window.
    /// </summary>
    public Task<string?> IsFree(CommunityView community, string code, Action<bool> told)
    {
        lock (sync)
            return Ask(line.Active, "server-code-free", new { serverId = community.Id, code }, (answer, _) =>
            {
                if (answer is { } said)
                    told(Yes(said, "free"));
            });
    }

    /// <summary>
    /// How its name looks, or null for like any other. A server without <see cref="ServerFeatures.NameLooks"/> only
    /// takes the color, and one without <see cref="ServerFeatures.AnyColor"/> no exact one.
    /// </summary>
    public Task<string?> SetNameLook(CommunityView community, NameLook? look) =>
        Do("server-color", NameLook.Tell(look, new() { ["serverId"] = community.Id }), "", "");

    public static readonly IReadOnlyList<string> VenueReasons = ["hate", "minor", "adult", "scam", "posing", "nsfw"];

    public Task<string?> RemoveFlyer(CommunityView community) =>
        Do("flyer-remove", new { serverId = community.Id }, "", "");
}
