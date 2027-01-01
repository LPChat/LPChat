// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// How much voice the server still sends. Careful: voices and music have less quality. Fewer: the same, and nobody
/// hears more than a few people at a time. Off: no voice at all, but everything beside it goes on.
/// </summary>
public enum TrafficLevel
{
    Normal,
    Careful,
    Fewer,
    Off,
}

/// <summary>
/// What the server said last about its traffic, for one place. Until: when that is over, by the clock of this PC. Null
/// if it gave no time, or none that can be true.
/// </summary>
public sealed record TrafficStatus(TrafficLevel Level, DateTime? Until)
{
    public static readonly TrafficStatus Normal = new(TrafficLevel.Normal, null);

    /// <summary>The server's answer to a request for voice while there is none.</summary>
    internal const string UsedUp = "traffic-used-up";
    private static readonly TimeSpan longest = TimeSpan.FromDays(32); // a month, and some more for clocks that differ

    public bool Off => Level == TrafficLevel.Off;

    /// <summary>Our own voice and music take half as much then.</summary>
    public bool Thrifty => Level is TrafficLevel.Careful or TrafficLevel.Fewer;

    /// <summary>Null for a level that this version doesn't know. Nothing changes then.</summary>
    internal static TrafficStatus? Read(JsonElement data) =>
        ServerConnection.Str(data, "level") switch
        {
            "normal" => Normal,
            "careful" => new(TrafficLevel.Careful, End(data)),
            "fewer" => new(TrafficLevel.Fewer, End(data)),
            "off" => new(TrafficLevel.Off, End(data)),
            _ => null,
        };

    /// <summary>The time that the server gave, in milliseconds since 1970.</summary>
    internal static DateTime? End(JsonElement data)
    {
        if (
            !data.TryGetProperty("until", out var until)
            || until.ValueKind != JsonValueKind.Number
            || !until.TryGetInt64(out var ms)
        )
            return null;
        var now = DateTimeOffset.UtcNow;
        return ms > (now - longest).ToUnixTimeMilliseconds() && ms < (now + longest).ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime
            : null;
    }
}
