// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using NAudio.Wave;

namespace LPChat.Core;

/// <summary>
/// What we hear with: the device the player chose or, while that one isn't there, the one Windows uses. The chosen one
/// is opened again as soon as it is back. Used only by the loop for devices.
/// </summary>
internal sealed class Speakers(IAudioBackend audio, ISampleProvider sound, Action wake, Action<string> log)
{
    private sealed class Output
    {
        public IDisposable? Device;
        public volatile bool Gone; // it ended by itself
    }

    private const int RetryMs = 5000;
    private Output? open;
    private bool standIn; // what is open isn't what was chosen

    // when to try the chosen device and the default one again
    private long chosenAt;
    private long defaultAt;
    private long openedAt;
    private volatile string? error;

    /// <summary>Null: as the player wants it.</summary>
    public string? Error => error;

    /// <summary>
    /// Opens and closes what has to be. Returns in how many milliseconds it wants to be asked again at the latest.
    /// </summary>
    public long Look(string? chosen, bool needed, bool reopen)
    {
        var (now, own) = (Environment.TickCount64, !string.IsNullOrEmpty(chosen));
        if (reopen)
            chosenAt = defaultAt = 0;
        if (open is { } current && (current.Gone || reopen || !needed))
        {
            Close(current);
            open = null;
            if (current.Gone && !reopen)
            {
                log("audio device: the speakers are gone");
                if (own && !standIn)
                    chosenAt = now + RetryMs;
                else
                    defaultAt = openedAt + 1000; // one that ends as soon as it is open would keep us busy
            }
        }
        if (!needed)
        {
            error = null;
            return long.MaxValue;
        }
        if (own && (open == null || standIn) && now >= chosenAt)
        {
            chosenAt = now + RetryMs;
            if (audio.OutputDevices().Contains(chosen) && Start(chosen) is { } output)
            {
                Close(open);
                (open, standIn, error) = (output, false, null);
            }
        }
        if (open == null && now >= defaultAt)
        {
            open = Start(null);
            (standIn, defaultAt) = (own, open == null ? now + RetryMs : 0);
            error =
                open == null ? "output-device-failed"
                : own ? "output-device-default"
                : null;
        }
        return open == null ? Math.Max(1, defaultAt - now)
            : standIn ? Math.Max(1, chosenAt - now)
            : long.MaxValue;
    }

    private Output? Start(string? device)
    {
        var output = new Output();
        openedAt = Environment.TickCount64;
        try
        {
            output.Device = audio.StartOutput(device, sound, () =>
            {
                output.Gone = true;
                wake();
            });
            return output;
        }
        catch (Exception e)
        {
            log($"audio device: {e.Message}");
            return null;
        }
    }

    private void Close(Output? output)
    {
        try
        {
            output?.Device?.Dispose();
        }
        catch (Exception e)
        {
            log($"audio device: {e.Message}"); // closing one that was unplugged can fail
        }
    }
}
