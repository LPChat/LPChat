// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>Where the microphone goes, and whether anything goes out at all.</summary>
public sealed partial class VoiceController
{
    private Slot? talkTarget; // the only place the microphone can go to; null: muted everywhere
    private int talkEpoch; // a frame captured under an older value is dropped
    private long talkUntil = long.MaxValue; // end of the push-to-talk release delay
    private readonly bool[] keyDown = new bool[4];

    // The key is still held, but its microphone went off meanwhile: it counts for nothing until it is let go.
    private readonly bool[] keySpent = new bool[4];

    // Where "Talk to" points, and after that where it pointed before, newest first, as long as we are still there.
    private readonly List<Slot> talkToOrder = [Slot.Nearby];

    // Where "Talk to" points only because nearby voice rests. Afterwards it goes back to nearby.
    private Slot? talkToDuringRest;
    private bool nearbyResting; // at the last look, see SeePause
    private long talkToMovedAt = long.MinValue / 2; // when "Talk to" last moved by itself

    // until then nobody can have noticed the move, and a press is still meant for the place before
    private long unseenUntil;

    // ms: how long a move is shown, and how long it counts as unnoticed
    internal const int MovedMs = 5000;
    internal const int UnseenMs = 500;
    private readonly HashSet<string> loggedInCharacters = []; // since the game was started
    private string? lastCharacter; // who was logged in last

    // Where the microphone was on when the connection was lost or we changed places: it may come on again there.
    private Slot? resumeMic;

    // Staff are moving us to this channel. That turns no microphone on, whatever the setting for new places says.
    private (string Channel, bool MicWasOn, long Until)? staffMove;
    private MovedHere? movedHere;
    private long movedHereAt;
    private readonly Queue<long> staffMoveTimes = []; // in the last minute

    // the most moves in a minute, and for how many ms one is shown
    internal const int MostMoves = 5;
    internal const int MovedSaidMs = 10_000;

    // ms: if a move takes longer the microphone stays off, so that it never comes on at a moment nobody expects
    internal int MovedInMs = 30_000;

    /// <summary>
    /// While we are deafened no microphone is on. This is where it is on again as soon as we hear again. What would
    /// turn a microphone on or off by itself meanwhile, like a new area, changes this one instead. Whatever the player
    /// does with a microphone or "Talk to" clears it.
    /// </summary>
    private Slot? keptMic
    {
        get;
        set => (field, takenByStaff) = (value, false);
    } // whatever decides about this one decides about takenByStaff too

    private bool takenByStaff; // the channel's microphone was on when staff deafened us there, see StaffSaid

    /// <summary>
    /// What staff have done about us in this channel, as told on the current connection. The audio thread reads it.
    /// </summary>
    private volatile bool staffMuted,
        staffDeafened;

    private long mutedUntil; // when the mute ends, on the server's clock. 0: until staff take it back
    private string mutedIn = ""; // the venue or group that told us so

    // The connection to the channel ended while such a mute still counted: where, until when, and whether staff had
    // deafened us there as well.
    private (string Community, long Until, bool Deafened)? muteLeft;

    // how many mutes have run out by themselves, and when the last one did
    private int mutesOver;
    private long muteOverAt = long.MinValue / 2;

    /// <summary>Nobody hears us in this channel, because staff have muted or deafened us.</summary>
    internal bool QuietByStaff => staffMuted || staffDeafened;
    private bool lostWhileDeafened; // resumeMic comes from keptMic

    // The microphone was on when we were deafened and is off now because we changed places. Shown once we hear again,
    // or the player would talk to nobody.
    private bool stillOff;

    /// <summary>
    /// Where the microphone is on, until the release delay is over. The loop for the devices clears the target only
    /// after that, and may be busy opening one.
    /// </summary>
    private Slot? OnNow => Environment.TickCount64 < talkUntil ? talkTarget : null;
    private Slot? Live => settings.Deafened ? keptMic : OnNow;

    /// <summary>
    /// Where the player's own microphone is on. While we announce, that is where it was before the megaphone.
    /// </summary>
    private Slot? OwnMic => Stage.Announcing && talkTarget == Slot.Channel ? Stage.Before : Live;

    /// <summary>
    /// See <see cref="VoiceStatus.Waits"/>. Ending our own Deafen gives no microphone back while staff still deafen us.
    /// </summary>
    private Slot? WaitingMic =>
        settings.Panic ? null
        : settings.Deafened
            ? keptMic == Slot.Channel && staffDeafened ? null
                : keptMic
        : takenByStaff || (staffMuted && talkTarget == Slot.Channel && settings.Mode != TransmitMode.PushToTalk)
            ? Slot.Channel
        : null;

    // A call was just answered and the player hasn't touched a microphone since: the call's comes on by itself.
    private bool openCallMic;
    internal int ByItselfMs = 300_000;
    private long cutOffAt = long.MinValue / 2; // when a microphone last went off without the player

    /// <summary>
    /// The player is saying something to somebody. Nobody stops in the middle of a sentence because they were cut off:
    /// they go on for a moment, or for as long as a lost connection is tried again.
    /// </summary>
    private bool InASentence => Live != null || resumeMic != null || Environment.TickCount64 - cutOffAt < UnseenMs;

    // For a limited time the microphone of this room may come on by itself. Never after a hold.
    private void MayComeOn(RoomSlot room) =>
        room.MayComeOnUntil = held == null ? Environment.TickCount64 + ByItselfMs : 0;

    private TransmitMode lastMode;
    private string? lastInputDevice;
    private bool micTest;
    private bool micTestAudible;
    private bool micFault;
    private bool reopenAudio;
    private IMicSource? mic;
    private MicProcessor? processor;

    // only tells whether we speak while nobody is there: nothing that went through it is kept
    private MicProcessor? alone;
    private int micEpoch;
    private float micLevel;
    private VoiceEncoder? testEncoder;
    private int audience;
    private long lastSent;
    private long lastSpoke;
    private long soundUntil;
    private string? micError;
    private readonly Speakers speakers;

    /// <summary>
    /// The key for one place went down or up. The last key pressed wins; letting go never falls back to another place.
    /// </summary>
    public void SetPushToTalk(Slot slot, bool down)
    {
        lock (sync)
        {
            if (keyDown[(int)slot] == down)
                return;
            (keyDown[(int)slot], keySpent[(int)slot]) = (down, false);
            if (settings.Mode != TransmitMode.PushToTalk)
            {
                if (down && !TooSoon(slot))
                    ToggleMic(slot, talkTarget != slot);
                return;
            }
            // A key for a place that isn't connected yet still ends talking anywhere else: the words aren't meant for
            // there.
            if (down)
                ClearMicFault();
            if (down)
                SetTalk(!TooSoon(slot) && Room(slot).Active != null ? slot : null);
            else if (talkTarget == slot && !(slot == Slot.Channel && Stage.Announcing))
                talkUntil = Environment.TickCount64 + Math.Clamp(settings.PttTailMs, 0, 1000);
        }
        wake.Release();
    }

    /// <summary>
    /// Push-to-talk ends at once, without the release delay: what is said from now on isn't for whoever heard us until
    /// now, see <see cref="TalkKeys.Elsewhere"/>.
    /// </summary>
    public void EndTalk()
    {
        lock (sync)
            if (settings.Mode == TransmitMode.PushToTalk)
                SetTalk(null);
    }

    /// <summary>Where "Talk to" points: the microphone button and the one talk key go there.</summary>
    public Slot To
    {
        get
        {
            lock (sync)
                return talkToOrder[0];
        }
    }

    /// <summary>
    /// The player chooses another place to talk to. A microphone that is on goes along. A held key doesn't and has to
    /// be pressed again, so nobody hears the rest of a sentence for others. With separate keys nothing moves while one
    /// is held. An announcement goes on, and only what comes after it is for the new place.
    /// </summary>
    public void TalkTo(Slot to)
    {
        lock (sync)
        {
            var pushToTalk = settings.Mode == TransmitMode.PushToTalk;
            if (
                to == talkToOrder[0]
                || !IsThere(to)
                || (pushToTalk && !settings.OneKey && OnNow != null && !Stage.Announcing)
            )
                return;
            Point(to);
            keptMic = null;
            if (Stage.Announcing)
                Stage.GoOnIn(to);
            else if (talkTarget != null)
            {
                SetTalk(null); // stays off if none may be turned on now, as during a microphone test
                if (!pushToTalk)
                    ToggleMic(to, true);
            }
        }
        wake.Release();
    }

    /// <summary>
    /// We are in this place and can talk there. A call counts from the moment we ring, nearby voice not while it rests.
    /// </summary>
    private bool IsThere(Slot slot) =>
        slot switch
        {
            Slot.Call => Calls.Busy && !Calls.Ringing,
            Slot.Nearby => near.Wanted != null && Paused == NearbyPause.None,
            _ => Room(slot).Wanted != null,
        };

    /// <summary>See <see cref="VoiceStatus.Choices"/>. If we are nowhere it is nearby.</summary>
    private IReadOnlyList<Slot> Choices
    {
        get
        {
            var placesMask = 0;
            for (var slot = Slot.Nearby; slot <= Slot.Call; slot++)
                if (IsThere(slot))
                    placesMask |= 1 << (int)slot;
            return allChoices[placesMask];
        }
    }

    private static readonly Slot[][] allChoices =
    [
        .. Enumerable
            .Range(0, 16)
            .Select(there =>
                there == 0 ? [Slot.Nearby] : Enum.GetValues<Slot>().Where(s => (there & 1 << (int)s) != 0).ToArray()
            ),
    ]; // every combination once, because this is asked for every frame

    private void Point(Slot to)
    {
        if (to == talkToOrder[0])
            return;
        talkToOrder.Remove(to);
        talkToOrder.Insert(0, to);
        talkToDuringRest = null;
        (talkToMovedAt, unseenUntil) = (long.MinValue / 2, 0);
    }

    /// <summary>A call only borrows "Talk to": the way back to nearby voice is kept.</summary>
    private void PointAtCall()
    {
        var was = talkToDuringRest;
        Point(Slot.Call);
        talkToDuringRest = was;
    }

    private void MovedByItself(bool seen = false) =>
        (talkToMovedAt, unseenUntil) = (Environment.TickCount64, seen ? 0 : Environment.TickCount64 + UnseenMs);

    /// <summary>
    /// "Talk to" has only just moved here by itself, so whoever presses the one key or the microphone button still
    /// means the place before. That press turns everything off and has to be repeated: the last words of a call must
    /// not be heard nearby. With separate keys each says itself where it goes.
    /// </summary>
    private bool TooSoon(Slot slot)
    {
        if (!settings.OneKey || slot != talkToOrder[0] || Environment.TickCount64 >= unseenUntil)
            return false;
        resumeMic = keptMic = null;
        openCallMic = false;
        SetTalk(null);
        cutOffAt = Environment.TickCount64; // they say something now, and can't have seen yet that nobody hears it
        return true;
    }

    /// <summary>
    /// We ring somebody. While a microphone is on "Talk to" stays with the others, and moves to the call once it is
    /// answered.
    /// </summary>
    internal void CallBegins()
    {
        if (Live == null)
            PointAtCall();
    }

    /// <summary>
    /// "Talk to" is about to move by itself: every microphone goes off, and none comes on. An announcement goes on, but
    /// nothing is on after it.
    /// </summary>
    private void AllOff()
    {
        keptMic = null;
        NoneComesOn();
        if (Stage.Announcing)
            Stage.NothingAfter();
        else
            SetTalk(null);
    }

    /// <summary>
    /// We have left this place. If "Talk to" pointed there, every microphone goes off and it moves: from a call or the
    /// party back to where it was before, otherwise to the first of <see cref="Choices"/>. If it pointed elsewhere,
    /// whoever talks goes on. Call under the lock.
    /// </summary>
    internal void PlaceOver(Slot place)
    {
        if (place == Slot.Nearby)
            talkToDuringRest = null; // left, so there is nothing to go back to
        if (talkToOrder[0] != place)
        {
            if (talkToOrder[0] == Slot.Call && talkToOrder.IndexOf(place) == 1)
                // the call has nowhere to go back to now, and earlier places don't count
                talkToOrder.RemoveRange(1, talkToOrder.Count - 1);
            else
                talkToOrder.Remove(place);
            return;
        }
        AllOff(); // whoever hears us in the next place isn't who heard us until now
        var before = place is Slot.Party or Slot.Call && talkToOrder.Count > 1 ? talkToOrder[1] : (Slot?)null;
        var rests = talkToDuringRest != null || (before == Slot.Nearby && NearbyRests);
        var next =
            before is { } b && IsThere(b) ? b
            : rests ? WhileItRests
            : Choices[0];
        if (next != place)
        {
            Point(next);
            talkToOrder.Remove(place);
        }
        if (rests && next != Slot.Nearby)
            talkToDuringRest = next;
        if (IsThere(next))
            MovedByItself();
        else
            // there is no other place, so there is no move to show
            (talkToMovedAt, unseenUntil) = (long.MinValue / 2, 0);
    }

    /// <summary>We are in one more place. "Talk to" moves there only if it points at a place where we aren't.</summary>
    private void PlaceBegins()
    {
        if (IsThere(talkToOrder[0]))
            return;
        var rests = talkToOrder[0] == Slot.Nearby && NearbyRests;
        var next = rests ? WhileItRests : Choices[0];
        if (next == talkToOrder[0])
            return;
        Point(next);
        if (rests)
            talkToDuringRest = next;
        if (rests && next == Slot.Party && settings.AutoJoinParty)
            party.WasOn = near.WasOn; // "no change" means as it was nearby
        MovedByItself(seen: true);
    }

    // ---- nearby voice rests ----

    /// <summary>We are in nearby voice, but it rests here. Afterwards it goes on by itself.</summary>
    private bool NearbyRests => near.Wanted != null && Paused != NearbyPause.None;

    // The place is certain, and who is in the party has been read in it. Before that nobody knows whether we are in
    // this duty with friends.
    private bool partyRead;
    private long certainSince; // the place, or when it last wasn't

    // ms: if nobody can say for so long who is in the party, what is there counts
    internal int PartyLateMs = 10_000;

    // We have joined party voice before it was decided where "Talk to" goes: whether its microphone was on when we were
    // there last. Null: we haven't.
    private bool? joinedUndecided;

    /// <summary>Nearby voice rests, and where "Talk to" goes meanwhile isn't decided yet.</summary>
    private bool Undecided => !partyRead && NearbyRests && talkToOrder[0] == Slot.Nearby;

    /// <summary>
    /// Where "Talk to" goes while nearby voice rests: first to the party, because we are in this duty with them, also
    /// while its voice still connects. Nearby: there is nothing else, or it isn't known yet.
    /// </summary>
    private Slot WhileItRests =>
        !partyRead ? Slot.Nearby
        : IsThere(Slot.Party) ? Slot.Party
        : IsThere(Slot.Channel) ? Slot.Channel
        : IsThere(Slot.Call) ? Slot.Call
        : Slot.Nearby;

    /// <summary>
    /// Checks whether nearby voice begins to rest or goes on, after a change of place or of the setting. Its microphone
    /// is off while it rests, and afterwards follows the setting for new places. If "Talk to" pointed there it moves
    /// elsewhere, see <see cref="SeeWhereElse"/>, and back afterwards, unless the player has chosen another place or
    /// entered a channel meanwhile. A call that began meanwhile keeps it until it is over. Call under the lock.
    /// </summary>
    private void SeePause()
    {
        if (nearbyResting == (Paused != NearbyPause.None))
            return;
        nearbyResting = !nearbyResting;
        joinedUndecided = null;
        if (near.Wanted == null)
            return;
        if (nearbyResting)
            near.WasOn = MicIsOn(near);
        near.Bump(); // connects again, or waits while it rests
        StayMuted(near);
        if (nearbyResting)
        {
            if (talkToOrder[0] != Slot.Nearby)
                return;
            AllOff();
            SeeWhereElse();
            return;
        }
        if (talkToDuringRest == talkToOrder[0])
        {
            AllOff();
            Point(Slot.Nearby);
            MovedByItself();
        }
        else if (talkToDuringRest != null) // a call has borrowed "Talk to", and gives it back to nearby
        {
            talkToDuringRest = null;
            talkToOrder.Remove(Slot.Nearby);
            talkToOrder.Insert(1, Slot.Nearby);
        }
        near.Arriving = true;
        MayComeOn(near);
    }

    /// <summary>
    /// Nearby voice rests, and "Talk to" still points there. Now it goes to where it stays until nearby goes on. That
    /// happens once: whoever joins what later, only the player moves it again, a call that is answered, or the end of
    /// that place. So it waits until enough is known, and until then no microphone is on. If there is no other place,
    /// the first one that we join gets it, see <see cref="PlaceBegins"/>. Every microphone stays off. But if we join
    /// party voice by itself, the player wants to talk to the party here, and its microphone follows the setting for
    /// new places, as if we had only come to it now. Call under the lock.
    /// </summary>
    private void SeeWhereElse()
    {
        if (!partyRead || !NearbyRests || talkToOrder[0] != Slot.Nearby)
            return;
        var (other, joined) = (WhileItRests, joinedUndecided);
        joinedUndecided = null;
        if (other == Slot.Nearby)
            return;
        Point(other);
        talkToDuringRest = other;
        MovedByItself();
        if (other != Slot.Party || !InPartyVoice || (joined == null && !settings.AutoJoinParty))
            return;
        // "no change" means as it was nearby, or as it was there if they have joined it with the button just now
        party.WasOn = settings.AutoJoinParty ? near.WasOn : joined == true;
        party.Arriving = true;
        MayComeOn(party);
        if (party.Active is { Between: false })
            Arrived(party);
    }

    /// <summary>
    /// The place is certain, and the game has said in it who is in the party, or it is no use to wait for that any
    /// longer. Call under the lock.
    /// </summary>
    private void PartyIsRead()
    {
        partyRead = true;
        SeeWhereElse();
    }

    /// <summary>
    /// A call was answered: nothing we say goes anywhere else until the player turns another microphone on. `byUs`: we
    /// answered it and want to be heard there. If they did while we were talking to others, or just after we were cut
    /// off there, the rest of that sentence isn't for the call: with the one key it hears us only after a new press.
    /// </summary>
    internal void MuteForCall(bool byUs)
    {
        openCallMic = byUs || !InASentence || !settings.OneKey;
        SetTalk(null);
        keptMic = null;
        if (talkToOrder[0] != Slot.Call)
        {
            PointAtCall();
            MovedByItself(seen: byUs);
        }
        resumeMic = null;
        NoneWasOn();
        MayComeOn(call);
    }

    /// <summary>When this place connects again its microphone stays off. Call under the lock.</summary>
    internal void StayMuted(RoomSlot room)
    {
        if (resumeMic == room.Id)
            resumeMic = null;
        room.Arriving = false;
        if (room == call)
            openCallMic = false;
    }

    /// <summary><see cref="StayMuted"/> for every room. Call under the lock.</summary>
    private void NoneComesOn()
    {
        foreach (var r in rooms)
            StayMuted(r);
    }

    /// <summary>
    /// The microphone of this place is on, or will be as soon as we hear again or its connection is back. Not in push
    /// to talk, where none stays on.
    /// </summary>
    private bool MicIsOn(RoomSlot room) =>
        settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn
        && (
            OwnMic == room.Id
            || keptMic == room.Id
            || (resumeMic == room.Id && Environment.TickCount64 <= room.MayComeOnUntil)
        );

    /// <summary>
    /// What was on in the places that we have left doesn't count any more: the player has turned one off, or something
    /// else after which only they turn one on. See <see cref="RoomSlot.WasOn"/>.
    /// </summary>
    private void NoneWasOn()
    {
        foreach (var r in rooms)
            r.WasOn = false;
    }

    /// <summary>
    /// The microphone button of one place (Toggle and Always On). Turning one on turns the other off.
    /// </summary>
    public void SetMic(Slot slot, bool on)
    {
        lock (sync)
            if (!on || !TooSoon(slot))
                ToggleMic(slot, on);
    }

    private void ToggleMic(Slot slot, bool on)
    {
        if (settings.Mode is not (TransmitMode.Toggle or TransmitMode.AlwaysOn) || (on && (settings.Panic || micTest)))
            return; // otherwise it would come on unseen once panic or the test is over
        resumeMic = keptMic = null; // the player decided
        stillOff = false;
        if (!on)
            NoneWasOn();
        // words for another place must not go into a call that is just connecting
        openCallMic = on && slot == Slot.Call && call.Active == null;
        MayComeOn(Room(slot));
        if (on)
            foreach (var r in rooms)
                if (r.Id != slot)
                    r.Arriving = false; // nor into an area or a channel we are about to enter
        if (on)
            ClearMicFault();
        if (on)
            // while staff keep us quiet it can only be turned off, or they would decide when we are heard
            SetTalk(Room(slot).Active != null && !(slot == Slot.Channel && QuietByStaff) ? slot : null);
        else if (talkTarget == slot)
        {
            SetTalk(null);
            cutOffAt = long.MinValue / 2; // they know, and say no more
        }
    }

    /// <summary>
    /// The Deafen button: we hear nobody, and every microphone goes off. Hearing again gives back the one that was on,
    /// see <see cref="keptMic"/>; a held key has to be pressed again. Music that we play goes on. Also ends <see
    /// cref="SetPanic"/>, after which nothing is on. `back`: false if the player says themselves what is on from now
    /// on.
    /// </summary>
    public void SetDeafened(bool on, bool back = true)
    {
        lock (sync)
        {
            if (!on && !settings.Deafened && !settings.Panic)
                return;
            if (on && !settings.Deafened)
            {
                keptMic =
                    settings.Mode is not (TransmitMode.Toggle or TransmitMode.AlwaysOn) || settings.Panic
                        ? null
                        : OwnMic;
                stillOff = false;
            }
            var place = back && !on && !settings.Panic && !micTest ? keptMic : null;
            if (settings.Panic)
            {
                NoneComesOn();
                NoneWasOn();
            }
            (settings.Deafened, settings.Panic) = (on, false);
            if (!on)
                keptMic = null;
            SetTalk(place is { } there && Room(there).Active != null ? there : null);
        }
        Mixer.Clear();
    }

    /// <summary>
    /// Mute and deafen at once and discard queued audio. Persisted, so it stays on until cleared; microphones stay off
    /// after it.
    /// </summary>
    public void SetPanic(bool on)
    {
        lock (sync)
        {
            settings.Panic = on;
            micTest = stillOff = false;
            keptMic = null;
            NoneComesOn();
            NoneWasOn();
            SetTalk(null);
            if (on)
                Stage.EndMusic();
        }
        Mixer.Clear();
    }

    /// <summary>
    /// Local microphone test. While it runs nothing is transmitted. `hear`: plays it back to the player, who needs
    /// headphones for that.
    /// </summary>
    public void SetMicTest(bool on, bool hear = true)
    {
        lock (sync)
        {
            micTestAudible = hear;
            micTest = on && settings.IsOn && !settings.Panic;
            ClearMicFault();
            if (settings.Mode == TransmitMode.PushToTalk)
                SetTalk(null);
            if (micTest)
                Stage.EndAnnouncement();
            talkEpoch++; // no frame from before the test gets into it, and none from the test is sent
        }
        wake.Release();
    }

    // ---- the gate. Everything from here on is called under the lock ----

    /// <summary>
    /// The only place the talk target changes. Frames captured for the previous target can no longer be sent. "Talk to"
    /// always follows the microphone, except while we announce.
    /// </summary>
    private void SetTalk(Slot? to, bool announce = false)
    {
        if (micFault)
            to = null; // it failed: only the player turns one on again
        if (settings.Deafened)
            to = null; // while we are deafened every microphone is off
        if (to == Slot.Channel && staffDeafened)
            to = null; // and the channel's, if staff have deafened us there
        // no voice there for now: a microphone that waits for it would come on by itself hours later
        if (to is { } slot && Room(slot).Active is { Traffic.Off: true })
            to = null;
        // the megaphone was let go, and before its release delay is over they talk to the people here
        if (to == Slot.Channel && !announce && talkUntil != long.MaxValue)
            Stage.EndAnnouncing();
        talkUntil = long.MaxValue;
        if (to is { } there && !announce)
            Point(there);
        if (to != null)
            stillOff = false;
        if (talkTarget == to)
            return;
        if (talkTarget is { } was)
            keySpent[(int)was] = keyDown[(int)was];
        if (to == null)
            cutOffAt = Environment.TickCount64;
        talkTarget = to;
        talkEpoch++;
        audience = 0;
        if (to != Slot.Channel)
            Stage.EndAnnouncing();
        wake.Release();
    }

    /// <summary>For announcing: the channel's microphone, in every mode that has one.</summary>
    internal bool OpenChannelMic()
    {
        if (
            settings.Mode == TransmitMode.AlwaysOff
            || settings.Panic
            || settings.Deafened
            || QuietByStaff
            || micTest
            || channel.Active is not { Traffic.Off: false }
        )
            return false;
        resumeMic = null;
        openCallMic = false;
        ClearMicFault();
        SetTalk(Slot.Channel, announce: true);
        return true;
    }

    /// <summary>Where the microphone goes, whether anything is sent or not (under the lock).</summary>
    internal Slot? TalkingTo => talkTarget;

    /// <summary>
    /// What we say goes to other people from now on, over the same microphone (under the lock). Nothing that it has
    /// heard until now is sent any more, and those haven't heard us yet.
    /// </summary>
    internal void OthersHear()
    {
        talkEpoch++;
        Volatile.Write(ref lastSent, long.MinValue / 2);
        wake.Release();
    }

    /// <summary>
    /// The megaphone was let go: the microphone goes back to what it was before. With push-to-talk that is off, unless
    /// the key for the channel is still held. `atOnce`: if it goes off, then without the release delay.
    /// </summary>
    internal void AfterAnnouncing(Slot? before, bool atOnce = false)
    {
        if (talkTarget != Slot.Channel)
            return;
        var pushToTalk = settings.Mode == TransmitMode.PushToTalk;
        if (pushToTalk ? keyDown[(int)Slot.Channel] && !keySpent[(int)Slot.Channel] : before == Slot.Channel)
        {
            Stage.EndAnnouncing();
            Point(Slot.Channel);
        }
        else if (!pushToTalk && before is { } slot && Room(slot).Active != null)
            SetTalk(slot);
        else
            CloseChannelMic(atOnce);
    }

    /// <summary>
    /// The channel's microphone goes off. `atOnce`: without the release delay, because the rest of what we say isn't
    /// for whoever would hear it.
    /// </summary>
    internal void CloseChannelMic(bool atOnce = false)
    {
        resumeMic = null;
        if (talkTarget != Slot.Channel)
            return;
        if (settings.Mode != TransmitMode.PushToTalk || atOnce)
            SetTalk(null);
        else
        {
            talkUntil = Environment.TickCount64 + Math.Clamp(settings.PttTailMs, 0, 1000); // like letting go of the key
            wake.Release();
        }
    }

    /// <summary>Our words are going to the channel at this moment. Read by the music thread.</summary>
    internal bool TalkingInChannel =>
        talkTarget == Slot.Channel && Environment.TickCount64 - Volatile.Read(ref lastSent) < 300;

    /// <summary>
    /// Turns a microphone on without a click. Never takes it from another place, and during a call only the call's
    /// comes on. With one key only the place that "Talk to" points at counts, and between nearby and a channel always:
    /// whoever is in a venue and walks into another area must not be heard there. While we are deafened it only waits.
    /// </summary>
    private void TurnOnUnlessBusy(Slot slot)
    {
        if (
            (Calls.On && slot != Slot.Call)
            || (slot != talkToOrder[0] && (settings.OneKey || (IsPlace(slot) && IsPlace(talkToOrder[0]))))
        )
            return;
        if (
            settings.Mode is not (TransmitMode.Toggle or TransmitMode.AlwaysOn)
            || Live != null
            || settings.Panic
            || Room(slot).Active is not { Traffic.Off: false }
        )
            return;
        if (!settings.Deafened && !(slot == Slot.Channel && staffDeafened))
            SetTalk(slot);
        else if (!micFault)
        {
            if (settings.Deafened)
                keptMic = slot;
            else
                // what staff did may be told just before or just after we connect, with the same result
                takenByStaff = true;
            Point(slot);
        }
    }

    /// <summary>Nearby and a channel: whoever talks in one of them isn't heard in the other.</summary>
    private static bool IsPlace(Slot slot) => slot is Slot.Nearby or Slot.Channel;

    /// <summary>
    /// What the microphone of a place would do if we came there now, for the words before the player joins, see <see
    /// cref="Arrived"/>. AsSet: what the setting for new places says. OnAgain: it was on when we left, and the setting
    /// wants that. Elsewhere: nothing, because "Talk to" stays at another place. A channel always takes "Talk to", and
    /// so does nearby voice after a rest.
    /// </summary>
    public MicThere MicAt(Slot slot)
    {
        lock (sync)
        {
            if (settings.Mode == TransmitMode.AlwaysOff)
                return MicThere.AsSet;
            var stays = settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn;
            var to = talkToOrder[0];
            if (slot != to && slot != Slot.Channel && IsThere(to) && !(slot == Slot.Nearby && talkToDuringRest == to))
                if (slot == Slot.Party || settings.OneKey || Calls.On || (stays && Live != null) || IsPlace(to))
                    return MicThere.Elsewhere;
            // to the party from nearby voice that rests: as it was there
            var last =
                slot == Slot.Party && settings.AutoJoinParty && NearbyRests && to == Slot.Nearby ? near : Room(slot);
            return stays && settings.NewArea == NewAreaMic.KeepLastState && last.WasOn
                ? MicThere.OnAgain
                : MicThere.AsSet;
        }
    }

    /// <summary>
    /// A room just connected, or we are in the other voice of the party. In a new place its microphone follows the
    /// setting for that; after a dropped connection only Always On comes back by itself.
    /// </summary>
    private void Arrived(RoomSlot room)
    {
        if (
            Environment.TickCount64 > room.MayComeOnUntil
            || (room == channel && Environment.TickCount64 > staffMove?.Until)
            || micTest
        )
            StayMuted(room); // too late, or during a test, where nobody would see it come on
        if (room == channel)
            SeeMuteLeft();
        var slot = room.Id!.Value;
        var (wasLive, wasOn) = (resumeMic == slot, room.WasOn);
        room.WasOn = false;
        if (room == party && room.Arriving && Undecided)
            joinedUndecided = wasOn; // its microphone follows the setting once "Talk to" has got there
        if (wasLive)
            resumeMic = null;
        if (room == call && openCallMic)
        {
            openCallMic = false;
            TurnOnUnlessBusy(slot);
        }
        else if (room.Arriving)
        {
            room.Arriving = false;
            var comesOn = settings.NewArea switch
            {
                // Staff never turn a microphone on: if they have moved us here, one that was off stays off.
                NewAreaMic.DefaultOn => wasLive || room != channel || staffMove == null,
                // for a channel JoinChannel has seen to that
                NewAreaMic.KeepLastState => wasLive || (wasOn && room != channel),
                _ => false,
            };
            // "Talk to" never moves because of the party, whatever the keys are
            if (comesOn && (room != party || talkToOrder[0] == Slot.Party))
                TurnOnUnlessBusy(slot);
            else if (wasLive && (settings.Deafened || lostWhileDeafened))
                stillOff = true;
        }
        else if (settings.Mode == TransmitMode.AlwaysOn && wasLive)
            TurnOnUnlessBusy(slot);
        if (room != channel || staffMove is not { } move)
            return;
        (movedHere, movedHereAt, staffMove) = (
            new(move.Channel, move.MicWasOn && !settings.Deafened && talkTarget == null, (movedHere?.Number ?? 0) + 1),
            Environment.TickCount64,
            null
        );
    }

    /// <summary>
    /// Staff have changed what we may do in this channel. Muted: the microphone stays as the player has it, and nothing
    /// goes out here. Deafened: nothing is heard here, and the microphone goes off, as with our own Deafen. Once both
    /// are over it comes on again only if it was on here when they deafened us and the player has touched no
    /// microphone, Deafen or "Talk to" since, see <see cref="keptMic"/>. So nothing told here turns on one that was
    /// off; in doubt it stays off. Over: a mute has run out by itself, see <see cref="MuteRanOut"/>. Call under the
    /// lock.
    /// </summary>
    private void StaffSaid(bool muted, bool deafened, bool over)
    {
        if (channel.Wanted == null || (muted == staffMuted && deafened == staffDeafened))
            return;
        if (over && staffMuted && !muted)
            MuteRanOut(mayTalk: !deafened);
        var newlyDeafened = deafened && !staffDeafened;
        (staffMuted, staffDeafened) = (muted, deafened);
        if (talkTarget == Slot.Channel)
            talkEpoch++; // what was said while nobody may hear it isn't sent afterwards
        if (QuietByStaff)
        {
            var ownMic = OwnMic;
            Stage.Quieted(true);
            if (newlyDeafened)
            {
                if (talkTarget == Slot.Channel)
                    SetTalk(null);
                // not with push-to-talk: a held key has to be pressed again
                takenByStaff |=
                    !settings.Deafened
                    && ownMic == Slot.Channel
                    && settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn;
                Mixer.Clear(Slot.Channel);
            }
        }
        else
        {
            var back = takenByStaff && !micTest;
            takenByStaff = false;
            if (back)
                TurnOnUnlessBusy(Slot.Channel);
            Stage.Quieted(false);
        }
        wake.Release();
    }

    /// <summary>
    /// A mute has run out by itself. Nobody chose this moment, so the channel's microphone is off now, in every mode:
    /// one that was on all the time, one that waited for our own Deafen or for a connection, and a key that is still
    /// held, which counts again once it was let go. Elsewhere we go on talking. Call under the lock.
    /// </summary>
    private void MuteRanOut(bool mayTalk)
    {
        StayMuted(channel);
        takenByStaff = false;
        if (keptMic == Slot.Channel)
            keptMic = null;
        if (talkTarget == Slot.Channel)
            SetTalk(null);
        keySpent[(int)Slot.Channel] = keyDown[(int)Slot.Channel];
        if (mayTalk)
            (mutesOver, muteOverAt) = (mutesOver + 1, Environment.TickCount64);
    }

    /// <summary>
    /// We are back where a mute with an end counted when the connection ended. If its time has passed since then,
    /// nobody tells us any more that it is over, but it is, and the microphone is off as well. The server has just said
    /// what time it is. Call under the lock.
    /// </summary>
    private void SeeMuteLeft()
    {
        var left = muteLeft;
        muteLeft = null;
        if (left is not { } was || (channel.Wanted as Destination.Channel)?.CommunityId != was.Community)
            return;
        if (channel.Active?.ServerNow is { } now && now < was.Until)
            return; // it still counts, or staff have taken it back
        MuteRanOut(mayTalk: !was.Deafened && !QuietByStaff);
    }

    /// <summary>Empty when a frame may be transmitted right now, otherwise the reason.</summary>
    private string WhyNotTransmitting()
    {
        if (!settings.HasConsent)
            return "consent needed";
        if (settings.Offline)
            return "offline";
        if (settings.Panic)
            return "panic is on";
        if (micTest)
            return "microphone test";
        if (settings.Deafened)
            return "deafened";
        if (settings.Mode == TransmitMode.AlwaysOff)
            return "mic mode is Always Off";
        if (Stage.ForNobody)
            return "the megaphone is held, and nothing is announced";
        if (rooms.All(r => r.Active == null))
            return held != null ? "voice is on hold" : "not connected";
        if (rooms.All(r => r.Active is null or { Traffic.Off: true }))
            return "there is no voice on this server right now";
        var target = OnNow;
        if (QuietByStaff && (target ?? talkToOrder[0]) == Slot.Channel)
            return staffDeafened ? "Staff deafened you here." : "Staff muted you here.";
        if (target is { } slot)
            return Room(slot).Active is not { } there ? "not connected"
                : there.CanSend ? ""
                : "the voice connection isn't up";
        if (settings.Mode != TransmitMode.PushToTalk)
            return "your mics are muted";
        return keyDown.Contains(true) ? "release and press push-to-talk again" : "push-to-talk not held";
    }

    private void OnMicFrame(int capturedEpoch, short[] pcm)
    {
        lock (sync)
        {
            if (mic == null || capturedEpoch != talkEpoch)
                return; // captured before a switch
            if (!micTest && talkTarget is { } there && Room(there).Active is { HasPeople: false } && !Stage.Announcing)
            {
                // Nobody is here, so nothing is sent or kept. The microphone stays open: it must never open by itself
                // because somebody comes. Whether we speak is still looked at, for the icon over our head.
                processor?.Dispose();
                (processor, micLevel, audience) = (null, 0, 0);
                if (WhyNotTransmitting() == "" && (alone ??= new()).Process(pcm, settings).Count > 0)
                    lastSpoke = Environment.TickCount64;
                return;
            }
            alone?.Dispose();
            alone = null;
            var frames = (processor ??= new()).Process(pcm, settings);
            micLevel = processor.Meter;
            if (micTest)
            {
                testEncoder ??= new();
                if (micTestAudible)
                    foreach (var f in frames)
                        Mixer.Monitor(testEncoder.Encode(f));
                return;
            }
            if (frames.Count == 0 || WhyNotTransmitting() != "")
                return;
            lastSpoke = Environment.TickCount64;
            var to = talkTarget!.Value;
            var session = Room(to).Active!;
            audience = session.Peers.Count(p => InRange(to, p.Name) && !IsBlocked(p.Name));
            // With nobody to hear us our words don't leave this PC. Who hears an announcement only the server knows,
            // and before it has agreed to one nothing goes out at all.
            if (Stage.Announcing ? !Stage.GoesOut : audience == 0)
                return;
            foreach (var f in frames)
                session.Send(f, Stage.Announcing && Stage.Marked);
            lastSent = Environment.TickCount64;
        }
    }
}
