// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>
/// Closes a box that opened in place when the mouse is pressed elsewhere in the window. It is still there until the
/// button is let go: otherwise what is below it would move away under the mouse, and its click would be lost.
/// </summary>
internal sealed class Outside
{
    private string? leaving; // the box that was open when the mouse was pressed beside it
    private int lastFrame;
    private int openerAt = -1;
    private static int sparedAt = -1;

    /// <summary>
    /// Right after the control that opens the box. A press on that is none beside it: it closes the box by itself.
    /// </summary>
    public void Opener()
    {
        if (ImGui.IsItemActivated())
            openerAt = ImGui.GetFrameCount();
    }

    /// <summary>Right after something that lies over the page, where a press doesn't count either.</summary>
    public static void Spare()
    {
        if (ImGui.IsItemActivated())
            sparedAt = ImGui.GetFrameCount();
    }

    /// <summary>
    /// Right below the box, in every frame. True: it has to close now. Id: what it is open for. From: its upper left
    /// corner. Stays: a press doesn't close it now.
    /// </summary>
    public bool Closes(string id, Vector2 from, bool stays = false)
    {
        var (frame, before) = (ImGui.GetFrameCount(), lastFrame);
        lastFrame = frame;
        if (frame - before > 1 || leaving != id || (sparedAt >= 0 && frame - sparedAt <= 1))
            leaving = null;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            var to = new Vector2(from.X + Theme.Room, ImGui.GetCursorScreenPos().Y);
            // not in a list that has opened from it, in a menu or in the game
            var here = ImGui.IsWindowHovered(
                ImGuiHoveredFlags.RootAndChildWindows
                    | ImGuiHoveredFlags.NoPopupHierarchy
                    | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem
            );
            leaving =
                here
                && !stays
                && openerAt != frame
                && !Theme.OnScrollbar
                && !ImGui.IsMouseHoveringRect(from, to, false)
                    ? id
                    : null;
        }
        if (leaving == null || stays || ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return false;
        leaving = null;
        return true;
    }
}
