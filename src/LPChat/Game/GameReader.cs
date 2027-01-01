// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using LPChat.Core;
using Lumina.Excel.Sheets;

namespace LPChat;

/// <summary>
/// What the plugin reads of the game, on the game's own thread. It only reads. Where we are is in GameReader.Place.cs,
/// who is around us in GameReader.People.cs.
/// </summary>
public sealed partial class GameReader(
    IClientState client,
    IPlayerState player,
    IObjectTable objects,
    ICondition condition,
    IDataManager data,
    IGameGui gui
)
{
    private GameWorlds? known; // they never change

    /// <summary>
    /// The worlds that players live on, with the names this game has for them. The byte behind a world's data center is
    /// its own one, see <see cref="GameWorlds.From"/>. It is read by its place, because its name in Lumina isn't the
    /// same in every version.
    /// </summary>
    public GameWorlds Worlds()
    {
        if (known != null)
            return known;
        // if a patch has changed a list so much that it can't be read, venues show no address, and everything else goes
        // on
        try
        {
            var centers = data.GetExcelSheet<WorldDCGroupType>();
            return known = GameWorlds.From(
                data.GetExcelSheet<World>()
                    .Select(w => new ListedWorld(
                        (int)w.RowId,
                        w.Name.ExtractText(),
                        w.IsPublic,
                        (int)w.DataCenter.RowId,
                        w.ExcelPage.ReadUInt8(w.RowOffset + 9)
                    )),
                id =>
                    centers.TryGetRow((uint)id, out var c)
                        ? new ListedCenter(c.Name.ExtractText(), (int)c.Region.RowId, c.IsCloud)
                        : null
            );
        }
        catch (Exception)
        {
            return known = GameWorlds.None;
        }
    }

    public bool InCutscene =>
        condition[ConditionFlag.OccupiedInCutSceneEvent]
        || condition[ConditionFlag.WatchingCutscene]
        || condition[ConditionFlag.WatchingCutscene78];

    /// <summary>
    /// One of the sixteen chat sounds. The game plays it, so nothing of the game is copied. Game thread only.
    /// </summary>
    public static void PlayChatSound(int number) => UIGlobals.PlayChatSoundEffect((uint)number);

    /// <summary>
    /// By zone as well as by flag, because the flag and the party list may not change in the same frame.
    /// </summary>
    public bool InDuty =>
        condition[ConditionFlag.BoundByDuty]
        || condition[ConditionFlag.BoundByDuty56]
        || AboutZone(client.TerritoryType).Listed is { HasDuty: true };

    private readonly Dictionary<uint, string?> worlds = []; // they never change

    private string? World(uint id) =>
        worlds.TryGetValue(id, out var name)
            ? name
            : worlds[id] = data.GetExcelSheet<World>().TryGetRow(id, out var w) ? w.Name.ExtractText() : null;

    private readonly NameBook people = new();
    private readonly NameBook members = new();
    private readonly NameBook abroad = new();

    /// <summary>Name@World of somebody the game shows. The letters are the ones Dalamud makes the name from.</summary>
    private unsafe string NameOf(IPlayerCharacter p) =>
        people.Of(
            p.ObjectIndex,
            ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)p.Address)->GetName().AsSpan(),
            p.HomeWorld.RowId,
            (p, me: this),
            static x => $"{x.p.Name.TextValue}@{x.me.World(x.p.HomeWorld.RowId)}"
        );

    private string? NameOf(ref PartyMember m, int place) => members.Of(place, m.Name, m.HomeWorld, World(m.HomeWorld));

    private string? NameOf(ref CrossRealmMember m, int place) =>
        abroad.Of(place, m.Name, (uint)m.HomeWorld, World((uint)m.HomeWorld));

    /// <summary>
    /// Everyone else in the party as Name@World. Cross-world parties live in another structure until a duty starts.
    /// </summary>
    public unsafe IReadOnlyList<string> Party()
    {
        var found = new List<string>();
        var me = CharacterName();

        void Add(string? name)
        {
            if (name != null && name != me)
                found.Add(name);
        }

        ref var group = ref GroupManager.Instance()->MainGroup;
        if (group.MemberCount > 1)
        {
            for (var i = 0; i < Math.Min((int)group.MemberCount, 8); i++)
                Add(NameOf(ref group.PartyMembers[i], i));
            return found;
        }
        var cross = InfoProxyCrossRealm.Instance();
        if (cross != null && cross->IsInCrossRealmParty && cross->LocalPlayerGroupIndex < 6)
        {
            ref var g = ref cross->CrossRealmGroups[cross->LocalPlayerGroupIndex];
            for (var i = 0; i < Math.Min((int)g.GroupMemberCount, 8); i++)
                Add(NameOf(ref g.GroupMembers[i], i));
        }
        return found;
    }

    /// <summary>
    /// What the game's party list knows of the members' lives, or null while loading, when it can still be the old one.
    /// A cross-world party outside a duty is in another structure, which has no lives at all.
    /// </summary>
    public unsafe PartyLines? PartyLife()
    {
        if (Loading)
            return null;
        ref var group = ref GroupManager.Instance()->MainGroup;
        var cross = InfoProxyCrossRealm.Instance();
        var found = new List<PartyLine>();
        for (var i = 0; i < Math.Min((int)group.MemberCount, 8); i++)
        {
            ref var m = ref group.PartyMembers[i];
            if (NameOf(ref m, i) is { } name)
                found.Add(new(name, m.CurrentHP, m.MaxHP, m.EntityId, m.TerritoryType));
        }
        return new(found, InDuty, cross != null && cross->IsInCrossRealmParty);
    }

    /// <summary>
    /// The party list as drawn this frame, or null when it is hidden. Who: also which row shows whom, by the hud agent.
    /// </summary>
    public unsafe PartyListView? PartyList(Vector2 origin, bool who)
    {
        var addon = gui.GetAddonByName<AddonPartyList>("_PartyList");
        var hud = AgentHUD.Instance();
        if (
            addon == null
            || hud == null
            || !addon->IsVisible
            || addon->RootNode == null
            || !addon->RootNode->IsVisible()
        )
            return null;
        var min = origin + new Vector2(addon->RootNode->ScreenX, addon->RootNode->ScreenY);
        var scale = addon->Scale;
        var rows = new List<PartyRow>();
        for (var i = 0; who && i < Math.Min((int)hud->PartyMemberCount, 8); i++)
        {
            ref var member = ref hud->PartyMembers[i];
            if (member.Index >= 8 || FullName(member.ContentId) is not { } name)
                continue;
            var component = addon->PartyMembers[member.Index].PartyMemberComponent;
            if (component == null || component->OwnerNode == null || !component->OwnerNode->IsVisible())
                continue;
            var node = component->OwnerNode;
            var at = origin + new Vector2(node->ScreenX, node->ScreenY);
            rows.Add(new(name, at, at + new Vector2(node->Width, node->Height) * scale));
        }
        return new(min, min + new Vector2(addon->RootNode->Width, addon->RootNode->Height) * scale, rows);
    }

    private unsafe string? FullName(ulong contentId)
    {
        if (contentId == 0)
            return null;
        ref var group = ref GroupManager.Instance()->MainGroup;
        for (var i = 0; i < Math.Min((int)group.MemberCount, 8); i++)
            if (group.PartyMembers[i].ContentId == contentId)
                return NameOf(ref group.PartyMembers[i], i);
        var cross = InfoProxyCrossRealm.Instance();
        if (cross == null || !cross->IsInCrossRealmParty || cross->LocalPlayerGroupIndex >= 6)
            return null;
        ref var g = ref cross->CrossRealmGroups[cross->LocalPlayerGroupIndex];
        for (var i = 0; i < Math.Min((int)g.GroupMemberCount, 8); i++)
            if (g.GroupMembers[i].ContentId == contentId)
                return NameOf(ref g.GroupMembers[i], i);
        return null;
    }

    /// <summary>
    /// The height of the first solid ground straight down from here, by the game's own collision, or null.
    /// </summary>
    public static float? Ground(Vector3 from, float down) =>
        BGCollisionModule.RaycastMaterialFilter(from, -Vector3.UnitY, out var hit, down) ? hit.Point.Y : null;

    /// <summary>
    /// Friends by the game's own flag. Free Company by tag plus home world, because other characters carry no company
    /// id. The tag is not shown while visiting another world.
    /// </summary>
    private Dictionary<string, Relation> ReadRelations(IPlayerCharacter self)
    {
        var found = new Dictionary<string, Relation>();
        var tag = self.CompanyTag.TextValue;
        foreach (var character in objects.OfType<IPlayerCharacter>())
        {
            if (character.Address == self.Address || !character.HomeWorld.IsValid)
                continue;
            var relation = character.StatusFlags.HasFlag(StatusFlags.Friend) ? Relation.Friend : Relation.None;
            if (tag != "" && character.CompanyTag.TextValue == tag && character.HomeWorld.RowId == self.HomeWorld.RowId)
                relation |= Relation.Company;
            if (relation != Relation.None)
                found[NameOf(character)] = relation;
        }
        return found;
    }

    /// <summary>The friend list as far as the game has loaded it, for people who are not in sight.</summary>
    public unsafe IReadOnlySet<string> Friends()
    {
        var found = new HashSet<string>();
        var list = InfoProxyFriendList.Instance();
        if (list == null || list->CharData == null)
            return found;
        foreach (ref readonly var friend in list->CharDataSpan)
            if (
                !friend.WaitingForFriendListApproval
                && friend.NameString is { Length: > 0 } name
                && World(friend.HomeWorld) is { Length: > 0 } world
            )
                found.Add($"{name}@{world}");
        return found;
    }

    /// <summary>Name@World of whoever a right-click menu is about, or null when it isn't another player.</summary>
    public string? MenuTarget(IMenuArgs args) =>
        args
            is {
                MenuType: ContextMenuType.Default,
                Target: MenuTargetDefault { TargetName: { Length: > 0 } name, TargetHomeWorld: { IsValid: true } world }
            }
        && $"{name}@{world.Value.Name.ExtractText()}" is var full
        && full != CharacterName()
            ? full
            : null;

    public static unsafe bool GameTextInputActive()
    {
        var module = RaptureAtkModule.Instance();
        return module != null && module->AtkModule.IsTextInputActive();
    }
}
