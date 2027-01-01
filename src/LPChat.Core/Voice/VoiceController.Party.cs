// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>The party's voice, and the test with an echo that runs in its place.</summary>
public sealed partial class VoiceController
{
    private PartyView? partyView;
    private bool partyLeft;
    private bool wholeParty; // the player has chosen the voice of the whole party. Otherwise it is that of our friends
    private bool toldWholeParty; // what the server was told last about that
    private bool InPartyVoice => party.Wanted is Destination.Party { Echo: false };

    /// <summary>
    /// There are friends in the party, and people from the duty finder. Then it has two voices, one for the friends and
    /// one for everybody, and we are in one of them at most.
    /// </summary>
    private bool Mixed => partyView is { Own.Count: > 0, Matched.Count: > 0 };
    private bool InNew => wholeParty && Mixed && InPartyVoice;
    private EchoPeer? echo;

    /// <summary>
    /// Joins the voice of the friends in the party, or that of the whole party if there are no friends in it.
    /// </summary>
    public void JoinParty() => JoinParty(everybody: false);

    /// <summary>
    /// Joins the voice of the whole party and leaves that of the friends: those who stay there don't hear us, and we
    /// don't hear them.
    /// </summary>
    public void JoinNewParty() => JoinParty(everybody: true);

    private void JoinParty(bool everybody)
    {
        lock (sync)
        {
            if (!settings.IsOn || partyView is not { } view)
                return;
            var toWhole = view.Matched.Count > 0 && (everybody || view.Own.Count == 0);
            partyLeft = false;
            if (InPartyVoice && toWhole != wholeParty)
            {
                Cross(toWhole);
                TellParty();
                return;
            }
            wholeParty = toWhole;
            Go(party, new Destination.Party(false));
        }
    }

    /// <summary>Back to the voice of the friends, even if nobody is in it any more. Never leaves party voice.</summary>
    public void LeaveNewParty()
    {
        lock (sync)
        {
            if (!InNew)
                return;
            Cross(false);
            TellParty();
        }
    }

    /// <summary>Leaves party voice, whichever of the two it is.</summary>
    public void LeaveParty()
    {
        lock (sync)
        {
            partyLeft = partyView != null; // this party, and not the next one
            wholeParty = false;
            Go(party, null);
        }
    }

    /// <summary>
    /// Who is in the party, a few times a second. Null: we aren't in one, and party voice closes at once. `read`: the
    /// game has said so in the place where we are now, see <see cref="PartyTracker.Sure"/>.
    /// </summary>
    public void OnParty(PartyView? view, bool read = true)
    {
        lock (sync)
        {
            if (settings.Offline)
                return;
            if (!ReferenceEquals(view, partyView))
                PartyChanged(view);
            if (read && location != null && !partyRead)
                PartyIsRead(); // after its voice was joined by itself
        }
    }

    // Call under the lock.
    private void PartyChanged(PartyView? view)
    {
        var previous = partyView;
        partyView = view;
        // Left, and in another party before we looked again, as behind a loading screen: nobody from the one before
        // is in it.
        var anotherParty =
            previous != null
            && view != null
            && !view.Own.Concat(view.Matched).Intersect(previous.Own.Concat(previous.Matched)).Any();
        if (view == null || anotherParty)
            partyLeft = false;
        // The voice of the whole party lasts as long as somebody is here for whom the player joined it. Whoever is
        // new later is new again.
        var wholeStays = wholeParty && view != null && view.Matched.Intersect(previous?.Matched ?? []).Any();
        // An echo test never turns into the real thing by itself, and a party that ended takes its room with it.
        // The voice of the friends ends with the last of them: nobody gets to the new people without asking for it.
        if (
            party.Wanted is Destination.Party d
            && (d.Echo ? previous == null : view == null || anotherParty || (view.Own.Count == 0 && !wholeStays))
        )
            Go(party, null);
        if (!wholeStays)
            Cross(false);
        AutoJoinParty();
        if (InPartyVoice)
            TellParty();
    }

    // Call under the lock. By itself it only ever joins the voice of our friends.
    private void AutoJoinParty()
    {
        if (
            partyView is not { Own.Count: > 0 }
            || partyLeft
            || party.Wanted != null
            || !settings.IsOn
            || !settings.AutoJoinParty
        )
            return;
        wholeParty = false;
        Go(party, new Destination.Party(false));
    }

    /// <summary>
    /// From one of the two voices to the other. Other people hear us there, so the microphone goes off in every mode,
    /// and a held key has to be pressed again. Once we are there it follows the setting for new places, however we got
    /// there. Call under the lock. <see cref="TellParty"/> tells the server.
    /// </summary>
    private void Cross(bool everybody)
    {
        if (wholeParty == everybody)
            return;
        wholeParty = everybody;
        if (!InPartyVoice)
            return;
        party.Arriving = true;
        if (MicIsOn(party))
            (resumeMic, lostWhileDeafened) = (Slot.Party, settings.Deafened);
        if (keptMic == Slot.Party)
            keptMic = null;
        if (Stage.Before == Slot.Party)
            Stage.GoOnIn(null);
        if (talkTarget == Slot.Party)
            SetTalk(null);
        MayComeOn(party);
    }

    /// <summary>
    /// Tells the server who is in the party and in which of its two voices we want to be. Changing between them keeps
    /// the connection, and nothing goes out until the server says that we are there. If it doesn't, we connect again,
    /// because every connection says at its start where we want to be. Call under the lock.
    /// </summary>
    private void TellParty()
    {
        if (party.Active is not { } session)
            return;
        if (toldWholeParty == wholeParty)
        {
            _ = session.TellAsync("party-update", PartyPayload());
            return;
        }
        toldWholeParty = wholeParty;
        var crossing = session.CrossAsync(said => new
        {
            kind = "party",
            members = MemberHashes(),
            whole = wholeParty,
            said,
        });
        Mixer.Clear(Slot.Party); // what was still to be played from the other voice
        _ = Task.Run(async () =>
        {
            var there = await crossing;
            lock (sync)
                // a lost connection comes back without this, and its own loop has to see why it ended
                if (party.Active == session && !session.Lost.IsCompleted)
                    if (!there)
                        party.Bump();
                    else if (!session.Between) // or they have gone on at once
                        Arrived(party);
            wake.Release(); // for a microphone that was turned on meanwhile
        });
    }

    /// <summary>What a connection says at its start, and later if only the members have changed.</summary>
    private object PartyPayload()
    {
        toldWholeParty = wholeParty;
        return new
        {
            kind = "party",
            members = MemberHashes(),
            whole = wholeParty,
        };
    }

    /// <summary>Whom we want to hear in the voice we are in, as hashes.</summary>
    private string[] MemberHashes() =>
        wholeParty ? [.. OwnParty(), .. (partyView?.Matched ?? []).Select(PartyView.Hash)] : OwnParty();

    internal string[] OwnParty() => [.. (partyView?.Own ?? []).Select(PartyView.Hash)];

    public bool InParty(string player) =>
        Volatile.Read(ref partyView) is { } p && (p.Own.Contains(player) || p.Matched.Contains(player));

    private Relation RelationTo(string player) =>
        (relations.TryGetValue(player, out var r) ? r : Relation.None)
        | (Volatile.Read(ref friends).Contains(player) ? Relation.Friend : Relation.None);

    /// <summary>A friend or in our Free Company, as our game shows it.</summary>
    internal bool IsFriend(string player) => RelationTo(player) != Relation.None;

    /// <summary>The friend list has been read. It may be empty for a moment after a login, or for good.</summary>
    internal bool HasFriends => Volatile.Read(ref friends).Count > 0;

    private static readonly TimeSpan longestDuty = TimeSpan.FromHours(3);

    /// <summary>
    /// Whom we went into a duty with is kept until it is over (null), because after an update in the middle of it
    /// nothing else could tell. Friends would be in different voices then, and neither would know why.
    /// </summary>
    internal void KeepOwn(string character, IReadOnlyCollection<string>? own)
    {
        lock (sync)
        {
            if (own == null && settings.DutyParty == null)
                return;
            settings.DutyParty =
                own == null
                    ? null
                    : new()
                    {
                        Character = character,
                        Since = DateTimeOffset.UtcNow,
                        Own = [.. own.Select(PartyView.Hash)],
                    };
            Unsaved();
        }
    }

    /// <summary>
    /// Who of these came into the duty with us. If that wasn't kept, only somebody on the friend list counts as one of
    /// ours.
    /// </summary>
    internal HashSet<string> CameWithUs(string character, IEnumerable<string> others)
    {
        var kept = KeptOwn(character);
        return
        [
            .. others.Where(o =>
                kept?.Contains(PartyView.Hash(o)) ?? (RelationTo(o) & Relation.Friend) == Relation.Friend
            ),
        ];
    }

    private List<string>? KeptOwn(string character) =>
        settings.DutyParty is { Own: { } own } duty
        && duty.Character == character
        && DateTimeOffset.UtcNow - duty.Since is var ago
        && ago >= TimeSpan.Zero
        && ago < longestDuty
            ? own
            : null;

    /// <summary>
    /// Whether <see cref="CameWithUs"/> can tell at all. The friend list may be empty for a moment after a login.
    /// </summary>
    internal bool KnowsWhoCame(string character) => KeptOwn(character) != null || HasFriends;

    private volatile bool onlyParty;
    private volatile bool wasInDuty;

    /// <summary>
    /// Silences everybody but the party, for a hard fight. It isn't saved, and ends with the duty, with party voice and
    /// at logout. A call goes on, because the player chose that as well. Nobody is told about it, neither the others
    /// nor the server.
    /// </summary>
    public bool OnlyParty => onlyParty;

    public void SetOnlyParty(bool on)
    {
        lock (sync)
            onlyParty = on && InPartyVoice;
    }

    /// <summary>What the game says, a few times a second.</summary>
    public void SetInDuty(bool inDuty)
    {
        if (inDuty == wasInDuty)
            return;
        wasInDuty = inDuty;
        if (!inDuty)
            onlyParty = false;
    }

    /// <summary>
    /// Test only: party voice with nobody but an echo in it. Leaves the real party's voice while it runs.
    /// </summary>
    public void SetEchoTest(bool on)
    {
        lock (sync)
        {
            if (on && settings.IsOn)
                Go(party, new Destination.Party(true));
            else if (party.Wanted is Destination.Party { Echo: true })
                Go(party, null);
            if (partyView != null)
                partyLeft = true;
        }
    }

    private void StartEcho(VoiceSession session)
    {
        var server = ServerPolicy.Validate(settings.ServerUrl);
        if (!settings.Accounts.TryGetValue(AccountKey(server, name!), out var me))
            return;
        var echoPeer = echo = new EchoPeer(log);
        _ = Task.Run(async () =>
        {
            try
            {
                await echoPeer.StartAsync(
                    await api.SignInAsync(server, me),
                    await session.EchoTicketAsync(CancellationToken.None)
                );
                throw new VoiceException(await echoPeer.Lost);
            }
            catch (Exception ex) when (ex is VoiceException or OperationCanceledException or TimeoutException)
            {
                lock (sync)
                {
                    if (echo != echoPeer)
                        return; // the player has ended it
                    log($"echo test: {ex.Message}");
                    if (ex is VoiceException v && Holds(v.Code))
                        Hold(server, v.Code, v.About); // as on any other connection
                }
            }
        });
    }

    private void DropEcho()
    {
        if (echo is not { } echoPeer)
            return;
        echo = null;
        _ = Task.Run(async () => await echoPeer.DisposeAsync());
    }
}
