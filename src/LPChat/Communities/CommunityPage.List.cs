// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The list of venues or groups: joining, creating, getting one back, the player's own order, and bans.
/// </summary>
internal sealed partial class CommunityPage
{
    private int listLastFrame; // the frame the list was drawn in last

    private void DrawList(VoiceStatus status)
    {
        const string Join = "Join with a code";
        var (ready, isGroup, communities) = (
            status.Calls.Line == VoiceState.Connected,
            kind == CommunityKind.Group,
            InOrder(status.Communities.List)
        );
        Theme.Head(
            isGroup ? "Groups" : "Venues",
            isGroup
                ? "Private voice for friends, your Free Company or your static."
                : "Voice rooms for clubs, taverns and events.",
            Theme.ButtonWide(Join) + Theme.Px(8) + Theme.ButtonWide(createLabel)
        );
        if (Theme.Button("join-box", Join))
            openBox = openBox == "join" ? "" : "join";
        Theme.Beside(Theme.ButtonWide(createLabel));
        if (Theme.Button("make-box", createLabel, Kind.Go))
            openBox = openBox == "make" ? "" : "make";
        Theme.Done();
        // The preview closes with its box, without a connection, and when the player was elsewhere. The typed code
        // stays.
        if (openBox is not ("join" or "invite") || !ready || lastFrame - listLastFrame > 1)
            joining.Close();
        if (openBox == "join" && joining.Invite != null)
            joining.Close(); // they want to type a code now
        if (openBox == "invite" && !joining.Busy)
        {
            if (!joining.Open)
                openBox = "";
            else if (status.Invites.Waiting.All(i => i.Id != joining.Invite?.Id))
            {
                openBox = "";
                shared.Say(Texts.InviteOver, true);
            }
        }
        listLastFrame = lastFrame;
        switch (openBox)
        {
            case "join" or "invite" when joining.Open:
                joining.Draw(id => (awaitedId, joinCode, openBox) = (id, "", ""), () => openBox = "");
                break;
            case "join":
                Theme.Box();
                Theme.BoxHead(Join);
                Theme.Words($"Ask the {noun}'s owner for its code.", Theme.Dim);
                Theme.Gap(10);
                if (Theme.Ask("venue-code", "Code", ref joinCode, 64, "Next", ready && !joining.Busy, empty: true))
                {
                    if (joinCode.Trim() == "")
                        shared.Say("Type the code first.", true);
                    else
                        joining.Ask(joinCode);
                }
                Theme.Gap(10);
                if (
                    Theme.Link(
                        "recover-box",
                        Theme.Short(Theme.Room, $"I lost my {noun} and have a recovery code", "I have a recovery code")
                    )
                )
                    openBox = "recover";
                Theme.EndBox();
                break;
            case "make":
                Theme.Box();
                Theme.BoxHead(createLabel);
                Theme.Words(
                    $"{(isGroup ? "Only people you invite can find it." : "You can add channels, staff and a DJ booth after this.")} It stays until you delete it, even when nobody is in it.",
                    Theme.Dim
                );
                Theme.Gap(10);
                if (Theme.Ask("venue-name", isGroup ? "Group name" : "Venue name", ref newName, 40, "Create", ready))
                    Then(voice.Communities.Create(newName, kind), () => (newName, openBox) = ("", ""));
                Theme.EndBox();
                break;
            case "recover":
                Theme.Box();
                Theme.BoxHead($"Get a {noun} back");
                Theme.Words(
                    $"The recovery code you saved makes you the owner again: if this PC lost its settings, or somebody got into your account and took your {noun}.",
                    Theme.Dim
                );
                Theme.Gap(10);
                if (Theme.Ask("recovery-code", "Recovery code", ref recoveryCode, 64, "Get it back", ready))
                    Then(voice.Communities.Recover(recoveryCode, id => awaitedId = id), () =>
                        (recoveryCode, openBox) = ("", "")
                    );
                Theme.EndBox();
                break;
        }
        if (communities.Count == 0)
        {
            Theme.Words(
                ready
                    ? $"You aren't in a {noun} yet. Join one with its code, or create your own."
                    : $"Your {noun}s show once you're connected.",
                Theme.Dim
            );
            Theme.Gap(10);
        }
        else
            DrawRows(communities);
        DrawBans([.. status.Communities.Bans.Where(b => b.Kind == kind)], below: communities.Count > 0);
        history.DrawDeleted(status.Communities.Deleted, ready);
    }

    /// <summary>The ones of this page in the player's own order, new ones first.</summary>
    private List<CommunityView> InOrder(IReadOnlyList<CommunityView> communities) =>
        [.. communities.Where(v => v.Kind == kind).OrderBy(v => settings.VenueOrder.IndexOf(v.Id))];

    /// <summary>The up and down arrow keys move a line of this list right now, so the game doesn't get them.</summary>
    public bool MovesLines => Environment.TickCount64 - lineKeysAt < 250;

    private void MoveLine(List<CommunityView> communities, int from, int to)
    {
        var moved = communities[from];
        communities.RemoveAt(from);
        communities.Insert(to, moved);
        var ids = communities.Select(v => v.Id).ToList();
        // the others belong to the other page or another voice server, and stay as they are
        settings.VenueOrder = [.. ids, .. settings.VenueOrder.Except(ids).Take(500)];
    }

    /// <summary>
    /// Moves the line whose dots were pressed last with the arrow keys, until something else is clicked or the mouse
    /// leaves the window.
    /// </summary>
    private void MoveByKeys(List<CommunityView> communities, Vector2 start, float rowHeight)
    {
        if (
            ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            || ImGui.IsMouseClicked(ImGuiMouseButton.Right)
            || !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            || !ImGui.IsWindowHovered(
                ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem
            )
        )
            pickedLine = null;
        var from = communities.FindIndex(v => v.Id == pickedLine);
        if (from < 0 || communities.Count < 2 || draggedLine != null || shared.Chatting || ImGui.GetIO().KeyAlt)
            return; // with Alt they go back and forward
        lineKeysAt = Environment.TickCount64;
        var to =
            from + (ImGui.IsKeyPressed(ImGuiKey.DownArrow) ? 1 : 0) - (ImGui.IsKeyPressed(ImGuiKey.UpArrow) ? 1 : 0);
        if (to == from || to < 0 || to >= communities.Count)
            return;
        MoveLine(communities, from, to);
        shared.Save();
        // Keep it in view.
        var (top, bottom) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight());
        var lineTop = start.Y + to * rowHeight;
        if (lineTop < top)
            ImGui.SetScrollY(ImGui.GetScrollY() + lineTop - top);
        else if (lineTop + rowHeight > bottom)
            ImGui.SetScrollY(ImGui.GetScrollY() + lineTop + rowHeight - bottom);
    }

    private void DrawRows(List<CommunityView> communities)
    {
        var (start, rowHeight) = (ImGui.GetCursorScreenPos(), Theme.RowHigh);
        MoveByKeys(communities, start, rowHeight);
        if (draggedLine != null)
        {
            // The line follows the mouse, and the others make room as soon as it is over them.
            var from = communities.FindIndex(v => v.Id == draggedLine);
            var to = Math.Clamp((int)((ImGui.GetIO().MousePos.Y - start.Y) / rowHeight), 0, communities.Count - 1);
            if (from >= 0 && from != to)
                MoveLine(communities, from, to);
        }
        var isHeld = false;
        (CommunityView Community, float Width)? ghost = null;
        Theme.Rows(communities.Count, (i, at, full) =>
        {
            var community = communities[i];
            ImGui.PushID(community.Id); // a press stays with the community while its line moves
            if (draggedLine == community.Id)
                ghost = (community, full);
            DrawRow(community, at, full, draggedLine == community.Id, false);
            if (draggedLine == null && Theme.RightClicked(at, new(full, rowHeight)))
                shared.OpenMenu(m => shared.Menus.Venue(m, community.Id));
            ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(2), (rowHeight - Theme.Px(44)) / 2));
            Theme.Hit("grip " + community.Name, new(Theme.Px(26), Theme.Px(44)));
            if (draggedLine != community.Id)
                Dots(
                    at,
                    draggedLine == null && ImGui.IsItemHovered(),
                    draggedLine == null && pickedLine == community.Id && communities.Count > 1
                );
            if (ImGui.IsItemHovered() || ImGui.IsItemActive())
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
            if (communities.Count > 1)
                Theme.Tip(
                    draggedLine != null ? ""
                    : pickedLine == community.Id ? "The up and down arrow keys move it too."
                    : "Drag to reorder"
                );
            if (ImGui.IsItemActivated())
                (draggedLine, pickedLine, gripOffset) = (community.Id, community.Id, ImGui.GetIO().MousePos.Y - at.Y);
            isHeld |= ImGui.IsItemActive();
            ImGui.PopID();
        });
        if (ghost is var (ghostCommunity, width))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.72f);
            DrawRow(
                ghostCommunity,
                new(
                    start.X,
                    Math.Clamp(
                        ImGui.GetIO().MousePos.Y - gripOffset,
                        start.Y - rowHeight / 2,
                        start.Y + rowHeight * (communities.Count - 0.5f)
                    )
                ),
                width,
                false,
                true
            );
            ImGui.PopStyleVar();
        }
        if (draggedLine != null && !isHeld)
        {
            draggedLine = null;
            shared.Save();
        }
    }

    /// <summary>The dots that a line is moved by. Picked: the arrow keys move this line.</summary>
    private static void Dots(Vector2 at, bool hovered, bool picked)
    {
        var (draw, spot, size) = (
            ImGui.GetWindowDrawList(),
            at + new Vector2(Theme.Px(2), (Theme.RowHigh - Theme.Px(44)) / 2),
            new Vector2(Theme.Px(26), Theme.Px(44))
        );
        if (hovered || picked)
            draw.AddRectFilled(spot, spot + size, Theme.U32(picked ? Theme.Up2 : Theme.Up), Theme.Px(5));
        Icons.Draw(
            draw,
            Icon.Grip,
            spot + (size - new Vector2(Theme.Px(20))) / 2,
            Theme.Px(20),
            hovered || picked ? Theme.Gold : Theme.GripDots,
            3.2f
        );
    }

    /// <summary>
    /// The ones we are banned from, or were until now. They can't be opened, only taken off the list.
    /// </summary>
    private void DrawBans(IReadOnlyList<BannedFrom> bans, bool below)
    {
        if (bans.Count == 0)
            return;
        // the first of these shares the line below the last row of the list
        if (below)
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 1);
        Theme.Rows(bans.Count, (i, at, full) =>
        {
            var (ban, height, left) = (bans[i], Theme.RowHigh, Theme.Px(2 + 26 + 9 + 10 + 9));
            ImGui.PushID(ban.Id);
            Theme.Status(at + new Vector2(Theme.Px(2 + 26 + 9 + 5), height / 2), Theme.Px(5), Theme.Idle);
            Theme.Words2(
                "banned-from " + ban.Name,
                at + new Vector2(left, Theme.Px(3)),
                full - left - Theme.Px(38),
                height - Theme.Px(6),
                ban.Name,
                ban.Over ? "You can join again with the code" : Texts.Banned(ban.Until, kind),
                arrow: false,
                moreColor: ban.Over ? null : Theme.Red,
                click: false
            );
            ImGui.SetCursorScreenPos(new(at.X + full - Theme.Px(32), at.Y + (height - Theme.Px(34)) / 2));
            if (Theme.Ico("hide-ban " + ban.Name, Icon.X, Theme.Dim, "Remove from this list"))
                voice.Communities.HideBan(ban);
            ImGui.PopID();
        });
    }

    private void DrawRow(CommunityView community, Vector2 at, float full, bool isLanding, bool ghost)
    {
        var (draw, height) = (ImGui.GetWindowDrawList(), Theme.RowHigh);
        if (isLanding)
        {
            Theme.Landing(at + new Vector2(Theme.Px(3)), at + new Vector2(full, height) - new Vector2(Theme.Px(3)));
            return;
        }
        if (ghost)
        {
            draw.AddRectFilled(at, at + new Vector2(full, height), Theme.U32(Theme.Up2), Theme.Px(8));
            draw.AddRect(at, at + new Vector2(full, height), Theme.U32(Theme.Gold), Theme.Px(8));
            Dots(at, false, false);
        }
        else if (
            draggedLine == null
            && ImGui.IsWindowHovered()
            && ImGui.IsMouseHoveringRect(at, at + new Vector2(full, height))
        )
            draw.AddRectFilled(at + Vector2.UnitY, at + new Vector2(full, height), Theme.U32(Theme.Up));
        var inside = community.Channels.Sum(c => c.Count);
        Theme.Status(
            at + new Vector2(Theme.Px(2 + 26 + 9 + 5), height / 2),
            Theme.Px(5),
            inside > 0 ? Theme.Live : Theme.Idle
        );
        var left = Theme.Px(2 + 26 + 9 + 10 + 9);
        var textWidth = full - left - Theme.Px(30);
        Icons.Draw(
            draw,
            Icon.Go,
            at + new Vector2(full - Theme.Px(24), (height - Theme.Px(20)) / 2),
            Theme.Px(20),
            Theme.Dim
        );
        var news = shared.Now.Communities.NewRoles.GetValueOrDefault(community.Id);
        if (Texts.NeedStaff(community) is { Length: > 0 } needed)
            news = needed;
        else if (news != null)
            news = Texts.NewRole(news);
        var (hoursText, leadLength, good) = VenueHours.LineOf(community, DateTimeOffset.UtcNow);
        var details = news
            ?? $"{(hoursText == "" ? "" : hoursText + " \u00b7 ")}{(inside > 0 ? $"{inside} in voice" : "Empty")} \u00b7 {Marks.Name(community.Me, community)}";
        var (first, color) =
            news != null ? (details, Theme.Gold)
            : leadLength > 0 ? (details[..leadLength], good ? Theme.Live : Theme.Off)
            : (details, Theme.Dim);
        var rest = details[first.Length..];
        var look = community.Page.Look;
        using var _ = Theme.Inked(NameColor.First(look)); // the name is all that has the color of text
        if (ghost)
        {
            var y = at.Y + (height - Theme.High(Size.Normal) - Theme.High(Size.Small)) / 2;
            PlaceName.Put(new(at.X + left, y), textWidth, community.Name, look);
            Theme.PutCut(new(at.X + left, y + Theme.High(Size.Normal)), textWidth, first, color, rest, Theme.Dim);
        }
        else if (
            Theme.Words2(
                "venue " + community.Name,
                at + new Vector2(left, Theme.Px(3)),
                textWidth,
                height - Theme.Px(6),
                community.Name,
                first,
                arrow: false,
                moreColor: color,
                tail: rest,
                tailColor: Theme.Dim,
                look: look
            )
        )
            shared.Venue = community.Id;
        else if (ImGui.IsItemHovered() && shared.Game.Worlds().Words(community.Page.Address) is { Length: > 0 } address)
        {
            // A line that is cut off already shows its full text in a tip, and this goes below it.
            var isCut = MathF.Max(PlaceName.Wide(community.Name, look), Theme.Wide(details, Size.Small)) > textWidth;
            Theme.ShowTip(
                string.Join(
                    '\n',
                    (
                        (string[])[isCut ? "" : community.Name, string.Join(" \u00b7 ", community.Page.Tags), address]
                    ).Where(x => x != "")
                )
            );
        }
    }
}
