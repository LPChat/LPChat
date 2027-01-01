// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>Microphone and speakers. They are opened and closed only here, never on the thread of the game.</summary>
public sealed partial class VoiceController
{
    /// <summary>Plays a one second tone on the chosen output. Works without any connection.</summary>
    public void PlayTestTone() => PlayClip(VoiceMixer.Tone(), false, () => 1);

    /// <summary>Plays a sound of our own to this player only.</summary>
    public void PlayClip(float[] stereo, bool loop, Func<float> volume)
    {
        lock (sync)
        {
            if (settings.Offline)
                return;
            soundUntil = loop
                ? long.MaxValue
                : Environment.TickCount64 + stereo.Length * 1000L / 2 / AudioFormat.Rate + 500;
            Mixer.Play(stereo, loop, volume);
        }
        wake.Release();
    }

    public void StopClip()
    {
        Mixer.StopClip();
        lock (sync)
            soundUntil = Environment.TickCount64 + 300; // time to fade
        wake.Release();
    }

    private async Task DeviceLoop()
    {
        while (true)
        {
            IMicSource? toClose = null;
            bool shouldOpen;
            bool needOutput;
            bool reopen;
            bool quit;
            int epoch;
            var wait = long.MaxValue;
            lock (sync)
            {
                var now = Environment.TickCount64;
                if (now >= talkUntil)
                    SetTalk(null);
                epoch = talkEpoch;
                quit = stop.IsCancellationRequested;
                var none = quit || settings.Offline;
                var needMic = !none && !micFault && (micTest || WhyNotTransmitting() == "");
                (reopen, reopenAudio) = (reopenAudio, false);
                if (mic != null && (!needMic || micEpoch != epoch || reopen))
                {
                    (toClose, mic) = (mic, null);
                    processor?.Dispose();
                    processor = null; // drops its look-back too
                    alone?.Dispose();
                    alone = null;
                }
                shouldOpen = needMic && mic == null;
                needOutput = !none && (micTest || now < soundUntil || rooms.Any(r => r.Active != null));
                if (talkUntil != long.MaxValue)
                    wait = Math.Max(1, talkUntil - now);
                if (now < soundUntil)
                    wait = Math.Min(wait, soundUntil - now);
            }
            Close(toClose);
            wait = Math.Min(wait, speakers.Look(settings.OutputDevice, needOutput, reopen));
            if (shouldOpen)
                OpenMic(epoch);
            if (quit)
                return;
            await wake.WaitAsync(wait > int.MaxValue ? Timeout.Infinite : (int)wait);
        }
    }

    /// <summary>
    /// Closing a device that was unplugged can fail. That must not end the loop, or no microphone would be closed any
    /// more.
    /// </summary>
    internal void Close(IDisposable? device)
    {
        try
        {
            device?.Dispose();
        }
        catch (Exception e)
        {
            log($"audio device: {e.Message}");
        }
    }

    private void OpenMic(int epoch)
    {
        IMicSource? source = null;
        try
        {
            var thisSource = source = audio.CreateMic(settings.InputDevice);
            source.Frame += pcm => OnMicFrame(epoch, pcm);
            source.Ended += () => MicEnded(thisSource);
            lock (sync)
            {
                if (talkEpoch != epoch || (!micTest && WhyNotTransmitting() != ""))
                {
                    source.Dispose();
                    return;
                }
                mic = source;
                micEpoch = epoch;
            }
            source.Start();
        }
        catch (Exception ex)
        {
            log($"audio device: {ex.Message}");
            lock (sync)
            {
                mic = null;
                MicFails((ex as VoiceException)?.Code ?? "microphone-failed");
            }
            Close(source);
        }
    }

    /// <summary>It was unplugged, or failed, while it was on.</summary>
    private void MicEnded(IMicSource source)
    {
        lock (sync)
        {
            if (mic != source)
                return; // we have closed it ourselves
            log("audio device: the microphone is gone");
            MicFails("microphone-stopped");
        }
        wake.Release();
    }

    /// <summary>
    /// A microphone that failed is off and shown as off. Only the player turns one on again, not a new area, a call,
    /// another device or the same one plugged in again: nobody would expect to be heard then, and it might be a
    /// microphone in another room.
    /// </summary>
    private void MicFails(string code)
    {
        (micFault, micError) = (true, code);
        NoneComesOn();
        NoneWasOn();
        SetTalk(null);
    }

    private void ClearMicFault() => (micFault, micError) = (false, null);
}
