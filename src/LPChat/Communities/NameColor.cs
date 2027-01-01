// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The colors that the name of a venue or group can have, see <see cref="PlaceName"/>, and the exact ones of a custom
/// ID.
/// </summary>
internal static class NameColor
{
    private static Vector4 ground;
    private static readonly Vector4[] shown = new Vector4[LightColors.All.Count];
    private static readonly Dictionary<(Vector4 Ground, int Rgb), int> exact = [];

    /// <summary>The color of a name, or the first of two. Null: the usual color of text.</summary>
    public static Vector4 First(NameLook? look) => look?.Rgb is { } rgb ? Palette.Hex(Exact(rgb)) : Of(look?.Color);

    /// <summary>The second one, or null for one color alone.</summary>
    public static Vector4? Second(NameLook? look) =>
        look?.Into is not { } into ? null
        : look.IntoRgb is { } rgb ? Palette.Hex(Exact(rgb))
        : Of(into);

    /// <summary>An exact color, 0xRRGGBB, so that it can be read in this theme.</summary>
    public static int Exact(int rgb)
    {
        var key = (Ground: Theme.Hardest, Rgb: rgb);
        if (exact.TryGetValue(key, out var known))
            return known;
        if (exact.Count > 1000)
            exact.Clear();
        return exact[key] = Rgb(Readable.On(key.Ground, Palette.Hex(rgb)));
    }

    /// <summary>
    /// For a number of <see cref="LightColors"/>, so that it can be read in this theme. Null: the usual color of text.
    /// </summary>
    public static Vector4 Of(int? number)
    {
        if (number is not { } n || n < 0 || n >= shown.Length)
            return Theme.Text;
        if (ground != Theme.Hardest)
        {
            ground = Theme.Hardest;
            for (var i = 0; i < shown.Length; i++)
                shown[i] = Readable.On(ground, Palette.Hex(LightColors.All[i].Rgb));
        }
        return shown[n];
    }

    /// <summary>The same as 0xRRGGBB.</summary>
    public static int Rgb(int number) => Rgb(Of(number));

    public static int Rgb(Vector4 color) => ColorField.Rgb(new(color.X, color.Y, color.Z));
}
