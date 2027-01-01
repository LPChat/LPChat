// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading.Channels;

namespace LPChat.Core;

/// <summary>
/// Someone in the same place. Id and Stamp, which marks their voice packets, belong to this one connection of theirs:
/// in another place they have others. BlockedAs: we blocked this character, under the name this is the hash of.
/// Deafened: they hear nobody at the moment.
/// </summary>
public sealed record PeerCard(string Id, string Name, uint Stamp, string? BlockedAs, bool Deafened = false)
{
    /// <summary>In a channel: staff have muted or deafened them there.</summary>
    public bool StaffMuted { get; init; }
    public bool StaffDeafened { get; init; }

    /// <summary>What they show in place of their name, or null.</summary>
    public PersonLook? Look { get; init; }
}

/// <summary>
/// The connection to the voice server for one place. Everything but the voice itself goes over it, as small JSON
/// messages. It is used once: another place, or another try, gets a new one. The server's key is checked before
/// anything is said to it, what comes in has limits, and a message that makes no sense changes nothing. No message says
/// where another player is on the internet.
/// </summary>
public sealed class ServerConnection : IAsyncDisposable
{
    public const int Protocol = 9;

    /// <summary>The server broke the rules of the connection. The plugin doesn't come back by itself then.</summary>
    internal const string Misbehaves = "server-misbehaves";
    internal const string Broken = "connection-lost";
    private const string Unreachable = "server-unreachable";

    // bytes. In a big venue all the names come again whenever somebody comes or goes
    private const int AtOnce = 32 << 20;
    private const int MostBytes = 2 << 20; // of one message: the list of a very big venue

    // see Hear: for one message, for a second, and what every message counts beside its parts
    private const int MaxParts = 160_000;
    private const int PartsASecond = 80_000;
    private const int PartsForEach = 80;

    // of one object, because every look for one of them goes through all
    private const int MostMembers = 100;
    private const int MostWaiting = 500; // messages of ours. If there are more, the connection is lost
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);

    // what an answer counts as that holds no object: a refusal without a reason
    private static readonly JsonElement nothing = JsonElement.Parse("{}"u8);

    private readonly Lock sync = new();
    private readonly ClientWebSocket socket = new();
    private readonly CancellationTokenSource stop = new(); // cuts the connection, whatever goes on over it
    private readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(MostWaiting);
    private readonly ConcurrentDictionary<int, Question> questions = new();
    private readonly TaskCompletionSource<string> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ArrayBufferWriter<byte> heard = new(16 * 1024);
    private readonly Meter work = new(20 * MaxParts, PartsASecond);
    private HttpMessageInvoker? http;
    private Task connecting = Task.CompletedTask;
    private Task calling = Task.CompletedTask;
    private Task reading = Task.CompletedTask;
    private Task sending = Task.CompletedTask;
    private Task? closing;
    private volatile bool over; // lost, or closed by us. Nothing is sent or passed on any more
    private volatile string? key;
    private int asked;

    /// <summary>What the server tells us, in its order, on the thread that reads.</summary>
    public event Action<string, JsonElement>? Told;

    /// <summary>Completes with a reason when the connection ends for any reason other than our own.</summary>
    public Task<string> Lost => lost.Task;

    /// <summary>The server's own words about that. Set before <see cref="Lost"/>.</summary>
    public string LastWords { get; private set; } = "";

    /// <summary>The address of the server whose key was checked. Null if a proxy is in between.</summary>
    public IPAddress? Address { get; private set; }

    /// <summary>Whether the server we are connected to signed this.</summary>
    internal bool Signed(string text, string? sign) => Keys.Signed(key, text, sign);

    // ---- connecting ----

    /// <summary>Whatever goes wrong is a VoiceException, unless it was the caller who cancelled.</summary>
    public Task ConnectAsync(SignedIn to, CancellationToken ct)
    {
        lock (sync)
            return connecting = Task.Run(() => OpenAsync(to, ct));
    }

    private async Task OpenAsync(SignedIn to, CancellationToken ct)
    {
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        timeLimit.CancelAfter(Patience);
        try
        {
            var (host, nonce) = (AccountClient.Host(to.At), Keys.Nonce());
            IPAddress? reachedAt = null;
            // A proxy is called by its own name, and voice can't go there. An address of version 6 may come in
            // brackets.
            http = new(
                Way(
                    (called, address) =>
                        reachedAt = called.Trim('[', ']').Equals(to.At.IdnHost, StringComparison.OrdinalIgnoreCase)
                            ? address
                            : null
                )
            );
            var options = socket.Options;
            options.SetRequestHeader("X-Xvp-Nonce", nonce);
            options.CollectHttpResponseDetails = true;
            // Only with both of them does the connection ask whether the server is still there, and end without an
            // answer.
            (options.KeepAliveInterval, options.KeepAliveTimeout) = (TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(
                new($"{(to.At.Scheme == "https" ? "wss" : "ws")}://{host}/voice"),
                http,
                timeLimit.Token
            );
            var serverKey = Proven(host, nonce, to.Print);
            lock (sync)
            {
                // it was refused or closed at the last moment, and nothing may start after that
                if (over)
                    throw new OperationCanceledException();
                (key, Address) = (serverKey, reachedAt);
                reading = Task.Factory.StartNew(
                    Read,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                );
                sending = Task.Run(SendAsync);
            }
        }
        catch (Exception e)
        {
            // Only codes of our own: the texts of network errors have the address in them.
            var code =
                Insecure(e) ? "server-not-secure"
                : socket.HttpStatusCode == HttpStatusCode.ServiceUnavailable ? "session-over"
                : Unreachable;
            // no answer at all, or one from whoever stands in front of the server and doesn't reach it
            var nobody =
                code == Unreachable
                && socket.HttpStatusCode is 0 or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout;
            var why = e as VoiceException ?? new(code) { Gone = nobody ? to.At : null };
            var cancelled = ct.IsCancellationRequested; // then it ends as cancelled, whatever else went wrong
            var first = End(cancelled ? null : why.Code);
            stop.Cancel();
            if (cancelled || !Lost.IsCompleted)
                throw new OperationCanceledException(ct); // or we were closed meanwhile
            throw first ? why : Ended();
        }
    }

    /// <summary>
    /// The handler for this connection, which follows no redirects. .NET goes on calling for a few seconds when we give
    /// up, so the call goes by `stop` and ends then as well.
    /// </summary>
    private SocketsHttpHandler Way(Action<string, IPAddress> arrived)
    {
        var handler = Wire.Through(new() { AllowAutoRedirect = false, UseCookies = false }, AtOnce, arrived, () =>
            Refuse(Misbehaves)
        );
        var connect = handler.ConnectCallback!;

        async Task<Stream> CallAsync(SocketsHttpConnectionContext context)
        {
            var stream = await connect(context, stop.Token);
            stop.Token.Register(stream.Dispose);
            return stream;
        }

        handler.ConnectCallback = (context, _) =>
        {
            var connected = CallAsync(context);
            calling = connected; // .NET doesn't wait for it when we give up, so CloseAsync does
            return new(connected);
        };
        return handler;
    }

    /// <summary>
    /// The server's key, if it has signed the nonce of this connection and is the key we know. Checked on every
    /// connection.
    /// </summary>
    private string Proven(string host, string nonce, string print)
    {
        if (
            socket.HttpResponseHeaders?.GetValueOrDefault("X-Xvp-Proof")?.ToArray() is not [var proof]
            || proof.Split('.') is not [var serverKey, var signature]
            || !Keys.Signed(serverKey, $"xvp-connect-1\n{host}\n{nonce}", signature)
        )
            throw new VoiceException("server-unproven");
        var shown = Keys.Print(serverKey);
        return shown == print ? serverKey : throw new VoiceException("server-changed") { About = shown };
    }

    /// <summary>Its certificate was refused. That can be deep in the error.</summary>
    private static bool Insecure(Exception? e) =>
        e is AuthenticationException
        || (e is AggregateException all ? all.InnerExceptions.Any(Insecure) : e != null && Insecure(e.InnerException));

    // ---- reading ----

    /// <summary>On a thread of its own, because whoever is told something may keep it waiting.</summary>
    private void Read()
    {
        try
        {
            while (Next())
                if (!over)
                    Hear(heard.WrittenMemory);
        }
        catch (Exception)
        { /* the line is broken, or cut */
        }
        Lose(Broken); // whatever ended the loop, the connection is over
    }

    /// <summary>
    /// Waits for one whole message. False if there is none any more, or if it isn't text or is too long.
    /// </summary>
    private bool Next()
    {
        heard.ResetWrittenCount();
        while (true)
        {
            var received = socket.ReceiveAsync(heard.GetMemory(4096), stop.Token).AsTask().GetAwaiter().GetResult();
            heard.Advance(received.Count);
            if (received.MessageType != WebSocketMessageType.Text || heard.WrittenCount > MostBytes)
                return false;
            if (received.EndOfMessage)
                return true;
            // every piece of a message counts, also one with nothing in it
            if (!work.Take())
            {
                Refuse(Misbehaves);
                return false;
            }
        }
    }

    /// <summary>
    /// Takes one message apart. Not its bytes but its parts and backslashes decide how long that takes, and others wait
    /// for this thread. So they are counted first.
    /// </summary>
    private void Hear(ReadOnlyMemory<byte> message)
    {
        var text = message.Span;
        var parts = text.Count((byte)',') + text.Count((byte)'{') + text.Count((byte)'\\');
        if (parts > MaxParts || !work.Take(PartsForEach + parts))
        {
            Refuse(Misbehaves);
            return;
        }
        try
        {
            var root = Parse(message);
            var isObject = root.TryGetProperty("d", out var body) && body.ValueKind == JsonValueKind.Object;
            // An answer ends its question whatever is in it, so that nobody waits for something that is here already.
            if (Int(root, "r") is { } number)
                Answer(number, isObject ? body : nothing);
            else if (!isObject || Str(root, "e") is not { } what)
                return;
            // The end of the connection comes right after this. What the server gives here is the reason that counts.
            else if (what == "closed")
                Lose(ReasonIn(body), Names.Said(Str(body, "message")));
            else if (!over)
                Told?.Invoke(what, body);
        }
        catch (Exception)
        { /* it makes no sense, or whoever was told made a mistake. The next one is read all the same */
        }
    }

    /// <summary>A venue that is only for its VIPs from now on says that beside the reason.</summary>
    private static string ReasonIn(JsonElement body) =>
        Str(body, "reason") is not { Length: > 0 } why ? Broken
        : why == "venue-closed" && Of(body, "vips", JsonValueKind.True) != null ? "venue-vips-only"
        : Names.Code(why);

    private void Answer(int number, JsonElement body)
    {
        if (!questions.TryGetValue(number, out var question) || !question.Take())
            return;
        try
        {
            question.InOrder?.Invoke(body);
            question.TrySetResult(body);
        }
        catch (Exception e)
        {
            question.TrySetException(e); // whoever asked made this mistake, and so they hear of it
        }
    }

    /// <summary>What a server sent, here or over HTTP. A JsonException if it makes no sense.</summary>
    internal static JsonElement Parse(ReadOnlyMemory<byte> text)
    {
        if (!Utf8.IsValid(text.Span))
            throw new JsonException("no UTF-8");
        var reader = new Utf8JsonReader(text.Span);
        Span<int> members = stackalloc int[64]; // of whatever is open. The reader goes no deeper by itself
        var depth = 0;
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    members[depth++] = 0;
                else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                    depth--;
                else if (reader.TokenType == JsonTokenType.PropertyName && ++members[depth - 1] > MostMembers)
                    throw new JsonException("too many members");
                // half of a surrogate pair can only be in one of these. It has to fail here, and not in whoever reads
                // it later
                if (reader.ValueIsEscaped)
                    reader.GetString();
            }
        }
        catch (InvalidOperationException)
        {
            throw new JsonException("half a letter");
        }
        var root = JsonElement.Parse(text.Span);
        return root.ValueKind == JsonValueKind.Object ? root : throw new JsonException("no object");
    }

    // ---- telling and asking: from any thread, also from the one the game draws with, so nothing here waits ----

    /// <summary>
    /// Goes out after everything that was said before it. Once the connection is over it does nothing.
    /// </summary>
    public Task TellAsync(string what, object data)
    {
        Say(new { e = what, d = data });
        return Task.CompletedTask;
    }

    /// <summary>
    /// A question with one answer. `inOrder` sees the answer before anything the server says after it. `wait`: for one
    /// that takes longer than others.
    /// </summary>
    public async Task<JsonElement> AskAsync(
        string what,
        object data,
        CancellationToken ct,
        Action<JsonElement>? inOrder = null,
        TimeSpan? wait = null
    )
    {
        ct.ThrowIfCancellationRequested();
        var (n, question) = (Interlocked.Increment(ref asked), new Question(inOrder));
        questions[n] = question;
        try
        {
            if (over)
                Fail(question); // End may have gone through the list just before this one was in it
            else
                Say(
                    new
                    {
                        e = what,
                        d = data,
                        n,
                    }
                );
            Task answer = question.Task.WaitAsync(wait ?? Patience, ct);
            await answer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!question.Take())
                return await question.Task; // it has come, even if only at the last moment, or the connection is over
            ct.ThrowIfCancellationRequested();
            throw new VoiceException(Unreachable);
        }
        finally
        {
            questions.TryRemove(n, out _);
        }
    }

    /// <summary>
    /// A question that waits for its answer. The answer, giving up and the end of the connection all try to take it,
    /// and the first one decides how it ends.
    /// </summary>
    private sealed class Question(Action<JsonElement>? inOrder)
        : TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        private int taken;
        public Action<JsonElement>? InOrder => inOrder;

        public bool Take() => Interlocked.Exchange(ref taken, 1) == 0;
    }

    private void Say(object message)
    {
        if (!over && !queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(message)))
            Lose(Broken);
    }

    private async Task SendAsync()
    {
        try
        {
            await foreach (var message in queue.Reader.ReadAllAsync(stop.Token))
                await socket.SendAsync(message, WebSocketMessageType.Text, true, stop.Token);
            // the queue only ends when we close
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token);
            await Awhile(reading); // for the server's own goodbye
        }
        catch (Exception)
        {
            // The connection is broken, or cut. The reading thread comes to its end as well, and maybe to the server's
            // reason, which counts more. That can take a while if a handler is slow.
            await Awhile(reading, 8);
            Lose(Broken);
        }
    }

    /// <summary>Until that is over, but so many seconds at most.</summary>
    private static ConfiguredTaskAwaitable Awhile(Task task, int seconds = 1) =>
        task.WaitAsync(TimeSpan.FromSeconds(seconds)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    // ---- the end ----

    /// <summary>
    /// The first reason counts. Null: we end it ourselves, and that is no loss. False if it was over already.
    /// </summary>
    private bool End(string? why, string words = "")
    {
        lock (sync)
        {
            if (over)
                return false;
            LastWords = words;
            over = true; // first, so that nobody who waits for Lost can still send
            if (why != null)
                lost.TrySetResult(why);
        }
        foreach (var q in questions.Values)
            Fail(q);
        return true;
    }

    /// <summary>Under the lock, because whoever sees that it is over may be quicker than the reason.</summary>
    private VoiceException Ended()
    {
        lock (sync)
            return new(Lost.IsCompleted ? Lost.Result : Broken) { About = LastWords };
    }

    private void Fail(Question q)
    {
        if (q.Take())
            q.TrySetException(Ended());
    }

    /// <summary>Ends the connection as lost. Does nothing if it is over already.</summary>
    private void Lose(string why, string words = "")
    {
        if (End(why, words))
            stop.Cancel();
    }

    /// <summary>Ends the connection at once. Nothing more is said to this server or taken from it.</summary>
    internal void Refuse(string why)
    {
        End(why);
        stop.Cancel();
    }

    /// <summary>For tests: the connection breaks under us.</summary>
    internal void Drop() => socket.Abort();

    public ValueTask DisposeAsync()
    {
        lock (sync)
            return new(closing ??= CloseAsync(End(null)));
    }

    /// <summary>
    /// Closes with a proper goodbye, so that we are gone from the place at once. `isOpen`: nobody has ended it before.
    /// </summary>
    private Task CloseAsync(bool isOpen) =>
        Task.Run(async () =>
        {
            if (isOpen)
            {
                queue.Writer.TryComplete();
                await Awhile(sending);
                // what still waits is dropped, to leave time for the goodbye
                while (queue.Reader.TryRead(out _)) { }
                await Awhile(sending);
            }
            stop.Cancel();
            await connecting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // it may still be about to call
            foreach (var t in new[] { calling, sending, reading })
                await t.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            while (!questions.IsEmpty)
                await Task.Yield(); // every question has failed by now, and its AskAsync is about to take it out
            socket.Dispose();
            http?.Dispose();
        });

    // ---- small helpers ----

    /// <summary>What is under that name, if it is of this kind.</summary>
    private static JsonElement? Of(JsonElement j, string name, JsonValueKind kind) =>
        j.ValueKind == JsonValueKind.Object && j.TryGetProperty(name, out var v) && v.ValueKind == kind ? v : null;

    internal static string? Str(JsonElement j, string name) => Of(j, name, JsonValueKind.String)?.GetString();

    /// <summary>A whole number that fits into 32 bits, or null for anything else.</summary>
    internal static int? Int(JsonElement j, string name) =>
        Of(j, name, JsonValueKind.Number) is { } v && v.TryGetInt32(out var n) ? n : null;

    /// <summary>Somebody as the server describes them, or null.</summary>
    internal static PeerCard? Card(JsonElement data) =>
        Str(data, "id") is { Length: >= 1 and <= 64 } id
        && Str(data, "name") is { } name
        && (Names.IsCharacter(name) || name == EchoPeer.Name)
        && Of(data, "stamp", JsonValueKind.Number) is { } s
        && s.TryGetUInt32(out var stamp)
            ? Marked(new(id, name, stamp, Str(data, "blockedAs") is { Length: 32 } hash ? hash : null), data) with
            {
                Look = PersonLook.Read(data),
            }
            : null;

    /// <summary>The same person with what can change about them.</summary>
    internal static PeerCard Marked(PeerCard card, JsonElement data)
    {
        bool On(string mark) => Of(data, mark, JsonValueKind.True) != null;
        return card with { Deafened = On("deafened"), StaffMuted = On("smute"), StaffDeafened = On("sdeaf") };
    }
}
