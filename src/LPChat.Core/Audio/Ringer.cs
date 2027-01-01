// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LPChat.Core;

/// <summary>
/// The ringtone: the game's linkpearl, or a file on this PC. Only this player hears it. If the file can't be played the
/// linkpearl rings, and if that can't be read, the game plays its first chat sound.
/// </summary>
public sealed class Ringer(
    VoiceSettings settings,
    VoiceController voice,
    Func<float[]?> linkpearl,
    Action<int> playChatSound
)
{
    private const int CapSeconds = 30; // the rest of a file isn't used
    private const int ChatSoundEveryMs = 3000;
    internal int PreviewMs = CapSeconds * 1000;

    private enum Mode
    {
        None,
        Preview,
        Ring,
    }

    private Mode mode;
    private bool preview;
    private bool over;
    private long until;
    private long nextChatSound;
    private Task<(float[]? Sound, bool BadFile)>? loading;

    /// <summary>The chosen file could not be played last time.</summary>
    public bool BadFile { get; private set; }

    /// <summary>Last time there was no linkpearl either, so a chat sound rang.</summary>
    public bool ChatSound { get; private set; }
    public bool Previewing => preview;

    public void Preview(bool on) => preview = on && !settings.Offline;

    /// <summary>Call every frame on the game's thread, because the game sound has to be started from there.</summary>
    public void Tick()
    {
        var now = Environment.TickCount64;
        var want =
            voice.ShouldRing ? Mode.Ring
            : preview && !settings.Offline ? Mode.Preview
            : Mode.None;
        if (want != mode)
            Begin(want, now);
        if (mode == Mode.None || over)
            return;
        if (now >= until)
        {
            End();
            return;
        }
        if (loading is { IsCompleted: true } done)
        {
            loading = null;
            (var sound, BadFile) = done.IsCompletedSuccessfully ? done.Result : (null, false);
            ChatSound = sound == null;
            if (sound != null)
            {
                if (mode == Mode.Preview)
                    until = now + sound.Length * 1000L / 2 / AudioFormat.Rate;
                voice.PlayClip(sound, mode == Mode.Ring, () => Math.Clamp(settings.RingVolume, 0, 1));
            }
        }
        if (loading != null || !ChatSound || now < nextChatSound)
            return;
        nextChatSound = now + ChatSoundEveryMs;
        playChatSound(1);
        if (mode == Mode.Preview)
            End(); // once, and the game finishes it by itself
    }

    private void Begin(Mode next, long now)
    {
        End();
        mode = next;
        if (next != Mode.Preview)
            preview = false;
        if (next == Mode.None)
            return;
        over = false;
        // a call rings until it is over, see Calls.WaitMs
        until = next == Mode.Ring ? long.MaxValue : now + PreviewMs;
        nextChatSound = now;
        var path = settings.RingFile;
        loading = Task.Run(() => Find(path));
    }

    /// <summary>The player's own file, else the linkpearl, else nothing.</summary>
    private (float[]? Sound, bool BadFile) Find(string? path)
    {
        var own = !string.IsNullOrEmpty(path);
        try
        {
            if (own)
                return (Load(path!), false);
        }
        catch { } // the settings page says so, see BadFile
        return (linkpearl(), own);
    }

    private void End()
    {
        if (mode == Mode.Preview)
            preview = false;
        if (over || mode == Mode.None)
            return;
        over = true;
        loading = null;
        if (!ChatSound)
            voice.StopClip();
    }

    /// <summary>The first 30 seconds of a file as 48 kHz stereo, in whatever format Windows can decode.</summary>
    public static float[] Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(path); // Media Foundation would also open a web address
        using var reader = new MediaFoundationReader(path);
        return Stereo(reader.ToSampleProvider());
    }

    /// <summary>The first 30 seconds of it as 48 kHz stereo.</summary>
    internal static float[] Stereo(ISampleProvider source)
    {
        if (source.WaveFormat.SampleRate != AudioFormat.Rate)
            source = new WdlResamplingSampleProvider(source, AudioFormat.Rate);
        source = source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => throw new NotSupportedException("more than two channels"),
        };
        var all = new float[CapSeconds * AudioFormat.Rate * 2];
        int filled = 0;
        int got;
        while (filled < all.Length && (got = source.Read(all, filled, Math.Min(all.Length - filled, 19200))) > 0)
            filled += got;
        if (filled == 0)
            throw new InvalidDataException("no sound in it");
        return all[..(filled & ~1)];
    }
}
