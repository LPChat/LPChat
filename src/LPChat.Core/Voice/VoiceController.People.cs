// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>What the player has decided about somebody, and what we know of them.</summary>
public sealed partial class VoiceController
{
    public void SetPerson(string player, float volume, bool muted) =>
        Set(player, p => (p.Volume, p.Muted) = (Math.Clamp(volume, 0, 2), muted));

    /// <summary>The star of a contact. It is only for the player, and nobody is told of it.</summary>
    public void SetFavorite(string player, bool favorite) => Set(player, p => p.Favorite = favorite);

    public bool IsFavorite(string player) => settings.People.TryGetValue(player, out var p) && p.Favorite;

    /// <summary>Saved per person. Replaces the dictionary because the audio thread reads it.</summary>
    private void Set(string player, Action<PersonSettings> change)
    {
        lock (sync)
        {
            var person = settings.People.GetValueOrDefault(player)?.Copy() ?? new();
            change(person);
            settings.People = new(settings.People) { [player] = person };
            Follow(Calls.Everybody);
        }
    }

    /// <summary>
    /// Whoever is a contact now, as the server has just said. A contact keeps their id when they get another name, and
    /// then what the player has set for them goes along. Call under the lock.
    /// </summary>
    internal void Follow(IReadOnlyList<Contact> contacts)
    {
        if (MyAccount() is not { } me)
            return;
        var (before, next) = (settings.People, new Dictionary<string, PersonSettings>(settings.People));
        foreach (var contact in contacts)
        {
            if (
                me.ContactNames.GetValueOrDefault(contact.Id) is not { } name
                || name == contact.Name
                || !Names.IsCharacter(contact.Name)
                || !before.TryGetValue(name, out var had)
            )
                continue;
            // what is set for the new name already stays, and a mute stays with the old one as well
            var now = (before.GetValueOrDefault(contact.Name) ?? had).Copy();
            now.Favorite |= had.Favorite;
            next.Remove(name);
            if (had.Muted)
                next[name] = new() { Volume = had.Volume, Muted = true };
            next[contact.Name] = now;
        }
        var names = contacts
            .Where(c => next.ContainsKey(c.Name))
            .DistinctBy(c => c.Id)
            .ToDictionary(c => c.Id, c => c.Name);
        if (names.Count == me.ContactNames.Count && names.All(n => me.ContactNames.GetValueOrDefault(n.Key) == n.Value))
            return;
        (settings.People, me.ContactNames) = (next, names);
        Unsaved();
    }

    public bool IsBlocked(string player) =>
        settings.Blocked is { Count: > 0 } && BlocksOnServer().Names.Contains(player);

    /// <summary>Neither hears the other from now on, everywhere. The server is told as well.</summary>
    public void SetBlocked(string player, bool blocked)
    {
        lock (sync)
        {
            var (server, next) = (ServerKey, new Dictionary<string, BlockedPerson>(settings.Blocked));
            if (!blocked)
                foreach (var (savedName, person) in settings.Blocked)
                {
                    if (person.NamesOn(server, savedName).Contains(player))
                        next.Remove(savedName);
                }
            else if (!next.TryGetValue(player, out var person))
                next[player] = new() { Look = LastOf(player).Write() };
            else if (person.Now.GetValueOrDefault(server) is { } currentName)
                // the name of somebody we blocked belongs to another player now, and neither is to be heard
                next[player] = person.Called(server, currentName, instead: false);
            ReplaceBlocks(next);
            Calls.RemoveBlocked();
            if (blocked && IsFavorite(player))
                SetFavorite(player, false);
            if (blocked && Calls.With == player)
                Calls.Stop();
        }
    }

    /// <summary>What somebody shows, or showed when we saw them last, wherever that was.</summary>
    private LastLook LastOf(string player)
    {
        var (contact, card) = (Calls.LastOf(player), Profiles.LastOf(player));
        var look =
            contact.Look
            ?? rooms
                .SelectMany(r => r.Active?.Peers ?? [])
                .FirstOrDefault(p => p.Name == player && p.Look != null)
                ?.Look
            ?? Communities.LookOf(player)
            ?? card.Look;
        var rest = card != LastLook.None ? card : contact;
        return rest with { Look = look };
    }

    /// <summary>What somebody we have blocked showed when we saw them last, for where they aren't right now.</summary>
    public PersonLook? BlockedLook(string player) => BlockedLast(player)?.Look;

    /// <summary>The same for their card. Null if nothing is known.</summary>
    public Profile? BlockedCard(string player) =>
        BlockedLast(player) is { } last && last != LastLook.None ? Profiles.Card(last) : null;

    private LastLook? BlockedLast(string player) =>
        settings.Blocked is { Count: > 0 } ? BlocksOnServer().Looks.GetValueOrDefault(player) : null;

    /// <summary>The pictures of people we have blocked stay on this PC for as long as that.</summary>
    internal IEnumerable<ServerPicture> BlockedPictures =>
        settings.Blocked is { Count: > 0 }
            ? BlocksOnServer().Looks.Values.SelectMany(l => new[] { l.Look?.Face, l.Banner }).OfType<ServerPicture>()
            : [];

    /// <summary>
    /// The server has just told what somebody shows. Kept if we have blocked them. Nothing at all changes nothing, or
    /// the player wouldn't know any more who that is.
    /// </summary>
    internal void Saw(string player, LastLook now)
    {
        if (now == LastLook.None || BlockedLast(player) is not { } last)
            return;
        // a list only has what stands beside a name
        now = now with
        {
            Look = now.Look ?? last.Look,
            Banner = now.Banner ?? last.Banner,
            Texts = now.Texts == "" ? last.Texts : now.Texts,
        };
        if (now == last)
            return;
        lock (sync)
        {
            var server = ServerKey;
            foreach (var (name, person) in settings.Blocked)
                if (person.NamesOn(server, name).Contains(player))
                {
                    settings.Blocked = new(settings.Blocked) { [name] = person.Showing(now.Write()) };
                    Unsaved();
                    return;
                }
        }
    }

    private void ReplaceBlocks(Dictionary<string, BlockedPerson> next)
    {
        settings.Blocked = next;
        blocksVersion++;
        var list = Blocks().List;
        foreach (var r in rooms.Append(line))
            _ = r.Active?.TellAsync("blocks", new { list });
    }

    /// <summary>
    /// The block list on one server. ByHash: from the hash that the server gets to the name under which the player
    /// blocked them.
    /// </summary>
    private sealed record ServerBlocks(
        Dictionary<string, BlockedPerson> From,
        string Url,
        HashSet<string> Names,
        Dictionary<string, string> ByHash,
        IReadOnlyList<(string Name, string Before)> Shown,
        Dictionary<string, LastLook> Looks
    );

    private volatile ServerBlocks? serverBlocks;

    private ServerBlocks BlocksOnServer()
    {
        var (all, url) = (settings.Blocked, settings.ServerUrl);
        if (serverBlocks is { } cached && ReferenceEquals(cached.From, all) && cached.Url == url)
            return cached;
        var server = ServerKey;
        var names = all.SelectMany(b => b.Value.NamesOn(server, b.Key).Select(n => (Name: n, Before: b.Key)))
            .DistinctBy(n => n.Name)
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .ToList();
        return serverBlocks = new(
            all,
            url,
            [.. names.Select(n => n.Name)],
            names.ToDictionary(n => PartyView.Hash(n.Name), n => n.Before),
            [.. names.Select(n => (n.Name, n.Name == n.Before ? "" : n.Before))],
            names.ToDictionary(n => n.Name, n => LastLook.Read(all[n.Before].Look))
        );
    }

    /// <summary>Everyone blocked, for the server, as hashes of their names.</summary>
    internal (IReadOnlyList<string> List, int Version) Blocks() => ([.. BlocksOnServer().ByHash.Keys], blocksVersion);

    /// <summary>
    /// Everyone blocked, by their names on this server. Before: the name they had when the player blocked them, if it
    /// was another.
    /// </summary>
    public IReadOnlyList<(string Name, string Before)> BlockedPeople => BlocksOnServer().Shown;

    /// <summary>
    /// The server says that somebody we blocked has another name now. Our list follows on this server, so that the new
    /// name can be unblocked. True if that was new. `renamed`: who has changed their name on this connection already;
    /// each does so only once.
    /// </summary>
    internal bool Met(Uri server, PeerCard card, bool verified, HashSet<string>? renamed = null)
    {
        if (card.BlockedAs is not { } hash || settings.Blocked is not { Count: > 0 })
            return false;
        lock (sync)
        {
            if (
                Key(server) is var serverKey && serverKey != ServerKey
                || IsBlocked(card.Name)
                || !BlocksOnServer().ByHash.TryGetValue(hash, out var blockedName)
                || renamed?.Add(blockedName) == false
            )
                return false;
            ReplaceBlocks(
                new(settings.Blocked)
                {
                    [blockedName] = settings.Blocked[blockedName].Called(serverKey, card.Name, instead: verified),
                }
            );
            Unsaved();
            return true;
        }
    }

    /// <summary>Is this player using voice in one of our rooms right now?</summary>
    public bool Knows(string player)
    {
        lock (sync)
            return rooms.Any(r => r.Active?.Peers.Any(p => p.Name == player) == true);
    }

    /// <summary>
    /// The id of someone in one of our rooms, for as long as they stay there. Null if two people in one room have this
    /// name: we can't tell who is meant.
    /// </summary>
    public string? IdOf(string player)
    {
        lock (sync)
        {
            var idsPerRoom = rooms
                .Select(r => (r.Active?.Peers ?? []).Where(p => p.Name == player).Select(p => p.Id).ToList())
                .Where(l => l.Count > 0)
                .ToList();
            return idsPerRoom.Count > 0 && idsPerRoom.All(l => l.Count == 1) ? idsPerRoom[0][0] : null;
        }
    }

    /// <summary>The friend list, for people who are not in sight.</summary>
    public void UpdateFriends(IReadOnlySet<string> names) => Volatile.Write(ref friends, names);
}
