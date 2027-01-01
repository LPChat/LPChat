// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Letters with colors of their own and a glow: a custom ID with its star, or the name of a venue or group, which never
/// has one, so Stars is null. Color and Into are 0xRRGGBB. The rest is as in <see cref="NameLook"/>.
/// </summary>
internal readonly record struct Painted(
    string Text,
    int Color,
    int? Into,
    bool Down,
    int Glow,
    int Blur,
    Stars? Stars = null
)
{
    public static implicit operator Painted(CustomId id) =>
        new(
            id.Text,
            id.Rgb is { } rgb ? NameColor.Exact(rgb) : LightColors.All[id.Color].Rgb,
            id.Into is not { } into ? null
                : id.IntoRgb is { } second ? NameColor.Exact(second)
                : LightColors.All[into].Rgb,
            id.Down,
            id.Glow,
            id.Blur,
            id.Stars
        );

    /// <summary>Test hook: how often plain letters stood in the place of a picture.</summary>
    internal static int Unpainted { get; private set; }

    /// <summary>
    /// One line at this place. If there isn't enough room the letters are cut, and never a star. True if they were.
    /// Every letter has to be one of <see cref="IdLetters"/>. Preview: of the place, if somebody chooses there how it
    /// looks.
    /// </summary>
    public bool Put(Vector2 at, float width, float opaque, Size size, IdPictures.Preview? preview = null)
    {
        var rows = Rows(size);
        var shown = Fitting(rows, width);
        at = new(MathF.Round(at.X), MathF.Round(at.Y));
        var start = at + new Vector2(0, Theme.Baseline(size));
        var key = new IdPictures.Key(this, shown, Theme.Of(size), Theme.U);
        if ((preview == null ? PersonName.Pictures?.Of(key) : PersonName.Pictures?.Of(key, preview)) is { } picture)
        {
            var corner = start - new Vector2(picture.Left, picture.Baseline);
            ImGui
                .GetWindowDrawList()
                .AddImage(
                    picture.Texture.Id,
                    corner,
                    corner + new Vector2(picture.Width, picture.Height),
                    Vector2.Zero,
                    Vector2.One,
                    Theme.U32(Theme.White with { W = opaque })
                );
        }
        else
        {
            Unpainted++;
            Plain(rows[shown].Signs, at, start, opaque, size);
        }
        if (Theme.Written != null)
            Theme.Wrote(Written(shown), at, new(rows[shown].Wide * Theme.U, Theme.High(size)));
        return shown < Text.Length;
    }

    /// <summary>How long <see cref="Put"/> makes it. Most: how much room there is, if it may be cut.</summary>
    public float Wide(Size size, float most = float.MaxValue)
    {
        var rows = Rows(size);
        return rows[Fitting(rows, most)].Wide * Theme.U;
    }

    /// <summary>As the window tests read it: with its stars, and with dots if it is cut.</summary>
    private string Written(int shown) =>
        (Stars is Core.Stars.Left or Core.Stars.Both ? IdLetters.Star + " " : "")
        + Text[..shown]
        + (shown < Text.Length ? "..." : "")
        + (Stars is Core.Stars.Right or Core.Stars.Both ? " " + IdLetters.Star : "");

    private static readonly Dictionary<(Painted, float), (IdPainter.Sign[] Signs, float Wide)[]> known = [];

    /// <summary>
    /// The row with no letter, with the first one, and so on to all of them. Worked out once for each.
    /// </summary>
    private (IdPainter.Sign[] Signs, float Wide)[] Rows(Size size)
    {
        var letters = Theme.Of(size);
        if (known.TryGetValue((this, letters), out var rows))
            return rows;
        if (known.Count > 1000)
            known.Clear();
        rows = new (IdPainter.Sign[], float)[Text.Length + 1];
        for (var shown = 0; shown < rows.Length; shown++)
            rows[shown] = IdPainter.Row(this, shown, letters);
        return known[(this, letters)] = rows;
    }

    /// <summary>
    /// How many letters there is room for beside the stars. Dots never stand behind a space. If there is no room for
    /// any letter, only stars and dots are left.
    /// </summary>
    private int Fitting((IdPainter.Sign[] Signs, float Wide)[] rows, float width)
    {
        var shown = Text.Length;
        while (shown > 0 && (rows[shown].Wide * Theme.U > width || Text[shown - 1] == ' '))
            shown--;
        return shown;
    }

    private static readonly Dictionary<char, string> letters = [];

    /// <summary>
    /// Until it is painted: letters of the window's own font in the same places, and a star made of two diamonds.
    /// </summary>
    private static void Plain(IdPainter.Sign[] signs, Vector2 at, Vector2 start, float opaque, Size size)
    {
        var draw = ImGui.GetWindowDrawList();
        foreach (var sign in signs)
        {
            var (x, ink) = (start.X + sign.X * Theme.U, Theme.U32(Palette.Hex(sign.Rgb, opaque)));
            if (sign.Letter != IdLetters.Star)
            {
                if (!letters.TryGetValue(sign.Letter, out var letter))
                    letters[sign.Letter] = letter = sign.Letter.ToString();
                using var _ = Theme.Use(size, letter);
                var top = at.Y + MathF.Round((Theme.High(size) - ImGui.GetFontSize()) / 2);
                draw.AddText(new(MathF.Round(x), top), ink, letter);
                continue;
            }
            var wide = Theme.Of(size) * Theme.U;
            var middle = new Vector2(x, start.Y) + new Vector2(0.41f, -0.35f) * wide;
            var (far, near) = (0.37f * wide, 0.12f * wide);
            draw.AddQuadFilled(
                middle - new Vector2(0, far),
                middle + new Vector2(near, 0),
                middle + new Vector2(0, far),
                middle - new Vector2(near, 0),
                ink
            );
            draw.AddQuadFilled(
                middle - new Vector2(far, 0),
                middle - new Vector2(0, near),
                middle + new Vector2(far, 0),
                middle + new Vector2(0, near),
                ink
            );
        }
    }
}
