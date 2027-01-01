// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What a command does: /lpc mic and the others, which players can put into a macro. The buttons and menus that do the
/// same go through here as well. Each gives back what there is to say about it, such as why it couldn't be done, or
/// null.
/// </summary>
internal sealed class Actions(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;

    private const string Leave = "leave ";
    private const string Join = "join ";
    private const string NotNearby = "You aren't in nearby voice.";
    private const string NoVenue = "You aren't in a venue's voice.";
    private const string NoGroup = "You aren't in a group's voice.";
    private const string NoChannel = "You aren't in a venue or group channel.";
    private const string NotInParty = "You aren't in party voice.";

    /// <summary>
    /// What can follow the command, in the order of the page about it. The first is the command alone: that one is for
    /// the window. "leave" alone works too.
    /// </summary>
    public static readonly (string Word, string About)[] Words =
    [
        ("", "Open or close"),
        ("mic", "Mic on or off"),
        ("deafen", "Deafen on or off"),
        ("music", "Mute music on or off"),
        ("answer", "Answer a call"),
        ("hangup", "Hang up or ignore"),
        ("call", "Talk in your call"),
        ("party", "Talk to your party"),
        ("nearby", "Talk to nearby"),
        ("venue", "Talk to your venue"),
        ("group", "Talk to your group"),
        ("focus", "Focus on or off"),
        ("dnd", "Do not disturb"),
        (Join + "nearby", "Join nearby"),
        (Join + "party", "Join party voice"),
        (Leave + "venue", "Leave venue voice"),
        (Leave + "group", "Leave group voice"),
        (Leave + "nearby", "Leave nearby"),
        (Leave + "party", "Leave party voice"),
        (Leave + "all", "Leave all voice"),
        ("panic", "Mute and deafen"),
    ];

    /// <summary>
    /// What the player typed, as it is in the list: capitals don't matter, nor how many spaces there are.
    /// </summary>
    public static string Read(string typed) =>
        string.Join(' ', typed.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Whatever follows "leave" or "join" is ours too, or somebody who mistyped it would open the window and think they
    /// had left.
    /// </summary>
    public static bool Knows(string word) =>
        word != "" && (word.Split(' ')[0] is "leave" or "join" || Words.Any(w => w.Word == word));

    /// <summary>
    /// All that begin with this, whole and as they are in the list, for whoever typed one that there isn't.
    /// </summary>
    private string All(string verb)
    {
        string[] all =
        [
            .. Words
                .Where(w => w.Word.StartsWith(verb, StringComparison.Ordinal))
                .Select(w => $"{shared.Command} {w.Word}"),
        ];
        return $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    public string? Do(string word)
    {
        if (shared.Offline.Is)
            return shared.Offline.Says();
        // these always work
        switch (word)
        {
            case "panic":
                shared.Set(() => voice.SetPanic(!settings.Panic));
                return null;
            case "leave":
                return voice.LeaveChannel() ? null : NoChannel;
            case Leave + "venue":
                return voice.LeaveChannel(CommunityKind.Venue) ? null : NoVenue;
            case Leave + "group":
                return voice.LeaveChannel(CommunityKind.Group) ? null : NoGroup;
            case Leave + "nearby":
                return voice.LeaveNearby() ? null : NotNearby;
            case Leave + "party":
                return LeaveParty();
            case Leave + "all":
                return voice.LeaveAll() ? null : "You aren't in voice.";
            case var other when other.StartsWith(Leave, StringComparison.Ordinal):
                return $"You haven't left anything. There are {All(Leave)}.";
        }
        if (!settings.HasConsent)
            return $"LPChat isn't set up yet. Type {shared.Commands} to open it.";
        var call = voice.Status().Calls.Current;
        switch (word)
        {
            case "mic":
                return Mic();
            case "deafen":
                Deafen();
                return null;
            case "music":
                return MuteMusic();
            case "answer":
                if (call is not { Phase: CallPhase.Ringing })
                    return "Nobody is calling you.";
                voice.Calls.Answer(call);
                return null;
            case "hangup":
                if (call == null)
                    return "You aren't in a call.";
                if (call.Phase == CallPhase.Ringing)
                    voice.Calls.Ignore(call);
                else
                    voice.Calls.Stop();
                return null;
            case "call":
                return TalkTo(Slot.Call);
            case "party":
                return TalkTo(Slot.Party);
            case "nearby":
                return Rests(voice.Status()) ?? TalkTo(Slot.Nearby);
            case "venue":
                return TalkTo(CommunityKind.Venue);
            case "group":
                return TalkTo(CommunityKind.Group);
            case Join + "nearby":
                return Rests(voice.Status()) ?? (voice.JoinNearby() ? null : "You're in nearby voice already.");
            case Join + "party":
                return JoinParty();
            case "focus":
                shared.Set(() => settings.Earmuffs = !settings.Earmuffs);
                return settings.Earmuffs ? "Focus is on." : "Focus is off."; // no window shows it
            case "dnd":
                DoNotDisturb();
                return null;
            case var other when other.Split(' ')[0] == "join":
                return $"You haven't joined anything. There are {All(Join)}.";
            default:
                return null;
        }
    }

    /// <summary>
    /// For where "Talk to" points. Whoever is deafened hears again as well, but after a panic it takes another click
    /// before anybody hears them.
    /// </summary>
    public string? Mic()
    {
        if (settings.Mode == TransmitMode.AlwaysOff)
            return "Your mic is set to always off. You can change that in Settings.";
        if (settings.Mode == TransmitMode.PushToTalk)
            return "Your mic is on only while you hold your talk key. For a button that turns it on and off, choose Toggle in Settings.";
        var status = voice.Status();
        if (status.MicTest)
            return "Stop the microphone test first.";
        if (status[status.To].State != VoiceState.Connected)
            return (status.To == Slot.Nearby ? Rests(status) : null) ?? "You aren't in voice yet.";
        var (panic, on) = (settings.Panic, shared.Deaf || !status[status.To].MicOn);
        if (shared.Deaf)
            shared.Set(() => voice.SetDeafened(false, back: false));
        if (!panic)
            voice.SetMic(status.To, on);
        if (status.To != Slot.Channel || Texts.ByStaff(status) == "")
            return null;
        var where = Dock.Venue(status)?.Name;
        shared.Say(Texts.ClickedByStaff(status, where), true);
        return Texts.ClickedByStaff(status, where, TimedMute.Left(voice, status.MutedUntil));
    }

    /// <summary>
    /// "Talk to" goes there, as with the choice in the window: a microphone that is on goes along, and one that is off
    /// stays off.
    /// </summary>
    private string? TalkTo(Slot place)
    {
        voice.TalkTo(place); // does nothing if we aren't there
        // with separate keys nothing moves while one of them is held
        return WhyNot(voice.Status(), place) ?? (voice.To == place ? null : "Let go of your talk key first.");
    }

    /// <summary>
    /// The channel, but only if it is one of a venue, or of a group: whoever asks for one of them must not talk to the
    /// other.
    /// </summary>
    private string? TalkTo(CommunityKind kind) =>
        voice.Status().Channel.Where is Destination.Channel at && at.Kind == kind ? TalkTo(Slot.Channel)
        : kind == CommunityKind.Venue ? NoVenue
        : NoGroup;

    /// <summary>
    /// Why nobody hears us in this place, or null if we are in it. A call counts from the moment that we ring somebody,
    /// as with the button.
    /// </summary>
    private static string? WhyNot(VoiceStatus status, Slot place) =>
        place switch
        {
            Slot.Nearby when status.Pause != NearbyPause.None =>
                $"Nearby voice is paused in {(status.Pause == NearbyPause.PvP ? "PvP" : "duties")}.",
            Slot.Nearby => status.Nearby.Where != null ? null : NotNearby,
            Slot.Channel => status.Channel.Where != null ? null : NoChannel,
            Slot.Party => status.Party.Where != null ? null : NotInParty,
            _ => status.Calls.Current is { Phase: not CallPhase.Ringing } ? null : "You aren't in a call.",
        };

    /// <summary>
    /// The answer to a command for nearby voice while that rests where we are, whether we are in it or not.
    /// </summary>
    private static string? Rests(VoiceStatus status) =>
        status.Pause switch
        {
            NearbyPause.Duty =>
                "Nearby voice is paused in duties. Goofy mode turns on proximity voice there: Settings > Who you hear.",
            NearbyPause.PvP => "Nearby voice is always paused in PvP.",
            _ => null,
        };

    /// <summary>The voice of our own friends in it, and once we are in that and new people came, the new one.</summary>
    private string? JoinParty()
    {
        var status = voice.Status();
        if (!status.PartyInfo.InParty)
            return "You aren't in a party.";
        if (!InParty(status))
            voice.JoinParty();
        else if (status.PartyInfo is { Mixed: true, InNew: false })
            voice.JoinNewParty();
        else
            return "You're in party voice already.";
        return null;
    }

    /// <summary>From the new one back to our friends, and from there out of it.</summary>
    private string? LeaveParty()
    {
        var status = voice.Status();
        if (!InParty(status))
            return NotInParty;
        if (status.PartyInfo.InNew)
            voice.LeaveNewParty();
        else
            voice.LeaveParty();
        return null;
    }

    /// <summary>Leaves one place, as the button on its own page does.</summary>
    public void LeavePlace(Slot place)
    {
        if (place == Slot.Nearby)
            voice.LeaveNearby();
        else if (place == Slot.Channel)
            voice.LeaveChannel();
        else if (voice.Status().PartyInfo.EchoTest)
            voice.SetEchoTest(false);
        else
            LeaveParty();
    }

    /// <summary>In the voice of the party itself. The echo test takes its place, and nobody else hears that.</summary>
    private static bool InParty(VoiceStatus status) => status.Party.Where is Destination.Party { Echo: false };

    // ---- a talk key for a place where we aren't ----

    private const int SaidMs = 5000;
    private (Slot Place, long At)? pressed;

    /// <summary>The key for this place is held, or was pressed just now.</summary>
    public void Pressed(Slot place) => pressed = (place, Environment.TickCount64);

    /// <summary>
    /// For the voice bar, for a few seconds: why the key that was pressed reaches nobody. Only with separate keys. The
    /// one key goes where "Talk to" points, and what is the matter there is said anyway.
    /// </summary>
    public string? Missed(VoiceStatus status)
    {
        if (pressed is not { } key || settings.OneKey || Environment.TickCount64 - key.At > SaidMs)
            return null;
        var why = WhyNot(status, key.Place);
        if (why == null)
            pressed = null; // it reached somebody, so there is nothing to say about it when that place is over
        return why;
    }

    public void Deafen() => shared.Set(() => voice.SetDeafened(!shared.Deaf));

    /// <summary>
    /// The music is silent for us, or as loud as it was before. Also what the key for that does.
    /// </summary>
    public string? MuteMusic()
    {
        if (!MusicVolume.CanMute(voice.Status()))
            return "Music from your own input can't be turned down here.";
        shared.Set(() => settings.MusicMuted = !settings.MusicMuted);
        return null;
    }

    public void DoNotDisturb() => shared.Set(() => settings.DoNotDisturb = !settings.DoNotDisturb);

    public void OnlyParty() => voice.SetOnlyParty(!voice.OnlyParty);

    public void Copy(string text, string say)
    {
        ImGui.SetClipboardText(text);
        shared.Say(say);
    }
}
