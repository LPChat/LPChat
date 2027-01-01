// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// From which side a voice comes. The ear on that side always gets the whole loudness, so turning the camera makes
/// nobody quieter. The other ear gets less by the equal power rule of mixing desks, so that the voice moves evenly
/// while the camera turns.
/// </summary>
public static class Sides
{
    /// <param name="loudness">1 is as it was sent. It is more if the player has turned somebody up.</param>
    /// <param name="side">-1 is entirely on the left, 1 entirely on the right, and 0 is neither.</param>
    public static (float Left, float Right) Of(float loudness, float side)
    {
        if (!float.IsFinite(loudness) || loudness <= 0)
            return (0, 0); // a NaN would spoil everything it is mixed with
        var away = float.IsNaN(side) ? 0 : MathF.Min(1, MathF.Abs(side));
        var other = loudness * MathF.Sqrt((1 - away) / (1 + away));
        return side < 0 ? (loudness, other) : (other, loudness);
    }
}
