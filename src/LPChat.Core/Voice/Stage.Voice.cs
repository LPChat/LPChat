// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>Whom the megaphone is for, as the player has chosen it.</summary>
public enum AnnounceAim
{
    /// <summary>Everybody who is there, in every channel.</summary>
    Venue,
    Channel,

    /// <summary>The channel that was chosen is gone, or closed to us. Nothing is chosen now.</summary>
    Gone,

    /// <summary>A channel is chosen, and this server only knows announcements for all of them.</summary>
    TooOld,
}

/// <summary>
/// Announcing: the channel's microphone, heard in every channel of the venue by whoever is there, or only in the one
/// that was chosen, with everyone else lowered for as long as it is on.
/// </summary>
public sealed partial class Stage
{
    // Of the announcement that is on: the channel it is for, or null for the whole venue. Marked: the server can tell
    // its words from others, and it has to agree before the first one goes out.
    private string? aim;
    private bool marked;

    // The megaphone is held for one channel, or for one that can't be. What is said until it is let go is for nobody
    // else, whatever becomes of the announcement.
    private bool heldForOne;

    /// <summary>
    /// The megaphone is held for one channel, and nothing of it is announced (under the lock): it isn't possible, or it
    /// was ended. Then nobody gets what is said meanwhile, wherever a microphone is on.
    /// </summary>
    internal bool ForNobody => heldForOne && !announcing;

    /// <summary>
    /// For as long as the megaphone or its key is held, in every mode. Then the microphone goes back to what it was
    /// before. Whatever turns it off meanwhile also ends the announcement.
    /// </summary>
    public void Announce(bool on) => Announce(on, stillDown: false);

    /// <summary>
    /// `stillDown`: it doesn't count any more, but the player hasn't let go. That is said once more when they do.
    /// </summary>
    internal void Announce(bool on, bool stillDown)
    {
        lock (sync)
        {
            var was = ForNobody;
            if (on)
                Pressed();
            else
                LetGo(stillDown);
            if (ForNobody != was)
                owner.OthersHear();
        }
    }

    private void LetGo(bool stillDown)
    {
        heldForOne &= stillDown;
        if (announcing)
            owner.AfterAnnouncing(micBefore);
        if (note == refusedNote)
            note = ""; // that press is over, and the next one says it again
        refusedNote = "";
    }

    private void Pressed()
    {
        var (chosen, to) = owner.Communities.Current is { } here ? Aim(here) : default;
        heldForOne = RoleMayAnnounce && chosen != AnnounceAim.Venue;
        if (announcing && chosen is AnnounceAim.Venue or AnnounceAim.Channel && to?.Id == aim)
        {
            owner.OpenChannelMic(); // pressed again before the release delay was over
            return;
        }
        var talkingTo = announcing ? micBefore : owner.TalkingTo;
        if (announcing)
            owner.CloseChannelMic(atOnce: true); // that one was for others
        if (owner.QuietByStaff) // the microphone must not be on until a refusal comes back
        {
            if (MayAnnounce)
                note = refusedNote = "quiet-here";
            return;
        }
        // The key works everywhere, so whoever may not announce here must not open the microphone with it, not even
        // for a moment.
        if (!MayAnnounce || channel.Active is not { } session)
            return;
        // It is never for more people than were chosen.
        if (chosen is AnnounceAim.Gone or AnnounceAim.TooOld)
        {
            note = refusedNote = chosen == AnnounceAim.Gone ? NothingChosen : "announcer-all-only";
            return;
        }
        // Nor whoever can't right now: it would be ordinary talk for the people around them. The button says why,
        // and for the key it is a note.
        if (stage.Announcer is { } other && other != session.Id)
        {
            note = refusedNote = "announcer-busy";
            return;
        }
        if (settings.Deafened || settings.Panic)
        {
            note = refusedNote = "announcer-deafened";
            return;
        }
        if (!owner.OpenChannelMic())
            return;
        (announcing, announceSeen, announceAgreed, note, micBefore) = (true, false, false, "", talkingTo);
        (aim, marked) = (to?.Id, session.Features >= ServerFeatures.AnnounceToChannel);
        if (marked)
            owner.OthersHear(); // what was said before the press isn't part of it
        var press = ++announceCount;
        _ = Ask(session, "announce", Announcement(session), (_, error) =>
        {
            if (!announcing || press != announceCount || channel.Active != session)
                return;
            announceAgreed = error == null;
            if (announceAgreed && (!announceSeen || IsOurs(stage)))
                return;
            if (error == "no-such-channel" && owner.Communities.Current is { } community)
            {
                Choose(community, "");
                error = NothingChosen;
            }
            note = error ?? "announcer-stopped"; // agreed and over before the answer was read
            EndAnnouncement(back: true);
        });
    }

    /// <summary>
    /// What the server is asked. `said`: the number of our last word before this. What it can't do isn't asked, see
    /// <see cref="ServerFeatures"/>.
    /// </summary>
    private Dictionary<string, object?> Announcement(VoiceSession session)
    {
        Dictionary<string, object?> all = new()
        {
            ["on"] = true,
            ["duck"] = settings.LowerTo,
            ["place"] = AnnouncedFrom(),
        };
        if (marked)
            all["said"] = session.LastWord;
        if (aim != null)
            all["to"] = aim;
        return all;
    }

    /// <summary>The server names us, and those whom our announcement is for.</summary>
    private bool IsOurs(StageState current) =>
        current.Announcer != null && current.Announcer == channel.Active?.Id && (!marked || current.AnnouncedTo == aim);

    /// <summary>
    /// What we announce may leave this PC (under the lock). A server that can tell those words from others has to agree
    /// first, and to have said for whom they are: nobody else may hear the first of them.
    /// </summary>
    internal bool GoesOut => !marked || (announceAgreed && IsOurs(stage));

    /// <summary>Its words are marked as part of it (under the lock).</summary>
    internal bool Marked => marked;

    // ---- whom it is for ----

    private const string NothingChosen = "announcer-nowhere";

    /// <summary>Whom our next announcement in this venue is for, and the channel if it is for one.</summary>
    public (AnnounceAim Aim, ChannelView? Channel) Aim(CommunityView community)
    {
        if (!settings.AnnounceTo.TryGetValue(community.Id, out var id))
            return (AnnounceAim.Venue, null);
        if (id == "" || Aims(community).FirstOrDefault(c => c.Id == id) is not { } to)
            return (AnnounceAim.Gone, null);
        return (
            channel.Active is { Features: < ServerFeatures.AnnounceToChannel }
                ? AnnounceAim.TooOld
                : AnnounceAim.Channel,
            to
        );
    }

    /// <summary>The channels it can be for: whichever we could walk into, and the one we are in.</summary>
    public IEnumerable<ChannelView> Aims(CommunityView community)
    {
        var here = channel.Wanted is Destination.Channel at && at.CommunityId == community.Id ? at.ChannelId : null;
        return community.Channels.Where(c => c.CanEnter || c.Id == here);
    }

    /// <summary>
    /// The player chooses whom the megaphone is for, from the next press on. Null: the whole venue.
    /// </summary>
    public void AimAt(CommunityView community, ChannelView? to)
    {
        lock (sync)
        {
            Choose(community, to?.Id);
            if (note is NothingChosen or "announcer-all-only")
                note = "";
        }
    }

    /// <summary>A new list each time, because the windows look at it meanwhile.</summary>
    private void Choose(CommunityView community, string? id)
    {
        var all = settings.AnnounceTo.Where(choice => choice.Key != community.Id);
        settings.AnnounceTo = new(id == null ? all : all.Append(new(community.Id, id)));
        owner.Unsaved();
    }

    /// <summary>
    /// The channel that was chosen may be gone or closed to us now (under the lock). Then nothing is chosen, and the
    /// player is told: it never becomes the whole venue by itself. While the venue is closed for the night, a channel
    /// that is still there stays chosen.
    /// </summary>
    internal void SeeAim()
    {
        if (
            !MayAnnounce
            || owner.Communities.Current is not { } community
            || Aim(community).Aim != AnnounceAim.Gone
            || settings.AnnounceTo[community.Id] is not { Length: > 0 } id
            || (community.Closed && community.Channels.Any(c => c.Id == id))
        )
            return;
        Choose(community, "");
        if (aim == id)
            EndAnnouncement(back: true);
        note = NothingChosen;
    }

    /// <summary>The name of a channel here, or "" if it is none that we know of.</summary>
    private string ChannelName(string? id) =>
        id == null ? "" : owner.Communities.Current?.Channels.FirstOrDefault(c => c.Id == id)?.Name ?? "";

    /// <summary>The people in our own channel hear it as well.</summary>
    private bool IsForThoseHere => aim == null || (channel.Wanted as Destination.Channel)?.ChannelId == aim;

    // why the press that is still held was refused here; what the server said about one stays
    private string refusedNote = "";
    private bool MayAnnounce => channel.Active != null && RoleMayAnnounce;

    /// <summary>The owner, staff and DJs of a venue. In a group nobody announces.</summary>
    private bool RoleMayAnnounce => owner.Communities.Current is { Me.MayAnnounce: true, IsGroup: false };

    /// <summary>
    /// Where we are, scrambled, for a venue without a linked house: only whoever is in the same area hears us then.
    /// Null: the venue has a house, the place isn't known, or it is a match. Going somewhere else ends the
    /// announcement, so it is only said once.
    /// </summary>
    private string? AnnouncedFrom() =>
        owner.Communities.Current is { House: null } community && owner.ToldWhere is { } here
            ? Names.Place(community.Id, here.Room)
            : null;

    /// <summary>May: we have the right to where we are now, or are about to be. On: we do.</summary>
    internal (bool May, bool On) CanAnnounce()
    {
        lock (sync)
            return (RoleMayAnnounce, announcing);
    }

    /// <summary>Under the lock.</summary>
    internal bool Announcing => announcing;

    /// <summary>Where the microphone was when the announcement began (under the lock).</summary>
    internal Slot? Before => micBefore;

    /// <summary>
    /// The player chose another place meanwhile (under the lock). If their microphone was on before, that is where it
    /// is after this. Null: nowhere, because other people would hear it.
    /// </summary>
    internal void GoOnIn(Slot? to)
    {
        if (micBefore != null)
            micBefore = to;
    }

    /// <summary>
    /// The microphone that was on before went off meanwhile (under the lock). The announcement goes on, and nothing is
    /// on after it.
    /// </summary>
    internal void NothingAfter() => micBefore = null;

    /// <summary>
    /// Ends it, and not because the megaphone was let go (under the lock). `back`: a microphone that was on in this
    /// channel before stays on. One that was on elsewhere goes off: the player is still talking to the venue, and
    /// nobody nearby, in the party or in a call may hear the rest of that. Nor may this channel, if it was for another
    /// one: then there is no release delay, see also <see cref="ForNobody"/>. Without `back` it goes off in any case.
    /// </summary>
    internal void EndAnnouncement(bool back = false)
    {
        if (!announcing)
            return;
        if (back)
            owner.AfterAnnouncing(micBefore == Slot.Channel ? micBefore : null, atOnce: !IsForThoseHere);
        else
            owner.CloseChannelMic(atOnce: !IsForThoseHere);
        EndAnnouncing();
    }

    /// <summary>
    /// Our roles have changed (under the lock). Whoever may not announce any more doesn't go on for as long as they
    /// hold the key.
    /// </summary>
    internal void RolesAre()
    {
        if (!announcing || RoleMayAnnounce)
            return;
        note = "announcer-stopped";
        EndAnnouncement(back: true);
    }

    /// <summary>
    /// Staff have muted or deafened us here, or that is over (under the lock). Announcing and our music end, and
    /// neither begins again by itself.
    /// </summary>
    internal void Quieted(bool on)
    {
        if (!on && note == "quiet-here")
            note = "";
        if (!on)
            return;
        if (announcing)
            note = "quiet-here";
        EndAnnouncement(back: true);
        DropMusic("quiet-here");
    }

    /// <summary>The microphone went off or somewhere else (under the lock).</summary>
    internal void EndAnnouncing()
    {
        if (!announcing)
            return;
        announcing = false;
        if (marked)
            owner.OthersHear(); // a microphone that stays on is for the people here again
        _ = channel.Active?.TellAsync("announce", new { on = false });
    }

    // ---- whom it reaches ----

    private const float ReachFadeMs = 50;

    /// <summary>
    /// Whether the announcer reaches us. Was and Since: how well when that changed last, and when. Nothing in here
    /// changes, as in <see cref="Place"/>.
    /// </summary>
    private sealed record AnnouncerReach(string? Name, float Volume)
    {
        public static readonly AnnouncerReach Nobody = new(null, 0);
        public float Was { get; init; }
        public long Since { get; init; } = long.MinValue / 2;

        public float Level(long now) => Volume + (Was - Volume) * (1 - Math.Clamp((now - Since) / ReachFadeMs, 0, 1));
    }

    private volatile AnnouncerReach announcerReach = AnnouncerReach.Nobody;

    /// <summary>
    /// Works out whether the announcer reaches us (under the lock): with every look at where we stand, and after every
    /// change of the stage, the channel or our place.
    /// </summary>
    internal void SeeReach()
    {
        var (current, previous, now) = (stage, announcerReach, Environment.TickCount64);
        if (current.AnnouncerName is not { } name)
        {
            announcerReach = AnnouncerReach.Nobody;
            return;
        }
        var volume = Reaches(name, current.AnnouncerPlace) ? 1 : 0;
        if (previous.Name != name)
            announcerReach = new(name, volume); // without a fade, right from their first word
        else if (previous.Volume != volume)
            announcerReach = new(name, volume) { Was = previous.Level(now), Since = now };
    }

    /// <summary>
    /// Whoever is at the venue: in its house or its yard, or without a linked house in the announcer's area. In a
    /// channel where distance is off it is everybody. Besides, it is whoever sees the announcer in the game, if their
    /// place isn't known or the venue meets away from its house for once. Not on the street beside that house: there it
    /// ends.
    /// </summary>
    private bool Reaches(string name, string? place)
    {
        if (!owner.ByDistance)
            return true;
        var community = owner.Communities.Current;
        var atVenue = community != null ? owner.At(community, place) : AtVenue.Unknown;
        if (atVenue is AtVenue.Inside or AtVenue.Yard)
            return true;
        return owner.Find(name) != null
            && (
                atVenue == AtVenue.Unknown
                || (community!.House is { } house && owner.Where is { } here && !VoiceController.InWard(here, house))
            );
    }

    // ---- what others hear of it (audio thread: reads single references, takes no lock) ----

    /// <summary>
    /// How well an announcement reaches us, whatever the distance: 1 at the venue, 0 anywhere else and for whom it
    /// isn't worked out yet.
    /// </summary>
    internal float Reach(string name) =>
        announcerReach is var w && w.Name == name ? w.Level(Environment.TickCount64) : 0;

    /// <summary>Whoever announces is in another channel than ours, and only heard through that.</summary>
    internal bool AnnouncesOutside => stage.AnnouncerOutside;

    /// <summary>As far as we want to hear it: nothing from somebody we have muted or blocked, or can't see.</summary>
    private float Heard(StageState current) => current.AnnouncerName is { } name && owner.Hears(name) ? Reach(name) : 0;

    /// <summary>
    /// 1, or less while someone else announces, as far as that reaches us. Nobody is lowered for an announcement that
    /// we don't hear.
    /// </summary>
    internal float Lowered(string? id)
    {
        var current = stage;
        return current.Announcer == null || current.Announcer == id
            ? 1
            : float.Lerp(1, current.Duck, current.Announcer == ownId ? 1 : Heard(current));
    }

    /// <summary>For the windows: somebody else announces, and it reaches us.</summary>
    public bool Reached => Heard(stage) > 0;

    /// <summary>
    /// For the windows: their words are heard at this moment. In another channel they are in no list of people that
    /// would show it.
    /// </summary>
    public bool AnnouncerTalks =>
        stage is { Announcer: { } id, AnnouncerName: { } name }
        && owner.Mixer.Get(id) is { Speaking: true }
        && owner.Loudness(new(Slot.Channel, id, name)) > 0;

    /// <summary>
    /// For the megaphone over their head: how loud their words are at this moment, 0 to 1 as our own meter shows it,
    /// and 0 between two of them. Null: nobody else announces, or we wouldn't hear it.
    /// </summary>
    public float? AnnouncerLevel =>
        Reached
        && stage is { Announcer: { } id, AnnouncerName: { } name }
        && owner.Loudness(new(Slot.Channel, id, name)) > 0
            ? owner.Mixer.Get(id) is { Speaking: true } words
                ? MicProcessor.Scale(words.Level)
                : 0
            : null;
}
