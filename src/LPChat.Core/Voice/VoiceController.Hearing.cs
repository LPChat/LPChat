// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Who is heard and how loud. The audio thread asks, so this reads single references and takes no lock.
/// </summary>
public sealed partial class VoiceController
{
    private const float GainDuringCall = 0.4f; // everything but the call
    private const int PartyPauseMs = 700; // the area stays lowered through the gaps between words
    private volatile float areaLevel = 1;
    private long partyTalkedAt = long.MinValue / 2;

    /// <summary>Which floors of a house we and the people around us are on.</summary>
    internal FloorsAround Floors { get; } = new();

    /// <summary>What a call leaves of everything else.</summary>
    internal float BesideCall => Calls.On ? GainDuringCall : 1;

    /// <summary>
    /// Voices nearby and in the channel go down while someone in the party talks whom we hear: down fast, because a
    /// word waits 60 ms before it is played, and back up slowly. Music has its own slider and stays; so does an
    /// announcer.
    /// </summary>
    private void LowerArea(int samples)
    {
        var now = Environment.TickCount64;
        if (settings.LowerArea && Mixer.Any(Slot.Party, (who, voice) => voice.Louder(0.01f) && Loudness(who) > 0))
            partyTalkedAt = now;
        var goal =
            settings.LowerArea && now - partyTalkedAt < PartyPauseMs ? Math.Clamp(settings.LowerAreaTo, 0, 1) : 1;
        var seconds = samples / (float)AudioFormat.Rate;
        areaLevel =
            goal < areaLevel
                ? MathF.Max(goal, areaLevel - seconds / 0.06f)
                : MathF.Min(goal, areaLevel + seconds / 0.4f);
    }

    internal Nearby? Find(string player) =>
        around is var a && Environment.TickCount64 - a.ReadAt < 1000 && a.Players.TryGetValue(player, out var n)
            ? n
            : null;

    internal GameLocation? Where => location;

    /// <summary>
    /// Where we are, for whatever others are told of it. Null in a match: one of them could be on the other team.
    /// </summary>
    internal GameLocation? ToldWhere => InMatch ? null : location;

    /// <summary>Where we stand, if the game has told us within the last second.</summary>
    internal (string Room, Vector3 At)? Standing =>
        around is { Self: { } self } a && Environment.TickCount64 - a.ReadAt < 1000 && location is { } l
            ? (l.Room, self)
            : null;

    /// <summary>A spot in the area we are in, as if somebody stood there.</summary>
    internal static Nearby StandIn(Vector3 self, Vector3 spot) => new(Vector3.Distance(self, spot), 0, At: spot);

    /// <summary>
    /// In our channel people hear each other by distance, and Focus counts: at a venue, unless its staff have switched
    /// that off. Nearby it is always so.
    /// </summary>
    public bool ByDistance => byDistance;

    private bool GoesByDistance(Slot slot) => slot == Slot.Nearby || (slot == Slot.Channel && ByDistance);

    private volatile bool byDistance; // see SeeDistance

    private bool UsesProximity(Slot slot) => settings.Proximity && GoesByDistance(slot);

    // By distance only people whom our game shows count, for hearing and for sending: what the server says isn't
    // enough. Proximity limits both as well. The party has no distance.
    private bool InRange(Slot slot, string player) =>
        !GoesByDistance(slot) || (Find(player) is { } n && (!settings.Proximity || n.Distance < settings.MaxDistance));

    private (float, float) Gain(Speaker who)
    {
        var gain = Loudness(who);
        if (
            gain == 0
            || !UsesProximity(who.Slot)
            || (IsAnnouncer(who) && Stage.Reach(who.Name) > 0)
            || Find(who.Name) is not { } n
        )
            return (gain, gain); // the megaphone comes from everywhere
        return Sides.Of(gain, n.Pan);
    }

    /// <summary>
    /// How much of a voice is muffled, because it comes from another floor of the house. The megaphone never is, as far
    /// as it reaches us.
    /// </summary>
    private float Muffle(Speaker who) =>
        UsesProximity(who.Slot) ? AtPlace(who).Muffle * (IsAnnouncer(who) ? 1 - Stage.Reach(who.Name) : 1) : 0;

    /// <summary>Muted by the player.</summary>
    public bool IsMuted(string player) => settings.People.TryGetValue(player, out var p) && p.Muted;

    /// <summary>Not heard at all, however near and whatever the volumes.</summary>
    private bool Silenced(Speaker who) =>
        settings.Panic
        || settings.Deafened
        || (staffDeafened && who.Slot == Slot.Channel)
        || IsBlocked(who.Name)
        || (settings.People.TryGetValue(who.Name, out var p) && p.Muted)
        || (IsStranger(who) && !IsAnnouncer(who));

    /// <summary>
    /// They announce in the channel, and this is their voice from there. Beside it they are heard like everybody else.
    /// </summary>
    private bool IsAnnouncer(Speaker who) => who.Slot == Slot.Channel && Stage.IsAnnouncer(who.Id);

    /// <summary>The player only wants to hear people they know, and this isn't one.</summary>
    private bool IsStranger(Speaker who) =>
        settings.KnownOnly && IsPlace(who.Slot) && !KnowsThem(who.Name);

    /// <summary>Our party, friends, Free Company and contacts.</summary>
    internal bool KnowsThem(string player) =>
        InParty(player) || RelationTo(player) != Relation.None || Calls.IsContact(player);

    /// <summary>
    /// Dead for a while, and the player doesn't want to hear that. Only people on our map, never in a call, and not the
    /// party if the player keeps hearing it. If that isn't known, or the game has said nothing for a second, they are
    /// heard. Not part of <see cref="Silenced"/>, so the server isn't told.
    /// </summary>
    private bool QuietAsDead(Slot slot, string player) =>
        slot != Slot.Call
        && !(settings.NeverMuteParty && InParty(player))
        && Environment.TickCount64 - around.ReadAt < 1000
        && deadMute.Quiets(player, Environment.TickCount64);

    /// <summary>See <see cref="OnlyParty"/>. Not part of <see cref="Silenced"/> either.</summary>
    private bool QuietForParty(Slot slot, string player) => onlyParty && IsPlace(slot) && !InParty(player);

    /// <summary>
    /// Volume of one voice before left and right. The party's voice ignores distance and Focus. Party members nearby or
    /// in a channel ignore only Focus.
    /// </summary>
    internal float Loudness(Speaker who)
    {
        if (micTest || Silenced(who) || QuietAsDead(who.Slot, who.Name) || QuietForParty(who.Slot, who.Name))
            return 0;
        settings.People.TryGetValue(who.Name, out var person);
        var gain =
            settings.MasterVolume
            * (person?.Volume ?? 1f)
            * who.Slot switch
            {
                Slot.Party => settings.PartyVolume,
                Slot.Call => 1,
                Slot.Channel => VolumeInChannels,
                _ => settings.AreaVolume,
            };
        if (who.Slot == Slot.Call)
            return gain;
        if (who.Slot == Slot.Party)
            return gain * BesideCall;
        if (who.Slot == Slot.Nearby || !Stage.IsAnnouncer(who.Id))
            return gain * AtPlace(who).Volume;
        // The megaphone ignores distance and Focus. Whoever it doesn't reach hears the announcer as without it: not at
        // all from another channel, and never less than before.
        var reach = Stage.Reach(who.Name);
        var megaphone = reach * BesideCall;
        return gain
            * (
                reach == 1 || Stage.AnnouncesOutside || IsStranger(who)
                    ? megaphone
                    : MathF.Max(megaphone, AtPlace(who).Volume)
            );
    }

    /// <summary>
    /// What is left of a voice nearby or in the channel: by distance, by the floors of a house, and by all that lowers
    /// it, which is Focus, a call, a talking party and in the channel somebody who announces. Whoever hears the whole
    /// area alike hears it through every floor, too.
    /// </summary>
    private SoundHere AtPlace(Speaker who)
    {
        var sound = SoundHere.Openly(1);
        if (GoesByDistance(who.Slot))
        {
            if (Find(who.Name) is not { } nearby)
                return default; // whoever our game doesn't show isn't heard
            if (settings.Proximity)
            {
                var near = Proximity.Voice(nearby.Distance, settings.MaxDistance);
                var most = Dullness.Most(settings.FloorMuffle);
                sound = Floors.Hear(who.Name, nearby.Distance, near, most, Environment.TickCount64);
            }
            if (settings.Earmuffs && !InParty(who.Name))
                sound = sound.Lowered(Proximity.Earmuffs(nearby, settings));
        }
        if (who.Slot == Slot.Channel)
            sound = sound.Lowered(Stage.Lowered(who.Id)); // announcing only counts in the channel
        return sound.Lowered(areaLevel).Lowered(BesideCall);
    }

    /// <summary>Not muted, not blocked by us and not quiet as dead: whoever we don't hear lowers nobody else.</summary>
    internal bool Hears(string player) =>
        !IsBlocked(player)
        && !QuietAsDead(Slot.Channel, player)
        && !QuietForParty(Slot.Channel, player)
        && !(settings.People.TryGetValue(player, out var p) && p.Muted);

    /// <summary>For voices in a channel. Without a setting of its own it is the one for the area.</summary>
    private float VolumeInChannels => settings.ChannelVolume ?? settings.AreaVolume;

    /// <summary>
    /// We have deafened ourselves, or staff have in this channel. Then nobody is heard, and nobody who announces. Music
    /// goes on.
    /// </summary>
    internal bool IsDeaf => settings.Panic || settings.Deafened || staffDeafened;

    /// <summary>The player's own volume for music, before place, calls and announcements.</summary>
    internal float MusicVolume => micTest || onlyParty ? 0 : settings.MasterVolume * settings.MusicHeard;

    // one for each room
    private readonly Switch[] deafenedSwitches = [new("deafened"), new("deafened"), new("deafened"), new("deafened")];
    private readonly Switch doNotDisturbSwitch = new("do-not-disturb");

    /// <summary>
    /// Tells the server what others see of us. Panic shows as deafened; a duty or a cutscene doesn't show at all. Call
    /// under the lock.
    /// </summary>
    private void TellSwitches()
    {
        foreach (var r in rooms)
            deafenedSwitches[(int)r.Id!.Value].Tell(r.Active, settings.Panic || settings.Deafened);
        doNotDisturbSwitch.Tell(line.Active, settings.DoNotDisturb);
    }

    private readonly string[] silencedTold = ["", "", "", ""];
    private readonly long[] zeroSince = new long[4];
    private long noMusicSince;

    // ms: a volume that is at zero only for a moment isn't worth a message. Back up is told at once.
    private const int ZeroVolumeMs = 2000;

    /// <summary>The volume of this place is all the way down. In a channel music has one of its own.</summary>
    private bool AllZero(RoomSlot room) =>
        settings.MasterVolume <= 0
        || room.Id switch
        {
            Slot.Party => settings.PartyVolume <= 0,
            Slot.Nearby => settings.AreaVolume <= 0,
            Slot.Channel => VolumeInChannels <= 0 && settings.MusicHeard <= 0,
            _ => false,
        };

    /// <summary>This has been so for a while now.</summary>
    private static bool HasLasted(bool condition, ref long since)
    {
        if (!condition)
            since = 0;
        else if (since == 0)
            since = Environment.TickCount64;
        return condition && Environment.TickCount64 - since >= ZeroVolumeMs;
    }

    /// <summary>
    /// Tells the server what needn't be sent to us; it is silent here at once either way. A single person is named only
    /// if our own game shows them around us, so that the server doesn't learn who our friends are. Of volumes it only
    /// hears that everything, or the music, is off. Too far away from the music counts as turned down: where we are is
    /// never said. Whoever is deafened in a channel only wants the music. A server that doesn't know of that would send
    /// none, so while somebody plays it is told the others one by one.
    /// </summary>
    private void TellSilenced()
    {
        lock (sync)
        {
            foreach (var room in rooms)
            {
                var slot = room.Id!.Value;
                var zero = HasLasted(room.Active != null && AllZero(room), ref zeroSince[(int)slot]);
                var noMusic =
                    slot == Slot.Channel
                    && HasLasted(
                        room.Active != null && (settings.MusicHeard <= 0 || Stage.OutOfReach),
                        ref noMusicSince
                    );
                if (room.Active is not { } session)
                {
                    silencedTold[(int)slot] = "";
                    continue;
                }
                var deaf = settings.Panic || settings.Deafened;
                var onlyMusic = deaf && !zero && !noMusic && slot == Slot.Channel;
                var knows = session.Features >= ServerFeatures.MusicForDeaf;
                var all = zero || (deaf && !(onlyMusic && (knows || Stage.Dj != null)));
                var (each, voices) = (onlyMusic && !all && !knows, !(onlyMusic && knows));
                var inArea = room.Wanted is Destination.Map;
                string[] ids =
                    all || !voices
                        ? []
                        :
                        [
                            .. session
                                .Peers.Where(p =>
                                    each
                                        ? p.Id != Stage.Dj // or their music wouldn't be sent either
                                        : inArea && Find(p.Name) != null && Silenced(new(slot, p.Id, p.Name))
                                )
                                .Select(p => p.Id)
                                .Order(StringComparer.Ordinal),
                        ];
                var summary = string.Join(' ', ids.Prepend($"{session.Id} {all} {noMusic} {voices}"));
                if (
                    summary == silencedTold[(int)slot]
                    || (!all && !noMusic && voices && ids.Length == 0 && silencedTold[(int)slot] == "")
                )
                    continue;
                silencedTold[(int)slot] = summary;
                _ = session.TellAsync(
                    "muted",
                    new
                    {
                        ids,
                        all,
                        voices,
                        music = !noMusic,
                    }
                );
            }
        }
    }
}
