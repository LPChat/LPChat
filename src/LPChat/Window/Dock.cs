// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The voice bar at the bottom of every page: the microphone, the megaphone, who hears us, "Talk to", and the volumes.
/// Also drawn on its own as the small bar.
/// </summary>
internal sealed class Dock(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;

    private Slot? holding;
    private Slot? pressed; // where "Talk to" pointed when the mouse went down on the button
    private bool megaphoneHeld;
    private bool megaphonePressed; // and the mouse is still down, whatever has become of the button
    private long drawnAt;

    /// <summary>
    /// The place whose microphone is held open with the mouse, in Push to talk. Only counts while it is drawn: the game
    /// can hide plugin windows with the mouse still down.
    /// </summary>
    public Slot? Holding => Environment.TickCount64 - drawnAt < 250 ? holding : null;

    /// <summary>The megaphone is held with the mouse. Also only counts while it is drawn.</summary>
    public bool HoldingMegaphone => megaphoneHeld && Environment.TickCount64 - drawnAt < 250;

    /// <summary>
    /// The mouse went down on the megaphone and hasn't been let go since, also if that can't be used any more or is
    /// gone.
    /// </summary>
    public bool MouseStillDown => megaphonePressed && Environment.TickCount64 - drawnAt < 250;

    /// <summary>The list of volumes is open. Escape closes it.</summary>
    public bool VolumesOpen { get; private set; }

    public Func<VoiceStatus, CommunityView?> VenueOnScreen { get; set; } = _ => null;

    public void Begin()
    {
        (holding, megaphoneHeld, drawnAt, VolumesOpen) = (null, false, Environment.TickCount64, false);
        megaphonePressed &= ImGui.IsMouseDown(ImGuiMouseButton.Left);
    }

    private bool Deaf => shared.Deaf;

    public static string Channel(VoiceStatus status) => Shared.Channel(status);

    /// <summary>The venue or group whose channel we are in.</summary>
    public static CommunityView? Venue(VoiceStatus status) =>
        status.Channel.Where is Destination.Channel at
            ? status.Communities.List.FirstOrDefault(v => v.Id == at.CommunityId)
            : null;

    /// <summary>The name of the channel, and that of its venue or group.</summary>
    private static string ChannelAndCommunity(VoiceStatus status) =>
        Venue(status) is { } community ? $"{Channel(status)}, {community.Name}" : Channel(status);

    private List<(Slot Slot, string Name)> Places(VoiceStatus status) => shared.Places(status);

    // ---- the words ----

    /// <summary>The name of what "Talk to" points at: a place, or whom we call.</summary>
    public static string Target(VoiceStatus status) => PlaceName(status, status.To);

    private static string PlaceName(VoiceStatus status, Slot place) =>
        place switch
        {
            Slot.Party => "Party",
            Slot.Call => Who.Name(status.Calls.Current?.Name ?? ""),
            Slot.Channel => Channel(status),
            _ => "Nearby",
        };

    private const string Off = "Your mic is off";
    private const string StillOff = "Your mic is still off";
    private const string Nobody = "Nobody hears you";

    /// <summary>
    /// "Talk to" has just moved by itself to a place that we are in, and our mic is still off. Not if that place is
    /// paused or staff keep us quiet there: then this is what the player has to read.
    /// </summary>
    public static bool Moved(VoiceStatus status) =>
        status is { Moved: true, Talk: null, Hold: null, Stage: not { Unheard: true } }
        && status[status.To].Where != null
        && !TargetPaused(status)
        && !(status.To == Slot.Channel && Texts.ByStaff(status) != "");

    private static bool TargetPaused(VoiceStatus status) =>
        status.To == Slot.Nearby && status.Pause != NearbyPause.None;

    /// <summary>
    /// Who hears us, or why nobody does, and what to do about it. After "Talk to" moved by itself it says for a few
    /// seconds where that points now, and that the mic is off. Room: how wide it may be, in one line or two. The name
    /// of the place is never cut off.
    /// </summary>
    public (string Head, string More) Words(VoiceStatus status, float room = float.MaxValue, bool twoLines = true)
    {
        var (head, more) = CurrentWords(status, room);
        if (SaysItIsOver(status))
            return ("You can talk again", more);
        if (!Moved(status) || status.MicTest || Deaf || shared.Lost)
            return (head, more);
        var (place, sentence, micOff) = (
            Target(status),
            $"Now talking to: {Target(status)}",
            head is Off or StillOff ? head + "." : ""
        );
        if (micOff != "")
            more = $"{micOff} {more}";
        return Theme.Wide(sentence, bold: true) <= room ? (sentence, more)
            : twoLines ? ("Now talking to:", micOff == "" ? place : $"{place}. {micOff}")
            : ($"Now: {place}", more);
    }

    private (string Head, string More) CurrentWords(VoiceStatus status, float width)
    {
        static string Hear(int n) => n == 1 ? "1 person hears you" : $"{n} people hear you";
        var target = status.To;
        if (status.Hold is { } hold)
            return (Texts.Hold(hold, "").Title, "Your mic is off. The reason is at the top of the page.");
        if (shared.Lost)
            return ("Not connected", "Trying again. You don't have to do anything.");
        if (target == Slot.Channel && TimedOut(status, width) is { } timedOut)
            return timedOut;
        // from the status, as the button has it: our list of venues can be behind
        if (target == Slot.Channel && (status.StaffMuted || status.StaffDeafened))
            return status.StaffDeafened
                ? (
                    "Staff deafened you here",
                    $"You can't hear voices or talk in {Channel(status)}. {MusicGoesOn(status)}Nearby, party and calls still work."
                )
                : (
                    "Staff muted you here",
                    $"Nobody in {Channel(status)} hears you. Nearby, party and calls still work."
                );
        if (status.Stage is { Announcing: true } stage && status.Talk == Slot.Channel)
            return !stage.OnAir ? ("One moment...", "Nobody hears you yet.")
                : stage.AnnouncedTo != ""
                    ? (
                        "You're announcing",
                        $"Everyone in {stage.AnnouncedTo} hears you, and nobody else. Let go to stop."
                    )
                : (
                    "You're announcing",
                    $"Everyone at {Venue(status)?.Name ?? Channel(status)} hears you. Let go to stop."
                );
        if (Deaf)
            return ("You're deafened", $"You can't hear anyone. {MusicGoesOn(status)}Your mic is off too.");
        if (status.Stage is { Unheard: true })
            return (Nobody, "Let go of the megaphone first.");
        if (status.MicTest)
            return ("You're testing your mic", "Nobody else hears you.");
        if (TargetPaused(status))
            return (Nobody, Texts.Paused(status.Pause)); // there is nothing else to talk to then
        if (status[target].Traffic.Off)
            return (Nobody, "There is no voice on this server right now.");
        if (status.Talk is { } talkingTo)
        {
            var room = status[talkingTo];
            if (talkingTo == Slot.Party && status.PartyInfo.EchoTest)
                return (
                    room.Audience == 0 ? Nobody : "Only an echo hears you",
                    "Your party doesn't, until you stop the echo test."
                );
            if (talkingTo != Slot.Call && room.Line != VoiceLine.Open)
                return (Nobody, WaitsFor(room));
            var deafened =
                room.Deafened == 0 ? ""
                : room.Deafened == 1 ? " 1 is deafened."
                : $" {room.Deafened} are deafened.";
            var isChannel = talkingTo == Slot.Channel;
            var here =
                !isChannel ? "Players near you."
                : voice.ByDistance ? $"Near you in {ChannelAndCommunity(status)}."
                : $"{ChannelAndCommunity(status)}.";
            if (room.Audience == 0)
                return (
                    Nobody,
                    talkingTo switch
                    {
                        Slot.Call => deafened != ""
                            ? $"{Who.Name(status.Calls.Current?.Name ?? "")} is deafened right now."
                            : "They hear you once they are connected.",
                        Slot.Party => PartyVoice(status.PartyInfo, deafened).Nobody,
                        _ => deafened != "" ? here + deafened
                        : !isChannel ? "Nobody with LPChat is near enough."
                        : voice.ByDistance ? $"You're not near anyone in {Channel(status)}."
                        : "Nobody else is here.",
                    }
                );
            return talkingTo switch
            {
                Slot.Call => ($"{Who.Name(status.Calls.Current?.Name ?? "")} hears you", "Nobody else does."),
                Slot.Party => (Hear(room.Audience), PartyVoice(status.PartyInfo, deafened).Heard),
                _ => (Hear(room.Audience), isChannel ? here : here + deafened),
            };
        }
        if (shared.Actions.Missed(status) is { } missed)
            return (Nobody, missed);
        if (target == Slot.Call && status.Calls.Current is { Phase: CallPhase.Calling } call)
            return (
                $"Calling {Who.Name(call.Name)}...",
                status.Calls.WontRing ? Texts.WontRing : "They hear you once they answer."
            );
        if (status[target].Where == null)
            return (Nobody, target == Slot.Nearby ? "Join nearby voice first." : "You aren't in voice there.");
        if (status[target].State != VoiceState.Connected)
            return (Nobody, WaitsFor(status[target]));
        var keyCode = settings.OneKey
            ? settings.PttKey
            : target switch
            {
                Slot.Channel => settings.ChannelPttKey ?? 0,
                Slot.Party => settings.PartyPttKey,
                Slot.Call => settings.CallPttKey,
                _ => settings.KeyMoved ? 0 : settings.PttKey,
            };
        if (status.StillOff && settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn)
            return (StillOff, "You changed places. Click it to talk.");
        var (keyName, noKey) = (TalkKey.Name(keyCode), keyCode == 0);
        return (
            Off,
            settings.Mode switch
            {
                TransmitMode.PushToTalk => noKey
                    ? "Hold the mic button to talk."
                    : $"Hold {keyName}, or hold the mic button, to talk.",
                TransmitMode.AlwaysOff => "It is set to always off in Settings.",
                _ => noKey ? "Click the mic to talk." : $"Press {keyName}, or click the mic, to talk.",
            }
        );
    }

    /// <summary>Some plays in the venue we are in, whether we hear it or have muted it.</summary>
    private static bool MusicPlays(VoiceStatus status) =>
        status.Stage is { Dj: not null, At: not AtVenue.Away } or { Playing: true };

    /// <summary>For whoever is deafened: that the music isn't, if some plays that they hear. Otherwise "".</summary>
    private string MusicGoesOn(VoiceStatus status) =>
        MusicPlays(status)
        && settings is { MusicMuted: false, MusicVolume: > 0 }
        && (!status.StaffDeafened || voice.Features >= ServerFeatures.MusicForDeaf)
            ? "Music keeps playing. "
            : "";

    private static string WaitsFor(RoomStatus room) => Texts.State(room) is { Length: > 0 } why ? why : "Connecting...";

    /// <summary>
    /// Staff have muted us for a while: where, and how much of that is left. With too little room for both in the first
    /// line the name is in the second, and the time stays. Null: their mute has no end, or they have deafened us too.
    /// </summary>
    private (string Head, string More)? TimedOut(VoiceStatus status, float width)
    {
        if (status.StaffDeafened || TimedMute.Left(voice, status.MutedUntil) is not { Length: > 0 } left)
            return null;
        const string Others = "Nearby, party and calls still work.";
        var venue = VenueName(status);
        var whole = Texts.TimedOut(venue, left);
        bool Fits(string text) => Theme.Wide(text, bold: true) <= width;
        if (Fits(whole))
            return (whole, $"Nobody there hears you. {Others}");
        string[] shorter = [$"You're timed out. {left} left.", $"Timed out. {left} left."];
        if (shorter.FirstOrDefault(Fits) is { } head)
            return (head, $"Nobody in {venue} hears you. {Others}");
        string[] times = [$"{left} left.", left];
        return (times.FirstOrDefault(Fits) ?? TimedMute.InHours(voice, status.MutedUntil), $"{whole} {Others}");
    }

    private static string VenueName(VoiceStatus status) => Venue(status)?.Name ?? Channel(status);

    /// <summary>
    /// For a few seconds after such a mute has run out the small bar says that, because no notice shows there.
    /// </summary>
    private bool SaysItIsOver(VoiceStatus status) =>
        settings.SmallBar && status is { MuteOver: > 0, Talk: null, Hold: null } && !Deaf && !shared.Lost;

    /// <summary>
    /// Who hears us in party voice, and why nobody does. A party of friends and new people has two voices that don't
    /// hear each other. Deafened: how many of those in ours are, in words.
    /// </summary>
    private static (string Heard, string Nobody) PartyVoice(PartyStatus party, string deafened) =>
        party switch
        {
            { InNew: true } => (
                "The new party. Friends who stayed behind don't.",
                deafened != "" ? "The new party." + deafened : "Nobody else is in the new party voice."
            ),
            { Mixed: true } => (
                "Only your friends." + deafened,
                deafened != "" ? "Your friends." + deafened : "None of your friends are in party voice."
            ),
            _ => (
                "Your party." + deafened,
                deafened != "" ? "Your party." + deafened : "Nobody else in your party is in voice."
            ),
        };

    // ---- the buttons ----

    /// <param name="dotBelow">A dot is drawn at its lower right.</param>
    private void Mic(VoiceStatus status, float size, bool dotBelow = false)
    {
        var (slot, room) = (status.To, status[status.To]);
        var able =
            room.State == VoiceState.Connected
            && !room.Traffic.Off
            && settings.Mode != TransmitMode.AlwaysOff
            && !status.MicTest;
        var holdToTalk = settings.Mode == TransmitMode.PushToTalk;
        var clicked = Theme.Hit("mic", new(Theme.Px(size)), able);
        if (able && holdToTalk && ImGui.IsItemActivated() && Deaf)
            shared.Actions.Deafen(); // talking also undeafens
        if (ImGui.IsItemActivated())
            pressed = slot;
        if (able && holdToTalk && ImGui.IsItemActive() && pressed == slot)
            holding = slot; // if "Talk to" moves meanwhile, it has to be pressed again
        if (clicked && !holdToTalk)
            shared.Actions.Mic();
        var announcing = status.Stage is { Announcing: true } && status.Talk == Slot.Channel;
        var staff = slot == Slot.Channel ? Texts.MicByStaff(status, TimedMute.Left(voice, status.MutedUntil)) : "";
        if (able && staff != "")
            Theme.Tip(staff);
        else if (holding != slot)
            Theme.Tip(
                !able
                    ? status.MicTest
                        ? "Stop the microphone test first."
                        : settings.Mode == TransmitMode.AlwaysOff
                            ? "Your mic is set to always off. You can change that in Settings."
                            : Words(status).More
                    : room.MicOn
                        ? holdToTalk
                            ? ""
                            : "Turn mic off"
                        : holdToTalk
                            ? "Hold to talk"
                            : "Turn mic on"
            );
        var (at, draw) = (ImGui.GetItemRectMin(), ImGui.GetWindowDrawList());
        var (back, ink) =
            announcing ? (Theme.OrangeOn, Theme.OnOrange)
            : room.MicOn ? (Theme.Voice(slot), Theme.OnVoice(slot))
            : (ImGui.IsItemHovered() && able ? Theme.Up3 : Theme.Up2, Theme.Off);
        if (!able)
            ink.W = 0.45f;
        Theme.Disc(at + new Vector2(Theme.Px(size) / 2f), Theme.Px(size) / 2f, back);
        if (announcing || room.MicOn)
        {
            var aside = 0.37f * Theme.Px(size);
            new Talking(slot, announcing).Shape(
                at + new Vector2(Theme.Px(size) / 2f) + new Vector2(aside, dotBelow ? -aside : aside),
                18
            );
        }
        var (corner, unit) = (at + new Vector2((Theme.Px(size) - Theme.Px(26)) / 2), Theme.Px(26) / 24);
        if (staff == "")
        {
            Icons.Draw(draw, room.MicOn || announcing ? Icon.Mic : Icon.MicOff, corner, Theme.Px(26), ink);
            return;
        }
        // Grey with a red slash, as over our head: staff did that, not the player.
        var (from, to) = (corner + new Vector2(4, 3) * unit, corner + new Vector2(20, 21) * unit);
        Icons.Draw(draw, Icon.Mic, corner, Theme.Px(26), Theme.Dim with { W = ink.W });
        draw.AddLine(from, to, Theme.U32(back), 5 * unit);
        draw.AddLine(from, to, Theme.U32(Theme.Red with { W = ink.W }), MathF.Max(1, 2 * unit));
    }

    /// <summary>
    /// The button to announce, which has to be held. For staff, in the venue they are in or look at; a group has none.
    /// Measure: only says whether it is there.
    /// </summary>
    private bool Megaphone(VoiceStatus status, bool measure = false)
    {
        var here = Venue(status);
        var community = here ?? (status.Channel.Where != null ? null : VenueOnScreen(status));
        if (community is not { Me.MayAnnounce: true })
            return false;
        if (community.IsGroup)
            return false;
        if (measure)
            return true;
        var (aim, to) = voice.Stage.Aim(community);
        var why =
            here == null || status.Stage is not { } stage || status.Channel.State != VoiceState.Connected
                ? "Enter a channel to announce."
            : Texts.ByStaff(status) is { Length: > 0 } staff ? staff
            : aim == AnnounceAim.Gone ? Texts.StageNote("announcer-nowhere")
            : aim == AnnounceAim.TooOld ? Texts.StageNote("announcer-all-only")
            : stage.Announcer is { } other ? $"{Who.Name(other)} is announcing."
            : Deaf ? "Undeafen first to announce."
            : settings.Mode == TransmitMode.AlwaysOff
                ? "Your mic is set to always off. Change that in Settings to announce."
            : status.MicTest ? "Stop the microphone test first."
            : status.Channel.Traffic.Off ? "There is no voice on this server right now."
            : "";
        var size = new Vector2(Theme.Px(42));
        Theme.Hit("megaphone", size, why == "");
        megaphoneHeld = why == "" && ImGui.IsItemActive();
        megaphonePressed |= megaphoneHeld;
        var key = settings.AnnounceKey == 0 ? "" : $" this or {TalkKey.Name(settings.AnnounceKey)}";
        // while it is held, the words beside it say what matters
        if (!megaphoneHeld)
            Theme.Tip(why != "" ? why : $"Hold{key} to announce to {to?.Name ?? "the whole venue"}.");
        if (Theme.RightClicked() && CanAim(status))
            shared.OpenMenu(shared.Menus.AnnounceTo);
        var (middle, draw, announcing) = (
            ImGui.GetItemRectMin() + size / 2,
            ImGui.GetWindowDrawList(),
            status.Stage?.Announcing == true
        );
        var strength = why == "" ? 1 : 0.45f;
        if (announcing)
            Theme.Disc(middle, size.X / 2 + Theme.Px(4), Theme.OrangeOn with { W = 0.27f });
        Theme.Disc(
            middle,
            size.X / 2,
            announcing
                ? Theme.OrangeOn
                : Theme.Orange with
                {
                    W = (ImGui.IsItemHovered() && why == "" ? 0.23f : 0.12f) * strength,
                }
        );
        if (!announcing)
            draw.AddCircle(middle, size.X / 2, Theme.U32(Theme.Orange with { W = 0.53f * strength }), 40);
        Icons.Draw(
            draw,
            Icon.Mega,
            middle - new Vector2(Theme.Px(10)),
            Theme.Px(20),
            announcing ? Theme.OnOrange : Theme.Orange with { W = strength }
        );
        return true;
    }

    private const float ArrowSize = 18;

    /// <summary>
    /// There is somebody to choose between for the megaphone. Without <see cref="ServerFeatures.AnnounceToChannel"/>
    /// there is only the way back to the whole venue, if a channel was chosen before.
    /// </summary>
    private bool CanAim(VoiceStatus status) =>
        Venue(status) is { IsGroup: false, Me.MayAnnounce: true } venue
        && status.Channel.State == VoiceState.Connected
        && (
            voice.Stage.Aim(venue).Aim != AnnounceAim.Venue
            || (venue.Channels.Count > 1 && voice.Features >= ServerFeatures.AnnounceToChannel)
        );

    /// <summary>The room that the megaphone takes with its arrow.</summary>
    private float MegaphoneWide(VoiceStatus status) => Theme.Px(42) + (CanAim(status) ? Theme.Px(ArrowSize) : 0);

    /// <summary>
    /// The arrow right beside the megaphone, for choosing whom it is for. Orange: not the whole venue. In colorblind
    /// mode a dot says that too.
    /// </summary>
    private void Arrow(VoiceStatus status)
    {
        if (!CanAim(status))
            return;
        var size = new Vector2(Theme.Px(ArrowSize), Theme.Px(42));
        if (Theme.Hit("announce-to", size))
            shared.OpenMenu(shared.Menus.AnnounceTo);
        var (aim, to) = voice.Stage.Aim(Venue(status)!);
        Theme.Tip(aim == AnnounceAim.Gone ? "Choose who hears you" : $"Announce to: {to?.Name ?? "Whole venue"}");
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Go,
            ImGui.GetItemRectMin() + (size - new Vector2(Theme.Px(14))) / 2,
            Theme.Px(14),
            aim != AnnounceAim.Venue ? Theme.Orange
                : ImGui.IsItemHovered() ? Theme.Text
                : Theme.Dim,
            turn: MathF.PI / 2
        );
        if (aim != AnnounceAim.Venue && Theme.Shapes)
            Theme.Disc(ImGui.GetItemRectMin() + new Vector2(size.X / 2, Theme.Px(33)), Theme.Px(2.5f), Theme.Orange);
    }

    private bool HangUp(VoiceStatus status, bool words, bool round = false, bool measure = false)
    {
        if (status.Calls.Current is not { Phase: not CallPhase.Ringing } call)
            return false;
        if (measure)
            return true;
        var text = call.Phase == CallPhase.On ? "Hang up" : "Cancel";
        if (Theme.Button("hang-up", words ? text : "", Kind.End, Icon.Phone, tip: words ? "" : text, round: round))
            voice.Calls.Stop();
        return true;
    }

    /// <summary>
    /// The note mutes the music for us alone, as the key for that does. Only there while some plays, also while it is
    /// muted. Measure: only says whether it is there.
    /// </summary>
    private bool MusicNote(VoiceStatus status, bool measure = false)
    {
        if (!MusicPlays(status) || !MusicVolume.CanMute(status))
            return false;
        if (measure)
            return true;
        var muted = settings.MusicMuted;
        if (
            Theme.Button(
                "music-note",
                "",
                muted ? Kind.Bad : Kind.Plain,
                muted ? Icon.MusicOff : Icon.Music,
                tip: muted ? "Hear the music again" : "Mute music for you"
            )
        )
            shared.Actions.MuteMusic();
        return true;
    }

    private void Volumes(VoiceStatus status)
    {
        if (Theme.Button("volumes", "", icon: Icon.Mix, tip: "Volumes"))
            ImGui.OpenPopup("volume-list");
        var edge = Theme.Narrow
            ? ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - Theme.Px(8)
            : ImGui.GetItemRectMax().X;
        ImGui.SetNextWindowPos(new(edge, ImGui.GetItemRectMin().Y - Theme.Px(10)), ImGuiCond.Always, Vector2.One);
        ImGui.SetNextWindowSize(
            new(MathF.Min(Theme.Px(Theme.Narrow ? 290 : 320), ImGui.GetWindowWidth() - Theme.Px(16)), 0)
        );
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(16), Theme.Px(10)));
        var open = ImGui.BeginPopup("volume-list");
        ImGui.PopStyleVar();
        VolumesOpen = open;
        if (!open)
            return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            ImGui.CloseCurrentPopup();

        void Row(string name, float value, float most, Action<float> set) => Line(name, wide =>
            {
                if (Theme.Slider("volume " + name, ref value, 0, most, Theme.Percent(value), wide, out var done, 52))
                    set(value);
                if (done)
                    shared.Save();
            });

        void Line(string name, Action<float> draw)
        {
            // In a narrow window the name stands above its slider.
            var (at, full, above) = (ImGui.GetCursorScreenPos(), Theme.Room, Theme.Narrow);
            Theme.Put(new(at.X, at.Y + (above ? 0 : (Theme.Px(38) - Theme.High(Size.Normal)) / 2)), name, Theme.Text);
            ImGui.SetCursorScreenPos(
                above ? new(at.X, at.Y + Theme.High(Size.Normal)) : new(at.X + Theme.Px(94), at.Y)
            );
            draw(full - (above ? 0 : Theme.Px(94)));
            ImGui.SetCursorScreenPos(new(at.X, at.Y + (above ? Theme.High(Size.Normal) + Theme.Px(38) : Theme.Px(42))));
        }

        Row("Everything", settings.MasterVolume, 2, v => settings.MasterVolume = v);
        Row("Nearby", settings.AreaVolume, 1, v => settings.AreaVolume = v);
        if (status.Channel.Where != null)
            Row("Channel", settings.ChannelVolume ?? settings.AreaVolume, 1, v => settings.ChannelVolume = v);
        Row("Party", settings.PartyVolume, 1, v => settings.PartyVolume = v);
        if (status.Channel.Where != null)
            Line("Music", wide => MusicVolume.Draw(shared, "volume Music", wide, 52));
        if (voice.Calls.On)
            Theme.Hint("In a call, everything else plays at 40% until you hang up.");
        ImGui.EndPopup();
    }

    // ---- at the bottom of the window ----

    public float High(VoiceStatus status) =>
        LineHigh + (Arrange(status, Places(status)).Below ? Theme.Px(7) + Theme.Tall(33, 1) : 0);

    /// <summary>
    /// Too little room for two lines of words and the places to talk to beside them: the words get one line, the rest
    /// of them shows when the mouse is there, and the places have a line of their own.
    /// </summary>
    private static bool OneLine => Theme.Width <= 760;

    /// <summary>The height of the line with the microphone.</summary>
    private static float LineHigh =>
        Theme.Narrow ? Theme.Px(60)
        : OneLine ? Theme.Px(74)
        : Theme.Tall(74, 1, 2);

    private float DeafWide(bool brief) =>
        brief ? Theme.Px(38) : Theme.ButtonWide(Deaf ? "Undeafen" : "Deafen", Icon.Ear);

    private static float HangWide(VoiceStatus status, bool brief) =>
        brief
            ? Theme.Px(38)
            : Theme.ButtonWide(status.Calls.Current!.Phase == CallPhase.On ? "Hang up" : "Cancel", Icon.Phone);

    /// <summary>The choices to talk to, and behind them the door that leads out of all of them.</summary>
    private static float PlacesWide(string[] names) =>
        Theme.SegWide(names) + names.Length * Theme.ShapeWide + Theme.Px(DoorGap + DoorWide);

    private const float DoorGap = 4;
    private const float DoorWide = 34;

    /// <summary>
    /// What fits into this window beside the words about who hears us, which have to stay readable. First the buttons
    /// lose their words (Brief), then the name of the channel is cut (Names), and at last "Talk to" gets a line of its
    /// own (Below), as it always does where the words have only one. How long a call has been is never cut.
    /// </summary>
    private (bool Brief, bool Below, string[] Names) Arrange(VoiceStatus status, List<(Slot Slot, string Name)> places)
    {
        if (Theme.Narrow)
            return (true, places.Count > 1, [.. places.Select(p => p.Name)]);
        var (gap, least, hasChoice) = (Theme.Px(12), Theme.Txt(140), places.Count > 1);
        var hasCall = HangUp(status, false, measure: true);
        var available =
            Theme.Px(Theme.Width)
            - 2 * Theme.Px(14)
            - Theme.Px(52)
            - gap
            - (Megaphone(status, measure: true) ? MegaphoneWide(status) + gap : 0)
            - Theme.Px(6 + 38)
            - (MusicNote(status, measure: true) ? Theme.Px(6 + 38) : 0)
            - gap;
        float Left(bool brief) => available - DeafWide(brief) - (hasCall ? HangWide(status, brief) + Theme.Px(6) : 0);
        for (var longest = 130; hasChoice && !OneLine && longest >= 60; longest -= 10)
        {
            string[] names =
            [
                .. places.Select(p => p.Slot == Slot.Channel ? Theme.Cut(p.Name, Theme.Txt(longest)) : p.Name),
            ];
            var beside = PlacesWide(names) + gap;
            if (Left(false) - beside >= least)
                return (false, false, names);
            if (Left(true) - beside >= least)
                return (true, false, names);
        }
        return (Left(false) < least, hasChoice, [.. places.Select(p => p.Name)]);
    }

    public void Draw(VoiceStatus status, Vector2 at, Vector2 size)
    {
        var (narrow, oneLine, gap, side, high) = (
            Theme.Narrow,
            OneLine,
            Theme.Px(Theme.Narrow ? 8 : 12),
            Theme.Px(Theme.Narrow ? 10 : 14),
            LineHigh
        );
        var (left, right) = (at.X + side, at.X + size.X - side);
        void Go(float x, float h) => ImGui.SetCursorScreenPos(new(x, at.Y + (high - Theme.Px(h)) / 2));
        Go(left, narrow ? 42 : 52);
        Mic(status, narrow ? 42 : 52);
        if (Theme.RightClicked())
            shared.OpenMenu(shared.Menus.Mic);
        left += Theme.Px(narrow ? 42 : 52) + gap;
        if (Megaphone(status, measure: true))
        {
            Go(left, 42);
            Megaphone(status);
            Go(left + Theme.Px(42), 42);
            Arrow(status);
            left += MegaphoneWide(status) + gap;
        }
        // From the right: hang up, deafen, the note, volumes, "Talk to".
        var places = Places(status);
        var (brief, below, names) = Arrange(status, places);
        if (HangUp(status, false, measure: true))
        {
            right -= HangWide(status, brief);
            Go(right, 38);
            HangUp(status, !brief);
            right -= Theme.Px(6);
        }
        right -= DeafWide(brief);
        Go(right, 38);
        if (
            Theme.Button(
                "deafen",
                brief ? ""
                    : Deaf ? "Undeafen"
                    : "Deafen",
                Deaf ? Kind.Bad : Kind.Plain,
                Deaf ? Icon.EarOff : Icon.Ear,
                tip: Deaf
                    ? status.Waits != null
                        ? "Hear everyone again. Your mic comes back on too."
                        : "Hear everyone again. Your mic stays off."
                    : "Stop hearing everyone, but not the music. Also turns off your mic."
            )
        )
            shared.Actions.Deafen();
        if (Theme.RightClicked())
            shared.OpenMenu(shared.Menus.Speakers);
        if (MusicNote(status, measure: true))
        {
            right -= Theme.Px(6 + 38);
            Go(right, 38);
            MusicNote(status);
        }
        right -= Theme.Px(6 + 38);
        Go(right, 38);
        Volumes(status);
        if (Theme.RightClicked())
            shared.OpenMenu(shared.Menus.Speakers);
        right -= gap;
        if (places.Count > 1)
        {
            var (chosen, channel) = (
                places.FindIndex(p => p.Slot == status.To),
                places.FindIndex(p => p.Slot == Slot.Channel)
            );
            // In a line of its own every bit counts for the names, and the door has room around it already.
            var doorGap = Theme.Px(below ? 0 : DoorGap);
            var wide = below ? size.X - 2 * side + Theme.Px(6) : PlacesWide(names);
            if (!below)
                right -= wide;
            wide -= doorGap + Theme.Px(DoorWide);
            var tallest = Theme.High(Size.Normal) + Theme.Px(below ? 14 : 16);
            var corner = below
                ? new Vector2(at.X + side, at.Y + high - Theme.Px(1))
                : new(right, at.Y + (high - tallest) / 2);
            ImGui.SetCursorScreenPos(corner);
            if (
                Theme.Seg(
                    "to",
                    names,
                    chosen,
                    wide,
                    stretch: below,
                    give: channel,
                    full: [.. places.Select(p => p.Name)],
                    places: [.. places.Select(p => p.Slot)],
                    lit: places.FindIndex(p => IsLit(p.Slot))
                )
                is >= 0
                    and var i
            )
                voice.TalkTo(places[i].Slot);
            if (Theme.SegMenu is >= 0 and var asked)
                OpenPlace(places[asked].Slot);
            ImGui.SetCursorScreenPos(corner + new Vector2(wide + doorGap, (tallest - Theme.Px(38)) / 2));
            if (Theme.Ico("all-voice", Icon.Leave, Theme.Text, "Leave all voice", DoorWide, 38, over: Theme.Red))
                voice.LeaveAll();
            if (!below)
            {
                right -= gap;
                // with a call there is more to choose from, and the words need the room
                if (places[^1].Slot != Slot.Call && right - left > Theme.Px(330))
                {
                    right -= Theme.Wide("Talk to", Size.Small);
                    Theme.Put(new(right, at.Y + (high - Theme.High(Size.Small)) / 2), "Talk to", Theme.Dim, Size.Small);
                    right -= gap;
                }
            }
        }
        var room = right - left;
        if (room < Theme.Px(30))
            return; // no letter would fit
        var by = shared.Announced.OnPage ? null : shared.Announced.By;
        // the second line is for that then, so the first one has to be a whole sentence
        var (head, more) = Words(status, room, twoLines: !oneLine && by == null);
        if (Aloud(by, head, more, new(left, at.Y), room, high, oneLine))
            return;
        var twoLines =
            !oneLine
            && Theme.WrappedHigh(more, Size.Small, room) is var moreHigh
            && moreHigh <= 2 * Theme.High(Size.Small);
        var tall =
            Theme.High(Size.Normal)
            + (
                oneLine ? 0
                : twoLines ? Theme.WrappedHigh(more, Size.Small, room)
                : Theme.High(Size.Small)
            );
        var spot = new Vector2(left, at.Y + (high - tall) / 2);
        var cut = Theme.PutCut(spot, room, head, Theme.Text, bold: true);
        if (!oneLine)
        {
            spot.Y += Theme.High(Size.Normal);
            if (twoLines)
            {
                ImGui.SetCursorScreenPos(spot);
                Theme.Words(more, Theme.Dim, Size.Small, room);
            }
            else
                cut |= Theme.PutCut(spot, room, more, Theme.Dim, Size.Small);
        }
        if (cut || oneLine)
            Theme.TipHere(new(left, at.Y), new(room, high), $"{head}\n{more}");
    }

    /// <summary>
    /// While somebody announces, the second line says who, unless the page does. In a bar with one line there is a
    /// second one for that, and it says to whom we announce ourselves. False: nobody does, or it is said already.
    /// </summary>
    private bool Aloud(string? by, string head, string more, Vector2 at, float room, float high, bool oneLine)
    {
        var to = oneLine ? shared.Announced.ToWhom : "";
        if (by == null && to == "")
            return false;
        var spot = at + new Vector2(0, (high - Theme.High(Size.Normal) - Theme.High(Size.Small)) / 2);
        Theme.PutCut(spot, room, head, Theme.Text, bold: true);
        Theme.TipHere(at, new(room, spot.Y - at.Y + Theme.High(Size.Normal)), $"{head}\n{more}");
        spot.Y += Theme.High(Size.Normal);
        if (by != null)
            shared.Announced.Line(by, spot, room, Size.Small);
        else if (Theme.PutCut(spot, room, to, Theme.Dim, Size.Small))
            Theme.TipHere(spot, new(room, Theme.High(Size.Small)), $"{head}\n{more}");
        return true;
    }

    // ---- a right click on a place to talk to ----

    private static readonly string[] placeMenus = [.. Enum.GetNames<Slot>().Select(name => "place " + name)];

    private void OpenPlace(Slot place) => shared.OpenMenu(m => shared.Menus.Place(m, place), placeMenus[(int)place]);

    /// <summary>The menu of this place is open, so everybody sees which one it is about.</summary>
    private bool IsLit(Slot place) => shared.Menu.Shown && shared.Menu.From == placeMenus[(int)place];

    // ---- alone ----

    private const float PlaceSize = 32;

    /// <summary>The width of "Talk to" in the small bar: an icon for each place, if there is more than one.</summary>
    private static float SmallPlacesWide(List<(Slot Slot, string Name)> places) =>
        places.Count > 1 ? Theme.Px(places.Count * PlaceSize + 4 + 8) : 0;

    /// <summary>
    /// How wide the small bar is. The words keep their room when there is a place to choose or a call, and get all of
    /// what the player has added to it.
    /// </summary>
    public float SmallWide(VoiceStatus status) =>
        Theme.Px((shared.Incoming == null && status.Calls.Current == null ? 334 : 364) + CloseSize + 4)
        + (shared.Incoming == null ? SmallPlacesWide(Places(status)) : 0)
        + (shared.Incoming == null && Megaphone(status, measure: true) ? MegaphoneWide(status) - Theme.Px(42) : 0)
        + MathF.Round(Theme.Px(230) * MathF.Max(0, Theme.Letters - 1)) // grows with the size of the letters
        + Theme.Px(Extra);

    public static float SmallHigh => Theme.Tall(56, 1, 1);

    private const float CloseSize = 28;

    /// <summary>The small bar goes away, and voice goes on.</summary>
    public Action? Close { get; init; }

    /// <summary>"Talk to" in the small bar. True when a right click has opened the menu of a place.</summary>
    private bool TalkTo(VoiceStatus status, List<(Slot Slot, string Name)> places)
    {
        var opened = false;
        if (places.Count < 2)
            return opened;
        var (at, draw, box) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), new Vector2(Theme.Px(PlaceSize)));
        draw.AddRectFilled(
            at,
            at + new Vector2(Theme.Px(places.Count * PlaceSize + 4), Theme.Px(PlaceSize + 4)),
            Theme.U32(Theme.Up),
            Theme.Px(9)
        );
        for (var i = 0; i < places.Count; i++)
        {
            var (slot, name) = places[i];
            var corner = at + new Vector2(Theme.Px(2 + i * PlaceSize), Theme.Px(2));
            ImGui.SetCursorScreenPos(corner);
            if (Theme.Hit(placeIds[i], box))
                voice.TalkTo(slot);
            if (Theme.RightClicked())
            {
                OpenPlace(slot);
                opened = true;
            }
            var (chosen, hovered, lost) = (slot == status.To, ImGui.IsItemHovered(), shared.LostIn(slot));
            var lit = IsLit(slot);
            Theme.Tip(
                (chosen ? $"You talk to: {name}" : $"Talk to: {name}") + (lost ? "\nNo connection. Trying again." : "")
            );
            if (chosen || hovered || lit)
                draw.AddRectFilled(corner, corner + box, Theme.U32(chosen ? Theme.Up3 : Theme.Up2), Theme.Px(7));
            if (lit)
                draw.AddRect(
                    corner,
                    corner + box,
                    Theme.U32(Theme.Gold),
                    Theme.Px(7),
                    ImDrawFlags.None,
                    Theme.Px(1.5f)
                );
            Icons.Draw(
                draw,
                slot switch
                {
                    Slot.Party => Icon.Party,
                    Slot.Call => Icon.Phone,
                    Slot.Channel => Venue(status) is { IsGroup: true } ? Icon.Group : Icon.Venue,
                    _ => Icon.Near,
                },
                corner + new Vector2(Theme.Px((PlaceSize - 20) / 2)),
                Theme.Px(20),
                lost ? Theme.Dim with { W = 0.45f }
                    : chosen ? Theme.Gold
                    : hovered || lit ? Theme.Text
                    : Theme.Dim
            );
            if (lost && Theme.Shapes)
                draw.AddLine(
                    corner + new Vector2(Theme.Px(7)),
                    corner + box - new Vector2(Theme.Px(7)),
                    Theme.U32(Theme.Text),
                    Theme.Px(2)
                );
        }
        return opened;
    }

    private static readonly string[] placeIds = ["to-0", "to-1", "to-2", "to-3"];

    /// <summary>
    /// The second line of the small bar: who announces, or to whom we do. Otherwise where the microphone goes, and how
    /// the connection is there.
    /// </summary>
    private string SecondLine(VoiceStatus status, float room)
    {
        if (shared.Lost)
            return "Trying again...";
        if (shared.Announced.By is { } by)
            return shared.Announced.Fit(by, room, Size.Small);
        if (shared.Announced.ToWhom is { Length: > 0 } to)
            return to;
        var place = status.Talk ?? status.To;
        if (shared.LostIn(place))
            return $"{PlaceName(status, place)}: trying again...";
        if (SaysItIsOver(status) || (place == Slot.Channel && status is { StaffDeafened: false, MutedUntil: > 0 }))
            return VenueName(status); // such a mute counts in all of its channels
        if (place != Slot.Call)
            return PlaceName(status, place);
        if (status.Calls.Current?.Phase != CallPhase.On)
            return status.Calls.WontRing ? "Won't ring for them" : "Ringing...";
        return voice.Calls.Seconds is { } seconds ? $"Call · {Calls.Time(seconds)}" : "Call";
    }

    /// <summary>The small bar. True when the window should come back.</summary>
    public bool DrawSmall(VoiceStatus status)
    {
        var (open, menu, at, draw) = (false, false, ImGui.GetWindowPos(), ImGui.GetWindowDrawList());
        var size = new Vector2(ImGui.GetWindowWidth(), SmallHigh);
        Edges(at, size); // first, so that a press on them is for nothing else
        var ringing = shared.Incoming;
        if (ringing != null)
        {
            draw.PushClipRect(at, at + size); // the window keeps its outermost line for its own border
            draw.AddRect(at, at + size, Theme.U32(Theme.Gold), Theme.Px(28));
            draw.PopClipRect();
        }
        var x = at.X + Theme.Px(7);
        void Go(float high) => ImGui.SetCursorScreenPos(new(x, at.Y + (size.Y - Theme.Px(high)) / 2));
        var end = at.X + size.X - Theme.Px(RightOfAll + CloseSize + 4) - Theme.ButtonWide("Open");

        void TwoLines(string head, string more, float right, Vector4? ink = null, string? full = null)
        {
            // The bar is dragged by its words.
            Go(42);
            ImGui.InvisibleButton("drag", new(MathF.Max(1, right - x), Theme.Px(42)));
            if (ImGui.IsItemActive())
                ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
            var y = at.Y + (size.Y - Theme.High(Size.Normal) - Theme.High(Size.Small)) / 2;
            var cut =
                Theme.PutCut(new(x, y), right - x, head, Theme.Text, bold: true)
                | Theme.PutCut(new(x, y + Theme.High(Size.Normal)), right - x, more, ink ?? Theme.Dim, Size.Small);
            if (cut || (full ?? more) != more)
                Theme.Tip($"{head}\n{full ?? more}");
        }

        if (ringing is { } call)
        {
            Theme.Bubble(
                new(x + Theme.Px(21), at.Y + size.Y / 2),
                40,
                Who.Name(call.Name),
                Theme.Live,
                behind: Theme.Nav
            );
            x += Theme.Px(42 + 10);
            TwoLines(Who.Name(call.Name), "is calling you", end - 2 * Theme.Px(46));
            x = end - 2 * Theme.Px(46);
            Go(38);
            var seen = shared.Seen("small", call, ImGui.GetCursorScreenPos());
            // without a sound, only the button moves
            if (shared.Quietly)
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(shared.Shake(), 0));
            if (Theme.Button("call-answer", "", Kind.Yes, Icon.Phone, seen, "Answer", round: true))
                voice.Calls.Answer(call);
            x += Theme.Px(46);
            Go(38);
            if (Theme.Button("call-ignore", "", Kind.End, Icon.Phone, tip: "Ignore. They aren't told.", round: true))
                voice.Calls.Ignore(call);
        }
        else
        {
            Go(42);
            Mic(status, 42, dotBelow: true);
            var dot = new Vector2(x + Theme.Px(42) - Theme.Px(6), at.Y + size.Y / 2 + Theme.Px(15));
            Theme.CutOut(dot, Theme.Px(7), new(x + Theme.Px(42) / 2, at.Y + size.Y / 2), Theme.Px(42) / 2, Theme.Nav);
            Theme.Status(dot, Theme.Px(5), shared.Standing(status).Color);
            x += Theme.Px(42 + 10);
            if (Megaphone(status, measure: true))
            {
                Go(42);
                Megaphone(status);
                x += Theme.Px(42);
                Go(42);
                Arrow(status);
                x += MegaphoneWide(status) - Theme.Px(42) + Theme.Px(10);
            }
            var (right, places) = (end, Places(status));
            if (HangUp(status, false, measure: true))
                right -= Theme.Px(38 + 8);
            right -= SmallPlacesWide(places);
            var room = right - Theme.Px(8) - x;
            TwoLines(
                Words(status, room, twoLines: shared.Announced.By == null).Head,
                SecondLine(status, room),
                right - Theme.Px(8),
                shared.Announced.By == null ? null : Theme.Orange,
                full: SecondLine(status, float.MaxValue)
            );
            x = right;
            Go(PlaceSize + 4);
            menu = TalkTo(status, places);
            x += SmallPlacesWide(places);
            Go(38);
            HangUp(status, false, round: true);
        }
        x = end;
        Go(38);
        if (Theme.Button("open-window", "Open"))
        {
            open = true;
            shared.OpenNews();
        }
        if (shared.Waits.All is var news and > 0)
        {
            Theme.Tip(shared.NewsText);
            Theme.Number(
                new(ImGui.GetItemRectMax().X - Theme.Px(3), ImGui.GetItemRectMin().Y + Theme.Px(3)),
                Theme.UpTo9(news),
                (ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Theme.Nav)
            );
        }
        x = at.X + size.X - Theme.Px(RightOfAll + CloseSize);
        Go(38);
        if (Theme.Ico("close-small", Icon.X, Theme.Dim, "Close. Voice keeps running.", CloseSize, 38, 18))
            Close?.Invoke();
        if (!menu && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && ImGui.IsWindowHovered())
            shared.OpenMenu(shared.Menus.Top);
        return open;
    }

    // ---- bigger and smaller ----

    private const float RightOfAll = 16; // the room beside the last button
    private const string Upper = "resize-upper";
    private const string Lower = "resize-corner";
    private const string Edge = "resize-edge";

    /// <summary>What of the small bar is being dragged, and how all of it was when that began.</summary>
    private sealed record Sizing(string What, int Percent, int Extra, Vector2 At, Vector2 Size, Vector2 Mouse);

    private Sizing? sizing;

    private int Percent => Math.Clamp(settings.SmallBarSize, VoiceSettings.SmallestBar, VoiceSettings.BiggestBar);
    private int Extra => Math.Clamp(settings.SmallBarExtra, 0, VoiceSettings.MostExtra);

    /// <summary>
    /// Where the lower left corner of the small bar stays while the upper right one is dragged. Null at any other time:
    /// then it is the upper left one that stays.
    /// </summary>
    public Vector2? Foot =>
        sizing is { What: Upper } was && ImGui.IsMouseDown(ImGuiMouseButton.Left)
            ? was.At + new Vector2(0, was.Size.Y)
            : null;

    /// <summary>
    /// The right edge only makes the small bar wider, and each of the two right corners changes the size of all of it.
    /// They lie one below the other in the room beside the last button, so none of them covers anything to click.
    /// </summary>
    private void Edges(Vector2 at, Vector2 size)
    {
        var (wide, high, right) = (Theme.Px(RightOfAll), MathF.Round(size.Y / 3), at.X + size.X);
        var thin = MathF.Min(wide, MathF.Max(5, Theme.Px(8)));
        Pull(Upper, new(right - wide, at.Y), new(wide, high), ImGuiMouseCursor.ResizeNesw);
        Pull(Edge, new(right - thin, at.Y + high), new(thin, size.Y - 2 * high), ImGuiMouseCursor.ResizeEw);
        Pull(Lower, new(right - wide, at.Y + size.Y - high), new(wide, high), ImGuiMouseCursor.ResizeNwse);

        void Pull(string id, Vector2 corner, Vector2 box, ImGuiMouseCursor arrow)
        {
            ImGui.SetCursorScreenPos(corner);
            Theme.Hit(id, box);
            var held = ImGui.IsItemActive();
            if (held || ImGui.IsItemHovered())
                ImGui.SetMouseCursor(arrow);
            if (ImGui.IsItemActivated())
                sizing = new(id, Percent, Extra, at, size, ImGui.GetIO().MousePos);
            if (held && sizing is { } was && was.What == id)
                Follow(was);
            if (!ImGui.IsItemDeactivated())
                return;
            sizing = null;
            shared.Save();
        }
    }

    /// <summary>
    /// As wide or as big as the mouse asks for, within the limits and as far as the screen goes. On another monitor
    /// only the limits count.
    /// </summary>
    private void Follow(Sizing was)
    {
        var (by, screen, up) = (ImGui.GetIO().MousePos - was.Mouse, ImGui.GetMainViewport(), was.What == Upper);
        var (from, to) = (screen.Pos, screen.Pos + screen.Size);
        var room =
            Vector2.Clamp(was.At, from, to) == was.At
                ? new Vector2(to.X - was.At.X, up ? was.At.Y + was.Size.Y - from.Y : to.Y - was.At.Y)
                : new(float.MaxValue);
        if (was.What == Edge)
        {
            var widest = MathF.Floor(was.Extra + (room.X - was.Size.X - 1) / Theme.U);
            settings.SmallBarExtra = (int)
                MathF.Round(
                    Math.Clamp(was.Extra + by.X / Theme.U, 0, Math.Clamp(widest, was.Extra, VoiceSettings.MostExtra))
                );
            return;
        }
        // The size at which the corner is as near to the mouse as it can be. A few pixels stay free at the end of the
        // screen, because each part of the bar is rounded for itself.
        var pulled = was.Size + (up ? by with { Y = -by.Y } : by);
        var times = Vector2.Dot(was.Size, pulled) / was.Size.LengthSquared();
        var fits = MathF.Floor(was.Percent * MathF.Min((room.X - 4) / was.Size.X, (room.Y - 4) / was.Size.Y));
        settings.SmallBarSize = (int)
            MathF.Round(
                Math.Clamp(
                    was.Percent * times,
                    VoiceSettings.SmallestBar,
                    Math.Clamp(fits, was.Percent, VoiceSettings.BiggestBar)
                )
            );
        Theme.Resize();
    }
}

/// <summary>Somebody is calling: one line with their bubble, Answer and Ignore, the same wherever it shows.</summary>
internal static class IncomingLine
{
    public static float High => Theme.Tall(58, 1, 1);

    public static void Draw(Shared shared, string place, Vector2 at, float width, Vector4 behind)
    {
        if (shared.Incoming is not { } call)
            return;
        var (draw, end) = (ImGui.GetWindowDrawList(), at + new Vector2(width, High));
        draw.AddRectFilled(at, end, Theme.U32(Theme.Up), Theme.Px(10));
        draw.AddRect(at, end, Theme.U32(Theme.Gold), Theme.Px(10));
        Theme.Bubble(
            at + new Vector2(Theme.Px(12 + 20), High / 2),
            40,
            Who.Name(call.Name),
            Theme.Live,
            behind: Theme.Up
        );
        var small = width < Theme.Txt(400);
        float answer = small ? Theme.Px(38) : Theme.ButtonWide("Answer", Icon.Phone);
        float ignore = small ? Theme.Px(38) : Theme.ButtonWide("Ignore", Icon.Phone);
        var (left, right, y) = (at.X + Theme.Px(12 + 40 + 12), end.X - Theme.Px(12), at.Y + (High - Theme.Px(38)) / 2);
        var room = right - ignore - answer - Theme.Px(12 + 8) - left;
        var top = at.Y + (High - Theme.High(Size.Normal) - Theme.High(Size.Small)) / 2;
        if (Theme.PutCut(new(left, top), room, Who.Full(call.Name), Theme.Text, bold: true))
            Theme.TipHere(new(left, at.Y), new(room, High), Who.Full(call.Name));
        Theme.PutCut(new(left, top + Theme.High(Size.Normal)), room, "is calling you", Theme.Dim, Size.Small);
        ImGui.SetCursorScreenPos(new(right - ignore - Theme.Px(8) - answer, y));
        Buttons(shared, place, call, small);
        ImGui.SetCursorScreenPos(new(at.X, end.Y));
    }

    public static void Buttons(Shared shared, string place, CallView call, bool small)
    {
        var seen = shared.Seen(place, call, ImGui.GetCursorScreenPos());
        if (Theme.Button("call-answer", small ? "" : "Answer", Kind.Yes, Icon.Phone, seen, small ? "Answer" : ""))
            shared.Voice.Calls.Answer(call);
        ImGui.SameLine(0, Theme.Px(8));
        if (
            Theme.Button(
                "call-ignore",
                small ? "" : "Ignore",
                Kind.End,
                Icon.Phone,
                tip: "It goes to your missed calls. They aren't told."
            )
        )
            shared.Voice.Calls.Ignore(call);
    }
}
