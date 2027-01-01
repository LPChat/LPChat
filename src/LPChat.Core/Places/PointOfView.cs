// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// Where somebody is from our point of view: how far away and on which side. The side goes by the camera, not by where
/// the character looks. It is 0 where there is no direction, and never NaN. In the game's space y is up, and for a
/// camera that looks along -z, +x is on the right.
/// </summary>
public static class PointOfView
{
    private const float Least = 0.001f; // yalms: the direction of anything shorter is only rounding
    private const float LeastCentre = 0.1f;

    /// <summary>
    /// The level direction the camera looks, one yalm long, out of the matrix from the world to the picture (view times
    /// projection). Null when there is none: the camera looks straight up or down, or the matrix is still empty.
    /// </summary>
    public static Vector3? Ahead(in Matrix4x4 toPicture)
    {
        // The matrix is made for row vectors, so its fourth column gives w: how far in front of the camera a point is.
        // It grows fastest straight ahead.
        var way = new Vector2(toPicture.M14, toPicture.M34);
        var length = way.Length();
        return Counts(length) ? new(way.X / length, 0, way.Y / length) : null;
    }

    /// <summary>
    /// Where the camera is, out of the same matrix: the one spot that is in the middle of the picture from left to
    /// right and from top to bottom, and not ahead at all. Null when there is none, because the matrix is still empty.
    /// </summary>
    public static Vector3? Eye(in Matrix4x4 toPicture)
    {
        var (right, up, ahead) = (
            new Vector3(toPicture.M11, toPicture.M21, toPicture.M31),
            new Vector3(toPicture.M12, toPicture.M22, toPicture.M32),
            new Vector3(toPicture.M14, toPicture.M24, toPicture.M34)
        );
        var eye =
            -(
                toPicture.M41 * Vector3.Cross(up, ahead)
                + toPicture.M42 * Vector3.Cross(ahead, right)
                + toPicture.M44 * Vector3.Cross(right, up)
            ) / Vector3.Dot(right, Vector3.Cross(up, ahead));
        return float.IsFinite(eye.X + eye.Y + eye.Z) ? eye : null;
    }

    /// <summary>
    /// Self and at: the two positions. Ahead: the level direction the camera looks, one yalm long, or null for none.
    /// CentreDistance: within it the side gets weaker, down to 0 on the same spot, so that somebody close to us doesn't
    /// jump from one ear to the other.
    /// </summary>
    public static Nearby Of(Vector3 self, Vector3 at, Vector3? ahead, float centreDistance)
    {
        var to = at - self;
        var (distance, level) = (to.Length(), new Vector2(to.X, to.Z).Length());
        if (ahead is not { } way || !Counts(level))
            return new(distance, 0, At: at);
        // the sine of the angle between the two directions, above 0 on the right
        var side = (to.Z * way.X - to.X * way.Z) / level;
        // compared, because Min and Max hand on a NaN
        var centre = centreDistance > LeastCentre ? centreDistance : LeastCentre;
        var close = distance < centre ? distance / centre : 1;
        return new(distance, Math.Clamp(side * close, -1, 1), At: at);
    }

    /// <summary>Whether something this long has a direction. What is infinite or NaN has none.</summary>
    private static bool Counts(float length) => length is > Least and < float.PositiveInfinity;
}
