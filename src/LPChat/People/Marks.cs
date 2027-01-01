// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What somebody is in a venue or group, and that can be several things at once: the small icons behind their name, the
/// menu where roles are given and taken, and the link to their Twitch.
/// </summary>
internal static class Marks
{
    // in the order of their icons
    private static readonly Role[] inVenue = [Role.Trusted, Role.Dj, Role.Vip];
    private static readonly Role[] inGroup = [Role.Trusted];
    private static readonly Role[] byStaff = [Role.Vip];

    private static string Name(Role role) =>
        role switch
        {
            Role.Trusted => "Staff",
            Role.Dj => "DJ",
            _ => "VIP",
        };

    private static (Icon Icon, Vector4 Color, string Tip) Look(Role role) =>
        role switch
        {
            Role.Trusted => (Icon.Key, Theme.Silver, "Staff: ask them for help"),
            Role.Dj => (Icon.Vinyl, Theme.Live, "DJ"),
            _ => (Icon.Gem, Theme.Gem, "VIP"),
        };

    // for every set of roles, because they are read in each frame
    private static readonly string[] names = [.. Sets(roles => string.Join(", ", roles.Select(Name)))];

    private static readonly string[] parts =
    [
        .. Sets(roles => Together([.. roles.Select(r => r == Role.Trusted ? "staff" : "a " + Name(r))])),
    ];

    private static string Together(IReadOnlyList<string> all) => HistoryBox.Some(all, all.Count);

    private static IEnumerable<string> Sets(Func<IEnumerable<Role>, string> say) =>
        Enumerable.Range(0, 1 << inVenue.Length).Select(set => say(inVenue.Where((_, i) => (set & (1 << i)) != 0)));

    private static int Set(CommunityPerson person) =>
        (person.Trusted ? 1 : 0) | (person.Dj ? 2 : 0) | (person.Vip ? 4 : 0);

    /// <summary>
    /// What they are, in few words: "Staff, DJ". Community: whoever has no role is a member in a group, and a guest
    /// anywhere else.
    /// </summary>
    public static string Name(CommunityPerson person, CommunityView? community = null) =>
        person.Owner ? "Owner"
        : Set(person) is > 0 and var set ? names[set]
        : community is { IsGroup: true } ? "Member"
        : "Guest";

    /// <summary>The same inside of a sentence: "staff and a DJ".</summary>
    public static string InText(CommunityPerson person, CommunityView? community) =>
        Set(person) is > 0 and var set ? parts[set] : "a " + Texts.Guest(community);

    // ---- giving and taking them ----

    /// <summary>
    /// What we can give them and take from them. For the owner that is everything, also for themselves, and for staff
    /// it is VIP, except for the owner and other staff.
    /// </summary>
    private static Role[] Given(CommunityView community, CommunityPerson person) =>
        community.Me.Owner
            ? community.IsGroup
                ? inGroup
                : inVenue
            : community is { Me.Trusted: true, IsGroup: false } && person is { Owner: false, Trusted: false }
                ? byStaff
                : [];

    /// <summary>
    /// Whether we can change anything about them. Without <see cref="ServerFeatures.SeveralRoles"/> only the owner can.
    /// </summary>
    public static bool MayPick(VoiceController voice, CommunityView community, CommunityPerson person) =>
        voice.Features >= ServerFeatures.SeveralRoles
            ? Given(community, person).Length > 0
            : community.Me.Owner && !person.Owner;

    private static bool pressedToClose;

    /// <summary>
    /// The field that says what they are, and opens the menu for it. That is no list of the page itself: whoever gets a
    /// role may stand somewhere else in the list of people then, and the menu stays where it is.
    /// </summary>
    public static void Pick(Shared shared, CommunityView community, CommunityPerson person, string id, float width)
    {
        if (shared.Voice.Features < ServerFeatures.SeveralRoles)
        {
            PickOne(shared.Voice, community, person, id, width);
            return;
        }
        var clicked = Theme.ListField(id, Name(person, community), width);
        if (ImGui.IsItemActivated())
            pressedToClose = shared.Menu.Shown && shared.Menu.From == id;
        if (clicked && !pressedToClose)
            shared.Menu.Open(
                new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + Theme.Px(4)),
                menu => Fill(menu, shared, community.Id, person.Id),
                id,
                ImGui.GetItemRectMin().Y - Theme.Px(4)
            );
    }

    /// <summary>One box for each role, and below them giving away all of it.</summary>
    private static void Fill(Menu menu, Shared shared, string communityId, string personId)
    {
        if (
            shared.Now.Communities.Find(communityId) is not { } community
            || community.People.FirstOrDefault(p => p.Id == personId) is not { } person
            || shared.Voice.Features < ServerFeatures.SeveralRoles
            || Given(community, person) is not { Length: > 0 } roles
        )
            return;
        menu.Head(Who.Name(person.Name));
        foreach (var role in roles)
        {
            var (icon, color, _) = Look(role);
            var on = person.Has(role);
            menu.Box(
                "role-" + Name(role),
                Name(role),
                on,
                () => shared.Voice.Communities.SetRole(community, person, role, !on),
                icon,
                color
            );
        }
        if (!community.Me.Owner || person.Owner)
            return;
        menu.Rule();
        menu.Item("role-Owner", "Owner", Icon.Crown, () =>
            shared.Card.AskHandOver(person.Name, person.Id, community.Id)
        );
    }

    // without ServerFeatures.SeveralRoles: one of these at a time
    private static readonly (string Name, Role[] Roles)[] states =
    [
        ("Guest", []),
        ("VIP", [Role.Vip]),
        ("DJ", [Role.Dj]),
        ("Staff", [Role.Trusted]),
        ("Staff and DJ", [Role.Trusted, Role.Dj]),
    ];

    private static readonly string[] oldInVenue = [.. states.Select(s => s.Name)];
    private static readonly string[] oldInGroup = ["Member", "Staff"];

    /// <summary>
    /// The list to choose one from. All of it is set in one step, so that nobody is a guest in between and has to leave
    /// a channel for that.
    /// </summary>
    private static void PickOne(
        VoiceController voice,
        CommunityView community,
        CommunityPerson person,
        string id,
        float width
    )
    {
        var choice = community.IsGroup ? oldInGroup : oldInVenue;
        var current = person is { Trusted: true, Dj: true } ? "Staff and DJ" : Name(person, community);
        if (Theme.Pick(id, choice, current, width) is >= 0 and var i && choice[i] != current)
            voice.Communities.SetRoles(
                community,
                person,
                states.FirstOrDefault(s => s.Name == choice[i]).Roles ?? [] // a member of a group has none
            );
    }

    // ---- behind the name ----

    /// <summary>
    /// The icons for what they are. An owner has the crown, and beside it what they have chosen to show. So this takes
    /// a person from one of the lists, and never our own rights.
    /// </summary>
    public static IEnumerable<(Icon Icon, Vector4 Color, string Tip)> Of(
        CommunityPerson person,
        CommunityView? community
    )
    {
        if (person.Owner)
            yield return (Icon.Crown, Theme.Crown, $"Owner of this {Texts.Noun(community)}");
        foreach (var role in inVenue)
            if (person.Has(role))
                yield return Look(role);
    }

    /// <summary>
    /// The name on Twitch of the owner or a DJ of this venue, if they have given one. "" for somebody we have blocked.
    /// </summary>
    public static string Twitch(Shared shared, CommunityPerson? person, CommunityView? community) =>
        person is { Twitch: not "" }
        && (person.Owner || person.Dj)
        && community is { IsGroup: false }
        && !shared.Voice.IsBlocked(person.Name)
            ? person.Twitch
            : "";

    /// <summary>From one icon to the next.</summary>
    public const float Step = 23;

    /// <summary>
    /// They announce at this moment and we hear it, or it is us and we are heard. `list`: of which venue, if it is one.
    /// </summary>
    private static bool Announces(Shared shared, string player, CommunityView? list) =>
        (list == null || list.Id == Dock.Venue(shared.Now)?.Id)
        && (
            player == shared.Announced.By
            || (player == shared.Voice.CharacterName && shared.Now.Stage is { OnAir: true })
        );

    /// <summary>The room for the megaphone of somebody who announces.</summary>
    public static float MegaWide(Shared shared, string player, CommunityView? list = null) =>
        Announces(shared, player, list) ? Theme.Px(Step) : 0;

    /// <summary>The megaphone beside their name for as long as they announce, and how much room it took.</summary>
    public static float Mega(Shared shared, string player, Vector2 at, float high, CommunityView? list = null)
    {
        if (!Announces(shared, player, list))
            return 0;
        var spot = at + new Vector2(0, MathF.Round((high - Theme.Px(19)) / 2));
        Icons.Draw(ImGui.GetWindowDrawList(), Icon.Mega, spot, Theme.Px(19), Theme.Orange);
        Theme.TipHere(spot, new(Theme.Px(19)), "Announcing");
        return Theme.Px(Step);
    }

    /// <summary>The width of the icons. Shared: with the link to their Twitch, and the megaphone.</summary>
    public static float Wide(CommunityPerson? person, CommunityView? community, Shared? shared = null) =>
        person == null || community == null
            ? 0
            : (
                (person.Owner ? 1 : 0)
                + BitOperations.PopCount((uint)Set(person))
                + (shared != null && Twitch(shared, person, community) != "" ? 1 : 0)
            ) * Theme.Px(Step)
                + (shared == null ? 0 : MegaWide(shared, person.Name, community));

    /// <summary>
    /// The same without the megaphone. That is only there for a while, and no list is laid out anew for it.
    /// </summary>
    public static float Lasting(Shared shared, CommunityPerson? person, CommunityView community) =>
        person == null ? 0 : Wide(person, community, shared) - MegaWide(shared, person.Name, community);

    /// <summary>
    /// Draws the icons, and gives back how much room they took. Most: there is no more. Then the last ones are left
    /// out.
    /// </summary>
    public static float Draw(
        Vector2 at,
        CommunityPerson person,
        float high,
        CommunityView? community = null,
        Shared? shared = null,
        float most = float.MaxValue
    )
    {
        var (x, end) = (at.X, at.X + most + 1);

        bool Fits() => x + Theme.Px(Step) <= end;

        if (shared != null && Fits())
            x += Mega(shared, person.Name, at, high, community);
        foreach (var (icon, color, tip) in Of(person, community))
        {
            if (!Fits())
                return x - at.X;
            var spot = new Vector2(x, at.Y + MathF.Round((high - Theme.Px(19)) / 2));
            Icons.Draw(ImGui.GetWindowDrawList(), icon, spot, Theme.Px(19), color);
            if (ImGui.IsMouseHoveringRect(spot, spot + new Vector2(Theme.Px(19))))
                Theme.TipHere(spot, new(Theme.Px(19)), tip);
            x += Theme.Px(Step);
        }
        if (shared != null && Fits() && Twitch(shared, person, community) is { Length: > 0 } name)
        {
            if (
                Theme.LinkIcon(
                    "twitch " + person.Name,
                    Icon.Twitch,
                    new(x, at.Y),
                    high,
                    Theme.Twitch,
                    $"Watch on Twitch: {TwitchBox.Shown(name)}"
                )
            )
                shared.Twitch.Watch(name);
            x += Theme.Px(Step);
        }
        return x - at.X;
    }
}
