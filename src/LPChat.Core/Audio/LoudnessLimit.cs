// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// Limits how loud somebody can be. Ordinary speech passes unchanged. It works on sound that isn't played yet, so even
/// the first moment of a scream is limited. Loudness: root mean square, 1 = full scale.
/// </summary>
/// <param name="moment">The most at any moment.</param>
/// <param name="lasting">The most over about half a second.</param>
public sealed class LoudnessLimit(float moment, float lasting)
{
    private const int Block = AudioFormat.Rate / 200; // 5 ms
    private const float Smoothing = 0.0125f; // half a second, in blocks
    private const float Recovery = 1.0035f; // twice as loud again after a second
    private float gain = 1;
    private float power;

    /// <param name="times">Raises both limits, for people whom the player has turned up.</param>
    public void Apply(Span<float> pcm, int channels, float times = 1)
    {
        var size = Block * channels;
        for (var at = 0; at < pcm.Length; at += size)
        {
            var block = pcm.Slice(at, Math.Min(size, pcm.Length - at));
            float sum = 0;
            foreach (ref var sample in block)
            {
                if (!float.IsFinite(sample))
                    sample = 0;
                sum += sample * sample;
            }
            sum /= block.Length;
            power += (sum - power) * Smoothing;
            var most = MathF.Min(
                1,
                MathF.Min(moment * times / MathF.Sqrt(sum + 1e-9f), lasting * times / MathF.Sqrt(power + 1e-9f))
            );
            if (most >= 1 && gain >= 1)
                continue;
            var from = MathF.Min(gain, most);
            gain = MathF.Min(most, gain * Recovery);
            for (var i = 0; i < block.Length; i++)
                block[i] *= from + (gain - from) * i / block.Length;
        }
    }
}
