// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Numerics;
using System.Text;

namespace LPChat.Core;

/// <summary>What the log says about the floors and rooms of a house.</summary>
public sealed partial class VoiceController
{
    // ms: only what stays is written, not every step on the stairs, and a crowd that comes and goes doesn't fill the
    // file
    private const int FloorsSettleMs = 1000;
    private const int FloorsRestMs = 5000;

    /// <summary>
    /// What a line is about. Sounds: one bit for each kind of sound there is, see <see cref="LogFloors"/>.
    /// </summary>
    private readonly record struct FloorsHeard(HouseSize Size, int Own, uint? Game, int Sounds);

    private FloorsHeard floorsLogged;
    private FloorsHeard floorsSeen;
    private long floorsSeenAt;
    private long floorsLoggedAt = long.MinValue / 2;

    private static string Floor(int? floor) =>
        floor switch
        {
            < 0 => "the basement",
            0 => "the ground floor",
            > 0 => "the upper floor",
            _ => "a floor we don't know",
        };

    /// <summary>
    /// In a house: which floor we are taken to be on, what the game calls it, and from which floors we hear voices and
    /// music, how loud and how. No names, and of places nothing but our own height. Call under the lock.
    /// </summary>
    private void LogFloors()
    {
        LogRooms();
        if (location is not { Size: not HouseSize.None } here || Floors.Own(here) is not { Floor: var own })
            return;
        // the loudest of each kind: music or voices, from which floor, muffled or not
        Span<float> loudest = stackalloc float[16];
        loudest.Clear();

        static int Kind(bool voice, int? floor, bool muffled) =>
            (voice ? 8 : 0) + (floor is { } f ? Math.Sign(f) + 2 : 0) * 2 + (muffled ? 1 : 0);

        if (Stage.OthersMusic() is var (from, volume, muffle))
            loudest[Kind(false, from, muffle > 0.5f)] = volume;
        foreach (var room in (RoomSlot[])[near, channel])
        {
            var slot = room.Id!.Value;
            if (room.Active is not { } session || !UsesProximity(slot))
                continue;
            foreach (var peer in session.Peers)
            {
                var who = new Speaker(slot, peer.Id, peer.Name);
                var kind = Kind(true, Floors.Of(peer.Name), Muffle(who) > 0.5f);
                loudest[kind] = MathF.Max(loudest[kind], Loudness(who));
            }
        }
        var sounds = 0;
        for (var kind = 0; kind < loudest.Length; kind++)
            if (loudest[kind] > 0)
                sounds |= 1 << kind;

        var (heard, now) = (new FloorsHeard(here.Size, own, here.GameFloor, sounds), Environment.TickCount64);
        if (heard != floorsSeen)
            (floorsSeen, floorsSeenAt) = (heard, now);
        if (heard == floorsLogged || now - floorsSeenAt < FloorsSettleMs || now - floorsLoggedAt < FloorsRestMs)
            return;
        (floorsLogged, floorsLoggedAt) = (heard, now);
        var text = new StringBuilder();
        text.Append(
            CultureInfo.InvariantCulture,
            $"floors: a {here.Size.ToString().ToLowerInvariant()} house. Our height is {around.Self?.Y ?? 0:F1}, so {Floor(own)}; the game says {(here.GameFloor is { } said ? said : "nothing")}."
        );
        for (var kind = 0; kind < loudest.Length; kind++)
            if (loudest[kind] > 0)
                text.Append(
                    CultureInfo.InvariantCulture,
                    $" {(kind >= 8 ? "Voices" : "Music")} from {Floor(kind % 8 / 2 is > 0 and var floor ? floor - 2 : null)}: {loudest[kind]:F2}{(kind % 2 == 1 ? ", muffled" : "")}."
                );
        Say(text.ToString());
    }

    /// <summary>
    /// Asks the game how far one can see from one spot to another, for the rooms of the house we are in. Call in every
    /// frame. Look: null if the game doesn't say.
    /// </summary>
    public void LookAround(Func<Vector3, Vector3, float?> look)
    {
        if (settings.Proximity || settings.MusicProximity || Stage.ByDistance)
            Floors.Rooms.Look(look, Environment.TickCount64);
    }

    private readonly record struct RoomsHeard(int Rooms, int Voices, Between Music);

    private RoomsHeard roomsLogged;
    private RoomsHeard roomsSeen;
    private long roomsSeenAt;
    private long roomsLoggedAt = long.MinValue / 2;

    private static string Said(Between what) =>
        what switch
        {
            Between.SameRoom => "same room",
            Between.AnotherRoom => "another room",
            Between.Open => "open",
            Between.BuiltFloor => "a built floor between",
            Between.OtherFloor => "another floor",
            _ => "not known yet",
        };

    /// <summary>
    /// In a house or apartment: what is between us and those we hear, and the music. And how many looks that took, and
    /// how long. No names.
    /// </summary>
    private void LogRooms()
    {
        if (location is not { HasRooms: true })
            return;
        var voices = 0;
        foreach (var room in (RoomSlot[])[near, channel])
            if (room.Active is { } session && UsesProximity(room.Id!.Value))
                foreach (var peer in session.Peers)
                    if (Find(peer.Name) != null)
                        voices |= 1 << (int)Floors.Rooms.With(peer.Name);
        var plays = Stage.OthersMusic() != null;
        var ((rooms, looks, ms), now) = (Floors.Rooms.About, Environment.TickCount64);
        var heard = new RoomsHeard(rooms, voices, plays ? Floors.Rooms.With(Stage.MusicSpot) : Between.Unknown);
        if (heard != roomsSeen)
            (roomsSeen, roomsSeenAt) = (heard, now);
        if (
            heard == roomsLogged
            || (voices == 0 && !plays)
            || now - roomsSeenAt < FloorsSettleMs
            || now - roomsLoggedAt < FloorsRestMs
        )
            return;
        (roomsLogged, roomsLoggedAt) = (heard, now);
        var from = Enum.GetValues<Between>().Where(what => (voices & 1 << (int)what) != 0).Select(Said);
        Say(
            string.Create(
                CultureInfo.InvariantCulture,
                $"rooms: {(rooms == 0 ? "not known yet" : $"{rooms} on this level")}, by {looks} looks in {ms:F1} ms.{(voices == 0 ? "" : $" Voices: {string.Join(", ", from)}.")}{(plays ? $" Music: {Said(heard.Music)}." : "")}"
            )
        );
    }
}
