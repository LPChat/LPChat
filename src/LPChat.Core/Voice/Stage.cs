// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using System.Text.Json;

namespace LPChat.Core;

public enum MusicState
{
    Off,
    Starting,
    On,
    Stopping,
}

/// <summary>
/// Our own music. Level is what is sent, 0 to 1. Silent: nothing has come from the source for a few seconds.
/// </summary>
public sealed record MusicOut(MusicState State, string Source, float Level, bool Clipping, bool Silent);

/// <summary>Where a guest hears the music from.</summary>
public enum MusicFrom
{
    Everywhere,
    Booth,
    Dj,
    LastSpot,
}

/// <summary>
/// The stage of the channel we are in, with names. Announcing and Playing: that is us. Hearing: how loud the music is
/// for us, 1 = as sent.
/// </summary>
public sealed record StageStatus(
    string? Announcer,
    bool Announcing,
    string? Dj,
    bool Playing,
    string? Next,
    bool NextIsMe,
    IReadOnlyList<(string Id, string Name)> OtherDjs,
    MusicOut Music,
    float Hearing,
    bool Muffled,
    MusicFrom From,
    string Note
)
{
    /// <summary>Counts the notes, so that the same one again is noticed.</summary>
    public int Notes { get; init; }

    /// <summary>Whoever plays, we or somebody else, plays for the whole venue and not only for this channel.</summary>
    public bool Wide { get; init; }

    /// <summary>
    /// For the owner and DJs: who already plays for the whole venue, so that we can only play for this channel. "":
    /// nobody.
    /// </summary>
    public string Taken { get; init; } = "";

    /// <summary>
    /// Where we are in relation to somebody else's music. Yard: it comes through the door. Away: too far to hear it.
    /// Unknown also where it is the same everywhere.
    /// </summary>
    public AtVenue At { get; init; }

    /// <summary>
    /// Whoever plays is in another channel: ours has no DJ of its own, and starting takes nothing from them.
    /// </summary>
    public bool DjOutside { get; init; }

    /// <summary>Our own music goes to the whole venue, as the server says, or would if we started it now.</summary>
    public bool OwnWide { get; init; }

    /// <summary>
    /// The channel that an announcement is for, ours or that of somebody else. "": the whole venue, or nobody
    /// announces.
    /// </summary>
    public string AnnouncedTo { get; init; } = "";

    /// <summary>We announce, and what we say goes out: the server has agreed.</summary>
    public bool OnAir { get; init; }

    /// <summary>
    /// The megaphone is held for one channel, and nothing of it is announced: nobody hears us until it is let go.
    /// </summary>
    public bool Unheard { get; init; }
}

/// <summary>
/// Announcing and music in a channel. The server says who has the stage: one who announces, and one DJ. We send music
/// only while it names us on this very connection, and play music only from whom it names.
/// </summary>
public sealed partial class Stage : LineUser
{
    /// <summary>
    /// What the server said last, for the current connection only. AnnouncerName is null for ourselves and for someone
    /// we don't see.
    /// </summary>
    private sealed record StageState(
        string? Announcer,
        string? AnnouncerName,
        float Duck,
        string? Dj,
        string? DjName,
        string? Next,
        IReadOnlyList<string> Djs
    )
    {
        public static readonly StageState Empty = new(null, null, 1, null, null, null, []);

        /// <summary>
        /// The areas of these two, scrambled as in <see cref="Names.Place"/>, or null if they aren't known.
        /// </summary>
        public string? AnnouncerPlace { get; init; }
        public string? DjPlace { get; init; }

        /// <summary>The channel that the announcement is for. Null: the whole venue.</summary>
        public string? AnnouncedTo { get; init; }

        /// <summary>The DJ plays for every channel of the venue.</summary>
        public bool Wide { get; init; }

        /// <summary>The DJ is in another channel of it, not in ours. The same for whoever announces.</summary>
        public bool DjOutside { get; init; }
        public bool AnnouncerOutside { get; init; }

        /// <summary>Who already plays for the whole venue, or "".</summary>
        public string Taken { get; init; } = "";

        /// <summary>
        /// We play for the whole venue, and somebody in another channel listens. They get a smaller stream of it.
        /// </summary>
        public bool Small { get; init; }
    }

    private readonly RoomSlot channel;
    private readonly IAudioBackend audio;
    private volatile StageState stage = StageState.Empty;
    private volatile string? ownId;

    private string note
    {
        get;
        set
        {
            field = value;
            if (value != "")
                noteCount++;
        }
    } = "";

    private int noteCount; // the same one again is news as well

    // announceSeen: the server has named us; announceAgreed: it has said yes to this press
    private bool announcing;
    private bool announceSeen;
    private bool announceAgreed;
    private int announceCount; // a late answer is about an earlier press
    private Slot? micBefore; // where the microphone was when the announcement began
    private MusicSender? sender;
    private Destination? playingIn;
    private bool sourceOpen;
    private bool djSeen;
    private Task closing = Task.CompletedTask;
    private readonly OwnVolume own;

    internal Stage(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot channel, IAudioBackend audio)
        : base(owner, sync, settings)
    {
        (this.channel, this.audio) = (channel, audio);
        own = new(audio.OpenMixer, Processes.IsOtherGame, settings, owner.Unsaved, owner.Say);
        own.Start();
    }

    /// <summary>
    /// The settings have to be saved now: they say what a program gets back that is about to be turned down for us.
    /// </summary>
    public bool SaveFirst => own.SaveFirst;

    /// <param name="lowered">What stood there when the settings were saved.</param>
    public void Saved(List<LoweredVolume> lowered) => own.Saved(lowered);

    internal StageStatus? Status()
    {
        if (channel.Wanted == null)
            return null;
        var current = stage;
        string? Name(string? id) => channel.Active?.Find(id)?.Name;
        var playing = sender != null;
        var (volume, muffle) = current.Dj == null || current.Dj == ownId ? (0, 0) : Music(current.Dj);
        return new(
            current.Announcer == ownId ? null : current.AnnouncerName,
            announcing,
            current.Dj == ownId ? null : current.DjName,
            playing,
            Name(current.Next),
            current.Next != null && current.Next == ownId,
            [.. current.Djs.Select(id => (id, Name(id) ?? "")).Where(d => d.Item2 != "")],
            new(
                sender is not { } s ? MusicState.Off
                    : s.Stopping ? MusicState.Stopping
                    : djSeen && sourceOpen ? MusicState.On
                    : MusicState.Starting,
                sender?.Source.Name ?? "",
                sender?.Level ?? 0,
                sender?.Clipping ?? false,
                djSeen && sourceOpen && sender?.Silent == true
            ),
            volume,
            muffle > 0,
            place.From,
            note
        )
        {
            Notes = noteCount,
            Wide = current.Wide,
            Taken = WideTaken(current),
            DjOutside = current.DjOutside,
            OwnWide = sender is { Stopping: false } ? IsWide(current) : settings.MusicWide && WideTaken(current) == "",
            AnnouncedTo = ChannelName(announcing ? aim : current.AnnouncedTo),
            OnAir = announcing && GoesOut,
            Unheard = ForNobody,
            At =
                current.Dj == ownId || !settings.MusicProximity ? AtVenue.Unknown
                : OutOfReach ? AtVenue.Away
                : place.At,
        };
    }

    // ---- what the server says, and what happens to the connection (under the lock) ----

    internal void Told(VoiceSession session, JsonElement data)
    {
        if (channel.Wanted == null)
            return; // outside of a channel no window shows the stage, so nobody could turn it down
        ownId = session.Id;
        // first, so that we have their names
        session.Outside(Each(data, "others").Take(2).Select(ServerConnection.Card).OfType<PeerCard>());
        string? Id(string name) => Str(data, name) is { Length: > 0 } id ? id : null;
        string? Name(string? id) => session.Find(id)?.Name;
        bool Elsewhere(string? id) => id != null && id != session.Id && session.Peers.All(p => p.Id != id);
        var duck =
            data.TryGetProperty("duck", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetSingle(out var to)
                ? Math.Clamp(to, 0, 1)
                : 1;
        var (announcer, dj, previous) = (Id("announcer"), Id("dj"), stage);
        stage = new(
            announcer,
            Name(announcer),
            duck,
            dj,
            Name(dj),
            Id("next"),
            [
                .. Each(data, "djs")
                    .Where(id => id.ValueKind == JsonValueKind.String)
                    .Select(id => id.GetString()!)
                    .Where(id => id.Length <= 64),
            ]
        ) // short ones only: each is looked up for every frame
        {
            AnnouncerPlace = Names.PlaceOf(Str(data, "place")),
            DjPlace = Names.PlaceOf(Str(data, "djPlace")),
            AnnouncedTo = Str(data, "to", most: 64) is { Length: > 0 } one ? one : null,
            Wide = Yes(data, "wide"),
            Taken = Str(data, "taken") is { Length: > 0 } taken ? Names.Character(taken) : "",
            Small = Yes(data, "small"),
            DjOutside = Elsewhere(dj),
            AnnouncerOutside = Elsewhere(announcer),
        };
        if (note == "dj-wide-busy" && WideTaken(previous) != "" && WideTaken(stage) == "")
            note = ""; // whoever had the whole venue has stopped
        if (announcing)
        {
            if (announcer == session.Id)
                announceSeen = true;
            // before that it may be about our last announcement
            if (announceSeen && announceAgreed && !IsOurs(stage))
            {
                note = "announcer-stopped"; // the role was taken away
                EndAnnouncement(back: true);
            }
        }
        if (sender != null)
        {
            if (dj == session.Id)
                djSeen = true;
            else if (djSeen)
                DropMusic(
                    sender.Stopping ? ""
                    : dj == null || stage.DjOutside ? "music-stopped"
                    : "music-taken-over"
                ); // one in another channel took nothing from us
        }
        if (Yes(data, "end"))
            StopMusic("venue-closed"); // fades out, as if we had stopped it
        Moved();
    }

    internal void Lost()
    {
        stage = StageState.Empty;
        ownId = null;
        announcing = false;
        djSeen = false;
        MusicGoesOut(false);
        if (sender != null && channel.Wanted != playingIn)
            DropMusic("");
        if (channel.Wanted == null)
            note = ""; // it was about the channel that we have left
    }

    internal void Opened()
    {
        SeeAim();
        if (sender is { } mine && channel.Active is { } s)
            TakeStage(mine, s); // we are back in the channel it was playing in
    }

    internal async Task CloseAsync()
    {
        Task over;
        lock (sync)
        {
            DropMusic("");
            over = closing;
        }
        await over;
        own.Dispose();
    }

    // ---- asked by the audio thread, which takes no lock ----

    internal bool IsAnnouncer(string id) => stage.Announcer == id;

    internal bool IsDj(string id) => stage.Dj == id;

    /// <summary>Whoever plays, by their id, or null.</summary>
    internal string? Dj => stage.Dj;
}
