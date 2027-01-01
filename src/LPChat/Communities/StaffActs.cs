// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Threading.Tasks;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What the owner and staff do about somebody, the same from a row, the card and the menu. The result is only said once
/// the request has worked. Whom they can do it to: <see cref="CommunityPage.MayAct"/>, and to kick and ban <see
/// cref="CommunityPage.MayRemove"/>.
/// </summary>
internal static class StaffActs
{
    /// <summary>
    /// Mutes them in this venue or group, or takes it back. Somebody who is only deafened isn't muted, so this mutes
    /// them for the time after that. Where a mute can end by itself, a menu asks first for how long it is.
    /// </summary>
    public static void Mute(Shared shared, CommunityView community, CommunityPerson person)
    {
        if (!person.StaffMuted && TimedMute.Offered(shared.Voice))
            shared.OpenMenu(m => shared.Menus.MuteFor(m, community.Id, person.Id));
        else
            Mute(shared, community, person, !person.StaffMuted);
    }

    /// <summary>
    /// Minutes: 0 for one that lasts until staff take it back. For somebody who is muted already it counts from now.
    /// </summary>
    public static void Mute(Shared shared, CommunityView community, CommunityPerson person, bool on, int minutes = 0) =>
        Say(
            shared,
            shared.Voice.Communities.MuteHere(community, person, on, minutes),
            StaffWords.MutedHere(community, person.Name, on, person.StaffDeafened, minutes)
        );

    public static void Move(Shared shared, CommunityView community, CommunityPerson person, ChannelView channel) =>
        Say(
            shared,
            shared.Voice.Communities.Move(community, person, channel),
            StaffWords.Moved(person.Name, channel.Name)
        );

    public static void TakeOut(Shared shared, CommunityView community, ChannelView from, CommunityPerson person) =>
        Say(
            shared,
            shared.Voice.Communities.RemoveFrom(community, from, person),
            StaffWords.TakenOut(person.Name, from.Name)
        );

    public static void Unban(Shared shared, CommunityView community, CommunityPerson person) =>
        Say(shared, shared.Voice.Communities.Unban(community, person), $"{Who.Name(person.Name)} can join again.");

    /// <summary>
    /// The text is made before the answer: that comes on another thread, and names are only looked up on the one that
    /// draws.
    /// </summary>
    private static void Say(Shared shared, Task<string?> request, string text) =>
        CommunityPage.Then(request, () => shared.Say(text));
}
