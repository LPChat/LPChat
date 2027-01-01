// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>Which picture: ours beside our name, the banner on our card, or the banner of a venue or group.</summary>
public enum PictureOf
{
    Face,
    Banner,
    Community,
}

/// <summary>
/// The pictures of supporters: beside names, on cards and at the top of venues and groups. They come from the voice
/// server and from nowhere else, and only when they are looked at. Flyers have a class of their own.
/// </summary>
public sealed class Pictures : PictureLine
{
    // so many come at the same time. A long list can have one in every line
    internal const int AtOnce = 4;
    internal const int MostFiles = 1000;
    internal const int MostOnDisk = 40_000_000;
    private const int MostNames = 20_000;
    private static readonly TimeSpan unseen = TimeSpan.FromDays(14);

    /// <summary>
    /// ms: nobody has asked for it for this long, so it isn't on the screen any more. The windows ask for every frame.
    /// </summary>
    internal int LookedAtMs = 1000;
    internal int MostInMemory = 12_000_000; // bytes

    private sealed record Cached(byte[]? Jpeg, string Why, long Again)
    {
        public long Used { get; set; } = Environment.TickCount64;
    }

    private readonly Dictionary<ServerPicture, Cached> cache = [];
    private readonly Dictionary<ServerPicture, long> waiting = []; // and when somebody looked at its place last
    private readonly HashSet<ServerPicture> coming = [];
    private long bytes; // of all in the cache
    private int round; // goes up with each reset, and what began in an earlier one changes nothing any more

    // who shows which one, as we were told last: by the name of a person, or the id of a venue or group
    private readonly Dictionary<string, ServerPicture> shown = [];

    internal Pictures(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings, line, new(settings, MostFiles, MostOnDisk, unseen)) =>
        files.Always = () => owner.BlockedPictures;

    // ---- looking at one ----

    /// <summary>
    /// The picture, if it is here and has passed all checks. If not, it is fetched, and this is null until then.
    /// </summary>
    public byte[]? Get(ServerPicture picture)
    {
        lock (sync)
        {
            var now = Environment.TickCount64;
            var cached = cache.GetValueOrDefault(picture);
            if (cached != null)
                cached.Used = now;
            if (cached?.Jpeg != null || now < cached?.Again || coming.Contains(picture))
                return cached?.Jpeg;
            waiting[picture] = now;
            LoadNext();
            return null;
        }
    }

    /// <summary>Why it can't be had, as a code. "" while it is on its way.</summary>
    public string Why(ServerPicture picture)
    {
        lock (sync)
            return cache.GetValueOrDefault(picture)?.Why ?? "";
    }

    /// <summary>
    /// The small ones first, so that a list is full of faces before a banner is there. What was scrolled away
    /// meanwhile isn't fetched.
    /// </summary>
    private void LoadNext()
    {
        while (coming.Count < AtOnce && waiting.Count > 0)
        {
            var since = Environment.TickCount64 - LookedAtMs;
            foreach (var old in waiting.Where(entry => entry.Value < since).Select(entry => entry.Key).ToArray())
                waiting.Remove(old);
            if (waiting.Keys.MinBy(picture => picture.Bytes) is not { } next)
                return;
            waiting.Remove(next);
            coming.Add(next);
            _ = Load(line.Active, next, round);
        }
    }

    private async Task Load(VoiceSession? session, ServerPicture picture, int startRound)
    {
        // under the lock: nobody has taken it away meanwhile
        bool Wanted() => startRound == round && coming.Contains(picture);

        var path = files.PathOf(picture);
        var (jpeg, why) = ((byte[]?)null, Unfit);
        try
        {
            jpeg = await Task.Run(() => files.Read(path, picture));
            if (jpeg == null)
            {
                (jpeg, why) = await Fetch(session, "picture-get", n => new { id = picture.Id, n }, picture, Wanted);
                if (jpeg != null)
                    await Task.Run(() => files.Write(path, jpeg, () =>
                        {
                            lock (sync)
                                return Wanted();
                        }));
            }
        }
        catch (Exception)
        { /* an answer that can't be read must not keep the others from being loaded */
        }
        lock (sync)
        {
            if (startRound != round)
                return;
            if (coming.Remove(picture))
            {
                Uncache(picture);
                cache[picture] = new(
                    jpeg,
                    jpeg != null ? "" : why,
                    Environment.TickCount64 + (why == Gone ? SoonMs : AgainMs)
                );
                bytes += jpeg?.Length ?? 0;
                MakeRoom();
            }
            LoadNext();
        }
    }

    private void Uncache(ServerPicture picture)
    {
        if (cache.Remove(picture, out var old))
            bytes -= old.Jpeg?.Length ?? 0;
    }

    /// <summary>What nobody has looked at for the longest time goes first.</summary>
    private void MakeRoom()
    {
        if (bytes <= MostInMemory && cache.Count <= MostFiles)
            return;
        foreach (var old in cache.OrderBy(entry => entry.Value.Used).Select(entry => entry.Key).ToArray())
        {
            if (bytes <= MostInMemory && cache.Count <= MostFiles)
                return;
            Uncache(old);
        }
    }

    // ---- what is shown ----

    /// <summary>
    /// Told what somebody shows now, or null for nothing, whenever the server has said something about them. What they
    /// showed until now goes from this PC, also if it is just on its way. Who: the name of a person, or the id of a
    /// venue or group.
    /// </summary>
    internal void Follow(string who, ServerPicture? picture)
    {
        lock (sync)
        {
            var had = shown.GetValueOrDefault(who);
            if (had == picture)
                return;
            if (had != null)
                Forget(had);
            shown.Remove(who);
            if (picture == null)
                return;
            if (shown.Count >= MostNames)
            {
                shown.Clear();
            }
            shown[who] = picture;
        }
    }

    /// <summary>Nobody shows this one any more.</summary>
    internal void Forget(ServerPicture picture)
    {
        if (owner.BlockedPictures.Contains(picture))
            return;
        lock (sync)
        {
            Uncache(picture);
            waiting.Remove(picture);
            coming.Remove(picture);
        }
        var path = files.PathOf(picture);
        _ = Task.Run(() => files.Delete(path));
    }

    internal void Reset()
    {
        round++;
        cache.Clear();
        waiting.Clear();
        coming.Clear();
        shown.Clear();
        bytes = 0;
    }

    // ---- ours ----

    private static string Called(PictureOf what) =>
        what switch
        {
            PictureOf.Face => "face",
            PictureOf.Banner => "banner",
            _ => "community",
        };

    /// <summary>
    /// A new one, made by <see cref="Shrink"/>, piece by piece. Community: whose banner it is, null for our own
    /// pictures. Percent: is told how much of it is there. Stop: the player has changed their mind, and without its
    /// last piece nothing changes. The task gives the error code, or null when it worked.
    /// </summary>
    public async Task<string?> Send(
        PictureOf what,
        CommunityView? community,
        byte[] jpeg,
        Action<int> percent,
        CancellationToken stop = default
    )
    {
        if (jpeg.Length == 0 || jpeg.Length > Shrink.MostFor(what))
            return "picture-too-big";
        var error = await SendPieces(
            "picture-add",
            (n, of, data) =>
                new
                {
                    what = Called(what),
                    serverId = community?.Id,
                    n,
                    of,
                    data,
                },
            jpeg,
            percent,
            stop
        );
        if (error == null && community == null)
            owner.Profiles.Refresh(); // it is on our own card now
        return error;
    }

    /// <summary>The task gives the error code, or null when it is gone.</summary>
    public async Task<string?> Remove(PictureOf what, CommunityView? community = null)
    {
        VoiceSession? session;
        lock (sync)
            session = line.Active;
        var error = await Ask(
            session,
            "picture-remove",
            new { what = Called(what), serverId = community?.Id },
            (_, _) => { }
        );
        if (error == null && community == null)
            owner.Profiles.Refresh();
        return error;
    }
}
