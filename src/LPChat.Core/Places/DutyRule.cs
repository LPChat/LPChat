// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// What a zone is for, by its number in the game's list (TerritoryIntendedUse). Only those that decide something are
/// named here.
/// </summary>
public enum ZoneUse : uint
{
    Town = 0,
    Overworld = 1,
    WaitingRoom = 12,
    HousingOutdoor = 13,
    HousingIndoor = 14,
    Frontline = 18,
    GoldSaucer = 23,
    FirstDiadem = 26,
    CrystallineConflict = 28,
    Seasonal = 34,
    Battlehall = 35,
    CustomMatch = 37,
    DiademHunt = 38,
    RivalWings = 39,
    Eureka = 41,
    CalamityRetold = 43,
    LeapOfFaith = 44,
    OceanFishing = 46,
    Diadem = 47,
    Bozja = 48,
    Island = 49,
    CosmicExploration = 60,
    OccultCrescent = 61,
}

/// <summary>
/// One line of the game's list of duties (ContentFinderCondition). Kind: what sort of duty it is (ContentType). PvP:
/// players against each other, which the list also says of games like Triple Triad.
/// </summary>
public readonly record struct ListedDuty(uint Kind, bool PvP)
{
    private const uint Matches = 6;
    private const uint Gathering = 16;
    private const uint Crafting = 17;
    private const uint GoldSaucer = 19;

    /// <summary>
    /// One team against another. If the two columns don't agree it counts as that, except in the Gold Saucer, where
    /// nobody fights.
    /// </summary>
    public bool IsMatch => Kind == Matches || (PvP && Kind != GoldSaucer);

    /// <summary>
    /// Whether a group fights the game's own enemies in it: dungeons, trials, raids and the like. Null: the kind
    /// doesn't say.
    /// </summary>
    internal bool? IsFight =>
        Kind switch
        {
            Gathering or Crafting or GoldSaucer => false,
            >= 2 and <= 5 or 7 or 9 or 20 or 21 or 27 or 28 or 29 or 30 or 37 or 39 => true,
            _ => null,
        };
}

/// <summary>
/// One line of the game's list of zones (TerritoryType). Own: the game opens it for one group at a time
/// (ExclusiveType). ForPvP: IsPvpZone. Duties: every duty that is played there.
/// </summary>
public sealed record ListedZone(ZoneUse Use, bool Own, bool ForPvP, IReadOnlyList<ListedDuty> Duties)
{
    /// <summary>
    /// From the columns of both lists. Duty: the one that the zone's own line names. Many name none, so the duties that
    /// name the zone count as well. All: every duty there is, with its number and its zone.
    /// </summary>
    public static ListedZone From(
        uint zone,
        uint use,
        uint exclusive,
        bool forPvP,
        uint duty,
        IEnumerable<(uint Id, uint Zone, ListedDuty Duty)> all
    ) =>
        new(
            (ZoneUse)use,
            exclusive != 0,
            forPvP,
            [.. all.Where(d => d.Id != 0 && (d.Zone == zone || d.Id == duty)).Select(d => d.Duty)]
        );

    public bool HasDuty => Own || Duties.Count > 0;

    /// <summary>
    /// Whoever is in this zone, on our world and in our copy of it, is where we are. Many groups can be in the same
    /// duty at once, and the game doesn't tell them apart, so every other zone counts as a duty here.
    /// </summary>
    public bool IsOnePlace =>
        Use is ZoneUse.Town or ZoneUse.Overworld or ZoneUse.WaitingRoom or ZoneUse.GoldSaucer && !HasDuty;

    /// <summary>An open place where people may duel. No other zone for PvP is one.</summary>
    private bool IsWolvesDen => Use == ZoneUse.Overworld && ForPvP && !HasDuty;

    /// <summary>One team plays against another here. Each column is enough by itself.</summary>
    internal bool IsMatch =>
        Use is ZoneUse.Frontline or ZoneUse.CrystallineConflict or ZoneUse.CustomMatch or ZoneUse.RivalWings
        || (ForPvP && !IsWolvesDen)
        || Duties.Any(d => d.IsMatch);

    /// <summary>
    /// Cosmic Exploration, but for a fight in a zone of its own. Whatever the lists have in the open zone, nearby voice
    /// goes on unless they call it a fight. In a zone for one group it only does if they say that nobody fights there.
    /// </summary>
    private bool IsCosmic =>
        Use == ZoneUse.CosmicExploration
        && (Own ? Duties.Count > 0 && Duties.All(d => d.IsFight == false) : Duties.All(d => d.IsFight != true));

    /// <summary>
    /// People meet here, or do something together for fun, so nearby voice goes on, whatever the lists and the flags
    /// for being bound say. They can be set for a duel, a GATE on the open floor, or something that is going on around
    /// everybody.
    /// </summary>
    internal bool StaysOn =>
        Use
            is ZoneUse.Eureka
                or ZoneUse.Bozja
                or ZoneUse.OccultCrescent
                or ZoneUse.Diadem
                or ZoneUse.FirstDiadem
                or ZoneUse.DiademHunt
                or ZoneUse.OceanFishing
                or ZoneUse.Seasonal
                or ZoneUse.CalamityRetold
                or ZoneUse.Battlehall
                or ZoneUse.LeapOfFaith
        || IsWolvesDen
        || IsCosmic
        || (Use is ZoneUse.GoldSaucer or ZoneUse.Island && !HasDuty);
}

/// <summary>
/// Whether nearby voice rests in a zone, by the game's own lists and flags and never by a name.
/// </summary>
public static class DutyRule
{
    /// <summary>
    /// Zone: null if it isn't in the game's list, which then counts as a match. Bound: one of the game's flags for
    /// being bound to a duty is set. InPvP: the game says that this is PvP, and doesn't mean Wolves' Den Pier. Lists
    /// and flags don't change at the same moment, so each of them is enough by itself.
    /// </summary>
    public static NearbyPause Of(ListedZone? zone, bool bound, bool inPvP) =>
        zone == null || inPvP || zone.IsMatch ? NearbyPause.PvP
        : zone.StaysOn ? NearbyPause.None
        : zone.HasDuty || bound ? NearbyPause.Duty
        : NearbyPause.None;
}
