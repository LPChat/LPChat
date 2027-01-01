// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;

namespace LPChat.Core;

/// <summary>What a DJ can play from.</summary>
public sealed partial class WindowsAudio
{
    public IReadOnlyList<MusicSource> MusicSources()
    {
        var found = Programs()
            .Concat(
                InputDevices()
                    .Where(d => !hearsEverything.IsMatch(d))
                    .Select(d => new MusicSource(MusicSource.Input + d, null, d))
            )
            .ToList();
        return
        [
            .. found.Select(
                (s, i) =>
                    found.Take(i).Count(o => o.Name == s.Name) is var same and > 0
                        ? s with
                        {
                            Name = $"{s.Name} ({same + 1})",
                        }
                        : s
            ),
        ];
    }

    public IVolumeMixer? OpenMixer() => new WindowsMixer();

    /// <summary>
    /// Recording devices that carry all of this PC's sound, with the game and this plugin in it: guests would hear
    /// themselves.
    /// </summary>
    private static readonly Regex hearsEverything = new(
        "stereo ?mix|stereomix|what u hear|wave ?out|loopback",
        RegexOptions.IgnoreCase
    );

    /// <summary>
    /// Programs for playing music. Windows knows of a program only once it has played something, and with these it is
    /// clear before that.
    /// </summary>
    private static readonly HashSet<string> players = new(
        [
            "Spotify",
            "AppleMusic",
            "iTunes",
            "TIDAL",
            "Deezer",
            "Amazon Music",
            "YouTube Music",
            "vlc",
            "foobar2000",
            "MusicBee",
            "AIMP",
            "winamp",
            "wmplayer",
            "Microsoft.Media.Player",
            "VirtualDJ",
            "rekordbox",
            "Serato DJ Pro",
            "Serato DJ Lite",
            "Mixxx",
        ],
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>The players that are running, whether or not they have played anything yet.</summary>
    internal static IEnumerable<int> Players(Dictionary<int, (int Parent, string File)> all) =>
        all.Where(p => players.Contains(Path.GetFileNameWithoutExtension(p.Value.File)))
            .Select(p => Processes.Root(p.Key, all))
            .Distinct();

    /// <summary>
    /// Programs that have opened an output and players, without the game, whatever started it, and Windows itself.
    /// </summary>
    private static IReadOnlyList<MusicSource> Programs()
    {
        var all = Processes.All();
        var us = Processes.Line(Environment.ProcessId, all);
        var ids = new HashSet<int>(Players(all));
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                        using (var session = sessions[i])
                            if (!session.IsSystemSoundsSession && session.GetProcessID is var id and not 0)
                                ids.Add(Processes.Root((int)id, all));
                }
                catch (COMException)
                { /* a device that went away */
                }
            }
        return
        [
            .. ids.Where(id => all.ContainsKey(id) && !us.Contains(id))
                .Select(id => new MusicSource(Name(id, all[id].File), id, null))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static string Name(int id, string file)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } description)
                return description.Trim();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException)
        { /* it was closed, or we may not look into it */
        }
        return Path.GetFileNameWithoutExtension(file);
    }
}
