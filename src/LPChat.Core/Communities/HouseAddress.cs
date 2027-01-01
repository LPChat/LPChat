// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>From the game's numbers to the address of a venue.</summary>
public static class HouseAddress
{
    private static readonly string[] zones = ["s1", "f1", "w1", "e1", "r1"]; // in the order of VenueAddress.Districts

    /// <summary>
    /// In which district a zone is, by the name the game has for it: "s1h1" is Mist, "s1i3" a mansion there and
    /// "s1i4_2" an apartment. -1 if it is in none of them, like the rooms of a house that was redecorated.
    /// </summary>
    public static int District(string zone) => zone is [_, _, 'h' or 'i', ..] ? Array.IndexOf(zones, zone[..2]) : -1;

    /// <summary>
    /// Which house a zone is the inside of, by the same name: "s1i1" is a cottage, "s1i3" a mansion, and "h1i3" one
    /// that was redecorated. Every other room, like "s1i4_2", has a single floor.
    /// </summary>
    public static HouseSize Size(string zone) =>
        zone is [_, _, 'i', >= '1' and <= '3' and var size] ? (HouseSize)(size - '0') : HouseSize.None;

    /// <summary>
    /// Outside, on the plot of a house. The game counts ward and plot from 0, and the plot is negative on the street.
    /// Null if that is no address.
    /// </summary>
    public static VenueAddress? OnPlot(uint world, int district, int ward, int plot) =>
        plot is >= 0 and < VenueAddress.Plots && Fits(world, district, ward)
            ? new((int)world, district, ward + 1, plot + 1)
            : null;

    /// <summary>
    /// Inside, by the game's number for the house, see <see cref="HouseNumber"/>. In an apartment building its lowest
    /// byte says which of the two in the ward it is, and the room which apartment. 0 is the lobby, which has no
    /// address. A room in a house has the address of the house.
    /// </summary>
    public static VenueAddress? Inside(uint world, int district, ulong id)
    {
        var (unit, room, ward) = ((int)(id & 0xFF), (int)(id >> 22 & 0x3FF), HouseNumber.Ward(id));
        if (unit is not (0x80 or 0x81))
            return OnPlot(world, district, ward, unit);
        return room is > 0 and <= VenueAddress.Apartments && Fits(world, district, ward)
            ? new((int)world, district, ward + 1, 0, room, unit == 0x81)
            : null;
    }

    private static bool Fits(uint world, int district, int ward) =>
        world is > 0 and <= ushort.MaxValue
        && district >= 0
        && district < VenueAddress.Districts.Count
        && ward is >= 0 and < VenueAddress.Wards;
}

/// <summary>
/// One line of the game's list of worlds. Center: the data center whose worlds it plays together with. Own: what stands
/// beside that, see <see cref="GameWorlds.From"/>.
/// </summary>
public readonly record struct ListedWorld(int Id, string Name, bool Public, int Center, int Own);

/// <summary>
/// One line of the game's list of data centers. Region: 1 Japan, 2 North America, 3 Europe, 4 Oceania, 0 for those that
/// players never see. Cloud: one that the game's makers only use for tests.
/// </summary>
public readonly record struct ListedCenter(string Name, int Region, bool Cloud);

public sealed record GameWorld(int Id, string Name);

public sealed record DataCenter(string Name, IReadOnlyList<GameWorld> Worlds);

/// <summary>The worlds that players live on, by data center, and the words of an address on them.</summary>
public sealed class GameWorlds
{
    public static readonly GameWorlds None = new([]);
    private static readonly int[] regions = [2, 3, 4, 1]; // the order in which they are shown

    private readonly Dictionary<int, (DataCenter Center, GameWorld World)> byId = [];
    private (VenueAddress? Of, string Text) last = (null, ""); // a page asks for the same one in every frame
    public IReadOnlyList<DataCenter> Centers { get; }

    /// <summary>Each data center has at least one world.</summary>
    public GameWorlds(IReadOnlyList<DataCenter> centers)
    {
        Centers = centers;
        foreach (var center in centers)
        foreach (var world in center.Worlds)
            byId[world.Id] = (center, world);
    }

    /// <summary>
    /// The game's list has one data center for all worlds of a region that play together, and the one that players know
    /// beside it. Where a region has several in the first place, those are the ones that players know, and what stands
    /// beside them is something else.
    /// </summary>
    public static GameWorlds From(IEnumerable<ListedWorld> worlds, Func<int, ListedCenter?> center)
    {
        List<ListedWorld> all = [.. worlds.Where(w => w.Public && w.Name != "")];
        var dividedRegions = all.Select(w => w.Center)
            .Distinct()
            .Select(center)
            .OfType<ListedCenter>()
            .GroupBy(c => c.Region)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        ListedCenter? Of(ListedWorld world) =>
            center(world.Center) is not { } shared ? null
            : !dividedRegions.Contains(shared.Region) && center(world.Own) is { } own && own.Region == shared.Region
                ? own
            : shared;

        return new([
            .. all.Select(w => (World: w, Center: Of(w)))
                .Where(x => x.Center is { Cloud: false, Region: not 0, Name: not "" })
                .GroupBy(x => x.Center!.Value, x => new GameWorld(x.World.Id, x.World.Name))
                .OrderBy(g => Array.IndexOf(regions, g.Key.Region) is >= 0 and var i ? i : regions.Length)
                .ThenBy(g => g.Key.Name, StringComparer.Ordinal)
                .Select(g => new DataCenter(g.Key.Name, [.. g.OrderBy(w => w.Name, StringComparer.Ordinal)])),
        ]);
    }

    public (DataCenter Center, GameWorld World)? Find(int world) =>
        byId.TryGetValue(world, out var found) ? found : null;

    /// <summary>
    /// "Data center · World · District · Ward 5 · Plot 12", or "... · Ward 5 · Subdivision · Apartment 12". "" if there
    /// is no address, or the game doesn't know that world.
    /// </summary>
    public string Words(VenueAddress? address)
    {
        if (address == null || Find(address.World) is not var (center, world))
            return "";
        if (ReferenceEquals(address, last.Of))
            return last.Text;
        var door = !address.IsApartment
            ? $"Plot {address.Plot}"
            : $"{(address.Subdivision ? "Subdivision \u00b7 " : "")}Apartment {address.Apartment}";
        return (
            last = (
                address,
                $"{center.Name} \u00b7 {world.Name} \u00b7 {VenueAddress.Districts[address.District]} \u00b7 Ward {address.Ward} \u00b7 {door}"
            )
        ).Text;
    }
}
