// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Collections.Concurrent;
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Owns the rooms, the microphone and the transmit gate. Nothing connects and no device is opened before consent. Rooms
/// run side by side, but the microphone goes to one of them at most, and is open only while transmitting or during a
/// local test. Changing, leaving or losing a room turns its microphone off at once; only the player, or their own
/// setting for new places, turns one on again. Staff and the server never turn on one that was off. Whatever is wrong
/// with the server ends every connection to it and turns every microphone off.
/// </summary>
public sealed partial class VoiceController
{
    private readonly VoiceSettings settings;
    private readonly IAudioBackend audio;
    private readonly Action<string> log;
    private readonly Lock sync = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly CancellationTokenSource stop = new();
    private bool unloading; // as for an update: every place ends, but the player hasn't left any
    private readonly RoomSlot near;
    private readonly RoomSlot channel;
    private readonly RoomSlot party;
    private readonly RoomSlot call;
    private readonly RoomSlot line;
    private readonly RoomSlot[] rooms;
    private readonly Task[] loops;
    private readonly AccountClient api;
    private readonly SemaphoreSlim accountGate = new(1);
    private int dirty;

    // our own character and where it is; null until the game has told us
    private string? name;
    private GameLocation? location;

    private sealed record Surroundings(
        IReadOnlyDictionary<string, Nearby> Players,
        Vector3? Self,
        long ReadAt
    );

    private volatile Surroundings around = new(new Dictionary<string, Nearby>(), null, long.MinValue / 2);
    private readonly DeadMute deadMute;

    // friends and Free Company, remembered while they are out of sight
    private readonly ConcurrentDictionary<string, Relation> relations = new();
    private IReadOnlySet<string> friends = new HashSet<string>();
    private int blocksVersion;
    private string accessKeyServer; // the server that the access key in the settings belongs to

    public VoiceController(
        VoiceSettings settings,
        IAudioBackend audio,
        Action<string>? log = null,
        TimeSpan? mapSettle = null
    )
    {
        if (settings.Upgrade())
            Unsaved();
        this.settings = settings;
        accessKeyServer = ServerKey;
        deadMute = new(settings);
        this.audio = audio;
        (lastMode, lastInputDevice) = (settings.Mode, settings.InputDevice);
        this.log = LimitedLog(log ?? (_ => { }));
        MapSettle = mapSettle ?? TimeSpan.FromSeconds(1);
        Mixer = new(Gain)
        {
            Muffle = Muffle,
            MusicGain = id => Stage!.Music(id),
            Dull = () => settings.FloorMuffle,
            Reading = LowerArea,
        };
        speakers = new(audio, Mixer, () => wake.Release(), this.log);
        api = new(settings, Unsaved);
        near = new(this, Slot.Nearby, sync, settings, this.log);
        channel = new(this, Slot.Channel, sync, settings, this.log);
        party = new(this, Slot.Party, sync, settings, this.log);
        call = new(this, Slot.Call, sync, settings, this.log);
        line = new(this, null, sync, settings, this.log);
        rooms = [near, channel, party, call]; // in the order of Slot
        Calls = new(this, sync, settings, line, call);
        Invites = new(this, sync, settings, line);
        Communities = new(this, sync, settings, line, channel);
        Profiles = new(this, sync, settings, line);
        Flyers = new(this, sync, settings, line);
        Pictures = new(this, sync, settings, line);
        Supporter = new(this, sync, settings, line);
        Stage = new(this, sync, settings, channel, audio);
        Reports = new(this, sync, settings, line);
        loops =
        [
            .. rooms.Append(line).Select(r => Task.Run(() => r.Run(stop.Token))),
            Task.Run(DeviceLoop),
            Task.Run(NearLoop),
        ];
    }

    /// <summary>
    /// The log is a file that players pass on when something doesn't work: its size is limited, and addresses and
    /// folders are hidden.
    /// </summary>
    private Action<string> LimitedLog(Action<string> file)
    {
        var budget = new Meter(100_000, 100);
        Action<string> write = line => file(Folders.Hide(line));
        return message =>
        {
            var most = message.Length > 4000 ? message[..4000] : message;
            if (budget.Take(100 + most.Length))
                write(Addresses.Hide(most, settings.ServerUrl, SpareAddress));
        };
    }

    public VoiceMixer Mixer { get; }

    /// <summary>Contacts and calls.</summary>
    public Calls Calls { get; }

    /// <summary>Invites to venues and groups.</summary>
    public Invites Invites { get; }

    /// <summary>Venues and groups, with their channels.</summary>
    public Communities Communities { get; }
    public Profiles Profiles { get; }
    public Flyers Flyers { get; }
    public Pictures Pictures { get; }
    public Supporter Supporter { get; }

    /// <summary>Announcing and music in the channel we are in.</summary>
    public Stage Stage { get; }

    /// <summary>Reports about players to whoever runs the voice server.</summary>
    public Reports Reports { get; }

    internal VoiceSession? SessionOf(Slot slot) => Room(slot).Active; // for tests

    internal TimeSpan MapSettle { get; }

    /// <summary>
    /// What the server we are connected to can do, see <see cref="ServerFeatures"/>. 0 while we aren't connected.
    /// </summary>
    public int Features => Connected?.Features ?? 0;

    /// <summary>
    /// How long it is until this time on the server's clock, never less than nothing. Null: we aren't connected, or the
    /// server doesn't say what time it is.
    /// </summary>
    public TimeSpan? Until(long time) =>
        Connected?.ServerNow is { } now ? TimeSpan.FromMilliseconds(Math.Clamp(time - now, 0, int.MaxValue)) : null;

    private VoiceSession? Connected
    {
        get
        {
            if (line.Active is { } session)
                return session;
            foreach (var room in rooms)
                if (room.Active is { } other)
                    return other;
            return null;
        }
    }

    /// <summary>
    /// Everything the windows show. `drawing`: called for every frame, so who is talking may be a tenth of a second
    /// old, see <see cref="PeopleIn"/>.
    /// </summary>
    public VoiceStatus Status(bool drawing = false)
    {
        lock (sync)
        {
            var why = WhyNotTransmitting();
            return new(
                View(near, why, drawing),
                View(channel, why, drawing),
                View(party, why, drawing),
                View(call, why, drawing),
                new(
                    partyView != null,
                    party.Wanted is Destination.Party { Echo: true },
                    partyView is { } all ? 1 + all.Own.Count + all.Matched.Count : 0
                )
                {
                    Mixed = Mixed,
                    InNew = InNew,
                },
                Calls.Status(),
                Communities.Status(),
                Stage.Status(),
                why == "" ? talkTarget : null,
                why == "" && Environment.TickCount64 - lastSent < 200,
                why,
                micError,
                mic == null ? 0 : micLevel,
                mic != null,
                micTest,
                new(ProofNeeded, proving != null, proof.Open, proof.Error, proof.About),
                rooms.Append(line).Any(r => r.Active is { Verified: false }),
                held is { } h && h.Server == ServerKey ? new(h.Code, h.About, CanReplaceKey) : null
            )
            {
                Speaking = why == "" && Environment.TickCount64 - lastSpoke < 200,
                To = talkToOrder[0],
                Choices = Choices,
                Pause = Paused,
                Moved = settings.OneKey && Environment.TickCount64 - talkToMovedAt < MovedMs,
                StillOff = stillOff && talkTarget == null && !settings.Deafened,
                Waits = WaitingMic,
                SpeakerError = speakers.Error,
                StaffMuted = staffMuted,
                MutedUntil = staffMuted ? mutedUntil : 0,
                MuteOver = !QuietByStaff && Environment.TickCount64 - muteOverAt < MovedSaidMs ? mutesOver : 0,
                Offline = settings.Offline,
                Invites = Invites.Status(),
                StaffDeafened = staffDeafened,
                ByStaff =
                    channel.Wanted != null && Environment.TickCount64 - movedHereAt < MovedSaidMs ? movedHere : null,
            };
        }
    }

    /// <summary>What a list of people depends on, apart from who is talking.</summary>
    private readonly record struct Basis(
        VoiceSession Session,
        int Changes,
        bool Open,
        object People,
        object? Blocked,
        PartyView? Party,
        float Master,
        float Area,
        float InChannel,
        float InParty,
        float Reach,
        bool Silent,
        bool Test,
        bool KnownOnly,
        bool OnlyParty,
        object Around
    );

    private readonly (Basis From, long At, IReadOnlyList<PeerView> List)[] drawnPeople = new (
        Basis,
        long,
        IReadOnlyList<PeerView>
    )[4];

    private const int DrawnMs = 100;

    /// <summary>
    /// Everybody in a place, by name. Building the list is slow when it is crowded, so for drawing it is kept for a
    /// moment, but never beyond a change of its <see cref="Basis"/>: only who is talking can be a tenth of a second
    /// old.
    /// </summary>
    private IReadOnlyList<PeerView> PeopleIn(Slot slot, VoiceSession? session, bool open, bool drawing)
    {
        ref var last = ref drawnPeople[(int)slot];
        if (session == null)
        {
            last = default;
            return [];
        }
        var from = new Basis(
            session,
            session.Changes,
            open,
            settings.People,
            settings.Blocked,
            Volatile.Read(ref partyView),
            settings.MasterVolume,
            settings.AreaVolume,
            VolumeInChannels,
            settings.PartyVolume,
            settings.Proximity ? settings.MaxDistance : -1,
            settings.Panic || settings.Deafened || (slot == Slot.Channel && staffDeafened),
            micTest,
            settings.KnownOnly,
            onlyParty,
            around
        );
        if (drawing && last.List != null && Environment.TickCount64 - last.At < DrawnMs && last.From == from)
            return last.List;
        var peers = session
            .Peers.OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(peer =>
            {
                var voice = Mixer.Get(peer.Id);
                return new PeerView(
                    peer.Name,
                    voice?.Speaking ?? false,
                    InRange(slot, peer.Name),
                    Find(peer.Name)?.Distance,
                    voice?.FramesReceived ?? 0,
                    open ? Loudness(new(slot, peer.Id, peer.Name)) : 0,
                    IsBlocked(peer.Name),
                    InParty(peer.Name),
                    RelationTo(peer.Name),
                    peer.Deafened && !IsBlocked(peer.Name),
                    QuietAsDead(slot, peer.Name)
                )
                {
                    StaffMuted = peer.StaffMuted && !IsBlocked(peer.Name),
                    StaffDeafened = peer.StaffDeafened && !IsBlocked(peer.Name),
                    Look = peer.Look,
                };
            })
            .ToList();
        foreach (var peer in peers)
        {
            Saw(peer.Name, new LastLook(peer.Look, null));
            Pictures.Follow(peer.Name, peer.Look?.Face);
        }
        if (drawing)
            last = (from, Environment.TickCount64, peers);
        return peers;
    }

    private RoomStatus View(RoomSlot room, string why, bool drawing)
    {
        var session = room.Active;
        var slot = room.Id!.Value;
        // between the two voices of the party we show as connecting: nobody hears us, and we hear nobody
        var between = session is { Between: true };
        var open = session?.Line == VoiceLine.Open && !between;
        var peers = PeopleIn(slot, between ? null : session, open, drawing);
        var label = room.Wanted switch
        {
            Destination.Map d => location?.Label ?? d.Label,
            Destination.Channel d => Communities.Label(d) ?? d.Label,
            { } d => d.Label,
            _ => "",
        };
        return new(
            !settings.HasConsent ? VoiceState.NeedsConsent
                : between ? VoiceState.Connecting
                : room.State,
            room.Wanted,
            label,
            why == "" && talkTarget == slot,
            open && !(room == channel && QuietByStaff)
                ? peers.Count(p => p.InRange && !p.Blocked && !p.Deafened && !p.StaffDeafened)
                : 0,
            peers,
            room.Error,
            session?.Line ?? VoiceLine.Connecting,
            session?.Traffic ?? TrafficStatus.Normal,
            // blocked people never show as deafened, so they aren't counted
            open ? peers.Count(p => p.InRange && (p.Deafened || p.StaffDeafened)) : 0
        )
        {
            About = room.About,
        };
    }

    /// <summary>Call after changing mute, mode, device or consent settings.</summary>
    public void SettingsChanged()
    {
        lock (sync)
        {
            ClearMicFault();
            reopenAudio = true;
            if (settings.Mode is TransmitMode.PushToTalk or TransmitMode.AlwaysOff)
                SetTalk(null);
            if (lastInputDevice != settings.InputDevice)
            {
                (lastInputDevice, keptMic) = (settings.InputDevice, null);
                NoneWasOn();
            }
            if (lastMode != settings.Mode)
            {
                lastMode = settings.Mode;
                resumeMic = keptMic = null;
                NoneWasOn();
                openCallMic = stillOff = false;
                if (lastMode == TransmitMode.AlwaysOn)
                    TurnOnUnlessBusy(
                        settings.OneKey ? talkToOrder[0]
                        : Calls.On ? Slot.Call
                        : talkToOrder.Concat(Choices).FirstOrDefault(IsPlace, Slot.Nearby)
                    );
            }
            if (!settings.HasConsent)
            {
                micTest = false;
                Calls.Reset();
                Invites.Reset();
                Communities.Reset();
                Profiles.Reset();
                Flyers.Reset();
                Pictures.Reset();
                Supporter.Reset();
                foreach (var r in rooms)
                    Go(r, null);
                line.Want(null);
            }
            if (settings.Deafened)
                Stage.EndAnnouncement();
            SeePause(); // goofy mode may have been switched
            AutoJoinParty();
        }
        wake.Release();
    }

    public void OnLogout()
    {
        lock (sync)
        {
            CancelProof();
            lastCharacter = name ?? lastCharacter;
            name = null;
            location = null;
            (edge, outside) = (null, null);
            partyView = null;
            partyLeft = wholeParty = micTest = false;
            // these are about this character; any other hold is about the server and stays until the player decides
            if (held is { Code: "signed-in-elsewhere" or "banned-here" or "warned" })
                held = null;
            api.ForgetAll(); // the next login signs in anew
            relations.Clear();
            friends = new HashSet<string>();
            Calls.Reset();
            Invites.Reset();
            Communities.Reset();
            Profiles.Reset();
            Flyers.Reset();
            Pictures.Reset();
            Supporter.Reset();
            Reports.Reset();
            foreach (var r in rooms)
                if (r.Wanted != null)
                    Go(r, null);
            line.Want(null);
        }
    }

    /// <summary>
    /// Leaves everything, before another server address is used. The line for calls comes back by itself.
    /// </summary>
    public void Disconnect()
    {
        lock (sync)
        {
            LeaveParty();
            CancelProof();
            held = null;
            api.ForgetAll();
            Calls.Reset();
            Invites.Reset();
            Communities.Reset();
            Profiles.Reset();
            Flyers.Reset();
            Pictures.Reset();
            Supporter.Reset();
            foreach (var r in rooms)
                Go(r, null);
            line.Want(null);
        }
    }

    /// <summary>True once after something in the settings changed by itself and should be saved.</summary>
    public bool TakeUnsaved() => Interlocked.Exchange(ref dirty, 0) != 0;

    internal void Unsaved() => Interlocked.Exchange(ref dirty, 1);

    internal void Say(string message) => log(message);

    internal CancellationToken Stopping => stop.Token;

    /// <summary>Our own character, once the game has told us.</summary>
    public string? CharacterName => name;

    /// <summary>The device loop has something to look at.</summary>
    internal void Woken() => wake.Release();

    public async ValueTask DisposeAsync()
    {
        if (stop.IsCancellationRequested)
            return;
        EchoPeer? echoPeer;
        lock (sync)
        {
            unloading = true;
            micTest = false;
            (echoPeer, echo) = (echo, null);
            Calls.Reset(); // hangs up, so that nobody is left waiting
            foreach (var r in rooms.Append(line))
                r.Want(null);
        }
        await stop.CancelAsync();
        lock (sync)
            foreach (var r in rooms.Append(line))
                r.Cancel();
        wake.Release();
        var music = Stage.CloseAsync(); // not after all the rest: another program gets its volume back with it
        await Task.WhenAll(loops);
        await music;
        if (echoPeer != null)
            await echoPeer.DisposeAsync();
        testEncoder?.Dispose();
        processor?.Dispose();
        alone?.Dispose();
        api.Dispose();
    }
}
