// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

public sealed partial record Profile
{
    /// <summary>A color as somebody types it: #RRGGBB or #RGB, with or without the #. Null if it isn't one.</summary>
    public static int? Hex(string text)
    {
        var digits = text.Trim();
        if (digits.StartsWith('#'))
            digits = digits[1..];
        if (digits.Length == 3)
            digits = $"{digits[0]}{digits[0]}{digits[1]}{digits[1]}{digits[2]}{digits[2]}";
        return digits.Length == 6 && digits.All(char.IsAsciiHexDigit) ? Convert.ToInt32(digits, 16) : null;
    }

    public static string Hex(int color) => $"#{color:X6}";
}

/// <summary>
/// Changing our own card. What the player chooses shows at once. The server hears of it once for many changes in a row:
/// when they are done, when the card closes, or a moment after the last one. If it says no or can't be reached, the
/// card shows again what the server has.
/// </summary>
public sealed partial class Profiles
{
    internal int RestMs = 1500;
    private Profile? draft; // what the server hasn't agreed to yet
    private long changedAt;

    // waits: for the last change to be a moment ago. due: it needn't wait any longer
    private bool waits;
    private bool due;
    private bool sending;

    /// <summary>
    /// What the card shows: with everything that is chosen, also while the server doesn't know of it yet.
    /// </summary>
    public Profile Shown
    {
        get
        {
            lock (sync)
                // what isn't changed here is as the server has it, also if it told us after the first change
                return draft == null
                    ? own
                    : draft with
                    {
                        Look = own.Look,
                        Banner = own.Banner,
                        OwnId = own.OwnId,
                        IdFree = own.IdFree,
                        TextsOff = own.TextsOff,
                    };
        }
    }

    /// <summary>
    /// The server has told us what is on our card. Before that it can't be changed, or what is there would be lost.
    /// </summary>
    public bool Known
    {
        get
        {
            lock (sync)
                return !ReferenceEquals(own, Profile.Empty);
        }
    }

    /// <summary>Something chosen isn't with the server yet, so the line has to stay open. Under the lock.</summary>
    internal bool Unsaved => draft != null;

    /// <summary>Called when it wasn't saved, with the code of why.</summary>
    public Action<string>? NotSaved { get; set; }

    /// <summary>
    /// The same if it is only about what the player wrote: their bio, their interests, or both. The rest is saved.
    /// </summary>
    public Action<string, bool, bool>? TextsRefused { get; set; }

    // the codes that are about those
    private static readonly HashSet<string> aboutTexts =
    [
        "refused-word",
        "no-links",
        "bad-bio",
        "bad-tag",
        "texts-off",
        "texts-stopped",
    ];

    public void Paint(int color) => Change(p => p with { Color = color & 0xFFFFFF });

    /// <summary>One language more, if there is room for it.</summary>
    public void Speak(Language l) =>
        Change(p =>
            p.Languages.Count >= LPChat.Core.Languages.Most || p.Languages.Contains(l)
                ? p
                : p with
                {
                    Languages = [.. p.Languages, l],
                }
        );

    public void Unspeak(Language l) => Change(p => p with { Languages = [.. p.Languages.Where(x => x != l)] });

    /// <summary>One interest more, if there is room for it.</summary>
    public void Like(string interest) =>
        Change(p => p with { Interests = LPChat.Core.Interests.With(p.Interests, interest) });

    public void Unlike(string interest) =>
        Change(p => p with { Interests = [.. p.Interests.Where(x => x != interest)] });

    /// <summary>The bio, as it was typed. "" takes it away.</summary>
    public void Write(string bio) => Change(p => p with { Bio = Names.Shown(bio, Profile.LongestBio) });

    /// <summary>The mouse still holds what changes it, so the last change isn't over.</summary>
    public void Hold()
    {
        lock (sync)
            changedAt = Environment.TickCount64;
    }

    /// <summary>The player is done: now, and not in a moment.</summary>
    public void Done()
    {
        lock (sync)
        {
            due = true;
            Send();
        }
    }

    private static bool Same(Profile a, Profile b) =>
        (a.Color, a.Bio) == (b.Color, b.Bio)
        && a.Languages.SequenceEqual(b.Languages)
        && a.Interests.SequenceEqual(b.Interests);

    private void Change(Func<Profile, Profile> to)
    {
        lock (sync)
        {
            if (!Known)
                return;
            var next = to(draft ?? own);
            if (Same(next, draft ?? own))
                return;
            (draft, changedAt) = (next, Environment.TickCount64);
            if (waits)
                return;
            waits = true;
        }
        _ = Rest();
    }

    private async Task Rest()
    {
        while (true)
        {
            int left;
            lock (sync)
            {
                left = (int)Math.Clamp(changedAt + RestMs - Environment.TickCount64, 0, RestMs);
                if (draft == null || left == 0)
                {
                    (waits, due) = (false, true);
                    Send();
                    return;
                }
            }
            await Task.Delay(left).ConfigureAwait(false);
        }
    }

    /// <summary>One at a time: what is chosen while the server answers goes after it. Under the lock.</summary>
    private void Send()
    {
        if (!due || sending)
            return;
        due = false;
        if (draft is not { } next)
            return;
        if (Same(next, own))
        {
            draft = null; // changed back to what it was
            return;
        }
        sending = true;
        var knows = line.Active?.Features >= ServerFeatures.AboutPlayers;
        _ = Answered(next, Save(next.Color, next.Languages, knows ? next.Interests : null, knows ? next.Bio : null));
    }

    private async Task Answered(Profile sent, Task<string?> asked)
    {
        var error = await asked.ConfigureAwait(false);
        var (bio, interests) = (false, false);
        lock (sync)
        {
            sending = false;
            if (error != null && aboutTexts.Contains(error) && draft is { } next)
            {
                (bio, interests) = (sent.Bio != own.Bio, !sent.Interests.SequenceEqual(own.Interests));
                // without what was refused, but with what was chosen meanwhile
                draft = next with
                {
                    Bio = next.Bio == sent.Bio ? own.Bio : next.Bio,
                    Interests = next.Interests.SequenceEqual(sent.Interests) ? own.Interests : next.Interests,
                };
                due = true;
            }
            if (bio || interests ? Same(draft!, own) : error != null || (draft != null && Same(draft, sent)))
                draft = null;
            Send();
        }
        if (bio || interests)
            TextsRefused?.Invoke(error!, bio, interests);
        else if (error != null)
            NotSaved?.Invoke(error);
    }
}
