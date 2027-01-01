// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// The flyers of venues. Each comes from the voice server when somebody looks at it, and nothing decodes it before
/// <see cref="PlainJpeg"/> has looked at it. It is kept on this PC for as long as a venue of ours shows it.
/// </summary>
public sealed class Flyers : PictureLine
{
    private const int Kept = 8; // in memory
    internal const int MostFiles = 50;
    internal const int MostOnDisk = 20_000_000;

    private sealed record Cached(byte[]? Jpeg, string Why, long Again)
    {
        public long Used { get; set; } = Environment.TickCount64;
    }

    private readonly Dictionary<ServerPicture, Cached> cache = [];
    private bool loading;
    private int round; // goes up with each reset, and what began in an earlier one changes nothing any more

    // what all our venues show. It is replaced and never changed. Null: not known yet
    private volatile HashSet<ServerPicture>? shown;

    internal Flyers(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings, line, new(settings, MostFiles, MostOnDisk)) { }

    // ---- looking at one ----

    /// <summary>
    /// The picture, if it is here and has passed all checks. If not, it is fetched, one at a time, and this is null
    /// until then.
    /// </summary>
    public byte[]? Get(CommunityView venue, ServerPicture flyer)
    {
        lock (sync)
        {
            if (!settings.ShowFlyers || shown?.Contains(flyer) == false)
                return null; // switched off, or its venue has taken it away since that window was drawn
            var now = Environment.TickCount64;
            var cached = cache.GetValueOrDefault(flyer);
            if (cached != null)
                cached.Used = now;
            if (loading || cached?.Jpeg != null || now < cached?.Again)
                return cached?.Jpeg;
            loading = true;
            _ = Load(line.Active, venue.Id, flyer, round);
            return null;
        }
    }

    /// <summary>Why it can't be had, as a code. "" while it is on its way.</summary>
    public string Why(ServerPicture flyer)
    {
        lock (sync)
            return cache.GetValueOrDefault(flyer)?.Why ?? "";
    }

    private async Task Load(VoiceSession? session, string communityId, ServerPicture flyer, int startRound)
    {
        var path = files.PathOf(flyer);
        var (jpeg, why) = ((byte[]?)null, Unfit);
        try
        {
            jpeg = await Task.Run(() => files.Read(path, flyer));
            if (jpeg == null)
            {
                (jpeg, why) = await Fetch(
                    session,
                    "flyer-get",
                    n => new
                    {
                        serverId = communityId,
                        id = flyer.Id,
                        n,
                    },
                    flyer,
                    () => startRound == round && settings.ShowFlyers
                );
                if (jpeg != null)
                    await Task.Run(() =>
                        files.Write(path, jpeg, () =>
                            startRound == Volatile.Read(ref round) && shown?.Contains(flyer) != false
                        )
                    );
            }
        }
        catch (Exception)
        { /* an answer that can't be read must not keep the others from being loaded */
        }
        lock (sync)
        {
            if (startRound != round)
                return;
            loading = false;
            if (shown?.Contains(flyer) != false)
                cache[flyer] = new(
                    jpeg,
                    jpeg != null ? "" : why,
                    Environment.TickCount64 + (why == Gone ? SoonMs : AgainMs)
                );
            foreach (
                var old in cache
                    .OrderByDescending(entry => entry.Value.Used)
                    .Skip(Kept)
                    .Select(entry => entry.Key)
                    .ToArray()
            )
                cache.Remove(old);
        }
    }

    // ---- on this PC ----

    /// <summary>
    /// Told of all our venues whenever something about one of them is different. A flyer that none of them shows any
    /// more goes from this PC, also one that is just on its way.
    /// </summary>
    internal void Follow(IReadOnlyList<CommunityView> venues)
    {
        HashSet<ServerPicture> current = [.. venues.Select(venue => venue.Page.Flyer).OfType<ServerPicture>()];
        if (shown?.SetEquals(current) == true)
            return;
        shown = current;
        foreach (var old in cache.Keys.Where(flyer => !current.Contains(flyer)).ToArray())
            cache.Remove(old);
        _ = Task.Run(() => files.Keep(() => shown is { } still ? [.. still.Select(NameOf)] : null));
    }

    /// <summary>"Show venue flyers" is off: nothing is fetched any more, and none of them stays here.</summary>
    public Task Forget()
    {
        lock (sync)
            Reset();
        return Task.Run(files.Clear);
    }

    internal void Reset()
    {
        round++;
        loading = false;
        shown = null;
        cache.Clear();
    }

    /// <summary>
    /// A new flyer, made by <see cref="Shrink"/>. Percent: is told how much of it is there. Stop: the player has
    /// changed their mind, and without its last piece nothing changes. The task gives the error code, or null when it
    /// worked.
    /// </summary>
    public async Task<string?> Send(
        CommunityView venue,
        byte[] jpeg,
        Action<int> percent,
        CancellationToken stop = default
    ) =>
        jpeg.Length is 0 or > Shrink.Most
            ? "picture-too-big"
            : await SendPieces(
                "flyer-add",
                (n, of, data) =>
                    new
                    {
                        serverId = venue.Id,
                        n,
                        of,
                        data,
                    },
                jpeg,
                percent,
                stop
            );
}
