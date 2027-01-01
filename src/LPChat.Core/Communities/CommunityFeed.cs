// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;
using static LPChat.Core.LineUser;

namespace LPChat.Core;

/// <summary>
/// A venue or group in a message, and which parts of it the message had. About: its name and everything else that is
/// short, with the alarms.
/// </summary>
internal sealed record CommunityPart(
    CommunityView View,
    bool About,
    bool Channels,
    bool People,
    bool Banned,
    IReadOnlyList<CommunityAlarm> Alarms
)
{
    /// <summary>What is different among its people, if the message didn't have all of them.</summary>
    public PeopleStep? Step { get; init; }
}

/// <summary>
/// What is different in a list of people. Came: who is new in it, or is something else now. Gone: the ids of those who
/// aren't in it any more.
/// </summary>
internal sealed record PeopleStep(IReadOnlyList<CommunityPerson> Came, IReadOnlyList<string> Gone);

/// <summary>
/// How many are in a channel now. Inside: who, if we may know that. Step: only what is different there, and Inside is
/// empty then.
/// </summary>
internal sealed record ChannelNews(string Id, int Count, IReadOnlyList<CommunityPerson> Inside, PeopleStep? Step);

/// <summary>
/// What a message says about our venues and groups. More: the ones that come next. Gone: we aren't in this one any
/// more. In: people came into these Channels of it, or left them.
/// </summary>
internal sealed record CommunityNews(
    int Number,
    bool Whole,
    IReadOnlyList<CommunityPart> Communities,
    IReadOnlyCollection<string> More,
    string? Gone,
    string In,
    IReadOnlyList<ChannelNews> Channels
)
{
    /// <summary>What it says about this one.</summary>
    public CommunityPart? Of(string id) => Communities.FirstOrDefault(part => part.View.Id == id);
}

/// <summary>
/// Our venues and groups, put together from the messages of the server: all of them once, and then what has changed.
///   servers { n, servers, more }        all of them. Those in `more` follow, each in a message of its own
///   server-changed { n, id, server }    the parts of one that are different. Null: we aren't in it any more
///   channel-people { n, id, channels }  how many are in these channels, and who, if we may know that
/// In place of a list of people there can be { came, gone }, see <see cref="PeopleStep"/>.
/// n goes up by one each time. If one is missing, or doesn't fit what we have, we ask for all of them, and not again
/// for a while. Until they come, only what is gone is taken away.
/// </summary>
internal sealed class CommunityFeed
{
    internal static int AskMs = 30_000;

    // far more than there can be: venues and groups, people in the channels of one, and names of all kinds
    private const int Most = 100;
    private const int MostInside = 1200;
    private const int MostInAll = 500_000;

    private readonly Dictionary<string, CommunityView> communities = [];

    // of a long list: those that follow in messages of their own
    private readonly HashSet<string> coming = [];
    private object? line; // the connection whose numbers these are

    // total: how many names all of it has, counted as it comes, so that a small message stays cheap. sure: no message
    // is missing
    private int last;
    private int total;
    private bool sure = true;
    private long askAt;
    private long asked = -AskMs;

    /// <summary>By name.</summary>
    public IReadOnlyList<CommunityView> All { get; private set; } = [];

    /// <summary>All of it is here, so we aren't in any other.</summary>
    public bool Whole => line != null && sure && coming.Count == 0;

    /// <summary>
    /// Before the lock is taken, because a long list takes a while and the windows wait for the lock. Null: it is about
    /// something else, or makes no sense.
    /// </summary>
    internal static CommunityNews? Read(string what, JsonElement json)
    {
        var number = Communities.Count(json, "n", int.MaxValue);
        if (what == "servers")
            return new(
                number,
                true,
                [.. Things(json, "servers").Select(item => Part(item, true))],
                [
                    .. Each(json, "more")
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!),
                ],
                null,
                "",
                []
            );
        if (Str(json, "id") is not { Length: > 0 } id)
            return null;
        if (what == "channel-people")
            return new(number, false, [], [], null, id, Communities.InChannels(json));
        if (what != "server-changed" || !json.TryGetProperty("server", out var community))
            return null;
        if (community.ValueKind == JsonValueKind.Null)
            return new(number, false, [], [], id, "", []);
        return community.ValueKind == JsonValueKind.Object && Str(community, "id") == id
            ? new(number, false, [Part(community, false)], [], null, "", [])
            : null;
    }

    /// <summary>`whole`: what is missing in it, there is none of.</summary>
    private static CommunityPart Part(JsonElement json, bool whole)
    {
        bool Has(string part) => whole || json.TryGetProperty(part, out _);
        return new(
            Communities.Read(json),
            Has("name"),
            Has("channels"),
            Has("people"),
            Has("banned"),
            Communities.Alarms(json)
        )
        {
            Step = Has("people") ? null : Communities.Step(json),
        };
    }

    /// <summary>A new connection counts from one, and begins with the whole list.</summary>
    public void Begin(object from, long now)
    {
        if (from == line)
            return;
        (line, last, sure, askAt) = (from, 0, false, now + AskMs);
    }

    /// <summary>Is it time to ask for the whole list? If so, that counts as asked.</summary>
    public bool Asks(long now)
    {
        if (sure || now < askAt)
            return false;
        (asked, askAt) = (now, now + AskMs);
        return true;
    }

    /// <summary>False if it changed nothing.</summary>
    public bool Hear(object from, CommunityNews news, long now)
    {
        Begin(from, now);
        if (news.Whole)
        {
            foreach (var id in communities.Keys.Except(news.More).ToArray())
                Drop(id); // the others stay until they come, in a moment
            coming.Clear();
            coming.UnionWith(news.More);
        }
        // right in any case, whatever else we missed
        if (news.Gone != null)
        {
            Drop(news.Gone);
            coming.Remove(news.Gone);
        }
        coming.ExceptWith(news.Communities.Select(part => part.View.Id));
        var next =
            (news.Whole || (sure && news.Number == last + 1))
            && news.Communities.All(Put)
            && (news.In == "" || PeopleMoved(news.In, news.Channels));
        (last, sure) = (news.Number, next);
        if (!next)
            askAt = Math.Max(now, asked + AskMs);
        if (!next && news.Gone == null)
            return false;
        All =
        [
            .. communities
                .Values.OrderBy(community => community.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(community => community.Id, StringComparer.Ordinal),
        ];
        return true;
    }

    /// <summary>False if it makes no sense: a part of one that we don't know, or more than there can be.</summary>
    private bool Put(CommunityPart part)
    {
        var view = part.View;
        var was = communities.GetValueOrDefault(view.Id);
        if (was == null)
            return part.About && part.Step == null && communities.Count < Most && Keep(view, 0);
        var people = part.People ? view.People : was.People;
        if (part.Step is { } step)
        {
            if (After(was.People, step) is not { } next)
                return false;
            people = Communities.InOrder(next);
        }
        return Keep(
            (part.About ? view : was) with
            {
                Channels = part.Channels ? view.Channels : was.Channels,
                People = people,
                Banned = part.Banned ? view.Banned : was.Banned,
            },
            Size(was)
        );
    }

    /// <summary>False if it makes no sense for what we have.</summary>
    private bool PeopleMoved(string id, IReadOnlyList<ChannelNews> news)
    {
        if (!communities.TryGetValue(id, out var view))
            return false;
        var channels = view.Channels.ToArray();
        for (var i = 0; i < channels.Length; i++)
        {
            var channel = channels[i];
            if (news.FirstOrDefault(now => now.Id == channel.Id) is not { } now)
                continue;
            var inside = now.Inside;
            if (now.Step is { } step)
            {
                // the number has to fit as well
                if (After(channel.Inside, step) is not { } next || next.Count != now.Count)
                    return false;
                inside =
                [
                    .. next.OrderBy(person => person.Name, StringComparer.Ordinal)
                        .ThenBy(person => person.Id, StringComparer.Ordinal),
                ];
            }
            channels[i] = channel with { Count = now.Count, Inside = inside };
        }
        return Keep(view with { Channels = channels }, Size(view));
    }

    /// <summary>
    /// A list of people after this step. Null if it doesn't fit: somebody goes who wasn't there, or one id is there
    /// twice.
    /// </summary>
    private static Dictionary<string, CommunityPerson>.ValueCollection? After(
        IReadOnlyList<CommunityPerson> was,
        PeopleStep step
    )
    {
        var people = new Dictionary<string, CommunityPerson>();
        if (!was.All(person => people.TryAdd(person.Id, person)) || !step.Gone.All(people.Remove))
            return null;
        var came = new HashSet<string>();
        foreach (var person in step.Came)
        {
            if (person.Id == "" || !came.Add(person.Id))
                return null;
            people[person.Id] = person;
        }
        return people.Values;
    }

    /// <summary>
    /// Which of its people are in a channel comes with the channels. `before`: how much it was until now. False if it
    /// is too much.
    /// </summary>
    private bool Keep(CommunityView view, int before)
    {
        var all = total - before + Size(view);
        if (all > MostInAll || view.Channels.Sum(channel => channel.Inside.Count) > MostInside)
            return false;
        var inside = view.Channels.SelectMany(channel => channel.Inside).Select(person => person.Id).ToHashSet();
        if (view.People.Any(person => person.Here != inside.Contains(person.Id)))
            view = view with
            {
                People =
                [
                    .. view.People.Select(person =>
                        person.Here == inside.Contains(person.Id) ? person : person with { Here = !person.Here }
                    ),
                ],
            };
        (communities[view.Id], total) = (view, all);
        return true;
    }

    private void Drop(string id)
    {
        if (communities.Remove(id, out var was))
            total -= Size(was);
    }

    private static int Size(CommunityView view) =>
        1
        + view.People.Count
        + view.Banned.Count
        + view.Channels.Sum(channel => 1 + channel.Inside.Count + (channel.Sight?.People.Count ?? 0));

    /// <summary>Another character, or another voice server.</summary>
    public void Clear()
    {
        communities.Clear();
        coming.Clear();
        (All, line, last, total, sure) = ([], null, 0, 0, true);
    }
}
