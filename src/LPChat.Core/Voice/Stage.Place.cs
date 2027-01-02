// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// How loud the music is where we are. Music and Moved are called outside the lock: they read and replace single
/// references.
/// </summary>
public sealed partial class Stage
{
    /// <summary>
    /// Where the music is for us. Dj: whose it is. Sound: what the place alone makes of it, if no floors are between.
    /// Spot: where it comes from, as if somebody stood there. Was and Since: how it was heard when that changed last,
    /// and when. Nothing in here changes: how far the fade is comes from the clock.
    /// </summary>
    private sealed record Place(string? Dj, AtVenue At, SoundHere Sound, MusicFrom From, Nearby Spot)
    {
        public static readonly Place Everywhere = new(
            null,
            AtVenue.Unknown,
            SoundHere.Openly(1),
            MusicFrom.Everywhere,
            Nowhere
        );

        /// <summary>
        /// In a house: how many floors are between us and the music. Null where there are none, and where nobody knows
        /// on which one it plays.
        /// </summary>
        public FloorsBetween? Floors { get; init; }

        /// <summary>It is in the same house.</summary>
        public bool InHouse { get; init; }

        /// <summary>We are in the house, and it plays outside.</summary>
        public bool FromOutside { get; init; }
        public SoundHere Was { get; init; }
        public long Since { get; init; } = long.MinValue / 2;

        /// <param name="most">See <see cref="Dullness.Most"/>.</param>
        public SoundHere Now(long now, float most)
        {
            var sound = Floors is { } floors
                ? HouseFloors.Hear(floors.Now(now), Spot.Distance, Sound.Volume, most)
                : Sound;
            return SoundHere.Between(
                sound,
                Was,
                1 - Math.Clamp((now - Since) / (sound.Volume == 0 ? FadeAwayMs : FadeBackMs), 0, 1)
            );
        }
    }

    /// <summary>How the place we are in alone lets us hear it at this moment.</summary>
    private SoundHere Now(Place at) => at.Now(Environment.TickCount64, Dullness.Most(settings.FloorMuffle));

    public const float NearYalms = 8;
    private const float FarYalms = 60; // from here on nothing is left of it
    private const float SomewhereInHouseVolume = 0.3f; // the DJ is in the same house, and nobody knows how far away

    private const float OtherFloorVolume = 0.4f;
    private const float BehindDoorVolume = 0.25f; // in the yard, when nobody knows where the door is, or the other way

    // through the door it goes down over a shorter way, but in the yard it never ends
    private const float DoorFarYalms = 40;
    private const float DoorLeastVolume = 0.3f;

    // with the delay of the mixer nothing is left after two seconds
    private const float FadeAwayMs = 1700;
    private const float FadeBackMs = 500;
    private static readonly Nearby Nowhere = new(float.PositiveInfinity, 0); // beyond every distance

    internal const string MusicSpot = "music"; // among the people around us, and none of them is called that

    private volatile Place place = Place.Everywhere;
    private (string Dj, string Room, Vector3 At)? lastDjSpot;

    /// <summary>
    /// Volume and muffling of the music from this person. For Focus it is one more person, at the spot it comes from.
    /// </summary>
    internal (float Volume, float Muffle) Music(string id)
    {
        if (!IsDj(id))
            return (0, 0);
        var current = place;
        var focus = settings.Earmuffs ? Proximity.Earmuffs(current.Spot, settings) : 1;
        // deaf, nobody hears them announce
        var (announced, call) = (owner.IsDeaf ? 1 : Lowered(null), owner.BesideCall);
        if (!settings.MusicProximity)
            return (focus * announced * call * owner.MusicVolume, 0);
        var heard = Now(current);
        heard = current.InHouse
            ? heard.Lowered(focus).Lowered(announced).Lowered(call)
            : heard * (focus * announced * call);
        // in silence the filter stays as it was, so that the music is right when it comes back
        return (heard.Volume * owner.MusicVolume, heard.Volume > 0 ? heard.Muffle : Now(current).Behind);
    }

    /// <summary>
    /// For the log: which floor somebody else's music comes from, if that is known, and how we hear it. Null: there is
    /// none.
    /// </summary>
    internal (int? Floor, float Volume, float Muffle)? OthersMusic() =>
        stage.Dj is { } dj && dj != ownId && Music(dj) is var (volume, muffle)
            ? (place.Floors?.Theirs.Floor, volume, muffle)
            : null;

    /// <summary>
    /// Somebody plays, but nothing of it is left where we are, because of the place or the distance. Focus doesn't
    /// count: that is up to the player, and no place.
    /// </summary>
    internal bool OutOfReach =>
        settings.MusicProximity && place is { Sound.Volume: <= 0 } p && p.Dj != ownId && Now(p).Volume <= 0;

    /// <summary>
    /// Works out where we are in relation to the music. Every change fades from what was heard before, and another DJ's
    /// music begins right where it belongs. While the game says nothing, as behind a loading screen, it stays as it
    /// was.
    /// </summary>
    internal void Moved()
    {
        owner.SeePlace();
        SeeReach();
        var (current, previous, now) = (stage, place, Environment.TickCount64);
        if (current.Dj == null)
            place = Place.Everywhere;
        else if (WorkOutPlace(current) is not { } next)
        {
            if (previous.Dj != current.Dj)
                place = Place.Everywhere with { Dj = current.Dj };
        }
        else if (previous.Dj != current.Dj)
            place = next;
        else
            place =
                (previous.At, previous.From, previous.Floors == null, previous.InHouse, previous.FromOutside)
                == (next.At, next.From, next.Floors == null, next.InHouse, next.FromOutside)
                    ? next with
                    {
                        Was = previous.Was,
                        Since = previous.Since,
                    }
                    : next with
                    {
                        Was = Now(previous),
                        Since = now,
                    };
        SeeOwnBooth();
    }

    /// <summary>
    /// The music comes from one spot: the saved booth, wherever the DJ is, and without one from the DJ, wherever that
    /// is. While the game doesn't show them it is where we last saw them. If the spot isn't around us it depends on
    /// what we know of it: from the house to the outside it comes through the walls, see <see cref="Plot"/>, the other
    /// way through the door, and from anywhere else it is silent. If it is in the same house, it may be on another floor, and it is as faint as from far away.
    /// Where a DJ hasn't said where they are, nothing is silent for that. Null: the game says nothing.
    /// </summary>
    private Place? WorkOutPlace(StageState current)
    {
        if (owner.Where is not { } here)
            return null;
        var (community, self) = (owner.Communities.Current, owner.Standing?.At);
        var booth = community?.Booth;
        // A booth says which house it is in, whether the owner has linked that one, another one or none.
        if (booth != null && VoiceController.HouseOf(here.World, booth.Room) is { } around)
            community = community! with { House = around };
        var house = community?.House;
        var seen = current.DjName is { } dj ? owner.Find(dj) : null;
        if (seen is { } s)
            lastDjSpot = (current.DjName!, here.Room, s.At);
        var djInArea = community != null && owner.InOurArea(community, current.DjPlace);
        var playsIn = community != null && booth != null ? Names.Place(community.Id, booth.Room) : current.DjPlace;
        var atVenue = community == null ? AtVenue.Unknown : owner.At(community, playsIn);
        var inWard = house != null && VoiceController.InWard(here, house); // there only its plot counts
        var isAway = booth == null && community != null && VoiceController.IsAway(community, current.DjPlace);
        var isOutside = community != null && owner.IsOutside(community, playsIn);
        var throughTheDoor = isOutside && atVenue == AtVenue.Inside; // out there, and we are in the house

        (MusicFrom From, Vector3 At)? source =
            booth != null ? (booth.Room == here.Room ? (MusicFrom.Booth, booth.At) : null)
            : seen is { } them ? (MusicFrom.Dj, them.At)
            : lastDjSpot is { } last
            && last.Dj == current.DjName
            && last.Room == here.Room
            && !isAway
            && !throughTheDoor
            && ((djInArea && inWard) || atVenue is AtVenue.Inside or AtVenue.Unknown)
                ? (MusicFrom.LastSpot, last.At)
            : null;
        var isElsewhere =
            isAway
            || (booth != null && house != null && !isOutside && !VoiceController.IsInHouse(booth.Room, house));
        // It plays in the house, and we are outside: on the plot or off it, only how far away the house is counts.
        if (
            source == null
            && inWard
            && !isElsewhere
            && !isOutside
            && HouseNumber.On(here.World, house!) is { } id
            && HouseNumber.Zone(id) == here.Territory
            && Plot.Of(id) is { } plot
        )
        {
            if (self is not { } standing)
                return null;
            if (plot.Volume(standing) is > 0 and var left)
                return new(current.Dj, AtVenue.Yard, SoundHere.Faintly(left), MusicFrom.Everywhere, Nowhere);
            atVenue = AtVenue.Away;
        }
        if (source == null && (atVenue == AtVenue.Away || isElsewhere))
            return new(current.Dj, AtVenue.Away, Now(place) * 0, MusicFrom.Everywhere, Nowhere);
        if (source == null && throughTheDoor)
            return new(current.Dj, atVenue, SoundHere.Faintly(BehindDoorVolume), MusicFrom.Everywhere, Nowhere)
            {
                FromOutside = true,
            };
        if (source is var (from, spot))
        {
            if (self is not { } ownSpot)
                return null;
            var (stand, near) = (VoiceController.StandIn(ownSpot, spot), DistanceVolume(ownSpot, spot));
            if (here.HasRooms)
            {
                var ours = owner.Floors.Own(here) ?? Climb.At(here.Size, ownSpot.Y);
                var now = Environment.TickCount64;
                var inAir = from == MusicFrom.Dj && seen is { InAir: true };
                // whoever goes on playing goes on climbing, too
                var between =
                    place is { Floors: { } known } && place.Dj == current.Dj && place.From == from
                        ? known.Next(ours, known.Theirs.Next(here.Size, spot.Y, inAir, now), stand.Distance, now)
                        : FloorsBetween.At(ours, Climb.At(here.Size, spot.Y), stand.Distance);
                return new(current.Dj, AtVenue.Inside, SoundHere.Openly(near), from, stand)
                {
                    InHouse = true,
                    Floors = between with { Walls = owner.Floors.Rooms.Behind(MusicSpot, spot, between.Theirs, now) },
                };
            }
            // outside there are no floors: somebody in the air is only as far away as they are
            return new(current.Dj, AtVenue.Inside, SoundHere.Openly(near), from, stand);
        }
        if ((djInArea || booth != null) && here.Size != HouseSize.None)
            return new(
                current.Dj,
                atVenue,
                SoundHere.Faintly(SomewhereInHouseVolume, muffled: false),
                MusicFrom.Everywhere,
                Nowhere
            )
            {
                InHouse = true,
            };
        if (atVenue != AtVenue.Yard)
            return Place.Everywhere with { Dj = current.Dj, At = atVenue };
        if (settings.Doors.GetValueOrDefault(community!.House!) is not { } door || door.Room != here.Room)
            return new(current.Dj, atVenue, SoundHere.Faintly(BehindDoorVolume), MusicFrom.Everywhere, Nowhere);
        return self is { } i
            ? new(
                current.Dj,
                atVenue,
                SoundHere.Faintly(DoorVolume(i, door.Spot) * OtherFloorVolume),
                MusicFrom.Everywhere,
                Nowhere
            )
            : null;
    }

    private static float DistanceVolume(Vector3 from, Vector3 to) => 1 - Way(from, to, FarYalms);

    private static float DoorVolume(Vector3 from, Vector3 to) =>
        1 - (1 - DoorLeastVolume) * Way(from, to, DoorFarYalms);

    /// <summary>How far apart these two are: 0 is near, 1 is at the farthest or beyond.</summary>
    private static float Way(Vector3 from, Vector3 to, float farthest) =>
        Math.Clamp((Vector3.Distance(from, to) - NearYalms) / (farthest - NearYalms), 0, 1);
}
