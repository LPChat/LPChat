// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Who announces, in words: under the name of the venue on its page, and in the voice bar whenever that isn't in view,
/// so that one window says it once.
/// </summary>
internal sealed class Announced(Shared shared)
{
    private const string Says = " is announcing";
    private const string To = " to ";
    private int pageSaidIt = -1; // in this picture

    /// <summary>Whoever announces, if we hear it. Null: nobody does, or we do ourselves.</summary>
    public string? By => shared.Now.Stage?.Announcer is { } name && shared.Voice.Stage.Reached ? name : null;

    /// <summary>The page of the venue says it, and that is in view.</summary>
    public bool OnPage => pageSaidIt == ImGui.GetFrameCount();

    /// <summary>Whom we announce to ourselves, once we are heard. "": we don't.</summary>
    public string ToWhom =>
        shared.Now.Stage is not { OnAir: true } stage ? ""
        : stage.AnnouncedTo == "" ? "To the whole venue"
        : $"To {stage.AnnouncedTo}";

    /// <summary>
    /// "First Last is announcing to Lounge", in this much room. The names are cut, and before the last letters of
    /// theirs the channel is left out. What they do is always there.
    /// </summary>
    public string Fit(string name, float room, Size size)
    {
        var (who, channel) = (Who.Name(name), shared.Now.Stage?.AnnouncedTo ?? "");
        var (says, least) = (Theme.Wide(Says, size), Theme.Txt(40));
        if (channel != "")
        {
            var full = Theme.Wide(who, size);
            var left = room - says - Theme.Wide(To, size);
            var inTo = MathF.Min(Theme.Wide(channel, size), MathF.Max(least, left - full));
            if (left - inTo >= MathF.Min(full, least))
                return Theme.Cut(who, left - inTo, size) + Says + To + Theme.Cut(channel, inTo, size);
        }
        return room - says >= Theme.Wide("...", size) ? Theme.Cut(who, room - says, size) + Says : Says.Trim();
    }

    /// <summary>The same with the megaphone before it, if there is room for that, and all of it on hover.</summary>
    public void Line(string name, Vector2 at, float room, Size size, bool onPage = false)
    {
        var (high, icon, gap) = (Theme.High(size), Theme.Px(size == Size.Small ? 15 : 17), Theme.Px(6));
        var full = Fit(name, float.MaxValue, size);
        var x = at.X;
        if (room - icon - gap >= Theme.Wide(Says, size) + Theme.Txt(40))
        {
            var spot = new Vector2(x, at.Y + MathF.Round((high - icon) / 2));
            Icons.Draw(ImGui.GetWindowDrawList(), Icon.Mega, spot, icon, Theme.Orange);
            x += icon + gap;
        }
        Theme.Put(new(x, at.Y), Fit(name, at.X + room - x, size), Theme.Orange, size);
        var box = new Vector2(room, high);
        Theme.TipHere(at, box, $"{full}.\nEveryone else is quieter for you until they stop.");
        if (onPage && ImGui.IsRectVisible(at, at + box))
            pageSaidIt = ImGui.GetFrameCount();
    }
}
