// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Choosing how letters look, those of a custom ID and those in the name of a venue or group: the color, a second one
/// that it fades into, and the glow. Both can be one of six, or any other. Id: what the ids of all controls begin with.
/// </summary>
internal sealed class LookEdit(Shared shared, string id)
{
    private const int None = -1; // before the first of the light colors: none of them
    private readonly ColorField firstColor = new(shared, id + "-color");
    private readonly ColorField secondColor = new(shared, id + "-into");

    /// <summary>
    /// True if something was chosen, and then `look` is that. Look: null if none is chosen yet. First: what the first
    /// choice begins with. CanBeNone: there is a way back to none. OnlyColor: the server knows nothing else.
    /// </summary>
    public bool Draw(ref NameLook? look, NameLook first, float inner, bool canBeNone = false, bool onlyColor = false)
    {
        var anyColor = shared.Voice.Features >= ServerFeatures.AnyColor;
        var (was, now) = (look, look ?? first);
        if (!anyColor)
            now = now.OnlyListed(); // or the next choice would have a color that this server forgets
        Head("Color", inner);
        int? on =
            was == null ? (canBeNone ? None : null)
            : was.Rgb == null ? was.Color
            : null;
        if (DrawRow(id + "-color", "No color", inner, canBeNone ? None : 0, on) is { } color)
            look = color == None ? null : now with { Color = color, Rgb = null };
        if (anyColor && DrawField(firstColor, was?.First, now.First, inner) is { } rgb)
            look = now.In(rgb);
        if (onlyColor || (canBeNone && was == null))
            return look != was;
        Head("Fades into", inner);
        on = was == null || was.IntoRgb != null ? null : was.Into ?? None;
        if (DrawRow(id + "-into", "No second color", inner, None, on) is { } into)
            look = now with { Into = into == None ? null : into, IntoRgb = null };
        if (anyColor && DrawField(secondColor, was?.Second, now.First, inner) is { } second)
            look = now.Fading(second);
        if (was?.Into != null)
        {
            Theme.Gap(12);
            if (Theme.Seg(id + "-down", ["Side to side", "Top to bottom"], was.Down ? 1 : 0, inner) is >= 0 and var way)
                look = now with { Down = way == 1 };
        }
        var (glow, wide) = (was?.Glow ?? 0, MathF.Min(inner, Theme.Px(270)));
        Head("Glow", inner);
        if (Percent(id + "-glow", ref glow, glow == 0 ? "Off" : $"{glow}%", wide))
            look = now with { Glow = glow };
        if (glow == 0)
            return look != was;
        var blur = was?.Blur ?? first.Blur;
        Head("Blur", inner);
        if (Percent(id + "-blur", ref blur, $"{blur}%", wide))
            look = now with { Blur = blur };
        return look != was;
    }

    private static int? DrawField(ColorField field, int? shown, int begin, float inner)
    {
        Theme.Gap(12);
        return field.Draw(shown, begin, inner);
    }

    public static void Head(string text, float inner)
    {
        Theme.Gap(12);
        Theme.Words(text, Theme.Dim, Size.Small, inner, bold: true);
        Theme.Gap(8);
    }

    /// <summary>
    /// The light colors in one line, from this number on. Gives the one that was clicked, or null. No: the name of none
    /// of them.
    /// </summary>
    private static int? DrawRow(string id, string no, float inner, int from, int? on)
    {
        var (at, gap, count) = (ImGui.GetCursorScreenPos(), Theme.Px(8), LightColors.All.Count - from);
        var side = MathF.Min(Theme.Px(34), MathF.Floor((inner - (count - 1) * gap) / count));
        int? clicked = null;
        for (var i = from; i < LightColors.All.Count; i++)
        {
            ImGui.SetCursorScreenPos(at + new Vector2((i - from) * (side + gap), 0));
            var (name, color) =
                i == None ? (no, Theme.Up2) : (LightColors.All[i].Name, Palette.Hex(LightColors.All[i].Rgb));
            if (Swatch.Draw($"{id} {name}", name, color, side, on == i, bright: true, i == None ? Icon.X : null))
                clicked = i;
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(inner, side));
        return clicked;
    }

    /// <summary>0 to 100 in steps of 5.</summary>
    private static bool Percent(string id, ref int value, string text, float wide)
    {
        float moved = value;
        var changed = Theme.Slider(id, ref moved, 0, 100, text, wide, out _, 52, step: 5, arrows: true);
        value = (int)moved;
        return changed;
    }
}
