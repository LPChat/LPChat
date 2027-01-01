// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>Who is near, and what the server is told about that.</summary>
public sealed partial class VoiceController
{
    private const int LingerMs = NearList.LingerMs;
    private const int WholeAreaYalms = 1000;

    private const int MaxClose = 300;
    private const int CloseRestMs = 500;

    /// <summary>
    /// What the game shows of visible players and ourselves, about ten times a second. Old data counts as "nobody in
    /// range". `partyList`: for members who aren't in sight, see <see cref="DeadMute"/>. `selfInAir`: we jump or fall.
    /// </summary>
    public void UpdateNearby(
        IReadOnlyDictionary<string, Nearby> players,
        Vector3? self = null,
        bool selfDead = false,
        PartyLines? partyList = null,
        bool selfInAir = false
    )
    {
        lock (sync) // so that nothing seen before a match is stored after it has begun
        {
            if (InMatch)
                players = OurParty(players);
            foreach (var (player, n) in players)
                if (n.Relation != Relation.None || relations.ContainsKey(player))
                    relations[player] = n.Relation;
            // before anybody new can be heard
            Floors.Update(location, self, players, Environment.TickCount64, selfInAir);
            around = new(players, self, Environment.TickCount64);
            deadMute.Update(DeadMute.OnOurMap(players, partyList, location), selfDead, Environment.TickCount64);
            Stage.Moved();
        }
    }

    /// <summary>
    /// We are in a match against other players, or may be. Then the plugin only knows our party around us: anything
    /// about others could be about the other team, even if they are in our channel or in a call with us.
    /// </summary>
    internal bool InMatch => Paused == NearbyPause.PvP;

    private Dictionary<string, Nearby> OurParty(IReadOnlyDictionary<string, Nearby> players) =>
        players.Where(p => InParty(p.Key)).ToDictionary();

    /// <summary>A match has begun: nothing that was seen before counts any more. Call under the lock.</summary>
    private void ForgetOthers()
    {
        around = around with { Players = OurParty(around.Players) };
        closeSeen.Clear();
        deadMute.Forget();
    }

    /// <summary>The nearest people that our game shows, as hashes for this place.</summary>
    internal string[] Beside(string room) =>
        around is var a && Environment.TickCount64 - a.ReadAt < 1000
            ?
            [
                .. a
                    .Players.OrderBy(p => p.Value.Distance)
                    .Take(100)
                    .Select(p => PartyView.NearHash(room, p.Key))
                    .Order(StringComparer.Ordinal),
            ]
            : [];

    private async Task NearLoop()
    {
        VoiceSession? toldSession = null;
        var listed = new NearList();
        float range = -1;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(250, stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            KeepLine();
            KeepSession();
            lock (sync)
                TellClose();
            lock (sync)
                Stage.SeeReach(); // also when the game says nothing any more
            lock (sync)
                LogFloors();
            TellSilenced();
            lock (sync)
                TellSwitches();
            lock (sync)
                Reports.Remember(rooms.SelectMany(r => r.Active?.Peers ?? []));
            VoiceSession? session;
            string room;
            lock (sync)
                (session, room) = location is { } l ? (near.Active, l.Room) : (null, "");
            if (session != toldSession)
                (toldSession, listed, range) = (session, new(), -1);
            if (session == null)
                continue;

            var reach = settings.Proximity ? settings.MaxDistance : WholeAreaYalms;
            var visible =
                around is var a && Environment.TickCount64 - a.ReadAt < 1000
                    ? a.Players
                    : new Dictionary<string, Nearby>();
            var (set, gone) = listed.Next(visible, reach, Environment.TickCount64, player =>
                PartyView.NearHash(room, player)
            );
            if (set.Length + gone.Length == 0 && range == reach)
                continue;
            range = reach;
            _ = session.TellAsync(
                "near",
                new
                {
                    range,
                    set,
                    gone,
                }
            );
        }
    }

    // our channel, as the list had it last: one that gets hidden while we are inside may be missing there
    private (string Community, string Channel, bool ByDistance)? listedChannel;

    /// <summary>
    /// Works out <see cref="ByDistance"/> for our channel. Until our list has the channel, nobody is heard who isn't
    /// near. Call under the lock after every change of place, and whenever something about our venues and groups was
    /// told.
    /// </summary>
    private void SeeDistance()
    {
        var wasByDistance = byDistance;
        if (channel.Wanted is not Destination.Channel wanted)
            (listedChannel, byDistance) = (null, true);
        else
        {
            if (
                Communities.Find(wanted.CommunityId) is { } community
                && community.Channels.FirstOrDefault(c => c.Id == wanted.ChannelId) is { } c
            )
                listedChannel = (wanted.CommunityId, wanted.ChannelId, community.GoesByDistance(c));
            else if (
                listedChannel is { } previous
                && (previous.Community, previous.Channel) != (wanted.CommunityId, wanted.ChannelId)
            )
                listedChannel = null;
            byDistance = listedChannel?.ByDistance ?? true;
        }
        if (byDistance != wasByDistance)
            drawnPeople[(int)Slot.Channel] = default; // the list of people says who is in range
        Stage.SeeReach();
    }

    // whom our game showed near enough, and when it last did
    private readonly Dictionary<string, (float Yalms, long At)> closeSeen = [];
    private string? closeRoom; // the area closeSeen is about
    private VoiceSession? closeSession;
    private HashSet<string>? closeTold; // null: nothing told on this connection yet
    private long closeToldAt;

    /// <summary>
    /// Tells the server which people in our channel are near enough by our own game, the nearest first, and never where
    /// anybody is or how far. The limit is exactly the player's own distance, without the margin of the area: otherwise
    /// people farther away would hear us who aren't in the number shown. Whoever vanishes in a crowd stays in it for a
    /// moment. Nothing is said in any other place, nor before we know that this channel goes by distance. Call under
    /// the lock.
    /// </summary>
    private void TellClose()
    {
        var (session, now) = (channel.Active, Environment.TickCount64);
        if (session != closeSession)
            (closeSession, closeTold) = (session, null);
        if (session == null || listedChannel is not { ByDistance: true })
            return;
        if (closeRoom != location?.Room)
            closeSeen.Clear(); // whoever goes somewhere else is out of hearing at once
        closeRoom = location?.Room;
        var reach = settings.Proximity ? settings.MaxDistance : WholeAreaYalms;
        if (around is var a && now - a.ReadAt < 1000)
            foreach (var (player, n) in a.Players)
                if (n.Distance < reach)
                    closeSeen[player] = (n.Distance, now);
                else
                    closeSeen.Remove(player);
        foreach (var (player, last) in closeSeen.ToList())
            if (now - last.At >= LingerMs)
                closeSeen.Remove(player);
        if (closeTold != null && now - closeToldAt < CloseRestMs)
            return;
        string[] ids =
        [
            .. session
                .Peers.Where(p => closeSeen.ContainsKey(p.Name))
                .OrderBy(p => closeSeen[p.Name].Yalms)
                .Take(MaxClose)
                .Select(p => p.Id),
        ];
        if (closeTold?.SetEquals(ids) == true)
            return;
        (closeTold, closeToldAt) = ([.. ids], now);
        _ = session.TellAsync("close", new { ids });
    }
}

/// <summary>Whom the server was told to be near, and what of that has to be told anew.</summary>
internal sealed class NearList
{
    // yalms beyond the voice range: listed a little early and dropped late, so that nobody flickers at the edge
    private const int EnterYalms = 10;
    private const int ExitYalms = 25;

    // ms: in a crowd the game shows somebody at the edge only every other moment
    internal const int LingerMs = 3000;
    private const int MaxNear = 200;

    // ms between two messages about steps after which everybody hears the same people as before
    internal const int StepsMs = 2000;

    private readonly Dictionary<string, (string Hash, int Yalms, long SeenAt)> listed = [];
    private long stepsAt = long.MinValue / 2;

    /// <summary>
    /// Who comes, goes or crosses the range is told at once, any other distance only every other second. `visible`:
    /// whom the game shows now. `reach`: the range in yalms.
    /// </summary>
    public (object[][] Set, string[] Gone) Next(
        IReadOnlyDictionary<string, Nearby> visible,
        float reach,
        long now,
        Func<string, string> hashOf
    )
    {
        var close = visible
            .Where(p => p.Value.Distance < reach + (listed.ContainsKey(p.Key) ? ExitYalms : EnterYalms))
            .OrderBy(p => p.Value.Distance)
            .Take(MaxNear)
            .ToDictionary(p => p.Key, p => (int)p.Value.Distance);
        foreach (var (player, was) in listed.ToList())
            if (visible.ContainsKey(player))
                listed[player] = was with { SeenAt = now };
            else if (now - was.SeenAt < LingerMs && close.Count < MaxNear)
                close[player] = was.Yalms;
        var gone = listed.Where(p => !close.ContainsKey(p.Key)).ToList();
        foreach (var (player, _) in gone)
            listed.Remove(player);
        var set = new List<object[]>();
        var maySteps = now - stepsAt >= StepsMs;
        foreach (var (player, yalms) in close)
        {
            var known = listed.TryGetValue(player, out var was);
            if (known && was.Yalms < reach == yalms < reach)
            {
                // small steps are not worth a message, unless they cross the edge
                if (!maySteps || Math.Abs(was.Yalms - yalms) < 4)
                    continue;
                stepsAt = now;
            }
            var hash = known ? was.Hash : hashOf(player);
            listed[player] = (hash, yalms, now);
            set.Add([hash, yalms]);
        }
        return ([.. set], [.. gone.Select(p => p.Value.Hash)]);
    }
}
