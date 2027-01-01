// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LPChat.Core;

/// <summary>Where the player proves a character: the page to open, and the code that has to be on it.</summary>
public sealed record Proof(string Provider, Uri Page, string Code, DateTimeOffset Ends);

/// <summary>
/// Everything a connection needs. Print: the fingerprint of the key that the server has to show. Until: from then on no
/// connection begins with it any more, see <see cref="AccountClient.Close"/>.
/// </summary>
public sealed record SignedIn(Uri Server, string AccessKey, string Session, string Print)
{
    public CancellationToken Until { get; init; }

    /// <summary>
    /// Where that server is called now: its address, or the second one it has, see <see cref="Ways"/>.
    /// </summary>
    public Uri At
    {
        get => field ?? Server;
        init;
    }
}

/// <summary>
/// What comes before the first connection: checking the server's key, getting an identity, and signing in. The key is
/// checked before anything about the player is sent. Refuses to run without consent, and while LPChat is offline.
/// </summary>
public sealed class AccountClient(VoiceSettings settings, Action? changed = null) : IDisposable
{
    /// <summary>The plugin's version, as the server is told it.</summary>
    public static readonly string Version = typeof(AccountClient).Assembly.GetName().Version!.ToString(3);

    private static readonly JsonSerializerOptions sparse = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>For the first tries with two addresses, see <see cref="Ways.IsBrief"/>.</summary>
    private static readonly TimeSpan brief = TimeSpan.FromSeconds(4);

    private WireClient http = NewClient();
    private CancellationTokenSource open = new(); // see SignedIn.Until

    private static WireClient NewClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 64 * 1024,
        };

    /// <summary>Doubtful: every connection with it was lost, so the server may not know it any more.</summary>
    private sealed record Session(string Token, long HalfOver, long Over, bool Doubtful = false);

    // by server and identity, only in memory
    private readonly ConcurrentDictionary<string, Session> sessions = new();
    private readonly Ways ways = new(settings);
    private readonly SemaphoreSlim signingIn = new(1); // two rooms that connect at once share one session
    private int era; // goes up whenever all sessions are forgotten

    // the last sign-in that failed, and how many did. Whoever waited for that one doesn't ask the same again
    private (string Id, string Code, string About) failed = ("", "", "");
    private int failures;

    // ---- checking the server ----

    /// <summary>
    /// At: where the server has proved its key just now. What is asked after that goes there and nowhere else.
    /// TakesBack: see <see cref="Doubt"/>.
    /// </summary>
    private sealed record Greeting(Uri At, string Key, string Print, string Challenge, bool TakesBack);

    /// <summary>
    /// Error codes that are accepted before the server has shown its key. Any other becomes "server-unreachable".
    /// </summary>
    private static readonly HashSet<string> acceptedEarly =
    [
        "closed-now",
        "wrong-address",
        "only-at-home",
        "too-many-attempts",
        "server-not-secure",
        "consent-required",
        "offline",
    ];

    /// <summary>
    /// Asks the server who it is. If it may be at either of two addresses both are asked, and the first one that shows
    /// the right key counts.
    /// </summary>
    private async Task<Greeting> HelloAsync(Uri server, CancellationToken ct)
    {
        var where = ways.Where(server);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (ways.IsBrief(server))
            time.CancelAfter(brief);
        var asked = where.Select(at => HelloAsync(server, at, time.Token, ct)).ToList();
        VoiceException? why = null;
        while (asked.Count > 0)
        {
            var one = await Task.WhenAny(asked);
            asked.Remove(one);
            try
            {
                var hello = await one;
                ways.Found(server, hello.At);
                time.Cancel(); // it doesn't matter any more what the other one says
                _ = Task.WhenAll(asked).ContinueWith(static t => t.Exception, TaskScheduler.Default);
                return hello;
            }
            catch (VoiceException e)
            {
                if (why is null or { Code: "server-unreachable" }) // any other reason says more
                    why = e;
            }
        }
        throw why!;
    }

    /// <param name="time">Ends when it has taken too long, or when <paramref name="ct"/> does.</param>
    private async Task<Greeting> HelloAsync(Uri server, Uri at, CancellationToken time, CancellationToken ct)
    {
        var nonce = Keys.Nonce();
        JsonElement answer;
        try
        {
            answer = await AskAsync(at, "hello", new { nonce }, false, time);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new VoiceException("server-unreachable") { Gone = at };
        }
        catch (VoiceException e) when (e.Code == "not-found")
        {
            throw new VoiceException("version-mismatch"); // it doesn't know the question
        }
        catch (VoiceException e) when (!acceptedEarly.Contains(e.Code))
        {
            throw new VoiceException("server-unreachable") { Gone = e.Gone };
        }
        if (ServerConnection.Int(answer, "protocol") != ServerConnection.Protocol)
            throw new VoiceException("version-mismatch");
        var (key, challenge, checks) = (
            Str(answer, "key"),
            Str(answer, "challenge"),
            answer.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.True
        );
        if (
            challenge.Length > 200
            || !Keys.Signed(
                key,
                $"xvp-hello-1\n{Host(at)}\n{nonce}\n{challenge}\n{(checks ? "checks" : "open")}",
                Str(answer, "sign")
            )
        )
            throw new VoiceException("server-unproven");
        var takesBack = answer.TryGetProperty("back", out var may) && may.ValueKind == JsonValueKind.True;
        return new(at, key, Trust(server, Keys.Print(key), checks), challenge, takesBack);
    }

    /// <summary>
    /// Remembers the first key a server shows, unless a connection code has said which one it has to be. From then on
    /// only that one is accepted.
    /// </summary>
    private string Trust(Uri server, string print, bool checks)
    {
        var address = Address(server);
        lock (settings.Gate)
        {
            var known = settings.Servers.GetValueOrDefault(address);
            if (known != null && known.Print != print)
                throw new VoiceException("server-changed") { About = print };
            if (known is { Checks: true } && !checks)
                throw new VoiceException("server-unchecked");
            if (known?.Checks == checks)
                return print;
            settings.Servers = new(settings.Servers)
            {
                [address] = new()
                {
                    Print = print,
                    Checks = checks,
                    Spare = KnownServer.SpareOf(known, print),
                },
            };
        }
        changed?.Invoke();
        return print;
    }

    // ---- identity ----

    /// <summary>
    /// A new identity, from a server that doesn't check characters. The others answer "verify-needed".
    /// </summary>
    public async Task<SavedAccount> CreateAsync(Uri server, CancellationToken ct = default)
    {
        var hello = await HelloAsync(server, ct);
        var (pub, key) = Keys.Make();
        return Account(await AskAsync(hello.At, "account", new { pub }, true, ct), key);
    }

    /// <summary>
    /// Starts proving a character. Ticket: what <see cref="CheckProofAsync"/> asks with. Every: how long to wait
    /// between two tries.
    /// </summary>
    public async Task<(Proof Proof, string Ticket, TimeSpan Every)> BeginProofAsync(Uri server, CancellationToken ct)
    {
        var hello = await HelloAsync(server, ct);
        var answer = await AskAsync(hello.At, "verify", new { }, true, ct);
        var provider = Str(answer, "provider");
        if (!Uri.TryCreate(Str(answer, "page"), UriKind.Absolute, out var page) || !IsKnown(provider, page, server))
            throw new VoiceException("verify-unknown-page");
        int Seconds(string name, int low, int high) => Math.Clamp(ServerConnection.Int(answer, name) ?? low, low, high);
        return (
            new(
                provider,
                page,
                Names.Token(Str(answer, "code")),
                DateTimeOffset.UtcNow.AddSeconds(Seconds("expiresIn", 30, 1800))
            ),
            Str(answer, "ticket"),
            TimeSpan.FromSeconds(Seconds("interval", 1, 60))
        );
    }

    /// <summary>
    /// Asks whether the player has agreed on the page. Null: not yet. The new identity gets this key.
    /// </summary>
    public async Task<SavedAccount?> CheckProofAsync(
        Uri server,
        string ticket,
        string character,
        (string Public, string Private) key,
        CancellationToken ct
    )
    {
        var hello = await HelloAsync(server, ct); // the last check may be half an hour ago
        var answer = await AskAsync(
            hello.At,
            "verify/check",
            new
            {
                ticket,
                name = character,
                pub = key.Public,
            },
            true,
            ct
        );
        return answer.TryGetProperty("waiting", out _) ? null : Account(answer, key.Private);
    }

    /// <summary>
    /// Whether the player may be sent to this page: one of a site that this plugin knows or, with a server on this PC,
    /// one on this PC, for tests.
    /// </summary>
    public static bool IsKnown(string provider, Uri page, Uri server) =>
        page.UserInfo == ""
        && (
            (provider == "XIVAuth" && page is { Scheme: "https", Host: "xivauth.net", IsDefaultPort: true })
            || (server.IsLoopback && page is { IsLoopback: true, Scheme: "http" })
        );

    private static SavedAccount Account(JsonElement answer, string key) =>
        Names.Token(Str(answer, "account")) is { Length: > 0 } account
            ? new() { Account = account, Key = Protected.Write(key) }
            : throw new VoiceException("server-unreachable");

    // ---- signing in ----

    /// <summary>The last warning that the player has read. It is sent when signing in.</summary>
    internal string? Understood { get; set; }

    /// <summary>
    /// Signs in, unless there is a session already. A new one ends the session this character may have on another PC.
    /// All places that come at once share one try, also when it fails.
    /// </summary>
    public async Task<SignedIn> SignInAsync(Uri server, SavedAccount me, CancellationToken ct = default)
    {
        var until = Volatile.Read(ref open).Token; // before the question, so that going offline ends this one too
        MayAsk(); // a session that is there already needs no question to the server
        var failedBefore = Volatile.Read(ref failures);
        await signingIn.WaitAsync(ct);
        try
        {
            var id = Id(server, me);
            if (sessions.TryGetValue(id, out var session) && Environment.TickCount64 >= session.Over)
                session = null;
            if (session is null or { Doubtful: true })
            {
                if (failures != failedBefore && failed.Id == id)
                    throw new VoiceException(failed.Code) { About = failed.About };
                try
                {
                    session = await BeginAsync(server, me, session?.Token, ct, session);
                }
                catch (VoiceException e)
                {
                    failed = (id, e.Code, e.About);
                    failures++;
                    throw;
                }
            }
            return new(
                server,
                settings.GetAccessKey(),
                session.Token,
                settings.Servers.GetValueOrDefault(Address(server))?.Print ?? ""
            )
            {
                Until = until,
                At = ways.Now(server),
            };
        }
        finally
        {
            signingIn.Release();
        }
    }

    /// <summary>Renews the session once half of its time is over. Its connections stay.</summary>
    public async Task RenewAsync(Uri server, SavedAccount me, CancellationToken ct)
    {
        await signingIn.WaitAsync(ct);
        try
        {
            if (sessions.TryGetValue(Id(server, me), out var session) && Environment.TickCount64 >= session.HalfOver)
                await BeginAsync(server, me, session.Token, ct);
        }
        finally
        {
            signingIn.Release();
        }
    }

    /// <summary>Signs in even if there is a session. That one goes on, and its connections stay.</summary>
    public async Task SignInAgainAsync(Uri server, SavedAccount me, CancellationToken ct)
    {
        await signingIn.WaitAsync(ct);
        try
        {
            await BeginAsync(server, me, sessions.GetValueOrDefault(Id(server, me))?.Token, ct);
        }
        finally
        {
            signingIn.Release();
        }
    }

    /// <summary>
    /// The server doesn't know this session any more. Token: only if it is still this one, because another place may
    /// have signed in again already.
    /// </summary>
    public void Forget(Uri server, SavedAccount me, string? token = null)
    {
        var id = Id(server, me);
        if (token == null)
            sessions.TryRemove(id, out _);
        else if (sessions.TryGetValue(id, out var session) && session.Token == token)
            sessions.TryRemove(new(id, session));
    }

    /// <summary>
    /// Every place with this session was lost at once. The server has probably started again and forgotten it, so the
    /// next one signs in before it comes in, once for all of them. If the server still knows the session, that only
    /// renews it. A server that doesn't say it can do this is asked with the session as it is.
    /// </summary>
    internal void Doubt(Uri server, SavedAccount me, string token)
    {
        var id = Id(server, me);
        if (sessions.TryGetValue(id, out var session) && session.Token == token)
            sessions.TryUpdate(id, session with { Doubtful = true }, session);
    }

    /// <summary>
    /// Nothing of ours is connected to this server any more, or nobody has answered for it. If it has a second address,
    /// both are asked from now on, also by whoever has signed in at one of them meanwhile and found nobody there after
    /// that. Whether our sessions count there we don't know. True: see <see cref="Ways.Gone"/>.
    /// </summary>
    internal bool Gone(Uri server)
    {
        var isNew = ways.Gone(server);
        if (!ways.IsLost)
            return false;
        foreach (var (id, session) in sessions)
            if (id.StartsWith(Address(server) + " ", StringComparison.Ordinal))
                sessions.TryUpdate(id, session with { Doubtful = true }, session);
        return isNew;
    }

    /// <summary>A connection is open. Until it is lost, everything goes where it has got in.</summary>
    internal void Stay(SignedIn to) => ways.Stay(to.Server, to.At);

    /// <summary>Forgets all sessions. Whatever comes next begins with checking the server's key again.</summary>
    public void ForgetAll()
    {
        Interlocked.Increment(ref era);
        sessions.Clear();
        ways.StartOver();
    }

    /// <summary>
    /// For going offline: whatever is being asked ends, no connection is kept for the next question, and nobody
    /// connects with what they signed in with before.
    /// </summary>
    internal void Close()
    {
        ForgetAll();
        _ = Interlocked.Exchange(ref open, new()).CancelAsync();
        // Whoever waits for an answer is told so on another thread as well: here it is the game's, and under the lock.
        _ = Task.Run(Interlocked.Exchange(ref http, NewClient()).Dispose);
    }

    private void MayAsk()
    {
        if (!settings.HasConsent)
            throw new VoiceException("consent-required");
        if (settings.Offline)
            throw new VoiceException("offline");
    }

    /// <summary>`doubtful`: the session we may still have, see <see cref="Doubt"/>.</summary>
    private async Task<Session> BeginAsync(
        Uri server,
        SavedAccount me,
        string? before,
        CancellationToken ct,
        Session? doubtful = null
    )
    {
        var eraBefore = Volatile.Read(ref era);

        // Everything may have been forgotten while this waited for an answer. What comes of it must not be used then.
        void StillWanted()
        {
            if (Volatile.Read(ref era) != eraBefore)
                throw new OperationCanceledException();
        }

        var hello = await HelloAsync(server, ct);
        StillWanted();
        if (doubtful != null && !hello.TakesBack)
            return sessions[Id(server, me)] = doubtful with { Doubtful = false };
        var secret = Protected.Read(me.Secret);
        if (me.Key == "" && secret != "")
        {
            // VoiceSettings.Upgrade makes the key, unless Windows couldn't protect it at that moment
            me.Key = Protected.Write(Keys.Make().Private);
            changed?.Invoke();
        }
        if (Protected.Read(me.Key) is not { Length: > 0 } key)
        {
            // throws if Windows can't protect anything right now. The key may be good then, and is kept
            Protected.Write("x");
            throw new VoiceException("bad-account"); // the file is from another PC
        }
        var sign = Keys.Sign(key, $"xvp-signin-1\n{hello.Key}\n{hello.Challenge}\n{me.Account}");
        var answer = await AskAsync(
            hello.At,
            "session",
            new
            {
                account = me.Account,
                version = Version,
                challenge = hello.Challenge,
                sign,
                before,
                back = doubtful != null ? 1 : (int?)null,
                understood = Understood,
                secret = secret == "" ? null : secret,
                pub = secret == "" ? null : Keys.PublicOf(key),
            },
            true,
            ct
        );
        if (Names.Token(Str(answer, "session")) is not { Length: > 0 } token)
            throw new VoiceException("server-unreachable");
        if (me.Secret != "")
        {
            me.Secret = "";
            changed?.Invoke();
        }
        StillWanted();
        if (ways.Learn(server, hello.At, hello.Key, answer))
            changed?.Invoke();
        var (now, life) = (
            Environment.TickCount64,
            1000L * Math.Clamp(ServerConnection.Int(answer, "expiresIn") ?? 0, 2, 3600)
        );
        return sessions[Id(server, me)] = new(token, now + life / 2, now + life);
    }

    /// <summary>
    /// What everything about a server is kept under. The host name is in ASCII letters, so that a server has one entry
    /// however its address is written.
    /// </summary>
    internal static string Address(Uri server) => $"{server.Scheme}://{Host(server)}";

    /// <summary>Host and port of a server, as they stand in what it signs.</summary>
    internal static string Host(Uri server) =>
        (server.HostNameType == UriHostNameType.IPv6 ? $"[{server.IdnHost}]" : server.IdnHost)
        + (server.IsDefaultPort ? "" : ":" + server.Port);

    private static string Id(Uri server, SavedAccount me) => Address(server) + " " + me.Account;

    // ---- one question over HTTP ----

    private async Task<JsonElement> AskAsync(Uri at, string what, object body, bool withKey, CancellationToken ct)
    {
        var client = Volatile.Read(ref http); // before the question as well: going offline disposes this one
        MayAsk();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(at, "/api/" + what))
        {
            Content = new StringContent(JsonSerializer.Serialize(body, sparse), Encoding.UTF8, "application/json"),
        };
        var nobody = false; // what we got, if anything, isn't from the server itself
        try
        {
            if (withKey)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.GetAccessKey());
            nobody = true;
            using var response = await client.SendAsync(request, ct);
            nobody =
                response.StatusCode
                    is HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout;
            var answer = ServerConnection.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            // of these three the server itself only says one, and then with a reason
            if (nobody && (response.StatusCode != HttpStatusCode.ServiceUnavailable || Str(answer, "error") == ""))
                throw new VoiceException("server-unreachable") { Gone = at };
            return response.IsSuccessStatusCode ? answer : throw Refused(answer, "server-unreachable");
        }
        catch (HttpRequestException e) when (e.InnerException is AuthenticationException)
        {
            throw new VoiceException("server-not-secure"); // its certificate was refused
        }
        catch (Exception e)
            when (e is HttpRequestException or JsonException or FormatException or InvalidOperationException
                || (e is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            throw new VoiceException("server-unreachable") { Gone = nobody ? at : null };
        }
    }

    /// <summary>The server's refusal: its code, and whom it is about or what its operator says.</summary>
    internal static VoiceException Refused(JsonElement answer, string otherwise = "error") =>
        new(Str(answer, "error") is { Length: > 0 } code ? Names.Code(code) : otherwise)
        {
            About = Names.IsCharacter(Str(answer, "name")) ? Str(answer, "name") : Names.Said(Str(answer, "message")),
        };

    private static string Str(JsonElement j, string name) => ServerConnection.Str(j, name) ?? "";

    public void Dispose() => http.Dispose();
}
