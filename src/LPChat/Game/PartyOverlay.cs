// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

public sealed record PartyRow(string Name, Vector2 Min, Vector2 Max);

/// <summary>Where the game's party list is on screen right now, read again every frame.</summary>
public sealed record PartyListView(Vector2 Min, Vector2 Max, IReadOnlyList<PartyRow> Rows);

/// <summary>
/// The buttons for party voice above the game's party list, and beside each member who is in it a button to mute them
/// that opens a volume slider when hovered. What lies under one of the game's own windows isn't there, not even in
/// part.
/// </summary>
internal sealed class PartyOverlay(Shared shared, Func<IReadOnlyList<(Vector2 Min, Vector2 Max)>> windows)
{
    private const int HoverMs = 500;

    private const ImGuiWindowFlags Bare =
        ImGuiWindowFlags.NoDecoration
        | ImGuiWindowFlags.NoBackground
        | ImGuiWindowFlags.NoMove
        | ImGuiWindowFlags.NoSavedSettings
        | ImGuiWindowFlags.NoFocusOnAppearing
        | ImGuiWindowFlags.NoNav;

    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private string? hovered;
    private string? open;
    private long hoveredAt;
    private bool slides; // there is a slider in this picture
    private bool unsaved; // and it was moved since the last time that was saved

    public void Draw(PartyListView? list, VoiceStatus status)
    {
        if (list == null || !settings.HasConsent)
            return;
        if (!status.PartyInfo.InParty)
            return;
        slides = false;
        Theme.Push();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        var joined = status.Party.Where is Destination.Party { Echo: false };
        DrawButtons(list, status, joined);
        if (joined)
            foreach (var row in list.Rows)
                if (status.Party.Peers.FirstOrDefault(p => p.Name == row.Name) is { } peer)
                    DrawMember(list, row, peer);
        if (!joined || list.Rows.All(r => r.Name != hovered))
            hovered = open = null;
        if (unsaved && !slides)
            Save(); // it closed while it was held, and what was set until then stays
        ImGui.PopStyleVar(2);
        Theme.Pop();
    }

    private void Save()
    {
        unsaved = false;
        shared.Save();
    }

    /// <summary>
    /// No window of the game lies over any of this. What isn't free isn't drawn at all, and so it doesn't take the
    /// mouse either: a click there is meant for that window.
    /// </summary>
    private bool Free(Vector2 from, Vector2 size) => !GameWindows.Over((from, from + size), windows());

    /// <summary>
    /// Into party voice and out of it. With friends and new people in the party it has two voices, and a second button
    /// leads to the new one. There it is only one again, back to the friends. Each button has an id of its own, so that
    /// a press that began on one of them never counts for another in its place.
    /// </summary>
    private void DrawButtons(PartyListView list, VoiceStatus status, bool joined)
    {
        const string New = "Join new party voice";
        const string LeaveNew = "Leave new party voice";
        var (inNew, more, gap) = (
            status.PartyInfo.InNew,
            status.PartyInfo is { Mixed: true, InNew: false },
            Theme.Px(6)
        );
        var usual =
            inNew ? LeaveNew
            : !joined ? "Join party voice"
            : status.Party.State == VoiceState.Connected ? "Leave party voice"
            : "Joining... click to cancel";
        var (wide, wideNew) = (Theme.ButtonWide(usual, Icon.Party), more ? Theme.ButtonWide(New, Icon.Party) : 0);
        var size = new Vector2(wide + (more ? wideNew + gap : 0), Theme.Px(32));
        // They end where the list does, and the usual one stays there when the other comes. A small list at the left
        // end of the screen has no room for both, and then they go on to the right.
        var end = new Vector2(MathF.Max(list.Max.X, ImGui.GetMainViewport().Pos.X + size.X), list.Min.Y - 4);
        // each for itself: if one of them isn't free, the other stays where it is
        var here = Free(end - new Vector2(wide, size.Y), new(wide, size.Y));
        more = more && Free(end - size, new(wideNew, size.Y));
        if (!here && !more)
            return;
        if (!here)
            (end.X, size.X) = (end.X - wide - gap, wideNew);
        else if (!more)
            size.X = wide;
        ImGui.SetNextWindowPos(end, ImGuiCond.Always, Vector2.One);
        // without this it keeps the size of the last frame for one frame, and they would jump
        ImGui.SetNextWindowSize(size);
        if (ImGui.Begin("##lpchat-party-join", Bare))
        {
            if (more)
            {
                if (Theme.Button("party-join-new", New, Kind.Go, Icon.Party, high: 32))
                    voice.JoinNewParty();
                ImGui.SameLine(0, gap);
            }
            if (here && inNew)
            {
                if (Theme.Button("party-leave-new", usual, icon: Icon.Party, high: 32))
                    voice.LeaveNewParty();
            }
            else if (here && Theme.Button("party-join", usual, joined ? Kind.Plain : Kind.Go, Icon.Party, high: 32))
            {
                if (joined)
                    voice.LeaveParty();
                else
                    voice.JoinParty();
            }
        }
        ImGui.End();
    }

    private void DrawMember(PartyListView list, PartyRow row, PeerView peer)
    {
        if (peer.Blocked)
            return; // no line to them; they are labelled in the list
        var (volume, muted) = shared.Of(peer.Name);
        var (button, gap, slider, screen) = (Theme.Px(32), Theme.Px(6), Theme.Px(190), ImGui.GetMainViewport());
        var x = MathF.Round(settings.PartyButtonsLeft ? list.Min.X - 4 - button : list.Max.X + 4);
        var y = MathF.Round((row.Min.Y + row.Max.Y - button) / 2);
        if (!Free(new(x, y), new(button)))
        {
            if (hovered == row.Name)
                hovered = open = null; // its slider closes with it
            return;
        }

        // What comes beside the button goes away from the list, or over it where the screen ends. The marks are on the
        // far side of the slider, which always leaves room for both: so nothing moves away from the mouse when one
        // comes or goes.
        bool OnLeft(float wide) =>
            settings.PartyButtonsLeft ? x - wide >= screen.Pos.X : x + button + wide > screen.Pos.X + screen.Size.X;

        var (dead, deaf) = (gap + MathF.Ceiling(Theme.Wide("Dead", Size.Small)) + Theme.Px(14), gap + Theme.DeafWide);
        var marks = (peer.Dead ? dead : 0) + (peer.Deafened ? deaf : 0);
        var (markLeft, sliderLeft, sliding) = (OnLeft(marks), OnLeft(gap + slider + dead + deaf), open == row.Name);
        // what comes beside it needs a free place, too
        if (sliding && !Free(new(sliderLeft ? x - gap - slider : x + button + gap, y), new(slider, button)))
            (sliding, open) = (false, null);
        var between = sliding && sliderLeft == markLeft ? slider + gap : 0;
        if (
            marks > 0
            && !Free(new(markLeft ? x - between - marks : x + button + between + gap, y), new(marks - gap, button))
        )
            marks = 0;
        ImGui.SetNextWindowPos(new(x - (sliding && sliderLeft ? slider + gap : 0) - (markLeft ? marks : 0), y));
        // without this it keeps the size of the last frame for one frame, and doesn't lie under the mouse
        ImGui.SetNextWindowSize(new(button + (sliding ? slider + gap : 0) + marks, button));
        var (inside, reading) = (false, false);
        void Next() => ImGui.SameLine(0, gap);

        void Mark()
        {
            // Dead: quiet for us because of goofy mode, so that nobody thinks the voice is broken.
            if (peer.Dead)
            {
                var (at, wide, draw) = (ImGui.GetCursorScreenPos(), dead - gap, ImGui.GetWindowDrawList());
                ImGui.Dummy(new(wide, Theme.Px(32)));
                Theme.Trace("dead in the overlay " + row.Name, on: false);
                draw.AddRectFilled(
                    at + new Vector2(0, Theme.Px(4)),
                    at + new Vector2(wide, Theme.Px(28)),
                    Theme.U32(Theme.Up),
                    Theme.Px(6)
                );
                Theme.Put(
                    at + new Vector2(Theme.Px(7), (Theme.Px(32) - Theme.High(Size.Small)) / 2),
                    "Dead",
                    Theme.Dim,
                    Size.Small
                );
                Theme.TipHere(at, new(wide, Theme.Px(32)), Texts.QuietAsDead);
                reading =
                    ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(at, at + new Vector2(wide, Theme.Px(32)));
                if (peer.Deafened)
                    Next();
            }
            if (!peer.Deafened)
                return;
            var spot = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new(Theme.DeafWide, Theme.Px(32)));
            reading |= Theme.Deafened("in the overlay " + row.Name, spot, Theme.Px(32));
        }

        if (ImGui.Begin("##lpchat-party-" + row.Name, Bare))
        {
            if (marks > 0 && markLeft)
            {
                Mark();
                Next();
            }
            if (sliding && sliderLeft)
            {
                Volume();
                Next();
            }
            // it lies over the game, so it needs something dark around it
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                muted ? Icon.VolumeOff : Icon.Volume,
                ImGui.GetCursorScreenPos() + new Vector2((button - Theme.Px(21)) / 2),
                Theme.Px(21),
                Theme.Nav with
                {
                    W = 0.85f,
                },
                stroke: 6
            );
            if (
                Theme.Button(
                    "mute-" + row.Name,
                    "",
                    muted ? Kind.Bad : Kind.Plain,
                    muted ? Icon.VolumeOff : Icon.Volume,
                    tip: sliding ? "" : (muted ? "Unmute " : "Mute ") + Who.Name(row.Name),
                    high: 32
                )
            )
                shared.Mute(peer.Name, !muted);
            if (peer.Speaking && !muted && !peer.Dead && !shared.Deaf)
            {
                ImGui
                    .GetWindowDrawList()
                    .AddRect(
                        ImGui.GetItemRectMin() + Vector2.One,
                        ImGui.GetItemRectMax() - Vector2.One,
                        Theme.U32(Theme.Party),
                        Theme.Px(6),
                        ImDrawFlags.None,
                        Theme.Px(2)
                    );
                new Talking(Slot.Party).Shape(ImGui.GetItemRectMax() - new Vector2(Theme.Px(9)), 15);
            }
            if (sliding && !sliderLeft)
            {
                Next();
                Volume();
            }
            if (marks > 0 && !markLeft)
            {
                Next();
                Mark();
            }
            // the slider doesn't push it away while somebody reads what it means
            inside = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && !reading;
        }
        ImGui.End();
        if (inside)
        {
            if (hovered != row.Name)
                (hovered, hoveredAt, open) = (row.Name, Environment.TickCount64, null);
            else if (Environment.TickCount64 - hoveredAt >= HoverMs)
                open = row.Name;
        }
        else if (hovered == row.Name)
            hovered = open = null;

        void Volume()
        {
            slides = true;
            var (at, size) = (ImGui.GetCursorScreenPos(), new Vector2(slider, Theme.Px(32)));
            ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(Theme.Up), Theme.Px(6));
            ImGui.BeginGroup();
            ImGui.Dummy(size);
            ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(8), 0));
            if (
                Theme.Slider(
                    "volume-" + row.Name,
                    ref volume,
                    0,
                    2,
                    Theme.Percent(volume),
                    size.X - Theme.Px(16),
                    out var done,
                    48,
                    32
                )
            )
            {
                voice.SetPerson(peer.Name, volume, muted);
                unsaved = true;
            }
            if (done)
                Save();
            ImGui.EndGroup();
        }
    }
}
