// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Diagnostics;
using System.Numerics;

namespace LPChat.Core;

/// <summary>What is between us and somebody in the same house.</summary>
internal enum Between
{
    Unknown,
    SameRoom,
    AnotherRoom,
    Open, // much higher or lower, as on a loft
    BuiltFloor, // the same, but there is no opening that is large enough
    OtherFloor, // of the house itself, see HouseFloors
}

/// <summary>
/// In a house or an apartment: who is in another room than we are, and who is above or below a floor that somebody has
/// built out of furniture. For both it is as if they were on another floor of the house. See <see cref="RoomPlan"/> for
/// what a room is. The plans are made from looks at what our own game has around us, a few in each frame, and kept:
/// where people stand is only looked up in them. As long as nothing is known everybody is heard clearly.
/// </summary>
internal sealed class RoomsAround
{
    // looks at the game, for all together
    public const int PerFrame = 12;
    public const int PerSecond = 600;
    private const int AgainPerSecond = 100; // when something is known already
    private const float FrameMs = 0.3f;

    private const float FloorApart = 2.5f; // yalms up or down: whoever is less away can't be on another floor
    private const float Higher = 1; // so far over and under the level of a plan somebody still belongs to it
    private const float Lower = 0.4f;
    private const float StartNear = 1; // whoever began so close to here has seen what is here

    private const int SettleMs = 400; // it has to stay so for a few looks at where people are
    private const int SoftMs = 1000;
    private const int AskedMs = 2000; // whoever wasn't asked about for so long is gone
    private const int AgainMs = 60_000; // furniture rarely moves
    private const int SoonMs = 5000;
    private const int GivenUpMs = 10_000; // without a look after one has failed
    private const int MostPlans = 6;

    private sealed class Other
    {
        public Vector3 At { get; set; }
        public Climb Climb { get; set; }
        public long Asked { get; set; }
        public Between Found { get; set; }
        public long Since { get; set; }
        public bool Apart { get; set; }
        public Soft Soft { get; set; }
    }

    private sealed class Level(RoomPlan plan, IReadOnlyList<Vector3> starts)
    {
        public RoomPlan Plan => plan;
        public IReadOnlyList<Vector3> Starts => starts;
        public long Used { get; set; }
        public bool Again { get; set; } // somebody stands where nobody has looked
        public long? Doubted { get; set; } // since when: the next plan was another one, so one more is made
    }

    private sealed record Way(RoomPlan Above, int Room, RoomPlan Below, int Lower);

    private readonly Lock gate = new();
    private readonly Dictionary<string, Other> others = [];
    private readonly List<Level> levels = [];
    private readonly Dictionary<Way, bool?> ways = []; // whether there is a large opening. Null: to be looked for
    private string? house;
    private (Vector3 At, Climb Climb)? own;

    private IEnumerator<Ray?>? work;
    private bool again; // it only looks again
    private float? answer;
    private float left;
    private long last;
    private long blindUntil = long.MinValue;

    /// <summary>How something that takes longer is done beside the game's frames.</summary>
    internal Action<Action> Aside { get; init; } = work => Task.Run(work);

    // for the log
    private int looks;
    private long ticks;

    /// <summary>We are in no house.</summary>
    public void Leave()
    {
        lock (gate)
            Forget(null);
    }

    private void Forget(string? next)
    {
        if (house == next)
            return;
        (house, own, work, looks, ticks) = (next, null, null, 0, 0);
        others.Clear();
        levels.Clear();
        ways.Clear();
    }

    /// <summary>Where we are. Before anybody is asked about.</summary>
    public void Stand(string room, Vector3 at, Climb climb)
    {
        lock (gate)
        {
            Forget(room);
            own = (at, climb);
        }
    }

    /// <summary>
    /// How much there is between us and them, or the spot that music comes from: 0 is nothing, and 1 as much as a floor
    /// of the house. It changes softly.
    /// </summary>
    public Soft Behind(string who, Vector3 at, Climb climb, long now)
    {
        lock (gate)
        {
            var isNew = !others.TryGetValue(who, out var other) || now - other.Asked > AskedMs;
            if (isNew)
                others[who] = other = new() { Since = now };
            (other!.At, other.Climb, other.Asked) = (at, climb, now);
            var found = now < blindUntil ? Between.SameRoom : Find(other, now);
            if (found != other.Found)
                (other.Found, other.Since) = (found, now);
            // as long as it isn't known it stays as it was
            var apart = found switch
            {
                Between.Unknown => other.Apart,
                Between.AnotherRoom or Between.BuiltFloor => true,
                _ => false,
            };
            if (apart != other.Apart && (isNew || now - other.Since >= SettleMs))
            {
                other.Apart = apart;
                other.Soft = isNew ? Soft.At(apart ? 1 : 0) : other.Soft.Towards(apart ? 1 : 0, now, SoftMs);
            }
            return other.Soft;
        }
    }

    /// <summary>For the log: what is between us and them, or the music.</summary>
    public Between With(string who)
    {
        lock (gate)
            return others.TryGetValue(who, out var other) ? other.Found : Between.Unknown;
    }

    /// <summary>
    /// For the log: how many rooms there are on our level, 0 if that isn't known, and what the looks took.
    /// </summary>
    public (int Rooms, int Looks, double Ms) About
    {
        get
        {
            lock (gate)
                return (
                    own is { Climb.Level: { } level } ? At(level)?.Plan.Rooms ?? 0 : 0,
                    looks,
                    ticks * 1000.0 / Stopwatch.Frequency
                );
        }
    }

    private Level? At(float level)
    {
        Level? best = null;
        foreach (var l in levels)
            if (
                level - l.Plan.Feet is >= -Lower and <= Higher and var over
                && (best == null || MathF.Abs(over) < MathF.Abs(level - best.Plan.Feet))
            )
                best = l;
        return best;
    }

    private Between Find(Other other, long now)
    {
        if (own is not var (self, climb))
            return Between.Unknown;
        if (climb.Floor != other.Climb.Floor)
            return Between.OtherFloor;
        if (climb.Level is not { } level || At(level) is not { } ours)
            return Between.Unknown;
        ours.Used = now;
        if (RoomIn(ours, self) is not { } room)
            return Between.Unknown;
        if (MathF.Abs(other.At.Y - self.Y) < FloorApart)
            return RoomIn(ours, other.At) is not { } theirs ? Between.Unknown
                : theirs == room || ours.Plan.Sees(self, other.At) ? Between.SameRoom
                : Between.AnotherRoom;

        // Who climbs is still on the way. Once they have arrived it is another level.
        if (other.Climb.Level is not { } height || At(height) is not { } level2)
            return Between.Unknown;
        level2.Used = now;
        if (level2 == ours || RoomIn(level2, other.At) is not { } there)
            return Between.Unknown;
        var way =
            other.At.Y > self.Y
                ? new Way(level2.Plan, there, ours.Plan, room)
                : new Way(ours.Plan, room, level2.Plan, there);
        if (!ways.TryGetValue(way, out var open))
            ways[way] = null;
        return open switch
        {
            null => Between.Unknown,
            true => Between.Open,
            false => Between.BuiltFloor,
        };
    }

    /// <summary>
    /// Null if nobody has looked from there. A closed room is only found by whoever is in it, so then the next plan
    /// begins there, too.
    /// </summary>
    private static int? RoomIn(Level level, Vector3 at)
    {
        var room = level.Plan.Of(at, out var sure);
        if (sure)
            return room;
        foreach (var start in level.Starts)
            if (Vector2.Distance(new(start.X, start.Z), new(at.X, at.Z)) <= StartNear)
                return room == 0 ? null : room;
        level.Again = true;
        return null;
    }

    // ---- looking ----

    /// <summary>
    /// Call in every frame. Looks: how far one can see from the one spot to the other, or null if the game doesn't say.
    /// </summary>
    public void Look(Func<Vector3, Vector3, float?> look, long now)
    {
        lock (gate)
        {
            var passed = Math.Clamp(now - last, 0, 1000);
            last = now;
            if (own == null || now < blindUntil)
                return;
            foreach (var (who, other) in others)
                if (now - other.Asked > AskedMs)
                    others.Remove(who);
            if (others.Count == 0)
                return;
            left = MathF.Min(PerFrame, left + passed * (again ? AgainPerSecond : PerSecond) / 1000f);
            var began = Stopwatch.GetTimestamp();
            try
            {
                while (left >= 1 && Stopwatch.GetElapsedTime(began).TotalMilliseconds < FrameMs)
                {
                    work ??= Begin(now);
                    if (work == null)
                        return;
                    if (!work.MoveNext())
                    {
                        work = null;
                        continue;
                    }
                    if (work.Current is not { } ray)
                        return; // it waits for something that isn't a look
                    (left, looks) = (left - 1, looks + 1);
                    answer = look(ray.From, ray.To) ?? throw new InvalidOperationException("no answer");
                }
            }
            catch (Exception)
            {
                (work, blindUntil) = (null, now + GivenUpMs); // or it would fail in every frame
                levels.Clear();
                ways.Clear();
            }
            finally
            {
                ticks += Stopwatch.GetTimestamp() - began;
            }
        }
    }

    /// <summary>What is needed most: a plan that is missing, then a way between two, then what is old.</summary>
    private IEnumerator<Ray?>? Begin(long now)
    {
        again = false;
        if (own is not { At: var self, Climb: { Level: { } level, Floor: var floor } })
            return null;
        if (At(level) == null)
            return Plan(level, null, now);
        foreach (var other in others.Values)
            if (
                other.Climb.Level is { } height
                && other.Climb.Floor == floor
                && MathF.Abs(other.At.Y - self.Y) >= FloorApart
                && At(height) == null
            )
                return Plan(height, null, now);
        foreach (var (way, open) in ways)
            if (open == null)
                return LookFor(way);
        foreach (var known in levels)
            if ((known.Doubted ?? (known.Again ? known.Plan.Made : null)) is { } since && now - since > SoonMs)
                return Plan(known.Plan.Feet, known, now);
        again = true;
        foreach (var known in levels)
            if (known.Doubted == null && now - known.Plan.Made > AgainMs && now - known.Used < AskedMs)
                return Plan(known.Plan.Feet, known, now);
        return null;
    }

    private IEnumerator<Ray?> Plan(float feet, Level? before, long now)
    {
        // from everybody who could be on it, and first from whoever it is for
        var starts = others
            .Values.Select(o => o.At)
            .Append(own!.Value.At)
            .Where(at => at.Y - feet is > -FloorApart and < FloorApart)
            .OrderBy(at => MathF.Abs(at.Y - feet))
            .ToList();
        if (starts.Count == 0)
            yield break;
        var scan = new RoomScan(feet, starts);
        foreach (var ray in scan.Looks())
        {
            yield return ray;
            scan.Answer = answer;
        }
        (RoomPlan? plan, Exception? failed) = (null, null);
        Aside(() =>
        {
            try
            {
                Volatile.Write(ref plan, new(scan, now));
            }
            catch (Exception e)
            {
                Volatile.Write(ref failed, e);
            }
        });
        while (Volatile.Read(ref plan) == null)
        {
            if (Volatile.Read(ref failed) is { } error)
                throw new InvalidOperationException("no plan", error);
            yield return null;
        }
        foreach (var ray in plan!.LookForWindows(() => answer))
            yield return ray;
        Take(new(plan, starts), before);
    }

    /// <summary>
    /// A plan that says something else than the one before could have been made while something stood in the way for a
    /// moment. So then one more is made a little later, and that one counts.
    /// </summary>
    private void Take(Level next, Level? before)
    {
        if (before != null && levels.Contains(before))
        {
            if (before.Doubted == null && !Agree(before, next))
            {
                before.Doubted = last;
                return;
            }
            levels.Remove(before);
            foreach (var way in ways.Keys)
                if (way.Above == before.Plan || way.Below == before.Plan)
                    ways.Remove(way);
        }
        if (levels.Count >= MostPlans && levels.MinBy(l => l.Used) is { } oldest)
        {
            levels.Remove(oldest);
            foreach (var way in ways.Keys)
                if (way.Above == oldest.Plan || way.Below == oldest.Plan)
                    ways.Remove(way);
        }
        next.Used = last;
        levels.Add(next);
    }

    private bool Agree(Level one, Level other)
    {
        if (own is not { At: var self })
            return true;
        var (mine, now) = (one.Plan.Of(self, out _), other.Plan.Of(self, out _));
        return others.Values.All(o => (one.Plan.Of(o.At, out _) == mine) == (other.Plan.Of(o.At, out _) == now));
    }

    private IEnumerator<Ray?> LookFor(Way way)
    {
        var from = others.Values.Select(o => o.At).Append(own!.Value.At).MaxBy(at => at.Y);
        foreach (
            var ray in RoomPlan.LookDown(
                way.Above,
                way.Room,
                way.Below,
                way.Lower,
                from,
                () => answer,
                open => ways[way] = open
            )
        )
            yield return ray;
    }
}
