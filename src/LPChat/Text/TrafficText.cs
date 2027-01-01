// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What the player has to know when the server is short of traffic: why there is no voice, or less of it, and until
/// when.
/// </summary>
internal static class TrafficText
{
    /// <summary>
    /// "" while all is normal. Of several places the one with the least traffic counts. Now: local time.
    /// </summary>
    public static string Of(VoiceStatus status, DateTime now)
    {
        var traffic = new[] { status.Nearby, status.Channel, status.Party, status.Call }
            .Where(r => r.State == VoiceState.Connected)
            .Select(r => r.Traffic)
            .OrderByDescending(x => x.Level)
            .ThenByDescending(x => x.Until)
            .FirstOrDefault()
            ?? TrafficStatus.Normal;
        if (traffic.Level == TrafficLevel.Normal)
            return "";
        var period = traffic.Until > now.AddDays(1) ? "this month" : "today";
        var at =
            traffic.Until is not { } until ? ""
            : until < now.AddDays(1) ? $"at {HistoryBox.Time(until)}"
            : $"on {HistoryBox.Day(until)} at {HistoryBox.Time(until)}";
        if (traffic.Off)
            return $"This server has used up its traffic for {period}. Voice is back {(at == "" ? "later, by itself" : at)}. Your mic stays off until you turn it on again. Everything else goes on.";
        return $"This server has little traffic left for {period}. {(at == "" ? "For now" : $"That ends {at}. Until then")} voices and music have less quality{(traffic.Level == TrafficLevel.Fewer ? ", and you hear four people at a time" : "")}.";
    }
}
