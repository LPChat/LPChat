// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// WaitingForProof: the player has to show that the character is theirs. Held: see <see cref="HoldStatus"/>.
/// </summary>
public enum VoiceState
{
    NeedsConsent,
    Idle,
    WaitingForMap,
    WaitingForProof,
    Connecting,
    Connected,
    Retrying,
    Held,
    Paused,
}

public abstract record Destination(string Label)
{
    public sealed record Map() : Destination("Area voice");

    /// <summary>
    /// A channel of a venue or of a group. The password is only kept while we are in it, to come back after a lost
    /// connection. Kind is kept here as well as in the list, because that can change while we are in one, and leaving a
    /// venue must never leave a group instead.
    /// </summary>
    public sealed record Channel(string ServerUrl, string CommunityId, string ChannelId, string? Password, string Label)
        : Destination(Label)
    {
        public CommunityKind Kind { get; init; }
    }

    /// <summary>Echo: a private rehearsal with the test echo. The real party is not told and hears nothing.</summary>
    public sealed record Party(bool Echo) : Destination(Echo ? "Echo test (only you)" : "Party");

    /// <summary>An answered call between two people.</summary>
    public sealed record Call(string CallId, string Label) : Destination(Label);

    /// <summary>Contacts and ringing. Nobody else is in it and it never carries voice.</summary>
    public sealed record Line() : Destination("");
}

/// <summary>
/// One place voice can be, with its own connection, epoch and retry loop. The controller owns one per <see
/// cref="Slot"/>, so that nothing in one of them disturbs the others, and one without a slot for the line.
/// </summary>
internal sealed class RoomSlot(VoiceController owner, Slot? id, Lock sync, VoiceSettings settings, Action<string> log)
{
    // errors after which there is no other try
    private static readonly HashSet<string> PermanentErrors =
    [
        "bad-access-key",
        "bad-server-url",
        "https-required",
        "not-a-member",
        "no-such-channel",
        "bad-room",
        "bad-name",
        "bad-party",
        "no-such-call",
        "different-server",
        "version-mismatch",
        "bad-character-name",
        "cant-protect",
        "no-new-people",
        "password-needed",
        "wrong-password",
        "channel-staff-only",
        "channel-chosen-only",
        "channel-vips-only",
        "too-many-attempts",
        "removed",
        "left",
        "kicked",
        "banned",
        "channel-deleted",
        "server-deleted",
        "venue-closed",
        "venue-vips-only",
        "replaced",
        "moved-too-often",
    ];

    private CancellationTokenSource changed = new();
    private int epoch;
    private volatile VoiceSession? active;
    private bool shuttingDown;

    public Slot? Id => id;
    public Destination? Wanted { get; private set; }
    public VoiceSession? Active => active;
    public VoiceState State { get; private set; } = VoiceState.Idle;
    public string? Error { get; set; }

    /// <summary>
    /// With the next connection we get to another area, a channel or the party, and not to the same place after a lost
    /// connection. Only then the setting for new places counts.
    /// </summary>
    public bool Arriving { get; set; }

    /// <summary>
    /// Its microphone was on when we left it, or when it began to rest. With <see cref="NewAreaMic.KeepLastState"/> it
    /// is on again when we are back, unless the player has turned one off since then.
    /// </summary>
    public bool WasOn { get; set; }

    /// <summary>
    /// Its microphone may come on by itself only until then: hours later nobody expects that any more.
    /// </summary>
    public long MayComeOnUntil { get; set; }

    /// <summary>What belongs to the error, like the name of a venue.</summary>
    public string About { get; private set; } = "";

    /// <summary>Call under the lock.</summary>
    public void Want(Destination? destination)
    {
        Wanted = destination;
        Error = null;
        Bump();
    }

    /// <summary>
    /// Call under the lock. After this returns no frame can reach the previous room, and the microphone must be turned
    /// on again.
    /// </summary>
    public void Bump()
    {
        epoch++;
        active = null;
        // never show the old room as connected
        State = Wanted == null ? VoiceState.Idle : owner.WaitingFor(Wanted) ?? VoiceState.Connecting;
        owner.RoomLost(this);
        var old = changed;
        if (!shuttingDown)
            changed = new(); // else nobody would ever cancel it, and the game would wait for us
        _ = old.CancelAsync();
    }

    public async Task Run(CancellationToken stop)
    {
        VoiceSession? session = null;
        var failures = 0;
        var signsInAtOnce = true; // without a pause, once until a connection has lasted
        while (!stop.IsCancellationRequested)
        {
            if (session != null)
                await session.DisposeAsync();
            session = null;
            int startEpoch;
            Destination? destination;
            CancellationToken cancel;
            Uri? server = null;
            var character = "";
            string? token = null;
            var connectedSince = long.MaxValue;
            lock (sync)
            {
                startEpoch = epoch;
                cancel = changed.Token;
                destination = settings.IsOn ? Wanted : null;
                State = destination == null ? VoiceState.Idle : owner.WaitingFor(destination) ?? VoiceState.Connecting;
                if (State != VoiceState.Connecting)
                    failures = 0;
            }
            try
            {
                if (State != VoiceState.Connecting)
                    await Task.Delay(Timeout.Infinite, cancel);
                if (destination is Destination.Map)
                    await Task.Delay(owner.MapSettle, cancel); // zone data settles; nothing is sent meanwhile
                server = ServerPolicy.Validate(settings.ServerUrl);
                if (destination is Destination.Channel p && p.ServerUrl != settings.ServerUrl)
                    throw new VoiceException("different-server");
                object target;
                lock (sync)
                {
                    if (epoch != startEpoch)
                        continue;
                    (character, target) = owner.Target(destination!);
                }
                var signedIn = await owner.SignInAsync(server, character, cancel);
                token = signedIn.Session;
                IReadOnlyList<string> blocks;
                int blocksVersion;
                lock (sync)
                    (blocks, blocksVersion) = owner.Blocks();
                var current = session = new(signedIn, log)
                {
                    MostPeople = id switch
                    {
                        Slot.Nearby or Slot.Channel => 1200,
                        Slot.Party => 30,
                        Slot.Call => 5,
                        _ => 0,
                    },
                    PauseTimes = owner.PauseTimes,
                };
                current.LinkChanged += owner.Woken;
                current.TrafficChanged += () =>
                {
                    lock (sync)
                        if (epoch == startEpoch)
                            owner.TrafficTold(this, current);
                };
                if (id is { } slot)
                {
                    var renamed = new HashSet<string>();
                    current.PeerJoined += peer =>
                    {
                        owner.Mixer.Add(new(slot, peer.Id, peer.Name));
                        owner.Met(server, peer, current.Verified, renamed);
                    };
                    current.PeerLeft += peer => owner.Mixer.Remove(peer.Id);
                    current.OutsideCame += peer =>
                    {
                        owner.Mixer.Add(new(slot, peer.Id, peer.Name));
                        owner.Met(server, peer, current.Verified, renamed);
                    };
                    current.OutsideLeft += peer => owner.Mixer.Remove(peer.Id);
                    // A room we already left is not heard either.
                    current.Voice += (from, seq, opus) =>
                    {
                        if (active == current)
                            owner.Mixer.Push(from.Id, seq, opus);
                    };
                    current.Music += (from, stream, seq, opus) =>
                    {
                        if (active == current && slot == Slot.Channel && owner.Stage.IsDj(from.Id))
                            owner.Mixer.PushMusic(from.Id, stream, seq, opus);
                    };
                }
                current.Told += (what, data) =>
                {
                    var communities = CommunityFeed.Read(what, data);
                    lock (sync)
                        if (epoch == startEpoch)
                            owner.RoomTold(this, current, what, data, communities);
                };
                await current.ConnectAsync(character, target, blocks, cancel, voice: id != null);
                lock (sync)
                {
                    if (epoch != startEpoch)
                        continue;
                    active = current;
                    owner.Stay(signedIn);
                    State = VoiceState.Connected;
                    Error = null;
                    connectedSince = Environment.TickCount64;
                    owner.RoomOpened(this, blocksVersion);
                }
                throw new VoiceException(await current.Lost.WaitAsync(cancel)) { About = current.LastWords };
            }
            catch (OperationCanceledException)
            {
                // destination changed or shutting down
            }
            catch (Exception ex)
            {
                var code = (ex as VoiceException)?.Code ?? "error";
                if (ex is not VoiceException)
                    log($"connection error ({id}): {ex}");
                var forgotten = code == "session-over";
                var isElsewhere = false; // it may be at an address that nobody has asked yet
                lock (sync)
                {
                    if (epoch != startEpoch)
                        continue;
                    if (code == "moved" && (code = owner.Follow(this, destination, session?.LastWords ?? "")) == "")
                        continue; // staff have moved us to another channel
                    // the server doesn't know us any more. Either we asked for that, and are gone from here already, or
                    // it is a lost sign-in, and nothing on this PC goes by it
                    if (code == "deleted")
                        code = "session-over";
                    if (code == "session-over")
                        owner.ForgetSession(server!, character, token); // the next try signs in again
                    // the account is gone there, or we proved the character on another PC; the next try gets a new
                    // identity
                    if (code is "bad-account" or "other-character")
                        owner.ForgetAccount(server!, character);
                    if (VoiceController.Holds(code))
                    {
                        owner.Hold(server!, code, (ex as VoiceException)!.About);
                        continue;
                    }
                    // only if the sign-in asked for proof; otherwise it is an error like others, and the next try has
                    // to wait
                    if (code == "verify-needed" && owner.WaitingFor(destination!) == VoiceState.WaitingForProof)
                    {
                        Bump(); // goes on by itself once the player has proved the character
                        continue;
                    }
                    // no way in for a while, so the next try waits longer; the other places go on
                    var limited = code == "limited-now";
                    var giveUp = PermanentErrors.Contains(code);
                    if (giveUp)
                        Wanted = null;
                    Bump(); // cuts the voice like a manual switch
                    if (code == ServerConnection.Broken && token != null)
                        owner.Broke(server!, character, token);
                    if ((ex as VoiceException)?.Gone != null)
                        isElsewhere = owner.Gone(server!);
                    if (limited)
                        owner.StayMuted(this);
                    (Error, About) = (code, (ex as VoiceException)?.About ?? "");
                    State = giveUp ? VoiceState.Idle : VoiceState.Retrying;
                    cancel = changed.Token;
                    if (giveUp)
                        continue;
                }
                if (session != null)
                    await session.DisposeAsync();
                session = null;
                if (Environment.TickCount64 - connectedSince > VoiceSession.SteadyMs)
                    (failures, signsInAtOnce) = (0, true);
                var pause =
                    code == "limited-now" ? 60 * owner.PauseTimes * (1 + Random.Shared.NextDouble() / 2)
                    : isElsewhere ? 0
                    : forgotten && signsInAtOnce ? 0 // the server is there, and only wants us to sign in again
                    : owner.PauseBefore(failures++);
                if (forgotten)
                    signsInAtOnce = false;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(pause), cancel);
                }
                catch (OperationCanceledException) { }
            }
        }
        if (session != null)
            await session.DisposeAsync();
    }

    /// <summary>Call under the lock when the controller is shutting down.</summary>
    public void Cancel()
    {
        shuttingDown = true;
        _ = changed.CancelAsync();
    }
}
