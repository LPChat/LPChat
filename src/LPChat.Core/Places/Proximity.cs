// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// How loud somebody is by where they are. The audio thread asks for every voice many times a second, so there is
/// nothing but arithmetic in here.
/// </summary>
public static class Proximity
{
    /// <summary>
    /// What is left of a voice so many yalms away, for whoever hears 25 yalms far. In between it is a straight line. For
    /// any other range all but the first point move, see <see cref="Voice"/>.
    /// </summary>
    private static readonly (float Yalms, float Left)[] voiceFade =
    [
        (2, 1),
        (4, 0.9f),
        (7, 0.73f),
        (10, 0.45f),
        (15, 0.14f),
        (20, 0.06f),
        (25, 0),
    ];

    /// <summary>
    /// 1 up to `full` yalms, 0 from `max` on, and evenly in between. 0 if the distance isn't known. If `full` is the
    /// larger one only `max` counts.
    /// </summary>
    public static float Gain(float distance, float full, float max) =>
        !float.IsFinite(distance) || distance >= max ? 0
        : distance <= full ? 1
        : Held((max - distance) / (max - full)); // the distance is between the two, so they can't be the same

    /// <summary>
    /// What the distance leaves of a voice. Full volume ends at the same distance for every range, and from there to
    /// the end of the range the fade is as long as that is.
    /// </summary>
    public static float Voice(float distance, float max)
    {
        var (first, last) = (voiceFade[0].Yalms, voiceFade[^1].Yalms);
        var yalms = last - Gain(distance, first, max) * (last - first);
        for (var i = 1; i < voiceFade.Length; i++)
            if (yalms < voiceFade[i].Yalms)
            {
                var (from, to) = (voiceFade[i - 1], voiceFade[i]);
                return float.Lerp(from.Left, to.Left, (yalms - from.Yalms) / (to.Yalms - from.Yalms));
            }
        return 0;
    }

    /// <summary>
    /// What Focus leaves: everything up to where full volume ends in its zone, the outside volume from where the fade
    /// ends, and evenly in between. Whoever has no place is outside.
    /// </summary>
    public static float Earmuffs(Nearby n, VoiceSettings s)
    {
        var (zone, outside) = (FocusZone.Of(s), s.EarmuffOutside);
        return outside + (1 - outside) * Gain(n.Distance, zone.Full, zone.End);
    }

    /// <summary>
    /// Between 0 and 1, whatever is in the settings file. Math.Clamp would let a NaN through, and that would spoil
    /// everything that is mixed with it.
    /// </summary>
    private static float Held(float part) => part > 0 ? MathF.Min(part, 1) : 0;
}
