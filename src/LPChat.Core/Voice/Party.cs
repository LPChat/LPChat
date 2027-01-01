// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Security.Cryptography;
using System.Text;

namespace LPChat.Core;

/// <summary>
/// The other people in the party. Matched ones came with the duty finder and are only included when the player asks.
/// </summary>
public sealed record PartyView(IReadOnlyList<string> Own, IReadOnlyList<string> Matched)
{
    /// <summary>Names go to the server as hashes, which is enough to match two lists.</summary>
    public static string Hash(string name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("xvp-party:" + name)))[..32];

    /// <summary>The same for people standing around, different in every place.</summary>
    public static string NearHash(string room, string name) =>
        Convert
            .ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"xvp-near:{room}|{name}")))
            .Replace('+', '-')
            .Replace('/', '_')[..22];
}

/// <summary>
/// Turns the raw member list into a PartyView. The list goes blank or stale around loading screens, so it is held still
/// until the zone has settled; otherwise every change is passed on at once. Another character begins without a party.
/// </summary>
/// <param name="voice">
/// Keeps whom we go into a duty with, and is asked for them if this is started in the middle of one. Without it nobody
/// there is one of ours then.
/// </param>
public sealed class PartyTracker(Func<long>? clock = null, VoiceController? voice = null)
{
    private const int SettleMs = 3000;
    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private HashSet<string> own = [];
    private long landedAt = -SettleMs;
    private bool wasLoading;
    private PartyView? view;
    private string lastCharacter = "";
    private bool sawOwn; // we were here before the duty, so `own` is right
    private bool kept;
    private long? outsideSince;
    private long seenAt = -SettleMs; // this character, for the first time

    /// <summary>
    /// The last <see cref="Update"/> has really read who is with us here. Not behind a loading screen, not while the
    /// list may still be on its way, and not while nobody can say who came with us, because this was started in the
    /// middle of a duty and the friend list is still empty.
    /// </summary>
    public bool Sure { get; private set; }

    public PartyView? Update(IReadOnlyCollection<string> others, bool inDuty, bool loading, string character = "")
    {
        if (character != lastCharacter)
            (lastCharacter, own, view, sawOwn, kept, outsideSince, seenAt) = (
                character,
                [],
                null,
                false,
                false,
                null,
                clock()
            );
        Sure = false;
        if (inDuty && sawOwn && !kept)
        {
            kept = true;
            voice?.KeepOwn(character, own);
        }
        if (wasLoading && !loading)
            landedAt = clock();
        wasLoading = loading;
        if (loading)
            return view;
        // Just landed outside a duty: the old duty party may still be listed, so nobody new counts as "own" yet, but
        // friends are among themselves again. Just landed in a duty: an empty list has not arrived yet.
        if (clock() - landedAt < SettleMs && (!inDuty || others.Count == 0))
            return !inDuty && view is { Own.Count: > 0, Matched.Count: > 0 } ? view = view with { Matched = [] } : view;
        if (!inDuty)
        {
            own = [.. others];
            outsideSince ??= clock();
            // Right after a login the game may say for a moment that we are in no duty and in no party.
            if (sawOwn || others.Count > 0 || clock() - outsideSince >= SettleMs)
            {
                (sawOwn, kept) = (true, false);
                voice?.KeepOwn(character, null);
            }
        }
        else if (!sawOwn && voice != null)
            // The friend list may be empty for a moment. Whoever was one of ours stays it until the duty is over.
            own.UnionWith(voice.CameWithUs(character, others));
        Sure =
            others.Count == 0
                ? clock() - Math.Max(landedAt, seenAt) >= SettleMs
                : !inDuty || sawOwn || own.Count > 0 || voice?.KnowsWhoCame(character) != false;
        PartyView? next =
            others.Count == 0
                ? null
                : new(
                    [.. others.Where(own.Contains).Order(StringComparer.Ordinal)],
                    [.. others.Where(o => !own.Contains(o)).Order(StringComparer.Ordinal)]
                );
        if (
            next != null
            && view != null
            && next.Own.SequenceEqual(view.Own)
            && next.Matched.SequenceEqual(view.Matched)
        )
            return view;
        return view = next;
    }
}
