// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// Our voice link to the server, for one place. Paused: the server passes no voice on for now, see <see
/// cref="TrafficStatus"/>. Full: it has as much to do as it can, and takes nobody else until there is room. For us that
/// is like a link that fails: we ask again and again.
/// </summary>
public enum VoiceLine
{
    Connecting,
    Open,
    Failed,
    Paused,
    Full,
}

/// <summary>
/// One place: the connection to the server, the people it tells us of, and the voice link. Microphones, volumes and who
/// should be heard are decided elsewhere. Another place always means a new session, so nothing that is said in this one
/// can end up there. Only the two voices of a party share one, see <see cref="CrossAsync"/>. Several threads meet here.
/// What they share is never changed, only replaced as a whole under the lock, so whoever looks at it doesn't wait. No
/// event is raised under the lock.
/// </summary>
public sealed class VoiceSession(SignedIn to, Action<string> log) : IAsyncDisposable
{
    public delegate void VoiceHandler(PeerCard from, uint seq, ReadOnlySpan<byte> opus);
    public delegate void MusicHandler(PeerCard from, uint stream, uint seq, ReadOnlySpan<byte> opus);

    /// <summary>
    /// A connection that held this long was a good one. After a shorter one the next try has to wait longer than the
    /// last.
    /// </summary>
    internal const int SteadyMs = 10_000;

    // how long a link may take to get ready, to open, and to end
    private const int ReadyMs = 5000;
    private const int OpensMs = 8000;
    private const int EndsMs = 1000;
    private const int CrossMs = 5000; // how long the server may take to bring us to the other voice of the party
    private const int SilenceMs = 100; // after a longer gap a new word begins, see Send

    /// <summary>Once for each time that somebody comes or goes, in the order the server says it.</summary>
    public event Action<PeerCard>? PeerJoined,
        PeerLeft;

    /// <summary>Just as it came, on a thread of the voice library. It may be late, or come twice.</summary>
    public event VoiceHandler? Voice;
    public event MusicHandler? Music;

    /// <summary>What the server says that is neither about people here nor about its traffic.</summary>
    public event Action<string, JsonElement>? Told;

    /// <summary>
    /// A link has opened, or one that was open has ended. By then <see cref="Line"/> says what comes of it.
    /// </summary>
    public event Action? LinkChanged;
    public event Action? TrafficChanged;

    /// <summary>See <see cref="Outside"/>.</summary>
    public event Action<PeerCard>? OutsideCame,
        OutsideLeft;

    /// <summary>
    /// Everybody, as it is at one moment. Voices: whose voice has which stamp, for those who are here. Of two with the
    /// same stamp the first one has it. Outside: a few at most. Changes: how often somebody here has come, gone or
    /// changed.
    /// </summary>
    private sealed record People(
        ImmutableDictionary<string, PeerCard> Here,
        ImmutableDictionary<uint, PeerCard> Voices,
        PeerCard[] Outside,
        int Changes
    )
    {
        public static readonly People Nobody = new(
            ImmutableDictionary<string, PeerCard>.Empty,
            ImmutableDictionary<uint, PeerCard>.Empty,
            [],
            0
        );

        public People With(PeerCard card) =>
            new(
                Here.Add(card.Id, card),
                Voices.ContainsKey(card.Stamp) ? Voices : Voices.Add(card.Stamp, card),
                [.. Outside.Where(o => o.Id != card.Id)],
                Changes + 1
            );

        public People Marked(PeerCard card) =>
            new(
                Here.SetItem(card.Id, card),
                HasVoice(card) ? Voices.SetItem(card.Stamp, card) : Voices,
                Outside,
                Changes + 1
            );

        public People Without(PeerCard card)
        {
            var (here, voices) = (Here.Remove(card.Id), Voices);
            if (HasVoice(card))
            {
                voices = voices.Remove(card.Stamp);
                // More people than stamps: two share one. If it is this one, whoever is left with it is heard from here
                // on.
                if (voices.Count < here.Count && here.Values.FirstOrDefault(p => p.Stamp == card.Stamp) is { } other)
                    voices = voices.Add(other.Stamp, other);
            }
            return new(here, voices, Outside, Changes + 1);
        }

        private bool HasVoice(PeerCard card) => Voices.TryGetValue(card.Stamp, out var first) && first.Id == card.Id;

        // Asked for every picture and for every word that comes, so they make no garbage.

        public PeerCard? Find(string id)
        {
            if (Here.TryGetValue(id, out var card))
                return card;
            foreach (var o in Outside)
                if (o.Id == id)
                    return o;
            return null;
        }

        public PeerCard? Whose(uint stamp)
        {
            if (Voices.TryGetValue(stamp, out var card))
                return card;
            foreach (var o in Outside)
                if (o.Stamp == stamp)
                    return o;
            return null;
        }
    }

    /// <summary>How it is with the voice at one moment.</summary>
    private sealed record State(TrafficStatus Traffic, VoiceLine Line);

    private readonly ServerConnection connection = new();
    private readonly Door door = new();
    private readonly Lock sync = new();

    // no link is wanted any more: we are done here, or the connection has ended
    private readonly CancellationTokenSource over = new();

    // the line has been something else than Connecting
    private readonly TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim again = new(0); // the server has said that it has voice to give
    private volatile People people = People.Nobody;
    private volatile State state = new(TrafficStatus.Normal, VoiceLine.Connecting);
    private volatile ServerLink? link; // the one that is opening or open. Only Cut takes it out of here
    private Task keeping = Task.CompletedTask;

    // only for the task that keeps the link: tries in a row that failed, and links that have ended, opened or not,
    // since the last good one
    private int failed;
    private int ended;
    private bool isFull; // why the last one failed: the server takes nobody else until there is room
    private VoiceEncoder? encoder; // only for the microphone's thread, like the next two
    private long spoken = long.MinValue / 2;
    private bool announced; // the last word was part of an announcement

    // how often the server was told that we go to the other voice of the party, and hasn't said yet that we are there
    private int crossings;

    /// <summary>What the server calls us here. "" until it has let us in.</summary>
    public string Id { get; private set; } = "";

    /// <summary>How many people are taken in at most.</summary>
    public int MostPeople { get; init; } = 1200;

    /// <summary>The server says that it checks who people are.</summary>
    public bool Verified { get; private set; }

    /// <summary>What the server can do, see <see cref="ServerFeatures"/>. 0 if it doesn't say.</summary>
    public int Features { get; private set; }

    /// <summary>
    /// The time on the server's clock, in milliseconds since 1970, or null if it didn't say. Whatever ends at a time
    /// that the server names is counted by this one: the clock of this PC can be wrong, or be set meanwhile.
    /// </summary>
    public long? ServerNow => serverClock is { } clock ? clock.At + (Environment.TickCount64 - clock.HeardAt) : null;

    private sealed record Clock(long At, long HeardAt);

    private volatile Clock? serverClock;
    public VoiceLine Line => state.Line;

    /// <summary>What the server said last about how much it may still send.</summary>
    public TrafficStatus Traffic => state.Traffic;
    public bool CanSend => Way != null;

    /// <summary>
    /// We have left one of the two voices of the party, and the server hasn't said yet that we are in the other one.
    /// </summary>
    internal bool Between => Volatile.Read(ref crossings) > 0;
    public Task<string> Lost => connection.Lost;
    public string LastWords => connection.LastWords;

    /// <summary>Everybody who is here. Whoever goes through it sees them as they were when they began.</summary>
    public IEnumerable<PeerCard> Peers => people.Here.Values;
    internal bool HasPeople => !people.Here.IsEmpty;

    /// <summary>Another number each time that <see cref="Peers"/> are others, or have other marks.</summary>
    internal int Changes => people.Changes;
    internal ServerLink? Link => link; // for tests
    internal double PauseTimes { get; init; } = 1; // for tests, see the controller

    // ---- coming in ----

    /// <summary>
    /// Enters the place, or throws the server's reason for refusing. With `voice` it comes back once the first link has
    /// opened or failed. A failed link is no error: everything beside the voice works without it.
    /// </summary>
    public async Task ConnectAsync(
        string name,
        object destination,
        IReadOnlyList<string> blocks,
        CancellationToken ct,
        bool voice = true
    )
    {
        using var visit = door.Enter();
        if (!visit.In)
            throw new OperationCanceledException();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, over.Token, to.Until);
        both.Token.ThrowIfCancellationRequested();
        connection.Told += Hear; // the server may say something before it answers
        await connection.ConnectAsync(to, both.Token);
        var answer = await connection.AskAsync(
            "join",
            new
            {
                key = to.AccessKey,
                protocol = ServerConnection.Protocol,
                session = to.Session,
                name,
                destination,
                blocks,
            },
            both.Token,
            ComeIn
        );
        if (!LetsUsIn(answer))
            throw Yes(answer, "ok") ? new VoiceException("version-mismatch") : AccountClient.Refused(answer);
        if (!voice)
            return;
        // without the connection there can't be a link either
        _ = connection.Lost.ContinueWith(_ => over.Cancel(), TaskScheduler.Default);
        keeping = Task.Run(KeepAsync);
        await Task.WhenAny(settled.Task, connection.Lost).WaitAsync(ct);
        if (door.IsClosed)
            throw new OperationCanceledException();
    }

    private static bool Yes(JsonElement j, string name) =>
        j.ValueKind == JsonValueKind.Object && j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static bool LetsUsIn(JsonElement answer) =>
        Yes(answer, "ok")
        && ServerConnection.Int(answer, "protocol") == ServerConnection.Protocol
        && ServerConnection.Str(answer, "id") is { Length: >= 1 and <= 64 };

    /// <summary>
    /// Sees the answer before anything the server says after it, or somebody who leaves right away would stay in the
    /// list.
    /// </summary>
    private void ComeIn(JsonElement answer)
    {
        using var visit = door.Enter();
        if (!visit.In || !LetsUsIn(answer))
            return;
        // first, because the handlers of PeerJoined use it
        (Id, Verified) = (ServerConnection.Str(answer, "id")!, Yes(answer, "verified"));
        Features = Math.Max(0, ServerConnection.Int(answer, "features") ?? 0);
        if (
            answer.TryGetProperty("now", out var time)
            && time.ValueKind == JsonValueKind.Number
            && time.TryGetInt64(out var ms)
            && ms is > 0 and < 4_000_000_000_000
        )
            serverClock = new(ms, Environment.TickCount64);
        if (answer.TryGetProperty("peers", out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var j in all.EnumerateArray())
                Arrive(ServerConnection.Card(j));
    }

    public Task TellAsync(string what, object data) => connection.TellAsync(what, data);

    public Task<JsonElement> AskAsync(string what, object data, CancellationToken ct, TimeSpan? wait = null) =>
        connection.AskAsync(what, data, ct, wait: wait);

    internal void Drop() => connection.Drop(); // for tests

    /// <summary>
    /// Moves from one of the two voices of a party to the other, over this connection. Voice takes another way than
    /// messages, so our last packets may arrive after this message. `update` makes it from the number of the last one,
    /// by which they can be told apart. Until the server has said that we are in the other voice nothing we say goes
    /// out and nobody is heard. False if it doesn't say so: then it stays like that until this connection is given up.
    /// Not to be called while somebody is in <see cref="Send"/>. The message is on its way when this comes back.
    /// </summary>
    internal async Task<bool> CrossAsync(Func<uint, object> update)
    {
        Interlocked.Increment(ref crossings);
        spoken = long.MinValue / 2; // our next word begins anew, with nothing in it of the last one
        try
        {
            if (
                !Yes(
                    await AskAsync(
                        "party-update",
                        update(encoder?.Last ?? 0),
                        CancellationToken.None,
                        TimeSpan.FromMilliseconds(CrossMs)
                    ),
                    "ok"
                )
            )
                return false;
        }
        catch (Exception)
        {
            return false; // no answer in time, or the connection is over
        }
        // each one has an answer of its own, so whoever goes there and back at once has to wait for both
        Interlocked.Decrement(ref crossings);
        return true;
    }

    /// <summary>A ticket with which the test echo gets in next to us, once.</summary>
    public async Task<string> EchoTicketAsync(CancellationToken ct) =>
        await AskAsync("echo-ticket", new { }, ct) is { ValueKind: JsonValueKind.Object } answer
        && ServerConnection.Str(answer, "ticket") is { Length: > 0 } ticket
            ? ticket
            : throw new VoiceException("bad-ticket");

    // ---- the people ----

    /// <summary>What the server says, one thing after the other, on the thread that reads.</summary>
    private void Hear(string what, JsonElement data)
    {
        using var visit = door.Enter();
        if (!visit.In)
            return;
        switch (what)
        {
            case "peer-joined"
            or "peer-left"
            or "peer-changed"
            or "peer-look"
            or "traffic" when data.ValueKind != JsonValueKind.Object:
                break; // it makes no sense
            case "peer-joined":
                Arrive(ServerConnection.Card(data));
                break;
            case "peer-left":
                Leave(ServerConnection.Str(data, "id"));
                break;
            case "peer-changed":
                Change(ServerConnection.Str(data, "id"), card => ServerConnection.Marked(card, data));
                break;
            case "peer-look":
                Change(ServerConnection.Str(data, "id"), card => card with { Look = PersonLook.Read(data) });
                break;
            case "traffic":
                if (TrafficStatus.Read(data) is { } traffic)
                    TrafficIs(traffic);
                break;
            default:
                Told?.Invoke(what, data);
                break;
        }
    }

    /// <summary>Whoever has this id, here or outside.</summary>
    internal PeerCard? Find(string? id) => id == null ? null : people.Find(id);

    /// <summary>Somebody comes. Null: what the server said describes nobody.</summary>
    internal void Arrive(PeerCard? card)
    {
        using var visit = door.Enter();
        if (!visit.In || card == null)
            return;
        PeerCard? outside;
        lock (sync)
        {
            if (people.Here.Count >= MostPeople || people.Here.ContainsKey(card.Id))
                return;
            outside = Array.Find(people.Outside, o => o.Id == card.Id);
            people = people.With(card);
        }
        if (outside != null)
            OutsideLeft?.Invoke(outside); // before PeerJoined, so that the handlers don't remove somebody who is here
        PeerJoined?.Invoke(card);
    }

    private void Leave(string? id)
    {
        PeerCard? card;
        lock (sync)
        {
            if (id == null || !people.Here.TryGetValue(id, out card))
                return;
            people = people.Without(card);
        }
        PeerLeft?.Invoke(card);
    }

    /// <summary>Takes over whether somebody is deafened or muted. Nothing else about them can change.</summary>
    private void Change(string? id, Func<PeerCard, PeerCard> to)
    {
        lock (sync)
        {
            if (id == null || !people.Here.TryGetValue(id, out var was))
                return;
            var card = to(was);
            if (card != was)
                people = people.Marked(card);
        }
    }

    /// <summary>
    /// Everybody in another channel who announces or plays music for us as well, each time all of them. They are heard,
    /// but they aren't here. Only the marks of somebody can change, as with those who are here.
    /// </summary>
    internal void Outside(IEnumerable<PeerCard> everybody)
    {
        using var visit = door.Enter();
        if (!visit.In)
            return;
        PeerCard[] named = [.. everybody];
        PeerCard[] before;
        PeerCard[] after;
        lock (sync)
        {
            before = people.Outside;
            after =
            [
                .. named
                    .Where(person => person.Id != Id && !people.Here.ContainsKey(person.Id))
                    .DistinctBy(person => person.Id)
                    .Select(person =>
                        Array.Find(before, o => o.Id == person.Id) is { } known
                            ? known with
                            {
                                Deafened = person.Deafened,
                                StaffMuted = person.StaffMuted,
                                StaffDeafened = person.StaffDeafened,
                            }
                            : person
                    ),
            ];
            people = people with { Outside = after };
        }
        foreach (var person in before)
            if (!Array.Exists(after, o => o.Id == person.Id))
                OutsideLeft?.Invoke(person);
        foreach (var person in after)
            if (!Array.Exists(before, o => o.Id == person.Id))
                OutsideCame?.Invoke(person);
    }

    // ---- when the server has no voice to give ----

    /// <summary>How it is with the voice from here on. Call under the lock.</summary>
    private void Be(TrafficStatus traffic, VoiceLine line)
    {
        state = new(traffic, line);
        if (line != VoiceLine.Connecting)
            settled.TrySetResult();
    }

    /// <summary>
    /// Takes over what the server says about its traffic. Without voice our end of the link closes too, and before
    /// anybody can see that: nothing may leave this PC, or be heard, while the player reads that there is none.
    /// </summary>
    private void TrafficIs(TrafficStatus traffic)
    {
        using var visit = door.Enter();
        if (!visit.In)
            return;
        lock (sync)
        {
            if (traffic.Off)
                Cut();
            Be(
                traffic,
                traffic.Off ? VoiceLine.Paused
                    : state.Line == VoiceLine.Paused ? VoiceLine.Connecting
                    : state.Line
            );
        }
        if (!traffic.Off && again.CurrentCount == 0)
            again.Release();
        Raise(TrafficChanged);
    }

    /// <summary>
    /// Waits while there is no voice. The server says when there is some again. If that word doesn't come, we ask once
    /// after five to six minutes. The random delay keeps everybody from coming at the same moment.
    /// </summary>
    private async Task PauseAsync(CancellationToken ct)
    {
        var until = Environment.TickCount64 + (long)((300_000 + Random.Shared.Next(60_000)) * PauseTimes);
        do
        {
            if (Traffic.Off && until - Environment.TickCount64 is > 0 and var left)
                await again.WaitAsync((int)Math.Min(left, int.MaxValue), ct);
            await Task.Delay(Random.Shared.Next(2000), ct);
        } while (Traffic.Off && Environment.TickCount64 < until); // it may be off again by now
    }

    // ---- the voice link ----

    /// <summary>
    /// Keeps a link for as long as the session lives, each time a new one. The first new try comes right away and
    /// leaves the line as it was, because a link can fail by chance. Before any other there is a pause, and from its
    /// beginning the line is Failed until a link has opened. That a link is taken from us, because there is no voice,
    /// is no failure and counts for nothing here.
    /// </summary>
    private async Task KeepAsync()
    {
        var ct = over.Token;
        var taken = false;
        try
        {
            while (true)
            {
                if (taken || Traffic.Off)
                    await PauseAsync(ct);
                ct.ThrowIfCancellationRequested();
                var opened = false;
                try
                {
                    (taken, opened) = await OneLinkAsync(ct);
                }
                catch (Exception e)
                {
                    taken = false;
                    Wrong(e);
                }
                failed = taken || opened ? 0 : failed + 1;
                if (taken)
                    continue;
                if (ended > 0)
                {
                    lock (sync)
                        // here as well, because a try can fail before there is a link
                        if (!Traffic.Off)
                            Be(Traffic, isFull ? VoiceLine.Full : VoiceLine.Failed);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, ended - 1))), ct);
                }
                ended++;
            }
        }
        catch (OperationCanceledException)
        { /* no link is wanted any more */
        }
        finally
        {
            lock (sync)
                Be(Traffic, VoiceLine.Failed);
        }
    }

    /// <summary>
    /// One link, from its beginning to its end. Taken: from us, because the server has no voice to give or because we
    /// are done here. Opened: it was open, for however short a time.
    /// </summary>
    private async Task<(bool Taken, bool Opened)> OneLinkAsync(CancellationToken ct)
    {
        using var mine = new ServerLink();
        // packets of a link that was taken from us are dropped
        mine.Packet = packet =>
        {
            if (link == mine)
                Receive(packet);
        };
        lock (sync)
        {
            if (door.IsClosed)
                return (true, false);
            link = mine;
        }
        Exception? error = null;
        try
        {
            await OpenAsync(mine, ct);
        }
        catch (Exception e)
        {
            error = e;
        }
        isFull = error is VoiceException { Code: "voice-full" };
        var opened = error == null && Accept(mine);
        if (opened)
        {
            var since = Environment.TickCount64;
            await Until(mine.Ended.WaitAsync(ct));
            if (Environment.TickCount64 - since > SteadyMs)
                ended = 0;
        }
        bool taken;
        lock (sync)
        {
            taken = link != mine;
            if (!taken)
                Cut();
            // Without a new try right away the line says so before anybody hears that this link has ended.
            if (!taken && !Traffic.Off && (ended > 0 || mine.Foul || ct.IsCancellationRequested))
                Be(Traffic, isFull ? VoiceLine.Full : VoiceLine.Failed);
        }
        if (opened)
        {
            Raise(LinkChanged);
            // a link that never opened needs no time to end
            await Until(mine.Ended.WaitAsync(TimeSpan.FromMilliseconds(EndsMs)));
        }
        if (mine.Foul)
            Refuse(ServerConnection.Misbehaves);
        else if (error != null && !taken && !ct.IsCancellationRequested && !connection.Lost.IsCompleted)
            Wrong(error);
        return (taken, opened);
    }

    /// <summary>
    /// A link has opened. False if it comes too late: the server has said meanwhile that it has no voice, or we are
    /// done here.
    /// </summary>
    private bool Accept(ServerLink mine)
    {
        bool voiceIsBack;
        lock (sync)
        {
            if (link != mine)
                return false;
            // it was off when we asked, and if the server had said so again since then this link would be gone. So
            // there is voice, and the word for it got lost
            voiceIsBack = Traffic.Off;
            Be(voiceIsBack ? TrafficStatus.Normal : Traffic, VoiceLine.Open);
        }
        if (voiceIsBack)
            Raise(TrafficChanged);
        Raise(LinkChanged);
        return true;
    }

    /// <summary>From nothing to a link that is open, or an error.</summary>
    private async Task OpenAsync(ServerLink mine, CancellationToken ct)
    {
        // it may have been taken from us while we waited
        void Still()
        {
            if (link != mine)
                throw new OperationCanceledException();
        }

        await Reach(mine.Mine, mine, ReadyMs, ct);
        var ours = await mine.Mine;
        Still();
        var asked = connection.AskAsync(
            "voice",
            new
            {
                ufrag = ours.Ufrag,
                pwd = ours.Pwd,
                print = ours.Print,
            },
            ct,
            said =>
            {
                // Heard in its order, or it could undo what the server says right after it: that there is voice again.
                if (
                    said.ValueKind == JsonValueKind.Object
                    && !Yes(said, "ok")
                    && ServerConnection.Str(said, "error") == TrafficStatus.UsedUp
                )
                    TrafficIs(new(TrafficLevel.Off, TrafficStatus.End(said)));
            }
        );
        await Until(asked);
        ct.ThrowIfCancellationRequested();
        var answer = await asked;
        if (!Yes(answer, "ok"))
            throw AccountClient.Refused(answer);
        string Its(string what) => ServerConnection.Str(answer, what) ?? "";
        var (theirs, port) = (
            new LinkToken(Its("ufrag"), Its("pwd"), Its("print")),
            ServerConnection.Int(answer, "port")
        );
        var host =
            answer.TryGetProperty("host", out var its) && its.ValueKind != JsonValueKind.Null ? Its("host") : null;
        // The server signs what both ends have told each other, so the link is with the server whose key was checked.
        if (
            !connection.Signed(
                string.Join(
                    '\n',
                    host == null ? "xvp-voice-1" : "xvp-voice-2",
                    ours.Ufrag,
                    ours.Pwd,
                    ours.Print,
                    theirs.Ufrag,
                    theirs.Pwd,
                    theirs.Print,
                    host == null ? port : $"{port}\n{host}"
                ),
                Its("sign")
            )
        )
        {
            Refuse("server-unproven");
            throw new VoiceException("server-unproven");
        }
        if (!theirs.Valid || port is not { } voicePort || voicePort is < 1 or > 65535)
            throw new VoiceException("voice-failed");
        var address =
            host == null
                ? await WhereAsync(ct)
                : VoiceHost.Read(host, Reached) ?? throw new VoiceException("voice-failed");
        Still();
        mine.Connect(theirs, address, voicePort);
        await Reach(mine.Opened, mine, OpensMs, ct);
    }

    /// <summary>Waits for something that a link has to do in time. Once it has ended it never will.</summary>
    private static async Task Reach(Task step, ServerLink mine, int most, CancellationToken ct)
    {
        await Until(Task.WhenAny(step, mine.Ended).WaitAsync(TimeSpan.FromMilliseconds(most), ct));
        if (!step.IsCompleted)
            throw mine.Ended.IsCompleted ? new VoiceException("voice-failed") : new TimeoutException();
        await step;
    }

    /// <summary>
    /// Waits until a task is over, whatever comes of it, and goes on on another thread. The one that ended it can be
    /// the library's or the one that reads the connection, and neither may be held up.
    /// </summary>
    private static async Task Until(Task what)
    {
        await what.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await Task.Yield();
    }

    /// <summary>Where the server was reached, or null behind a proxy that isn't known.</summary>
    private IPAddress? Reached =>
        connection.Address ?? (IPAddress.TryParse(to.At.IdnHost, out var written) ? written : null);

    /// <summary>
    /// Where voice goes if the server names no other address: to the address that the connection has reached. Only
    /// behind a proxy that isn't known, and the server's name is looked up. After a try that failed it is the next
    /// address's turn.
    /// </summary>
    private async Task<IPAddress> WhereAsync(CancellationToken ct)
    {
        if (connection.Address is { } proved)
            return proved;
        IPAddress[] all = [.. Wire.Order(await Dns.GetHostAddressesAsync(to.At.IdnHost, ct))];
        return all.Length > 0 ? all[failed % all.Length] : throw new VoiceException("voice-failed");
    }

    /// <summary>Ends the connection for good: there is no other try.</summary>
    private void Refuse(string why)
    {
        over.Cancel();
        connection.Refuse(why);
        log($"voice: {why}");
    }

    /// <summary>
    /// Nothing goes through the link from here on. Call under the lock. Before a link is cleaned up the lock is taken
    /// once more, so none is ended that is gone already.
    /// </summary>
    private void Cut()
    {
        var last = link;
        link = null;
        try
        {
            last?.End();
        }
        catch (Exception e)
        {
            Wrong(e);
        }
    }

    /// <summary>
    /// Raises an event. An error in a handler is logged, and neither the link nor the closing stops for it.
    /// </summary>
    private void Raise(Action? what)
    {
        try
        {
            what?.Invoke();
        }
        catch (Exception e)
        {
            Wrong(e);
        }
    }

    /// <summary>Never what the error says itself: there may be an address in it.</summary>
    private void Wrong(Exception e) =>
        log(
            "voice: "
                + e switch
                {
                    VoiceException v => v.Code,
                    TimeoutException => "no answer in time",
                    SocketException s => s.SocketErrorCode.ToString(),
                    _ => $"{e.GetType().Name} {e.StackTrace}",
                }
        );

    // ---- voice in and out ----

    /// <summary>
    /// What we say goes out through this. Null: there is no open link, the server has no voice to give, we are between
    /// the two voices of a party, or we are done here.
    /// </summary>
    private ServerLink? Way =>
        !door.IsClosed && !Traffic.Off && !Between && link is { IsOpen: true } open ? open : null;

    /// <summary>
    /// The number of the last word we have sent, or 0. Not to be called while somebody is in <see cref="Send"/>.
    /// </summary>
    internal uint LastWord => encoder?.Last ?? 0;

    /// <summary>
    /// 20 ms of speech. False if it can't go out, and without an open link it isn't even encoded. `announcing`: it is
    /// part of an announcement, and marked as that. For servers that know what that means.
    /// </summary>
    public bool Send(short[] pcm, bool announcing = false)
    {
        using var visit = door.Enter();
        if (!visit.In || Way is not { } way)
            return false;
        encoder ??= new();
        encoder.Thrifty = Traffic.Thrifty;
        // after a pause, or for other people, a word would carry a rest of the last one
        var isNew = Environment.TickCount64 - spoken > SilenceMs || announcing != announced;
        (spoken, announced) = (Environment.TickCount64, announcing);
        var packet = isNew ? encoder.EncodeFirst(pcm) : encoder.Encode(pcm);
        if (announcing)
            packet[0] = VoicePacket.Announced;
        return way.Send(packet);
    }

    /// <summary>Something that is encoded already. Music has a channel of its own.</summary>
    public bool SendPacket(byte[] packet)
    {
        using var visit = door.Enter();
        return visit.In
            && Way is { } way
            && way.Send(packet, asMusic: packet is [MusicPacket.Kind or MusicPacket.SmallKind, ..]);
    }

    /// <summary>One packet from the server. Every length is checked before anything is read.</summary>
    internal void Receive(ReadOnlySpan<byte> packet)
    {
        using var visit = door.Enter();
        if (!visit.In || Traffic.Off || Between || packet.IsEmpty)
            return;
        try
        {
            if (packet[0] == VoicePacket.Kind)
                ReceiveWords(packet[1..]);
            else if (packet[0] == MusicPacket.Kind)
                ReceiveSong(packet[1..]);
        }
        catch (Exception e)
        {
            Wrong(e); // from a handler. On a thread of the library it would end the whole game
        }
    }

    /// <summary>
    /// Words of several people, one behind the other: whose, how long the rest of it is, its number, and the sound.
    /// </summary>
    private void ReceiveWords(ReadOnlySpan<byte> rest)
    {
        const int Front = 6;
        const int Number = 4;
        while (rest.Length > Front && !door.IsClosed)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(rest[4..]);
            if (length is < Number + 1 or > Number + VoicePacket.MaxOpus || length > rest.Length - Front)
                return;
            var word = rest.Slice(Front, length);
            if (people.Whose(BinaryPrimitives.ReadUInt32BigEndian(rest)) is { } from)
                Voice?.Invoke(from, BinaryPrimitives.ReadUInt32BigEndian(word), word[Number..]);
            rest = rest[(Front + length)..];
        }
    }

    /// <summary>Whose it is, which stream, its number, and the sound.</summary>
    private void ReceiveSong(ReadOnlySpan<byte> packet)
    {
        const int Front = 12;
        if (
            packet.Length is < Front + 1 or > Front + MusicPacket.MaxOpus
            || people.Whose(BinaryPrimitives.ReadUInt32BigEndian(packet)) is not { } from
        )
            return;
        Music?.Invoke(
            from,
            BinaryPrimitives.ReadUInt32BigEndian(packet[4..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[8..]),
            packet[Front..]
        );
    }

    // ---- the end ----

    /// <summary>
    /// Leaves the place. When it is done, nothing of this session is running any more. It can be called at any moment
    /// and more than once, also while connecting. A handler may call it, but not wait for it, because it waits for the
    /// handlers.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (door.Close())
            _ = CloseAsync();
        return new(gone.Task);
    }

    private async Task CloseAsync()
    {
        try
        {
            lock (sync)
            {
                Cut(); // before everything that may take a while: nothing we say goes out from here on
                // whoever hears that the link has ended can't read that it is open, and whoever waits for the first
                // decision has it
                Be(Traffic, VoiceLine.Failed);
            }
            _ = over.CancelAsync();
            // a handler may still be told that somebody came, and has to hear that before everybody is gone
            await door.Empty;
            var all = people;
            people = all with { Outside = [] };
            foreach (var p in all.Outside)
                Raise(() => OutsideLeft?.Invoke(p));
            try
            {
                await connection.DisposeAsync();
            }
            catch (Exception e)
            {
                Wrong(e);
            }
            await keeping.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            people = People.Nobody with { Changes = all.Changes + 1 };
            foreach (var p in all.Here.Values)
                Raise(() => PeerLeft?.Invoke(p));
            encoder?.Dispose();
        }
        finally
        {
            gone.SetResult();
        }
    }

    /// <summary>
    /// Counts who is at work in this session. Once it is closed nobody gets in any more, and <see cref="Empty"/>
    /// completes when the last one is out. Entering takes no waiting and no memory, so it can be done for every packet.
    /// </summary>
    private sealed class Door
    {
        private readonly TaskCompletionSource empty = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool closed;
        private int inside = 1; // one of them is the open door itself, or it would seem empty before it is closed

        public bool IsClosed => closed;

        /// <summary>It is closed, and nobody is inside.</summary>
        public Task Empty => empty.Task;

        public Visit Enter()
        {
            // before looking at `closed`: either this sees that it is closed, or Close sees this one inside
            Interlocked.Increment(ref inside);
            if (!closed)
                return new(this);
            Leave();
            return default;
        }

        private void Leave()
        {
            if (Interlocked.Decrement(ref inside) == 0)
                empty.TrySetResult();
        }

        /// <summary>False if somebody else has done it.</summary>
        public bool Close()
        {
            if (Interlocked.Exchange(ref closed, true))
                return false;
            Leave();
            return true;
        }

        public readonly struct Visit(Door? door) : IDisposable
        {
            public bool In => door != null;

            public void Dispose() => door?.Leave();
        }
    }
}
