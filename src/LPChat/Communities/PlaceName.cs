// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The name of a venue or group with the look that its owner chose: in the list, at the top of its page, and before
/// somebody joins. Without a second color and a glow it is a text like any other, in its color. Look: null for the
/// usual color of text.
/// </summary>
internal static class PlaceName
{
    internal static Painted? Of(string name, NameLook? look) =>
        look is { IsPlain: false } && name != ""
            ? new(
                name,
                NameColor.Rgb(NameColor.First(look)),
                NameColor.Second(look) is { } second ? NameColor.Rgb(second) : null,
                look.Down,
                look.Glow,
                look.Blur
            )
            : null;

    /// <summary>
    /// One line at this place, with dots at its end if there isn't enough room. True if it was cut. Preview: as for
    /// <see cref="Painted.Put"/>.
    /// </summary>
    public static bool Put(
        Vector2 at,
        float width,
        string name,
        NameLook? look,
        Size size = Size.Normal,
        IdPictures.Preview? preview = null
    ) =>
        Of(name, look) is not { } painted ? Theme.PutCut(at, width, name, NameColor.First(look), size, bold: true)
        : IdLetters.Own.Has(name) ? painted.Put(at, width, 1, size, preview)
        : Theme.PutCut(at, width, painted, size);

    /// <summary>How long <see cref="Put"/> makes it. Most: how much room there is.</summary>
    public static float Wide(string name, NameLook? look, Size size = Size.Normal, float most = float.MaxValue) =>
        Of(name, look) is { } painted && IdLetters.Own.Has(name)
            ? painted.Wide(size, most)
            : MathF.Min(most, Theme.Wide(name, size, bold: true));

    /// <summary>As much of it as fits into one line, up to a space if there is one.</summary>
    public static string FirstLine(string name, NameLook? look, float width, Size size) =>
        Theme.FirstLine(name, width, part => Wide(part, look, size));

    /// <summary>As <see cref="Theme.Title"/>, in as many lines as it needs.</summary>
    public static void Title(string name, NameLook? look)
    {
        var (at, room, y) = (ImGui.GetCursorScreenPos(), Theme.Room, 0f);
        var size = Wide(name, look, Size.Big) > room ? Size.Mid : Size.Big;
        for (var left = name; left != ""; y += Theme.High(size))
        {
            var line = FirstLine(left, look, room, size);
            Put(at + new Vector2(0, y), room, line, look, size);
            left = left[line.Length..].TrimStart();
        }
        ImGui.Dummy(new(room, y));
    }
}
