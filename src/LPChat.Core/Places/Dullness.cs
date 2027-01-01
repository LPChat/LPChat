// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// How dull it sounds what comes from another floor. That is up to the player, see <see
/// cref="VoiceSettings.FloorMuffle"/>: 0 is clear, <see cref="AtFirst"/> as it was made, and 1 very dull. Music is
/// always duller than voices, in which one wants to follow the words.
/// </summary>
public static class Dullness
{
    public const float AtFirst = 0.5f;

    // Hz: only what is below comes through
    private const float Clear = 20_000;
    private const float Voices = 1800;
    private const float DullestVoices = 500;
    private const float Music = 700;
    private const float DullestMusic = 250;

    // From another floor a sound is at most so much of what the same distance leaves of it on ours. Dull it can be all
    // of that, because for the ear the filter takes the rest. Clear it has to be less.
    private const float MostClear = 0.8f;

    private static float Held(float slider) => float.IsNaN(slider) ? AtFirst : Math.Clamp(slider, 0, 1);

    /// <summary>
    /// For a filter of two stages: how much of a sample goes into each of them. 1: all of it, so nothing is filtered.
    /// </summary>
    private static float Filter(float slider, float half, float dullest)
    {
        var part = Held(slider) / AtFirst;
        if (part <= 0)
            return 1;
        var hz = part < 1 ? Clear * MathF.Pow(half / Clear, part) : half * MathF.Pow(dullest / half, part - 1);
        return 1 - MathF.Exp(-2 * MathF.PI * hz / AudioFormat.Rate);
    }

    public static float OfVoices(float slider) => Filter(slider, Voices, DullestVoices);

    public static float OfMusic(float slider) => Filter(slider, Music, DullestMusic);

    public static float Most(float slider) => float.Lerp(MostClear, 1, MathF.Min(Held(slider) / AtFirst, 1));
}
