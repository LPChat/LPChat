// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using Concentus;
using Concentus.Enums;

namespace LPChat.Core;

/// <summary>Something a DJ can play from: a running program, or an input device.</summary>
public sealed record MusicSource(string Name, int? App, string? Device)
{
    /// <summary>What the names of input devices begin with, and no others.</summary>
    public const string Input = "Input: ";

    /// <summary>As far as a program is turned down for its DJ, see <see cref="OwnVolume"/>.</summary>
    public const float Quietest = 0.01f;

    /// <summary>
    /// And if they have muted it. Nobody hears that, and there is still enough of it to make the sound for everybody
    /// else.
    /// </summary>
    public const float Muted = 0.001f;

    /// <summary>An input device can't be turned down for its DJ.</summary>
    public static bool IsInput(string? name) => name?.StartsWith(Input, StringComparison.Ordinal) == true;
}

/// <summary>
/// What we send for 40 ms of music: kind 2, big-endian stream number (new for every start), sequence number, Opus
/// packet in stereo. For people in other channels there is a small one of the same sound: kind 3, with the same two
/// numbers.
/// </summary>
public static class MusicPacket
{
    public const byte Kind = 2;
    public const byte SmallKind = 3;
    public const int Header = 9;
    public const int MaxOpus = 1100; // fits one network packet
    public const int MaxSmall = 400 - Header;
    public const int Frame = 1920; // 40 ms: half the overhead of voice, and music may be a little late

    public static byte[] Write(uint stream, uint seq, ReadOnlySpan<byte> opus, byte kind = Kind)
    {
        var packet = new byte[Header + opus.Length];
        packet[0] = kind;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1), stream);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(5), seq);
        opus.CopyTo(packet.AsSpan(Header));
        return packet;
    }
}

public sealed class MusicEncoder : IDisposable
{
    public const int Bitrate = 128000;
    public const int SmallBitrate = Bitrate / 3;
    private readonly IOpusEncoder encoder = New(Bitrate);
    private IOpusEncoder? small; // only there while somebody needs it
    private readonly byte[] buffer = new byte[MusicPacket.MaxOpus];
    private readonly uint stream = (uint)Random.Shared.NextInt64(1L << 32);
    private uint seq;

    private static IOpusEncoder New(int bitrate)
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        var encoder = OpusCodecFactory.CreateEncoder(AudioFormat.Rate, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = bitrate;
        encoder.SignalType = OpusSignal.OPUS_SIGNAL_MUSIC;
        encoder.Complexity = 5;
        return encoder;
    }

    /// <summary>Half of the bytes, to save traffic.</summary>
    public bool Thrifty
    {
        get => encoder.Bitrate == Bitrate / 2;
        set
        {
            if (value != Thrifty)
                encoder.Bitrate = value ? Bitrate / 2 : Bitrate;
        }
    }

    public byte[] Encode(float[] stereo) =>
        MusicPacket.Write(
            stream,
            seq++,
            buffer.AsSpan(0, encoder.Encode(stereo, MusicPacket.Frame, buffer, buffer.Length))
        );

    /// <summary>
    /// The frame that was just encoded once more, in a third of the bytes. It has the same numbers, so that a listener
    /// can change from one to the other without a gap.
    /// </summary>
    public byte[] EncodeSmall(float[] stereo)
    {
        small ??= New(SmallBitrate);
        small.Bitrate = Thrifty ? SmallBitrate / 2 : SmallBitrate;
        return MusicPacket.Write(
            stream,
            seq - 1,
            buffer.AsSpan(0, small.Encode(stereo, MusicPacket.Frame, buffer, MusicPacket.MaxSmall)),
            MusicPacket.SmallKind
        );
    }

    /// <summary>Nobody needs the small one any more. The next time it begins with a new encoder.</summary>
    public void EndSmall()
    {
        small?.Dispose();
        small = null;
    }

    public void Dispose()
    {
        encoder.Dispose();
        EndSmall();
    }
}

/// <summary>
/// Our own music on its way out: one source, as loud as it comes, fades, and lowering while they talk. There is no
/// noise suppression and no activation threshold.
/// </summary>
/// <param name="small">Whether somebody needs the small packets as well.</param>
/// <param name="own">How loud the DJ hears it. Null: as it is.</param>
internal sealed class MusicSender(
    MusicSource source,
    VoiceSettings settings,
    Func<bool> talking,
    Func<bool> thrifty,
    Func<bool> small,
    Action<byte[]> send,
    OwnVolume? own = null
) : IDisposable
{
    private const float Quick = 1f / (0.1f * AudioFormat.Rate); // 100 ms
    private readonly MusicEncoder encoder = new();
    private readonly float[] pending = new float[MusicPacket.Frame * 2];
    private readonly Lock sync = new();
    private IDisposable? input;
    private OwnVolume.Hold? hold;
    private int filled;
    private float fade;
    private float gain = -1;
    private bool closed;
    private float level;
    private long measured;
    private long clipped;
    private long heard = Environment.TickCount64;

    public MusicSource Source => source;
    public volatile bool Stopping;

    /// <summary>Loudest sample lately, before fades.</summary>
    public float Level => Environment.TickCount64 - Volatile.Read(ref measured) < 400 ? level : 0;
    public bool Clipping => Environment.TickCount64 - Volatile.Read(ref clipped) < 2000;
    public bool Silent => Environment.TickCount64 - Volatile.Read(ref heard) > 3000;

    /// <summary>
    /// Opens the source; may take a moment, so never on the game's thread. Ended: the program was closed.
    /// </summary>
    public void Open(IAudioBackend audio, Action ended)
    {
        var held = source.App is { } program ? own?.Begin(program) : null;
        IDisposable? opened = null;
        try
        {
            lock (sync)
                hold = held;
            opened = audio.OpenMusic(source, Feed, ended);
            lock (sync)
                if (!closed)
                    (input, opened, held) = (opened, null, null);
        }
        finally
        {
            opened?.Dispose();
            held?.Dispose();
        }
    }

    private void Feed(float[] stereo)
    {
        lock (sync)
        {
            if (closed)
                return;
            hold?.Raise(stereo);
            foreach (var sample in stereo)
            {
                pending[filled++] = sample;
                if (filled < pending.Length)
                    continue;
                filled = 0;
                SendFrame();
            }
        }
    }

    private void SendFrame()
    {
        var step = settings.MusicFade <= 0.05f ? 1 : 1 / (Math.Min(settings.MusicFade, 10) * AudioFormat.Rate);
        var goal = settings.MusicTalkover && talking() ? Math.Clamp(settings.LowerTo, 0, 1) : 1;
        if (gain < 0)
            gain = goal;
        float peak = 0;
        for (var i = 0; i < pending.Length; i += 2)
        {
            fade = Stopping ? MathF.Max(0, fade - step) : MathF.Min(1, fade + step);
            gain += (goal - gain) * Quick;
            for (var side = i; side < i + 2; side++)
            {
                peak = MathF.Max(peak, MathF.Abs(pending[side]));
                pending[side] = Math.Clamp(pending[side] * gain * fade, -1, 1);
            }
        }
        var now = Environment.TickCount64;
        level = MathF.Max(peak, Level * 0.8f);
        Volatile.Write(ref measured, now);
        if (peak >= 0.99f)
            Volatile.Write(ref clipped, now);
        if (peak > 0.001f)
            Volatile.Write(ref heard, now);
        encoder.Thrifty = thrifty();
        send(encoder.Encode(pending));
        if (small())
            send(encoder.EncodeSmall(pending));
        else
            encoder.EndSmall();
    }

    public void Dispose()
    {
        IDisposable? was;
        lock (sync)
            (was, input, closed) = (input, null, true);
        hold?.Dispose();
        was?.Dispose(); // waits for the capture thread, which may be waiting for the lock
        lock (sync)
            encoder.Dispose();
    }
}

/// <summary>
/// One DJ's music as a guest hears it: packets put back in order, decoded when due, and played in step with the DJ's
/// clock. Volume, muffling, gaps and ends are always ramps, so nothing clicks.
/// </summary>
public sealed class MusicVoice : IDisposable
{
    private const int Target = AudioFormat.Rate / 5; // 200 ms in store
    private const int Edge = 240; // 5 ms
    private const float Inaudible = 0.0001f; // 80 dB down
    private const float GainRate = 1f / (0.05f * AudioFormat.Rate);
    private const float MuffleRate = 1f / (0.15f * AudioFormat.Rate);

    private readonly IOpusDecoder decoder;
    private readonly SortedList<uint, byte[]> waiting = [];
    private readonly Lock sync = new();
    private readonly LoudnessLimit loudness = new(0.7f, 0.45f); // the loudest records are just below
    private readonly float[] frame = new float[MusicPacket.Frame * 2];
    private float[] store = new float[16 * MusicPacket.Frame * 2]; // decoded, not yet played
    private int stored; // in stereo samples
    private double at = Resample.Before; // where we read in the store, between two samples
    private double fill = Target;
    private uint stream;
    private uint next;
    private bool playing;
    private long lastPush = Environment.TickCount64;
    private float gain;
    private float muffle;
    private float edge;

    // the low-pass filter has two stages for each side
    private float low1L;
    private float low1R;
    private float low2L;
    private float low2R;

    public MusicVoice()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        decoder = OpusCodecFactory.CreateDecoder(AudioFormat.Rate, 2);
        stored = Resample.Before; // silence to start from
    }

    public long FramesReceived { get; private set; }

    /// <summary>Nothing has come for a while and nothing is left.</summary>
    public bool Over
    {
        get
        {
            lock (sync)
                return !playing && Environment.TickCount64 - lastPush > 5000;
        }
    }

    public void Push(uint from, uint seq, ReadOnlySpan<byte> opus)
    {
        if (opus.Length is 0 or > MusicPacket.MaxOpus)
            return;
        lock (sync)
        {
            if (from != stream || FramesReceived == 0 || seq > next + 250)
            {
                (stream, next) = (from, seq); // the DJ started again, or we were away for ten seconds
                waiting.Clear();
                playing = false;
            }
            if (seq < next || !waiting.TryAdd(seq, opus.ToArray()))
                return; // too late, or twice
            FramesReceived++;
            lastPush = Environment.TickCount64;
        }
    }

    private int Ahead => waiting.Count == 0 ? 0 : (int)(waiting.Keys[^1] - next + 1) * MusicPacket.Frame;
    private int Remaining => stored - Resample.After - (int)at; // samples that can still be played

    /// <summary>
    /// The music has faded out completely, so nothing is decoded. When it is to be heard again it begins like after any
    /// gap, with what the DJ plays then.
    /// </summary>
    private void Skip()
    {
        if (waiting.Count > 0)
            next = waiting.Keys[^1] + 1;
        waiting.Clear();
        if (!playing)
            return;
        (playing, edge, gain) = (false, 0, 0);
        Array.Clear(store);
        (stored, at) = (Resample.Before, Resample.Before);
        (low1L, low1R, low2L, low2R) = (0, 0, 0, 0);
        decoder.ResetState();
    }

    private void Decode()
    {
        waiting.Remove(next++, out var opus);
        try
        {
            decoder.Decode(opus ?? [], frame, MusicPacket.Frame, false); // a lost one is guessed from the last
        }
        catch (Exception) // not a valid Opus packet
        {
            Array.Clear(frame);
            decoder.ResetState();
        }
        loudness.Apply(frame, 2);
        if ((stored + MusicPacket.Frame) * 2 > store.Length)
        {
            var from = (int)at - Resample.Before;
            Array.Copy(store, from * 2, store, 0, (stored - from) * 2);
            stored -= from;
            at -= from;
            if ((stored + MusicPacket.Frame) * 2 > store.Length)
                Array.Resize(ref store, store.Length * 2);
        }
        frame.CopyTo(store, stored * 2);
        stored += MusicPacket.Frame;
    }

    /// <param name="toMuffle">0 to 1: how much of it has only what comes through a floor or a wall.</param>
    /// <param name="filter">What that is, see <see cref="Dullness.OfMusic"/>.</param>
    public void MixInto(Span<float> stereo, float toGain, float toMuffle, float? filter = null)
    {
        var through = filter ?? Dullness.OfMusic(Dullness.AtFirst);
        lock (sync)
        {
            if (toGain <= 0 && gain < Inaudible)
            {
                Skip();
                return;
            }
            if (!playing)
            {
                if (Remaining + Ahead < Target && !(waiting.Count > 0 && Environment.TickCount64 - lastPush > 300))
                    return;
                // when it starts, also after a gap, it isn't further behind the DJ than needed
                while (Remaining + Ahead > Target + 2 * MusicPacket.Frame)
                    waiting.Remove(next++);
                (playing, fill) = (true, Remaining + Ahead);
            }
            // The clocks of two PCs are never quite the same. Playing up to 0.2% faster or slower keeps the store
            // level.
            fill += (Remaining + Ahead - fill) * 0.02;
            var step = 1 + Math.Clamp((fill - Target) / Target * 0.004, -0.002, 0.002);
            for (var i = 0; i + 1 < stereo.Length; i += 2)
            {
                while (Remaining < 2 * Edge && Ahead > 0)
                    Decode();
                if (Remaining <= 0)
                {
                    playing = false;
                    return;
                }
                edge = Remaining < Edge ? MathF.Min(edge, Remaining / (float)Edge) : MathF.Min(1, edge + 1f / Edge);
                gain += (toGain - gain) * GainRate;
                muffle += (toMuffle - muffle) * MuffleRate;
                var (left, right) = Resample.Read(store, at);
                at += step;
                low1L += (left - low1L) * through;
                low1R += (right - low1R) * through;
                low2L += (low1L - low2L) * through;
                low2R += (low1R - low2R) * through;
                var total = gain * edge;
                stereo[i] += (left + (low2L - left) * muffle) * total;
                stereo[i + 1] += (right + (low2R - right) * muffle) * total;
            }
        }
    }

    public void Dispose()
    {
        lock (sync)
            decoder.Dispose();
    }

    /// <summary>
    /// Reads stereo between two samples with a 16-point windowed sinc. At a whole position it returns that sample
    /// unchanged.
    /// </summary>
    private static class Resample
    {
        public const int Before = 7;
        public const int After = 8;
        private const int Taps = 16;
        private const int Phases = 256;
        private static readonly float[] table = Build();

        private static float[] Build()
        {
            var weights = new float[(Phases + 1) * Taps];
            for (var phase = 0; phase <= Phases; phase++)
            {
                double sum = 0;
                for (var tap = 0; tap < Taps; tap++)
                {
                    var distance = tap - Before - phase / (double)Phases;
                    var weight =
                        Math.Abs(distance) >= Taps / 2
                            ? 0
                            : (Math.Abs(distance) < 1e-9 ? 1 : Math.Sin(Math.PI * distance) / (Math.PI * distance))
                                * (
                                    0.42
                                    + 0.5 * Math.Cos(Math.PI * distance / (Taps / 2))
                                    + 0.08 * Math.Cos(2 * Math.PI * distance / (Taps / 2))
                                );
                    sum += weight;
                    weights[phase * Taps + tap] = (float)weight;
                }
                for (var tap = 0; tap < Taps; tap++)
                    weights[phase * Taps + tap] /= (float)sum;
            }
            return weights;
        }

        public static (float L, float R) Read(float[] stereo, double at)
        {
            var whole = (int)at;
            var phase = (at - whole) * Phases;
            var (row, part) = ((int)phase * Taps, (float)(phase - (int)phase));
            var from = (whole - Before) * 2;
            float left = 0;
            float right = 0;
            for (var tap = 0; tap < Taps; tap++)
            {
                var weight = table[row + tap] + (table[row + Taps + tap] - table[row + tap]) * part;
                left += stereo[from + 2 * tap] * weight;
                right += stereo[from + 2 * tap + 1] * weight;
            }
            return (left, right);
        }
    }
}
