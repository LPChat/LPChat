// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// Something that changes softly: from what, to what, since when, and how many ms it takes. Nothing in here changes.
/// How far it is comes from the clock, so the audio thread can ask at any time.
/// </summary>
public readonly record struct Soft(float From, float To, long Since, float Ms)
{
    public static Soft At(float value) => new(value, value, 0, 1);

    public float Now(long now) =>
        now - Since >= Ms ? To : To + (From - To) * (1 - Math.Clamp((now - Since) / Ms, 0, 1));

    public Soft Towards(float to, long now, float ms) => to == To ? this : new(Now(now), to, now, ms);
}

/// <summary>
/// Where somebody is among the floors of a house, by nothing but their height: 0 is the ground floor, 1 the next one,
/// and on the stairs it is something in between, a little more with every step. That is only so while they go up or
/// down. Once they have been level for a second they belong to the floor that <see cref="HouseFloors.Of"/> says. So a
/// loft or a stage is the floor below it, and whoever stops halfway up slides softly to one of the two.
/// </summary>
public readonly record struct Climb
{
    public const int LevelMs = 1000; // on one level for so long: they have arrived
    public const int SoftMs = 1000; // from one floor to the next, for whoever didn't take the stairs

    // from one look to the next, which comes after about 100 ms
    private const float StepMs = 120;
    private const float LargestStep = 0.35f;

    // Yalms. Less than the first isn't going up or down but a rug or an emote. From a floor of the house it begins with
    // the second. On anything else that one can stand on it takes more than a jump, or people on a loft would be
    // somewhere else with every step.
    private const float Step = 0.5f;
    private const float FromFloor = 0.3f;
    private const float FromElsewhere = 1.5f;

    /// <summary>The floor they are on or belong to, see <see cref="HouseFloors.Of"/>.</summary>
    public int Floor { get; private init; }

    /// <summary>The height they stand at. Null while they go up or down.</summary>
    public float? Level { get; private init; }

    private bool Moving { get; init; }
    private float Height { get; init; } // where they were level last, or so far on their way
    private long Since { get; init; }
    private Soft Place { get; init; }

    public float Now(long now) => Place.Now(now);

    /// <summary>Nobody has seen them before, so they are at once where they belong.</summary>
    public static Climb At(HouseSize size, float height)
    {
        var floor = HouseFloors.Of(size, height);
        return new()
        {
            Floor = floor,
            Level = height,
            Height = height,
            Place = Soft.At(floor),
        };
    }

    /// <summary>
    /// With every look at where they stand. Whoever is in the air counts from where they land.
    /// </summary>
    public Climb Next(HouseSize size, float height, bool inAir, long now)
    {
        if (inAir)
            return this;
        var (moving, at, since) = (Moving, Height, Since);
        var apart = MathF.Abs(height - at);
        if (moving ? apart >= Step : apart > (HouseFloors.IsFloor(size, at) ? FromFloor : FromElsewhere))
            (moving, at, since) = (true, height, now);
        else if (moving && now - since >= LevelMs)
            (moving, at) = (false, height);
        var floor = HouseFloors.Of(size, height, Floor);
        var to = moving ? HouseFloors.Way(size, height) : floor;
        var far = MathF.Abs(to - Place.Now(now));
        return new()
        {
            Floor = floor,
            Level = moving ? null : height,
            Moving = moving,
            Height = at,
            Since = since,
            // with the steps it goes along at once, and everything else takes its time
            Place = Place.Towards(
                to,
                now,
                !moving ? SoftMs
                    : far <= LargestStep ? StepMs
                    : far * SoftMs
            ),
        };
    }
}

/// <summary>
/// How many floors are between us and somebody or something in the same house. Beside: they stand so close to each
/// other that there is none, as on the stairs, where the next floor could begin between them. Walls: another room, or a
/// floor that somebody has built, is as much as one floor and never comes on top of that.
/// </summary>
public readonly record struct FloorsBetween(Climb Ours, Climb Theirs, bool Beside, Soft Apart)
{
    private const float BesideMs = 500;

    public Soft Walls { get; init; }

    public static FloorsBetween At(Climb ours, Climb theirs, float yalms) =>
        HouseFloors.AreBeside(yalms, before: false) is var beside
            ? new(ours, theirs, beside, Soft.At(beside ? 0 : 1))
            : default;

    public FloorsBetween Next(Climb ours, Climb theirs, float yalms, long now) =>
        HouseFloors.AreBeside(yalms, Beside) is var beside
            ? new(ours, theirs, beside, Apart.Towards(beside ? 0 : 1, now, BesideMs))
            : this;

    public float Now(long now) =>
        MathF.Max(MathF.Abs(Ours.Now(now) - Theirs.Now(now)) * Apart.Now(now), Walls.Now(now));
}
