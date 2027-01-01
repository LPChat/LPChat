// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

internal enum Page
{
    Nearby,
    Party,
    Venues,
    Groups,
    Calls,
    Settings,
}

/// <summary>
/// What the parts of the window have in common: where in it we are, what was just said, and what they change.
/// </summary>
internal sealed class Shared(
    VoiceSettings settings,
    VoiceController voice,
    IAudioBackend audio,
    Action<Uri> browse,
    Action save
)
{
    public VoiceSettings Settings => settings;
    public VoiceController Voice => voice;
    public IAudioBackend Audio => audio;

    /// <summary>The pictures of supporters, ready to draw.</summary>
    public Textures Textures => field ??= new(this);

    /// <summary>The custom ID to show for this person, or null for their character name.</summary>
    public CustomId? IdOf(PersonLook? look) => settings.CharacterNames ? null : look?.Id;

    /// <summary>The player wants less movement on the screen.</summary>
    public Func<bool> Still { get; init; } = () => false;

    /// <summary>
    /// Gives a picture that has passed all checks to the graphics card. Null: there is no game to draw it with.
    /// </summary>
    public Func<byte[], Task<Texture>>? MakeTexture { get; set; }

    /// <summary>
    /// The logo for the page about LPChat, bigger than the one in the title bar. Null, or an empty one: it isn't there,
    /// or not yet.
    /// </summary>
    public Func<ImTextureID>? Logo { get; set; }

    /// <summary>
    /// The player chooses a picture on their PC. Told where it is, or nothing if they change their mind.
    /// </summary>
    public Action<Action<string>> ChoosePicture { get; set; } = _ => { };

    /// <summary>The character that gets the steps that come before the proof, because it isn't on XIVAuth yet.</summary>
    public string? StepsFor { get; set; }

    public void Save() => save();

    /// <summary>LPChat's Discord, by an address of our own, so that a new invite needs no new plugin.</summary>
    public static readonly Uri Discord = new("https://lpchat.app/discord");

    /// <summary>Opens the player's own browser. Only ever on a click.</summary>
    public void Browse(Uri page) => browse(page);

    public void Set(Action change)
    {
        change();
        save();
    }

    /// <summary>For settings the core has to act on at once.</summary>
    public void Change(Action change)
    {
        change();
        save();
        voice.SettingsChanged();
    }

    public Page Page { get; private set; } = Page.Nearby;

    /// <summary>The section of the settings that is open, or "".</summary>
    public string Section { get; private set; } = "";
    public event Action? Left;

    /// <summary>What was changed on the page and isn't saved. Whatever leads elsewhere asks it first.</summary>
    public Unsaved Unsaved => unsaved ??= new(this);
    private Unsaved? unsaved;

    public void Go(Page page, string section = "")
    {
        // the page of the venues on which they are already stays as it is
        if (
            !(page == Page && page is Page.Venues or Page.Groups)
            && Unsaved.Stays($"{page} {section}", () => Go(page, section))
        )
            return;
        (Page, Section) = (page, section);
        if (page is Page.Venues or Page.Groups)
            kind = page == Page.Groups ? CommunityKind.Group : CommunityKind.Venue;
        Left?.Invoke();
    }

    private readonly string?[] opened = new string?[2]; // by kind
    private CommunityKind kind;

    /// <summary>
    /// The venue or group that is open, by its id. Each of the two pages keeps its own: this is about the one on
    /// screen, or whichever was there last.
    /// </summary>
    public string? Venue
    {
        get => opened[(int)kind];
        set => opened[(int)kind] = value;
    }

    public static Page PageOf(CommunityKind kind) => kind == CommunityKind.Group ? Page.Groups : Page.Venues;

    public static Page PageOf(CommunityView? community) => PageOf(community?.Kind ?? CommunityKind.Venue);

    /// <summary>To this venue or group, on the page of its kind.</summary>
    public void GoCommunity(string id)
    {
        var page = PageOf(Now.Communities.Find(id));
        if (!(page == Page && id == Venue) && Unsaved.Stays("to " + id, () => GoCommunity(id)))
            return;
        Go(page);
        Venue = id;
    }

    /// <summary>Where the button for the microphone goes, and the one talk key.</summary>
    public Slot To => voice.To;

    /// <summary>When the zone of Focus shows on the floor.</summary>
    public RingShow Ring { get; } = new();

    /// <summary>The invites that wait for an answer.</summary>
    public InviteBox Invites => invites ??= new(this);
    private InviteBox? invites;

    /// <summary>The invite that its page has to show now, in place of what is open there.</summary>
    public Invite? Viewing { get; set; }

    /// <summary>To what somebody reads before they join.</summary>
    public void View(Invite invite)
    {
        ShowWindow();
        if (Unsaved.Stays("invite " + invite.Id, () => View(invite)))
            return;
        Card.Close();
        Flyers.Shut();
        Go(PageOf(invite.Kind));
        (Venue, Viewing) = (null, invite);
    }

    public PersonCard Card => card ??= new(this);
    private PersonCard? card;
    public ReportForm Report => report ??= new(voice);
    private ReportForm? report;
    public VenueReport VenueReport => venueReport ??= new(this);
    private VenueReport? venueReport;

    /// <summary>The flyer that is open, and the ones we have loaded.</summary>
    public FlyerView Flyers => flyers ??= new(this);
    private FlyerView? flyers;
    public TwitchBox Twitch => twitch ??= new(this);
    private TwitchBox? twitch;
    public DeviceList Devices => devices ??= new(this);
    private DeviceList? devices;

    /// <summary>The menu beside the mouse, and what is in the different ones.</summary>
    public Menu Menu { get; } = new();
    public Menus Menus => menus ??= new(this);
    private Menus? menus;
    public Actions Actions => actions ??= new(this);
    private Actions? actions;
    public Offline Offline => offline ??= new(this);
    private Offline? offline;

    /// <summary>/lpc is ours as well. If another plugin has it, nothing we say names it.</summary>
    public bool ShortCommand { get; set; } = true;

    /// <summary>The one we name where one is enough.</summary>
    public string Command => ShortCommand ? ChatCommands.Short : ChatCommands.Long;

    /// <summary>Both, for a sentence about opening the window.</summary>
    public string Commands => ShortCommand ? $"{ChatCommands.Long} or {ChatCommands.Short}" : ChatCommands.Long;

    /// <summary>Who announces, in words.</summary>
    public Announced Announced => announced ??= new(this);
    private Announced? announced;

    /// <summary>Beside the mouse, a little away from it. From: see <see cref="Menu.From"/>.</summary>
    public void OpenMenu(Action<Menu> what, string from = "") =>
        Menu.Open(ImGui.GetMousePos() + new Vector2(Theme.Px(2)), what, from);

    /// <summary>Brings the big window to the screen, whatever is there now.</summary>
    public Action ShowWindow { get; set; } = () => { };

    /// <summary>
    /// The icon in the game's top bar: whether it is there, and turning it on and off. Null if the game has no room for
    /// one.
    /// </summary>
    public (Func<bool> On, Action<bool> Set)? TopIcon { get; set; }

    /// <summary>
    /// The worlds that the game has, and the address of the house or plot we are at, or null if we are at none. The
    /// second is only asked when the player clicks for it.
    /// </summary>
    public (Func<GameWorlds> Worlds, Func<VenueAddress?> Here) Game { get; init; } =
        (() => GameWorlds.None, () => null);

    /// <summary>
    /// The player types in the game itself right now, in the chat for example. Then no key is meant for our windows.
    /// </summary>
    public bool Chatting { get; set; }

    /// <summary>Leads to where a connection code goes in.</summary>
    public Action EnterCode { get; set; } = () => { };

    private long placed = long.MinValue / 2;

    /// <summary>
    /// The page is on the screen where the icons over heads are placed. Our own shows there meanwhile, whatever is
    /// chosen.
    /// </summary>
    public bool Placing => Environment.TickCount64 - placed < 250;

    public void Place() => placed = Environment.TickCount64;

    /// <summary>We hear nobody, because of the button or the command.</summary>
    public bool Deaf => settings.Deafened || settings.Panic;

    public (float Volume, bool Muted) Of(string player) =>
        (settings.People.TryGetValue(player, out var p) ? p.Volume : 1, voice.IsMuted(player));

    public void Mute(string player, bool on)
    {
        voice.SetPerson(player, Of(player).Volume, on);
        save();
    }

    public void SetFavorite(string player, bool on)
    {
        voice.SetFavorite(player, on);
        save();
    }

    // ---- a line above the voice bar that goes away by itself ----

    public (string Text, bool Bad, long At) Said { get; private set; } = ("", false, 0);

    public void Say(string text, bool bad = false) => Said = (text, bad, Environment.TickCount64);

    public void Quiet() => Said = ("", false, 0);

    // ---- a call that comes in: a click in the first half second was meant for something else ----

    private readonly Dictionary<string, (Glance Glance, int Frame)> glances = [];

    /// <summary>Somebody rings.</summary>
    public CallView? Incoming { get; private set; }

    /// <summary>
    /// Somebody rings without a sound: only their row in the contacts, the small bar, and a mark on the word Calls show
    /// it.
    /// </summary>
    public bool Quietly { get; private set; }

    /// <summary>Takes in the voice status. Once for each frame, before anything is drawn.</summary>
    public void Update(VoiceStatus status)
    {
        Now = status;
        (Incoming, Quietly) = (
            status.Calls.Current is { Phase: CallPhase.Ringing } call ? call : null,
            status.Calls.Quietly != null
        );
        static int Help(IEnumerable<CommunityView> all) => all.Sum(v => v.Help.Count(h => h.Staff == ""));
        var groups = status.Communities.List.Where(v => v.IsGroup);
        var toGroups = status.Invites.Waiting.Count(i => i.Kind == CommunityKind.Group);
        Waits = new(
            status.Calls.NewMissed,
            status.Calls.Asked.Count,
            status.Communities.NewRoles.Count,
            Help(status.Communities.List),
            status.Invites.Waiting.Count,
            groups.Count(v => status.Communities.NewRoles.ContainsKey(v.Id)) + Help(groups) + toGroups
        );
        ReadOnlySpan<VoiceState> states =
        [
            status.Nearby.State,
            status.Channel.State,
            status.Party.State,
            status.Call.State,
            status.Calls.Line,
        ];
        if (states.Contains(VoiceState.Connected))
            lostAt = null;
        else if (states.ContainsAny(VoiceState.Connecting, VoiceState.Retrying, VoiceState.Held))
            lostAt ??= Environment.TickCount64;
        else if (!states.Contains(VoiceState.WaitingForMap))
            lostAt = null; // nothing needs a connection
        for (var place = Slot.Nearby; place <= Slot.Call; place++)
        {
            ref var since = ref disconnectedSince[(int)place];
            if (states[(int)place] is VoiceState.Connecting or VoiceState.Retrying)
                since ??= Environment.TickCount64;
            else if (states[(int)place] != VoiceState.WaitingForMap)
                since = null; // in it, not in it, or it rests
        }
        var channelId = (status.Channel.Where as Destination.Channel)?.ChannelId;
        if (channelId != null)
            putOut = "";
        else if (inside is var (_, channel, community))
            putOut = Texts.Out(channel, community, status.Channel);
        if (channelId != inside?.Id)
            inside = null;
        if (channelId != null && status.Channel.State == VoiceState.Connected)
            inside = (channelId, Channel(status), Dock.Venue(status)?.Name ?? inside?.Community ?? "");
    }

    public VoiceStatus Now { get; private set; } = voice.Status();

    private (string Id, string Channel, string Community)? inside; // the channel we are in, once it has let us in
    private string putOut = "";

    /// <summary>
    /// Why we aren't in the channel any more, if we didn't leave it ourselves. Given once, and "" from then on. It
    /// waits here until somebody asks, because the window can be closed when it happens.
    /// </summary>
    public string TakePutOut()
    {
        var why = putOut;
        putOut = "";
        return why;
    }

    // ---- connected or not ----

    internal static int LostMs = 5000;
    private long? lostAt;
    private readonly long?[] disconnectedSince = new long?[4]; // since when each place has had no connection

    private static bool TooLong(long? since) => since is { } at && Environment.TickCount64 - at >= LostMs;

    /// <summary>
    /// We want to be connected, and for a while we haven't been anywhere. A short break isn't worth a word.
    /// </summary>
    public bool Lost => TooLong(lostAt);

    /// <summary>The same for this one place, while others go on. Nearby voice that is paused isn't lost.</summary>
    public bool LostIn(Slot place) => !Lost && TooLong(disconnectedSince[(int)place]);

    /// <summary>Which places have no connection while others go on, in words.</summary>
    public IEnumerable<(Slot Place, string Text)> Breaks()
    {
        for (var place = Slot.Nearby; place <= Slot.Call; place++)
            if (LostIn(place))
                yield return (
                    place,
                    Texts.Lost(
                        place switch
                        {
                            Slot.Channel => Channel(Now),
                            Slot.Party => "party voice",
                            Slot.Call => "your call",
                            _ => "nearby voice",
                        },
                        Now[place].Error
                    )
                );
    }

    /// <summary>
    /// What we are to our contacts right now. Without a connection it never says "Offline": that is what the player
    /// chooses, and then nothing is on the screen.
    /// </summary>
    public (string Name, Vector4 Color) Standing(VoiceStatus status) =>
        Lost ? ("Connecting...", Theme.Away)
        : settings.DoNotDisturb ? ("Do not disturb", Theme.Busy)
        : status.Calls.Line switch
        {
            VoiceState.Connected => ("Online", Theme.Live),
            VoiceState.Connecting or VoiceState.Retrying => ("Connecting...", Theme.Away),
            _ when Offline.JustBack => ("Connecting...", Theme.Away),
            _ => ("Not connected", Theme.Away), // nothing needs one
        };

    // ---- what waits for the player ----

    /// <summary>What the red numbers count: only what waits for the player.</summary>
    public Waiting Waits { get; private set; }

    /// <summary>What the number is made of, and on which page it can be looked at.</summary>
    public IEnumerable<(string Id, string Text, Icon Icon, Page On, Action Open)> News()
    {
        if (Waits.Missed > 0)
            yield return ("missed", Texts.Many(Waits.Missed, "missed call"), Icon.Phone, Page.Calls, () =>
                Go(Page.Calls)
            );
        if (Waits.Asked > 0)
            yield return ("asked", Texts.Many(Waits.Asked, "contact request"), Icon.PersonPlus, Page.Calls, () =>
                Go(Page.Calls)
            );
        if (Waits.Venues + Waits.Groups == 0)
            yield break;
        foreach (var page in (Page[])[Page.Venues, Page.Groups])
            if (Now.Invites.Waiting.Count(i => PageOf(i.Kind) == page) is var count and > 0)
                yield return ("invites " + page, Texts.Many(count, "invite"), Icon.Enter, page, () => OpenList(page));
        foreach (var community in Now.Communities.List)
            if (Texts.NeedStaff(community) is { Length: > 0 } text)
                yield return ("help " + community.Id, text, Icon.KeyPlus, PageOf(community), () =>
                    GoCommunity(community.Id)
                );
        foreach (var community in Now.Communities.List)
            if (Now.Communities.NewRoles.TryGetValue(community.Id, out var role))
                yield return (
                    "role " + community.Id,
                    Texts.NewRoleAt(role, community.Name),
                    Icon.Key,
                    PageOf(community),
                    () => OpenList(PageOf(community))
                );
    }

    /// <summary>The list of venues or groups, because it says what is new.</summary>
    private void OpenList(Page page)
    {
        if (Unsaved.Stays("list", () => OpenList(page)))
            return;
        Go(page);
        Venue = null;
    }

    public string NewsText => string.Join("\n", News().Select(n => n.Text));

    public void OpenNews()
    {
        if (Now.Communities.List.FirstOrDefault(v => Texts.NeedStaff(v) != "") is { } venue)
            GoCommunity(venue.Id);
        else if (Waits.Calls > 0)
            Go(Page.Calls);
        else if (Now.Invites.Waiting is [var invite, ..])
            OpenList(PageOf(invite.Kind));
        else if (Now.Communities.List.FirstOrDefault(v => Now.Communities.NewRoles.ContainsKey(v.Id)) is { } changed)
            OpenList(PageOf(changed));
    }

    /// <summary>How the icon in the top bar looks, and what it says when the mouse is on it.</summary>
    public (PearlLook Look, string Says) Pearl()
    {
        if (Offline.Is)
            return (PearlLook.Offline, Offline.Tip);
        var status = Now;
        var ring = Quietly ? null : Incoming;
        var micOn =
            status.Nearby.MicOn
            || status.Channel.MicOn
            || status.Party.MicOn
            || status.Call.MicOn
            || status.Stage is { Announcing: true };
        var (look, words) =
            ring != null ? (PearlLook.Calling, $"{Who.Name(ring.Name)} is calling")
            : Deaf ? (PearlLook.Deaf, "You are deafened")
            : micOn ? (PearlLook.On, "Your mic is on")
            : (PearlLook.Off, "Your mic is off");
        return (
            look,
            string.Join(
                "\n",
                [
                    Lost ? "Not connected" : words,
                    .. Breaks().Select(b => b.Text),
                    .. News().Select(n => n.Text),
                    "Click: small window. Right-click: menu.",
                ]
            )
        );
    }

    /// <summary>What stands on it: that something has no connection, or how much waits.</summary>
    public string Mark =>
        Lost || Breaks().Any() ? "!"
        : Waits.All is var n and > 0 ? Theme.UpTo9(n)
        : "";

    /// <summary>
    /// How far that icon is turned, in radians, and pushed to the side while somebody calls: it shakes for 0.6 seconds
    /// and rests for 0.9.
    /// </summary>
    public (float Turn, float Aside) Buzz()
    {
        if (Incoming == null || Quietly || Still())
            return default;
        var phase = (Environment.TickCount64 - Incoming.Since) % 1500 / 600f;
        if (phase is < 0 or >= 1)
            return default;
        var swing = MathF.Sin(phase * 0.6f * 8 * MathF.Tau) * (1 - phase);
        return (swing * 11 * MathF.PI / 180, swing);
    }

    // ---- where we can talk to ----

    /// <summary>The name of the channel we are in, without that of its venue or group.</summary>
    public static string Channel(VoiceStatus status) =>
        status.Channel.Label is var label && label.LastIndexOf(" / ", StringComparison.Ordinal) is var slash and > 0
            ? label[(slash + 3)..]
            : label;

    /// <summary>As we see somebody in all the places where we both are, or null if there is none.</summary>
    public static PeerView? Find(VoiceStatus status, string player)
    {
        PeerView? merged = null;
        for (var place = Slot.Nearby; place <= Slot.Call; place++)
            if (In(status[place].Peers, player) is { } p)
                merged = Both(p, merged);
        return merged;
    }

    /// <summary>As we see them in one place. If two people there have the same name, it is the first of them.</summary>
    public static PeerView? In(IReadOnlyList<PeerView> peers, string player)
    {
        foreach (var p in peers)
            if (p.Name == player)
                return p;
        return null;
    }

    /// <summary>
    /// The same person in two places as one: in reach if they are in one of them, talking if they talk where they are
    /// in reach, and as loud as where we hear them best. Dead only if they are in both, because a call goes on.
    /// </summary>
    public static PeerView Both(PeerView a, PeerView? b) =>
        b == null
            ? a
            : a with
            {
                Speaking = (a.Speaking && a.InRange) || (b.Speaking && b.InRange),
                InRange = a.InRange || b.InRange,
                Hearing = MathF.Max(a.Hearing, b.Hearing),
                Deafened = a.Deafened || b.Deafened,
                Dead = a.Dead && b.Dead,
                StaffMuted = a.StaffMuted || b.StaffMuted,
                StaffDeafened = a.StaffDeafened || b.StaffDeafened,
            };

    /// <summary>The places that hear us or could. There is always at least one.</summary>
    public List<(Slot Slot, string Name)> Places(VoiceStatus status)
    {
        List<(Slot, string)> places = [];
        foreach (var place in status.Choices)
            places.Add(
                (
                    place,
                    place switch
                    {
                        Slot.Channel => Channel(status),
                        Slot.Party => "Party",
                        Slot.Call => status.Calls.Current?.Phase != CallPhase.On ? "Calling..."
                        : voice.Calls.Seconds is { } seconds ? $"Call {Calls.Time(seconds)}"
                        : "Call",
                        _ => "Nearby",
                    }
                )
            );
        return places;
    }

    /// <summary>
    /// Whether Answer or View has been there long enough to be meant: for this one, in this place, and without a break.
    /// Something new above it, or the wheel, can push it under the mouse.
    /// </summary>
    public bool Seen(string place, object what, Vector2 at)
    {
        var frame = ImGui.GetFrameCount();
        var (glance, lastFrame) = glances.GetValueOrDefault(place, (new(), 0));
        if (frame - lastFrame > 1)
            glance.Seen(null); // it was gone in between
        glances[place] = (glance, frame);
        return glance.Seen((what, at));
    }

    /// <summary>It moves a little and rests, so that it is seen from the corner of the eye.</summary>
    public float Shake()
    {
        var phase = Environment.TickCount64 % 1800 / 1800f;
        return phase < 0.18f && !Still() ? MathF.Round(Theme.Px(3) * MathF.Sin(phase / 0.06f * MathF.Tau)) : 0;
    }
}

/// <summary>
/// Missed: calls the player hasn't seen yet. Asked: people who want to be a contact. Roles: venues and groups in which
/// they have become something. Help: people who wait for staff. Invites: to a venue or group. Groups: how much of Roles,
/// Help and Invites is about groups.
/// </summary>
internal readonly record struct Waiting(int Missed, int Asked, int Roles, int Help, int Invites, int Groups)
{
    public int Calls => Missed + Asked;
    public int Venues => Roles + Help + Invites - Groups;
    public int All => Calls + Roles + Help + Invites;
}

/// <summary>
/// "First Last@World" in its parts. In a list the world is only written out if somebody else there has the same
/// name.
/// </summary>
internal static class Who
{
    private static readonly Dictionary<string, (string Name, string World)> known = [];

    private static (string Name, string World) Parts(string full)
    {
        if (known.TryGetValue(full, out var parts))
            return parts;
        if (known.Count > 4000)
            known.Clear();
        var at = full.LastIndexOf('@');
        return known[full] = at <= 0 ? (full, "") : (full[..at], full[(at + 1)..]);
    }

    public static string Name(string full) => Parts(full).Name;

    public static string World(string full) => Parts(full).World;

    /// <summary>For anything that depends on who exactly it is.</summary>
    public static string Full(string full) =>
        Parts(full) is var (name, world) && world != "" ? $"{name} @ {world}" : full;

    private static readonly HashSet<string> seen = [];
    private static readonly HashSet<string> twins = [];

    /// <summary>The names that more than one person in this list has.</summary>
    public static IReadOnlySet<string> Twins(IEnumerable<string> list)
    {
        seen.Clear();
        twins.Clear();
        foreach (var full in list)
            if (!seen.Add(Name(full)))
                twins.Add(Name(full));
        return twins;
    }

    public static string In(IReadOnlySet<string> twins, string full) =>
        twins.Count > 0 && twins.Contains(Name(full)) ? Full(full) : Name(full);
}

/// <summary>
/// Microphones and speakers to choose from. Windows is asked once, and again when the player wants it.
/// </summary>
internal sealed class DeviceList(Shared shared)
{
    private IReadOnlyList<string>? inputs;
    private IReadOnlyList<string>? outputs;

    public void Refresh() => inputs = outputs = null;

    private const string Usual = "Windows default";

    /// <summary>Names: to choose from. Now: the one that is chosen, which may be unplugged.</summary>
    public (IReadOnlyList<string> Names, string Now) All(bool input)
    {
        var names = input ? inputs ??= shared.Audio.InputDevices() : outputs ??= shared.Audio.OutputDevices();
        return (
            [.. names.Distinct().Prepend(Usual)],
            (input ? shared.Settings.InputDevice : shared.Settings.OutputDevice) ?? Usual
        );
    }

    public void Choose(bool input, string name)
    {
        var (settings, device) = (shared.Settings, name == Usual ? null : name);
        shared.Change(() => _ = input ? settings.InputDevice = device : settings.OutputDevice = device);
    }

    public void Line(string title, bool input)
    {
        var (options, now) = All(input);
        if (Theme.PickLine(input ? "microphone" : "speakers", title, options, now) is >= 0 and var i)
            Choose(input, options[i]);
    }
}

/// <summary>Reporting somebody: why, in the player's own words, and who gets it. Open in one place at a time.</summary>
internal sealed class ReportForm(VoiceController voice)
{
    private static readonly (ReportReason Reason, string Label)[] reasons =
    [
        (ReportReason.Insults, "Harassment"),
        (ReportReason.Minor, "Sexual content involving a minor"),
        (ReportReason.Under18, "Under 18"),
        (ReportReason.Noise, "Loud noise or spam"),
        (ReportReason.Sexual, "Sexual remarks"),
        (ReportReason.Hate, "Hate speech"),
        (ReportReason.Ads, "Advertising or a scam"),
        (ReportReason.Posing, "Pretending to be someone"),
        (ReportReason.Other, "Something else"),
        (ReportReason.Picture, "Bad picture or banner"),
    ];

    private const string None = "Choose a reason";
    private string place = "";
    private string words = "";
    private ReportReason? reason;

    public bool In(string where) => place == where;

    public void Open(string where) => Set(where);

    public void Close(string where)
    {
        if (place == where)
            Set("");
    }

    private void Set(string where)
    {
        if (place == where)
            return;
        (place, reason, words) = (where, null, "");
        voice.Reports.Write(where != "");
    }

    public void Draw(string player)
    {
        var report = voice.Reports.Status();
        Theme.BoxHead($"Report {Who.Name(player)}");
        if (report.Sent)
        {
            Theme.Hint("Sent. They aren't told. Block them if you don't want to meet them again.", Theme.Live);
            Theme.Gap(10);
            if (Theme.Button("report-back", "Done"))
                Set("");
            return;
        }
        Theme.Hint("Goes to LPChat staff. No sound is recorded.");
        Theme.Gap(4);
        Theme.Hint(
            $"Staff get your name, theirs, what you choose and write here, and who was near you recently. {Who.Name(player)} isn't told."
        );
        Theme.Gap(10);
        if (
            Theme.Pick(
                "report-reason",
                [.. reasons.Select(r => r.Label)],
                reason is { } now ? reasons.First(r => r.Reason == now).Label : None,
                Theme.Room
            )
                is >= 0
                    and var i
            && !report.Sending
        )
            reason = reasons[i].Reason;
        Theme.Gap(8);
        Theme.Input("report-words", "What happened? (optional)", ref words, 300, Theme.Room);
        if (report.Error != null)
        {
            Theme.Gap(4);
            Theme.Hint(Texts.Explain(report.Error), Theme.Gold);
        }
        Theme.Gap(10);
        if (
            Theme.Button(
                "send-report",
                report.Sending ? "Sending..." : "Send report",
                Kind.Go,
                enabled: reason != null && !report.Sending && report.Line == VoiceState.Connected,
                tip: reason == null ? "Choose a reason first." : ""
            )
        )
            voice.Reports.Send(player, reason!.Value, words);
        Theme.Beside(Theme.ButtonWide("Cancel"));
        if (Theme.Button("report-back", "Cancel"))
            Set("");
    }
}
