// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// Offline: LPChat is off until the player goes online again, and to everybody else the game is closed. That it is off
/// is in the settings, and whatever connects or opens a device asks there, see <see cref="VoiceSettings.IsOn"/>.
/// </summary>
public sealed partial class VoiceController
{
    // Online again, and not in the game's world yet. A microphone that was on before may be on again there, as in any
    // other new place, and not as after a login.
    private bool cameBack;

    /// <summary>
    /// Out of every place and call at once, as after logging out. Every connection ends, and so does whatever was on
    /// its way: signing in, proving the character, sending a picture. The microphone and the speakers are closed, and
    /// nothing opens again. Does nothing before the player has agreed.
    /// </summary>
    public void GoOffline()
    {
        lock (sync)
        {
            if (!settings.IsOn)
                return;
            settings.Offline = true; // first, so that nothing which ends here begins anew
            OnLogout();
            api.Close();
            // The rest of a sound, or of a test of the microphone, isn't heard when the speakers open again.
            soundUntil = 0;
            Mixer.Play([], false, () => 0);
            Mixer.Clear();
            Unsaved();
            log("offline");
        }
        wake.Release();
    }

    /// <summary>
    /// Everything is as after logging in: we are in nearby and party voice if the player wants that by itself, and
    /// nowhere else. The microphone follows the setting for new places. Panic and Deafen stay as they were. The game
    /// has to say again who we are and where.
    /// </summary>
    public void GoOnline()
    {
        lock (sync)
        {
            if (!settings.Offline)
                return;
            settings.Offline = false;
            cameBack = true;
            RetryLineNow();
            Unsaved();
            log("online again");
        }
        wake.Release();
    }
}
