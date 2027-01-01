// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>What can be wrong. In small letters these are the words that are sent.</summary>
public enum ReportReason
{
    Insults,
    Minor,
    Under18,
    Noise,
    Sexual,
    Hate,
    Ads,
    Posing,
    Other,
    Picture,
}

/// <summary>Line: whether one can be sent now. Sent and Error: how the last one went.</summary>
public sealed record ReportStatus(VoiceState Line, bool Sending, bool Sent, string? Error);

/// <summary>
/// Reports about people, to whoever runs the voice server. This remembers what the server called them, so that they can
/// still be reported for a while after they left.
/// </summary>
public sealed class Reports : LineUser
{
    private const int KeepMs = 10 * 60_000;
    private const int HereMs = 1000;
    private const int Most = 2700;
    private readonly RoomSlot line;
    private readonly Dictionary<string, (string Id, long Seen)> people = [];
    private string server = "";
    private bool sending;
    private bool sent;
    private string? error;

    internal Reports(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings) => this.line = line;

    /// <summary>One is being written, which needs a connection even after leaving all voice.</summary>
    internal bool Writing { get; private set; }

    /// <summary>Under the lock, four times a second, with everybody in our rooms.</summary>
    internal void Remember(IEnumerable<PeerCard> here)
    {
        if (server != settings.ServerUrl)
        {
            server = settings.ServerUrl;
            Reset();
        }
        var now = Environment.TickCount64;
        foreach (var p in here)
            if (p.Name != EchoPeer.Name)
                people[p.Name] = (p.Id, now);
        foreach (var (name, p) in people)
            if (now - p.Seen > KeepMs)
                people.Remove(name);
        if (people.Count > Most)
            foreach (var (name, _) in people.OrderByDescending(p => p.Value.Seen).Skip(Most).ToList())
                people.Remove(name);
    }

    internal void Reset()
    {
        people.Clear();
        (sent, error) = (false, null);
    }

    public ReportStatus Status()
    {
        lock (sync)
            return new(line.State, sending, sent, error ?? line.Error);
    }

    /// <summary>Can this player be reported?</summary>
    public bool Knows(string player)
    {
        lock (sync)
            return people.ContainsKey(player);
    }

    /// <summary>How many were here recently and aren't any more.</summary>
    public int HaveLeft
    {
        get
        {
            lock (sync)
            {
                var (count, now) = (0, Environment.TickCount64);
                foreach (var (_, p) in people)
                    if (now - p.Seen > HereMs)
                        count++;
                return count;
            }
        }
    }

    /// <summary>Who they are, the latest first.</summary>
    public IReadOnlyList<string> Gone
    {
        get
        {
            lock (sync)
                return
                [
                    .. people
                        .Where(p => Environment.TickCount64 - p.Value.Seen > HereMs)
                        .OrderByDescending(p => p.Value.Seen)
                        .Select(p => p.Key),
                ];
        }
    }

    /// <summary>The player begins to write one, or is done with it.</summary>
    public void Write(bool on)
    {
        lock (sync)
            (Writing, sent, error) = (on, false, null);
    }

    public void Send(string player, ReportReason reason, string text)
    {
        lock (sync)
        {
            if (sending || !people.TryGetValue(player, out var who))
                return;
            (sending, sent, error) = (true, false, null);
            Ask(
                line.Active,
                "report",
                new
                {
                    id = who.Id,
                    reason = reason.ToString().ToLowerInvariant(),
                    text,
                },
                (_, e) => (sending, sent, error) = (false, e == null, e == "no-such-person" ? "too-long-ago" : e)
            );
        }
    }
}
