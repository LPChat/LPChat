// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>
/// What a player shows on their card. Color: 0xRRGGBB, or null for the one that comes from their name. Languages: only
/// ones we know. Twitch: only told of ourselves here; of others it is in <see cref="CommunityPerson.Twitch"/>.
/// </summary>
public sealed partial record Profile(int? Color, IReadOnlyList<Language> Languages, string Twitch = "")
{
    /// <summary>These only while they are a supporter.</summary>
    public PersonLook? Look { get; init; }
    public ServerPicture? Banner { get; init; }

    /// <summary>Only on our own card: our custom ID, also while we don't show it.</summary>
    public OwnId? OwnId { get; init; }

    /// <summary>Only on our own card: we can change our ID as often as we like.</summary>
    public bool IdFree { get; init; }

    public const int LongestBio = 100;

    /// <summary>Right below the name, without line breaks. "" if there is none.</summary>
    public string Bio { get; init; } = "";

    /// <summary>From our list or their own, see <see cref="LPChat.Core.Interests"/>.</summary>
    public IReadOnlyList<string> Interests { get; init; } = [];

    /// <summary>
    /// Only on our own card: why nobody else is shown our bio and our own interests right now, as a code, or "".
    /// </summary>
    public string TextsOff { get; init; } = "";

    /// <summary>Our own card as the others get it.</summary>
    public Profile ForOthers() =>
        TextsOff == ""
            ? this
            : this with
            {
                Bio = "",
                Interests = [.. Interests.Where(LPChat.Core.Interests.All.Contains)],
            };

    public static readonly Profile Empty = new(null, []);

    [GeneratedRegex(@"^[A-Za-z0-9_]{4,25}\z")]
    private static partial Regex TwitchRule();

    /// <summary>A name on Twitch. Nothing else gets into an address that we open.</summary>
    public static bool IsTwitch(string? name) => name != null && TwitchRule().IsMatch(name);
}

/// <summary>
/// Whose card it is, by what the server has told us of them. One of: Id (somebody we see right now), Contact, Asked
/// (they want to be one), or Person in a venue or group.
/// </summary>
public sealed record CardOf(
    string? Id = null,
    string? Contact = null,
    string? Asked = null,
    string? CommunityId = null,
    string? Person = null
);

/// <summary>Our own card, and that of others while it is open. Nothing is asked before somebody opens one.</summary>
public sealed partial class Profiles : LineUser
{
    private const int Kept = 50;
    internal int GoodMs = 60_000;
    private readonly RoomSlot line;
    private readonly Dictionary<CardOf, (Profile? Card, long At)> cards = []; // null: asked, no answer yet
    private readonly Dictionary<CardOf, string> names = []; // whose they are, as far as we were told
    private Profile own = Profile.Empty;

    internal Profiles(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings) => this.line = line;

    /// <summary>Known once we are connected.</summary>
    public Profile Own
    {
        get
        {
            lock (sync)
                return own;
        }
    }

    /// <summary>Asks the first time, and again after a while. Null until the answer is there.</summary>
    public Profile? Of(CardOf who, string? player = null)
    {
        lock (sync)
        {
            if (player != null)
                names[who] = player;
            var now = Environment.TickCount64;
            if (cards.TryGetValue(who, out var known) && now - known.At < GoodMs)
                return known.Card;
            if (line.Active is not { } session)
                return known.Card;
            if (cards.Count >= Kept)
                foreach (var old in cards.OrderBy(x => x.Value.At).Take(Kept / 2).Select(x => x.Key).ToArray())
                {
                    cards.Remove(old);
                    names.Remove(old);
                }
            cards[who] = (known.Card, now);
            _ = Ask(
                session,
                "card",
                new
                {
                    id = who.Id,
                    contact = who.Contact,
                    asked = who.Asked,
                    serverId = who.CommunityId,
                    person = who.Person,
                },
                (answer, _) =>
                {
                    var next = answer is { } card ? Read(card) : known.Card ?? Profile.Empty;
                    if (answer != null && who.Contact is { } contact)
                        next = owner.Calls.AsLastSeen(contact, next);
                    if (names.TryGetValue(who, out var name))
                        owner.Saw(name, Last(next));
                    ForgetPictures(known.Card, next);
                    if (cards.ContainsKey(who))
                        cards[who] = (next, Environment.TickCount64);
                }
            );
            return known.Card;
        }
    }

    /// <summary>What was on their card if it was open lately. Call under the lock.</summary>
    internal LastLook LastOf(string player) =>
        names
            .Where(n => n.Value == player)
            .Select(n => cards.GetValueOrDefault(n.Key))
            .OrderByDescending(c => c.At)
            .FirstOrDefault()
            .Card
            is { } card
            ? Last(card)
            : LastLook.None;

    /// <summary>
    /// How their card can be asked for: as a contact, as somebody who wants to be one, or as somebody we see right now.
    /// There: them as one of the people of a venue; exactly: the click was on that one, so it isn't somebody else of
    /// this name. Null if there is no way.
    /// </summary>
    public CardOf? Way(VoiceStatus status, string player, CardOf? there = null, bool exactly = false)
    {
        if (exactly && there != null)
            return there;
        if (status.Calls.Contacts.FirstOrDefault(c => c.Name == player) is { } contact)
            return new(Contact: contact.Id);
        if (status.Calls.Asked.FirstOrDefault(c => c.Name == player) is { } asked)
            return new(Asked: asked.Id);
        return owner.IdOf(player) is { } id ? new(Id: id) : there;
    }

    /// <summary>
    /// What others see from now on. The task gives the error code, or null when it worked. Interests and bio: null
    /// leaves them as they are.
    /// </summary>
    public Task<string?> Save(
        int? color,
        IReadOnlyList<Language> languages,
        IReadOnlyList<string>? interests = null,
        string? bio = null
    ) =>
        Tell(
            "profile",
            new
            {
                color,
                languages = languages.Select(l => l.Id).ToArray(),
                interests,
                bio,
            },
            () =>
                own = own with
                {
                    Color = color,
                    Languages = [.. languages],
                    Interests = interests ?? own.Interests,
                    Bio = bio ?? own.Bio,
                }
        );

    /// <summary>For owners of venues and DJs. "" takes the link away.</summary>
    public Task<string?> SetTwitch(string name) =>
        Tell("twitch", new { name = name == "" ? null : name }, () => own = own with { Twitch = name });

    // ---- our custom ID, for supporters. The tasks give the error code, or null when it worked ----

    public Task<string?> SaveId(CustomId id) =>
        Tell("custom-id", NameLook.Tell(id.Look, new() { ["id"] = id.Text, ["star"] = (int)id.Stars }), LineOpened);

    /// <summary>Whether others see it. Off: they see the character name, and the ID stays ours.</summary>
    public Task<string?> ShowId(bool on) => Tell("custom-id-show", new { on }, LineOpened);

    public Task<string?> RemoveId() => Tell("custom-id-remove", new { }, LineOpened);

    private Task<string?> Tell(string what, object data, Action worked)
    {
        lock (sync)
            return Ask(line.Active, what, data, (_, error) =>
            {
                if (error == null)
                    worked();
            });
    }

    /// <summary>
    /// Asks for our own once more. The link to Twitch goes with the last role it belongs to, and no message says so.
    /// </summary>
    public void Refresh()
    {
        lock (sync)
            LineOpened();
    }

    internal void LineOpened() => _ = Ask(line.Active, "card", new { }, (answer, _) =>
        {
            if (answer is { } card)
            {
                var next = Read(card);
                ForgetPictures(own, next);
                own = next;
            }
        });

    /// <summary>What isn't on this card any more goes from this PC.</summary>
    private void ForgetPictures(Profile? had, Profile next)
    {
        if (had?.Banner is { } banner && banner != next.Banner)
            owner.Pictures.Forget(banner);
        if (had?.Look?.Face is { } face && face != next.Look?.Face)
            owner.Pictures.Forget(face);
    }

    internal void Reset()
    {
        cards.Clear();
        names.Clear();
        (own, draft) = (Profile.Empty, null);
    }

    /// <summary>All of a card that isn't a picture or an ID, as the server would say it. "": nothing.</summary>
    private static string TextsOf(Profile card) =>
        card.Color == null && card.Languages.Count == 0 && card.Interests.Count == 0 && card.Bio == ""
            ? ""
            : JsonSerializer.Serialize(
                new
                {
                    color = card.Color,
                    languages = card.Languages.Select(l => l.Id),
                    interests = card.Interests,
                    bio = card.Bio,
                }
            );

    internal static LastLook Last(Profile card) => new(card.Look, card.Banner, TextsOf(card));

    /// <summary>The card of somebody as we saw it last.</summary>
    internal static Profile Card(LastLook last)
    {
        var card = Profile.Empty;
        try
        {
            if (last.Texts != "")
            {
                using var json = JsonDocument.Parse(last.Texts);
                card = Read(json.RootElement);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        { /* then there is only the rest */
        }
        return card with { Look = last.Look, Banner = last.Banner };
    }

    private static Profile Read(JsonElement answer) =>
        new(
            answer.TryGetProperty("color", out var c)
            && c.ValueKind == JsonValueKind.Number
            && c.TryGetInt32(out var rgb)
            && rgb is >= 0 and <= 0xFFFFFF
                ? rgb
                : null,
            [
                .. Each(answer, "languages")
                    .Take(LPChat.Core.Languages.Most)
                    .Where(l => l.ValueKind == JsonValueKind.String)
                    .Select(l => LPChat.Core.Languages.Find(l.GetString()))
                    .OfType<Language>()
                    .Distinct(),
            ],
            Profile.IsTwitch(Str(answer, "twitch")) ? Str(answer, "twitch") : ""
        )
        {
            Look = PersonLook.Read(answer),
            Banner = ServerPicture.Read(answer, "banner"),
            OwnId = OwnId.Read(answer),
            IdFree = Yes(answer, "idFree"),
            Bio = Names.Shown(Str(answer, "bio"), Profile.LongestBio),
            Interests = LPChat.Core.Interests.Read(
                Each(answer, "interests").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())
            ),
            TextsOff = Str(answer, "texts") switch
            {
                "" => "",
                "texts-stopped" => "texts-stopped",
                _ => "texts-off",
            },
        };
}
