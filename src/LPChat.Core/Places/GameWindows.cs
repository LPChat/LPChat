// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// The game's own windows. What we draw over the world belongs behind them, so it is left out where one of them lies.
/// </summary>
public static class GameWindows
{
    // The picture of a frame begins a little inside of its window and ends earlier at the bottom, in its own pixels.
    private const float Side = 2;
    private const float Below = 9;
    private const float Whole = 0.95f; // as big as the picture, with a little to spare

    /// <summary>
    /// Whether this is a window, and not one of the parts that are always on the screen. Name: the game's own for it.
    /// Framed: it has the frame of a window, as nearly all of them do.
    /// </summary>
    public static bool IsOne(ReadOnlySpan<byte> name, bool framed)
    {
        if (name.IndexOf((byte)0) is >= 0 and var end)
            name = name[..end];
        if (name.IsEmpty || name[0] == '_')
            return false; // that is how the game calls most of what is always there
        // a few parts have a frame all the same, and a few windows have none
        return framed
            ? !name.SequenceEqual("MJIHud"u8)
                && !name.SequenceEqual("WKSHud"u8)
                && !name.SequenceEqual("TalkSubtitle"u8)
            : name.SequenceEqual("JournalDetail"u8)
                || name.SequenceEqual("JournalAccept"u8)
                || name.SequenceEqual("JournalResult"u8)
                || name.SequenceEqual("ContentsFinderConfirm"u8)
                || name.SequenceEqual("GrandCompanySupplyReward"u8);
    }

    /// <summary>
    /// What one of them covers, or null if that is nothing, or if it is as big as the picture: one sees through those.
    /// </summary>
    public static (Vector2 Min, Vector2 Max)? Covers(
        Vector2 at,
        Vector2 size,
        float scale,
        bool framed,
        Vector2 picture
    )
    {
        var all = size * scale;
        if (all.X >= Whole * picture.X && all.Y >= Whole * picture.Y)
            return null;
        var (min, max) = (at, at + all);
        if (framed)
            (min, max) = (min + new Vector2(Side) * scale, max - new Vector2(Side, Below) * scale);
        return min.X < max.X && min.Y < max.Y ? (min, max) : null;
    }

    /// <summary>Whether one of them lies over any part of this. Side by side doesn't count.</summary>
    public static bool Over((Vector2 Min, Vector2 Max) part, IReadOnlyList<(Vector2 Min, Vector2 Max)> windows)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            var (min, max) = windows[i];
            if (part.Min.X < max.X && min.X < part.Max.X && part.Min.Y < max.Y && min.Y < part.Max.Y)
                return true;
        }
        return false;
    }

    /// <summary>
    /// False: no window lies over this, and it is drawn as ever. True: `free` has the parts of it that are to be seen,
    /// beside each other and never over each other. It has none if windows cover all of it.
    /// </summary>
    public static bool Cut(
        (Vector2 Min, Vector2 Max) all,
        IReadOnlyList<(Vector2 Min, Vector2 Max)> windows,
        List<(Vector2 Min, Vector2 Max)> free
    )
    {
        free.Clear();
        free.Add(all);
        var cut = false;
        for (var w = 0; w < windows.Count; w++)
        {
            var (min, max) = windows[w];
            for (var i = free.Count - 1; i >= 0; i--)
            {
                var part = free[i];
                if (part.Min.X >= max.X || min.X >= part.Max.X || part.Min.Y >= max.Y || min.Y >= part.Max.Y)
                    continue;
                cut = true;
                free.RemoveAt(i);
                var (top, bottom) = (MathF.Max(part.Min.Y, min.Y), MathF.Min(part.Max.Y, max.Y));
                Add(part.Min, new(part.Max.X, top)); // above it
                Add(new(part.Min.X, bottom), part.Max); // below it
                Add(new(part.Min.X, top), new(min.X, bottom)); // and beside it
                Add(new(max.X, top), new(part.Max.X, bottom));
            }
        }
        return cut;

        void Add(Vector2 from, Vector2 to)
        {
            if (from.X < to.X && from.Y < to.Y)
                free.Add((from, to));
        }
    }
}
