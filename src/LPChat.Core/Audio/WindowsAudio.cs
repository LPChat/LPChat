// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Runtime.InteropServices;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LPChat.Core;

/// <summary>
/// The sound devices of this PC. Their names come from the older multimedia functions of Windows (WinMM), because the
/// settings hold those. They are opened with WASAPI, which reports when a device is gone, while WinMM would go on with
/// another microphone.
/// </summary>
public sealed partial class WindowsAudio : IAudioBackend
{
    private const int NameLength = 31; // WinMM cuts off the rest

    public IReadOnlyList<string> InputDevices() =>
        Names(WaveInterop.waveInGetNumDevs(), n =>
            WaveInterop.waveInGetDevCaps(n, out var device, Marshal.SizeOf<WaveInCapabilities>()) == MmResult.NoError
                ? device.ProductName
                : ""
        );

    public IReadOnlyList<string> OutputDevices() =>
        Names(WaveInterop.waveOutGetNumDevs(), n =>
            WaveInterop.waveOutGetDevCaps(n, out var device, Marshal.SizeOf<WaveOutCapabilities>()) == MmResult.NoError
                ? device.ProductName
                : ""
        );

    /// <summary>
    /// One without a name was unplugged while we looked. It is left out, because no name means the default device.
    /// </summary>
    private static List<string> Names(int count, Func<int, string> name) =>
        [.. Enumerable.Range(0, count).Select(name).Where(n => n != "")];

    public IMicSource CreateMic(string? device) => new Microphone(Find(DataFlow.Capture, device));

    public IDisposable StartOutput(string? device, ISampleProvider source, Action ended)
    {
        var playback = new Playback(Find(DataFlow.Render, device), source, ended);
        playback.Start();
        return playback;
    }

    public IDisposable OpenMusic(MusicSource source, Action<float[]> samples, Action ended)
    {
        if (source.App is { } program)
            return new AppCapture(program, samples, ended);
        // the default one is the player's microphone, and that is never music
        if (string.IsNullOrEmpty(source.Device))
            throw Missing(DataFlow.Capture);
        var recording = new Recording<float>(
            Find(DataFlow.Capture, source.Device),
            WaveFormat.CreateIeeeFloatWaveFormat(AudioFormat.Rate, 2),
            piece => samples(Within(piece)),
            ended
        );
        recording.Start();
        return recording;
    }

    /// <summary>A device that is turned up too far gives more than full scale.</summary>
    private static float[] Within(float[] piece)
    {
        foreach (ref var sample in piece.AsSpan())
            sample = Math.Clamp(sample, -1f, 1f);
        return piece;
    }

    /// <summary>
    /// The id of the device with this name, or null for the one that Windows uses by default. This only looks and opens
    /// nothing. A device that isn't there is an error: another microphone never takes its place.
    /// </summary>
    private static string? Find(DataFlow flow, string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
            using (device)
            {
                try
                {
                    if (device.FriendlyName is { } full && full[..Math.Min(full.Length, NameLength)] == name)
                        return device.ID;
                }
                catch (Exception)
                { /* one that was just unplugged has no name any more. The one we look for may still come */
                }
            }
        throw Missing(flow);
    }

    internal static VoiceException Missing(DataFlow flow) =>
        new(flow == DataFlow.Capture ? "input-device-missing" : "output-device-missing");
}

/// <summary>
/// One device, from opening to closing. All of that happens on a thread of its own, so nothing is closed while it is
/// still in use, and once the thread is over nothing can come from the device any more.
/// </summary>
/// <param name="store">How many milliseconds of sound have room between Windows and us.</param>
/// <param name="ended">It is over, and not because it was disposed.</param>
internal abstract class OpenDevice(DataFlow flow, string? id, WaveFormat format, int store, Action ended) : IDisposable
{
    /// <summary>
    /// Windows wakes us when there is something to do, and converts between our format and that of the device.
    /// </summary>
    private const AudioClientStreamFlags Flags =
        AudioClientStreamFlags.EventCallback
        | AudioClientStreamFlags.AutoConvertPcm
        | AudioClientStreamFlags.SrcDefaultQuality;

    private readonly Lock sync = new();
    private Thread? thread;
    private AudioClient? client; // only the thread touches it
    private string inUse = ""; // the id of the open device
    private long askAt;
    private volatile bool stop;

    public bool Stopped => stop;
    protected WaveFormat Format => format;

    /// <summary>
    /// Returns as soon as it runs. If that fails everything is closed again and the error is thrown here. A device can
    /// only be started once.
    /// </summary>
    public void Start()
    {
        var running = new TaskCompletionSource();
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(stop, this);
            if (thread != null)
                throw new InvalidOperationException("This device was started before.");
            // A game that uses every core must not hold it up.
            var started = new Thread(() => Run(running))
            {
                IsBackground = true,
                Name = flow == DataFlow.Render ? "lpchat speakers" : "lpchat recording",
                Priority = ThreadPriority.Highest,
            };
            started.Start();
            thread = started;
        }
        running.Task.GetAwaiter().GetResult();
    }

    /// <summary>When this returns the device is closed, and nothing comes from it any more.</summary>
    public void Dispose()
    {
        lock (sync)
            stop = true;
        if (thread == Thread.CurrentThread)
            Close(); // called while a piece was handed on, and the thread can't wait for itself
        else
            thread?.Join();
    }

    /// <summary>What there is to do each time Windows wakes us.</summary>
    protected abstract void Turn(AudioClient client);

    /// <summary>What there is to do before the device starts.</summary>
    protected virtual void Prepare(AudioClient client) { }

    private void Run(TaskCompletionSource running)
    {
        using var ready = new AutoResetEvent(false);
        Exception? error = null;
        try
        {
            var opened = Open(ready);
            running.SetResult();
            while (!stop && !Moved())
            {
                Turn(opened);
                // Windows wakes us every 10 ms, but maybe not for a device that is gone. After 20 ms we go on all the
                // same, and the next call reports the error
                ready.WaitOne(20);
            }
        }
        catch (Exception e)
        {
            error = e;
        }
        Close();
        if (error != null && running.TrySetException(error))
            return;
        try
        {
            if (!stop)
                ended();
        }
        catch (Exception)
        { /* an error that leaves a thread ends the whole game */
        }
    }

    private AudioClient Open(WaitHandle ready)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = id == null ? Default(devices) : devices.GetDevice(id);
        if (device.State != DeviceState.Active)
            throw WindowsAudio.Missing(flow); // it was unplugged after it had been found
        inUse = device.ID;
        client = device.AudioClient;
        client.Initialize(AudioClientShareMode.Shared, Flags, store * 10_000L, 0, format, Guid.Empty);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        Prepare(client);
        client.Start();
        return client;
    }

    private void Close()
    {
        if (client is not { } closing)
            return;
        client = null;
        try
        {
            closing.Stop();
        }
        catch (Exception)
        { /* it was unplugged, and has to be released all the same */
        }
        closing.Dispose();
    }

    /// <summary>Not the one for communication: while that is in use Windows turns other sound down.</summary>
    private MMDevice Default(MMDeviceEnumerator devices) =>
        devices.GetDefaultAudioEndpoint(flow, NAudio.CoreAudioApi.Role.Console);

    /// <summary>
    /// Windows has gone over to other speakers by default, for example to a headset that was just plugged in. Then
    /// these are over, and whoever wants the default ones opens them again. A microphone stays the one it is, because a
    /// webcam that is plugged in can become the default one.
    /// </summary>
    private bool Moved()
    {
        if (flow != DataFlow.Render || id != null || Environment.TickCount64 < askAt)
            return false;
        askAt = Environment.TickCount64 + 1000;
        using var devices = new MMDeviceEnumerator();
        using var current = Default(devices);
        return current.ID != inUse;
    }
}

/// <summary>What a device records, in pieces as they come. Each is an array of its own.</summary>
internal sealed unsafe class Recording<T>(string? id, WaveFormat format, Action<T[]> pieces, Action ended)
    : OpenDevice(DataFlow.Capture, id, format, Store, ended)
    where T : unmanaged
{
    // ms that can wait while the PC is too busy for us. It makes nothing late, because everything is taken at once
    private const int Store = 500;

    protected override void Turn(AudioClient client)
    {
        var capture = client.AudioCaptureClient;
        while (!Stopped && capture.GetNextPacketSize() > 0)
        {
            var buffer = capture.GetBuffer(out var frames, out var flags);
            var piece = new T[frames * Format.Channels];
            // when it is silent the buffer holds nothing
            if ((flags & AudioClientBufferFlags.Silent) == 0)
                new ReadOnlySpan<T>((void*)buffer, piece.Length).CopyTo(piece);
            capture.ReleaseBuffer(frames); // first, because Windows can lose sound while it waits for this
            pieces(piece);
        }
    }
}

/// <summary>The player's microphone, in frames of 20 ms.</summary>
internal sealed class Microphone : IMicSource
{
    private readonly Recording<short> recording;
    private short[] frame = new short[AudioFormat.Frame];
    private int filled;

    public Microphone(string? id) => recording = new(id, new(AudioFormat.Rate, 16, 1), Take, () => Ended?.Invoke());

    public event Action<short[]>? Frame;
    public event Action? Ended;

    public void Start() => recording.Start();

    public void Dispose() => recording.Dispose();

    /// <summary>What doesn't fill a frame waits for the next piece.</summary>
    private void Take(short[] piece)
    {
        for (var at = 0; at < piece.Length && !recording.Stopped; )
        {
            var count = Math.Min(piece.Length - at, frame.Length - filled);
            Array.Copy(piece, at, frame, filled, count);
            (at, filled) = (at + count, filled + count);
            if (filled < frame.Length)
                return;
            var full = frame;
            (frame, filled) = (new short[AudioFormat.Frame], 0); // the receiver keeps the full one
            Frame?.Invoke(full);
        }
    }
}

/// <summary>Plays one source until it is disposed.</summary>
internal sealed class Playback(string? id, ISampleProvider source, Action ended)
    : OpenDevice(DataFlow.Render, id, source.WaveFormat, Ahead, ended)
{
    // ms that lie ready: with less it crackles while the PC is busy, with much more people talk over each other
    private const int Ahead = 100;
    private float[] sound = [];

    protected override void Prepare(AudioClient client) => Turn(client); // or it would begin with a gap

    protected override void Turn(AudioClient client)
    {
        // Windows may give more room than we asked for, and filling all of it would add delay
        var frames = Math.Min(client.BufferSize, Format.SampleRate * Ahead / 1000) - client.CurrentPadding;
        if (frames <= 0)
            return;
        var count = frames * Format.Channels;
        if (sound.Length < count)
            sound = new float[count];
        var read = source.Read(sound, 0, count); // before GetBuffer, because Windows wants its buffer back at once
        Array.Clear(sound, read, count - read);
        var render = client.AudioRenderClient;
        Marshal.Copy(sound, 0, render.GetBuffer(frames), count);
        render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
    }
}
