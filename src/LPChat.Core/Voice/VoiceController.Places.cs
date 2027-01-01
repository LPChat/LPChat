// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>Entering and leaving places: what the player asks for, and what follows from it.</summary>
public sealed partial class VoiceController
{
    // ---- intents (any thread, never block) ----

    /// <summary>
    /// Joins the people around us, beside whatever else we are in. "Talk to" stays where it is, and the microphone
    /// follows the setting for new places. False if we are there already.
    /// </summary>
    public bool JoinNearby()
    {
        lock (sync)
        {
            RetryLineNow();
            if (near.Wanted != null || !settings.IsOn)
                return false;
            Go(near, new Destination.Map());
            return true;
        }
    }

    /// <summary>
    /// It stays left until the player joins or logs in again or, if it is joined automatically, gets to another place,
    /// see <see cref="SeeLeft"/>. False if we weren't there.
    /// </summary>
    public bool LeaveNearby()
    {
        lock (sync)
        {
            if (near.Wanted == null)
                return false;
            Go(near, null);
            leftNearbyIn = location?.Room ?? "";
            return true;
        }
    }

    // Where nearby voice was left, as in GameLocation.Room, or "" if nobody knew then. Null: it wasn't left by hand.
    private string? leftNearbyIn;

    /// <summary>
    /// We aren't in nearby voice, and this place is certain. If it is another one than where that was left, it is
    /// joined as after a login: whoever left didn't want to hear the people there. What lies between doesn't count,
    /// like a loading screen or a duty. If it isn't joined automatically, or on hold, it stays left here as well, and
    /// the next place counts.
    /// </summary>
    private void SeeLeft(GameLocation where)
    {
        if (leftNearbyIn is not { } left || left == where.Room || Paused != NearbyPause.None)
            return;
        leftNearbyIn = where.Room;
        if (left != "" && settings is { IsOn: true, AutoJoinMap: true } && held == null)
            Go(near, new Destination.Map());
    }

    /// <summary>
    /// Enters a channel of a venue or a group, instead of the one we are in. Nearby voice goes on beside it. The player
    /// wants to talk there now, so every microphone goes off and "Talk to" points there. Then the setting for new
    /// places decides about this one: "as it was" counts one that was on nearby, in the last channel or in the party,
    /// also if that connection was lost a moment ago, but not one in a call. `back`: into the channel they were in
    /// before a logout, and then one that was on there counts too.
    /// </summary>
    public void JoinChannel(
        CommunityView community,
        ChannelView channelView,
        string? password = null,
        bool back = false
    )
    {
        lock (sync)
        {
            Communities.Elsewhere();
            RetryLineNow();
            if (!settings.IsOn)
                return;
            back |= Communities.GoesBack(community.Id, channelView.Id);
            var micWasOn =
                OwnMic is Slot.Nearby or Slot.Channel or Slot.Party
                || (back && channel.WasOn)
                || (
                    resumeMic is Slot.Nearby or Slot.Channel or Slot.Party
                    && Environment.TickCount64 <= Room(resumeMic.Value).MayComeOnUntil
                );
            Go(
                channel,
                new Destination.Channel(
                    settings.ServerUrl,
                    community.Id,
                    channelView.Id,
                    password,
                    $"{community.Name} / {channelView.Name}"
                )
                {
                    Kind = community.Kind,
                }
            );
            SetTalk(null);
            keptMic = null;
            foreach (var r in rooms)
                if (r != channel)
                    StayMuted(r); // and none comes on there later
            Point(Slot.Channel);
            talkToDuringRest = null;
            MovedByItself(seen: true);
            (resumeMic, lostWhileDeafened) = (micWasOn ? Slot.Channel : null, micWasOn && settings.Deafened);
        }
    }

    /// <summary>Leaves the channel, of a venue or of a group. We stay a member.</summary>
    public bool LeaveChannel()
    {
        lock (sync)
        {
            Communities.Elsewhere();
            if (channel.Wanted == null)
                return false;
            Go(channel, null);
            return true;
        }
    }

    /// <summary>
    /// Leaves the channel only if it belongs to a venue, or to a group, also while we are still connecting. False if we
    /// are in none of that kind, and then nothing is left. Looking and leaving are one step, because staff can move us
    /// at any moment.
    /// </summary>
    public bool LeaveChannel(CommunityKind kind)
    {
        lock (sync)
        {
            // drops a click on the venue of this house too: only venues have one
            if (kind == CommunityKind.Venue)
                Communities.Elsewhere();
            if (channel.Wanted is not Destination.Channel at || at.Kind != kind)
                return false;
            Go(channel, null);
            return true;
        }
    }

    /// <summary>
    /// Leaves everything at once: a call, also one we are making, the party's voice, the channel and nearby. Nothing
    /// comes back by itself before the next login, the next party or, for nearby voice, the next area, and no
    /// microphone is on. The way back into a channel, and a venue we were about to enter, are dropped too. A call that
    /// rings here goes on ringing. False if we were nowhere.
    /// </summary>
    public bool LeaveAll()
    {
        lock (sync)
        {
            var calling = Calls.Busy && !Calls.Ringing;
            var any = calling || rooms.Any(r => r != call && r.Wanted != null);
            if (calling)
                Calls.Stop();
            LeaveParty();
            LeaveChannel();
            LeaveNearby();
            Communities.GoBack(false);
            return any;
        }
    }

    /// <summary>The player tries again, so the line needn't wait any longer.</summary>
    private void RetryLineNow() => lineRetryAt = Environment.TickCount64 - LineRestMs;

    /// <summary>
    /// Every deliberate move goes through here. The place starts muted, in every mode; but for a call and the echo test
    /// <see cref="Arrived"/> then follows the settings. Zone changes and lost connections use Bump directly. When a
    /// place is over "Talk to" goes elsewhere, see <see cref="PlaceOver"/>.
    /// </summary>
    internal void Go(RoomSlot room, Destination? destination)
    {
        var goes = destination is null or Destination.Party { Echo: true };
        if (goes && room.Wanted is not (null or Destination.Party { Echo: true }))
            room.WasOn = MicIsOn(room);
        room.Want(destination);
        if (room == near)
            leftNearbyIn = null;
        if ((room == party || room == call) && resumeMic == room.Id)
            resumeMic = null;
        if (room == party && destination is not Destination.Party { Echo: false })
            onlyParty = false; // or nobody would be left to hear
        if (room == channel)
            staffMove = null;
        room.Arriving = room == near || room == channel || destination is Destination.Party { Echo: false };
        if (room.Arriving)
            MayComeOn(room);
        if (destination != null)
            PlaceBegins();
    }

    /// <summary>
    /// Staff have moved us to another channel of the venue we are in, and we follow. `said`: its id and its name.
    /// Announcing and our music end as when we leave. The microphone follows the setting for new places, but never
    /// comes on by this, see <see cref="Arrived"/>, and none that waits for its place gets more time. Returns "", or
    /// why we stay out instead. Call under the lock.
    /// </summary>
    internal string Follow(RoomSlot room, Destination? from, string said)
    {
        var parts = said.Split(' ', 2);
        if (
            room != channel
            || from is not Destination.Channel here
            || Names.Token(parts[0]) is not { Length: > 0 } channelId
        )
            return "removed";
        var now = Environment.TickCount64;
        while (staffMoveTimes.TryPeek(out var first) && now - first > 60_000)
            staffMoveTimes.Dequeue();
        if (staffMoveTimes.Count >= MostMoves)
            return "moved-too-often"; // so that moving can't go on without end
        staffMoveTimes.Enqueue(now);
        var community = Communities.Find(here.CommunityId);
        // a hidden channel may not be in our list yet
        var channelName = community?.Channels.FirstOrDefault(c => c.Id == channelId)?.Name
            ?? Names.Shown(parts.ElementAtOrDefault(1));
        // moved before we had connected: nothing is on that could stay on
        var micWaited = resumeMic == Slot.Channel;
        if (micWaited)
            resumeMic = null;
        room.Want(
            here with
            {
                ChannelId = channelId,
                Password = null,
                Label = $"{community?.Name ?? here.Label.Split(" / ")[0]} / {channelName}",
            }
        );
        room.Arriving = true;
        staffMove = (
            channelName,
            (micWaited || resumeMic == Slot.Channel) && settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn,
            now + MovedInMs
        );
        return "";
    }

    // The pause of the last certain place. It still counts between two places, so that nothing comes on between two
    // duties.
    private NearbyPause lastPause;

    /// <summary>
    /// Nearby voice rests here: we stay in it, but there is no connection, so nothing is sent and nobody is heard.
    /// </summary>
    internal NearbyPause Paused =>
        name == null || (lastPause == NearbyPause.Duty && settings.GoofyMode == true) ? NearbyPause.None : lastPause;

    /// <summary>
    /// The character's place has changed. Only nearby voice reacts; everything else stays connected. `sign`: what the
    /// game says of a duty or a match while the place isn't certain. The pause begins with the first sign of one, and
    /// ends only in a certain place without any.
    /// </summary>
    public void OnLocation(string characterName, GameLocation? where, NearbyPause sign = NearbyPause.None)
    {
        lock (sync)
        {
            if (settings.Offline)
                return; // to us nobody is logged in
            var (firstLogin, wasInMatch) = (name == null, InMatch);
            var roomChanged = where?.Room != location?.Room;
            name = characterName;
            location = where;
            if (where == null || roomChanged)
                (partyRead, certainSince) = (false, Environment.TickCount64); // who is in the party is read anew here
            if (firstLogin)
                (lastPause, nearbyResting) = (NearbyPause.None, false);
            if (where != null)
                lastPause = where.Pause;
            if (where == null && sign > lastPause)
                lastPause = sign; // the game already says what comes
            if (InMatch && !wasInMatch)
                ForgetOthers();
            if (roomChanged)
                Stage.EndAnnouncement();
            if (roomChanged)
                Stage.SeeReach(); // whoever leaves a venue doesn't hear the rest of an announcement there
            if (roomChanged)
                deadMute.Forget();
            if (where is { House: not null })
                SeeDoor(where);
            if (firstLogin)
                Communities.LoggedIn(again: !loggedInCharacters.Add(characterName), cameBack);
            if (firstLogin)
                foreach (var r in rooms)
                    if (r.Wanted is not (null or Destination.Map))
                        r.Bump(); // was waiting for a name
            if (firstLogin && !cameBack)
                near.WasOn = party.WasOn = false; // a login begins anew, but for the way back into a channel
            if (firstLogin && characterName != lastCharacter)
                NoneWasOn();
            if (firstLogin)
                leftNearbyIn = ""; // if it isn't joined now, the next area counts
            if (firstLogin && near.Wanted == null && settings.IsOn && settings.AutoJoinMap)
                Go(near, new Destination.Map());
            else if (roomChanged && near.Wanted != null)
            {
                near.Bump();
                near.Arriving = true;
                MayComeOn(near);
            }
            else if (where != null && near.Wanted == null)
                SeeLeft(where);
            SeePause();
            if (where != null && !partyRead && Environment.TickCount64 - certainSince >= PartyLateMs)
                PartyIsRead();
            if (firstLogin)
                cameBack = false;
        }
    }

    // ---- rooms (callbacks from RoomSlot, under the lock) ----

    private RoomSlot Room(Slot slot) => rooms[(int)slot];

    /// <summary>What this destination has to wait for, or null.</summary>
    internal VoiceState? WaitingFor(Destination destination) =>
        held is { Trying: false } h && h.Server == ServerKey ? VoiceState.Held
        : destination is Destination.Map && Paused != NearbyPause.None ? VoiceState.Paused
        : name == null || (destination is Destination.Map && location == null) ? VoiceState.WaitingForMap
        : ProofNeeded ? VoiceState.WaitingForProof
        : null;

    internal (string Name, object Target) Target(Destination destination) =>
        (
            name!,
            destination switch
            {
                Destination.Channel c => new
                {
                    kind = "channel",
                    serverId = c.CommunityId,
                    channelId = c.ChannelId,
                    password = c.Password,
                },
                Destination.Party { Echo: true } => new { kind = "party", members = Array.Empty<string>() },
                Destination.Party => PartyPayload(),
                Destination.Call q => new { kind = "call", callId = q.CallId },
                Destination.Line => LinePayload(),
                _ => new { kind = "map", room = location!.Room },
            }
        );

    internal void RoomLost(RoomSlot room)
    {
        if (room == line)
        {
            Calls.LineLost();
            return;
        }
        if (keptMic != null && keptMic == room.Id)
        {
            (resumeMic, keptMic, lostWhileDeafened) = (keptMic, null, true);
            MayComeOn(room);
        }
        if (talkTarget == room.Id)
        {
            lostWhileDeafened = false;
            var ownMic = OwnMic;
            if (Stage.Announcing)
                NoneComesOn();
            // The megaphone is let go too. The rest of that sentence is for the venue, so no other microphone comes
            // back on.
            SetTalk(null);
            resumeMic = ownMic == room.Id ? ownMic : null;
            MayComeOn(room);
        }
        else if (Stage.Announcing && Stage.Before == room.Id)
            Stage.NothingAfter(); // without the announcement it would have gone off just now
        Mixer.Clear(room.Id);
        if (room.Wanted == null && resumeMic == room.Id)
            resumeMic = null; // the place is over, and its microphone has nothing to do with the next one
        if (room == channel)
        {
            if (room.Wanted == null)
                muteLeft = null;
            else if (staffMuted && mutedUntil != 0)
                muteLeft = (mutedIn, mutedUntil, staffDeafened); // it may run out before we are back
            muteOverAt = long.MinValue / 2; // said where it was, and nowhere else
            // told anew in the next channel, and nothing from here comes back there
            (staffMuted, staffDeafened, takenByStaff) = (false, false, false);
            Stage.Lost();
            if (room.Wanted == null && !unloading)
                Communities.NotInChannel();
            SeeDistance();
        }
        if (room == party)
            DropEcho();
        if (room == party && room.Wanted == null)
            onlyParty = false;
        if (room == call && room.Wanted == null)
            Calls.RoomGone();
        if (room != call && room.Wanted == null)
            PlaceOver(room.Id!.Value); // a call does this itself, because it exists before it has a room
        wake.Release();
    }

    internal void RoomOpened(RoomSlot room, int blocksSent)
    {
        if (held is { Trying: true })
            held = null; // we are let in again
        if (blocksSent != blocksVersion)
            _ = room.Active!.TellAsync("blocks", new { list = Blocks().List }); // changed while connecting
        TellSwitches();
        if (room == line)
        {
            lineTold = "";
            Calls.LineOpened();
            Invites.LineOpened();
            Communities.LineOpened();
            Profiles.LineOpened();
            return;
        }
        if (room.Wanted is Destination.Party d)
        {
            if (d.Echo)
                StartEcho(room.Active!);
            else
                TellParty(); // the members or the chosen voice may have changed while connecting
        }
        if (room == channel)
            Stage.Opened();
        if (room == channel)
            TellClose(); // before our first word, so that it goes only to people who are close
        if (room.Wanted is Destination.Channel here)
            Communities.Entered(here);
        if (!room.Active!.Between) // else TellParty says when we are there
            Arrived(room);
        wake.Release();
    }

    /// <summary>
    /// How much voice the server can still pass on. When that is used up there is none for a while: the microphone goes
    /// off as if we had gone somewhere else, and only the player turns it on again.
    /// </summary>
    internal void TrafficTold(RoomSlot room, VoiceSession from)
    {
        if (room == line || !from.Traffic.Off)
            return;
        if (talkTarget == room.Id)
            SetTalk(null);
        if (keptMic == room.Id)
            keptMic = null;
        if (room == channel)
            takenByStaff = false;
        if (room == channel)
            Stage.EndMusic(TrafficStatus.UsedUp);
    }

    /// <summary>A message about a room, in order.</summary>
    internal void RoomTold(RoomSlot room, VoiceSession from, string what, JsonElement data, CommunityNews? news)
    {
        if (room == channel && what == "stage")
            Stage.Told(from, data);
        if (room == channel && what == "quiet")
        {
            mutedUntil = Communities.Milliseconds(data, "smuteUntil");
            mutedIn = (room.Wanted as Destination.Channel)?.CommunityId ?? "";
            StaffSaid(LineUser.Yes(data, "smute"), LineUser.Yes(data, "sdeaf"), LineUser.Yes(data, "over"));
        }
        if (room != line)
            return;
        Calls.Told(what, data);
        Invites.Told(what, data);
        Supporter.Told(what, data);
        Communities.Told(from, what, data, news);
        Stage.RolesAre();
        Stage.SeeAim();
        SeeDistance();
    }
}
