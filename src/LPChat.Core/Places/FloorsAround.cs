// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// In a house: which floor we are on, and how many floors are between us and everybody around us, see <see
/// cref="HouseFloors"/>. That number changes softly and with every step on the stairs, and volume and muffling go
/// together. Another room is like another floor, see <see cref="RoomsAround"/>. Worked out here from what our own game
/// shows, and told to nobody.
/// </summary>
public sealed class FloorsAround
{
    private sealed record Look(string Room, HouseSize Size, Climb? Own, Dictionary<string, FloorsBetween> People);

    private static readonly Look Nothing = new("", HouseSize.None, null, []);

    // replaced and never changed, so that the audio thread can read it without a lock
    private volatile Look last = Nothing;

    internal RoomsAround Rooms { get; init; } = new();

    /// <summary>
    /// With every look at where people stand, about ten times a second. Whoever comes into sight is at once as faint as
    /// they have to be, and nobody is heard openly for a moment.
    /// </summary>
    /// <param name="inAir">We jump or fall. For the others it is in <see cref="Nearby"/>.</param>
    public void Update(
        GameLocation? here,
        Vector3? self,
        IReadOnlyDictionary<string, Nearby> players,
        long now,
        bool inAir = false
    )
    {
        if (here == null || self is not { } feet)
            return; // loading: everything stays as it was
        if (!here.HasRooms)
        {
            last = Nothing;
            Rooms.Leave();
            return;
        }
        var before = last.Room == here.Room ? last : Nothing; // nobody takes the stairs from one house to another
        var own = before.Own?.Next(here.Size, feet.Y, inAir, now) ?? Climb.At(here.Size, feet.Y);
        Rooms.Stand(here.Room, feet, own);
        var people = new Dictionary<string, FloorsBetween>(players.Count);
        foreach (var (name, n) in players)
        {
            var between = before.People.TryGetValue(name, out var known)
                ? known.Next(own, known.Theirs.Next(here.Size, n.At.Y, n.InAir, now), n.Distance, now)
                : FloorsBetween.At(own, Climb.At(here.Size, n.At.Y), n.Distance);
            people[name] = between with { Walls = Rooms.Behind(name, n.At, between.Theirs, now) };
        }
        last = new(here.Room, here.Size, own, people);
    }

    /// <summary>Our own floor in this place. Null: there is only one, or it isn't known yet.</summary>
    public Climb? Own(GameLocation here) => last is var l && l.Room == here.Room ? l.Own : null;

    /// <summary>The floor of somebody around us, or null as for <see cref="Own"/>.</summary>
    public int? Of(string player) => last.People.TryGetValue(player, out var p) ? p.Theirs.Floor : null;

    /// <summary>
    /// What is left of the voice of somebody around us, see <see cref="HouseFloors.Hear"/>. Where there is only one
    /// floor and one room that is what the distance leaves. Whoever has no floor yet could be on another one.
    /// </summary>
    public SoundHere Hear(string player, float yalms, float near, float most, long now) =>
        last is not { Room: not "" } l
            ? SoundHere.Openly(near)
            : HouseFloors.Hear(
                l.People.TryGetValue(player, out var p) ? p.Now(now)
                    : l.Size == HouseSize.None ? 0
                    : 1,
                yalms,
                near,
                most
            );
}
