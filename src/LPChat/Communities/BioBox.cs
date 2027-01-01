// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>
/// The bio of a venue or group: all of it in a box of about four lines, which scrolls if there are more. How high it is
/// depends only on the text and the room, so nothing around it ever moves. The same for a player, with a number of
/// lines of its own.
/// </summary>
internal sealed class BioBox(string id, int lines = 0)
{
    private const float Most = 6.1f; // times the size of the letters
    private string shown = "";
    private int lastFrame; // the frame it was drawn in last

    public void Draw(string bio)
    {
        if (bio == "")
            return;
        var previousFrame = lastFrame;
        // another one, or it was away in between: then it begins at its top
        var anew = (lastFrame = ImGui.GetFrameCount()) - previousFrame > 1 || shown != bio;
        shown = bio;
        var width = MathF.Min(Theme.Room, Theme.Txt(60 * 8.6f)); // as wide as any text
        var most = lines > 0 ? lines * Theme.High(Size.Normal) : Theme.Px(Most * Theme.Of(Size.Normal));
        if (Theme.WrappedHigh(bio, Size.Normal, width) <= most)
        {
            Theme.Words(bio, width: width);
            return;
        }
        if (ImGui.BeginChild(id, new(width, most), false))
        {
            if (anew)
                ImGui.SetScrollY(0);
            Theme.Words(bio, width: width - Theme.ScrollbarRoom - Theme.Px(4)); // the scrollbar stands beside it
            if (lines > 0)
                PassWheel(new(width - Theme.ScrollbarRoom, most));
        }
        ImGui.EndChild();
        Theme.Trace(id, false);
    }

    /// <summary>
    /// Once a text is at its end, the mouse wheel goes on with what is around it. ImGui doesn't do that by itself, so
    /// here the wheel isn't for ImGui: it leaves that to whatever the mouse was on in the frame before, if that says
    /// so.
    /// </summary>
    private static unsafe void PassWheel(Vector2 size)
    {
        ImGui.SetCursorScreenPos(ImGui.GetWindowPos());
        ImGui.InvisibleButton("wheel", size);
        ImGuiContext* context = ImGui.GetCurrentContext().Handle;
        // whoever scrolls the page while this comes under the mouse goes on scrolling the page
        if (!ImGui.IsItemHovered() || context->WheelingWindow != null)
            return;
        var ours = context->HoveredIdPreviousFrameUsingMouseWheel != 0;
        context->HoveredIdUsingMouseWheel = 1;
        var turn = ImGui.GetIO().MouseWheel;
        if (turn == 0 || !ours)
            return;
        for (var window = context->CurrentWindow; window != null; window = window->ParentWindow)
        {
            var (at, end) = (window->Scroll.Y, window->ScrollMax.Y);
            if (window->Flags.HasFlag(ImGuiWindowFlags.NoScrollWithMouse) || (turn > 0 ? at <= 0 : at >= end))
                continue;
            var step = MathF.Min(5 * ImGui.GetFontSize(), 0.67f * (window->InnerRect.Max.Y - window->InnerRect.Min.Y));
            ImGuiP.SetScrollY((ImGuiWindowPtr)window, at - turn * MathF.Floor(step));
            return;
        }
    }
}
