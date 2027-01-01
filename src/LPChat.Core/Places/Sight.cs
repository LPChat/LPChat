// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// Whose head can be seen, so that no icon shows through a wall or through somebody. Whoever is new is looked at first,
/// and has no icon until then. After that it goes once two looks in a row have found something in front of them, so a
/// post that passes by doesn't make it blink, and it is back after one that finds nothing. As long as there is no
/// telling it shows.
/// </summary>
/// <param name="covered">Whether something or somebody is between the camera and a head. Null: nobody knows.</param>
public sealed class Sight(Func<string, bool?> covered)
{
    public const int Rest = 250; // ms from one look at somebody to the next
    public const int PerFrame = 2;
    public const int PerSecond = 40; // for all together: as many as ten heads need, however many there are
    public const int Fade = 150; // ms
    public const int GivenUp = 10_000; // ms without a look after one has failed

    // A few looks can be saved up, and some of those are left for whoever is new.
    private const float Saved = 4;
    private const float ForNew = 2;

    private sealed class Head(string name)
    {
        private bool hidden = true; // until it is known
        private float before; // how clearly the icon showed when that changed last
        private long since;
        private int found; // so many looks in a row have found something

        public string Name => name;

        /// <summary>They would have an icon in this frame, and when that was so last.</summary>
        public bool Here { get; set; }
        public long HereAt { get; set; }
        public long? LookedAt { get; private set; }

        /// <summary>
        /// The lowest is next: whoever is new, then whoever may just have gone behind something, then whoever has
        /// waited the longest.
        /// </summary>
        public long Turn =>
            LookedAt is not { } at ? long.MinValue
            : found == 1 && !hidden ? at - long.MaxValue / 2
            : at;

        public void Saw(bool something, long now)
        {
            found = something ? found + 1 : 0;
            var hide = found > (hidden ? 0 : 1);
            if (hide != hidden)
                (before, since, hidden) = (LookedAt == null ? 1 : Shown(now), now, hide); // somebody new shows at once
            LookedAt = now;
        }

        public float Shown(long now)
        {
            var goal = hidden ? 0 : 1;
            return goal + (before - goal) * (1 - Math.Clamp((now - since) / (float)Fade, 0, 1));
        }
    }

    private readonly Dictionary<string, Head> heads = [];
    private float left = Saved;
    private long last;
    private long blindUntil = long.MinValue;

    /// <summary>Call in every frame, with everybody who has an icon on the screen if nothing hides it.</summary>
    public void Look(IEnumerable<string> names, long now)
    {
        left = MathF.Min(Saved, left + (now - last) * PerSecond / 1000f);
        last = now;
        foreach (var head in heads.Values)
            head.Here = false;
        foreach (var name in names)
        {
            if (!heads.TryGetValue(name, out var head))
                heads[name] = head = new(name);
            (head.Here, head.HereAt) = (true, now);
        }
        foreach (var (name, head) in heads)
            if (now - head.HereAt >= Rest)
                heads.Remove(name); // they can be anywhere when they come back
        for (var looks = 0; looks < PerFrame && now >= blindUntil && Next(now) is { } head; looks++)
        {
            if (left < (head.LookedAt == null ? 1 : 1 + ForNew))
                break;
            left--;
            try
            {
                head.Saw(covered(head.Name) == true, now);
            }
            catch (Exception)
            {
                blindUntil = now + GivenUp; // or it would fail in every frame
            }
        }
        if (now < blindUntil)
            foreach (var head in heads.Values)
                head.Saw(false, now);
    }

    /// <summary>How clearly somebody's icon shows. 1: as usual. 0: not at all.</summary>
    public float Of(string name, long now) => heads.TryGetValue(name, out var head) ? head.Shown(now) : 0;

    private Head? Next(long now)
    {
        Head? next = null;
        foreach (var head in heads.Values)
            if (head.Here && !(now - head.LookedAt < Rest) && (next == null || head.Turn < next.Turn))
                next = head;
        return next;
    }
}
