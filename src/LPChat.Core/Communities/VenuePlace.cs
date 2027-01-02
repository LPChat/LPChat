// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Where we are, as seen from a venue. Yard: on the plot of its house. Away: the plugin knows that we are somewhere
/// else.
/// </summary>
public enum AtVenue
{
    Unknown,
    Inside,
    Yard,
    Away,
}

/// <summary>Whether we are at a venue. Worked out here from what the game says, and told to nobody.</summary>
public sealed partial class VoiceController
{
    // ms. At the edge of a plot people step to and fro, and after a loading screen the game needs a moment to know the
    // plot
    internal const int LeftAfter = 1500;
    internal const int BackAfter = 500;
    internal const float DoorYalms = 60; // so far from the door the yard goes where the game doesn't name the plot

    // ms from the last step outside to the first look inside. After a longer time they may have come some other way
    internal const int DoorWithin = 5000;

    /// <summary>
    /// The house of the venue whose channel we are in. There: we count as being in it or in its yard. Seen: we were
    /// when we last looked. Since: when that began.
    /// </summary>
    private sealed record Edge(string House, bool There, bool Seen, long Since);

    private volatile Edge? edge;
    private (GameLocation Where, Vector3 At, long Time)? outside; // where we last stood in a ward (under the lock)

    /// <param name="place">The area of whoever announces or plays there, scrambled as in <see cref="Names.Place"/>. It
    /// only counts for a venue without a linked house.</param>
    internal AtVenue At(CommunityView venue, string? place)
    {
        if (location is not { } here)
            return AtVenue.Unknown;
        if (venue.House is { } house)
        {
            if (here.House != null)
                return HouseKey(here) == house ? AtVenue.Inside : AtVenue.Away;
            return InWard(here, house) && (edge is { } e && e.House == house ? e.There : InYard(here, house))
                ? AtVenue.Yard
                : AtVenue.Away;
        }
        return place == null ? AtVenue.Unknown
            : InOurArea(venue, place) ? AtVenue.Inside
            : AtVenue.Away;
    }

    /// <summary>
    /// Whether this scrambled area is ours. In a match we don't look: it could give away somebody of the other team.
    /// </summary>
    internal bool InOurArea(CommunityView venue, string? place) =>
        place != null && ToldWhere is { } here && Names.Place(venue.Id, here.Room) == place;

    /// <summary>The name of the house around us, as in <see cref="CommunityView.House"/>.</summary>
    private static string HouseKey(GameLocation inside) => $"w{inside.World}.h{inside.House}";

    /// <summary>
    /// Outside, in the ward of this house, on its plot or not. Never for an apartment or a room: whoever is out of it
    /// is somewhere else.
    /// </summary>
    internal static bool InWard(GameLocation here, string house) =>
        here.House == null
        && HouseNumber.On(here.World, house) is { } id
        && HouseNumber.HasYard(id)
        && (here.Plot == id || here.Ward == HouseNumber.Ward(id));

    private const string AwayWord = "away"; // no area has this name

    /// <summary>
    /// What a venue with a linked house is told of where we play: the area if we are in the house or in its yard, and
    /// otherwise a word that is the same everywhere. Null: we don't know where we are.
    /// </summary>
    internal string? ToldOfHouse(CommunityView venue) =>
        At(venue, null) switch
        {
            AtVenue.Unknown => null,
            AtVenue.Away => Names.Place(venue.Id, AwayWord),
            _ => location is { } here ? Names.Place(venue.Id, here.Room) : null,
        };

    /// <summary>This DJ of a venue with a linked house has said that they are neither in it nor in its yard.</summary>
    internal static bool IsAway(CommunityView venue, string? place) =>
        venue.House != null && place != null && place == Names.Place(venue.Id, AwayWord);

    /// <summary>
    /// Whether this scrambled area is the ward outside the house of this venue. The number of the house says which one
    /// that is, and so does the door if we have come through it. The game doesn't always say which half it is.
    /// </summary>
    internal bool IsOutside(CommunityView venue, string? place)
    {
        if (
            place == null
            || location is not { } here
            || venue.House is not { } house
            || HouseNumber.On(here.World, house) is not { } id
            || !HouseNumber.HasYard(id)
        )
            return false;
        var (zone, ward) = (HouseNumber.Zone(id), HouseNumber.Ward(id));
        var half = new GameLocation(here.World, zone, 0, false, null, ward, HouseNumber.Half(id), "");
        string?[] rooms =
        [
            half.Room,
            (half with { Division = null }).Room,
            settings.Doors.GetValueOrDefault(house)?.Room,
        ];
        return rooms.Any(room => room != null && Names.Place(venue.Id, room) == place);
    }

    /// <summary>Whether an area with this name is in this house.</summary>
    internal static bool IsInHouse(string room, string house) =>
        house.IndexOf('.') is > 0 and var dot
        && room.StartsWith(house[..(dot + 1)], StringComparison.Ordinal)
        && room.EndsWith(house[dot..], StringComparison.Ordinal);

    /// <summary>
    /// The house that an area on our world is the inside of, as in <see cref="CommunityView.House"/>. Null: it is in
    /// none, or in one without a yard.
    /// </summary>
    internal static string? HouseOf(uint world, string room) =>
        room.IndexOf('.') is > 0 and var dot
        && room.LastIndexOf(".h", StringComparison.Ordinal) is > 0 and var number
        && room[..dot] + room[number..] is var house
        && HouseNumber.On(world, house) is { } id
        && HouseNumber.HasYard(id)
            ? house
            : null;

    /// <summary>In the yard of this house, by what the game says at this moment.</summary>
    private bool InYard(GameLocation here, string house)
    {
        if (!InWard(here, house) || HouseNumber.On(here.World, house) is not { } id)
            return false;
        if (here.Plot == id)
            return true;
        var door = settings.Doors.GetValueOrDefault(house);
        if ((here.Plot != null || here.OffPlots) && door is not { Named: false })
            return false; // on another plot, or on none
        // The game doesn't say, or it had another number for this plot when we stood at the door. What is left is how
        // far away the door is, or else the ward.
        return door != null
            ? door.Room == here.Room && around.Self is { } me && Vector3.Distance(me, door.Spot) <= DoorYalms
            : HouseNumber.Zone(id) == here.Territory;
    }

    /// <summary>With every look at where we stand, about ten times a second (under the lock).</summary>
    internal void SeePlace()
    {
        if (location is not { } here)
            return; // loading: everything stays as it was
        var now = Environment.TickCount64;
        if (here is { House: null, Ward: not null } && around.Self is { } me)
            outside = (here, me, now);
        if (Communities.Current?.House is not { } house)
        {
            edge = null;
            return;
        }
        var seen = here.House != null ? HouseKey(here) == house : InYard(here, house);
        var next = edge is { } was && was.House == house ? was : new(house, seen, seen, now);
        if (next.Seen != seen)
            next = next with { Seen = seen, Since = now };
        // The edge of the plot is only in its ward. Anywhere else, also in a house, it counts at once.
        if (next.There != seen && (!InWard(here, house) || now - next.Since >= (seen ? BackAfter : LeftAfter)))
            next = next with { There = seen };
        edge = next;
    }

    /// <summary>
    /// We are in a house (under the lock). Where we stood in its ward a moment ago is about where its door is.
    /// </summary>
    private void SeeDoor(GameLocation inside)
    {
        if (outside is not var (where, at, time))
            return;
        outside = null; // from here on we only go from room to room
        var house = HouseKey(inside);
        if (Environment.TickCount64 - time >= DoorWithin || !InWard(where, house))
            return;
        var named = where.Plot == inside.House;
        if (!named)
            Say(
                $"the yard of a house: the game {(where.Plot != null ? "had another number for its plot" : where.OffPlots ? "called it no plot" : "didn't say which plot it is")}, so the distance to the door counts"
            );
        var doors = new Dictionary<string, DoorSpot>(settings.Doors)
        {
            [house] = new()
            {
                X = at.X,
                Y = at.Y,
                Z = at.Z,
                At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Room = where.Room,
                Named = named,
            },
        };
        while (doors.Count > VoiceSettings.MostDoors)
            doors.Remove(doors.MinBy(d => d.Value.At).Key);
        settings.Doors = doors; // a new one each time: the old one may be on its way into the file
        Unsaved();
    }
}
