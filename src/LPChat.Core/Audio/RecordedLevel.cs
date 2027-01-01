// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// How loud the recording of a program is while Windows turns that program down and up, and what it would be if nobody
/// did. A share is how loud the program is, compared to that: 1 is all of it.
/// </summary>
internal sealed class RecordedLevel
{
    // Windows mixes ten milliseconds at a time. What is set while a piece of the recording is worked on is in there so
    // many samples after the end of that piece, from one sample to the next. What somebody else sets may be in there a
    // little earlier or later.
    internal const int Round = AudioFormat.Rate / 100;
    internal const int Delay = 3 * Round + 64;

    /// <summary>
    /// The most that is changed in one round, half a decibel: if a PC takes longer than others, nobody hears so small a
    /// difference.
    /// </summary>
    public const float Step = 1.06f;

    /// <summary>Of what is quieter than that nothing can be made any more.</summary>
    public const float Silent = 0.001f;
    private const float TooLoud = 1.5f;

    private readonly List<(long From, long Sure, float Share)> coming = [];
    private float share = 1; // of the next sample
    private float last = 1; // when all of that has come
    private float limit = 1;

    /// <summary>So many samples, the piece that is worked on included.</summary>
    public long Recorded { get; private set; }

    /// <summary>All of it is in the recording, and nothing is about to change.</summary>
    public bool Full => share == 1 && limit == 1 && coming.Count == 0;

    public void Begin(float now)
    {
        (Recorded, share, last, limit) = (0, now, now, 1);
        coming.Clear();
    }

    /// <summary>Another piece has come.</summary>
    public void Add(int samples) => Recorded += samples;

    /// <summary>We have just set it to that. Null: nothing plays, so nobody knows.</summary>
    public void Set(float? now) => Expect(Recorded + Delay, Recorded + Delay, now);

    /// <summary>Somebody else has set it to that since the last piece.</summary>
    public void Found(float? now) => Expect(Recorded + Delay - 2 * Round, Recorded + Delay + Round, now);

    /// <summary>It is in the recording from then on: possibly, and for sure.</summary>
    private void Expect(long from, long sure, float? now)
    {
        if (now is not { } next || next == last)
            return;
        coming.Add((from, sure, next));
        last = next;
    }

    /// <summary>
    /// How loud the program is at this sample. While that isn't sure, rather too quiet for a moment than too loud.
    /// </summary>
    private float At(long sample)
    {
        for (var n = coming.Count - 1; n >= 0; n--)
            if (coming[n].Sure <= sample)
            {
                share = coming[n].Share;
                coming.RemoveRange(0, n + 1);
                break;
            }
        var most = share;
        foreach (var next in coming)
            if (next.From <= sample)
                most = MathF.Max(most, next.Share);
        return most;
    }

    /// <summary>Makes this piece as loud as it would be.</summary>
    public void Raise(float[] stereo)
    {
        var start = Recorded - stereo.Length / 2;
        var peak = 0f;
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            var now = MathF.Max(coming.Count == 0 ? share : At(start + i / 2), Silent);
            stereo[i] /= now;
            stereo[i + 1] /= now;
            peak = MathF.Max(peak, MathF.Max(MathF.Abs(stereo[i]), MathF.Abs(stereo[i + 1])));
        }
        // No program plays so loud. This is one that isn't turned down yet, as after changing to another output.
        limit = MathF.Min(1, limit * Step);
        if (peak * limit > TooLoud)
            limit = 1 / peak;
        if (limit < 1)
            foreach (ref var sample in stereo.AsSpan())
                sample *= limit;
    }
}
