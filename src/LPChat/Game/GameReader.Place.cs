// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using LPChat.Core;
using Lumina.Excel.Sheets;
using Found = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.MemberFunctionPointers;

namespace LPChat;

/// <summary>
/// Where our character is. Those who are in the same place hear each other, so as long as anything about it isn't
/// certain there is no place: then nearby voice just waits.
/// </summary>
public sealed partial class GameReader
{
    // what the game's lists say of a zone never changes
    private (uint Id, ListedZone? Listed, string Name, HouseSize Size) lastZone;

    /// <summary>
    /// Who we are, as First Last@World, by our home world and not by the one we are visiting. Null until the game has
    /// loaded the character and that world. It is known behind a loading screen, too.
    /// </summary>
    public string? CharacterName() =>
        player is { IsLoaded: true, CharacterName: { Length: > 0 } name, HomeWorld.RowId: > 0 and var home }
        && World(home) is { Length: > 0 } world
            ? $"{name}@{world}"
            : null;

    /// <summary>
    /// The game is taking us from one zone to another. It has two flags for that, and either is enough.
    /// </summary>
    public bool Loading => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];

    /// <summary>
    /// Whether nearby voice rests here, see <see cref="DutyRule"/>. It is known behind a loading screen, too, by the
    /// next zone or by a flag. Whoever only waits in the queue for a duty isn't bound to one.
    /// </summary>
    public NearbyPause Pause =>
        client.TerritoryType is > 0 and var zone
            ? DutyRule.Of(
                AboutZone(zone).Listed,
                condition[ConditionFlag.BoundByDuty]
                    || condition[ConditionFlag.BoundByDuty56]
                    || condition[ConditionFlag.BoundByDuty95],
                client.IsPvPExcludingDen
            )
            : NearbyPause.None;

    /// <summary>
    /// The place we are in, or null while that isn't certain. Behind a loading screen it never is: the character is
    /// already in the next zone then, and some of what the game says is still about the last one.
    /// </summary>
    public unsafe GameLocation? Location()
    {
        var (zone, world) = (client.TerritoryType, player.CurrentWorld.RowId);
        if (
            Loading
            || zone == 0
            || world == 0
            || World(world) is not { Length: > 0 } worldName
            || objects.LocalPlayer is not { } me
        )
            return null;
        var (listed, name, size) = AboutZone(zone);
        var copy = OurCopy();
        string Named(string more) => more == "" ? $"{name} ({worldName})" : $"{name} ({worldName}, {more})";
        var here = new GameLocation(
            world,
            zone,
            copy ?? 0,
            IsDuty: false,
            House: null,
            Ward: null,
            Division: null,
            Named(copy > 0 ? $"instance {copy}" : "")
        )
        {
            Pause = Pause,
        };

        // Whoever has the rooms of a house or the workshop of a company around them is in there, whatever kind of zone
        // the game's list calls it.
        var housing = HousingManager.StaticAddressPointers.ppInstance == null ? null : HousingManager.Instance();
        var workshop = housing != null && InWorkshop(housing);
        var inDistrict =
            listed is { Use: ZoneUse.HousingOutdoor or ZoneUse.HousingIndoor }
            || workshop
            || (housing != null && housing->IndoorTerritory != null);

        // Here our game can't tell copies of the zone apart, and IsDuty says so.
        if (!inDistrict && listed is not { IsOnePlace: true })
            return here with { IsDuty = true, Label = copy > 0 ? here.Label : Named("this duty") };

        // The same zone is there on every world and in every copy, so from here on both have to be certain. The game
        // keeps our world in two places, and after a journey to another one either of them could be late.
        if (copy == null || me.CurrentWorld.RowId != world)
            return null;
        if (!inDistrict)
            return here;

        // After a patch ClientStructs may miss one of these functions, and calling that one can end the game.
        if (
            housing == null
            || Found.GetCurrentIndoorHouseId == null
            || Found.GetCurrentWard == null
            || Found.GetCurrentDivision == null
        )
            return null;

        // The number also says the world and the district of the house. With another world it is from somewhere else.
        // With none it is still right if it says the district: the name of the place has our world in it anyway, but
        // not the district.
        var house = HouseAround(housing);
        if (house.WorldId == world || (house.WorldId == 0 && District(house.TerritoryTypeId) >= 0))
            return here with
            {
                House = house,
                Label = Named("this house"),
                Size = size,
                Inside = housing->IndoorTerritory != null && !workshop,
                GameFloor = housing->IndoorTerritory == null ? null : housing->IndoorTerritory->CurrentFloor,
            };

        // With neither a house nor a ward the game's housing data hasn't arrived yet, and every ward of the district
        // would have the same name. Inside, a ward alone is no better: all houses of one size in it are the same zone,
        // and so are all its workshops.
        int ward = housing->GetCurrentWard();
        int half = housing->GetCurrentDivision();
        if (ward < 0 || workshop || listed is not { Use: ZoneUse.HousingOutdoor })
            return null;
        var (plot, offPlots) = OurYard(housing, ward);
        return here with
        {
            Ward = ward,
            Division = half is 1 or 2 ? half : null,
            Plot = plot,
            OffPlots = offPlots,
            Label = Named($"ward {ward + 1}"),
        };
    }

    /// <summary>
    /// The address that a venue here would have: the one of the house around us, whatever room of it we are in, or of
    /// the house whose plot we stand on. Null if there is none, and also as long as it isn't certain.
    /// </summary>
    public unsafe VenueAddress? Address()
    {
        var housing = HousingManager.StaticAddressPointers.ppInstance == null ? null : HousingManager.Instance();
        if (
            Loading
            || housing == null
            || Found.GetCurrentWard == null
            || Found.GetCurrentPlot == null
            || Found.GetCurrentIndoorHouseId == null
        )
            return null;
        if (
            player.CurrentWorld is not { IsValid: true, RowId: var world }
            || objects.LocalPlayer?.CurrentWorld.RowId != world
        )
            return null; // as certain as for the name of the place
        var zone = client.TerritoryType;

        // An address needs no more than the ward and the plot. So it doesn't matter here whether the game's number for
        // the house on that plot is the right one.
        if (AboutZone(zone).Listed is { Use: ZoneUse.HousingOutdoor })
            return HouseAddress.OnPlot(world, District(zone), housing->GetCurrentWard(), housing->GetCurrentPlot());

        // The world of the house is in its number, too. If that isn't ours, we are in no house, or the number is none
        // to go by.
        var house = HouseAround(housing);
        if (house.WorldId != world)
            return null;

        // The number also says in which zone the house stands. The rooms don't always: those of a house that was
        // redecorated can be a zone that is in no district at all.
        return HouseAddress.Inside(
            world,
            District(house.TerritoryTypeId) is >= 0 and var stands ? stands : District(zone),
            house
        );
    }

    /// <summary>
    /// What the game's own lists say of a zone: what it is for, which duties are played in it, what it is called in the
    /// language of the game, and which house it is the inside of. Listed is null if it isn't in them.
    /// </summary>
    private (ListedZone? Listed, string Name, HouseSize Size) AboutZone(uint zone)
    {
        if (lastZone.Id != zone)
        {
            var known = data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row);
            var name = known ? row.PlaceName.ValueNullable?.Name.ExtractText() : null;
            var listed = known ? Listed(row) : null;
            // as for the district, the name only counts for zones that are there for housing
            var size = listed is { Use: ZoneUse.HousingIndoor }
                ? HouseAddress.Size(row.Name.ExtractText())
                : HouseSize.None;
            lastZone = (zone, listed, string.IsNullOrEmpty(name) ? $"Zone {zone}" : name, size);
        }
        return (lastZone.Listed, lastZone.Name, lastZone.Size);
    }

    private ListedZone Listed(TerritoryType zone) =>
        ListedZone.From(
            zone.RowId,
            zone.TerritoryIntendedUse.RowId,
            zone.ExclusiveType,
            zone.IsPvpZone,
            zone.ContentFinderCondition.RowId,
            data.GetExcelSheet<ContentFinderCondition>()
                .Select(d => (d.RowId, d.TerritoryType.RowId, new ListedDuty(d.ContentType.RowId, d.PvP)))
        );

    /// <summary>
    /// The district a zone is in, as <see cref="VenueAddress.Districts"/> counts them, or -1. It goes by the name in
    /// the game's files, which is the same in every language. The rooms of an inn, for example, can have one that looks
    /// just like it, so it only counts for zones that are there for housing.
    /// </summary>
    private int District(uint zone) =>
        data.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row)
        && (ZoneUse)row.TerritoryIntendedUse.RowId is ZoneUse.HousingOutdoor or ZoneUse.HousingIndoor
            ? HouseAddress.District(row.Name.ExtractText())
            : -1;

    /// <summary>
    /// Which copy of the zone we are in, when it is so crowded that the game has opened several. 0 if it isn't divided:
    /// the number of the last zone may still be around then. Null if that isn't certain, because the game's data wasn't
    /// found after a patch, or because the game and Dalamud have different numbers.
    /// </summary>
    private unsafe uint? OurCopy()
    {
        if (UIState.StaticAddressPointers.pInstance == null)
            return null;
        ref var copies = ref UIState.Instance()->PublicInstance;
        return !copies.IsInstancedArea() ? 0
            : copies.InstanceId == client.Instance ? copies.InstanceId
            : null;
    }

    /// <summary>
    /// Whether we are in the workshop of a company. It has to be what the game has around us at the moment, because the
    /// one we were in last could still be there.
    /// </summary>
    private static unsafe bool InWorkshop(HousingManager* housing) =>
        housing->CurrentTerritory != null && housing->CurrentTerritory == housing->WorkshopTerritory;

    /// <summary>
    /// The game's number for the house around us, whatever room of it we are in. If there is none all its bits are set,
    /// so it has no world in it that we could be on. The game's function doesn't speak for the workshop of a company,
    /// so there the number comes from the workshop itself. Whoever asks has looked before whether that function is
    /// there.
    /// </summary>
    private static unsafe HouseId HouseAround(HousingManager* housing) =>
        InWorkshop(housing) ? housing->WorkshopTerritory->HouseId : housing->GetCurrentIndoorHouseId();

    /// <summary>
    /// The house on whose plot we stand, or that we stand on none. Neither of the two if the game doesn't say, or if
    /// its number can't be the one of this plot: on the street the music of a venue ends, and where we don't know it
    /// mustn't.
    /// </summary>
    private static unsafe (ulong? Plot, bool OffPlots) OurYard(HousingManager* housing, int ward)
    {
        if (Found.GetCurrentPlot == null || Found.GetCurrentHouseId == null)
            return (null, false);
        int plot = housing->GetCurrentPlot();
        return plot < 0 ? (null, true) : (HouseNumber.OnPlot(housing->GetCurrentHouseId(), plot, ward), false);
    }
}
