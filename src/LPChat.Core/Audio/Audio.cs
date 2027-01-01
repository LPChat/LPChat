// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;

namespace LPChat.Core;

public static class AudioFormat
{
    public const int Rate = 48000;
    public const int Frame = 960; // 20 ms mono

    public static float Level(ReadOnlySpan<short> pcm)
    {
        double sum = 0;
        foreach (var s in pcm)
            sum += (double)s * s;
        return pcm.Length == 0 ? 0 : (float)(Math.Sqrt(sum / pcm.Length) / 32768);
    }

    public static float Level(ReadOnlySpan<float> pcm)
    {
        float sum = 0;
        foreach (var s in pcm)
            sum += s * s;
        return pcm.Length == 0 ? 0 : MathF.Sqrt(sum / pcm.Length);
    }
}

/// <summary>A capture device. Nothing may be opened before <see cref="Start"/>.</summary>
public interface IMicSource : IDisposable
{
    event Action<short[]>? Frame;

    /// <summary>The device went away or failed, and nothing more comes from it.</summary>
    event Action? Ended;
    void Start();
}

public interface IAudioBackend
{
    IReadOnlyList<string> InputDevices();
    IReadOnlyList<string> OutputDevices();
    IMicSource CreateMic(string? device);

    /// <summary>Ended: the device went away or failed. It may also be called for one that we close.</summary>
    IDisposable StartOutput(string? device, ISampleProvider source, Action ended);

    /// <summary>What a DJ can play from. May take a moment.</summary>
    IReadOnlyList<MusicSource> MusicSources();

    /// <summary>
    /// Starts it. Samples: interleaved 48 kHz stereo. Ended: the program was closed, or the device is gone.
    /// </summary>
    IDisposable OpenMusic(MusicSource source, Action<float[]> samples, Action ended);

    /// <summary>The volumes of all programs on this PC. Null: they can't be changed.</summary>
    IVolumeMixer? OpenMixer() => null;
}

/// <summary>
/// What we send for 20 ms of speech: kind 1, or 4 for what is part of an announcement, big-endian sequence number, Opus
/// packet.
/// </summary>
public static class VoicePacket
{
    public const byte Kind = 1;
    public const byte Announced = 4;
    public const int Header = 5;
    public const int MaxOpus = 200; // the encoder needs 80 on average, 135 at most

    public static byte[] Write(uint seq, ReadOnlySpan<byte> opus)
    {
        var packet = new byte[Header + opus.Length];
        packet[0] = Kind;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1), seq);
        opus.CopyTo(packet.AsSpan(Header));
        return packet;
    }
}

public sealed class VoiceEncoder : IDisposable
{
    private readonly IOpusEncoder encoder;
    private readonly byte[] buffer = new byte[VoicePacket.MaxOpus];

    static VoiceEncoder() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public VoiceEncoder()
    {
        encoder = OpusCodecFactory.CreateEncoder(AudioFormat.Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = 32000;
        encoder.Complexity = 5;
    }

    /// <summary>The number of the last packet. They begin at 1, so 0 means none.</summary>
    public uint Last { get; private set; }

    /// <summary>
    /// Half of the bytes, to save traffic. Words stay clear, but the voice sounds duller.
    /// </summary>
    public bool Thrifty
    {
        get => encoder.Bitrate == 16000;
        set
        {
            if (value != Thrifty)
                encoder.Bitrate = value ? 16000 : 32000;
        }
    }

    /// <summary>
    /// The first frame after a pause. The encoder forgets the last few milliseconds it still holds, so a new word
    /// carries nothing of an older one. The first 5 ms fade in, so that it doesn't click.
    /// </summary>
    public byte[] EncodeFirst(short[] pcm)
    {
        encoder.ResetState();
        var soft = (short[])pcm.Clone();
        for (var i = 0; i < 240; i++)
            soft[i] = (short)(soft[i] * i / 240);
        return Encode(soft);
    }

    public byte[] Encode(short[] pcm) =>
        VoicePacket.Write(++Last, buffer.AsSpan(0, encoder.Encode(pcm, AudioFormat.Frame, buffer, buffer.Length)));

    public void Dispose() => encoder.Dispose();
}

/// <summary>
/// One remote speaker: decoder, order of packets, loudness limit and a small jitter buffer. While they are silent there
/// is no decoder.
/// </summary>
/// <param name="seats">Those of the place they talk in. Whoever finds none free is not heard.</param>
public sealed class PeerVoice(Seats? seats = null) : IDisposable
{
    private const int Prebuffer = 3;
    private const int MaxFrames = 10;
    private const int Edge = 240; // 5 ms of fading, because sound that starts or stops at full loudness clicks
    private IOpusDecoder? decoder; // only while they talk, and with a seat
    private bool disposed;
    private readonly LoudnessLimit loudness = new(0.4f, 0.25f); // a loud talker close to the microphone is just below
    private readonly Meter early = new(MaxFrames, 60);
    private readonly Queue<float[]> frames = new();
    private readonly Lock sync = new();
    private int offset;
    private bool primed;
    private uint? last;
    private long lastPush;

    static PeerVoice() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    /// <summary>Talking, or was a moment ago.</summary>
    internal bool Awake => Volatile.Read(ref decoder) != null;

    /// <summary>When their last packet came.</summary>
    internal long LastPush => Volatile.Read(ref lastPush);

    public long FramesReceived { get; private set; }
    public float Level { get; private set; }
    public bool Speaking => Louder(0.005f);

    public bool Louder(float level) => Environment.TickCount64 - Volatile.Read(ref lastPush) < 200 && Level > level;

    public void Push(uint seq, ReadOnlySpan<byte> opus)
    {
        if (opus.Length is 0 or > VoicePacket.MaxOpus)
            return;
        lock (sync)
        {
            var gap = last is { } l ? unchecked((int)(seq - l)) : 1;
            if (gap <= 0)
                return; // late or duplicate
            if (decoder == null)
            {
                if (disposed || seats?.Take(this) == false)
                    return;
                decoder = OpusCodecFactory.CreateDecoder(AudioFormat.Rate, 1);
            }
            // Only as much is decoded as can be played. After a stall the newest frames take the place of the oldest,
            // up to a limit.
            if (frames.Count < MaxFrames || early.Take())
            {
                last = seq;
                try
                {
                    if (frames.Count == 0 && Environment.TickCount64 - lastPush > 200)
                        decoder.ResetState();
                    for (var i = 1; i < Math.Min(gap, 4) && frames.Count < MaxFrames; i++)
                        Add([]);
                    Level = AudioFormat.Level(Add(opus));
                    FramesReceived++;
                }
                catch (Exception) // not a valid Opus packet
                {
                    decoder.ResetState();
                    Level = 0;
                    Keep(new float[AudioFormat.Frame]); // silence of the same length
                }
            }
            Volatile.Write(ref lastPush, Environment.TickCount64);
        }
    }

    /// <summary>Decodes a packet into the queue. Without one, the decoder guesses what was lost.</summary>
    private float[] Add(ReadOnlySpan<byte> opus)
    {
        var pcm = new float[AudioFormat.Frame];
        decoder!.Decode(opus, pcm, AudioFormat.Frame, false);
        loudness.Apply(pcm, 1);
        Keep(pcm);
        return pcm;
    }

    private void Keep(float[] pcm)
    {
        if (frames.Count >= MaxFrames)
        {
            frames.Dequeue();
            offset = 0;
        }
        frames.Enqueue(pcm);
    }

    /// <summary>Gives back the decoder and the seat after a second of silence.</summary>
    internal void Rest()
    {
        lock (sync)
        {
            if (frames.Count == 0 && Environment.TickCount64 - lastPush > 1000)
                GiveBack();
        }
    }

    /// <summary>
    /// Gives the seat to somebody who has something to say, if we have been quiet since then. It never waits: two who
    /// want each other's seat would wait for ever.
    /// </summary>
    internal bool MakeRoom(long since)
    {
        if (!sync.TryEnter())
            return false;
        try
        {
            if (lastPush > since)
                return false;
            Clear();
            GiveBack();
            return true;
        }
        finally
        {
            sync.Exit();
        }
    }

    private void GiveBack()
    {
        if (decoder == null)
            return;
        decoder.Dispose();
        decoder = null;
        settled = false;
        seats?.Leave(this);
    }

    private float lastLeft;
    private float lastRight;
    private float lastMuffle;
    private float edge;
    private bool settled;

    // the low-pass filter has two stages, as for music
    private float low1;
    private float low2;

    /// <param name="muffle">0 to 1: how much of it has only what comes through a floor.</param>
    /// <param name="filter">What that is, see <see cref="Dullness.OfVoices"/>.</param>
    public void MixInto(Span<float> stereo, float left, float right, float muffle = 0, float? filter = null)
    {
        const int Ramp = 480; // 10 ms: a volume change is quick but never a click
        var through = filter ?? Dullness.OfVoices(Dullness.AtFirst);
        lock (sync)
        {
            // after a silence it doesn't start from the old volume: they may have been muted since
            var (fromLeft, fromRight, fromMuffle) = settled ? (lastLeft, lastRight, lastMuffle) : (left, right, muffle);
            (lastLeft, lastRight, lastMuffle, settled) = (left, right, muffle, true);
            var filtered = muffle > 0 || fromMuffle > 0;
            if (!primed)
                primed = frames.Count >= Prebuffer || (frames.Count > 0 && Environment.TickCount64 - lastPush > 80);
            if (!primed)
                return;
            for (var i = 0; i + 1 < stereo.Length; i += 2)
            {
                if (!frames.TryPeek(out var frame))
                {
                    primed = false;
                    edge = 0;
                    return;
                }
                edge =
                    frames.Count == 1 && frame.Length - offset < Edge
                        ? MathF.Min(edge, (frame.Length - offset) / (float)Edge)
                        : MathF.Min(1, edge + 1f / Edge);
                var sample = frame[offset];
                var ramped = MathF.Min(1, (i / 2 + 1) / (float)Ramp);
                if (filtered)
                {
                    low1 += (sample - low1) * through;
                    low2 += (low1 - low2) * through;
                    sample += (low2 - sample) * (fromMuffle + (muffle - fromMuffle) * ramped);
                }
                sample *= edge;
                stereo[i] += sample * (fromLeft + (left - fromLeft) * ramped);
                stereo[i + 1] += sample * (fromRight + (right - fromRight) * ramped);
                if (++offset < frame.Length)
                    continue;
                offset = 0;
                frames.Dequeue();
            }
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            frames.Clear();
            offset = 0;
            edge = 0;
            primed = false;
        }
    }

    /// <summary>They left. Nothing of them is heard any more.</summary>
    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            frames.Clear();
            GiveBack();
        }
    }
}

/// <summary>
/// How many can be heard at the same time in one place. Each place has its own, so a crowd never takes those of the
/// party. Whoever stops talking keeps the seat for a second, unless somebody else needs it.
/// </summary>
public sealed class Seats(int most)
{
    private const int Quiet = 250; // longer than what is still to be played of them
    private readonly HashSet<PeerVoice> taken = [];
    private readonly Lock sync = new();

    /// <summary>False if all of them are talking.</summary>
    internal bool Take(PeerVoice who)
    {
        lock (sync)
        {
            if (taken.Count >= most && !FreeOne())
                return false;
            return taken.Add(who);
        }
    }

    internal void Leave(PeerVoice who)
    {
        lock (sync)
            taken.Remove(who);
    }

    /// <summary>The seat of whoever has been quiet the longest.</summary>
    private bool FreeOne()
    {
        var quietest = taken.MinBy(v => v.LastPush);
        return quietest?.MakeRoom(Environment.TickCount64 - Quiet) == true;
    }
}

/// <summary>
/// The places a voice can go to or come from: the people around us, one channel of a venue or a group, the party, a
/// call. They run side by side and never share a connection.
/// </summary>
public enum Slot
{
    Nearby,
    Channel,
    Party,
    Call,
}

/// <summary>Where a voice came from and whose it is. The same person in two places is two speakers.</summary>
public sealed record Speaker(Slot Slot, string Id, string Name);

/// <summary>Mixes all speakers. Gains are asked for on every read, so mute and deafen act on the next buffer.</summary>
public sealed class VoiceMixer(Func<Speaker, (float Left, float Right)> gain) : ISampleProvider
{
    private readonly ConcurrentDictionary<string, (Speaker Who, PeerVoice Voice)> peers = new();

    private sealed class Clip(float[] stereo, bool loop, Func<float> volume)
    {
        public readonly float[] Stereo = stereo;
        public readonly bool Loop = loop;
        public readonly Func<float> Volume = volume;
        public int Position;
        public volatile bool Ending;
    }

    private volatile Clip? clip;
    private readonly PeerVoice monitor = new();
    private readonly ConcurrentDictionary<string, MusicVoice> music = new();
    private float limit = 1;

    private const int MostDjs = 4; // the most that are heard at the same time

    // how many voices are heard at the same time in each place
    private readonly Dictionary<Slot, Seats> seats = new()
    {
        [Slot.Nearby] = new(64),
        [Slot.Channel] = new(64),
        [Slot.Party] = new(30),
        [Slot.Call] = new(5),
    };

    // all people together are only a little louder than one of them can be
    private readonly LoudnessLimit together = new(0.6f, 0.35f);

    /// <summary>Volume and muffling of the music from one person, asked for on every read.</summary>
    public Func<string, (float Volume, float Muffle)> MusicGain { get; init; } = _ => (0, 0);

    /// <summary>How much of a voice is muffled, 0 to 1. Asked for with its gain.</summary>
    public Func<Speaker, float> Muffle { get; init; } = _ => 0;

    /// <summary>How dull that sounds, for voices and music, see <see cref="Dullness"/>.</summary>
    public Func<float> Dull { get; init; } = () => Dullness.AtFirst;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.Rate, 2);

    public void Add(Speaker who) => peers.GetOrAdd(who.Id, _ => (who, new PeerVoice(seats[who.Slot])));

    public void Push(string id, uint seq, ReadOnlySpan<byte> opus)
    {
        if (peers.TryGetValue(id, out var p))
            p.Voice.Push(seq, opus);
    }

    /// <summary>After a handover the last DJ fades out while the next one plays.</summary>
    public void PushMusic(string id, uint stream, uint seq, ReadOnlySpan<byte> opus)
    {
        if (music.ContainsKey(id) || music.Count < MostDjs)
            music.GetOrAdd(id, _ => new()).Push(stream, seq, opus);
    }

    public long MusicFrames => music.Values.Sum(m => m.FramesReceived);

    /// <summary>Called on the audio thread before anything is mixed, with the number of samples per side.</summary>
    public Action<int>? Reading { get; init; }

    public bool Any(Slot slot, Func<Speaker, PeerVoice, bool> test)
    {
        foreach (var (_, (who, voice)) in peers)
            if (who.Slot == slot && test(who, voice))
                return true;
        return false;
    }

    public PeerVoice? Get(string id) => peers.TryGetValue(id, out var p) ? p.Voice : null;

    public void Remove(string id)
    {
        if (peers.TryRemove(id, out var p))
            p.Voice.Dispose();
    }

    /// <summary>Drops queued audio from one place, or from everywhere.</summary>
    public void Clear(Slot? slot = null)
    {
        foreach (var p in peers.Values)
            if (slot == null || p.Who.Slot == slot)
                p.Voice.Clear();
        if (slot == null)
            monitor.Clear();
    }

    /// <summary>Local-only microphone monitor used by the device test.</summary>
    public void Monitor(byte[] packet) =>
        monitor.Push(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(1)), packet.AsSpan(VoicePacket.Header));

    /// <summary>One second of a quiet tone.</summary>
    public static float[] Tone()
    {
        var tone = new float[AudioFormat.Rate * 2];
        for (var i = 0; i < AudioFormat.Rate; i++)
            tone[2 * i] = tone[2 * i + 1] =
                0.2f
                * MathF.Sin(2 * MathF.PI * 440 * i / AudioFormat.Rate)
                * MathF.Min(1, MathF.Min(i, AudioFormat.Rate - i) / 2400f);
        return tone;
    }

    /// <summary>A sound of our own, stereo: the test tone or a ringtone. One at a time.</summary>
    public void Play(float[] stereo, bool loop, Func<float> volume) =>
        clip = stereo.Length == 0 ? null : new(stereo, loop, volume);

    /// <summary>Ends it within one buffer, faded so that it does not click.</summary>
    public void StopClip()
    {
        if (clip is { } c)
            c.Ending = true;
    }

    private void MixClip(Span<float> to)
    {
        if (clip is not { } playing)
            return;
        var (volume, ending) = (playing.Volume(), playing.Ending);
        for (var i = 0; i + 1 < to.Length; i += 2)
        {
            if (playing.Position >= playing.Stereo.Length)
            {
                if (!playing.Loop)
                {
                    ending = true;
                    break;
                }
                playing.Position = 0;
            }
            var gained = ending ? volume * (1 - i / (float)to.Length) : volume;
            to[i] += playing.Stereo[playing.Position++] * gained;
            to[i + 1] += playing.Stereo[playing.Position++] * gained;
        }
        if (ending)
            Interlocked.CompareExchange(ref clip, null, playing);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var span = buffer.AsSpan(offset, count);
        span.Clear();
        Reading?.Invoke(count / 2);
        var most = 1f;
        var dull = Dull();
        var (ofVoices, ofMusic) = (Dullness.OfVoices(dull), Dullness.OfMusic(dull));
        foreach (var (who, voice) in peers.Values)
        {
            if (!voice.Awake)
                continue;
            var (left, right) = gain(who);
            // consumed even when silent, so unmuting never plays old speech
            voice.MixInto(span, left, right, Muffle(who), ofVoices);
            voice.Rest();
            most = MathF.Max(most, MathF.Max(left, right));
        }
        together.Apply(span, 2, most); // turning people up raises the limit for all of them together
        foreach (var (id, dj) in music)
        {
            var (volume, muffle) = MusicGain(id);
            dj.MixInto(span, volume, muffle, ofMusic); // somebody who is no longer the DJ fades out within 50 ms
            if (dj.Over && music.TryRemove(id, out _))
                dj.Dispose();
        }
        monitor.MixInto(span, 1, 1);
        MixClip(span);
        Limit(span);
        return count;
    }

    /// <summary>
    /// Music and several voices together can be louder than full scale. Then everything is turned down for a moment
    /// instead of clipping.
    /// </summary>
    private void Limit(Span<float> span)
    {
        float peak = 0;
        foreach (var s in span)
            peak = MathF.Max(peak, MathF.Abs(s));
        var (from, frames) = (limit, span.Length / 2);
        // down at once, and back up within half a second
        limit =
            peak * from > 1
                ? 1 / peak
                : MathF.Min(MathF.Min(1, 1 / MathF.Max(peak, 1e-6f)), from + frames / (0.5f * AudioFormat.Rate));
        if (from == 1 && limit == 1)
            return;
        var ramp = limit < from ? Math.Min(240, frames) : frames; // down in 5 ms, up slowly
        for (var i = 0; i + 1 < span.Length; i += 2)
        {
            var factor = from + (limit - from) * MathF.Min(1, (i / 2 + 1) / (float)ramp);
            span[i] = Math.Clamp(span[i] * factor, -1f, 1f);
            span[i + 1] = Math.Clamp(span[i + 1] * factor, -1f, 1f);
        }
    }
}
