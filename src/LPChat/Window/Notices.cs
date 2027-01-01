// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What has to be said on every page: why everything is off, that a proof is needed, what is wrong or different right
/// now. And, just above the voice bar, how the last thing the player did went.
/// </summary>
internal sealed class Notices(Shared shared)
{
    private readonly VoiceController voice = shared.Voice;

    /// <summary>
    /// The buttons of a hold or a proof only work once it has been in view for a moment, so that a click meant for
    /// something else doesn't press them.
    /// </summary>
    private readonly Glance glance = new();
    private object? lastNotice;

    /// <summary>The hold or the proof that is on screen, to tell whether it is still the same.</summary>
    public static object? About(VoiceStatus status) =>
        status.Hold is { } hold ? hold
        : status.Proof.Needed ? "proof " + status.Proof.Open?.Code
        : null;

    /// <summary>Something new is there that the player has to see.</summary>
    public bool News(VoiceStatus status)
    {
        var now = About(status);
        var news = now != null && !Equals(now, lastNotice);
        lastNotice = now;
        return news;
    }

    public void Draw(VoiceStatus status)
    {
        var seen = glance.Seen(About(status));
        if (status.Hold is { } hold)
            DrawHold(hold, seen);
        else if (status.Proof.Needed)
            DrawProof(shared, status.Proof, seen);
        if (status.MicError != null)
            Line(Icon.MicOff, Texts.Explain(status.MicError), Theme.Off);
        if (status.SpeakerError != null)
            Line(Icon.VolumeOff, Texts.Explain(status.SpeakerError), Theme.Off);
        if (
            (status.MicError ?? status.SpeakerError) != null
            && shared.Page != Page.Settings
            && Theme.Link("fix-device", "Choose another device")
        )
            shared.Go(Page.Settings, "mic");
        if (TrafficText.Of(status, DateTime.Now) is { Length: > 0 } traffic)
        {
            Line(Icon.Volume, traffic, Theme.Gold);
            Theme.Trace("traffic", on: false);
        }
        if (shared.Page == Page.Settings)
            return;
        foreach (var (place, text) in shared.Breaks())
            if (!SaysItself(status, place))
                Line(Icon.VolumeOff, text, Theme.Gold);
        if (status is { Hold: null, Proof.Needed: false, NamesUnchecked: true })
            Line(Icon.Flag, "This server doesn't check who people are. Anyone on it can use any name.", Theme.Gold);
    }

    /// <summary>The page that is open is that of this place, and says how its connection is.</summary>
    private bool SaysItself(VoiceStatus status, Slot place) =>
        place switch
        {
            Slot.Nearby => shared.Page == Page.Nearby,
            Slot.Party => shared.Page == Page.Party,
            Slot.Channel => shared.Page is Page.Venues or Page.Groups
                && Dock.Venue(status) is { } community
                && community.Id == shared.Venue,
            _ => false,
        };

    private static void Line(Icon icon, string text, Vector4 color)
    {
        var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room - Theme.Px(26));
        Icons.Draw(ImGui.GetWindowDrawList(), icon, at + new Vector2(0, Theme.Px(1)), Theme.Px(17), color);
        ImGui.BeginGroup();
        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(26), 0));
        Theme.Words(text, color, Size.Small, wide);
        ImGui.EndGroup();
        Theme.Gap(8);
    }

    /// <summary>Everything is off, and here is why.</summary>
    private void DrawHold(HoldStatus hold, bool seen)
    {
        const string NewKey = "It wasn't me: make a new key";
        var (title, text, button) = Texts.Hold(hold, voice.CharacterName is { } me ? Who.Name(me) : "This character");
        Theme.Box(Theme.Gold);
        Theme.BoxHead(title, Theme.Gold);
        Theme.Words(text);
        Theme.Gap(10);
        if (Theme.Button("go-on", button, Kind.Go, enabled: seen))
            voice.GoOn();
        if (hold.CanReplaceKey)
        {
            Theme.Beside(Theme.ButtonWide(NewKey));
            if (Theme.Button("new-key", NewKey, Kind.Bad, enabled: seen))
                voice.ReplaceKey();
        }
        if (hold.Code == "server-changed" && !OurServer.IsBuiltIn)
        {
            Theme.Beside(Theme.ButtonWide("Enter a new code"));
            if (Theme.Button("hold-code", "Enter a new code"))
                shared.EnterCode();
        }
        StartOver(shared, hold, seen);
        Theme.EndBox();
    }

    /// <summary>
    /// The way out if whoever runs the server changed it on purpose and has no code to give. It asks twice. The server
    /// that the plugin was built for has none: a new version knows its key.
    /// </summary>
    public static void StartOver(Shared shared, HoldStatus hold, bool seen)
    {
        const string Start = "Start over";
        const string Sure = "Trust whoever answers there next?";
        if (hold.Code is not ("server-changed" or "server-unchecked") || OurServer.IsBuiltIn)
            return;
        Theme.Beside(Theme.TwiceWide(Start, Sure));
        if (!Theme.Twice("forget-server", Start, Sure, Kind.Plain, enabled: seen))
            return;
        shared.Voice.ForgetServer();
        shared.Save();
    }

    /// <summary>For servers that want to know that the character is ours. The page opens only on a click.</summary>
    public static void DrawProof(Shared shared, ProofStatus proof, bool seen, bool box = true)
    {
        var voice = shared.Voice;
        var me = voice.CharacterName ?? "";
        if (box)
            Theme.Box(Theme.Gold);
        if (proof.Open is { } open)
        {
            Theme.BoxHead($"Confirm {Who.Full(me)}", Theme.Gold);
            Theme.Words(
                $"Log in on {open.Page.Host} and choose {Who.Name(me)}. Agree only if the page names the app of this voice server and shows this code:"
            );
            Theme.Gap(4);
            Theme.Title(open.Code);
            Theme.Hint(
                "Never agree to a code that somebody sent you, or to an app you don't know. They could then use voice as you.",
                Theme.Gold
            );
            Theme.Gap(10);
            if (Theme.Button("proof-page", $"Open {open.Page.Host}", Kind.Go, enabled: seen))
                shared.Browse(open.Page);
            Theme.Beside(Theme.ButtonWide("Cancel"));
            if (Theme.Button("proof-cancel", "Cancel"))
                voice.CancelProof();
            Theme.Gap(6);
            Theme.Hint(
                $"Waiting for you to agree there. {Math.Max(0, (int)(open.Ends - DateTimeOffset.UtcNow).TotalSeconds)} seconds left."
            );
        }
        else
        {
            if (proof.Error is "verify-expired" or "verify-no-character")
                shared.StepsFor = me;
            if (proof.Error != null)
            {
                Theme.Hint(Texts.Proof(proof.Error, proof.About, me), Theme.Off);
                Theme.Gap(8);
            }
            if (shared.StepsFor == me)
                DrawSteps(shared, proof, me, seen);
            else
            {
                Theme.BoxHead($"Confirm {Who.Full(me)}", Theme.Gold);
                Theme.Words(
                    (box ? "This stops people from pretending to be you. " : "")
                        + "It works with a free account on xivauth.net. LPChat never sees your password."
                );
                Theme.Gap(10);
                Theme.Words("Is this character verified on XIVAuth?", bold: true);
                Theme.Gap(8);
                if (Theme.Button("proof", "Yes", Kind.Go, enabled: seen && !proof.Busy))
                    voice.Prove();
                Theme.Beside(Theme.ButtonWide(New));
                if (Theme.Button("proof-new", New, Kind.Go, enabled: seen && !proof.Busy))
                    shared.StepsFor = me;
            }
        }
        if (box)
            Theme.EndBox();
    }

    private const string New = "No, show me how";
    private static readonly Uri characters = new("https://xivauth.net/characters");
    private static readonly Uri lodestone = new("https://na.finalfantasyxiv.com/lodestone/my/setting/profile/");

    /// <summary>What comes before the proof, which has to be done within a few minutes.</summary>
    private static void DrawSteps(Shared shared, ProofStatus proof, string me, bool seen)
    {
        Theme.BoxHead($"Verify {Who.Name(me)} on XIVAuth first", Theme.Gold);
        Theme.Words("Take your time. It's free, and you only do this once per character.", Theme.Dim);
        Theme.Gap(12);
        if (
            Step(
                1,
                "Make an account or sign in",
                "You can use your email, Discord, Steam, Twitch or GitHub. For an alt, use the same account.",
                "proof-xivauth",
                "Open XIVAuth",
                enabled: seen
            )
        )
            shared.Browse(characters);
        Step(2, "Add your character", "Find it by name and world, then copy the code it gives you.");
        if (
            Step(
                3,
                "Paste the code into your Lodestone profile",
                $"Make sure {Who.Name(me)} is selected there. Click the pencil next to Character Profile, paste it and save. Then click Verify on XIVAuth. That can take a few minutes.",
                "proof-lodestone",
                "Open Lodestone",
                enabled: seen
            )
        )
            shared.Browse(lodestone);
        Step(
            4,
            "Delete the code",
            "Once XIVAuth says your character is verified, delete it from your Lodestone profile and save."
        );
        if (Step(5, "Come back here", "", "proof", "Confirm with XIVAuth", Kind.Go, seen && !proof.Busy))
            shared.Voice.Prove();
    }

    /// <summary>One step with its number, and a button on the right, or below when there is no room.</summary>
    private static bool Step(
        int number,
        string title,
        string hint,
        string id = "",
        string button = "",
        Kind kind = Kind.Plain,
        bool enabled = true
    )
    {
        var (at, full, mark) = (ImGui.GetCursorScreenPos(), Theme.Room, Theme.Px(28));
        var (wide, high, gap) = (button == "" ? 0 : Theme.ButtonWide(button), Theme.Px(38), Theme.Px(14));
        var room = full - mark - gap;
        var below = wide > 0 && room - wide - gap < Theme.Txt(190);
        var words = wide > 0 && !below ? room - wide - gap : room;
        var text =
            Theme.WrappedHigh(title, Size.Normal, words, bold: true) + Theme.WrappedHigh(hint, Size.Small, words);
        var body = below ? text + Theme.Px(8) + high : MathF.Max(text, wide > 0 ? high : mark);
        Theme.Rule(at, full);
        ImGui.Dummy(new(full, body + Theme.Px(24)));
        var after = ImGui.GetCursorScreenPos();
        var top = at.Y + Theme.Px(12);
        ImGui
            .GetWindowDrawList()
            .AddCircleFilled(new(at.X + mark / 2, top + mark / 2), mark / 2, Theme.U32(Theme.Up2), 32);
        var digit = $"{number}";
        Theme.Put(
            new(at.X + (mark - Theme.Wide(digit, bold: true)) / 2, top + (mark - Theme.High(Size.Normal)) / 2),
            digit,
            Theme.Gold,
            bold: true
        );
        var (left, first) = (at.X + mark + gap, below ? top : top + (body - text) / 2);
        ImGui.SetCursorScreenPos(new(left, first));
        ImGui.BeginGroup();
        Theme.Words(title, width: words, bold: true);
        Theme.Words(hint, Theme.Dim, Size.Small, words);
        ImGui.EndGroup();
        var hit = false;
        if (wide > 0)
        {
            ImGui.SetCursorScreenPos(
                below ? new(left, first + text + Theme.Px(8)) : new(at.X + full - wide, top + (body - high) / 2)
            );
            hit = Theme.Button(id, button, kind, enabled: enabled);
        }
        ImGui.SetCursorScreenPos(after);
        return hit;
    }

    // ---- how it went ----

    // how many there were when we last looked, because the same answer twice is said twice
    private int communityNotes;
    private int callNotes;
    private int inviteNotes;
    private int stageNotes;
    private int lastMove; // the last move by staff that was said
    private int lastMuteOver; // the last mute that has run out, when that was said
    private (string Channel, bool Muted, bool Deafened)? byStaff; // what staff did to us in the channel we are in

    /// <summary>
    /// How the last thing went, over the page, so that nothing moves under the mouse. A click puts it away. Problems:
    /// only those.
    /// </summary>
    public void Toast(VoiceStatus status, Vector2 bottom, float width, bool problems = false)
    {
        // first, because what comes later replaces it: whoever has just deleted the channel or the venue reads how that
        // went
        if (shared.TakePutOut() is { Length: > 0 } why)
            shared.Say(why, true);
        if (status.Communities.Notes != communityNotes)
        {
            communityNotes = status.Communities.Notes;
            var owner =
                status.Communities.List.Any(v => v.Me.Owner && Dock.Venue(status)?.Id == v.Id)
                || shared.Page is Page.Venues or Page.Groups;
            if (Texts.VenueNote(status.Communities.Note, owner, status.Communities.NoteUntil) is { Length: > 0 } text)
                shared.Say(text, Texts.IsProblem(status.Communities.Note.Code));
        }
        if (status.Calls.Notes != callNotes)
        {
            callNotes = status.Calls.Notes;
            if (Texts.CallNote(status.Calls.Note, voice.Calls.Seconds) is { Length: > 0 } text)
                shared.Say(text, Texts.IsProblem(status.Calls.Note.Code));
        }
        if (status.Invites.Notes != inviteNotes)
        {
            inviteNotes = status.Invites.Notes;
            if (Texts.InviteNote(status.Invites.Note) is { Length: > 0 } text)
                shared.Say(text, true);
        }
        if (status.Stage is { } stage && stage.Notes != stageNotes)
        {
            stageNotes = stage.Notes;
            if (Texts.StageNote(status) is { Length: > 0 } text)
                shared.Say(text, true);
        }
        if (status.ByStaff is { } move && move.Number != lastMove)
        {
            lastMove = move.Number;
            shared.Say(Texts.Moved(move));
        }
        (string Channel, bool Muted, bool Deafened)? staff = status.Channel
            is { State: VoiceState.Connected, Where: Destination.Channel there }
            ? (there.ChannelId, status.StaffMuted, status.StaffDeafened)
            : null;
        var venue = Dock.Venue(status)?.Name ?? Shared.Channel(status);
        if (status.MuteOver is > 0 and var over && over != lastMuteOver)
        {
            lastMuteOver = over;
            shared.Say(Texts.TalkAgain(venue));
        }
        else if (staff is { } now && byStaff is { } was && now != was && now.Channel == was.Channel)
            shared.Say(
                now is { Muted: true, Deafened: false } && !was.Muted && status.MutedUntil > 0
                    ? Texts.TimedOut(venue)
                    : Texts.StaffDid((was.Muted, was.Deafened), (now.Muted, now.Deafened), Shared.Channel(status)),
                (now.Muted && !was.Muted) || (now.Deafened && !was.Deafened)
            );
        byStaff = staff;
        var (said, bad, at) = shared.Said;
        if (said == "" || (problems && !bad) || Environment.TickCount64 - at > (bad ? 12_000 : 7_000))
            return;
        using var _ = Theme.OnDark();
        var room = MathF.Min(width - Theme.Px(24), Theme.Txt(520));
        var words = MathF.Min(room - Theme.Px(28), Theme.Wide(said, Size.Small) + 1);
        var size = new Vector2(words + Theme.Px(28), Theme.WrappedHigh(said, Size.Small, words) + Theme.Px(16));
        var corner = new Vector2(bottom.X + (width - size.X) / 2, bottom.Y - size.Y - Theme.Px(10));
        ImGui.SetCursorScreenPos(corner);
        if (ImGui.BeginChild("said", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (Theme.Hit("note", size))
                shared.Quiet();
            Outside.Spare();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(corner, corner + size, Theme.U32(Theme.TipBack), Theme.Px(8));
            draw.AddRect(corner, corner + size, Theme.U32(bad ? Theme.Off : Theme.Live), Theme.Px(8));
            ImGui.SetCursorScreenPos(corner + new Vector2(Theme.Px(14), Theme.Px(8)));
            Theme.Words(said, bad ? Theme.Off : Theme.Text, Size.Small, words);
        }
        ImGui.EndChild();
    }
}
