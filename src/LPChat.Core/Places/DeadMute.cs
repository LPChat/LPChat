// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// One member as the game's party list has them. Entity: the game's id for a character that is around, 0 or 0xE0000000
/// for nobody.
/// </summary>
public readonly record struct PartyLine(string Name, uint Hp, uint MaxHp, uint Entity, uint Zone);

/// <summary>The game's party list at this moment.</summary>
public sealed record PartyLines(IReadOnlyList<PartyLine> Members, bool InDuty, bool CrossWorld);

/// <summary>
/// For goofy mode: who has been dead for how long, as our own game shows it. Nothing in here is saved, sent or
/// logged. Whether somebody is heard after all, because of a call or the party, is up to the caller.
/// </summary>
public sealed class DeadMute(VoiceSettings settings)
{
    public const float MaxDelay = 10; // seconds
    private static readonly Dictionary<string, long> Nobody = [];

    // replaced and never changed, so that the audio thread can read it without a lock
    private volatile Dictionary<string, long> since = Nobody;

    /// <summary>
    /// Takes who is dead right now, about ten times a second. Whoever isn't in it any more is heard at once. While we
    /// are dead ourselves nobody's time runs. It does run while the switch is off, so that turning it on counts for
    /// those who are dead already.
    /// </summary>
    public void Update(IReadOnlyCollection<string> deadNow, bool selfDead, long now)
    {
        if (selfDead || deadNow.Count == 0)
        {
            Forget();
            return;
        }
        var (before, next) = (since, new Dictionary<string, long>());
        foreach (var player in deadNow)
            next[player] = before.GetValueOrDefault(player, now); // a name may be in it twice
        since = next;
    }

    /// <summary>For another place: whoever is dead there starts from the beginning.</summary>
    public void Forget() => since = Nobody;

    /// <summary>
    /// Whether they have been dead for longer than the delay. The audio thread asks for every voice. The switch and the
    /// delay are read each time, so a change counts at once.
    /// </summary>
    public bool Quiets(string player, long now) =>
        settings.GoofyMode == true && since.TryGetValue(player, out var from) && now - from >= Delay * 1000;

    // a NaN from the settings file counts as 0; Math.Clamp would let it through
    private float Delay => settings.MuteDeadDelay is > 0 and var seconds ? MathF.Min(seconds, MaxDelay) : 0;

    /// <summary>
    /// Who is dead on our map, and nobody between two maps. What our game shows of a character counts more than the
    /// party list. The list is for members who are too far away to be seen, and counts only if it is certain that they
    /// are here.
    /// </summary>
    public static IReadOnlyCollection<string> OnOurMap(
        IReadOnlyDictionary<string, Nearby> players,
        PartyLines? party,
        GameLocation? where
    )
    {
        var dead = new List<string>();
        if (where == null)
            return dead;
        foreach (var (player, n) in players)
            if (n.Dead)
                dead.Add(player);
        if (party == null || !OnlyOne(where, party))
            return dead;
        foreach (var m in party.Members)
            if (m.Zone == where.Territory && IsDead(m) && !players.ContainsKey(m.Name))
                dead.Add(m.Name);
        return dead;
    }

    /// <summary>
    /// Whether a party member in our zone has to be where we are: the list gives their zone, but not their world,
    /// instance, ward or house. In a duty the party is together. An inn room counts as a duty for us, but the list
    /// isn't from one then, and everybody has their own.
    /// </summary>
    private static bool OnlyOne(GameLocation here, PartyLines party) =>
        here is { House: null, Ward: null } && (here.IsDuty ? party.InDuty : here.Instance == 0 && !party.CrossWorld);

    /// <summary>
    /// The game also has lines for members it knows nothing about. They are empty, so their health is 0 as well.
    /// </summary>
    private static bool IsDead(PartyLine m) => m is { Hp: 0, MaxHp: > 0, Entity: not (0 or 0xE0000000) };
}
