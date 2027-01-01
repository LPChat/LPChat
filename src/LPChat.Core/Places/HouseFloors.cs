// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// The sizes of a house. A small one has a basement and a ground floor, the others have an upper floor as well. None:
/// no house, or rooms on a single floor, as in an apartment.
/// </summary>
public enum HouseSize
{
    None = 0,
    Small = 1,
    Medium = 2,
    Large = 3,
}

/// <summary>
/// What is left of a sound where we are, 1 = as it was sent, by the two ways it can come. Open: it is on our side.
/// Faint: it isn't, or it may not be, and Muffled: how much of that has only what comes through a floor or a wall.
/// Behind: how much it comes the second way, 0 to 1. While somebody changes floors it comes both ways.
/// </summary>
public readonly record struct SoundHere(float Open, float Faint, float Muffled, float Behind)
{
    public static SoundHere Openly(float volume) => new(volume, 0, 0, 0);

    public static SoundHere Faintly(float volume, bool muffled = true) => new(0, volume, muffled ? volume : 0, 1);

    public float Volume => Open + Faint;

    /// <summary>How much of all this is muffled, 0 to 1.</summary>
    public float Muffle => Muffled > 0 ? MathF.Min(Muffled / Volume, 1) : 0;

    public static SoundHere operator *(SoundHere sound, float part) =>
        new(sound.Open * part, sound.Faint * part, sound.Muffled * part, sound.Behind);

    /// <summary>
    /// On the way from one to the other. The one goes as the other comes, so nothing gets louder in between.
    /// </summary>
    public static SoundHere Between(SoundHere from, SoundHere to, float part) =>
        new(
            float.Lerp(from.Open, to.Open, part),
            float.Lerp(from.Faint, to.Faint, part),
            float.Lerp(from.Muffled, to.Muffled, part),
            float.Lerp(from.Behind, to.Behind, part)
        );

    /// <summary>
    /// While Focus, a call, a talking party or an announcement lowers everything to this. What comes from another floor
    /// is that faint by itself, and lowered once more nothing would be left of it. So it is only never louder than
    /// this, and with several of them at once the lowest counts.
    /// </summary>
    public SoundHere Lowered(float to)
    {
        var faint = MathF.Min(Faint, to * Behind);
        return new(Open * to, faint, Faint > 0 ? Muffled * (faint / Faint) : 0, Behind);
    }
}

/// <summary>
/// The floors of a house, by one rule for voices, music and the DJ booth: from another floor everything is fainter and
/// muffled, wherever in the house, and silent only where it would be on the same floor, too. Which floor somebody is on
/// only goes by their height in the house, so whoever stands on a stage or a loft is still on the floor below it. On the
/// way from one floor to the next see <see cref="Climb"/>.
/// </summary>
public static class HouseFloors
{
    private const float Storey = 7; // in every house the basement is at -7 yalms, the ground floor at 0, the next at 7

    // On the stairs the next floor begins where one's head is above it. Under a ceiling nothing that one can stand on
    // is so high.
    private const float Head = 1.25f;
    private const float Play = 0.25f; // up and down, so that a step to and fro on the stairs changes nothing

    // Who goes up the stairs is on the next floor a little more with every step. That begins so high, and at first
    // there is little of it, because a loft is about as high, and whoever climbs onto one stays on the same floor.
    private const float WayFrom = 4;
    private const float Slowly = 1.5f;

    // so far under and over the level of a floor there is still that floor: it has steps, and the hall of a mansion,
    // too
    private const float Under = 0.3f;
    private const float Over = 1.3f;

    // On the stairs the next floor can begin between two people who stand side by side. For them it doesn't count.
    private const float Beside = 2;
    private const float StillBeside = 3;

    /// <summary>
    /// What comes through a floor, before it is muffled. The same for voices and music, in every house.
    /// </summary>
    public const float Through = 0.45f;

    // of that this much is left two floors away, and at the other end of a large house
    private const float FromSecond = 0.8f;
    private const float FarAway = 0.9f;
    private const float FarEnd = 40; // yalms

    /// <summary>
    /// The floor somebody is on: 0 is the ground floor, -1 the basement, 1 the upper floor. Before: where they were a
    /// moment ago, if that is known.
    /// </summary>
    public static int Of(HouseSize size, float height, int? before = null)
    {
        bool Reaches(int floor)
        {
            var play =
                before is not { } was ? 0
                : was < floor ? Play
                : -Play;
            return height > floor * Storey - Head + play;
        }

        return size == HouseSize.None ? 0
            : size != HouseSize.Small && Reaches(1) ? 1
            : Reaches(0) ? 0
            : -1;
    }

    /// <summary>Whether this height is a floor of the house, and no stairs, loft or stage.</summary>
    internal static bool IsFloor(HouseSize size, float height)
    {
        for (var floor = size == HouseSize.None ? 0 : -1; floor <= Top(size); floor++)
            if (height >= floor * Storey - Under && height <= floor * Storey + Over)
                return true;
        return false;
    }

    private static int Top(HouseSize size) => size is HouseSize.Medium or HouseSize.Large ? 1 : 0;

    /// <summary>
    /// How far somebody at this height is on the way from one floor to the next: 0.5 is in the middle between the
    /// ground floor and the one above it.
    /// </summary>
    public static float Way(HouseSize size, float height)
    {
        if (size == HouseSize.None)
            return 0;
        if (!(height > -Storey))
            return -1;
        if (height >= Top(size) * Storey)
            return Top(size);
        var below = MathF.Floor(height / Storey);
        var up = (height - below * Storey - WayFrom) / (Storey - WayFrom);
        return below + MathF.Pow(Math.Clamp(up, 0, 1), Slowly);
    }

    /// <summary>
    /// Two who are so many yalms apart stand side by side, where no floor counts. Before: they did a moment ago.
    /// </summary>
    public static bool AreBeside(float yalms, bool before) => yalms < (before ? StillBeside : Beside);

    /// <summary>
    /// What is left of a sound. Floors: how many are between it and us, and on the way from one number to the next also
    /// something in between. Near: what the same distance leaves of it on one floor. From another one it is at most so
    /// much of that, see <see cref="Dullness"/>, and it ends where that ends.
    /// </summary>
    public static SoundHere Hear(float floors, float yalms, float near, float most)
    {
        if (floors <= 0)
            return SoundHere.Openly(near);
        var far = yalms > Stage.NearYalms ? (yalms - Stage.NearYalms) / (FarEnd - Stage.NearYalms) : 0;
        var through =
            Through
            * float.Lerp(1, FromSecond, Math.Clamp(floors - 1, 0, 1))
            * float.Lerp(1, FarAway, MathF.Min(far, 1));
        return SoundHere.Between(
            SoundHere.Openly(near),
            SoundHere.Faintly(MathF.Min(through, near * most)),
            MathF.Min(floors, 1)
        );
    }
}
