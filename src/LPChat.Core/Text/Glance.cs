// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// For buttons that can come up at any moment, right under the mouse. A click in the first half second was meant for
/// something else, so it doesn't count.
/// </summary>
public sealed class Glance
{
    private const int LongEnoughMs = 500;
    private object? about;
    private long since;

    /// <summary>
    /// Call in every frame, with what the buttons are about, or null while they aren't there. True once that has been
    /// the same for long enough.
    /// </summary>
    public bool Seen(object? now)
    {
        if (!Equals(now, about))
            (about, since) = (now, Environment.TickCount64);
        return now != null && Environment.TickCount64 - since >= LongEnoughMs;
    }
}
