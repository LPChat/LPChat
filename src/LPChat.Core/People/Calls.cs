// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>Who may ring us.</summary>
public enum AllowCalls
{
    Contacts = 0,
    Party = 1,
    Nobody = 2,
}

/// <summary>Calling: we ring them. Ringing: they ring us. On: answered.</summary>
public enum CallPhase
{
    Calling,
    Ringing,
    On,
}

/// <summary>Since: when it began, by this PC's own clock. That also tells two calls apart.</summary>
public sealed record CallView(string Name, CallPhase Phase, long Since);

/// <summary>Id: what the server calls them, for us only. Dnd: they have Do not disturb on.</summary>
public sealed record Contact(string Id, string Name, bool Online, bool Dnd = false)
{
    /// <summary>What they show in place of their name, or null.</summary>
    public PersonLook? Look { get; init; }
}

/// <summary>Seen: the player has had it on the screen.</summary>
public sealed record MissedCall
{
    public string Name { get; init; } = "";
    public DateTime At { get; init; }
    public bool Seen { get; init; }
}

/// <summary>
/// Note: how the last call or request ended, as a code and the person it is about. Silent: Do not disturb is on.
/// </summary>
public sealed record CallsStatus(
    VoiceState Line,
    string? Error,
    CallView? Current,
    IReadOnlyList<Contact> Contacts,
    IReadOnlyList<Contact> Asked,
    IReadOnlyList<MissedCall> Missed,
    int NewMissed,
    (string Code, string Name) Note,
    string MyCode,
    bool Silent = false
)
{
    /// <summary>How many notes there have been, this one too.</summary>
    public int Notes { get; init; }

    /// <summary>
    /// Somebody is calling and Do not disturb is on: no sound and no box, only their row in the list of contacts.
    /// </summary>
    public CallView? Quietly => Silent && Current is { Phase: CallPhase.Ringing } ? Current : null;

    /// <summary>We ring a contact who has Do not disturb on, as the list of contacts says.</summary>
    public bool WontRing => Current is { Phase: CallPhase.Calling } c && Contacts.Any(p => p.Name == c.Name && p.Dnd);
}

/// <summary>
/// Contacts, ringing, and the one call we can be in, as the server tells of them. The voice of a call runs in the
/// controller's room for calls.
/// </summary>
public sealed class Calls : LineUser
{
    private sealed class CurrentCall(string? id, string name, CallPhase phase)
    {
        public string? Id = id; // null until the server has answered our request
        public readonly string Name = name;
        public CallPhase Phase = phase;
        public readonly long Since = Environment.TickCount64;
        public long? Answered; // when, by Clock
    }

    private readonly RoomSlot line;
    private readonly RoomSlot call;
    private CurrentCall? current;

    private IReadOnlyList<Contact> contacts
    {
        get;
        set => (field, contactNames) = (value, [.. value.Select(c => c.Name)]);
    } = [];

    private volatile HashSet<string> contactNames = []; // replaced, never changed
    private IReadOnlyList<Contact> asked = [];
    private List<MissedCall> missed = []; // replaced, never changed
    private string myCode = "";
    private volatile bool on;

    // limits how often it rings for somebody who doesn't answer or decline
    private readonly Meter rings = new(12, 1 / 600.0);
    internal int WaitMs = 150_000; // a call that nobody has let us into by then is over

    internal Calls(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line, RoomSlot call)
        : base(owner, sync, settings) => (this.line, this.call) = (line, call);

    /// <summary>Read by the audio thread.</summary>
    internal bool IsContact(string player) => contactNames.Contains(player);

    internal IReadOnlyList<Contact> Everybody => contacts;

    /// <summary>In an answered call. Read by the audio thread.</summary>
    public bool On => on;
    internal bool Busy => current != null;
    internal bool Ringing => current is { Phase: CallPhase.Ringing };
    internal string? With => current?.Name;

    // replaced in tests. It doesn't change with the time of day
    internal Func<long> Clock = () => Environment.TickCount64;
    private int? lasted; // the seconds of the call before this one

    /// <summary>
    /// For how many seconds the call has been on, or was on once it has ended. Null if nobody answered it. Only this PC
    /// knows it, and it isn't saved.
    /// </summary>
    public int? Seconds
    {
        get
        {
            lock (sync)
                return current != null ? Lasted(current) : lasted;
        }
    }

    private int? Lasted(CurrentCall c) => c.Answered is { } at ? (int)((Clock() - at) / 1000) : null;

    /// <summary>0:07, 12:34 or 1:02:05.</summary>
    public static string Time(int seconds) =>
        seconds < 3600
            ? $"{seconds / 60}:{seconds % 60:00}"
            : $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";

    private static CallView View(CurrentCall c) => new(c.Name, c.Phase, c.Since);

    internal CallsStatus Status() =>
        new(
            line.State,
            line.Error,
            current is { } c ? View(c) : null,
            contacts,
            asked,
            missed,
            missed.Count(m => !m.Seen),
            Note,
            myCode,
            settings.DoNotDisturb
        )
        {
            Notes = Notes,
        };

    // ---- what the player does (any thread) ----

    /// <summary>Rings a contact, or someone in the party if they allow it.</summary>
    public void Ring(string name)
    {
        lock (sync)
        {
            if (current != null)
                return;
            var mine = current = new(null, name, CallPhase.Calling);
            Note = ("", "");
            owner.CallBegins();
            object who = contacts.FirstOrDefault(c => c.Name == name) is { } contact
                ? new { contact = contact.Id }
                : new { name = PartyView.Hash(name), party = owner.OwnParty() };
            Ask("call", who, (answer, error) =>
            {
                var id = answer is { } a ? Str(a, "callId") : "";
                if (current != mine)
                {
                    if (id != "")
                        Tell("call-stop", new { callId = id }); // cancelled before the server knew about it
                }
                else if (id == "")
                    End(error ?? "error");
                else
                    mine.Id = id;
            });
        }
    }

    /// <summary>
    /// Answers the call that the player was shown, and no other: that one may be over by now, and somebody else
    /// ringing.
    /// </summary>
    public void Answer(CallView shown)
    {
        lock (sync)
        {
            if (current is not { Phase: CallPhase.Ringing } mine || View(mine) != shown)
                return;
            rings.Give();
            mine.Phase = CallPhase.On;
            mine.Answered = Clock();
            on = true;
            owner.MuteForCall(byUs: true);
            Ask("call-answer", new { callId = mine.Id }, (_, error) =>
            {
                if (error != null && current == mine)
                    End("lost");
            });
        }
    }

    /// <summary>
    /// Stops the ringing on this side only: the caller isn't told. Only for the call that the player was shown, as with
    /// Answer.
    /// </summary>
    public void Ignore(CallView shown)
    {
        lock (sync)
        {
            if (current is not { Phase: CallPhase.Ringing } mine || View(mine) != shown)
                return;
            rings.Give();
            Tell("call-ignore", new { callId = mine.Id }); // it comes back as a missed call
            End("");
        }
    }

    /// <summary>Decline, cancel or hang up.</summary>
    public void Stop()
    {
        lock (sync)
        {
            if (current is not { } mine)
                return;
            if (mine.Phase == CallPhase.Ringing)
                rings.Give();
            if (mine.Id != null)
                Tell("call-stop", new { callId = mine.Id });
            End(mine.Phase == CallPhase.On ? "ended" : "");
        }
    }

    /// <summary>Someone in one of our rooms, by <see cref="VoiceController.IdOf"/>.</summary>
    public void AskContact(string id, string name) => Do("contact-ask", new { id }, "asked", name);

    public void AnswerContact(Contact who, bool accept) =>
        Do("contact-answer", new { id = who.Id, accept }, "", who.Name);

    /// <summary>Once the server has done it, their star is gone, too.</summary>
    public void RemoveContact(Contact who) => Do("contact-remove", new { id = who.Id }, "", who.Name, () =>
        {
            if (!owner.IsFavorite(who.Name))
                return;
            owner.SetFavorite(who.Name, false);
            owner.Unsaved();
        });

    private readonly HashSet<string> leaving = []; // contacts we have blocked: each is asked about once

    /// <summary>
    /// Whoever we block isn't a contact any more, on either side. What was blocked without a connection goes with the
    /// next list. Call under the lock.
    /// </summary>
    internal void RemoveBlocked()
    {
        if (line.Active == null)
            return;
        leaving.IntersectWith(contacts.Select(c => c.Id));
        foreach (var contact in contacts)
            if (owner.IsBlocked(contact.Name) && leaving.Add(contact.Id))
                Ask("contact-remove", new { id = contact.Id }, (_, error) =>
                {
                    if (error != null)
                        leaving.Remove(contact.Id);
                });
    }

    public void UseCode(string code) => Do("contact-use-code", new { code }, "added", "");

    public void NewCode()
    {
        lock (sync)
            Ask("contact-code", new { }, (answer, error) =>
            {
                if (error != null)
                    Note = (error, "");
                else
                    myCode = answer is { } a ? Names.Token(Str(a, "code")) : "";
            });
    }

    public void SeenMissed()
    {
        lock (sync)
            if (missed.Exists(m => !m.Seen))
                Keep([.. missed.Select(m => m with { Seen = true })]);
    }

    public void ClearMissed()
    {
        lock (sync)
            Keep([]);
    }

    /// <summary>Takes one off the list.</summary>
    public void Forget(MissedCall one)
    {
        lock (sync)
            Keep([.. missed.Where(m => m.Name != one.Name || m.At != one.At)]);
    }

    /// <summary>Saves the missed calls, on this PC only.</summary>
    private void Keep(List<MissedCall> next)
    {
        missed = next;
        if (owner.MyAccount() is not { } me)
            return;
        me.Missed = next;
        owner.Unsaved();
    }

    internal void LineOpened()
    {
        missed = owner.MyAccount()?.Missed ?? [];
        leaving.Clear();
        RemoveBlocked(); // the list may have come a moment before
    }

    // ---- what contacts look like while they are offline (under the lock) ----
    //
    // They go on looking as we saw them last.

    private LastLook Known(string id) => LastLook.Read(owner.MyAccount()?.ContactLooks.GetValueOrDefault(id));

    /// <summary>By their name. Nothing for whoever isn't a contact.</summary>
    internal LastLook LastOf(string player) =>
        contacts.FirstOrDefault(c => c.Name == player) is { } contact
            ? Known(contact.Id) with
            {
                Look = contact.Look,
            }
            : LastLook.None;

    private void Remember(string id, LastLook look)
    {
        if (owner.MyAccount() is not { } me)
            return;
        var text = look == LastLook.None ? null : look.Write();
        if (me.ContactLooks.GetValueOrDefault(id) == text)
            return;
        var next = new Dictionary<string, string>(me.ContactLooks);
        if (text == null)
            next.Remove(id);
        else
            next[id] = text;
        me.ContactLooks = next;
        owner.Unsaved();
    }

    /// <summary>Of those who aren't contacts any more nothing stays.</summary>
    private void ForgetLooks(IReadOnlyList<Contact> still)
    {
        if (owner.MyAccount() is not { ContactLooks.Count: > 0 } me)
            return;
        var ids = still.Select(c => c.Id).ToHashSet();
        if (me.ContactLooks.Keys.All(ids.Contains))
            return;
        me.ContactLooks = me.ContactLooks.Where(x => ids.Contains(x.Key)).ToDictionary();
        owner.Unsaved();
    }

    private Contact AsLastSeen(Contact contact)
    {
        var last = Known(contact.Id);
        if (!contact.Online && contact.Look == null)
            return contact with { Look = last.Look };
        owner.Saw(contact.Name, new LastLook(contact.Look, null));
        Remember(contact.Id, last with { Look = contact.Look });
        return contact;
    }

    /// <summary>
    /// The card of a contact as the server has just told it, or as we saw it last if it says nothing. That was when it
    /// was last open.
    /// </summary>
    internal Profile AsLastSeen(string id, Profile card)
    {
        if (contacts.FirstOrDefault(c => c.Id == id) is not { } contact)
            return card;
        var (last, now) = (Known(id), Profiles.Last(card));
        // whoever shows something has it on the card as well, so this one says nothing about it
        if (now == LastLook.None && (!contact.Online || contact.Look != null))
            return Profiles.Card(last);
        if (last.Banner is { } had && had != card.Banner)
            owner.Pictures.Forget(had);
        Remember(id, now with { Look = contact.Look });
        return card;
    }

    private void Do(string what, object data, string done, string name, Action? then = null)
    {
        lock (sync)
        {
            Note = ("", ""); // the same answer twice is news as well
            Ask(what, data, (answer, error) =>
            {
                Note =
                    error != null
                        ? (error, name)
                        : (done, answer is { } a && Str(a, "name") is { Length: > 0 } n ? Names.Character(n) : name);
                if (error == null)
                    then?.Invoke();
            });
        }
    }

    // ---- what the server says (under the lock, in order) ----

    internal void Told(string what, JsonElement data)
    {
        switch (what)
        {
            case "contacts":
                var all = People(data, "contacts");
                owner.Follow(all);
                ForgetLooks(all);
                contacts = [.. all.Select(AsLastSeen)];
                foreach (var contact in contacts)
                    owner.Pictures.Follow(contact.Name, contact.Look?.Face);
                asked = People(data, "asked");
                if (data.TryGetProperty("code", out var open) && open.ValueKind == JsonValueKind.False)
                    myCode = ""; // it has been used
                owner.HasContacts(contacts.Count + asked.Count > 0);
                RemoveBlocked();
                break;
            case "contact-changed" when Person(data) is { } now: // all of them, because they came or went
                if (!contacts.Any(c => c.Id == now.Id))
                    break;
                owner.Follow([.. contacts.Select(c => c.Id == now.Id ? now : c)]);
                now = AsLastSeen(now);
                contacts = InOrder(contacts.Select(c => c.Id == now.Id ? now : c));
                owner.Pictures.Follow(now.Name, now.Look?.Face);
                break;
            case "contact-changed": // only their Do not disturb. For anything else a new list comes
                contacts =
                [
                    .. contacts.Select(c =>
                        c.Id == Str(data, "id") ? c with { Dnd = c.Online && Yes(data, "dnd") } : c
                    ),
                ];
                break;
            case "ring"
                when current is null or { Phase: CallPhase.Calling, Id: null }
                    && MayRing(Names.Character(Str(data, "name")))
                    && rings.Take():
                // If we were ringing them at the same moment, theirs came first and ours is refused. A call that has an
                // id is never replaced.
                current = new(Str(data, "callId"), Names.Character(Str(data, "name")), CallPhase.Ringing);
                Note = ("", "");
                owner.PlaceOver(Slot.Call);
                if (settings.DoNotDisturb)
                    rings.Give(); // no sound, so it doesn't count
                break;
            // While it rings here only the player's own answer lets it begin.
            case "call-on"
                when call.Wanted == null && Mine(Str(data, "callId")) is { Phase: not CallPhase.Ringing } mine:
                // if we answered, this was done then, and the player may have turned on another microphone since
                if (mine.Phase != CallPhase.On)
                    owner.MuteForCall(byUs: false);
                mine.Phase = CallPhase.On;
                mine.Answered ??= Clock(); // set already if we answered, and never set anew
                on = true;
                owner.Go(call, new Destination.Call(mine.Id!, mine.Name));
                break;
            case "call-end" when Mine(Str(data, "callId")) != null:
                End(Names.Code(Str(data, "reason")));
                break;
            case "missed":
                Miss(Names.Character(Str(data, "name")));
                break;
        }
    }

    private void Miss(string name)
    {
        Keep([new() { Name = name, At = DateTime.Now }, .. missed.Take(19)]);
    }

    /// <summary>
    /// A few times a second. A call that nobody has let us into for so long is over, whether the server says so or not.
    /// </summary>
    internal void Tick()
    {
        if (current is not { } mine || call.Wanted != null || Environment.TickCount64 - mine.Since < WaitMs)
            return;
        if (mine.Id != null)
            Tell("call-stop", new { callId = mine.Id });
        if (mine.Phase == CallPhase.Ringing)
            Miss(mine.Name);
        End(mine.Phase == CallPhase.Ringing ? "missed" : "lost");
    }

    /// <summary>Whether this name may ring here: not if the player wants no calls at all, or none right now.</summary>
    private bool MayRing(string name) =>
        Names.IsCharacter(name) && settings.AllowCalls != AllowCalls.Nobody && !owner.Quiet;

    /// <summary>
    /// The current call if this is its id. Our own call may be answered before the reply that names it was handled.
    /// </summary>
    private CurrentCall? Mine(string id)
    {
        if (current is { Id: null, Phase: CallPhase.Calling } c)
            c.Id = id;
        return current?.Id == id ? current : null;
    }

    private void End(string why)
    {
        if (current is not { } mine)
            return;
        lasted = Lasted(mine);
        current = null;
        on = false;
        // then no box is shown, not even for how it ended
        var quietly = mine.Phase == CallPhase.Ringing && settings.DoNotDisturb;
        if (quietly && why == "lost")
            Miss(mine.Name); // the server can't say so any more
        Note = (quietly || why == "missed" ? "" : why, mine.Name); // the missed list says it already
        if (call.Wanted != null)
            owner.Go(call, null);
        owner.PlaceOver(Slot.Call);
    }

    /// <summary>Nobody can ring us or be rung. A call that is running has its own connection and goes on.</summary>
    internal void LineLost()
    {
        contacts = [.. contacts.Select(c => c with { Online = false, Dnd = false })];
        myCode = "";
        if (current is { } c && (c.Phase != CallPhase.On || call.Wanted == null))
            End("lost");
    }

    /// <summary>Everything ended at once. A call doesn't come back by itself after that.</summary>
    internal void Dropped() => End("lost");

    /// <summary>The call's room is gone for good, for example because the server was restarted.</summary>
    internal void RoomGone()
    {
        if (on)
            End("lost");
    }

    internal void Reset()
    {
        if (Ringing)
            Ignore(View(current!)); // nobody has declined it, so whoever calls isn't told that
        Stop();
        lasted = null;
        (contacts, asked, missed, Note, myCode) = ([], [], [], ("", ""), "");
    }

    private void Tell(string what, object data) => _ = line.Active?.TellAsync(what, data);

    private void Ask(string what, object data, Action<JsonElement?, string?> then) =>
        _ = Ask(line.Active, what, data, then);

    private static IReadOnlyList<Contact> People(JsonElement j, string list) => InOrder(Things(j, list).Select(Read));

    /// <summary>One of them with all that is known now, or null if it doesn't say whether they are online.</summary>
    private static Contact? Person(JsonElement j) =>
        j.ValueKind == JsonValueKind.Object
        && j.TryGetProperty("online", out var online)
        && online.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Read(j)
            : null;

    private static Contact Read(JsonElement c) =>
        new(Str(c, "id"), Names.Character(Str(c, "name")), Yes(c, "online"), Yes(c, "online") && Yes(c, "dnd"))
        {
            Look = PersonLook.Read(c),
        };

    private static IReadOnlyList<Contact> InOrder(IEnumerable<Contact> people) =>
        [.. people.OrderBy(c => c.Name, StringComparer.Ordinal)];
}
