// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// A small box for a call while the window is closed: who it is, and the buttons that fit. Stays a moment longer to say
/// how it ended, and where the talk key goes from then on. Can be dragged.
/// </summary>
internal sealed class CallBox(Shared shared)
{
    private const int NoteMs = 5000;
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private (string Code, string Name) shownNote = ("", "");
    private int? lasted; // how long the call was, for the note
    private long shownAt;
    private bool holding;
    private long drawnAt;

    /// <summary>
    /// Its hold-to-talk button is held. Only counts while it is drawn: the game can hide plugin windows with the mouse
    /// still down.
    /// </summary>
    public bool Holding => holding && Environment.TickCount64 - drawnAt < 250;

    /// <summary>It is on the screen now.</summary>
    public bool Shown { get; private set; }

    /// <summary>
    /// Drawn after the window, which takes in the status first. Elsewhere: the window or the small bar shows the call
    /// already.
    /// </summary>
    public void Draw(VoiceStatus status, bool elsewhere)
    {
        (holding, Shown, drawnAt) = (false, false, Environment.TickCount64);
        if (status.Calls.Note != shownNote)
            (shownNote, lasted, shownAt) = (status.Calls.Note, voice.Calls.Seconds, Environment.TickCount64);
        if (!settings.HasConsent || elsewhere)
            return;
        var note = shownNote.Code != "" && Environment.TickCount64 - shownAt < NoteMs;
        // a call without a sound only shows in the list of contacts
        var call = status.Calls.Quietly != null ? null : status.Calls.Current;
        // "Talk to" has moved, and the window isn't there to say so. Not if nobody would hear us there.
        var moved = Dock.Moved(status) && status.To != Slot.Call && !shared.Deaf;
        if (call == null && !note && !moved)
            return;
        Shown = true;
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
        ImGui.PushStyleColor(ImGuiCol.Border, call?.Phase == CallPhase.Ringing ? Theme.Gold : Theme.Line);
        var visible = ImGui.Begin(
            "##lpchat-call",
            ImGuiWindowFlags.NoDecoration
                | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoFocusOnAppearing
                | ImGuiWindowFlags.NoNav
        );
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
        if (visible)
        {
            Theme.Trace("call-box", on: false); // nothing to click
            if (call != null)
                DrawCall(call, status);
            else
            {
                if (note)
                    Theme.Words(Texts.CallNote(shownNote, lasted), width: Theme.Room);
                if (moved)
                    Theme.Words(
                        $"Now talking to: {Dock.Target(status)}. Your mic is off.",
                        note ? Theme.Dim : Theme.Text,
                        width: Theme.Room
                    );
            }
        }
        ImGui.End();
        Theme.Pop();
    }

    /// <summary>The person we are in a call with is talking.</summary>
    public static bool TheyTalk(VoiceStatus status) => status.Call.Peers.Any(p => p.Speaking && p.Hearing > 0);

    private void DrawCall(CallView call, VoiceStatus status)
    {
        var (at, full) = (ImGui.GetCursorScreenPos(), Theme.Room);
        Theme.Bubble(
            at + new Vector2(Theme.Px(20), Theme.Px(22)),
            40,
            Who.Name(call.Name),
            Theme.Live,
            TheyTalk(status) ? Slot.Call : null,
            behind: Theme.Card
        );
        var left = at + new Vector2(Theme.Px(52), 0);
        var deafened = status.Call.Peers.Any(p => p.Deafened);
        var time = call.Phase == CallPhase.On && voice.Calls.Seconds is { } seconds ? Calls.Time(seconds) : "";
        var room = full - Theme.Px(52) - (deafened ? Theme.DeafWide + Theme.Px(8) : 0);
        if (time != "")
        {
            room -= Theme.Wide(time, Size.Small);
            Theme.Put(
                left + new Vector2(room, (Theme.High(Size.Normal) - Theme.High(Size.Small)) / 2),
                time,
                Theme.Dim,
                Size.Small
            );
            room -= Theme.Px(8);
        }
        if (Theme.PutCut(left, room, Who.Full(call.Name), Theme.Text, bold: true))
            Theme.TipHere(left, new(room, Theme.High(Size.Normal)), Who.Full(call.Name));
        if (deafened)
            Theme.Deafened("in the box " + call.Name, new(at.X + full - Theme.DeafWide, at.Y), Theme.Px(44));
        var more = call.Phase switch
        {
            CallPhase.Ringing => "is calling you",
            CallPhase.Calling => status.Calls.WontRing ? Texts.WontRing : "Ringing...",
            _ when status.Call.State != VoiceState.Connected || status.Call.Peers.Count == 0 => "Connecting...",
            _ => !status.Call.MicOn ? "In a call. Your mic is off."
            : deafened ? "In a call. They're deafened."
            : "In a call. They hear you.",
        };
        ImGui.SetCursorScreenPos(left + new Vector2(0, Theme.High(Size.Normal)));
        room = full - Theme.Px(52) - (deafened ? Theme.DeafWide + Theme.Px(8) : 0);
        Theme.Words(more, Theme.Dim, Size.Small, room);
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(
            new(full, MathF.Max(Theme.Px(44), Theme.High(Size.Normal) + Theme.WrappedHigh(more, Size.Small, room)))
        );
        Theme.Gap(10);
        if (call.Phase == CallPhase.Ringing)
        {
            // Lower than the buttons of any other call, so that whoever is about to press Cancel or Hang up doesn't
            // answer.
            Theme.Gap(28);
            IncomingLine.Buttons(shared, "box", call, false);
            return;
        }
        if (call.Phase == CallPhase.On)
        {
            var (holdToTalk, micOn) = (settings.Mode == TransmitMode.PushToTalk, status.Call.MicOn);
            var able =
                status.Call.State == VoiceState.Connected
                && !status.Call.Traffic.Off
                && settings.Mode != TransmitMode.AlwaysOff;
            var text = holdToTalk
                ? micOn
                    ? "Talking..."
                    : "Hold to talk"
                : micOn
                    ? "Turn mic off"
                    : "Turn mic on";
            var hit = Theme.Button(
                "box-mic",
                text,
                micOn ? Kind.Call : Kind.Plain,
                micOn ? Icon.Mic : Icon.MicOff,
                able,
                able ? "" : "Your mic can't be turned on right now.",
                MathF.Max(Theme.ButtonWide("Turn mic off", Icon.Mic), Theme.ButtonWide(text, Icon.Mic))
            );
            holding = able && holdToTalk && ImGui.IsItemActive();
            if (micOn)
                new Talking(Slot.Call).Shape(
                    new(ImGui.GetItemRectMax().X - Theme.Px(3), ImGui.GetItemRectMin().Y + Theme.Px(3))
                );
            if (hit && !holdToTalk)
                voice.SetMic(Slot.Call, !micOn);
            ImGui.SameLine(0, Theme.Px(8));
        }
        if (Theme.Button("box-hang-up", call.Phase == CallPhase.On ? "Hang up" : "Cancel", Kind.End, Icon.Phone))
            voice.Calls.Stop();
    }
}
