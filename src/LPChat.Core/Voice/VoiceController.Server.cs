// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// The server: its address, who we are to it, whether anything is wrong with it, and the line that is open while
/// someone could ring.
/// </summary>
public sealed partial class VoiceController
{
    /// <summary>
    /// Switches to the server of a connection code: its address, its access key and the identity it has to show. Not
    /// in a plugin that came with its server.
    /// </summary>
    public void Use(ConnectionCode code)
    {
        lock (sync)
        {
            if (settings.HasBuiltIn)
                return;
            // first, because Windows can refuse: then nothing has changed, and the old key doesn't go to the new
            // address
            var key = Protected.Write(code.AccessKey.Trim());
            Disconnect();
            (settings.ServerUrl, settings.AccessKey, accessKeyServer) = (code.Address, key, code.Address);
            lock (settings.Gate)
                settings.Servers = new(settings.Servers)
                {
                    [code.Address] = new()
                    {
                        Print = code.Print,
                        Checks = settings.Servers.GetValueOrDefault(code.Address)?.Checks ?? false,
                        Spare = KnownServer.SpareOf(settings.Servers.GetValueOrDefault(code.Address), code.Print),
                    },
                };
            Unsaved();
        }
    }

    /// <summary>
    /// Another address, typed in. The access key is the secret of the server it came from, so another server never gets
    /// it: it is cleared and has to be typed in as well. True if it was cleared. An address that isn't valid leaves the
    /// key alone, because nothing can be sent there. In a plugin that came with its server nothing changes.
    /// </summary>
    public bool UseAddress(string address)
    {
        lock (sync)
        {
            if (settings.HasBuiltIn)
                return false;
            Disconnect();
            settings.ServerUrl = address;
            if (ServerKey is not { Length: > 0 } serverKey || serverKey == accessKeyServer)
                return false;
            var had = accessKeyServer != "" && settings.AccessKey != "";
            accessKeyServer = serverKey;
            if (had)
                settings.AccessKey = "";
            return had;
        }
    }

    /// <summary>
    /// Forgets the identity of the current server: the next one that answers at this address is taken for the right
    /// one. Never that of the server the plugin came with.
    /// </summary>
    public void ForgetServer()
    {
        lock (sync)
        {
            if (settings.HasBuiltIn)
                return;
            Disconnect();
            lock (settings.Gate)
            {
                var next = new Dictionary<string, KnownServer>(settings.Servers);
                next.Remove(ServerKey);
                settings.Servers = next;
            }
            Unsaved();
        }
    }

    /// <summary>
    /// The identity the current server has to show, in the short form that people compare. "" if we have never been
    /// there.
    /// </summary>
    public string ServerIdentity =>
        settings.Servers.TryGetValue(ServerKey, out var known) ? Keys.Short(known.Print) : "";

    // ---- on hold ----

    /// <summary>A server that we stay away from for now. `Trying`: the pause is over, and we ask again.</summary>
    private sealed record Held(string Server, string Code, string About, long Until, bool Trying);

    private Held? held;

    private static readonly HashSet<string> holdCodes =
    [
        "signed-in-elsewhere",
        "server-changed",
        "server-unproven",
        "server-unchecked",
        "server-not-secure",
        ServerConnection.Misbehaves,
        "version-blocked",
        "closed-now",
        "banned-here",
        "warned",
    ];

    internal static bool Holds(string code) => holdCodes.Contains(code);

    internal double PauseTimes = 1; // for tests
    private Task renewing = Task.CompletedTask;
    private long nextRenewAt;

    /// <summary>
    /// Something is wrong with this server, or it told us to stay away. Every connection to it ends and every
    /// microphone goes off, and none comes back by itself, whatever the settings say about new areas and lost
    /// connections. Call under the lock.
    /// </summary>
    internal void Hold(Uri server, string code, string about)
    {
        if (Key(server) != ServerKey)
            return;
        // ms until we ask again. A server gets nothing of ours before it has shown the right key, so asking again is
        // safe.
        var pause =
            code switch
            {
                "closed-now" => 60_000,
                "server-changed" => 60_000,
                "version-blocked" => 600_000,
                "banned-here" => Verdict.Of(about).AskAgainMs,
                _ => 0,
            } * PauseTimes;
        held = new(
            Key(server),
            code,
            about,
            pause == 0 ? long.MaxValue : Environment.TickCount64 + (long)(pause * (1 + Random.Shared.NextDouble() / 2)),
            false
        ); // spread out, so that not everybody asks at once
        api.ForgetAll();
        CancelProof();
        SetTalk(null);
        (keptMic, stillOff) = (null, false);
        Stage.EndMusic(); // its source may be a microphone
        Calls.Dropped();
        foreach (var r in rooms.Append(line))
            r.Bump();
        NoneComesOn();
        NoneWasOn();
        log($"on hold: {code}");
    }

    /// <summary>
    /// The player has read why, and goes on. If the reason is another PC, whatever is connected there ends.
    /// </summary>
    public void GoOn()
    {
        lock (sync)
        {
            if (held == null)
                return;
            // sent along with the next sign-in
            if (held.Code == "warned")
                api.Understood = Verdict.Of(held.About).Id;
            held = null;
            foreach (var r in rooms.Append(line))
                if (r.Wanted != null)
                    r.Bump();
        }
    }

    /// <summary>
    /// Replaces our key, in case somebody else has it: proving the character again gives it a new one, and the old one
    /// stops working.
    /// </summary>
    public void ReplaceKey()
    {
        lock (sync)
        {
            if (name == null || !CanReplaceKey)
                return;
            var server = ServerPolicy.Validate(settings.ServerUrl);
            ForgetAccount(server, name);
            proofFor = AccountKey(server, name);
            GoOn();
            Prove();
        }
    }

    private bool CanReplaceKey =>
        held is { Code: "signed-in-elsewhere" } && settings.Servers.GetValueOrDefault(ServerKey) is { Checks: true };

    /// <summary>
    /// Keeps the session going while something is connected, and asks again when the pause of a hold is over.
    /// </summary>
    private void KeepSession()
    {
        lock (sync)
        {
            var now = Environment.TickCount64;
            if (held is { Trying: false } h && now >= h.Until)
            {
                held = h with { Trying = true };
                foreach (var r in rooms.Append(line))
                    if (r.Wanted != null)
                        r.Bump();
                foreach (var r in rooms)
                    r.Arriving = false;
            }
            if (
                !renewing.IsCompleted
                || now < nextRenewAt
                || name == null
                || rooms.Append(line).All(r => r.Active == null)
                || MyAccount() is not { } me
            )
                return;
            nextRenewAt = now + 1000;
            var server = ServerPolicy.Validate(settings.ServerUrl);
            renewing = Task.Run(async () =>
            {
                try
                {
                    await api.RenewAsync(server, me, stop.Token);
                }
                catch (OperationCanceledException) { }
                catch (VoiceException e)
                {
                    lock (sync)
                    {
                        nextRenewAt = Environment.TickCount64 + 5000; // the session lasts long enough for another try
                        if (Holds(e.Code))
                            Hold(server, e.Code, e.About);
                    }
                }
            });
        }
    }

    /// <summary>Our account on this server, or null if it hasn't given us one yet.</summary>
    internal SavedAccount? MyAccount()
    {
        try
        {
            return settings.Accounts.GetValueOrDefault(AccountKey(ServerPolicy.Validate(settings.ServerUrl), name!));
        }
        catch (VoiceException)
        {
            return null;
        }
    }

    internal void HasContacts(bool any)
    {
        if (MyAccount() is not { } me || me.HasContacts == any)
            return;
        me.HasContacts = any;
        Unsaved();
    }

    /// <summary>Owners of a venue or a group stay connected, to hear of alerts about it at once.</summary>
    internal void OwnsCommunity(bool any)
    {
        if (MyAccount() is not { } me || me.OwnsServer == any)
            return;
        me.OwnsServer = any;
        Unsaved();
    }

    internal async Task<SignedIn> SignInAsync(Uri server, string character, CancellationToken ct)
    {
        // while our data is being deleted nobody signs in or gets a new identity
        await deleting.WaitAsync(ct);
        return await api.SignInAsync(server, await AccountAsync(server, character, ct), ct);
    }

    /// <summary>Token: only if we still have this session, see <see cref="AccountClient.Forget"/>.</summary>
    internal void ForgetSession(Uri server, string character, string? token = null)
    {
        if (settings.Accounts.TryGetValue(AccountKey(server, character), out var me))
            api.Forget(server, me, token);
    }

    /// <summary>
    /// A connection with this session broke. If nothing is left of it, the next place signs in first. Call under the
    /// lock.
    /// </summary>
    internal void Broke(Uri server, string character, string token)
    {
        if (rooms.Append(line).Any(r => r.Active != null))
            return;
        if (settings.Accounts.TryGetValue(AccountKey(server, character), out var me))
            api.Doubt(server, me, token);
        api.Gone(server);
    }

    /// <summary>
    /// Nobody has answered there. As long as any place is still connected the server is there, and nothing goes
    /// elsewhere. True if the next try has a new address to ask. Call under the lock.
    /// </summary>
    internal bool Gone(Uri server) => rooms.Append(line).All(r => r.Active == null) && api.Gone(server);

    /// <summary>A place is open. Call under the lock.</summary>
    internal void Stay(SignedIn to) => api.Stay(to);

    /// <summary>The second address of our server, or "", to keep it out of the log.</summary>
    private string SpareAddress => settings.Servers.GetValueOrDefault(ServerKey)?.Spare ?? "";

    /// <summary>
    /// Seconds before each next try after a lost connection, the last one for all that follow. Partly by chance, so
    /// that not everybody knocks in the same moment when the server is back. The same for all our places, so that they
    /// come together and sign in once.
    /// </summary>
    internal readonly double[] Pauses = PausesBy(Random.Shared);

    private static readonly double[] usual = [1, 2, 4, 8, 15];

    internal static double[] PausesBy(Random dice) => [.. usual.Select(s => s * (0.5 + dice.NextDouble()))];

    /// <summary>
    /// Seconds before the next try, after so many that have failed. If a server with two addresses is gone, it is soon
    /// back at the other one. So for a while the pauses don't get longer than about three seconds.
    /// </summary>
    internal double PauseBefore(int failures)
    {
        var i = Math.Min(failures, usual.Length - 1);
        return Pauses[i] * (failures < 12 && SpareAddress != "" ? Math.Min(1, 3 / usual[i]) : 1);
    }

    /// <summary>Our account for this server and character. It is created on first use.</summary>
    private async Task<SavedAccount> AccountAsync(Uri server, string character, CancellationToken ct)
    {
        var accountKey = AccountKey(server, character);
        await accountGate.WaitAsync(ct); // two rooms connecting at once must not create two
        try
        {
            lock (sync)
                if (settings.Accounts.TryGetValue(accountKey, out var saved))
                    return saved;
            SavedAccount account;
            try
            {
                account = await api.CreateAsync(server, ct);
            }
            catch (VoiceException e) when (e.Code == "verify-needed")
            {
                lock (sync)
                    proofFor = accountKey;
                throw;
            }
            SaveAccount(accountKey, account);
            return account;
        }
        finally
        {
            accountGate.Release();
        }
    }

    private void SaveAccount(string accountKey, SavedAccount account)
    {
        lock (sync)
            settings.Accounts = new(settings.Accounts) { [accountKey] = account };
        Unsaved();
    }

    internal void ForgetAccount(Uri server, string character)
    {
        lock (sync)
        {
            // the next identity signs in for itself, even if it has the same id
            ForgetSession(server, character);
            var next = new Dictionary<string, SavedAccount>(settings.Accounts);
            next.Remove(AccountKey(server, character));
            settings.Accounts = next;
        }
    }

    private static string Key(Uri server) => AccountClient.Address(server);

    private static string AccountKey(Uri server, string character) => $"{Key(server)}|{character}";

    /// <summary>The current server as a key in the settings, or "" if its address isn't valid.</summary>
    private string ServerKey
    {
        get
        {
            try
            {
                return Key(ServerPolicy.Validate(settings.ServerUrl));
            }
            catch (VoiceException)
            {
                return "";
            }
        }
    }

    // ---- proving the character, for servers that want it ----

    private string? proofFor; // server and character, as in AccountKey, for which the server asked for proof
    private CancellationTokenSource? proving;
    private (Proof? Open, string? Error, string About) proof = (null, null, "");

    private bool ProofNeeded
    {
        get
        {
            if (proofFor == null || name == null)
                return false;
            try
            {
                return proofFor == AccountKey(ServerPolicy.Validate(settings.ServerUrl), name);
            }
            catch (VoiceException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Begins to prove that the character is the player's. The page for that appears in the status; rooms that wait for
    /// it go on by themselves.
    /// </summary>
    public void Prove()
    {
        lock (sync)
        {
            if (proving != null || !settings.IsOn || !ProofNeeded)
                return;
            var thisTry = proving = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            proof = (null, null, "");
            var (server, character) = (ServerPolicy.Validate(settings.ServerUrl), name!);
            _ = Task.Run(() => ProveAsync(server, character, thisTry));
        }
    }

    public void CancelProof()
    {
        lock (sync)
        {
            _ = proving?.CancelAsync();
            (proving, proof) = (null, (null, null, ""));
        }
    }

    private async Task ProveAsync(Uri server, string character, CancellationTokenSource thisTry)
    {
        (Proof?, string?, string) outcome = (null, null, "");
        try
        {
            var (page, ticket, interval) = await api.BeginProofAsync(server, thisTry.Token);
            lock (sync)
                if (proving == thisTry)
                    proof = (page, null, "");
            SavedAccount? account = null;
            var key = Keys.Make();
            while (account == null)
            {
                await Task.Delay(interval, thisTry.Token);
                try
                {
                    account = await api.CheckProofAsync(server, ticket, character, key, thisTry.Token);
                }
                catch (VoiceException e)
                    when (e.Code is "server-unreachable" or "verify-unreachable" && DateTimeOffset.UtcNow < page.Ends)
                { /* asked again */
                }
                if (account == null && DateTimeOffset.UtcNow > page.Ends)
                    throw new VoiceException("verify-expired"); // whatever the server says
            }
            SaveAccount(AccountKey(server, character), account);
            lock (sync)
            {
                if (proofFor == AccountKey(server, character))
                    proofFor = null;
                foreach (var r in rooms.Append(line))
                    if (r.State == VoiceState.WaitingForProof)
                        r.Bump();
            }
        }
        catch (VoiceException e)
        {
            // only the character's name that was chosen there: no other text of the server gets into our messages
            outcome = (null, e.Code, Names.Character(e.About));
            lock (sync)
                if (proving == thisTry && Holds(e.Code))
                    Hold(server, e.Code, e.About); // as on any other connection
                else if (e.Gone != null)
                    Gone(server); // the player's next try asks at both addresses
        }
        catch (OperationCanceledException) { }
        lock (sync)
            if (proving == thisTry)
                (proving, proof) = (null, outcome);
        thisTry.Dispose();
    }

    // ---- the line: open only while calls, venues or groups need it ----

    private bool pageNeedsLine;
    private bool duty;
    private bool cutscene;
    private string lineTold = "";
    private long lineRetryAt;
    private const int LineRestMs = 300_000; // how long it waits after "replaced"

    /// <summary>
    /// What the game says, before every frame. Both at once, so that no call can ring between a cutscene and the duty
    /// around it.
    /// </summary>
    public void SetQuiet(bool inDuty, bool inCutscene = false)
    {
        lock (sync)
            (duty, cutscene) = (inDuty, inCutscene);
    }

    /// <summary>
    /// Calls don't ring and go to the missed list: always in a cutscene, and in a duty or PvP unless the player wants
    /// them there. The server hears yes or no and never why. It counts for the next call: one that rings already goes
    /// on, and one that was kept out doesn't begin to.
    /// </summary>
    internal bool Quiet => cutscene || (duty && !settings.CallsInDuties);

    /// <summary>Contacts, venues or groups are on screen and need the line.</summary>
    public void SetLineOpen(bool open)
    {
        lock (sync)
            pageNeedsLine = open;
    }

    /// <summary>Someone is ringing us, and the ringtone may play. Never with Do not disturb.</summary>
    public bool ShouldRing
    {
        get
        {
            lock (sync)
                return Calls.Ringing && !settings.Panic && !settings.Deafened && !settings.DoNotDisturb;
        }
    }

    /// <summary>
    /// `changes`: we build our list of venues and groups from what changes, see <see cref="CommunityFeed"/>.
    /// </summary>
    private object LinePayload() =>
        new
        {
            kind = "line",
            changes = 1,
            allow = settings.AllowCalls.ToString().ToLowerInvariant(),
            quiet = Quiet,
            party = settings.AllowCalls == AllowCalls.Party ? OwnParty() : [],
        };

    private void KeepLine()
    {
        lock (sync)
        {
            var now = Environment.TickCount64;
            var wanted =
                !stop.IsCancellationRequested
                && settings.IsOn
                && name != null
                && (
                    Calls.Busy
                    || pageNeedsLine
                    || Reports.Writing
                    || Profiles.Unsaved
                    || AsksToDelete
                    || rooms.Any(r => r.Wanted != null)
                    || MyAccount() is { HasContacts: true } or { OwnsServer: true }
                    || (settings.HousePrompts && location is { House: not null })
                    || Communities.HasBack
                    || (settings.AllowCalls == AllowCalls.Party && partyView is { Own.Count: > 0 })
                );
            if (!wanted && line.Wanted != null)
                line.Want(null);
            if (
                wanted
                && line.Wanted == null
                && (line.Error == null || now >= lineRetryAt + (line.Error is "replaced" ? LineRestMs : 0))
            ) // after a refusal it waits before it asks again
            {
                lineRetryAt = now + 15000;
                line.Want(new Destination.Line());
            }
            Communities.Tick();
            Calls.Tick();
            Invites.Tick();
            if (
                line.Active is not { } session
                || JsonSerializer.Serialize(LinePayload()) is var payload && payload == lineTold
            )
                return;
            lineTold = payload;
            _ = session.TellAsync("line-update", LinePayload());
        }
    }
}
