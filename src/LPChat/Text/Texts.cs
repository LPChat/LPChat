// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LPChat.Core;

namespace LPChat;

/// <summary>What the player reads: the consent, and a sentence for each code of the plugin and the server.</summary>
internal static class Texts
{
    /// <summary>The version that the plugin gives to the voice server.</summary>
    public static string Version => AccountClient.Version;

    /// <summary>What the switch does, also at the button for it where nearby voice is paused.</summary>
    public const string GoofyMode =
        "Just for laughs: turns on proximity voice in dungeons and raids, and dead players go quiet until they're raised.";

    /// <summary>For the word "Dead" beside somebody who is quiet because of it.</summary>
    public const string QuietAsDead = "Quiet for you until they are raised.";

    /// <summary>What others see of somebody who is deafened.</summary>
    public const string CantHear = "Deafened: can't hear or talk right now";

    /// <summary>
    /// For whoever rings a contact who has Do not disturb on. The list of contacts shows that as well.
    /// </summary>
    public const string WontRing = "On do not disturb, so it won't ring for them.";

    // ---- before anything is recorded or sent ----

    /// <summary>For whoever agreed to other rules, see <see cref="VoiceSettings.CurrentRules"/>.</summary>
    public const string NewRulesHead = "The rules have changed",
        NewRules = "Please read them again. Everything else is as you agreed before.";

    public static readonly string[] Rules =
    [
        "Be 18 or older. Anyone we find to be younger is removed.",
        "No harassment of any kind, no hate and no threats.",
        "Don't pretend to be someone else, and don't spam noise.",
        "Don't record people without asking them. We can't stop others from recording you.",
        "DJs are responsible for the music they play, including having permission to use it.",
        "You're responsible for what you say, play and upload, and for the venues you run.",
        "We can remove anyone who breaks these rules.",
        "LPChat is a free fan project. It can have bugs, change or stop at any time, and comes without any guarantee.",
    ];

    /// <summary>
    /// What is sent and stored, in short, to read before agreeing. If the plugin begins to send something of another
    /// kind, it has to be here, and <see cref="VoiceSettings.CurrentConsent"/> goes up with it.
    /// </summary>
    public static readonly string[] Terms =
    [
        Promise,
        "Your mic is only used when you turn it on, hold a talk key, test it, or let a call or setting turn it on.",
        "Your voice and music go through our server to the people who can hear you. They're encrypted on the way, but not end-to-end. We never record or store them.",
        "Your IP address is never shown to other players. Our server can see it.",
        "What we collect: your character's name, home world and Lodestone number, where you are in the game, and who is near you or in your party.",
        "What you add: contacts, blocks, your profile and pictures, and your venues and groups. Other players can see some of it, like your name and profile.",
        "Invites: who you invite and where to, if they're a friend or in your Free Company, and whose invites you ignore.",
        "If you tip: the transaction number and how long your perks last. Never your payment details.",
        "Reports: who and what was reported, why, and who was near. Never sound.",
        "How long: until you delete it or stop using LPChat for a while. Reports, bans, tip records, logs and backups can stay longer.",
        "On this PC: your settings, keys and notes.",
        "You can delete your data in Settings > Privacy. More at lpchat.app/privacy.",
    ];

    /// <summary>What nobody has to worry about.</summary>
    public const string Promise =
        "Your privacy matters to us. We only use your information to run LPChat and keep people safe. We never sell it, use it for ads, or listen in on your voice.";

    public const string TermsEnd =
        "LPChat can't control what people say, and other people can record what they hear. Names are only checked by servers that make everyone confirm their character. Use LPChat at your own risk: third-party tools are against the game's rules, and LPChat isn't connected to Square Enix.";

    /// <summary>What the colours of the icons over heads mean, and in colorblind mode their shapes.</summary>
    public static string IconColors =>
        Theme.Shapes
            ? "Shows when they talk. Pale green with a ring is nearby, yellow with a house a venue or group, blue with swords your party, pink with a phone a call."
            : "Shows when they talk. Green is nearby, yellow a venue or group, aqua your party, pink a call.";

    public static string DoNotDisturb =>
        Theme.Shapes
            ? "Calls stay silent. Contacts see \"Do not disturb\"."
            : "Calls stay silent. Contacts see a red dot.";

    /// <summary>
    /// What the two rings of Focus are called: by their colour, or by where they are if that isn't enough.
    /// </summary>
    public static (string Inner, string Outer) Rings => Theme.Shapes ? ("Inner", "Outer") : ("Red", "White");

    // ---- how it is going ----

    /// <summary>
    /// What the microphone does in a new place, for the buttons and settings that take the player there.
    /// </summary>
    public static string MicThere(VoiceSettings settings) =>
        settings.Mode is not (TransmitMode.Toggle or TransmitMode.AlwaysOn)
            ? "Your mic stays off."
            : settings.NewArea switch
            {
                NewAreaMic.DefaultOn => "Your mic turns on.",
                NewAreaMic.KeepLastState => "Your mic stays as it is.",
                _ => "Your mic stays off.",
            };

    /// <summary>
    /// Where "Talk to" goes in a duty, and what the microphone does there. Null: nearby voice goes on in duties.
    /// </summary>
    public static string? InDuties(VoiceSettings settings)
    {
        if (settings.GoofyMode == true)
            return null;
        var mic = settings.Mode switch
        {
            TransmitMode.PushToTalk => "They only hear you while you hold your key. ",
            TransmitMode.AlwaysOff => "",
            _ when settings.AutoJoinParty =>
                "Your mic follows your setting in party voice, and is off in the others until you turn it on. ",
            _ => "Your mic is off there until you turn it on. ",
        };
        return "In duties: Nearby pauses, so \"Talk to\" switches to the first one you're in: party, venue or group, then call. "
            + $"{mic}After the duty, it goes back to Nearby, unless you switched it yourself.";
    }

    /// <summary>The same for a place that the player isn't in, or that rests.</summary>
    public static string MicThere(Shared shared, Slot place) =>
        shared.Voice.MicAt(place) switch
        {
            Core.MicThere.AsSet => MicThere(shared.Settings),
            Core.MicThere.OnAgain => "Your mic turns on again.",
            _ when shared.Now is { To: not Slot.Call } status => $"Talk to stays on {Dock.Target(status)}.",
            _ => "Talk to stays on your call.",
        };

    public static string Many(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    // What a community is called in a sentence. Null: a venue.
    public static string Noun(CommunityView? v) => Noun(v?.Kind ?? CommunityKind.Venue);

    public static string Noun(CommunityKind kind) => kind == CommunityKind.Group ? "group" : "venue";

    public static string NounBig(CommunityView? v) => v is { IsGroup: true } ? "Group" : "Venue";

    public static string Guest(CommunityView? v) => v is { IsGroup: true } ? "member" : "guest";

    public static string Guests(CommunityView? v) => v is { IsGroup: true } ? "members" : "guests";

    /// <summary>
    /// "VIPs and staff": whom a channel is shown to, or "" if that is nobody beside the owner. People: how many there
    /// are by name.
    /// </summary>
    public static string Seers(ChannelSight sight, int people)
    {
        List<string> all = [];
        if (sight.Vips)
            all.Add("VIPs");
        if (sight.Djs)
            all.Add("DJs");
        if (sight.Staff)
            all.Add("staff");
        if (people > 0)
            all.Add(people == 1 ? "1 person" : $"{people} people");
        return all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    /// <summary>In the row of a channel that not everybody sees.</summary>
    public static string SeenBy(ChannelView channel, bool owner) =>
        channel.Visit ? "You see this until you leave"
        : channel.Sight is not { } sight ? "Not everyone sees this"
        : Seers(sight, sight.People.Count) is { Length: > 0 } seers
            ? $"Only {seers} {(sight is { Vips: false, Djs: false, Staff: false, People.Count: 1 } ? "sees" : "see")} this"
        : owner ? "Only you see this"
        : "Only the owner sees this";

    /// <summary>Why not everybody gets into a venue right now, or "".</summary>
    public static string Shut(Door door) =>
        door switch
        {
            Door.VipsOnly => "VIPs only right now",
            Door.Closed => "Closed for the night",
            _ => "",
        };

    /// <summary>In the row of a venue or group that has given the player another role.</summary>
    public static string NewRole(string role) =>
        role switch
        {
            "owner" => "You own it now",
            "trusted" => "You're staff now",
            "vip" => "You're a VIP now",
            _ => "You're a DJ now",
        };

    public static string NewRoleAt(string role, string community) =>
        role switch
        {
            "owner" => $"You own {community} now",
            "trusted" => $"You're staff at {community}",
            "vip" => $"You're a VIP at {community}",
            _ => $"You're a DJ at {community}",
        };

    /// <summary>Who is waiting for staff in a venue, or "". In a group nobody can ask.</summary>
    public static string NeedStaff(CommunityView community) =>
        community.Help.Where(h => h.Staff == "").Select(h => h.Name).ToList() switch
        {
            [] => "",
            [var one] => $"{Who.Name(one)} needs staff",
            var all => $"{all.Count} guests need staff",
        };

    /// <summary>
    /// Why nobody is heard in this place yet, or "". For a paused one <see cref="Paused"/> says it.
    /// </summary>
    public static string State(RoomStatus room)
    {
        if (room.State == VoiceState.Paused)
            return "";
        var text = room.State switch
        {
            VoiceState.Connected when room.Traffic.Off => "Connected, but there is no voice right now.",
            VoiceState.Connected when room.Line == VoiceLine.Failed =>
                "Connected, but voice isn't getting through. Trying again...",
            VoiceState.Connected when room.Line == VoiceLine.Full =>
                "Connected, but the voice server is full right now. Trying again...",
            VoiceState.Connecting => "Connecting...",
            VoiceState.Retrying => "Reconnecting...",
            VoiceState.WaitingForMap => "Waiting for the area...",
            VoiceState.WaitingForProof => "Confirm your character first.",
            VoiceState.Held => "On hold. The reason is at the top of the page.",
            _ => "",
        };
        return room.Error == null ? text
            : room.Error == "venue-closed" && room.About != "" ? $"{room.About} closed for the night."
            : room.Error == "venue-vips-only" && room.About != "" ? $"{room.About} is for VIPs only right now."
            : room.Error == "banned" && long.TryParse(room.About, out var until) && until is > 0 and < 4_000_000_000_000
                ? Banned(DateTimeOffset.FromUnixTimeMilliseconds(until)) + "."
            : $"{text} {Explain(room.Error)}".TrimStart();
    }

    /// <summary>Why nearby voice is paused, although the player may be in it.</summary>
    public static string Paused(NearbyPause why) =>
        why switch
        {
            NearbyPause.None => "",
            NearbyPause.PvP => "Nearby voice is paused in PvP.",
            _ => "Nearby voice is paused in duties.",
        };

    /// <summary>
    /// One place has no connection while others go on. It comes back by itself.
    /// </summary>
    public static string Lost(string place, string? error) =>
        $"No connection to {place}. {(error is null or "connection-lost" ? "Trying again." : Explain(error))}";

    /// <summary>
    /// Why the player isn't in the voice of a channel any more, or "" if they left it themselves. It shows on any page,
    /// so it says where that was. Community: the name of the venue or group, or "" if it isn't known.
    /// </summary>
    public static string Out(string channel, string community, RoomStatus room) =>
        room.Error switch
        {
            null or "left" => "", // leaving the venue or group has a note of its own
            "removed" => $"You were removed from {channel}.",
            "channel-deleted" => $"{channel} was deleted.",
            "kicked" when community != "" => $"You were removed from {community}.",
            "server-deleted" when community != "" => $"{community} was deleted.",
            "venue-closed" when community != "" => $"{community} closed for the night.",
            "venue-vips-only" when community != "" => $"{community} is for VIPs only right now.",
            "banned" => $"{(community == "" ? channel : community)}: {State(room)}",
            "moved-too-often" =>
                $"Staff moved you too often, so you left voice{(community == "" ? "" : $" at {community}")}. You can enter a channel again.",
            _ => $"{channel}: {State(room)}",
        };

    /// <summary>
    /// Staff moved the player to another channel. That never turns the microphone on, but it can turn it off, which is
    /// said then.
    /// </summary>
    public static string Moved(MovedHere move) =>
        $"Staff moved you to {(move.Channel == "" ? "another channel" : move.Channel)}.{(move.MicOff ? " Your mic is off." : "")}";

    /// <summary>What stands in the way of contacts, calls and venues, or "".</summary>
    public static string Line(CallsStatus calls) =>
        calls.Error != null
            ? Explain(calls.Error)
            : calls.Line switch
            {
                VoiceState.Connected => "",
                VoiceState.Idle => "Log in with a character first.",
                VoiceState.WaitingForProof => "Confirm your character first, at the top of the page.",
                VoiceState.Held => "Voice is on hold. The reason is at the top of the page.",
                _ => "Connecting to the voice server...",
            };

    /// <summary>
    /// What to know about the recovery code of a venue or group before making a new one. IsNew: it was made in the last
    /// seven days.
    /// </summary>
    public static string Recovery(CommunityView community, bool isNew) =>
        isNew
            ? $"Your recovery code was made on {HistoryBox.Day(community.NewCodeAt)}, {HistoryBox.Time(community.NewCodeAt)}. If that wasn't you, make a new one now. Until {HistoryBox.Day(community.NewCodeAt.AddDays(7))} the one before it still works if the {Noun(community)} is deleted or gets a new owner."
        : community.HasRecovery
            ? $"You have a recovery code. A new one replaces it. The old one then only works if the {Noun(community)} is deleted or gets a new owner within 7 days."
        : $"No recovery code. Without one a lost settings file means a lost {Noun(community)}.";

    /// <summary>How a call or a contact request went.</summary>
    /// <param name="seconds">How long the call was, if there was one.</param>
    public static string CallNote((string Code, string Name) note, int? seconds = null)
    {
        var name = Who.Name(note.Name);
        var after = seconds is { } length ? " after " + Calls.Time(length) : "";
        return note.Code switch
        {
            "" => "",
            "declined" => $"{name} declined.",
            "no-answer" => $"{name} didn't answer.",
            "ended" => $"Call ended{after}. Volumes are back, and the call's mic is off.",
            "lost" => $"{(seconds > 0 ? $"Call ended{after}. " : "")}The connection with {name} was lost.",
            "answered-elsewhere" => "Answered on your other PC.",
            "asked" => $"Asked {name}. They're a contact once they accept.",
            "added" => $"{name} is now a contact.",
            "call-offline" => $"{name} is offline.",
            "call-not-allowed" => $"{name} doesn't take calls from you.",
            "call-blocked-by-you" => $"You blocked {name}.",
            "code-invalid" => "That contact code doesn't work. Each one works once, for a day.",
            "too-many-contacts" => "One of you has too many contacts.",
            "no-such-person" => $"{name} isn't around any more. Ask them when you meet again.",
            "no-such-request" => "That request isn't there any more.",
            "call-already" => "You are in a call already, maybe on another PC.",
            _ => Explain(note.Code),
        };
    }

    public const string InviteOver = "That invite isn't open any more.";

    /// <summary>Why an invite couldn't be sent. What becomes of one that was is never said.</summary>
    public static string InviteNote((string Code, string Name) note) =>
        note.Code switch
        {
            "" => "",
            "no-such-person" => $"{Who.Name(note.Name)} isn't around any more.",
            _ => Explain(note.Code),
        };

    // ---- bans from a venue or group, in the player's own time zone ----

    /// <summary>For how many days somebody can be banned. 0: until somebody unbans them.</summary>
    public static readonly int[] BanDays = [1, 3, 7, 30, 0];

    public static readonly string[] BanNames =
    [
        .. BanDays.Select(d =>
            d switch
            {
                0 => "Until someone unbans them",
                1 => "1 day",
                _ => $"{d} days",
            }
        ),
    ];

    /// <summary>
    /// Like "Dec 29, 4:06 PM". Without the year, because these are never more than 30 days away.
    /// </summary>
    public static string Moment(DateTimeOffset t) =>
        t.LocalDateTime.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);

    public static string MomentWithYear(DateTimeOffset t) =>
        t.LocalDateTime.ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture);

    public static string BanEnd(BanInfo? ban) =>
        ban?.Until is { } until ? $"Until {Moment(until)}" : "Until someone unbans them";

    /// <summary>"" if it isn't known who did it and when.</summary>
    public static string BannedBy(BanInfo? ban) =>
        ban?.At is { } at
            ? $"Banned {at.LocalDateTime.ToString(at.LocalDateTime.Year == DateTime.Now.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture)} by {Who.Name(ban.By)}"
            : "";

    /// <summary>
    /// For whoever is banned. Kind: null if it isn't known, for a code or for a place that isn't in the player's list
    /// any more.
    /// </summary>
    public static string Banned(DateTimeOffset? until, CommunityKind? kind = null) =>
        until is { } end ? $"Banned until {Moment(end)}"
        : kind is { } known ? $"You are banned from this {Noun(known)}"
        : "You are banned there";

    /// <summary>
    /// How a request about a venue or group went. The code doesn't say which of the two it is, so the words fit both.
    /// Owner: the player owns it. Until: when the ban ends that it is about.
    /// </summary>
    public static string VenueNote((string Code, string About) note, bool owner, DateTimeOffset? until = null) =>
        note.Code switch
        {
            "" => "",
            "banned" => Banned(until) + ".",
            "banned-them" when until is { } end => $"{Who.Name(note.About)} is banned until {Moment(end)}.",
            "created" => $"{note.About} is ready. It starts with the channel General.",
            "joined" => note.About == ""
                ? "You're in. Enter a channel to join its voice."
                : $"You joined {note.About}.",
            "left-server" => $"You left {note.About}.",
            "saved" => "Saved.",
            "recovered" =>
                "It's yours again. Make a new recovery code under Manage, and look at the history there: what somebody else did can be taken back.",
            "deleted" => $"{note.About} is deleted. For 30 days you can bring it back.",
            "brought-back" => $"{note.About} is back.",
            "transferred" =>
                $"{Who.Name(note.About)} is the owner now. For 7 days the recovery code you saved still takes it back.",
            "new-code" => "There is a new code. The old one no longer works.",
            "closed-venue" => $"{note.About} is closed.",
            "vips-venue" => $"{note.About} is for VIPs only now.",
            "on-my-way" => $"{Who.Name(note.About)} sees that you are coming.",
            "opened-venue" => $"{note.About} is open. The locks are as they were.",
            "kicked-them" => $"{Who.Name(note.About)} was kicked.",
            "banned-them" => $"{Who.Name(note.About)} is banned.",
            "house-linked" => $"This house now offers {note.About} to people who enter.",
            "booth-saved" => "Booth saved where you stand.",
            "removal-limit" when owner =>
                "That is more than anybody may remove or delete in so short a time. Wait a while.",
            _ => Explain(note.Code),
        };

    private static readonly HashSet<string> successes =
    [
        "asked",
        "added",
        "ended",
        "answered-elsewhere",
        "created",
        "joined",
        "left-server",
        "saved",
        "transferred",
        "recovered",
        "brought-back",
        "deleted",
        "new-code",
        "closed-venue",
        "vips-venue",
        "opened-venue",
        "on-my-way",
        "kicked-them",
        "banned-them",
        "house-linked",
        "booth-saved",
    ];

    public static bool IsProblem(string code) => code != "" && !successes.Contains(code);

    /// <summary>
    /// The title of the window that says why nothing runs. What comes after ### is only its name for ImGui.
    /// </summary>
    public static readonly string Window = $"LPChat{(Release.IsTest ? " (TEST, not for other people)" : "")}###LPChat";

    /// <summary>
    /// This copy of the plugin isn't what was released, or its settings can't be read, so voice chat is off. Says what
    /// is wrong and what to do.
    /// </summary>
    public static (string Title, string Text, string Todo) Refused(ReleaseFound found) =>
        found.State switch
        {
            ReleaseState.Unsigned => (
                "This copy of the plugin isn't signed",
                "Every released version is signed, so that a changed copy shows. This one isn't, so nobody can say where it comes from or what is in it.",
                "Delete it, and install the plugin from where you always get it. If somebody sent you this copy, don't use it. If you built it yourself, packaging/build.py signs it."
            ),
            ReleaseState.Older => (
                "This is an older version than the one before",
                $"Version {found.Newest} has run here already, and this is {found.Version}. An older version can have holes that were closed since, and bringing it back is a way to use them.",
                $"Install version {found.Newest} or a newer one, from where you always get the plugin. If {found.Newest} was switched off because something is wrong with it, wait for the next one: going back doesn't help."
            ),
            ReleaseState.NoSettings => (
                "The plugin's settings can't be read",
                "The file they are in is damaged, for example because this PC went off while it was being written, or another program is holding it right now. Your key for the voice server is in it too, so nothing was changed:",
                $"First switch the plugin off and on again in /xlplugins. That is enough if another program only had the file for a moment. If this comes up again and you have a copy of the file, put that in its place. If you have none, delete the file. Then it starts as on the first day{(OurServer.IsBuiltIn ? "" : ", and you connect again with the code from whoever runs the voice server")}. After either of these, switch the plugin off and on once more."
            ),
            _ => (
                "This copy of the plugin was changed",
                "It isn't what was released any more. These files are different, missing, or don't belong to it:",
                "Delete this version, and install the plugin again from where you always get it. If this comes up again, or you don't know who changed it, tell whoever gives out the plugin, and have a virus scanner look at this PC."
            ),
        };

    /// <summary>
    /// Why voice is on hold, and what to do about it. No button goes on regardless.
    /// </summary>
    public static (string Title, string Text, string Button) Hold(HoldStatus hold, string me)
    {
        if (OurTexts.Hold(hold.Code) is { } ours)
            return ours;
        var (title, text, button) = HoldAnywhere(hold, me);
        return (title, OurTexts.Named(text), button);
    }

    private static (string Title, string Text, string Button) HoldAnywhere(HoldStatus hold, string me) =>
        hold.Code switch
        {
            "signed-in-elsewhere" => (
                "Signed in on another PC",
                $"{me} signed in to this voice server from somewhere else, so voice stopped here and your mic is off. If that was you, nothing is wrong. "
                    + (
                        hold.CanReplaceKey
                            ? "If it wasn't you, make a new key: you confirm your character again, and whoever has the old key is shut out for good."
                            : "If it wasn't you, somebody may have a copy of this plugin's settings. Tell whoever runs the server."
                    ),
                "Use voice here"
            ),
            "server-changed" => (
                "This isn't the server you know",
                $"The voice server shows another identity than before ({Keys.Short(hold.About)}). Either whoever runs it gave it new keys, or somebody else answers in its place. It got nothing from you, and your mic is off. "
                    + "Ask whoever runs it for a new connection code, the way you usually reach them.",
                "Try again"
            ),
            "server-unproven" => (
                "This server can't prove who it is",
                "It didn't sign what the real one signs. Somebody may be between you and the server, or answer in its place. The connection is closed and your mic is off. Tell whoever runs the server.",
                "Try again"
            ),
            "server-unchecked" => (
                "This server stopped checking names",
                "It used to let in only people who confirmed their character. Now it lets anybody use any name, so somebody else may be running it. The connection is closed and your mic is off. Ask whoever runs it. Only if they did that on purpose: press \"Start over\".",
                "Try again"
            ),
            "server-not-secure" => (
                "This server's certificate isn't right",
                "It is what shows that the address really belongs to this server. Somebody may answer in its place, or whoever runs it forgot to renew it. The connection is closed and your mic is off. First look whether the date and time of this PC are right. If they are, tell whoever runs the server.",
                "Try again"
            ),
            "version-blocked" => (
                "Please update the plugin",
                $"Whoever runs this voice server switched version {AccountClient.Version} off, because something is wrong with it.{(hold.About == "" ? "" : $" They say: \"{hold.About}\"")} Your mic is off. Get the new version from where you always get the plugin, and from nowhere else. If there is none yet, wait for it: older ones don't start any more.",
                "Try again"
            ),
            "closed-now" => (
                "The voice server is closed right now",
                (
                    hold.About == ""
                        ? "Whoever runs it closed it for a while."
                        : $"Whoever runs it says: \"{hold.About}\""
                ) + " Your mic is off. The plugin goes back in by itself when it opens again, and your mic stays off.",
                "Try again"
            ),
            "banned-here" => (
                "You're banned from LPChat",
                $"You can't use LPChat {(Verdict.Of(hold.About).Until is { } until ? $"until {MomentWithYear(until)}" : "any more")}.{Because(hold.About)} Your mic is off.",
                "Try again"
            ),
            "warned" => (
                "A warning from LPChat",
                $"{Because(hold.About)} Please keep to the rules. Voice waits until you've read this, and your mic is off.".TrimStart(),
                "I understand"
            ),
            "server-misbehaves" => (
                "This server does what no voice server does",
                "It sent far more than there is to send, or tried to open something on your side. The connection is closed and your mic is off. Somebody may have broken into it. Ask whoever runs it before you go back in.",
                "Try again"
            ),
            _ => ("Voice is on hold", Explain(hold.Code), "Try again"),
        };

    /// <summary>
    /// Why whoever runs the server banned or warned the player, if they say so.
    /// </summary>
    private static string Because(string about) =>
        Verdict.Of(about).Reason switch
        {
            "under18" => " LPChat is for people 18 and older.",
            "insults" => " Reason: harassment.",
            "minor" => " Reason: sexual content involving a minor.",
            "noise" => " Reason: loud noise or spam.",
            "sexual" => " Reason: sexual remarks.",
            "hate" => " Reason: hate speech.",
            "ads" => " Reason: advertising or a scam.",
            "posing" => " Reason: pretending to be someone.",
            "picture" => " Reason: a bad picture or banner.",
            _ => "",
        };

    /// <summary>Why a character could not be confirmed.</summary>
    public static string Proof(string code, string about, string me) =>
        code switch
        {
            "verify-denied" => "You said no on the page.",
            "verify-expired" => "That took too long. If your character isn't verified yet, do these steps first.",
            "verify-no-character" => "Your XIVAuth account has no verified character yet.",
            "other-character" =>
                $"You chose {Who.Full(about)}, but you are playing {Who.Full(me)}. Try again and choose {Who.Name(me)}.",
            "verify-unreachable" => "The voice server can't reach XIVAuth right now. Try again later.",
            "verify-unknown-page" =>
                "This voice server wanted to send you to a site the plugin doesn't know. Don't trust it.",
            _ => Explain(code),
        };

    /// <summary>
    /// That staff muted or deafened the player in this channel, or "". `left`: how much of the mute, if it ends by
    /// itself, see <see cref="TimedMute.Left"/>.
    /// </summary>
    public static string ByStaff(VoiceStatus status, string left = "") =>
        status.StaffDeafened ? "Staff deafened you here."
        : !status.StaffMuted ? ""
        : left == "" ? "Staff muted you here."
        : $"You're timed out here. {left} left.";

    /// <summary>
    /// For the microphone's button while staff keep it off. If the microphone was on before, it comes back on when they
    /// undo it, unless the player clicks. After a mute that ends by itself it stays off.
    /// </summary>
    public static string MicByStaff(VoiceStatus status, string left = "") =>
        ByStaff(status) == "" || status.Waits != Slot.Channel ? ByStaff(status, left)
        : left == "" || status.StaffDeafened
            ? ByStaff(status) + " Your mic comes back on when they undo it. Click to keep it off."
        : "You're timed out here. If staff undo it sooner, your mic comes back on. Click to keep it off.";

    /// <summary>After a click on that button.</summary>
    public static string ClickedByStaff(VoiceStatus status, string? community, string left = "")
    {
        var (where, wasOn) = (community ?? "this channel", status.Waits == Slot.Channel);
        return status is { StaffDeafened: false, MutedUntil: > 0 }
            ? TimedOut(where, left) + (wasOn ? " Your mic stays off after that." : "")
            : $"Staff {(status.StaffDeafened ? "deafened" : "muted")} you in {where}.{(wasOn ? " Your mic stays off when they undo it." : "")}";
    }

    /// <summary>
    /// For the player whom staff have muted for a while. Without `left` where the words stay on the screen and would
    /// go on saying the same time.
    /// </summary>
    public static string TimedOut(string community, string left = "") =>
        $"You're timed out in {community}.{(left == "" ? "" : $" {left} left.")}";

    /// <summary>Once, when that is over.</summary>
    public static string TalkAgain(string community) => $"You can talk in {community} again.";

    /// <summary>
    /// At the moment when staff mute or deafen the player or undo it, on any page. Was and now: before and after it.
    /// </summary>
    public static string StaffDid((bool Muted, bool Deafened) was, (bool Muted, bool Deafened) now, string channel) =>
        now.Deafened && !was.Deafened ? $"Staff deafened you in {channel}."
        : now.Muted && !was.Muted ? $"Staff muted you in {channel}."
        : now.Deafened ? $"You're still deafened in {channel}."
        : now.Muted ? $"You can hear {channel} again. You're still muted there."
        : $"You can {(was.Deafened ? "hear and talk" : "talk")} in {channel} again.";

    /// <summary>
    /// Why announcing or the player's music ended, or didn't start. There is one code for muted and deafened, so the
    /// status says which of them it is.
    /// </summary>
    public static string StageNote(VoiceStatus status) =>
        status.Stage?.Note is "quiet-here" && ByStaff(status) is { Length: > 0 } why
            ? why
            : StageNote(status.Stage?.Note ?? "");

    public static string StageNote(string code) =>
        code switch
        {
            "" => "",
            "announcer-busy" => "Someone else is announcing.",
            "announcer-stopped" => "You can't announce here any more.",
            "announcer-deafened" => "Undeafen first to announce.",
            "announcer-nowhere" => "That channel is gone. Choose who hears you.",
            "announcer-all-only" => "This server can only announce to the whole venue. Choose that first.",
            "not-an-announcer" => "You can't announce here.",
            "not-a-dj" => "That person isn't a DJ here.",
            "dj-busy" => "Someone else is playing. They can hand over to you.",
            "dj-wide-busy" =>
                "Someone else is already playing for the whole venue. You can play for this channel instead.",
            "music-taken-over" => "Another DJ took over.",
            "music-stopped" => "You are no longer a DJ here.",
            "music-source-closed" => "The program or device that played your music is gone.",
            "music-source-is-game" => "The game's own sound can't be used: guests would hear themselves.",
            "music-capture-failed" =>
                "Windows didn't let the plugin listen to that program. Try another one, or an input device.",
            _ => Explain(code),
        };

    public static string Explain(string code) => OurTexts.Explain(code) ?? ExplainAnywhere(code);

    private static string ExplainAnywhere(string code) =>
        code switch
        {
            "bad-access-key" =>
                "The server doesn't take your connection code any more. Ask whoever runs it for a new one. It goes in under Settings, Run the setup again.",
            "version-mismatch" =>
                "This plugin and the voice server are from different versions. Get the newest plugin from where you always get it. If you run the server yourself, start the one with the same number.",
            "server-unreachable" =>
                "Can't reach the voice server. If you run it yourself, look whether it is still running. Otherwise ask whoever does.",
            "connection-lost" => "Connection lost.",
            "https-required" => "That address needs https. Plain http only works for this PC or your home network.",
            "bad-server-url" => "The address in that code isn't valid.",
            "different-server" => "That channel belongs to a different voice server address.",
            "invite-invalid" =>
                "That code doesn't work. It may be mistyped, or there is a new one by now. Ask for it again.",
            "invite-over" => InviteOver,
            "invite-open" => "Invite sent.",
            "invite-limit" => "You can't invite them right now. Try again in a few minutes.",
            "too-many-attempts" => "Too many tries. Try again later.",
            "not-a-member" => "You aren't in that venue or group.",
            "no-such-server" => "That venue or group doesn't exist, or you aren't in it.",
            "no-such-channel" => "That channel doesn't exist.",
            "server-closed" => "That venue or group isn't taking new people right now.",
            "server-full" => "That venue or group is full.",
            "too-many-owned" => "You already own 10 venues and groups. Delete one or hand it over first.",
            "too-many-servers" => "You are in 50 venues and groups. Leave one first.",
            "too-many-back" =>
                "You have too many venues and groups to get this one back. Delete one, hand it over or leave one first, then try again.",
            "cant-take-another" => "They can't take another one.",
            "too-many-channels" => "There can't be more than 20 channels.",
            "new-code-limit" => "The code was replaced too often. Try again later.",
            "recovery-invalid" => "That recovery code isn't valid. Each one works once.",
            "owner-must-transfer" => "You own it. Transfer or delete it first.",
            "owner-only" => "Only the owner can do that.",
            "staff-only" => "Only the owner and staff can do that.",
            "dj-only" => "Only the owner and DJs can do that.",
            "no-such-person" => "That person isn't here any more.",
            "bad-name" => "That name can't be used. Try letters and numbers, up to 40.",
            "bad-password" => "That password is too long.",
            "last-channel" => "At least one channel has to stay.",
            "removal-limit" =>
                "That is more than staff may remove in so short a time. The owner has been told. Wait a while, or ask the owner.",
            "vip-limit" => "Those are too many VIPs for one day. Wait a while, or ask the owner.",
            "nothing-to-undo" => "There is nothing from them that can be undone.",
            "not-restorable" => "That can't be brought back any more.",
            "name-does-not-match" => "The name you typed doesn't match.",
            "not-in-a-house" => "Go into your house first.",
            "bad-booth" => "Your position isn't known yet. Try again in a moment.",
            "password-needed" => "That channel has a password.",
            "wrong-password" => "Wrong password.",
            "channel-staff-only" => "That channel is for staff.",
            "channel-chosen-only" => "That channel is only for people the staff chose.",
            "channel-vips-only" => "That channel is for VIPs only.",
            "not-for-groups" => "Only venues have that.",
            "not-in-voice" => "They aren't in a channel any more.",
            "quiet-here" => "Staff muted you here.",
            "removed" => "You were removed from that channel.",
            "moved-too-often" => "Staff moved you too often, so you left voice there. You can enter a channel again.",
            "left" => "You left that venue or group.",
            "kicked" => "You were removed from that venue or group.",
            "banned" => Banned(null) + ".",
            "channel-deleted" => "That channel was deleted.",
            "server-deleted" => "That venue or group was deleted.",
            "venue-closed" => "The venue closed for the night.",
            "venue-vips-only" => "The venue is for VIPs only right now.",
            "no-staff-here" => "No staff are here right now.",
            "help-limit" => "You asked for staff too often. Try again later.",
            "help-busy" => "Many people are asking for staff right now. Try again in a few minutes.",
            "help-over" => "That is over. They don't need staff any more.",
            "guests-only" => "Only guests can ask for staff.",
            "room-full" => "That room is full.",
            "bad-account" or "other-character" => "The server didn't recognise this character's ID. Getting a new one.",
            "session-over" or "challenge-over" => "Signing in again...",
            "server-not-secure" =>
                "The server's certificate isn't right, so nothing was sent. Whoever runs it has to fix that.",
            "no-new-people" => "This voice server isn't taking new people right now.",
            "limited-now" =>
                "Only staff and calls between contacts work on this voice server right now. The rest comes back by itself.",
            "cant-protect" =>
                "Windows can't lock or unlock your key on this PC right now, so the plugin doesn't sign in. Restart the PC and try again.",
            "no-such-call" => "That call is over.",
            "offline" => "LPChat is offline. Go online first.",
            "wrong-address" =>
                "The voice server doesn't know itself under that address. Ask whoever runs it for a connection code.",
            "bad-connection-code" => "That isn't a whole connection code. Copy all of it, from lpchat1 to the end.",
            "only-at-home" => "That voice server is a test server. It only serves its own PC and home network.",
            "bad-character-name" =>
                "The voice server doesn't know names like yours. It only takes names as they are on the international game servers.",
            "replaced" => "This character is connected from somewhere else now, maybe from another PC.",
            "too-long-ago" => "That was too long ago.",
            "too-fast" => "You came and went very often. The voice server lets you in again in a few seconds.",
            "too-much" => "The voice server closed the connection, because far too much was sent.",
            "traffic-used-up" =>
                "This server has used up its traffic, so there is no music right now. When voice is back, start it again.",
            "voice-failed" or "bad-voice" => "The voice connection to the server could not be started.",
            "voice-full" => "The voice server is full right now. LPChat tries again by itself.",
            "microphone-failed" => "The microphone could not be opened. Check Windows microphone privacy settings.",
            "bad-hours" => "Those hours don't work. Each day needs a time to open and a time to close.",
            "bad-place" => "That address doesn't work.",
            "bad-tag" => "A tag has 2 to 20 letters, numbers or spaces, and there can be five.",
            "refused-word" => "There is a word in it that can't be used here.",
            "no-links" => "Links can't be used here.",
            "texts-off" => "Bios and your own interests are switched off right now. Try again later.",
            "texts-stopped" => "LPChat staff don't take a bio or your own interests from you any more.",
            "bad-bio" => "That bio is too long. Make it shorter.",
            "bad-code" => "That code can't be used. Try another one.",
            "code-taken" => "Somebody has that code already.",
            "code-too-often" => "The code was changed not long ago. Try again later.",
            "bad-discord" => "That is not a Discord invite. Paste one like discord.gg/abc123.",
            "own-discord" => "That's LPChat's own Discord. Use your venue's invite.",
            "name-refused" => "That name can't be used. It looks like LPChat's own.",
            "bad-picture" => "That picture can't be read. Use a PNG or JPG picture.",
            "picture-too-big" => "That picture is too big.",
            "flyer-limit" => "The flyer was changed too often. Try again later.",
            "flyer-stopped" => "LPChat staff don't take flyers from this venue any more.",
            "pictures-off" => "The server doesn't send pictures right now. Try again later.",
            "no-flyer" => "That flyer is gone.",
            "flyer-loads" => "You opened a lot of flyers. Try again later.",
            "bad-id" => "Use 2 to 15 letters, numbers, spaces or dashes.",
            "id-taken" => "Somebody has this ID already.",
            "id-refused" => "This ID can't be used. Try another one.",
            "id-too-often" => "You changed your ID too often. Try again later.",
            "id-stopped" => "LPChat staff don't take a custom ID from you any more.",
            "no-perks" => "The perks for this are over.",
            "pictures-stopped" => "LPChat staff don't take pictures from you any more.",
            "no-picture" => "That picture is gone.",
            "bad-twitch" => "That is not a Twitch name. Use letters, numbers and _.",
            "not-a-dj" => "Only DJs and owners of a venue can add their Twitch.",
            "owns-servers" => "You still own a venue or group. Give it to someone else or delete it first.",
            "delete-failed" => "The server can't delete it right now. Nothing is deleted. Try again later.",
            "no-such-tip" => "That number doesn't work. Check it on your Ko-fi receipt.",
            "perks-off" => "Not available on this server.",
            "input-device-missing" => "The chosen microphone isn't connected.",
            "microphone-stopped" =>
                "Your microphone stopped working, so it's off now. Turn it on again, or choose another one.",
            "output-device-default" =>
                "The speakers you chose aren't there. You hear everything on the default ones until they're back.",
            "output-device-failed" => "The speakers could not be opened.",
            _ => $"Something went wrong ({code}).",
        };
}
