// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Somebody's body as far as it hides what is behind it: upright, from the feet to the top of the head, and as wide as
/// their shoulders. Hair, wings and a coat aren't in it.
/// </summary>
public static class Body
{
    // yalms from the middle to a shoulder, by how tall they are
    private const float Shoulder = 0.15f;
    private const float Narrowest = 0.15f;
    private const float Widest = 0.35f;
    private const float Before = 0.25f; // whatever is this close to a head doesn't hide it, nor whoever shares its spot

    /// <summary>They may stand in the way, however tall they are. Quick to work out, for everybody around us.</summary>
    public static bool MayHide(Vector3 eye, Vector3 head, Vector3 feet) => Through(eye, head, feet, Widest) != null;

    /// <summary>
    /// Whether somebody who stands there, and is so tall, is between the eye and somebody else's head.
    /// </summary>
    public static bool Hides(Vector3 eye, Vector3 head, Vector3 feet, float tall) =>
        tall > 0
        && Through(eye, head, feet, Math.Clamp(tall * Shoulder, Narrowest, Widest)) is var (low, high)
        && low < tall
        && high > 0;

    /// <summary>
    /// How high over their feet the line goes in and out of a round column of this radius, the lower one first. Null:
    /// it passes by, or the eye is inside, as when we look out of our own head.
    /// </summary>
    private static (float Low, float High)? Through(Vector3 eye, Vector3 head, Vector3 feet, float radius)
    {
        var (way, from) = (head - eye, eye - feet);
        var length = way.Length();
        if (!(length > Before) || new Vector2(head.X - feet.X, head.Z - feet.Z).LengthSquared() < Before * Before)
            return null;
        var (flat, side) = (new Vector2(way.X, way.Z), new Vector2(from.X, from.Z));
        var (a, b, c) = (flat.LengthSquared(), Vector2.Dot(flat, side), side.LengthSquared() - radius * radius);
        if (c <= 0)
            return null;
        var under = b * b - a * c;
        if (!(under > 0) || a < 1e-9f)
            return null;
        var root = MathF.Sqrt(under);
        var (into, outOf) = ((-b - root) / a, (-b + root) / a);
        var last = 1 - Before / length;
        if (into < 0 || into > last)
            return null;
        var (one, two) = (from.Y + way.Y * into, from.Y + way.Y * MathF.Min(outOf, last));
        return (MathF.Min(one, two), MathF.Max(one, two));
    }
}
