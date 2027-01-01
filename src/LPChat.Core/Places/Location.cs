// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Why nearby voice rests in a place. In a match against other players it always does, so that nobody hears the other
/// team. In any other duty it is up to the player.
/// </summary>
public enum NearbyPause
{
    None,
    Duty,
    PvP,
}

/// <summary>
/// Where the character is, as the plugin reads it. Territory is the zone id. The floor (sub-map) is not part of the
/// room, because the game changes it without a zone change, and people hear each other from floor to floor.
/// </summary>
public sealed record GameLocation(
    uint World,
    uint Territory,
    uint Instance,
    bool IsDuty,
    ulong? House,
    int? Ward,
    int? Division,
    string Label
)
{
    /// <summary>
    /// Outside, in a yard: the house it belongs to, with the same number as <see cref="House"/> has inside. Null: on no
    /// plot, or the game doesn't say.
    /// </summary>
    public ulong? Plot { get; init; }

    /// <summary>
    /// Outside in a ward, and the game says that this is no plot. If this is false and there is no <see cref="Plot"/>
    /// either, the game doesn't say where we are.
    /// </summary>
    public bool OffPlots { get; init; }

    /// <summary>What this place is, whatever the player has chosen for duties.</summary>
    public NearbyPause Pause { get; init; }

    /// <summary>In a house: which floors there are, see <see cref="HouseFloors"/>.</summary>
    public HouseSize Size { get; init; }

    /// <summary>In the rooms of a house, or in an apartment. The workshop of a company is none.</summary>
    public bool Inside { get; init; }

    /// <summary>There can be walls between us and others here, see <see cref="RoomsAround"/>.</summary>
    internal bool HasRooms => Inside || Size != HouseSize.None;

    /// <summary>
    /// In a house: the number the game itself has for our floor. It only goes into the log, to compare it with the
    /// floor that our height says.
    /// </summary>
    public uint? GameFloor { get; init; }

    /// <summary>
    /// The name of this place. It has to be the same for everybody who is here, so the numbers are written alike on
    /// every PC. A duty has no more than its zone, because nothing tells the groups in it apart. A house is a place by
    /// itself, whatever ward it is in.
    /// </summary>
    public string Room =>
        IsDuty ? string.Create(CultureInfo.InvariantCulture, $"duty.t{Territory}")
        : House is { } house
            ? string.Create(CultureInfo.InvariantCulture, $"w{World}.t{Territory}.i{Instance}.h{house}")
        : Ward is { } ward
            ? string.Create(CultureInfo.InvariantCulture, $"w{World}.t{Territory}.i{Instance}.w{ward}.d{Division ?? 0}")
        : string.Create(CultureInfo.InvariantCulture, $"w{World}.t{Territory}.i{Instance}");
}

/// <summary>
/// The game's number for a house, HouseId in ClientStructs. Lowest byte: the plot, from 0, or with its highest bit set
/// an apartment building. From bit 16 on six bits of ward, also from 0, and ten of room. Then the zone of the district,
/// and the world.
/// </summary>
public static class HouseNumber
{
    private const int Plots = 60; // in a ward

    public static int Ward(ulong id) => (int)(id >> 16 & 0x3F);

    public static uint Zone(ulong id) => (uint)(id >> 32 & 0xFFFF);

    /// <summary>The half of the ward that a whole house is in, as in <see cref="GameLocation.Division"/>.</summary>
    public static int Half(ulong id) => (id & 0xFF) < Plots / 2 ? 1 : 2;

    /// <summary>A whole house. An apartment has no yard, nor has a room in a house.</summary>
    public static bool HasYard(ulong id) => (id & 0x80) == 0 && (id >> 22 & 0x3FF) == 0;

    /// <summary>
    /// The house whose plot we stand on, or null if its number doesn't fit the plot and the ward that the game gives
    /// beside it.
    /// </summary>
    public static ulong? OnPlot(ulong id, int plot, int ward) =>
        plot is >= 0 and < Plots && HasYard(id) && (id & 0xFF) == (ulong)plot && Ward(id) == ward ? id : null;

    /// <summary>
    /// The number in "w63.h123", the form of a venue's linked house. Null if it is on another world, or not in this
    /// form.
    /// </summary>
    public static ulong? On(uint world, string house) =>
        house is { Length: > 4 and <= 32 }
        && house[0] == 'w'
        && house.IndexOf(".h", StringComparison.Ordinal) is > 1 and var dot
        && uint.TryParse(house.AsSpan(1, dot - 1), NumberStyles.None, null, out var w)
        && w == world
        && ulong.TryParse(house.AsSpan(dot + 2), NumberStyles.None, null, out var id)
            ? id
            : null;
}

/// <summary>
/// How the game knows another character. Company: same Free Company tag and same home world, see GameReader.
/// </summary>
[Flags]
public enum Relation
{
    None = 0,
    Friend = 1,
    Company = 2,
}

/// <summary>
/// Another character relative to us, in yalms. Pan is -1 (left) to 1 (right). At: where they are in the zone. Dead: they
/// lie dead, as our game shows it. InAir: they jump or fall.
/// </summary>
public readonly record struct Nearby(
    float Distance,
    float Pan,
    Relation Relation = Relation.None,
    Vector3 At = default,
    bool Dead = false,
    bool InAir = false
);
