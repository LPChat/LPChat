// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using LPChat.Core;

namespace LPChat;

// Where the game's own windows are. Game thread only, and nothing in them is changed.
public sealed partial class GameReader
{
    private readonly List<(Vector2 Min, Vector2 Max)> windows = [];
    private int windowsAt = -1; // the frame they were read in
    private bool noWindows; // reading them failed, and it isn't tried again

    /// <summary>
    /// What windows of the game cover on the screen in this frame. Nothing if the game doesn't say where they are. The
    /// answer is always the same list, and only good for this frame.
    /// </summary>
    public IReadOnlyList<(Vector2 Min, Vector2 Max)> Windows()
    {
        var frame = ImGui.GetFrameCount();
        if (frame == windowsAt || noWindows)
            return windows;
        windowsAt = frame;
        windows.Clear();
        try
        {
            ReadWindows();
        }
        catch (Exception)
        {
            noWindows = true;
            windows.Clear();
        }
        return windows;
    }

    private unsafe void ReadWindows()
    {
        // the address itself, because Instance() throws if ClientStructs hasn't found it after a patch
        var at = AtkStage.StaticAddressPointers.ppInstance;
        var stage = at == null ? null : *at;
        if (stage == null || stage->RaptureAtkUnitManager == null || PictureSize is not { } picture)
            return;
        var origin = ImGui.GetMainViewport().Pos;
        ref var loaded = ref stage->RaptureAtkUnitManager->AllLoadedUnitsList;
        foreach (var entry in loaded.Entries[..Math.Min((int)loaded.Count, loaded.Entries.Length)])
        {
            var unit = entry.Value;
            if (unit == null || !unit->IsVisible || unit->RootNode == null || !unit->RootNode->IsVisible())
                continue;
            var framed = unit->WindowNode != null;
            if (!GameWindows.IsOne(unit->Name, framed))
                continue;
            // the frame can be smaller than all of it, and beside its corner
            var node = framed ? (AtkResNode*)unit->WindowNode : unit->RootNode;
            var covers = GameWindows.Covers(
                origin + new Vector2(node->ScreenX, node->ScreenY),
                new(node->Width, node->Height),
                unit->Scale,
                framed,
                picture
            );
            if (covers is { } there)
                windows.Add(there);
        }
    }
}
