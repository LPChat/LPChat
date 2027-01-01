// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// How loud the player hears the program that their own music comes from: as loud as any other music, see <see
/// cref="VoiceSettings.MusicVolume"/>. Windows turns that program down, and what is recorded of it is down by as much,
/// so it is raised again: everybody else hears the music as before. Nothing else that makes music quieter for the
/// player touches the program, but for the distance from the saved booth if the player wants that.
///
/// The program gets its own volume back when the music is over. What that is, is in the settings before anything is
/// changed, for the next start after a crash. Whoever moves it in Windows meanwhile has the last word, until our slider
/// is moved again or the distance is switched on or off. No other program is ever touched.
/// </summary>
/// <param name="open">Opens the mixer, only when it is needed. Null: there is none.</param>
/// <param name="otherGame">Whether this process is another game that runs at the same time.</param>
internal sealed class OwnVolume(
    Func<IVolumeMixer?> open,
    Func<int, bool> otherGame,
    VoiceSettings settings,
    Action unsaved,
    Action<string> log
) : IDisposable
{
    private const float Same = 0.0005f;
    private const int MostKept = 20;
    private const int LookMs = 2000;
    private const int BackMs = 10;
    private const int WalkRests = 5; // seconds

    private sealed class Line(IMixerLine mixer, float own, float now, bool ours, bool playing)
    {
        public readonly IMixerLine Mixer = mixer;
        public float Own = own; // what the program gets back
        public float Now = now;
        public float Share = MathF.Min(1, now / own); // Now, compared to its own
        public bool Ours = ours; // the music comes from it now. If not, it is on its way back
        public bool ByHand; // somebody has moved it in Windows
        public bool Playing = playing;
    }

    private readonly Lock looking = new(); // for one look at a time. Never asked for while the next one is held
    private readonly Lock sync = new();
    private readonly Dictionary<string, Line> lines = [];
    private readonly RecordedLevel level = new();
    private IVolumeMixer? mixer;
    private Timer? timer;
    private long nextLook;
    private bool closed;

    // the music that plays now, and the program that it comes from
    private Hold? hold;
    private int process;
    private float slider = 1;
    private bool byDistance; // the switch
    private float target = 1; // the slider, and what the distance leaves of it
    private bool follows; // it goes by distance now, so it can be anywhere in a moment, also while it is at full
    private long nextStep;
    private long restsAt;

    // the list that is in the file with the settings, and the one that has to be in there before we go on
    private volatile List<LoweredVolume> written = settings.Lowered;
    private volatile List<LoweredVolume>? first;

    // The recording is in floating point, so even at a thousandth nothing is lost. But of nothing at all there would be
    // nothing left for the others.
    private float Slider =>
        settings.MusicMuted ? MusicSource.Muted
        : float.IsNaN(settings.MusicVolume) ? 1
        : Math.Clamp(settings.MusicVolume, MusicSource.Quietest, 1);

    /// <summary>
    /// What a guest who stands where we do would get from the saved booth, 0 to 1. Not a number: there is none. Set by
    /// whoever knows where we stand, and read by the thread that records.
    /// </summary>
    public volatile float Booth = float.NaN;

    private (bool Follows, float Target) Wanted(float slider) =>
        settings.MusicProximityPlaying && Booth is var booth and >= 0
            ? (true, settings.MusicMuted ? slider : Math.Clamp(slider * booth, MusicSource.Quietest, 1))
            : (false, slider);

    /// <summary>The settings have to be saved now. Before that, no program is turned down.</summary>
    public bool SaveFirst => first is { } wanted && wanted == settings.Lowered;

    /// <param name="lowered">What stood in the settings before they were saved.</param>
    public void Saved(List<LoweredVolume> lowered)
    {
        written = lowered;
        if (first == lowered)
            first = null;
    }

    /// <summary>
    /// Gives back what is left over from the last time: the game has crashed, or the program was closed before it had
    /// its own volume again. That may only be possible much later, when it is opened once more.
    /// </summary>
    public void Start()
    {
        lock (sync)
            timer = new(_ => Tick(), null, settings.Lowered.Count > 0 ? 0 : Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Music begins to come from this program. Called before it is recorded, and never on the game's thread.
    /// </summary>
    public Hold Begin(int program)
    {
        var next = new Hold(this);
        IMixerLine[] known;
        lock (sync)
            known = [.. lines.Values.Select(l => l.Mixer)];
        var ours = known.Where(l => l.IsFrom(program)).Select(l => l.Id).ToHashSet();
        lock (sync)
        {
            (hold, process, slider, byDistance) = (next, program, Slider, settings.MusicProximityPlaying);
            (follows, target) = Wanted(slider);
            foreach (var (id, line) in lines)
                (line.Ours, line.ByHand) = (ours.Contains(id), false);
        }
        Look();
        lock (sync)
        {
            if (hold == next)
            {
                level.Begin(Loudest() ?? 1);
                (nextStep, restsAt) = (0, AudioFormat.Rate);
            }
            Plan();
        }
        return next;
    }

    /// <summary>For as long as our music comes from one program.</summary>
    public sealed class Hold(OwnVolume own) : IDisposable
    {
        /// <summary>
        /// Makes the next piece of the recording as loud as it would be if the player heard all of it.
        /// </summary>
        public void Raise(float[] stereo) => own.Raise(this, stereo);

        /// <summary>
        /// Nothing goes out any more, not even while it fades, so nobody else hears that the program gets louder.
        /// </summary>
        public void Dispose() => own.End(this);
    }

    private void End(Hold over)
    {
        lock (sync)
        {
            if (hold != over)
                return;
            hold = null;
            foreach (var (id, line) in lines.ToArray())
            {
                line.Ours = false;
                if (line.ByHand)
                    lines.Remove(id); // theirs stays
            }
            Plan();
        }
    }

    /// <summary>The plugin ends, so everything gets its own volume back at once.</summary>
    public void Dispose()
    {
        lock (sync)
        {
            if (closed)
                return;
            (closed, hold) = (true, null);
            foreach (var (id, line) in lines.ToArray())
            {
                See(line);
                if (line.ByHand || !lines.Remove(id))
                    continue;
                line.Mixer.Set(line.Own);
                Forget(line.Mixer.Name);
            }
            lines.Clear();
            timer?.Dispose();
        }
        lock (looking)
            CloseMixer();
    }

    // ---- under the lock ----

    private void Raise(Hold from, float[] stereo)
    {
        lock (sync)
        {
            if (hold != from)
                return;
            level.Add(stereo.Length / 2);
            var (now, on, before) = (Slider, settings.MusicProximityPlaying, TurnsDown);
            var moved = now != slider || (on != byDistance && !float.IsNaN(Booth));
            (slider, byDistance) = (now, on);
            (follows, target) = Wanted(now);
            if (moved)
                foreach (var line in lines.Values)
                    line.ByHand = false; // from now on it is ours that counts
            if (!before && TurnsDown)
                nextLook = 0; // until now nobody had to know its lines
            if (moved || before != TurnsDown)
                Plan();
            if (lines.Count == 0 && level.Full)
                return; // as loud as ever
            var ours = lines.Values.Where(l => l.Ours).ToArray();
            foreach (var line in ours)
                See(line);
            level.Found(Loudest());
            if (level.Recorded >= nextStep)
            {
                nextStep = level.Recorded + RecordedLevel.Round;
                foreach (var line in ours)
                    Move(line, target);
                level.Set(Loudest());
            }
            Rest();
            level.Raise(stereo);
        }
    }

    /// <summary>
    /// How loud the recording is, if several lines aren't equally loud: like the loudest that plays, or that one would
    /// get too loud for everybody. Null: none of them plays.
    /// </summary>
    private float? Loudest() =>
        lines.Values.Any(l => l.Ours)
            ? lines.Values.Where(l => l is { Ours: true, Playing: true }).Max(l => (float?)l.Share)
            : 1;

    private void See(Line line)
    {
        if (line.Mixer.Now is not var (volume, playing))
        {
            // It was closed. What it gets back stays in the settings until it is opened again.
            lines.Remove(line.Mixer.Id);
            return;
        }
        line.Playing = playing;
        if (MathF.Abs(volume - line.Now) <= Same)
            return;
        // Somebody has moved it. If they want more than there was before us, everybody else gets that as well.
        (line.ByHand, line.Now, line.Own) = (true, volume, MathF.Max(line.Own, volume));
        line.Share = volume / line.Own;
        if (!line.Ours)
            lines.Remove(line.Mixer.Id);
        Forget(line.Mixer.Name);
    }

    /// <summary>
    /// One small step towards what is wanted, or back to its own volume. While it goes by distance we keep our eyes on
    /// it at full as well, or somebody could move it there and lose it with the next step away.
    /// </summary>
    private void Move(Line line, float to)
    {
        if (!lines.ContainsKey(line.Mixer.Id))
            return;
        if (to == 1 && (line.ByHand || line.Share == 1) && !(follows && line.Ours))
        {
            lines.Remove(line.Mixer.Id);
            Forget(line.Mixer.Name);
            return;
        }
        if (line.ByHand || line.Share == to)
            return;
        restsAt = level.Recorded + (follows ? WalkRests : 1) * AudioFormat.Rate;
        if (!Noted(line) && line.Ours)
            return; // what is on its way back waits for nothing
        line.Share =
            line.Share > to
                ? MathF.Max(to, line.Share / RecordedLevel.Step)
                : MathF.Min(to, line.Share * RecordedLevel.Step);
        line.Now = line.Own * line.Share;
        line.Mixer.Set(line.Now);
    }

    /// <summary>
    /// The settings say what it gets back, and that it is being moved. If the file doesn't yet, that comes first.
    /// </summary>
    private bool Noted(Line line)
    {
        if (!settings.Lowered.Exists(l => l.Name == line.Mixer.Name && l.Now == 0))
        {
            settings.Lowered =
            [
                .. settings.Lowered.Where(l => l.Name != line.Mixer.Name).TakeLast(MostKept - 1),
                new()
                {
                    Name = line.Mixer.Name,
                    Was = line.Own,
                    Game = Environment.ProcessId,
                },
            ];
            unsaved();
        }
        if (written == settings.Lowered)
            return true;
        first = settings.Lowered;
        return false;
    }

    /// <summary>
    /// Nothing has been moved for a second, or for a few if it goes by distance: whoever walks about stops now and then,
    /// and each time would be one in the file. The settings say where that has left them, to tell it from what
    /// somebody else may do until the next start.
    /// </summary>
    private void Rest()
    {
        if (level.Recorded < restsAt || !settings.Lowered.Exists(l => l.Now == 0))
            return;
        restsAt = long.MaxValue;
        settings.Lowered =
        [
            .. settings.Lowered.Select(l =>
                l.Now == 0 && lines.Values.FirstOrDefault(x => x.Ours && x.Mixer.Name == l.Name) is { } line
                    ? l with
                    {
                        Now = line.Now,
                    }
                    : l
            ),
        ];
        unsaved();
    }

    /// <summary>It has its own volume, or the one that somebody chose for it.</summary>
    private void Forget(string name)
    {
        if (!settings.Lowered.Exists(l => l.Name == name) || lines.Values.Any(l => l.Mixer.Name == name && !l.ByHand))
            return;
        settings.Lowered = [.. settings.Lowered.Where(l => l.Name != name)];
        unsaved();
    }

    /// <summary>It is turned down, or may have to be with the next step.</summary>
    private bool TurnsDown => slider < 1 || follows;

    private bool Needed => (hold != null && TurnsDown) || lines.Count > 0 || settings.Lowered.Count > 0;

    /// <summary>When the timer has something to do again: a line on its way back, or the next look.</summary>
    private void Plan()
    {
        if (closed)
            return;
        var look = Needed || mixer != null ? (int)Math.Clamp(nextLook - Environment.TickCount64, 0, LookMs) : -1;
        timer?.Change(lines.Values.Any(l => !l.Ours) ? Math.Min(look, BackMs) : look, Timeout.Infinite);
    }

    // ---- finding them, from several threads ----

    /// <summary>A line that we may not know yet.</summary>
    private void Meet(IMixerLine found)
    {
        Hold? now;
        int program;
        lock (sync)
        {
            if (closed || lines.ContainsKey(found.Id))
                return;
            (now, program) = (hold, process);
        }
        // these two may take a moment
        var ours = now != null && found.IsFrom(program);
        if (settings.Lowered.Find(l => l.Name == found.Name) is { } theirs && otherGame(theirs.Game))
            return; // music comes from it there
        lock (sync)
        {
            if (closed || hold != now || lines.ContainsKey(found.Id) || found.Now is not var (volume, playing))
                return;
            // Is that where we have left it? Windows gives the same volume to the next one of the same program, too.
            var left = settings.Lowered.Find(l => l.Name == found.Name);
            var own =
                left is { Was: > 0 and <= 1 }
                && (left.Now == 0 ? volume < left.Was : MathF.Abs(volume - left.Now) <= Same)
                    ? left.Was
                    : volume;
            if ((own > volume || (ours && TurnsDown)) && own > RecordedLevel.Silent)
            {
                lines[found.Id] = new(found, own, volume, ours, playing);
                Plan();
            }
            else if (left != null)
                Forget(found.Name);
        }
    }

    private void Look()
    {
        lock (looking)
            try
            {
                bool needed;
                lock (sync)
                    (needed, nextLook) = (Needed && !closed, Environment.TickCount64 + LookMs);
                if (!needed)
                {
                    CloseMixer();
                    return;
                }
                if (mixer == null && (mixer = open()) != null)
                    mixer.Opened += Meet;
                foreach (var line in mixer?.Lines() ?? [])
                    Meet(line);
            }
            catch (Exception e)
            {
                log($"volume mixer: {e.Message}"); // the music goes on without it
                CloseMixer();
            }
    }

    private void CloseMixer()
    {
        if (mixer == null)
            return;
        mixer.Opened -= Meet;
        mixer.Dispose();
        mixer = null;
    }

    /// <summary>
    /// Brings back what no music comes from any more, and looks for new lines now and then, in case Windows forgot to
    /// tell of one.
    /// </summary>
    private void Tick()
    {
        bool look;
        lock (sync)
            look = Environment.TickCount64 >= nextLook;
        if (look)
            Look();
        lock (sync)
        {
            if (closed)
                return;
            foreach (var line in lines.Values.Where(l => !l.Ours).ToArray())
            {
                See(line);
                Move(line, 1);
            }
            Plan();
        }
    }
}
