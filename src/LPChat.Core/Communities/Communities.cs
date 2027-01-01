// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// Who can enter a channel. Messages use these names too, in small letters. Chosen: people on a list. It is shown if
/// the server says so, and isn't offered.
/// </summary>
public enum ChannelAccess
{
    Open,
    Password,
    Chosen,
    Vips,
    Staff,
}

/// <summary>Who gets into a venue right now. The locks of its channels count on top.</summary>
public enum Door
{
    Open,
    VipsOnly,
    Closed,
}

/// <summary>Somebody can be several of these at once. Trusted: the staff.</summary>
public enum Role
{
    Trusted,
    Dj,
    Vip,
}

/// <summary>
/// A venue is a club or a tavern in the game. A group is for friends or a Free Company: channels, members and staff,
/// but no house, DJs, VIPs, hours or distance. A community is either of them, and messages call it a server.
/// </summary>
public enum CommunityKind
{
    Venue,
    Group,
}

/// <summary>Somebody in a venue or group. Id: only valid in this one. Here: in one of its channels right now.</summary>
public sealed record CommunityPerson(
    string Id,
    string Name,
    bool Owner = false,
    bool Trusted = false,
    bool Dj = false,
    bool Here = false
)
{
    public bool Has(Role role) =>
        role switch
        {
            Role.Trusted => Trusted,
            Role.Dj => Dj,
            _ => Vip,
        };

    /// <summary>They get into channels for VIPs, whatever else they are.</summary>
    public bool Vip { get; init; }

    /// <summary>Muted or deafened here by staff. Whoever is deafened is muted too, whatever StaffMuted says.</summary>
    public bool StaffMuted { get; init; }
    public bool StaffDeafened { get; init; }

    /// <summary>
    /// When the mute ends, on the server's clock, see <see cref="VoiceController.Until"/>. 0: until staff take it back.
    /// Only told to whom it is about and to staff.
    /// </summary>
    public long MutedUntil { get; init; }

    /// <summary>Their name on Twitch, if they are the owner or a DJ here and have given one, or "".</summary>
    public string Twitch { get; init; } = "";

    /// <summary>
    /// Everybody who may announce: the owner, staff and DJs. A DJ isn't staff, so whatever only staff can do asks for
    /// Owner or Trusted.
    /// </summary>
    public bool Staff => Owner || Trusted || Dj;

    /// <summary>What they show in place of their name, or null.</summary>
    public PersonLook? Look { get; init; }

    /// <summary>Only in the list of banned people.</summary>
    public BanInfo? Ban { get; init; }

    /// <summary>They have the megaphone of a venue.</summary>
    public bool MayAnnounce => Owner || Trusted || Dj;
}

/// <summary>Until: null if the ban has no end. At: null, and By: "", if that is unknown.</summary>
public sealed record BanInfo(DateTimeOffset? Until, DateTimeOffset? At, string By)
{
    /// <summary>The reason that staff wrote down, or "".</summary>
    public string Note { get; init; } = "";
}

/// <summary>
/// A venue or group that we are banned from, by the name it had then. Until: null if the ban has no end. Over: we can
/// join again.
/// </summary>
public sealed record BannedFrom(string Id, string Name, DateTimeOffset? Until, bool Over)
{
    public CommunityKind Kind { get; init; }
}

/// <summary>
/// Whom a channel is shown to if not to everybody: everyone with one of these roles, and these people, by <see
/// cref="CommunityPerson.Id"/>. The owner always sees it, and isn't in here.
/// </summary>
public sealed record ChannelSight(bool Staff, bool Vips, bool Djs, IReadOnlyList<string> People)
{
    internal string[] Roles =>
        [
            .. new[] { (Staff, "trusted"), (Vips, "vip"), (Djs, "dj") }
                .Where(role => role.Item1)
                .Select(role => role.Item2),
        ];

    internal static ChannelSight Of(IReadOnlyCollection<string> roles, IReadOnlyList<string> people) =>
        new(roles.Contains("trusted"), roles.Contains("vip"), roles.Contains("dj"), people);

    /// <summary>The order of the people doesn't matter.</summary>
    public bool Same(ChannelSight other) =>
        (Staff, Vips, Djs) == (other.Staff, other.Vips, other.Djs) && People.ToHashSet().SetEquals(other.People);
}

/// <summary>One channel. CanEnter: without a password. Inside is empty where we may not see it.</summary>
public sealed record ChannelView(
    string Id,
    string Name,
    ChannelAccess Access,
    bool Hidden,
    bool CanEnter,
    int Count,
    IReadOnlyList<CommunityPerson> Inside
)
{
    /// <summary>
    /// Voices get quieter with distance. Ask <see cref="CommunityView.GoesByDistance"/>, because a group has none.
    /// </summary>
    public bool ByDistance { get; init; } = true;

    /// <summary>
    /// While the channel is open: what the padlock makes of it. Null: it was never locked, and is for staff then.
    /// </summary>
    public ChannelAccess? LockedAs { get; init; }

    /// <summary>
    /// For the owner and staff, if it is hidden: who sees it. Null also from a server without <see
    /// cref="ServerFeatures.ChannelSight"/>.
    /// </summary>
    public ChannelSight? Sight { get; init; }

    /// <summary>
    /// We are staff, and don't see this one, except that somebody has moved us there. We can't change it.
    /// </summary>
    public bool Visit { get; init; }
}

/// <summary>
/// Where the music comes from, saved by the owner or a DJ. Room is the place as in <see cref="GameLocation.Room"/>.
/// </summary>
public sealed record Booth(string Room, Vector3 At);

/// <summary>
/// A deleted venue, group or channel, and until when it can be brought back. Kind: not for a channel.
/// </summary>
public sealed record DeletedThing(string Id, string Name, DateTimeOffset Until)
{
    public CommunityKind Kind { get; init; }
}

/// <summary>
/// Somebody tried to remove or delete a lot at once. Tried: what it was, as a code. Own: with our own account. The code
/// "new-code" says that a new recovery code was made, and not by this plugin.
/// </summary>
public sealed record CommunityAlarm(
    string CommunityId,
    string CommunityName,
    string Name,
    bool Own,
    DateTimeOffset At,
    string Tried
)
{
    public CommunityKind Kind { get; init; }
}

/// <summary>
/// A venue or group as this player may see it. Me: what we are there. OldCodesUntil: until when recovery codes from
/// before the last change of owner work. NewCodeAt: when the recovery code was last made, if that was a short while
/// ago. Announced: people whose role for announcing is gone, until the owner has read it. AnnouncedInAll: there may be
/// more than are named.
/// </summary>
public sealed record CommunityView(
    string Id,
    string Name,
    string OwnerName,
    bool Open,
    CommunityPerson Me,
    string Code,
    bool HasRecovery,
    string? House,
    Booth? Booth,
    IReadOnlyList<ChannelView> Channels,
    IReadOnlyList<CommunityPerson> People,
    IReadOnlyList<CommunityPerson> Banned,
    IReadOnlyList<DeletedThing> Deleted,
    DateTimeOffset OldCodesUntil,
    DateTimeOffset NewCodeAt = default
)
{
    public CommunityKind Kind { get; init; }
    public bool IsGroup => Kind == CommunityKind.Group;

    /// <summary>Whether people in this channel hear each other by distance, as nearby.</summary>
    public bool GoesByDistance(ChannelView channel) => !IsGroup && channel.ByDistance;

    public IReadOnlyList<string> Announced { get; init; } = [];

    /// <summary>What it shows about itself.</summary>
    public VenuePage Page { get; init; } = VenuePage.None;

    /// <summary>For the owner and staff: its owner is a supporter, so it can have what comes with that.</summary>
    public bool Perks { get; init; }

    /// <summary>For the owner and staff: Code is one that somebody has chosen, and not a random one.</summary>
    public bool OwnCode { get; init; }

    /// <summary>
    /// Closed for whoever isn't let in right now. Whoever is let in while it is for VIPs only doesn't have this.
    /// </summary>
    public bool Closed { get; init; }

    /// <summary>For VIPs only right now: they, DJs, staff and the owner can be in the channels.</summary>
    public bool VipsOnly { get; init; }

    public Door Door =>
        VipsOnly ? Door.VipsOnly
        : Closed ? Door.Closed
        : Door.Open;

    /// <summary>For the owner and staff: the guests who ask for them, the first one first.</summary>
    public IReadOnlyList<HelpAsked> Help { get; init; } = [];

    /// <summary>For a guest who has asked for staff.</summary>
    public HelpAnswer? Asked { get; init; }
    public int AnnouncedInAll { get; init; }
}

/// <summary>
/// A guest who asks for staff. Channel: where they are, or "". Staff: who is on the way, or "". Own: that is us.
/// </summary>
public sealed record HelpAsked(string Id, string Name, string Channel, string Staff, bool Own);

/// <summary>We have asked for staff. Staff: who is on the way, or "". Owner: that is the owner.</summary>
public sealed record HelpAnswer(string Staff, bool Owner);

/// <summary>
/// One thing that the owner or staff did. What, Access, Role and Tried are codes; Who, About, Where, From, To and
/// Person are names. Number and At identify it. Times: so often in a row. Undone: it was taken back. First: what an
/// undo took back, if that was a single thing.
/// </summary>
public sealed record HistoryEntry(
    int Number,
    long At,
    string Who,
    bool Own,
    string What,
    string About,
    int Times,
    bool Undone,
    bool CanUndo,
    string Where,
    string From,
    string To,
    string Access,
    string Role,
    string Tried,
    bool On,
    int Added,
    int Removed,
    string Person,
    int Came,
    bool Hour,
    HistoryEntry? First
)
{
    /// <summary>For how many minutes somebody was muted. 0: until staff take it back.</summary>
    public int Minutes { get; init; }

    /// <summary>For how many days somebody was banned. 0: until somebody unbans them.</summary>
    public int Days { get; init; }

    /// <summary>The venue was closed for everybody but VIPs, and not for the night.</summary>
    public bool Vips { get; init; }

    /// <summary>A role that an owner only shows beside their crown.</summary>
    public bool Icon { get; init; }

    /// <summary>
    /// Whom a channel is shown to since then, if that isn't everybody. Null: the server doesn't say.
    /// </summary>
    public ChannelSight? Sight { get; init; }
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(At);
}

/// <summary>
/// What somebody did in the hour before the last thing they did. Id: as in <see cref="CommunityPerson"/>, also for
/// somebody who has left.
/// </summary>
public sealed record LastHour(string Id, string Name, bool Staff, int Count, DateTimeOffset From, DateTimeOffset Until);

/// <summary>
/// A page of what the owner and staff did, the newest first. Newest: this is the first page. More: there are older
/// ones.
/// </summary>
public sealed record CommunityHistory(
    string CommunityId,
    IReadOnlyList<HistoryEntry> Entries,
    bool Newest,
    bool More,
    IReadOnlyList<LastHour> LastHours
);

/// <summary>Something that wasn't taken back. Why: as a code.</summary>
public sealed record LeftAlone(string What, string About, string Why);

/// <summary>
/// What an undo did. Person: whose hour it was, or "" for a single thing. Came: people who came in with an invite that
/// was taken back, and are still here. ShutOut: people who lost a hidden channel with it. CameInAll and ShutOutInAll:
/// there may be more than are named.
/// </summary>
public sealed record UndoResult(
    string CommunityId,
    string Person,
    int Done,
    IReadOnlyList<LeftAlone> Left,
    IReadOnlyList<string> Came,
    int CameInAll,
    IReadOnlyList<string> ShutOut,
    int ShutOutInAll
);

/// <summary>
/// The venue that belongs to the house we are standing in. ForAdults: only set for somebody who isn't in it yet.
/// </summary>
public sealed record HouseVenue(string Id, string Name, string OwnerName, bool Member, bool ForAdults = false);

/// <summary>
/// Note: how the last request ended, as a code and what it was about. Recovery is a code to show. It, Alarms and Undone
/// stay until they are dismissed. Deleted: venues and groups of ours that can be brought back.
/// </summary>
public sealed record CommunitiesStatus(
    IReadOnlyList<CommunityView> List,
    HouseVenue? Here,
    (string Code, string About) Note,
    (string CommunityId, string Code) Recovery,
    IReadOnlyList<DeletedThing> Deleted,
    IReadOnlyList<CommunityAlarm> Alarms,
    UndoResult? Undone
)
{
    /// <summary>
    /// What we have become since the player last looked: by the id of the venue or group, "owner", "trusted", "dj" or
    /// "vip".
    /// </summary>
    public IReadOnlyDictionary<string, string> NewRoles { get; init; } = None;

    /// <summary>Where we were when the game was closed, for a while after the next login.</summary>
    public WayBack? Back { get; init; }

    /// <summary>
    /// When the ban ends that <see cref="Note"/> is about: one that we made, or our own. Null: it has no end.
    /// </summary>
    public DateTimeOffset? NoteUntil { get; init; }

    /// <summary>How many notes there have been, including this one.</summary>
    public int Notes { get; init; }

    /// <summary>Where we are banned, or were until a while ago.</summary>
    public IReadOnlyList<BannedFrom> Bans { get; init; } = [];

    /// <summary>One of ours by its id, or null.</summary>
    public CommunityView? Find(string? id) => List.FirstOrDefault(v => v.Id == id);

    internal static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();
}

/// <summary>
/// We were in this channel, it is still there, and we may go in. LoggedOut: the game wasn't closed since. WentOffline:
/// LPChat was, by the player.
/// </summary>
public sealed record WayBack(CommunityView Community, ChannelView Channel, bool LoggedOut, bool WentOffline = false);

/// <summary>
/// The venues and groups this character belongs to, as the server tells us, and what the player does with them.
/// </summary>
public sealed partial class Communities : LineUser
{
    private readonly RoomSlot line;
    private readonly RoomSlot channelSlot;
    private readonly CommunityFeed feed = new();
    private HouseVenue? here;
    private (VoiceSession? Line, string Said) houseTold; // the last message about the house we are in

    // the house we are in, and the one whose offer was answered with Not now or Join
    private string? visiting;
    private string? answered;
    private long nextLook;
    internal static int EnterMs = 10_000;

    // once its list is here we enter its first open channel. Only for a short time: later it would come as a surprise
    private (string Id, long Until)? enter;
    private (string CommunityId, string Code) recovery = ("", "");
    private IReadOnlyList<DeletedThing> deleted = [];
    private IReadOnlyList<BannedFrom> bans = [];
    private DateTimeOffset? noteUntil;
    private IReadOnlyList<CommunityAlarm> alarms = [];

    // when the last alarm was that somebody has seen, by venue or group and by person
    private readonly Dictionary<(string CommunityId, string Name), DateTimeOffset> dismissed = [];
    private UndoResult? undone;
    private CommunityHistory? history;
    private string? watched; // whose history is on screen
    private HistoryEntry? above; // the page on screen begins below this one. Null: with the newest

    // stale: something may have changed since the history was read. reading: we are at it
    private bool stale;
    private bool reading;
    private long nextRead;
    private long askedAt;

    internal Communities(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line, RoomSlot channel)
        : base(owner, sync, settings) => (this.line, channelSlot) = (line, channel);

    internal CommunitiesStatus Status() =>
        new(feed.All, here, Note, recovery, deleted, alarms, undone)
        {
            NewRoles = newRoles,
            Back = WayBack(),
            Bans = bans,
            NoteUntil = noteUntil,
            Notes = Notes,
        };

    /// <summary>What somebody shows in one of ours.</summary>
    internal PersonLook? LookOf(string player) =>
        feed.All.SelectMany(c => c.People).FirstOrDefault(p => p.Name == player && p.Look != null)?.Look;

    internal CommunityView? Find(string id) => feed.All.FirstOrDefault(community => community.Id == id);

    /// <summary>The one whose channel we are in.</summary>
    internal CommunityView? Current =>
        channelSlot.Wanted is Destination.Channel wanted ? Find(wanted.CommunityId) : null;

    /// <summary>With today's names, which may have changed since we joined.</summary>
    internal string? Label(Destination.Channel at) =>
        Find(at.CommunityId) is { } community
        && community.Channels.FirstOrDefault(channel => channel.Id == at.ChannelId) is { } channel
            ? $"{community.Name} / {channel.Name}"
            : null;

    // ---- what the player does (any thread). The tasks give the error code, or null when it worked ----

    public Task<string?> Create(string name, CommunityKind kind = CommunityKind.Venue) =>
        Do("server-create", new { name, kind = kind == CommunityKind.Group ? "group" : null }, "created", name, a =>
            recovery = (Str(a, "serverId"), Names.Token(Str(a, "recovery")))
        );

    /// <summary>
    /// With the code of a venue or group. It enters no channel: the player picks one. Led: is told which one it was, on
    /// any thread.
    /// </summary>
    public Task<string?> Join(string code, Action<string>? led = null, string name = "") =>
        Do("server-join", new { code }, "joined", name, a => led?.Invoke(Str(a, "serverId")));

    public Task<string?> Leave(CommunityView community) =>
        Do("server-leave", new { serverId = community.Id }, "left-server", community.Name);

    public Task<string?> Rename(CommunityView community, string name) =>
        Do("server-rename", new { serverId = community.Id, name }, "saved", "");

    public Task<string?> SetOpen(CommunityView community, bool open) =>
        Do("server-open", new { serverId = community.Id, open }, "", "");

    /// <summary>Closes a venue for the night, or opens it again. The locks of its channels stay as they are.</summary>
    public Task<string?> Close(CommunityView community, bool closed) =>
        Do(
            "server-close",
            new { serverId = community.Id, closed },
            closed ? "closed-venue" : "opened-venue",
            community.Name
        );

    /// <summary>
    /// From now on only VIPs, DJs, staff and the owner get in. See <see cref="ServerFeatures.VipNights"/>.
    /// </summary>
    public Task<string?> CloseButForVips(CommunityView community) =>
        Do(
            "server-close",
            new
            {
                serverId = community.Id,
                closed = true,
                vips = true,
            },
            "vips-venue",
            community.Name
        );

    /// <summary>
    /// Asks the owner and staff of a venue for help. They are told our name and which channel we are in.
    /// </summary>
    public Task<string?> AskStaff(CommunityView community) => Do("staff-ask", new { serverId = community.Id }, "", "");

    public Task<string?> CancelAsk(CommunityView community) =>
        Do("staff-cancel", new { serverId = community.Id }, "", "");

    /// <summary>Tells the guest that we are coming.</summary>
    public Task<string?> OnMyWay(CommunityView community, HelpAsked who) =>
        Do("staff-coming", new { serverId = community.Id, id = who.Id }, "on-my-way", who.Name);

    public Task<string?> HelpDone(CommunityView community, HelpAsked who) =>
        Do("staff-done", new { serverId = community.Id, id = who.Id }, "", "");

    /// <summary>One role, on or off. All others stay as they are.</summary>
    public Task<string?> SetRole(CommunityView community, CommunityPerson who, Role role, bool on) =>
        Do(
            "server-role",
            new
            {
                serverId = community.Id,
                person = who.Id,
                role = role.ToString().ToLowerInvariant(),
                on,
            },
            "",
            ""
        );

    /// <summary>
    /// What they are from now on, all in one step. None: a guest. For a server without <see
    /// cref="ServerFeatures.SeveralRoles"/>.
    /// </summary>
    public Task<string?> SetRoles(CommunityView community, CommunityPerson who, params Role[] roles) =>
        Do(
            "server-roles",
            new
            {
                serverId = community.Id,
                person = who.Id,
                roles = roles.Select(r => r.ToString().ToLowerInvariant()).ToArray(),
            },
            "",
            ""
        );

    /// <summary>
    /// Nobody in any channel here hears them until it is taken back. Their own microphone, nearby, the party and calls
    /// stay as they are.
    /// </summary>
    /// <param name="minutes">
    /// After so many the server takes it back by itself, if it can do that, see <see cref="ServerFeatures.TimedMute"/>.
    /// 0: it doesn't.
    /// </param>
    public Task<string?> MuteHere(CommunityView community, CommunityPerson who, bool on, int minutes = 0) =>
        Do(
            "server-mute",
            on && minutes > 0
                ? new
                {
                    serverId = community.Id,
                    person = who.Id,
                    on,
                    minutes,
                }
                : new
                {
                    serverId = community.Id,
                    person = who.Id,
                    on,
                },
            "",
            ""
        );

    /// <summary>From the channel they are in to this one, whatever its lock.</summary>
    public Task<string?> Move(CommunityView community, CommunityPerson who, ChannelView to) =>
        Do(
            "server-move",
            new
            {
                serverId = community.Id,
                person = who.Id,
                channelId = to.Id,
            },
            "",
            ""
        );

    /// <summary>The owner has read <see cref="CommunityView.Announced"/>.</summary>
    public Task<string?> SeenAnnounced(CommunityView community) =>
        Do("announced-seen", new { serverId = community.Id }, "", "");

    public Task<string?> Transfer(CommunityView community, CommunityPerson to) =>
        Do("server-transfer", new { serverId = community.Id, person = to.Id }, "transferred", to.Name);

    public Task<string?> NewRecovery(CommunityView community) =>
        Do("server-recovery", new { serverId = community.Id }, "", "", a => KeepRecovery(community.Id, a));

    public Task<string?> Recover(string code, Action<string>? led = null) =>
        Do("server-recover", new { code }, "recovered", "", a => led?.Invoke(Str(a, "serverId")));

    /// <summary>It can be brought back for a while, see <see cref="BringBack(DeletedThing)"/>.</summary>
    public Task<string?> Delete(CommunityView community, string typedName) =>
        Do("server-delete", new { serverId = community.Id, confirm = typedName }, "deleted", community.Name);

    /// <summary>Makes a new code. The old one stops at once, and people who joined stay.</summary>
    public Task<string?> NewCode(CommunityView community) =>
        Do("server-new-code", new { serverId = community.Id }, "new-code", "");

    public Task<string?> AddChannel(CommunityView community, string name) =>
        Do("channel-add", new { serverId = community.Id, name }, "", "");

    public Task<string?> RenameChannel(CommunityView community, ChannelView channel, string name) =>
        Do(
            "channel-rename",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                name,
            },
            "saved",
            ""
        );

    /// <summary>Without a password the channel keeps the one it had.</summary>
    public Task<string?> SetAccess(
        CommunityView community,
        ChannelView channel,
        ChannelAccess access,
        string? password = null
    ) =>
        Do(
            "channel-access",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                access = access.ToString().ToLowerInvariant(),
                password,
            },
            "",
            channel.Name
        );

    /// <summary>
    /// The padlock. Off: everybody can enter. On: as it was locked before, with the same password.
    /// </summary>
    public Task<string?> Lock(CommunityView community, ChannelView channel, bool on) =>
        Do(
            "channel-lock",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                on,
            },
            "",
            channel.Name
        );

    public Task<string?> SetByDistance(CommunityView community, ChannelView channel, bool on) =>
        Do(
            "channel-distance",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                on,
            },
            "",
            channel.Name
        );

    /// <summary>
    /// The eye. Hidden again it is for whom it was the last time, and <see cref="HiddenFor"/> says who that is. Whoever
    /// is in there stays until they leave.
    /// </summary>
    public Task<string?> Hide(CommunityView community, ChannelView channel, bool hidden) =>
        Do(
            "channel-hide",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                hidden,
            },
            "",
            "",
            answer => HiddenFor = Seen(answer, "seen")
        );

    /// <summary>Who still sees the channel that was hidden last. Null: the server doesn't say.</summary>
    public ChannelSight? HiddenFor { get; private set; }

    /// <summary>Who can still see it while it is hidden.</summary>
    public Task<string?> SetSight(CommunityView community, ChannelView channel, ChannelSight to) =>
        Do(
            "channel-sight",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                roles = to.Roles,
                people = to.People,
                sure = true, // or the server may ask first
            },
            "",
            channel.Name
        );

    public Task<string?> RemoveFrom(CommunityView community, ChannelView channel, CommunityPerson who) =>
        Do(
            "channel-remove",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                person = who.Id,
            },
            "",
            ""
        );

    public Task<string?> DeleteChannel(CommunityView community, ChannelView channel, string typedName) =>
        Do(
            "channel-delete",
            new
            {
                serverId = community.Id,
                channelId = channel.Id,
                confirm = typedName,
            },
            "deleted",
            channel.Name
        );

    /// <param name="days">How long a ban lasts, or 0 for until somebody unbans them.</param>
    /// <param name="note">Why they are banned, for the owner and staff.</param>
    public Task<string?> Kick(CommunityView community, CommunityPerson who, bool ban, int days = 0, string note = "") =>
        Do(
            "server-kick",
            new
            {
                serverId = community.Id,
                person = who.Id,
                ban,
                days,
                note = ban && note.Trim() != "" ? note.Trim() : null,
            },
            ban ? "banned-them" : "kicked-them",
            who.Name
        );

    /// <summary>Takes a ban off our own list. Nothing else changes.</summary>
    public Task<string?> HideBan(BannedFrom from) => Do("ban-hide", new { id = from.Id }, "", "");

    public Task<string?> Unban(CommunityView community, CommunityPerson who) =>
        Do("server-unban", new { serverId = community.Id, person = who.Id }, "", "");

    /// <summary>With the people, roles, bans, locks and settings it had.</summary>
    public Task<string?> BringBack(DeletedThing community) =>
        Do("server-restore", new { serverId = community.Id }, "brought-back", community.Name, a =>
            KeepRecovery(community.Id, a)
        );

    public Task<string?> BringBack(CommunityView community, DeletedThing channel) =>
        Do("channel-restore", new { serverId = community.Id, channelId = channel.Id }, "brought-back", channel.Name);

    /// <summary>Takes one thing back. What somebody else changed since stays as they left it.</summary>
    public Task<string?> Undo(CommunityView community, HistoryEntry entry) =>
        Do("server-undo", new { serverId = community.Id, entry = entry.Number }, "", "", a =>
            undone = ReadUndo(a, community.Id, "")
        );

    /// <summary>Takes back everything they did in that hour, and their role with it unless `keepRole`.</summary>
    public Task<string?> UndoHour(CommunityView community, LastHour who, bool keepRole) =>
        Do(
            "server-undo-person",
            new
            {
                serverId = community.Id,
                person = who.Id,
                keep = keepRole,
            },
            "",
            "",
            a => undone = ReadUndo(a, community.Id, who.Name)
        );

    public void DismissUndone()
    {
        lock (sync)
            undone = null;
    }

    /// <summary>A new recovery code that we asked for ourselves is shown, and is no alarm.</summary>
    private void KeepRecovery(string communityId, JsonElement answer) =>
        (recovery, dismissed[(communityId, "")]) = (
            (communityId, Names.Token(Str(answer, "recovery"))),
            Time(answer, "at")
        );

    /// <summary>
    /// The player has seen these alarms. Asking for the history tells the server so, or they would come again.
    /// </summary>
    public void DismissAlarms(string communityId)
    {
        lock (sync)
        {
            _ = Ask(line.Active, "server-history", new { serverId = communityId }, (_, _) => { });
            foreach (var alarm in alarms.Where(alarm => alarm.CommunityId == communityId))
                dismissed[(alarm.CommunityId, alarm.Name)] = alarm.At;
            alarms = [.. alarms.Where(alarm => alarm.CommunityId != communityId)];
        }
    }

    /// <summary>
    /// Who did what, a page of it, or null until it has been read. It is kept up to date while somebody goes on asking
    /// for it, and forgotten when nobody looks any more.
    /// </summary>
    public CommunityHistory? History(string communityId)
    {
        lock (sync)
        {
            if (communityId != watched)
                (watched, above, history, stale, nextRead) = (communityId, null, null, true, 0);
            askedAt = Environment.TickCount64;
            return history;
        }
    }

    public void ShowOlder()
    {
        lock (sync)
            if (history is { More: true, Entries: [.., var last] })
                (above, stale, nextRead) = (last, true, 0);
    }

    public void ShowNewest()
    {
        lock (sync)
            (above, stale, nextRead) = (null, true, 0);
    }

    /// <summary>Links the house we are in, so that people who enter it are offered this venue. Off: no house.</summary>
    public Task<string?> LinkHouse(CommunityView community, bool on) =>
        Do(
            "server-house",
            new { serverId = community.Id, house = on ? House(owner.Where) ?? "" : null },
            on ? "house-linked" : "",
            community.Name
        );

    /// <summary>Saves the spot we stand on as the place the music comes from.</summary>
    public Task<string?> SaveBooth(CommunityView community, bool on) =>
        Do(
            "server-booth",
            new
            {
                serverId = community.Id,
                booth = !on ? null
                : owner.Standing is var (room, at)
                    ? new
                    {
                        room,
                        x = at.X,
                        y = at.Y,
                        z = at.Z,
                    }
                : (object)new { },
            },
            on ? "booth-saved" : "",
            ""
        );

    /// <summary>
    /// The Join button in a linked house: becomes a member if needed and enters the first channel that is open to us.
    /// </summary>
    public Task<string?> JoinHouse()
    {
        lock (sync)
        {
            if (here is not { } venue)
                return Task.FromResult<string?>("no-such-server");
            enter = (venue.Id, Environment.TickCount64 + EnterMs);
            answered = visiting;
            Note = ("", "");
            return Ask(line.Active, "server-join-house", new { serverId = venue.Id }, (_, error) =>
            {
                if (error != null)
                    enter = null;
                (Note, noteUntil) = ((error ?? "", venue.Name), BanEnd());
            });
        }
    }

    /// <summary>The player has decided where to go since they clicked Join, and the later decision counts.</summary>
    internal void Elsewhere() => enter = null;

    public void DismissHouse()
    {
        lock (sync)
            (here, answered) = (null, visiting);
    }

    public void DismissRecovery()
    {
        lock (sync)
            recovery = ("", "");
    }

    private Task<string?> Do(string what, object data, string done, string about, Action<JsonElement>? then = null)
    {
        lock (sync)
        {
            Note = ("", "");
            return Ask(line.Active, what, data, (answer, error) =>
            {
                (Note, noteUntil) = ((error ?? done, about), BanEnd());
                if (answer is { } a)
                    then?.Invoke(a);
            });
        }
    }

    private DateTimeOffset? BanEnd() => Said is { } said ? When(said, "until") : null;

    // ---- what the server says (under the lock) ----

    /// <summary>What the people in these show beside their names, and the banners.</summary>
    private void FollowPictures(CommunityNews news)
    {
        if (news.Gone != null)
            owner.Pictures.Follow(news.Gone, null);
        foreach (var part in news.Communities)
        {
            if (part.About)
                owner.Pictures.Follow(part.View.Id, part.View.Page.Banner);
            foreach (var person in part.Step?.Came ?? part.View.People)
            {
                owner.Saw(person.Name, new LastLook(person.Look, null));
                owner.Pictures.Follow(person.Name, person.Look?.Face);
            }
        }
    }

    /// <summary>`news`: from <see cref="CommunityFeed.Read"/>.</summary>
    internal void Told(VoiceSession from, string what, JsonElement json, CommunityNews? news)
    {
        if (
            what == "house"
            && Str(json, "room") == visiting
            && visiting != answered
            && settings.HousePrompts
            && Each(json, "venues").FirstOrDefault() is { ValueKind: JsonValueKind.Object } venue
        )
            here = new(
                Str(venue, "serverId"),
                Names.Shown(Str(venue, "name")),
                Names.Character(Str(venue, "ownerName")),
                Yes(venue, "member"),
                Yes(venue, "adult")
            );
        if (news == null || !feed.Hear(from, news, Environment.TickCount64))
            return;
        owner.OwnsCommunity(feed.All.Any(community => community.Me.Owner));
        if (news.In == "" && feed.Whole)
            owner.Flyers.Follow(feed.All);
        FollowPictures(news);
        if (news.Gone != null || news.Communities.Any(part => part.About))
            LookAtRoles(whole: news.Whole && news.More.Count == 0);
        if (news.Whole || json.TryGetProperty("deleted", out _))
            deleted = Deleted(json, 50);
        if (news.Whole || json.TryGetProperty("bans", out _))
            bans =
            [
                .. Things(json, "bans")
                    .Take(50)
                    .Select(ban => new BannedFrom(
                        Str(ban, "id"),
                        Names.Shown(Str(ban, "name")),
                        When(ban, "until"),
                        Yes(ban, "over")
                    )
                    {
                        Kind = KindOf(ban),
                    }),
            ];
        // An alarm stays until somebody has seen it, and of each person only the last one. A new recovery code comes
        // first of all.
        var codes = feed
            .All.Where(community => community.Me.Owner && community.NewCodeAt > DateTimeOffset.UnixEpoch)
            .Select(community => new CommunityAlarm(
                community.Id,
                community.Name,
                "",
                true,
                community.NewCodeAt,
                "new-code"
            )
            {
                Kind = community.Kind,
            });
        alarms =
        [
            .. codes
                .Concat(news.Communities.SelectMany(part => part.Alarms))
                .Where(a => !dismissed.TryGetValue((a.CommunityId, a.Name), out var seen) || a.At > seen)
                .Concat(alarms)
                .DistinctBy(a => (a.CommunityId, a.Name))
                .Take(5),
        ];
        stale |= news.In == ""; // who enters or leaves a channel isn't in the history
        // only if it says something about us there: we may hear of the new code a moment after it is on screen
        if (news.Of(recovery.CommunityId) is { About: true } mine && !(mine.View.Me.Owner && mine.View.HasRecovery))
            DismissRecovery();
        if (enter is not var (wanted, until))
            return;
        if (Environment.TickCount64 > until)
            enter = null;
        if (enter == null || Find(wanted) is not { } community)
            return;
        enter = null;
        if (community.Channels.FirstOrDefault(channel => channel.CanEnter && !channel.Hidden) is { } open)
            owner.JoinChannel(community, open);
    }

    // ---- back to where we were when the game was closed (under the lock) ----

    internal static int BackMs = 10 * 60_000; // how long after a login it is offered
    private (SavedPlace Place, long Until, bool LoggedOut, bool WentOffline)? back;

    // the channel the player goes back into, once they have typed its password
    private (string Community, string Channel)? awaitsPassword;

    /// <summary>
    /// There is something to offer. Only while we are connected do we know whether the channel is still there and open
    /// to us.
    /// </summary>
    internal bool HasBack => back != null;

    /// <summary>
    /// First of all after a login, before the area is entered by itself. The place is kept with the character. Again:
    /// they were logged in here before, so it was a logout. Offline: LPChat was offline until now.
    /// </summary>
    internal void LoggedIn(bool again, bool offline = false) =>
        back = owner.MyAccount()?.Place is { } place ? (place, Environment.TickCount64 + BackMs, again, offline) : null;

    /// <summary>We are in a channel now. It is remembered, and what was offered before is over.</summary>
    internal void Entered(Destination.Channel at)
    {
        (back, awaitsPassword) = (null, null);
        if (
            owner.MyAccount() is not { } account
            || (account.Place is { } place && place.ServerId == at.CommunityId && place.ChannelId == at.ChannelId)
        )
            return;
        account.Place = new() { ServerId = at.CommunityId, ChannelId = at.ChannelId };
        owner.Unsaved();
    }

    /// <summary>
    /// We aren't in a channel any more: left, taken out, or gone elsewhere. After a logout nobody is logged in here, so
    /// then the place stays.
    /// </summary>
    internal void NotInChannel()
    {
        if (back != null || owner.MyAccount() is not { Place: not null } account)
            return;
        account.Place = null;
        owner.Unsaved();
    }

    private WayBack? WayBack() =>
        back is { } saved
        && Find(saved.Place.ServerId) is { } community
        && community.Channels.FirstOrDefault(channel => channel.Id == saved.Place.ChannelId) is { } channel
        && (channel.CanEnter || channel.Access == ChannelAccess.Password)
            ? new(community, channel, saved.LoggedOut, saved.WentOffline)
            : null;

    /// <summary>
    /// The player has decided. Go: back into it, and the microphone follows the setting for new places. A channel with
    /// a password has to be entered on the page.
    /// </summary>
    public void GoBack(bool go)
    {
        lock (sync)
        {
            var to = WayBack();
            back = null;
            NotInChannel();
            if (!go || to == null)
                return;
            if (to.Channel.CanEnter)
                owner.JoinChannel(to.Community, to.Channel, back: true);
            else
                awaitsPassword = (to.Community.Id, to.Channel.Id);
        }
    }

    /// <summary>
    /// Whether this is the way back that waits for a password. It may take more than one try. Whoever goes into another
    /// channel doesn't go back any more.
    /// </summary>
    internal bool GoesBack(string communityId, string channelId)
    {
        if (awaitsPassword != (communityId, channelId))
            awaitsPassword = null;
        return awaitsPassword != null;
    }

    // ---- a new role ----

    // saved with the character, so these numbers never change
    private const int OwnerFlag = 1;
    private const int TrustedFlag = 2;
    private const int DjFlag = 4;
    private const int VipFlag = 8;
    private IReadOnlyDictionary<string, string> newRoles = CommunitiesStatus.None; // replaced, never changed

    private static int RoleFlags(CommunityPerson person) =>
        (person.Owner ? OwnerFlag : 0)
        | (person.Trusted ? TrustedFlag : 0)
        | (person.Dj ? DjFlag : 0)
        | (person.Vip ? VipFlag : 0);

    /// <summary>
    /// What we are now and weren't when the player last looked is news. A role that is gone is forgotten without a
    /// word, and a new venue or group begins with what we are there. `whole`: these are all of them.
    /// </summary>
    private void LookAtRoles(bool whole)
    {
        if (owner.MyAccount() is not { } account)
            return;
        var (seen, news) = (whole ? [] : new Dictionary<string, int>(account.Roles), new Dictionary<string, string>());
        foreach (var community in feed.All)
        {
            var now = RoleFlags(community.Me);
            var was = account.Roles.GetValueOrDefault(community.Id, now);
            // an owner had everything already, and has given it away themselves
            seen[community.Id] = was = (was & OwnerFlag) != 0 ? now : was & now;
            if ((now & ~was) is var got and not 0)
                news[community.Id] =
                    (got & OwnerFlag) != 0 ? "owner"
                    : (got & TrustedFlag) != 0 ? "trusted"
                    : (got & DjFlag) != 0 ? "dj"
                    : "vip";
        }
        newRoles = news;
        if (
            seen.Count == account.Roles.Count
            && seen.All(r => account.Roles.TryGetValue(r.Key, out var before) && before == r.Value)
        )
            return;
        account.Roles = seen;
        owner.Unsaved();
    }

    /// <summary>The player has this one on the screen, and with it what they are there.</summary>
    public void SeenRole(string communityId)
    {
        lock (sync)
        {
            if (
                !newRoles.ContainsKey(communityId)
                || Find(communityId) is not { } community
                || owner.MyAccount() is not { } account
            )
                return;
            newRoles = newRoles.Where(r => r.Key != communityId).ToDictionary();
            account.Roles = new(account.Roles) { [communityId] = RoleFlags(community.Me) };
            owner.Unsaved();
        }
    }

    internal static int Count(JsonElement json, string name, int most = 100_000) =>
        json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? Math.Clamp(number, 0, most)
            : 0;

    internal static long Milliseconds(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var ms)
            ? Math.Clamp(ms, 0, 4_000_000_000_000)
            : 0;

    private static DateTimeOffset Time(JsonElement json, string name) =>
        DateTimeOffset.FromUnixTimeMilliseconds(Milliseconds(json, name));

    private static DateTimeOffset? When(JsonElement json, string name) =>
        Milliseconds(json, name) is > 0 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    private static DeletedThing[] Deleted(JsonElement json, int most) =>
        [
            .. Things(json, "deleted")
                .Take(most)
                .Select(thing => new DeletedThing(
                    Str(thing, "id"),
                    Names.Shown(Str(thing, "name")),
                    Time(thing, "until")
                )
                {
                    Kind = KindOf(thing),
                }),
        ];

    /// <summary>Only a group says its kind.</summary>
    internal static CommunityKind KindOf(JsonElement json) =>
        Str(json, "kind") == "group" ? CommunityKind.Group : CommunityKind.Venue;

    internal static CommunityView Read(JsonElement json)
    {
        static float? At(JsonElement spot, string axis) =>
            spot.TryGetProperty(axis, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetSingle(out var number)
            && MathF.Abs(number) < 100_000
                ? number
                : null;

        var booth =
            json.TryGetProperty("booth", out var spot)
            && spot.ValueKind == JsonValueKind.Object
            && (At(spot, "x"), At(spot, "y"), At(spot, "z")) is ({ } x, { } y, { } z)
                ? new Booth(Str(spot, "room"), new(x, y, z))
                : null;
        return new(
            Str(json, "id"),
            Names.Shown(Str(json, "name")),
            Names.Character(Str(json, "ownerName")),
            Yes(json, "open"),
            Person(json),
            Names.Token(Str(json, "code")),
            Yes(json, "recovery"),
            Str(json, "house") is { Length: > 0 } house ? house : null,
            booth,
            Channels(json),
            InOrder(Things(json, "people").Select(Person)),
            [
                .. Things(json, "banned")
                    .Select(banned =>
                        Person(banned) with
                        {
                            Ban = new(When(banned, "until"), When(banned, "at"), Names.Character(Str(banned, "by")))
                            {
                                Note = Names.Shown(Str(banned, "note"), 200),
                            },
                        }
                    ),
            ],
            Deleted(json, 100),
            Time(json, "oldCodes"),
            Time(json, "newCode")
        )
        {
            Announced = People(json, "announced"),
            AnnouncedInAll = Count(json, "announcedAll"),
            Closed = Yes(json, "closed"),
            VipsOnly = Yes(json, "vipsOnly") && KindOf(json) == CommunityKind.Venue,
            Kind = KindOf(json),
            Page = VenuePage.Read(json, KindOf(json)),
            Perks = Yes(json, "perks"),
            OwnCode = Yes(json, "ownCode"),
            Help =
            [
                .. Things(json, "help")
                    .Take(20)
                    .Select(guest => new HelpAsked(
                        Str(guest, "id"),
                        Names.Character(Str(guest, "name")),
                        Names.Shown(Str(guest, "channel")),
                        Coming(guest),
                        Yes(guest, "own")
                    )),
            ],
            Asked =
                json.TryGetProperty("asked", out var asked) && asked.ValueKind == JsonValueKind.Object
                    ? new(Coming(asked), Yes(asked, "owner"))
                    : null,
        };
    }

    /// <summary>Who of the staff is on the way, or "" for nobody yet.</summary>
    private static string Coming(JsonElement json) =>
        Str(json, "staff") is { Length: > 0 } who ? Names.Character(who) : "";

    internal static CommunityAlarm[] Alarms(JsonElement community) =>
        [
            .. Things(community, "alarms")
                .Take(5)
                .Select(alarm => new CommunityAlarm(
                    Str(community, "id"),
                    Names.Shown(Str(community, "name")),
                    Names.Character(Str(alarm, "name")),
                    Yes(alarm, "own"),
                    Time(alarm, "at"),
                    Names.Code(Str(alarm, "tried"))
                )
                {
                    Kind = KindOf(community),
                }),
        ];

    /// <summary>The owner first, then the staff, then everybody else.</summary>
    internal static CommunityPerson[] InOrder(IEnumerable<CommunityPerson> people) =>
        [
            .. people
                .OrderBy(p =>
                    p.Owner ? 0
                    : p.Staff ? 1
                    : 2
                )
                .ThenBy(p => p.Name, StringComparer.Ordinal),
        ];

    private static string[] Ids(JsonElement json, string name) =>
        [.. Each(json, name).Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!)];

    /// <summary>Null if it has none. The whole list counts if both are there.</summary>
    internal static PeopleStep? Step(JsonElement json) =>
        json.TryGetProperty("came", out _) || json.TryGetProperty("gone", out _)
            ? new([.. Things(json, "came").Select(Person)], Ids(json, "gone"))
            : null;

    /// <summary>How many are in these channels now, and who.</summary>
    internal static ChannelNews[] InChannels(JsonElement json) =>
        [
            .. Things(json, "channels")
                .Select(channel => new ChannelNews(
                    Str(channel, "id"),
                    Count(channel, "count"),
                    [.. Things(channel, "inside").Select(Person)],
                    channel.TryGetProperty("inside", out _) ? null : Step(channel)
                )),
        ];

    internal static ChannelView[] Channels(JsonElement json) =>
        [
            .. Things(json, "channels")
                .Select(channel => new ChannelView(
                    Str(channel, "id"),
                    Names.Shown(Str(channel, "name")),
                    Enum.TryParse<ChannelAccess>(Str(channel, "access"), true, out var access) && Enum.IsDefined(access)
                        ? access
                        : ChannelAccess.Staff,
                    Yes(channel, "hidden"),
                    Yes(channel, "enter"),
                    Count(channel, "count"),
                    [.. Things(channel, "inside").Select(Person)]
                )
                {
                    ByDistance = !Yes(channel, "far"),
                    LockedAs =
                        Enum.TryParse<ChannelAccess>(Str(channel, "lock"), true, out var was)
                        && Enum.IsDefined(was)
                        && was != ChannelAccess.Open
                            ? was
                            : null,
                    Sight = Seen(channel, "seen"),
                    Visit = Yes(channel, "visit"),
                }),
        ];

    private static ChannelSight? Seen(JsonElement json, string name) =>
        json.TryGetProperty(name, out var seen) && seen.ValueKind == JsonValueKind.Object
            ? ChannelSight.Of(Ids(seen, "roles"), Ids(seen, "people"))
            : null;

    // ---- the history ----

    private static HistoryEntry Entry(JsonElement json, bool deeper = true) =>
        new(
            Count(json, "n", int.MaxValue),
            Milliseconds(json, "at"),
            Names.Character(Str(json, "name")),
            Yes(json, "own"),
            Names.Code(Str(json, "what")),
            Names.Shown(Str(json, "about")),
            Math.Max(1, Count(json, "times")),
            Yes(json, "undone"),
            Yes(json, "undo"),
            Names.Shown(Str(json, "where")),
            Names.Shown(Str(json, "from")),
            Names.Shown(Str(json, "to")),
            Names.Code(Str(json, "access")),
            Names.Code(Str(json, "role")),
            Names.Code(Str(json, "tried")),
            Yes(json, "on"),
            Count(json, "added"),
            Count(json, "removed"),
            Names.Shown(Str(json, "person")),
            Count(json, "came"),
            Yes(json, "hour"),
            deeper && json.TryGetProperty("first", out var first) && first.ValueKind == JsonValueKind.Object
                ? Entry(first, false)
                : null
        )
        {
            Minutes = Count(json, "minutes"),
            Days = Count(json, "days"),
            Vips = Yes(json, "vips"),
            Icon = Yes(json, "icon"),
            Sight = json.TryGetProperty("roles", out _) ? ChannelSight.Of(Ids(json, "roles"), []) : null,
        };

    private static UndoResult ReadUndo(JsonElement json, string communityId, string person) =>
        new(
            communityId,
            person,
            Count(json, "done"),
            [
                .. Things(json, "left")
                    .Take(20)
                    .Select(left => new LeftAlone(
                        Names.Code(Str(left, "what")),
                        Names.Shown(Str(left, "about")),
                        Names.Code(Str(left, "why"))
                    )),
            ],
            People(json, "came"),
            Count(json, "cameAll"),
            People(json, "shut"),
            Count(json, "shutAll")
        );

    private static string[] People(JsonElement json, string name) =>
        [
            .. Each(json, name)
                .Take(20)
                .Where(person => person.ValueKind == JsonValueKind.String)
                .Select(person => Names.Character(person.GetString())),
        ];

    private void ReadHistory(VoiceSession session, string communityId, HistoryEntry? from) =>
        _ = Ask(
            session,
            "server-history",
            new { serverId = communityId, older = from == null ? null : new { at = from.At, n = from.Number } },
            (answer, _) =>
            {
                reading = false;
                if (communityId != watched || from != above)
                    return; // somebody looks at something else by now
                if (answer is not { } json)
                    (stale, nextRead) = (true, Environment.TickCount64 + 5000);
                else
                    history = new(
                        communityId,
                        [
                            .. Things(json, "entries")
                                .Take(50)
                                .Select(entry => Entry(entry))
                                .DistinctBy(entry => entry.Number),
                        ],
                        from == null,
                        Yes(json, "more"),
                        [
                            .. Things(json, "recent")
                                .Take(20)
                                .Select(hour => new LastHour(
                                    Str(hour, "id"),
                                    Names.Character(Str(hour, "name")),
                                    Yes(hour, "staff"),
                                    Count(hour, "count"),
                                    Time(hour, "from"),
                                    Time(hour, "until")
                                )),
                        ]
                    );
            }
        );

    /// <summary>
    /// For a venue or group itself `json` has our own roles there, and its name instead of a person's.
    /// </summary>
    private static CommunityPerson Person(JsonElement json) =>
        new(
            Str(json, "id"),
            Names.Character(Str(json, "name")),
            Yes(json, "owner"),
            Yes(json, "trusted"),
            Yes(json, "dj"),
            Yes(json, "here")
        )
        {
            Vip = Yes(json, "vip"),
            StaffMuted = Yes(json, "smute"),
            StaffDeafened = Yes(json, "sdeaf"),
            MutedUntil = Milliseconds(json, "smuteUntil"),
            Twitch = Profile.IsTwitch(Str(json, "twitch")) ? Str(json, "twitch") : "",
            Look = PersonLook.Read(json),
        };

    private static string? House(GameLocation? at) => at is { House: { } house } ? $"w{at.World}.h{house}" : null;

    /// <summary>
    /// A few times a second. In a house the server is told which one, and whom the game shows there, so that it can
    /// offer the venue of that house. With the offers switched off none of it is sent, not even by staff.
    /// </summary>
    internal void Tick()
    {
        var at = owner.Where is { House: not null } place && settings.HousePrompts ? place.Room : null;
        if (at != visiting)
            (visiting, here, answered, enter, nextLook) = (at, null, null, null, 0);
        var now = Environment.TickCount64;
        if (back is { } saved && now >= saved.Until)
        {
            back = null;
            NotInChannel();
        }
        if (line.Active is not { } session)
            return;
        // the list comes as a message of its own
        if (feed.Asks(now))
            _ = Ask(session, "server-list", new { }, (_, _) => { });
        if (watched != null && now - askedAt > 2000)
            (watched, history) = (null, null);
        if (watched != null && stale && !reading && now >= nextRead) // not more often than somebody can read
        {
            (stale, reading, nextRead) = (false, true, now + 1000);
            ReadHistory(session, watched, above);
        }
        if (now < nextLook)
            return;
        nextLook = now + 1000;
        string[] near = at == null ? [] : owner.Beside(at);
        var say = at + " " + string.Concat(near);
        if (houseTold == (session, say) || (at == null && houseTold.Line != session))
            return;
        houseTold = (session, say);
        _ = session.TellAsync("house", at == null ? new { } : new { room = at, near });
    }

    /// <summary>
    /// Older settings files can hold memberships as secrets. Each is handed in, which makes us a member, and is then
    /// taken out of the file.
    /// </summary>
    internal void LineOpened()
    {
        feed.Begin(line.Active!, Environment.TickCount64);
        foreach (
            var old in settings.Communities.Where(membership => membership.ServerUrl == settings.ServerUrl).ToList()
        )
            _ = Ask(
                line.Active,
                "server-claim",
                new { serverId = old.CommunityId, membership = Protected.Read(old.Membership) },
                (_, error) =>
                {
                    if (error is not (null or "no-such-server" or "banned"))
                        return; // tried again next time
                    settings.Communities = [.. settings.Communities.Where(membership => membership != old)];
                    owner.Unsaved();
                }
            );
    }

    internal void Reset()
    {
        feed.Clear();
        (here, houseTold, visiting, answered, enter, Note, recovery) = (
            null,
            default,
            null,
            null,
            null,
            ("", ""),
            ("", "")
        );
        (deleted, bans, alarms, history, undone, watched, newRoles, back, awaitsPassword) = (
            [],
            [],
            [],
            null,
            null,
            null,
            CommunitiesStatus.None,
            null,
            null
        );
        // those about a new recovery code stay, because only this plugin knows that they were seen
        foreach (var seen in dismissed.Keys.Where(key => key.Name != "").ToArray())
            dismissed.Remove(seen);
    }
}
