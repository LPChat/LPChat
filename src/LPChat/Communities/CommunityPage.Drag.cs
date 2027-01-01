// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Moving somebody to another channel, for the owner and staff: by dragging the name onto it, or with the arrow keys on
/// the dots beside it. It turns nobody's microphone on, see VoiceController.Follow.
/// </summary>
internal sealed partial class CommunityPage
{
    /// <summary>
    /// A name that is being dragged. Started: the mouse went too far for a click. Cancelled: only the button is still
    /// down. Target: the channel under the mouse. ScrollRest: less than a pixel that the list still has to scroll.
    /// LastFrame: the last frame it was handled in.
    /// </summary>
    private sealed class DraggedPerson(CommunityPerson person, Vector2 start)
    {
        public readonly CommunityPerson Person = person;
        public readonly Vector2 Start = start;
        public string FromChannelId = "";
        public bool Started;
        public bool Cancelled;
        public ChannelView? Target;
        public float ScrollRest;
        public int LastFrame = ImGui.GetFrameCount();
    }

    private DraggedPerson? draggedPerson;

    // over once the channels aren't on screen any more
    private bool Dragging =>
        draggedPerson is { Started: true, Cancelled: false } dragged && ImGui.GetFrameCount() - dragged.LastFrame <= 1;

    // whose dots the mouse is on, and whom the arrow keys move since their dots were clicked or an arrow was used on
    // them
    private CommunityPerson? hoveredDots;
    private CommunityPerson? movedByKeys;

    // where the mouse was then, as long as it stays there: an arrow moves the names, and whoever is under the mouse
    // afterwards isn't meant
    private Vector2? mouseRestsAt;

    // whom the arrow keys have just moved. The next press counts once they are there
    private (string Who, string To, long Until) keyMove;
    private long personKeysAt;

    /// <summary>The up and down arrow keys move somebody right now, so the game doesn't get them.</summary>
    public bool MovesPeople => Environment.TickCount64 - personKeysAt < 250;

    private static ChannelView? ChannelOf(CommunityView community, CommunityPerson person) =>
        community.Channels.FirstOrDefault(c => c.Inside.Any(p => p.Id == person.Id));

    /// <summary>Makes the last drawn item a handle to drag this person by.</summary>
    private void DragHandle(CommunityPerson person)
    {
        if (ImGui.IsItemActivated())
            draggedPerson = new(person, ImGui.GetIO().MousePos);
    }

    /// <summary>The dots before the name of whoever can be moved.</summary>
    private void PersonDots(CommunityPerson person, string player, Vector2 at, float height)
    {
        ImGui.SetCursorScreenPos(at - new Vector2(Theme.Px(6), 0));
        if (Theme.Hit("move " + player, new(Theme.Px(19), height)) && draggedPerson is not { Started: true })
            (movedByKeys, mouseRestsAt) = (person, ImGui.GetIO().MousePos);
        DragHandle(person);
        var hovered = ImGui.IsItemHovered() && !Dragging;
        if (hovered)
        {
            hoveredDots = person;
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
            Theme.ShowTip("Drag to another channel");
        }
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Grip,
            at + new Vector2(-Theme.Px(5), (height - Theme.Px(17)) / 2),
            Theme.Px(17),
            hovered || movedByKeys?.Id == person.Id ? Theme.Gold : Theme.GripDots,
            3.2f
        );
    }

    /// <summary>
    /// Lets a name be dropped on this channel, which reaches from here to the cursor. Also on one that is locked,
    /// hidden or folded.
    /// </summary>
    private void DropOn(ChannelView channel, Vector2 from)
    {
        if (!Dragging || channel.Id == draggedPerson!.FromChannelId || channel.Visit)
            return;
        var to = new Vector2(from.X + Theme.Room, ImGui.GetCursorScreenPos().Y);
        if (
            !ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            || !ImGui.IsMouseHoveringRect(from, to)
        )
            return;
        draggedPerson.Target = channel;
        Theme.Landing(from, to);
    }

    /// <summary>Called once per frame, after all channels.</summary>
    private void UpdateDrag(CommunityView community)
    {
        MoveByArrows(community);
        if (draggedPerson is not { } dragged)
            return;
        var target = dragged.Target;
        dragged.Target = null;
        // releasing the button in another program isn't reported
        if (ImGui.GetFrameCount() - dragged.LastFrame > 1 || !PushToTalkKey.GameHasFocus())
        {
            draggedPerson = null;
            return;
        }
        dragged.LastFrame = ImGui.GetFrameCount();
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            draggedPerson = null;
            if (target != null)
                MoveTo(community, dragged.Person, target);
            return;
        }
        var mouse = ImGui.GetIO().MousePos;
        if (dragged.Cancelled || (!dragged.Started && Vector2.Distance(mouse, dragged.Start) < Theme.Px(6)))
            return;
        // the last message covers the lowest channels, and nothing can be dropped through it
        if (!dragged.Started)
            shared.Quiet();
        dragged.Started = true;
        // they have left
        if (ChannelOf(community, dragged.Person) is not { } from)
        {
            dragged.Cancelled = true;
            return;
        }
        dragged.FromChannelId = from.Id;
        ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        ScrollAtEdges(dragged, mouse.Y);
        DrawCopy(dragged.Person.Name, mouse);
    }

    private void MoveTo(CommunityView community, CommunityPerson person, ChannelView target)
    {
        unfolded[target.Id] = true; // so that they can be seen in it
        StaffActs.Move(shared, community, person, target);
    }

    /// <summary>
    /// Up and down on the dots: into the channel above or below. After a click on them the mouse can be anywhere on the
    /// page, until something else is clicked.
    /// </summary>
    private void MoveByArrows(CommunityView community)
    {
        var (hovered, now) = (hoveredDots, Environment.TickCount64);
        hoveredDots = null;
        if (hovered == null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            movedByKeys = null;
        if (mouseRestsAt is { } restedAt && Vector2.Distance(ImGui.GetIO().MousePos, restedAt) >= Theme.Px(6))
            mouseRestsAt = null;
        if (
            (mouseRestsAt != null ? movedByKeys ?? hovered : hovered ?? movedByKeys) is not { } person
            || draggedPerson != null
            || !ImGui.IsWindowHovered()
            || ImGui.GetIO().WantTextInput
            || shared.Chatting
        )
            return;
        personKeysAt = now;
        var direction =
            ImGui.IsKeyPressed(ImGuiKey.UpArrow, false) ? -1
            : ImGui.IsKeyPressed(ImGuiKey.DownArrow, false) ? 1
            : 0;
        if (
            direction == 0
            || ChannelOf(community, person) is not { } from
            || (keyMove.Who == person.Id && keyMove.To != from.Id && now < keyMove.Until)
        )
            return;
        List<ChannelView> channels = [.. community.Channels.Where(c => !c.Visit || c == from)];
        var index = channels.IndexOf(from) + direction;
        if (index < 0 || index >= channels.Count)
            return;
        (movedByKeys, mouseRestsAt, keyMove) = (
            person,
            ImGui.GetIO().MousePos,
            (person.Id, channels[index].Id, now + 3000)
        );
        MoveTo(community, person, channels[index]);
    }

    /// <summary>Scrolls near the upper or lower edge of the page, equally fast at every frame rate.</summary>
    private static void ScrollAtEdges(DraggedPerson dragged, float mouseY)
    {
        var (top, height, edge) = (ImGui.GetWindowPos().Y, ImGui.GetWindowHeight(), Theme.Px(36));
        var direction =
            mouseY < top + edge ? -1
            : mouseY > top + height - edge ? 1
            : 0;
        dragged.ScrollRest =
            direction == 0
                ? 0
                : dragged.ScrollRest + direction * Theme.Px(9) * MathF.Min(ImGui.GetIO().DeltaTime, 0.25f) / 0.016f;
        var whole = MathF.Truncate(dragged.ScrollRest);
        if (whole == 0)
            return;
        dragged.ScrollRest -= whole;
        ImGui.SetScrollY(ImGui.GetScrollY() + whole);
    }

    /// <summary>The name once more, beside the mouse and over everything.</summary>
    private static void DrawCopy(string player, Vector2 mouse)
    {
        var name = Theme.Cut(Who.Name(player), Theme.Txt(298), bold: true);
        var (size, padding, screen) = (
            new Vector2(Theme.Wide(name, bold: true), Theme.High(Size.Normal)),
            new Vector2(Theme.Px(14), Theme.Px(6)),
            ImGui.GetWindowViewport()
        );
        ImGui.SetNextWindowPos(
            new(
                MathF.Min(mouse.X + Theme.Px(10), screen.Pos.X + screen.Size.X - size.X - 2 * padding.X - Theme.Px(4)),
                mouse.Y - Theme.Px(18)
            )
        );
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, padding);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Theme.Px(8));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.Px(8));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.Up2 with { W = 0.9f });
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Gold);
        ImGui.BeginTooltip();
        Theme.Put(ImGui.GetCursorScreenPos(), name, Theme.Text, bold: true);
        ImGui.Dummy(size);
        ImGui.EndTooltip();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
    }
}
