// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// The zone of Focus: a ball around us. Both the volume, see <see cref="Proximity.Earmuffs"/>, and the ring on the
/// floor come from it. Full: everything up to here is normal. End: from here on it is the outside volume.
/// </summary>
public readonly record struct FocusZone(float Full, float End)
{
    /// <summary>Both distances are at least one yalm, also when a smaller one is saved.</summary>
    public static FocusZone Of(VoiceSettings s)
    {
        var (full, fade) = (Math.Max(1, s.EarmuffDistance), Math.Max(1, s.EarmuffFalloff));
        return new(full, full + fade);
    }

    /// <summary>
    /// How far to the side of the middle an edge is, for ground this much higher or lower: height counts in the volume
    /// too.
    /// </summary>
    public static float Across(float edge, float height) => MathF.Sqrt(MathF.Max(0, edge * edge - height * height));
}

/// <summary>
/// How clearly the rings show. Those of Focus once the mouse has been on its button for half a second, until it leaves,
/// or always if the player wants that. All of them while the page with the distances is on the screen.
/// </summary>
public sealed class RingShow
{
    public const int HoverWait = 500; // ms
    public const int HoverFade = 200; // ms
    private long? kept;
    private long? page;
    private long since; // when the mouse came to the button
    private int last = -2; // the last frame with the mouse on it

    /// <summary>Call in every frame while the rings of Focus are to show.</summary>
    public void Keep(long now) => kept = now;

    /// <summary>Call in every frame while the page with the distances is there.</summary>
    public void Page(long now) => page = now;

    /// <summary>
    /// Call in every frame while the mouse is on the button. Picture: the number of the frame. If one is left out, the
    /// wait starts again. True once the mouse has been there long enough.
    /// </summary>
    public bool Hover(long now, int picture)
    {
        if (picture != last && picture != last + 1)
            since = now;
        last = picture;
        if (now - since < HoverWait)
            return false;
        Keep(now);
        return true;
    }

    /// <summary>Of the rings of Focus. 1: fully there. 0: gone.</summary>
    public float Strength(long now) => Left(now - kept);

    /// <summary>The same for the page.</summary>
    public float OnPage(long now) => Left(now - page);

    private static float Left(long? age) => age is { } ms ? 1 - Math.Clamp(ms / (float)HoverFade, 0, 1) : 0;
}

/// <summary>
/// One ring as points on the ground, each exactly on the edge of the zone. The height of the ground is looked up for a
/// few points in each frame and remembered, and not at all while nothing moves. Where there is no ground it is the
/// height of our feet. Dashed: pieces with gaps, each between two of the points, and none where there is no ground.
/// </summary>
public sealed class RingLine(bool dashed = false)
{
    public const int Count = 96;
    public const int PerFrame = 24;
    public const int Rounds = 4; // on a slope each lookup moves the point, so it takes a few
    private const float Above = 3; // yalms over our feet: over steps and furniture, under the ceiling
    private const float Dash = 0.45f; // the part of each piece and its gap that is drawn

    /// <summary>The level direction of a point. Turn: its number, with parts of one for the dashes.</summary>
    private static Vector3 Direction(float turn) =>
        MathF.SinCos(turn * MathF.Tau / Count) is var a ? new(a.Cos, 0, a.Sin) : default;

    private static readonly Vector3[] Whole = [.. Enumerable.Range(0, Count).Select(i => Direction(i))];

    private static readonly Vector3[] Pieces =
    [
        .. Enumerable.Range(0, 2 * Count).Select(i => Direction(i / 2 + i % 2 * Dash)),
    ];

    private readonly Vector3[] directions = dashed ? Pieces : Whole;
    private readonly float[] ground = [.. Enumerable.Repeat(float.NaN, dashed ? 2 * Count : Count)];

    // how far out the ground was looked up last, as a part of the edge
    private readonly float[] looked = [.. Enumerable.Repeat(1f, dashed ? 2 * Count : Count)];
    private (Vector3 Middle, float Edge) at;
    private int next;
    private int left;

    public Vector3[] Points { get; } = new Vector3[dashed ? 2 * Count : Count];

    /// <summary>Whether this point has ground under it.</summary>
    public bool Lies(int i) => !float.IsNaN(ground[i]);

    /// <summary>
    /// Lookup: from this spot straight down, at most so far; the height of the first ground there, or null.
    /// </summary>
    public void Update(Vector3 middle, float edge, Func<Vector3, float, float?> lookup)
    {
        if (Vector3.Distance(middle, at.Middle) > 0.01f || MathF.Abs(edge - at.Edge) > 0.01f)
            (at, left) = ((middle, edge), directions.Length * Rounds);
        for (var n = Math.Min(left, PerFrame); n > 0; n--, left--, next = (next + 1) % directions.Length)
        {
            // half way there, or the point jumps to and fro on steep ground
            looked[next] = (looked[next] + FocusZone.Across(edge, Height(next, middle.Y, edge)) / edge) / 2;
            var spot = middle + directions[next] * (looked[next] * edge);
            ground[next] = lookup(spot + new Vector3(0, Above, 0), Above + edge)
                ?? (edge > Above ? lookup(spot + new Vector3(0, edge, 0), edge) : null)
                ?? float.NaN;
        }
        for (var i = 0; i < directions.Length; i++)
        {
            var height = Height(i, middle.Y, edge);
            Points[i] = middle + directions[i] * FocusZone.Across(edge, height) + new Vector3(0, height, 0);
        }
    }

    // 0 if it isn't known, or outside of the zone
    private float Height(int i, float feet, float edge) => ground[i] - feet is var h && MathF.Abs(h) <= edge ? h : 0;
}

/// <summary>
/// A ring as lines on the screen. What is behind the camera or far outside the picture is cut off.
/// </summary>
public sealed class ScreenLines
{
    private const float Near = 0.1f;
    private const float Edge = 1.2f; // a little past the borders, so that the cut ends are never seen
    public List<Vector2> Points { get; } = [];
    public List<(int From, int Count, bool Closed)> Lines { get; } = [];

    /// <summary>
    /// View: from the world to the picture, as the game's camera has it. Size: of the picture in pixels.
    /// </summary>
    public void Set(ReadOnlySpan<Vector3> ring, in Matrix4x4 view, Vector2 origin, Vector2 size)
    {
        Points.Clear();
        Lines.Clear();
        Span<Vector4> projected = stackalloc Vector4[ring.Length];
        // begin at a point that is out of the picture, so that no line is split in two where the ring closes
        var start = -1;
        for (var i = 0; i < projected.Length; i++)
        {
            projected[i] = Vector4.Transform(new Vector4(ring[i], 1), view);
            if (!Inside(projected[i]))
                start = i;
        }
        var (closed, from) = (start < 0, 0);
        if (closed)
            start = 0;

        void End()
        {
            if (Points.Count - from > 1)
                Lines.Add((from, Points.Count - from, false));
            from = Points.Count;
        }

        for (var n = 0; n < projected.Length; n++)
        {
            var (begin, end) = (
                projected[(start + n) % projected.Length],
                projected[(start + n + 1) % projected.Length]
            );
            var (first, last) = Within(begin, end);
            if (first >= last)
            {
                End();
                continue;
            }
            if (Points.Count == from)
                Points.Add(Pixel(Vector4.Lerp(begin, end, first), origin, size));
            if (closed && n == projected.Length - 1)
                break; // back at the first point
            Points.Add(Pixel(Vector4.Lerp(begin, end, last), origin, size));
            if (last < 1)
                End();
        }
        if (closed)
            Lines.Add((0, Points.Count, true));
        else
            End();
    }

    /// <summary>The pieces of a dashed ring that are in the picture and have ground.</summary>
    public void Set(RingLine dashes, in Matrix4x4 view, Vector2 origin, Vector2 size)
    {
        Points.Clear();
        Lines.Clear();
        for (var i = 0; i < dashes.Points.Length; i += 2)
        {
            if (!dashes.Lies(i) || !dashes.Lies(i + 1))
                continue;
            var (begin, end) = (
                Vector4.Transform(new Vector4(dashes.Points[i], 1), view),
                Vector4.Transform(new Vector4(dashes.Points[i + 1], 1), view)
            );
            var (first, last) = Within(begin, end);
            if (first >= last)
                continue;
            Points.Add(Pixel(Vector4.Lerp(begin, end, first), origin, size));
            Points.Add(Pixel(Vector4.Lerp(begin, end, last), origin, size));
            Lines.Add((Points.Count - 2, 2, false));
        }
    }

    /// <summary>
    /// From where to where a line is in the picture, as parts of it from 0 to 1. Nowhere: the first isn't smaller.
    /// </summary>
    private static (float First, float Last) Within(Vector4 begin, Vector4 end)
    {
        var (first, last) = (0f, 1f);
        for (var side = 0; side < 5; side++)
        {
            var (atBegin, atEnd) = (Inward(begin, side), Inward(end, side));
            if (atBegin < 0 && atEnd < 0)
                (first, last) = (1, 0);
            else if (atBegin < 0)
                first = MathF.Max(first, atBegin / (atBegin - atEnd));
            else if (atEnd < 0)
                last = MathF.Min(last, atBegin / (atBegin - atEnd));
        }
        return (first, last);
    }

    private static bool Inside(Vector4 p)
    {
        for (var side = 0; side < 5; side++)
            if (Inward(p, side) < 0)
                return false;
        return true;
    }

    /// <summary>How far inside this border of the picture a point is. Below 0: outside.</summary>
    private static float Inward(Vector4 p, int side) =>
        side switch
        {
            0 => p.W - Near,
            1 => Edge * p.W - p.X,
            2 => Edge * p.W + p.X,
            3 => Edge * p.W - p.Y,
            _ => Edge * p.W + p.Y,
        };

    private static Vector2 Pixel(Vector4 p, Vector2 origin, Vector2 size) =>
        origin + new Vector2(1 + p.X / p.W, 1 - p.Y / p.W) / 2 * size;
}
