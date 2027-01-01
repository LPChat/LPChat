// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// Somebody has invited us to a venue or group, and we haven't answered. Box: it may come up by itself, and doesn't
/// only wait on its page.
/// </summary>
public sealed record Invite(string Id, string From, string CommunityId, string Name, CommunityKind Kind, bool Box);

/// <summary>
/// Waiting: for us, the oldest first. Note: why the last one couldn't be sent, as a code and whom it was for. Notes: how
/// many of those there have been.
/// </summary>
public sealed record InvitesStatus(IReadOnlyList<Invite> Waiting, (string Code, string Name) Note, int Notes)
{
    public static readonly InvitesStatus None = new([], ("", ""), 0);
}

/// <summary>
/// Invites to a venue or group: those that wait for us, and those we have sent. Whoever sends one is never told what
/// became of it. See <see cref="ServerFeatures.Invites"/>.
/// </summary>
public sealed class Invites : LineUser
{
    /// <summary>
    /// One as the server tells it. Stranger: it knows nothing that connects us. Claimed: they say that they are a friend
    /// or in our Free Company, which only our own game can tell.
    /// </summary>
    private sealed record Received(Invite Invite, bool Stranger, bool Claimed);

    private const int MostWaiting = 20;
    private const int MostSent = 200;

    private readonly RoomSlot line;
    private IReadOnlyList<Received> told = [];
    private IReadOnlyList<Invite> waiting = [];
    private readonly Dictionary<string, long> toldAt = []; // since when we know of each
    private readonly HashSet<string> answered = []; // what was said about them, so that it is said once

    // only so many at a time
    private readonly Meter answers = new(MostWaiting, 1 / 600.0);
    internal int FriendsMs = 5000; // how long the friend list may be empty after a login

    private IReadOnlyList<(string Name, string CommunityId)> sent = [];
    private string? sending; // to whom
    private long strangersAt; // when one more can be sent to a stranger, and to somebody we know
    private long knownAt;

    internal Invites(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings) => this.line = line;

    internal InvitesStatus Status() => new(waiting, Note, Notes);

    // ---- what the player does (any thread) ----

    /// <summary>Where this person can be reached: as a contact who is online, or as somebody we see.</summary>
    private (string Id, bool Contact)? Reach(string player) =>
        owner.Calls.Everybody.FirstOrDefault(c => c.Name == player && c.Online) is { } contact ? (contact.Id, true)
        : owner.IdOf(player) is { } id ? (id, false)
        : null;

    public bool Reaches(string player)
    {
        lock (sync)
            return Reach(player) != null;
    }

    /// <summary>
    /// The venue or group that they have an open invite to from us, or null. "": one is on its way right now.
    /// </summary>
    public string? SentTo(string player)
    {
        lock (sync)
        {
            if (sending == player)
                return "";
            foreach (var (name, communityId) in sent)
                if (name == player)
                    return communityId;
            return null;
        }
    }

    /// <summary>In how many minutes we can invite somebody like them again. 0: now.</summary>
    public int Minutes(string player)
    {
        lock (sync)
        {
            var left = (owner.KnowsThem(player) ? knownAt : strangersAt) - Environment.TickCount64;
            return left <= 0 ? 0 : (int)((left + 59_999) / 60_000);
        }
    }

    public Task<string?> Send(string player, CommunityView community)
    {
        lock (sync)
        {
            if (sending != null || Reach(player) is not var (id, contact))
                return Task.FromResult<string?>("no-such-person");
            sending = player;
            Note = ("", "");
            return Ask(
                line.Active,
                "place-invite",
                new
                {
                    id,
                    contact,
                    serverId = community.Id,
                    known = owner.IsFriend(player),
                },
                (_, error) =>
                {
                    sending = null;
                    if (error == null && sent.All(s => s.Name != player))
                        sent = [.. sent, (player, community.Id)]; // the list with it may come a moment later
                    else if (error == "invite-limit" && Said is { } said)
                        Wait(owner.KnowsThem(player), Seconds(said, "retryAfter"));
                    else if (error is not (null or "invite-open"))
                        Note = (error, player);
                }
            );
        }
    }

    /// <summary>It is gone, and they aren't told.</summary>
    public void Ignore(Invite invite)
    {
        lock (sync)
        {
            Tell(new { inviteId = invite.Id, ignore = true });
            told = [.. told.Where(t => t.Invite.Id != invite.Id)];
            Sort();
        }
    }

    // ---- what the server says (under the lock) ----

    internal void Told(string what, JsonElement data)
    {
        if (what == "place-invites")
        {
            told =
            [
                .. Things(data, "list")
                    .Take(MostWaiting)
                    .Select(Read)
                    .Where(t => t.Invite.Id != "" && Names.IsCharacter(t.Invite.From)),
            ];
            foreach (var gone in toldAt.Keys.Except(told.Select(t => t.Invite.Id)).ToArray())
                toldAt.Remove(gone);
            foreach (var one in told)
                toldAt.TryAdd(one.Invite.Id, Environment.TickCount64);
            Sort();
        }
        else if (what == "place-invites-sent")
        {
            sent =
            [
                .. Things(data, "list")
                    .Take(MostSent)
                    .Select(s => (Names.Character(Str(s, "to")), Str(s, "serverId"))),
            ];
            if (Part(data, "again") is not { } again)
                return;
            Wait(false, Seconds(again, "strangers"));
            Wait(true, Seconds(again, "known"));
        }
    }

    private static Received Read(JsonElement json) =>
        new(
            new(
                Str(json, "inviteId", 100),
                Names.Character(Part(json, "from") is { } from ? Str(from, "name") : ""),
                Str(json, "serverId"),
                Names.Shown(Str(json, "name")),
                Communities.KindOf(json),
                Yes(json, "box")
            ),
            Yes(json, "stranger"),
            Yes(json, "claimed")
        );

    private static int Seconds(JsonElement json, string name) => Number(json, name, 0, 86_400) ?? 0;

    private void Wait(bool known, int seconds)
    {
        var at = Environment.TickCount64 + seconds * 1000L;
        if (known)
            knownAt = at;
        else
            strangersAt = at;
    }

    /// <summary>A few times a second: our game may have found out meanwhile who somebody is.</summary>
    internal void Tick()
    {
        if (told.Count > 0)
            Sort();
    }

    private void Sort() =>
        waiting = [.. told.Where(t => !owner.IsBlocked(t.Invite.From) && IsWelcome(t)).Select(t => t.Invite)];

    /// <summary>
    /// Whether the player gets to see it. If they say that they know us and our game doesn't, the server hears that, and
    /// then tells it once more as one from a stranger. One that the player doesn't want is given back unseen.
    /// </summary>
    private bool IsWelcome(Received one)
    {
        if ((!one.Claimed && (!one.Stranger || settings.StrangerInvites)) || owner.KnowsThem(one.Invite.From))
            return true;
        if (!owner.HasFriends && Environment.TickCount64 - toldAt[one.Invite.Id] < FriendsMs)
            return false; // the game may still be reading them
        var answer = (one.Claimed ? "known " : "drop ") + one.Invite.Id;
        if (answered.Contains(answer) || !answers.Take())
            return false;
        answered.Add(answer);
        Tell(
            one.Claimed
                ? (object)new { inviteId = one.Invite.Id, known = false }
                : new { inviteId = one.Invite.Id, drop = true }
        );
        return false;
    }

    private void Tell(object answer) => _ = line.Active?.TellAsync("place-invite-answer", answer);

    /// <summary>Both lists come anew. What was said before may not have arrived.</summary>
    internal void LineOpened() => answered.Clear();

    internal void Reset()
    {
        (told, waiting, sent, sending, strangersAt, knownAt, Note) = ([], [], [], null, 0, 0, ("", ""));
        toldAt.Clear();
        answered.Clear();
    }
}
