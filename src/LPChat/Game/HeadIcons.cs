// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Talking: there are words. Our own count with nobody near, too. On: it is on, and says nothing. Off: also while we
/// are deafened, and in a channel where staff have muted or deafened us, because nobody hears us there.
/// </summary>
internal enum MicLook
{
    Talking,
    On,
    Off,
}

/// <summary>
/// A microphone over the head of whoever we hear talking, and over our own, so that the player sees that
/// their microphone works. Its colour says where, one for each place. Whoever announces has a megaphone instead, for as
/// long as they do. Drawn behind all windows, the game's own too, but not over a head that a wall, somebody else or
/// something else hides. Nothing in the game's own interface is changed.
/// </summary>
internal sealed class HeadIcons(
    Shared shared,
    Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, Vector2>> heads,
    Func<string, bool?> covered,
    Func<IReadOnlyList<(Vector2 Min, Vector2 Max)>> windows
)
{
    // ms: it stays through the gaps between words
    private const int Hold = 400;
    private const int Fade = 200;
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private readonly Dictionary<string, (long At, Slot Place)> talking = [];
    private readonly Dictionary<string, (MicLook Look, Slot Place, float Alpha, bool Announcing)> icons = [];
    private readonly Sight sight = new(covered);
    private readonly List<(Vector2 Min, Vector2 Max)> free = []; // what the game's windows leave of one icon
    private float waves; // how far out those of the megaphone are

    /// <summary>Alpha: how clearly it showed. Waves: of a megaphone, 0 at rest.</summary>
    internal readonly record struct Icon(
        string Name,
        Slot Place,
        MicLook Look,
        Vector2 Middle,
        bool Announcing,
        float Alpha,
        float Waves
    )
    {
        public bool Party => Place == Slot.Party;
    }

    /// <summary>Whose icon was drawn in the last frame.</summary>
    internal List<Icon> Shown { get; } = [];

    public void Draw(VoiceStatus status)
    {
        Shown.Clear();
        icons.Clear();
        if (!settings.HasConsent)
        {
            talking.Clear();
            return;
        }
        var (now, me) = (Environment.TickCount64, voice.CharacterName);
        for (var place = Slot.Nearby; place <= Slot.Call; place++)
            foreach (var peer in status[place].Peers)
                if (peer.Speaking && peer.Hearing > 0)
                    talking[peer.Name] = (now, place); // one icon, wherever else they are with us
        if (status.Speaking && me != null)
            talking[me] = (now, status.Talk ?? status.To);
        foreach (var (name, last) in talking.ToList())
            if (now - last.At >= Hold + Fade)
                talking.Remove(name);

        float Left(long at) => 1 - Math.Clamp((now - at - Hold) / (float)Fade, 0, 1);
        // In a match only our party has one, so that it says nothing about the other team.
        bool Has(string name) => settings.HeadIcons && name != me && (!status.InMatch || voice.InParty(name));
        foreach (var (name, last) in talking)
            if (Has(name))
                icons[name] = (MicLook.Talking, last.Place, Left(last.At), false);
        // Also between two words, and from another channel of the venue, where they are none of our peers.
        var aloud = voice.Stage.AnnouncerLevel;
        if (status.Stage?.Announcer is { } announcer && aloud != null && Has(announcer))
        {
            // what they say somewhere else at this moment is only for that place
            var elsewhere =
                talking.TryGetValue(announcer, out var last) && last.At == now && last.Place != Slot.Channel;
            if (!elsewhere)
                icons[announcer] = (aloud > 0 ? MicLook.Talking : MicLook.On, Slot.Channel, 1, true);
        }
        if (me != null && Own(status, talking.TryGetValue(me, out var mine) ? mine : null) is { } own)
            icons[me] = own;
        waves = Swing(
            status.Stage is not { Announcing: true } ? aloud ?? 0
            : status.Speaking ? status.MicLevel
            : 0
        );
        if (icons.Count == 0)
            return;

        var at = heads(icons.Keys);
        // our own shows in any case while the player puts it in its place
        var always = shared.Placing ? me : null;
        sight.Look(at.Keys.Where(name => name != always), now);
        var over = windows();
        var (draw, size) = (
            ImGui.GetBackgroundDrawList(),
            1.5f * Theme.Em * Math.Clamp(settings.HeadIconSize, 50, 200) / 100
        );
        foreach (var (name, (look, place, alpha, announcing)) in icons)
        {
            if (!at.TryGetValue(name, out var head))
                continue;
            var clear = alpha * (name == always ? 1 : sight.Of(name, now));
            if (clear <= 0)
                continue;
            // The game's nameplate starts at this spot and goes up, so the icon hangs below it, just over the head.
            var middle = head + new Vector2(settings.HeadIconSide, 0.8f - settings.HeadIconHeight) * Theme.Em;
            var reach = new Vector2(1.2f * size); // the megaphone with its waves
            if (GameWindows.Cut((middle - reach, middle + reach), over, free))
                foreach (var (min, max) in free)
                {
                    draw.PushClipRect(min, max);
                    Paint(draw, middle, size, look, place, announcing, clear, waves);
                    draw.PopClipRect();
                }
            else
                Paint(draw, middle, size, look, place, announcing, clear, waves);
            if (free.Count > 0)
                Shown.Add(new(name, place, look, middle, announcing, clear, waves));
        }

        (MicLook, Slot, float, bool)? Own(VoiceStatus status, (long At, Slot Place)? said)
        {
            // While the page where they are placed is open it is always there, so that the player sees what they do.
            var placing = shared.Placing;
            var inVoice =
                status.Nearby.State == VoiceState.Connected
                || status.Channel.State == VoiceState.Connected
                || status.Party.State == VoiceState.Connected
                || status.Call.State == VoiceState.Connected;
            if (!placing && (!inVoice || settings.OwnIcon is OwnMicIcon.Never))
                return null;
            if (status.Stage is { Announcing: true })
                return (status.Speaking ? MicLook.Talking : MicLook.On, Slot.Channel, 1, true);
            var always = placing || settings.OwnIcon is not OwnMicIcon.Talking;
            // Between two words it stays as it is, but not when the microphone has gone off or to another place,
            // because then nobody hears us there.
            if (said is { } last && (!always || (status.Talk == last.Place && now - last.At < Hold)))
                return (MicLook.Talking, last.Place, always ? 1 : Left(last.At), false);
            return always ? (status.Talk != null ? MicLook.On : MicLook.Off, status.Talk ?? status.To, 1, false) : null;
        }
    }

    /// <summary>
    /// The waves go out with the voice, softly, and back a little slower. Level: 0 to 1, as the meter of a microphone
    /// shows it. They rest while nothing is said, and always if the player wants less movement.
    /// </summary>
    private float Swing(float level)
    {
        if (shared.Still())
            return 0;
        var goal = Math.Clamp((level - 0.3f) / 0.5f, 0, 1); // quiet words to loud ones
        var to = float.Lerp(goal, waves, MathF.Exp(-ImGui.GetIO().DeltaTime / (goal > waves ? 0.06f : 0.16f)));
        return to < 0.01f ? 0 : to;
    }

    /// <summary>
    /// One icon over a head. Size: of the square that the microphone stands in. The megaphone is bigger. For whoever
    /// can't go by the colours a microphone that is heard has the shape of its place beside it.
    /// </summary>
    internal static void Paint(
        ImDrawListPtr draw,
        Vector2 middle,
        float size,
        MicLook look,
        Slot place,
        bool announcing,
        float alpha,
        float waves
    )
    {
        if (announcing)
        {
            Shapes.Megaphone(draw, middle, size * 38 / 27, Theme.World.Orange, alpha, waves);
            return;
        }
        Microphone(draw, middle, size, look, Theme.World.Of(place).Color, alpha);
        if (Theme.Shapes && look == MicLook.Talking)
            Shapes.Draw(draw, place, middle + new Vector2(15, 5) * size / 24, size * 2 / 3, alpha);
    }

    private static readonly Vector4 white = new(1, 1, 1, 0.85f);
    private static readonly Vector4 grey = Palette.Hex(0xb4b8c2);

    /// <summary>The same microphone as on our buttons. Size: of the square it stands in.</summary>
    internal static void Microphone(
        ImDrawListPtr draw,
        Vector2 middle,
        float size,
        MicLook look,
        Vector4 color,
        float alpha
    )
    {
        var unit = size / 24; // drawn on a 24 by 24 grid
        Vector2 At(float x, float y) => middle + new Vector2(x - 12, y - 12) * unit;
        uint Ink(Vector4 c) => Theme.U32(c with { W = c.W * alpha });
        var (line, edge) = (MathF.Max(1.3f, 2 * unit), MathF.Max(1, 1.4f * unit));
        var (dark, ink) = (
            Ink(Theme.PearlEdge with { W = 0.9f }),
            Ink(
                look switch
                {
                    MicLook.Talking => color,
                    MicLook.On => white,
                    _ => grey,
                }
            )
        );

        void Lines(uint paint, float wide)
        {
            draw.AddRect(At(9, 3), At(15, 15), paint, 3 * unit, ImDrawFlags.None, wide);
            draw.PathArcTo(At(12, 11.5f), 6.5f * unit, 0, MathF.PI, 16);
            draw.PathStroke(paint, ImDrawFlags.None, wide);
            draw.AddLine(At(12, 18), At(12, 21), paint, wide);
            foreach (var end in (ReadOnlySpan<Vector2>)[At(5.5f, 11.5f), At(18.5f, 11.5f), At(12, 21)])
                draw.AddCircleFilled(end, wide / 2, paint, 12); // or it looks cut off there
        }

        Lines(dark, line + 2 * edge);
        if (look == MicLook.Off)
            draw.AddLine(At(4, 3), At(20, 21), dark, line + 2 * edge);
        if (look == MicLook.Talking)
            draw.AddRectFilled(At(9, 3), At(15, 15), ink, 3 * unit);
        Lines(ink, line);
        if (look != MicLook.Off)
            return;
        draw.AddLine(At(4, 3), At(20, 21), dark, line + 2 * edge); // once more, so that it is cut out of the microphone
        draw.AddLine(At(4, 3), At(20, 21), Ink(Theme.PearlSlash), line);
    }
}
