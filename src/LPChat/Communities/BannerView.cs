// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The banner at the top of a venue or group: from edge to edge behind the first line of the page, and fading out where
/// the name begins. Under a text only so much of it is seen that the text can be read, whatever the picture and the
/// theme.
/// </summary>
internal sealed class BannerView(Shared shared)
{
    private const float Height = 190;
    private const float Above = 84; // from the first line down to the name
    private const float Soft = 44; // over so much it gets weaker above a text that needs that
    internal const int Strips = 38;

    /// <summary>How much of it is seen so far down. Both are parts of the whole.</summary>
    private static readonly (float Down, float Seen)[] fade =
    [
        (0, 1),
        (0.38f, 1),
        (0.58f, 0.667f),
        (0.78f, 0.267f),
        (1, 0),
    ];

    /// <summary>A text on the banner: from where to where, in parts of its height, and its color.</summary>
    internal readonly record struct Line(float From, float To, Vector4 Color);

    /// <summary>All that <see cref="seen"/> was worked out from.</summary>
    private readonly record struct Basis(
        string Id,
        bool Known,
        Vector2 Size,
        float NameAt,
        float NameHigh,
        Vector4 Ground,
        Vector4 Name,
        Vector4 Into,
        Vector4 Dim
    );

    private Basis basis;
    private float[] seen = [];
    private (string Id, Task<PictureLight?> Read)? light;

    /// <summary>Whether the page has its place for one. Not if the picture can't be had.</summary>
    public bool Has(CommunityView community) =>
        community.Page.Banner is { } picture && shared.Voice.Pictures.Why(picture) == "";

    /// <summary>
    /// At the first line of the page, before anything of it is drawn. Name and into: the colors of the name, and
    /// `below` that of the sentence under it. The cursor stays where it is.
    /// </summary>
    public void Draw(CommunityView community, Vector4 name, Vector4 into, Vector4 below)
    {
        if (community.Page.Banner is not { } picture || shared.Textures.Of(picture) is not { } texture)
            return;
        var (window, line) = (ImGui.GetWindowPos(), ImGui.GetCursorScreenPos());
        var top = TopOf(line.Y, window.Y, window.Y + ImGui.GetCursorStartPos().Y, ImGui.GetScrollY());
        // as wide as the page, but not under its scrollbar
        var size = new Vector2(ImGui.GetWindowWidth() - Theme.ScrollbarHere, Theme.Px(Height));
        var known = LightOf(picture);
        var now = new Basis(
            picture.Id,
            known != null,
            size,
            line.Y + CommunityPage.BackHigh + Theme.Px(Above) - top,
            Theme.High(Theme.Narrow ? Size.Mid : Size.Big),
            Theme.Worst(Theme.Win),
            name,
            into,
            below
        );
        var (from, to) = Part(picture, size);
        if (now != basis)
        {
            basis = now;
            var (at, under) = (now.NameAt / size.Y, (now.NameAt + now.NameHigh) / size.Y);
            // a long name goes on in the second line, where otherwise the sentence below it stands
            // gold: a link there
            Line[] lines = [new(at, 1, name), new(at, 1, into), new(under, 1, now.Dim), new(under, 1, Theme.Gold)];
            seen = Seen(known, (from.Y, to.Y), now.Ground, lines, size.Y);
        }
        Paint(texture, new(window.X, top), size, from, to);
    }

    /// <summary>
    /// Below the first line: for whoever can't change the banner a flag at its right end, then the room down to the
    /// name.
    /// </summary>
    public void Below(CommunityView community, Vector2 line)
    {
        var below = line.Y + CommunityPage.BackHigh + Theme.Px(Above);
        if (!AboutBox.MayEdit(community) && community.Page.Banner is { } picture)
        {
            var (side, sent) = (Theme.Px(32), shared.VenueReport.Reported(picture));
            if (
                FlyerView.RoundButton(
                    "banner-report",
                    Icon.Flag,
                    new(line.X + Theme.Room - side, line.Y + MathF.Round((CommunityPage.BackHigh - side) / 2)),
                    sent ? "Report sent" : "Report this banner",
                    !sent
                )
            )
                shared.VenueReport.Toggle(VenueReport.PlaceOf(ShownPart.Banner, community.Id));
        }
        ImGui.SetCursorScreenPos(new(line.X, below));
    }

    /// <summary>
    /// Where it begins: at the edge of the window, or if something stands above the first line, a little over that
    /// line. Start: where the page begins inside its margin, moved by the scrolling as the line is.
    /// </summary>
    internal static float TopOf(float line, float window, float start, float scrolled) =>
        line > start + 1 ? line - Theme.Px(8) : window - scrolled;

    /// <summary>The colors of the picture, once they were read from it.</summary>
    private PictureLight? LightOf(ServerPicture picture)
    {
        if (light is not var (id, read) || id != picture.Id)
        {
            if (shared.Voice.Pictures.Get(picture) is not { } jpeg)
                return null;
            light = (picture.Id, read = Task.Run(() => PictureLight.Read(jpeg)));
        }
        return read.IsCompletedSuccessfully ? read.Result : null;
    }

    /// <summary>The part of the picture that fills this place: as much as possible, from its middle.</summary>
    private static (Vector2 From, Vector2 To) Part(ServerPicture picture, Vector2 place)
    {
        var share = place / new Vector2(picture.Width, picture.Height);
        share /= MathF.Max(share.X, share.Y);
        return ((Vector2.One - share) / 2, (Vector2.One + share) / 2);
    }

    // ---- how much of it is seen ----

    private static float Faded(float down)
    {
        for (var i = 1; i < fade.Length; i++)
            if (down <= fade[i].Down)
            {
                var ((from, more), (to, less)) = (fade[i - 1], fade[i]);
                return more + (less - more) * (down - from) / (to - from);
            }
        return 0;
    }

    /// <summary>
    /// How much of the picture is seen at the edge of each strip, from the top down. Light: its colors. As long as they
    /// aren't known, it could be any. Part: its upper and lower end in the picture.
    /// </summary>
    internal static float[] Seen(
        PictureLight? light,
        (float From, float To) part,
        Vector4 ground,
        ReadOnlySpan<Line> lines,
        float height
    )
    {
        var all = new float[Strips + 1];
        for (var i = 0; i <= Strips; i++)
        {
            all[i] = Faded((float)i / Strips);
            // everything as far as the next edges, because between two of them it goes evenly from one to the other
            var (above, below) = ((i - 1f) / Strips, (i + 1f) / Strips);
            foreach (var line in lines)
                if (below >= line.From && above <= line.To)
                    all[i] = Most(light, part, (above, below), ground, line.Color, all[i]);
        }
        var step = height / Strips / Theme.Px(Soft);
        for (var i = Strips - 1; i >= 0; i--)
            all[i] = MathF.Min(all[i], all[i + 1] + step);
        return all;
    }

    /// <summary>As much of this strip as may be seen under a text of this color, and no more than `most`.</summary>
    private static float Most(
        PictureLight? light,
        (float From, float To) part,
        (float Above, float Below) strip,
        Vector4 ground,
        Vector4 text,
        float most
    )
    {
        if (light == null)
            return Most(Vector3.Zero, ground, text, Most(Vector3.One, ground, text, most));
        int Row(float down) => (int)MathF.Floor((part.From + (part.To - part.From) * down) * light.Rows);
        // one more on each side, because the last row of the picture may only be begun
        var (first, last) = (Math.Max(0, Row(strip.Above) - 1), Math.Min(light.Rows - 1, Row(strip.Below) + 1));
        for (var row = first; row <= last; row++)
        for (var column = 0; column < light.Columns; column++)
            most = Most(light.At(column, row), ground, text, most);
        return most;
    }

    private static float Most(Vector3 color, Vector4 ground, Vector4 text, float most)
    {
        bool Reads(float share) => Readable.Reads(text, Vector4.Lerp(ground, new(color, 1), share));
        if (Reads(most))
            return most;
        var (fits, over) = (0f, most);
        for (var i = 0; i < 8; i++)
        {
            var half = (fits + over) / 2;
            if (Reads(half))
                fits = half;
            else
                over = half;
        }
        return fits;
    }

    /// <summary>In strips, because ImGui has no picture that is seen more or less from one end to the other.</summary>
    private void Paint(Texture texture, Vector2 at, Vector2 size, Vector2 from, Vector2 to)
    {
        var (draw, window) = (ImGui.GetWindowDrawList(), ImGui.GetWindowPos());
        // over the space at the sides too, where nothing else of the page is drawn
        draw.PushClipRect(window, window + new Vector2(size.X, ImGui.GetWindowHeight()), false);
        draw.PushTextureID(texture.Id);
        draw.PrimReserve(6 * Strips, 2 * (Strips + 1));
        var first = draw.VtxCurrentIdx; // only now, because making room can begin to count anew
        for (var i = 0; i <= Strips; i++)
        {
            var down = MathF.Round(size.Y * i / Strips);
            var (across, ink) = (from.Y + (to.Y - from.Y) * down / size.Y, Theme.U32(Theme.White with { W = seen[i] }));
            draw.PrimWriteVtx(at + new Vector2(0, down), new(from.X, across), ink);
            draw.PrimWriteVtx(at + new Vector2(size.X, down), new(to.X, across), ink);
        }
        for (var i = 0; i < Strips; i++)
            foreach (var corner in (ReadOnlySpan<int>)[0, 1, 3, 0, 3, 2])
                draw.PrimWriteIdx((ushort)(first + 2 * i + corner));
        draw.PopTextureID();
        draw.PopClipRect();
    }
}
