// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>See <see cref="VoiceController.MicAt"/>.</summary>
public enum MicThere
{
    Elsewhere,
    AsSet,
    OnAgain,
}

/// <summary>
/// Hearing: how loud this person is for you right now, 1 = as they are. Blocked people stay listed so they can be
/// recognised. Deafened: they hear nobody at the moment. Dead: quiet here because of goofy mode.
/// </summary>
public sealed record PeerView(
    string Name,
    bool Speaking,
    bool InRange,
    float? Distance,
    long Frames,
    float Hearing,
    bool Blocked,
    bool InParty,
    Relation Relation,
    bool Deafened = false,
    bool Dead = false
)
{
    /// <summary>In a channel: staff have muted or deafened them there.</summary>
    public bool StaffMuted { get; init; }
    public bool StaffDeafened { get; init; }

    /// <summary>What they show in place of their name, or null.</summary>
    public PersonLook? Look { get; init; }
}

/// <summary>
/// One place as the window shows it. Audience: how many hear us. Deafened: how many would, if they weren't. MicOn: this
/// is where the microphone goes right now. Line: our voice link to the server; without it nothing is heard or sent
/// here.
/// </summary>
public sealed record RoomStatus(
    VoiceState State,
    Destination? Where,
    string Label,
    bool MicOn,
    int Audience,
    IReadOnlyList<PeerView> Peers,
    string? Error,
    VoiceLine Line,
    TrafficStatus Traffic,
    int Deafened = 0
)
{
    /// <summary>What belongs to the error, like the name of the venue that closed.</summary>
    public string About { get; init; } = "";
}

/// <summary>Size: everybody in it, with us.</summary>
public sealed record PartyStatus(bool InParty, bool EchoTest, int Size = 0)
{
    /// <summary>There are friends in the party and new people from the duty finder, so there are two voices.</summary>
    public bool Mixed { get; init; }

    /// <summary>We are in the voice of the whole party, or on the way there, and not in that of the friends.</summary>
    public bool InNew { get; init; }
}

/// <summary>
/// Needed: the player has to prove the character first. Open: where they do it, while we wait. Error: how the last try
/// ended. About: whom it was about.
/// </summary>
public sealed record ProofStatus(bool Needed, bool Busy, Proof? Open, string? Error, string About);

/// <summary>
/// Staff have moved us to this channel, and we are in it now. "": its name isn't known. MicOff: our microphone was on
/// before, and isn't here. Number: another one each time.
/// </summary>
public sealed record MovedHere(string Channel, bool MicOff, int Number);

/// <summary>
/// Why nothing is connected and every microphone is off. That stays so until the player has decided, or, with
/// "closed-now", "version-blocked" and "banned-here", until we are let in again, or, with "server-changed", until the
/// right server answers. About: what they say, or the key a server showed instead of its own. For "banned-here" and
/// "warned" see <see cref="Verdict"/>. CanReplaceKey: proving the character again would shut out whoever else has its
/// key.
/// </summary>
public sealed record HoldStatus(string Code, string About, bool CanReplaceKey);

/// <summary>
/// What whoever runs the server decided about us, in one text. A ban: when it ends (null: it doesn't), and for what. A
/// warning: which one it is, and for what.
/// </summary>
public sealed record Verdict(DateTimeOffset? Until, string Id, string Reason)
{
    public static Verdict Of(string about)
    {
        var parts = about.Split(' ', 2);
        return new(
            long.TryParse(parts[0], out var ms) && ms is > 0 and < 4_000_000_000_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : null,
            Names.Token(parts[0]),
            parts.Length > 1 ? parts[1] : ""
        );
    }

    /// <summary>ms until we ask again. The clock of this PC can be wrong: then it is once a minute.</summary>
    internal double AskAgainMs =>
        Until is { } until && (until - DateTimeOffset.UtcNow).TotalMilliseconds is < 600_000 and var left
            ? left > 0
                ? left + 1000
                : 60_000
            : 600_000;
}

public sealed record VoiceStatus(
    RoomStatus Nearby,
    RoomStatus Channel,
    RoomStatus Party,
    RoomStatus Call,
    PartyStatus PartyInfo,
    CallsStatus Calls,
    CommunitiesStatus Communities,
    StageStatus? Stage,
    Slot? Talk,
    bool Transmitting,
    string WhyNotTransmitting,
    string? MicError,
    float MicLevel,
    bool MicOpen,
    bool MicTest,
    ProofStatus Proof,
    bool NamesUnchecked,
    HoldStatus? Hold
)
{
    public RoomStatus this[Slot slot] =>
        slot switch
        {
            Slot.Channel => Channel,
            Slot.Party => Party,
            Slot.Call => Call,
            _ => Nearby,
        };

    /// <summary>
    /// What "Talk to" can point at now, always in the same order and at least one. Nearby is only among them while we
    /// are there, or if there is nothing else.
    /// </summary>
    public IReadOnlyList<Slot> Choices { get; init; } = [Slot.Nearby];

    /// <summary>
    /// Nearby voice rests where we are, whether we are in it or not. After that it goes on by itself.
    /// </summary>
    public NearbyPause Pause { get; init; }

    /// <summary>
    /// We are in a match against other players. Nothing on the screen says then who anybody outside our party is, or
    /// where they stand.
    /// </summary>
    public bool InMatch => Pause == NearbyPause.PvP;

    /// <summary>
    /// We speak into a microphone that is on, whether or not anybody is near enough to hear it.
    /// <see cref="Transmitting"/> is only true when somebody is.
    /// </summary>
    public bool Speaking { get; init; }

    /// <summary>Where "Talk to" points, and with it the button for the microphone and the one talk key.</summary>
    public Slot To { get; init; }

    /// <summary>"Talk to" has just moved, and not because the player chose it. Never with separate keys.</summary>
    public bool Moved { get; init; }

    /// <summary>
    /// The microphone was on when we were deafened, and isn't now that we hear again, because we changed places
    /// meanwhile.
    /// </summary>
    public bool StillOff { get; init; }

    /// <summary>
    /// While we are deafened, or staff have muted or deafened us: where the microphone is on again as soon as we or
    /// they take that back. After a mute that runs out by itself it is off.
    /// </summary>
    public Slot? Waits { get; init; }

    /// <summary>
    /// Staff have muted us in the channel we are in: nobody hears us there, whatever the microphone does. Nearby, party
    /// and calls go on.
    /// </summary>
    public bool StaffMuted { get; init; }

    /// <summary>
    /// When that ends, on the server's clock, see <see cref="VoiceController.Until"/>. 0: until staff take it back.
    /// </summary>
    public long MutedUntil { get; init; }

    /// <summary>
    /// For a few seconds after such a mute has run out by itself, and we can talk in this channel again: another number
    /// each time. The microphone is off then. 0: at any other time.
    /// </summary>
    public int MuteOver { get; init; }

    /// <summary>To venues and groups.</summary>
    public InvitesStatus Invites { get; init; } = InvitesStatus.None;

    /// <summary>LPChat is offline, see <see cref="VoiceSettings.Offline"/>.</summary>
    public bool Offline { get; init; }

    /// <summary>Staff have deafened us in the channel we are in: we hear nothing there, and nobody hears us.</summary>
    public bool StaffDeafened { get; init; }

    /// <summary>What is wrong with the speakers, or that they aren't the ones the player chose.</summary>
    public string? SpeakerError { get; init; }

    /// <summary>For a few seconds after staff have moved us.</summary>
    public MovedHere? ByStaff { get; init; }
}
