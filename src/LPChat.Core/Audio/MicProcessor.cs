// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Runtime.InteropServices;

namespace LPChat.Core;

/// <summary>
/// Where the bundled native libraries are. The plugin sets it, because in the game the base directory is the game's.
/// </summary>
public static class NativeFiles
{
    public static string Folder { get; set; } = AppContext.BaseDirectory;

    /// <summary>Call once, after everything is closed and before the assembly is unloaded.</summary>
    public static void Unload() => ServerLink.Shutdown();
}

/// <summary>
/// RNNoise (BSD, Xiph/Mozilla), the native library from the MIT package YellowDogMan.RRNoise.NET. 10 ms blocks at 48
/// kHz.
/// </summary>
public sealed unsafe class NoiseSuppressor : IDisposable
{
    private const int Block = 480;

    private static readonly Lazy<nint> library = new(() =>
        NativeLibrary.Load(Path.Combine(NativeFiles.Folder, "rnnoise.dll"))
    );

    private static readonly Lazy<nint> process = new(() =>
        NativeLibrary.GetExport(library.Value, "rnnoise_process_frame")
    );

    private nint state = ((delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(library.Value, "rnnoise_create"))(0);

    public void Process(Span<short> pcm)
    {
        ObjectDisposedException.ThrowIf(state == 0, this);
        Span<float> samples = stackalloc float[Block];
        for (var at = 0; at + Block <= pcm.Length; at += Block)
        {
            for (var i = 0; i < Block; i++)
                samples[i] = pcm[at + i]; // RNNoise works in 16-bit units
            fixed (float* pointer = samples)
                ((delegate* unmanaged<nint, float*, float*, float>)process.Value)(state, pointer, pointer);
            for (var i = 0; i < Block; i++)
                pcm[at + i] = (short)Math.Clamp(samples[i], short.MinValue, short.MaxValue);
        }
    }

    public void Dispose()
    {
        if (state != 0)
            ((delegate* unmanaged<nint, void>)NativeLibrary.GetExport(library.Value, "rnnoise_destroy"))(state);
        state = 0;
    }
}

/// <summary>
/// A microphone frame on its way out: noise suppression, volume, then a gate that stays shut below the activation
/// threshold. Each opening of the microphone gets a new one, so nothing in it can end up in another conversation.
/// </summary>
public sealed class MicProcessor : IDisposable
{
    private const int HoldFrames = 15; // 300 ms, so the gate does not chatter between words
    private const int LookBack = 2; // 40 ms from before the gate opened, so the first sound of a word is not cut
    private readonly Queue<short[]> before = new();
    private NoiseSuppressor? suppressor;
    private int hold;

    /// <summary>
    /// What the meter shows: loudness after suppression and volume, on the same scale as the threshold.
    /// </summary>
    public float Meter { get; private set; }

    /// <summary>0..1 to a loudness of -60..0 dB below full scale.</summary>
    public static float Threshold(float setting) => MathF.Pow(10, (setting * 60 - 60) / 20);

    public static float Scale(float level) => level <= 0 ? 0 : Math.Clamp(1 + 20 * MathF.Log10(level) / 60, 0, 1);

    /// <summary>The frames to send now: none while quiet, usually one, a few when the gate opens.</summary>
    public IReadOnlyList<short[]> Process(short[] pcm, VoiceSettings settings)
    {
        if (settings.NoiseSuppression)
            (suppressor ??= new()).Process(pcm);
        else if (suppressor != null)
        {
            suppressor.Dispose();
            suppressor = null;
        }
        var volume = Math.Clamp(settings.MicVolume, 0, 2);
        if (volume != 1)
            for (var i = 0; i < pcm.Length; i++)
                pcm[i] = (short)Math.Clamp(pcm[i] * volume, short.MinValue, short.MaxValue);
        var level = AudioFormat.Level(pcm);
        Meter = Scale(level);
        if (settings.ActivationThreshold <= 0)
            return [pcm];
        if (level >= Threshold(settings.ActivationThreshold))
        {
            hold = HoldFrames;
            if (before.Count == 0)
                return [pcm];
            short[][] all = [.. before, pcm];
            before.Clear();
            return all;
        }
        if (hold > 0)
        {
            hold--;
            return [pcm];
        }
        before.Enqueue(pcm);
        if (before.Count > LookBack)
            before.Dequeue();
        return [];
    }

    public void Dispose() => suppressor?.Dispose();
}
