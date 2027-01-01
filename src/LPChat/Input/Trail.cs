// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Back and forward, with the side buttons of the mouse or Alt and an arrow, while the mouse is over the window. Only
/// where the player looked is kept: going back never enters or leaves voice, and does nothing once more. It lasts until
/// the game is closed.
/// </summary>
internal sealed class Trail(Shared shared, Func<CommunityPage?> communityPage)
{
    private readonly record struct Step(Page Page, string Section, string? Venue, int Tab);

    private const int Most = 50;
    private readonly List<Step> steps = [];
    private int at = -1;
    private long? altAt;

    /// <summary>
    /// Alt is down while the mouse is over the window and nobody types there. So the arrows are for us, and the game
    /// doesn't get them: it turns the camera with them.
    /// </summary>
    public bool TakesArrows => Environment.TickCount64 - altAt < 250;

    private Step Now =>
        communityPage() is { } page && shared.Venue != null
            ? new(shared.Page, "", shared.Venue, page.ShownTab)
            : new(shared.Page, shared.Section, null, 0);

    /// <summary>Once for each picture of the window. Going somewhere new drops what was ahead.</summary>
    public void Note()
    {
        var now = Now;
        if (at >= 0 && steps[at] == now)
            return;
        steps.RemoveRange(at + 1, steps.Count - at - 1);
        steps.Add(now);
        if (steps.Count > Most)
            steps.RemoveAt(0);
        at = steps.Count - 1;
    }

    /// <summary>
    /// Goes back or forward if the mouse or the keyboard says so. Capturing: a talk key is being chosen. A side button
    /// that is one of the player's talk keys does nothing here.
    /// </summary>
    public void Look(bool capturing)
    {
        if (
            capturing
            || !ImGui.IsWindowHovered(
                ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem
            )
        )
            return;
        var io = ImGui.GetIO();
        var arrows = io is { KeyAlt: true, WantTextInput: false };
        if (arrows)
            altAt = Environment.TickCount64;
        if (
            (ImGui.IsMouseClicked((ImGuiMouseButton)3) && Free(5))
            || (arrows && ImGui.IsKeyPressed(ImGuiKey.LeftArrow, false))
        )
            Go(-1);
        else if (
            (ImGui.IsMouseClicked((ImGuiMouseButton)4) && Free(6))
            || (arrows && ImGui.IsKeyPressed(ImGuiKey.RightArrow, false))
        )
            Go(1);
    }

    private bool Free(int button) => KeyPicker.All(shared.Settings).All(key => TalkKey.Key(key) != button);

    private void Go(int way)
    {
        shared.Menu.Close();
        if (shared.Card.Open)
        {
            shared.Card.Close();
            if (way < 0)
                return;
        }
        if (at + way < 0 || at + way >= steps.Count)
            return;
        if (shared.Unsaved.Stays("step " + way, () => Go(way)))
            return;
        var step = steps[at += way];
        shared.Go(step.Page, step.Section);
        communityPage()?.Show(shared.Now.Communities.Find(step.Venue)?.Id, step.Tab);
        steps[at] = Now; // a venue that is gone meanwhile is its list from now on
    }
}
