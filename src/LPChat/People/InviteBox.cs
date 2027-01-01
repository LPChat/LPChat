// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// An invite to a venue or group: who it is from, where to, View and Ignore. It stands above the page, or over the game
/// for a while if no page is open. One that only waits is on the page of its kind and nowhere else.
/// </summary>
internal sealed class InviteBox(Shared shared)
{
    private const int OverGameMs = 60_000;
    private const int Bubble = 40;
    private const string View = "View";
    private const string Ignore = "Ignore";
    private readonly VoiceSettings settings = shared.Settings;

    private readonly HashSet<string> viewed = []; // these only wait from then on
    private readonly Dictionary<string, long> overGame = []; // how long each was there, in ms
    private long drawnAt;

    private bool ComesUp(Invite invite) => invite.Box && !settings.DoNotDisturb && !viewed.Contains(invite.Id);

    /// <summary>Those for this page, and on every page the first one that comes up by itself.</summary>
    public IReadOnlyList<Invite> On(VoiceStatus status, Page page)
    {
        var waiting = status.Invites.Waiting;
        if (waiting.Count == 0)
            return [];
        var first = waiting.FirstOrDefault(ComesUp);
        return [.. waiting.Where(i => i == first || Shared.PageOf(i.Kind) == page)];
    }

    /// <summary>In a window of its own, one after the other. Elsewhere: a page is open, or a call is there.</summary>
    public void Draw(VoiceStatus status, bool elsewhere)
    {
        var (now, before) = (Environment.TickCount64, drawnAt);
        drawnAt = now;
        if (
            !settings.HasConsent
            || elsewhere
            || status.Invites.Waiting.FirstOrDefault(i =>
                ComesUp(i) && overGame.GetValueOrDefault(i.Id) < OverGameMs
            )
                is not { } invite
        )
            return;
        overGame[invite.Id] = overGame.GetValueOrDefault(invite.Id) + Math.Min(now - before, 100);
        Theme.Push();
        var screen = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(
            screen.Pos + screen.Size * new Vector2(0.5f, 0.08f),
            ImGuiCond.FirstUseEver,
            new(0.5f, 0)
        );
        ImGui.SetNextWindowSize(new(Theme.Px(340), 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(16), Theme.Px(14)));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Card);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Gold);
        var visible = ImGui.Begin(
            "##lpchat-invite",
            ImGuiWindowFlags.NoDecoration
                | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoFocusOnAppearing
                | ImGuiWindowFlags.NoNav
        );
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
        if (visible)
            Content(invite, ImGui.GetCursorScreenPos(), Theme.Room);
        ImGui.End();
        Theme.Pop();
    }

    // ---- on a page ----

    private static Vector2 Pad => new(Theme.Px(12), Theme.Px(10));

    public static float High(Invite invite, float width) => Fit(invite, width - 2 * Pad.X).High + 2 * Pad.Y;

    /// <summary>With its frame. The cursor is below it then.</summary>
    public void Draw(Invite invite, Vector2 at, float width)
    {
        var (draw, size) = (ImGui.GetWindowDrawList(), new Vector2(width, High(invite, width)));
        draw.AddRectFilled(at, at + size, Theme.U32(Theme.Up), Theme.Px(10));
        draw.AddRect(at, at + size, Theme.U32(Theme.Gold), Theme.Px(10));
        Content(invite, at + Pad, width - 2 * Pad.X);
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
    }

    // ---- what is in it ----

    private static string Says(Invite invite) => $"invited you to {invite.Name}";

    /// <summary>
    /// Both names are always there in full, on as many lines as they need. The buttons go below them if there is
    /// little room.
    /// </summary>
    private static (float Words, float Text, bool Below, float High) Fit(Invite invite, float width)
    {
        var (room, buttons) = (
            width - Theme.Px(Bubble + 12),
            Theme.ButtonWide(View) + Theme.Px(8) + Theme.ButtonWide(Ignore) + Theme.Px(12)
        );
        var below = room - buttons < Theme.Txt(158);
        var words = below ? room : room - buttons;
        var text =
            Theme.WrappedHigh(Who.Name(invite.From), Size.Normal, words, bold: true)
            + Theme.WrappedHigh(Says(invite), Size.Small, words);
        var high = MathF.Max(text, Theme.Px(Bubble));
        return (words, text, below, below ? high + Theme.Px(10 + 38) : high);
    }

    private void Content(Invite invite, Vector2 at, float width)
    {
        var (words, text, below, high) = Fit(invite, width);
        var row = below ? high - Theme.Px(10 + 38) : high;
        Theme.Bubble(at + new Vector2(Theme.Px(Bubble) / 2f, row / 2), Bubble, Who.Name(invite.From));
        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(Bubble + 12), (row - text) / 2));
        ImGui.BeginGroup();
        Theme.Words(Who.Name(invite.From), width: words, bold: true);
        Theme.Words(Says(invite), Theme.Dim, Size.Small, words);
        ImGui.EndGroup();
        var buttons = Theme.ButtonWide(View) + Theme.Px(8) + Theme.ButtonWide(Ignore);
        var spot = below
            ? at + new Vector2(0, row + Theme.Px(10))
            : at + new Vector2(width - buttons, (row - Theme.Px(38)) / 2);
        ImGui.SetCursorScreenPos(spot);
        // it comes up by itself, so a click right then was meant for something else
        var seen = shared.Seen("invite " + invite.Id, invite, spot);
        if (Theme.Button("invite-view " + invite.From, View, Kind.Go, enabled: seen))
        {
            viewed.Add(invite.Id);
            shared.View(invite);
        }
        ImGui.SameLine(0, Theme.Px(8));
        if (Theme.Button("invite-ignore " + invite.From, Ignore, enabled: seen, tip: "They aren't told."))
            shared.Voice.Invites.Ignore(invite);
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(width, high));
    }
}
