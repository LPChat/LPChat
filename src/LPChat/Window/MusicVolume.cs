// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using LPChat.Core;

namespace LPChat;

/// <summary>
/// How loud we hear the music, the same slider in the Music tab and among the volumes at the bottom. The note in the
/// bar there mutes it, and so does its key. Nobody else hears a difference, not even if it is our own music.
/// </summary>
internal static class MusicVolume
{
    /// <summary>
    /// Our own music from an input device can't be turned down here, so there is nothing to mute while that plays.
    /// </summary>
    public static bool CanMute(VoiceStatus status) =>
        status.Stage is not { Playing: true, Music.Source: var source } || !MusicSource.IsInput(source);

    public static void Draw(Shared shared, string id, float width, float valueWide = 74)
    {
        var settings = shared.Settings;
        var volume = settings.MusicVolume;
        if (Theme.Slider(id, ref volume, 0, 1, Theme.Percent(volume), width, out var done, valueWide))
            (settings.MusicVolume, settings.MusicMuted) = (volume, false);
        if (done)
            shared.Save();
    }
}
