// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Security.Cryptography;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace LPChat.Core;

/// <summary>
/// Windows' own volume mixer, with the lines of all programs on all outputs but not those of the game. A line can be
/// gone at any moment, and its output with it, so whatever goes wrong with one only means that it isn't there.
/// </summary>
internal sealed class WindowsMixer : IVolumeMixer
{
    private readonly MMDeviceEnumerator devices = new();
    private readonly Dictionary<string, MMDevice> outputs = [];

    // Who started which process, for those that have a line. To find that out takes longer than all the rest.
    private readonly Lock sync = new();
    private Dictionary<int, List<int>> families = [];

    public event Action<IMixerLine>? Opened;

    /// <summary>Not from two threads at once, and the same for the end.</summary>
    public IReadOnlyList<IMixerLine> Lines()
    {
        var there = new HashSet<string>();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            try
            {
                var id = device.ID;
                there.Add(id);
                if (outputs.ContainsKey(id))
                {
                    device.Dispose();
                    continue;
                }
                device.AudioSessionManager.OnSessionCreated += Created;
                outputs[id] = device;
            }
            catch (Exception)
            {
                Close(device); // it was just unplugged
            }
        var found = new List<Line>();
        foreach (var (id, output) in outputs.ToArray())
            if (!there.Contains(id) || !Read(output, found))
            {
                // It is gone, or Windows has started its sound anew: then all of it is found again at the next look.
                outputs.Remove(id);
                Close(output);
            }
        lock (sync)
        {
            // another program may have the number of one that is gone
            families = families.Where(f => found.Exists(l => l.Process == f.Key)).ToDictionary();
            if (found.Exists(l => !families.ContainsKey(l.Process)))
            {
                var all = Processes.All();
                foreach (var line in found)
                    families.TryAdd(line.Process, Processes.Line(line.Process, all));
            }
        }
        return found;
    }

    private bool Read(MMDevice output, List<Line> found)
    {
        try
        {
            var manager = output.AudioSessionManager;
            manager.RefreshSessions();
            for (var i = 0; i < manager.Sessions.Count; i++)
                if (Line.Of(this, manager.Sessions[i]) is { } line)
                    found.Add(line);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Windows waits until this is done, and may not be kept waiting: so on another thread.</summary>
    private void Created(object sender, IAudioSessionControl made) =>
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                try
                {
                    if (Line.Of(this, new(made)) is { } line)
                        Opened?.Invoke(line);
                }
                catch (Exception)
                { /* found at the next look */
                }
            },
            null
        );

    private List<int> Family(int process)
    {
        lock (sync)
            if (families.TryGetValue(process, out var known))
                return known;
        var family = Processes.Line(process, Processes.All());
        lock (sync)
            return families[process] = family;
    }

    private void Close(MMDevice output)
    {
        try
        {
            output.AudioSessionManager.OnSessionCreated -= Created;
            output.Dispose();
        }
        catch (Exception)
        { /* what was unplugged can't always be closed */
        }
    }

    public void Dispose()
    {
        foreach (var output in outputs.Values)
            Close(output);
        outputs.Clear();
        devices.Dispose();
    }

    private sealed class Line(WindowsMixer owner, AudioSessionControl session, int process, string id, string name)
        : IMixerLine
    {
        public int Process => process;
        public string Id => id;
        public string Name => name;

        public static Line? Of(WindowsMixer owner, AudioSessionControl session)
        {
            try
            {
                var process = (int)session.GetProcessID;
                return session.IsSystemSoundsSession || process == 0 || process == Environment.ProcessId
                    ? null
                    : new(owner, session, process, session.GetSessionInstanceIdentifier, Short(session));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// What Windows calls it has the program's folder in it, and that is nobody's business in our settings.
        /// </summary>
        private static string Short(AudioSessionControl session) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session.GetSessionIdentifier)), 0, 12);

        public bool IsFrom(int program) => process == program || owner.Family(process).Contains(program);

        public (float Volume, bool Playing)? Now
        {
            get
            {
                try
                {
                    return session.State is var state && state == AudioSessionState.AudioSessionStateExpired
                        ? null
                        : (session.SimpleAudioVolume.Volume, state == AudioSessionState.AudioSessionStateActive);
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        public void Set(float volume)
        {
            try
            {
                session.SimpleAudioVolume.Volume = Math.Clamp(volume, 0, 1);
            }
            catch (Exception)
            { /* seen at the next look */
            }
        }
    }
}
