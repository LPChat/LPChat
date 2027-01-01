// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Globalization;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// A mute by staff that ends by itself: for how long it can be, and how much of it is left. It is never over here
/// because our time says so: at 0:00 we wait until the voice server says it.
/// </summary>
internal static class TimedMute
{
    /// <summary>The lengths to choose from, in minutes. Any other is typed.</summary>
    public static readonly int[] Lengths = [1, 5, 10, 15, 30];

    public const int Longest = 24 * 60;

    /// <summary>A mute can end by itself, and not only when staff take it back.</summary>
    public static bool Offered(VoiceController voice) => voice.Features >= ServerFeatures.TimedMute;

    /// <summary>"4:32", or "" if the mute has no end or nobody can say how late it is there.</summary>
    public static string Left(VoiceController voice, long until) =>
        Seconds(voice, until) is { } left ? Calls.Time(left) : "";

    /// <summary>The same for where there is no room for hours, minutes and seconds: "24 h".</summary>
    public static string InHours(VoiceController voice, long until) =>
        Seconds(voice, until) is >= 3600 and var left ? $"{Math.Round(left / 3600.0)} h" : Left(voice, until);

    /// <summary>
    /// To the nearest one: what we know of that clock is behind by as long as its answer took, and five minutes don't
    /// begin with 5:01.
    /// </summary>
    private static int? Seconds(VoiceController voice, long until) =>
        until > 0 && voice.Until(until) is { } left ? (int)Math.Round(left.TotalSeconds) : null;

    /// <summary>The minutes that were typed, or 0 if a mute can't be that long.</summary>
    public static int Typed(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
        && minutes <= Longest
            ? minutes
            : 0;

    /// <summary>"10 minutes", or "2 hours" where that is all of it.</summary>
    public static string Words(int minutes) => minutes % 60 != 0 ? Many(minutes, "minute") : Many(minutes / 60, "hour");

    /// <summary>" for 10 minutes", at the end of a sentence. "" for a mute without an end.</summary>
    public static string For(int minutes) => minutes == 0 ? "" : $" for {Words(minutes)}";

    private static string Many(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
