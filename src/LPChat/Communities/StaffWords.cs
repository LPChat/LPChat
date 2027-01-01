// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The texts for what the owner and staff do about somebody: beside a name in a channel, in the list of people, on the
/// card, in the menu, and for a moment at the bottom. A mute is named after where it counts: a venue mute, or a group
/// mute.
/// </summary>
internal static class StaffWords
{
    /// <summary>On the button. `on`: it is in force, and this takes it back.</summary>
    public static string Mute(CommunityView community, bool on) =>
        on ? $"Undo {Texts.Noun(community)} mute" : $"{Texts.NounBig(community)} mute";

    /// <summary>
    /// What is in force for them there, as it stands in a list. "" for nothing. `left`: how much of the mute, if it
    /// ends by itself, see <see cref="TimedMute.Left"/>.
    /// </summary>
    public static string Quiet(CommunityView community, CommunityPerson person, string left) =>
        person.StaffDeafened ? $"{Texts.NounBig(community)} deafened"
        : person.StaffMuted ? $"{Texts.NounBig(community)} muted{(left == "" ? "" : $" \u00b7 {left}")}"
        : "";

    /// <summary>
    /// `deafened`: they are deafened there as well, so taking the mute back doesn't let them talk yet. `minutes`: 0 for
    /// a mute without an end.
    /// </summary>
    public static string MutedHere(CommunityView community, string player, bool on, bool deafened, int minutes) =>
        Who.Name(player)
        + (
            on ? $" is {Texts.Noun(community)} muted{TimedMute.For(minutes)}."
            : deafened ? $" is still {Texts.Noun(community)} deafened."
            : " can talk again."
        );

    public static string Moved(string player, string channel) => $"{Who.Name(player)} was moved to {channel}.";

    public static string TakenOut(string player, string channel) => $"{Who.Name(player)} was removed from {channel}.";

    /// <summary>
    /// The tip of somebody's microphone button. It is red while nobody here can hear them, for either reason. `left`:
    /// as in <see cref="Quiet"/>.
    /// </summary>
    public static string MuteTip(CommunityView community, CommunityPerson person, string left) =>
        person.StaffMuted
            ? $"{Texts.NounBig(community)} muted. Click to let them talk again.{(left == "" ? "" : $" {left} left.")}"
        : person.StaffDeafened
            ? $"Off because they are {Texts.Noun(community)} deafened. Click to keep them muted after that."
        : $"{Texts.NounBig(community)} mute: nobody here hears them";
}
