// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// Known: the server has told us. Until: null for whoever isn't a supporter. Code: what goes into the message of a tip.
/// Claims: this server takes tips, and otherwise there is nothing to do here.
/// </summary>
public sealed record SupporterStatus(bool Known, DateTimeOffset? Until, string Code, bool Claims)
{
    public static readonly SupporterStatus Unknown = new(false, null, "", false);

    /// <summary>What only supporters can change is there.</summary>
    public bool Perks => Until > DateTimeOffset.UtcNow;
}

/// <summary>Whether we are a supporter, and the transaction number of a tip that came without our code.</summary>
public sealed class Supporter : LineUser
{
    public const int LongestTransaction = 40;
    private readonly RoomSlot line;
    private SupporterStatus status = SupporterStatus.Unknown;

    internal Supporter(VoiceController owner, Lock sync, VoiceSettings settings, RoomSlot line)
        : base(owner, sync, settings) => this.line = line;

    public SupporterStatus Status
    {
        get
        {
            lock (sync)
                return status;
        }
    }

    /// <summary>The number from the receipt. The task gives the error code, or null when the perks are on.</summary>
    public Task<string?> Claim(string transaction)
    {
        lock (sync)
            return Ask(line.Active, "perks-claim", new { transaction = transaction.Trim() }, (_, _) => { });
    }

    /// <summary>What the server says: when the line opens, and whenever something about it is different.</summary>
    internal void Told(string what, JsonElement data)
    {
        if (what != "perks")
            return;
        var had = status.Perks;
        status = new(true, TimeOf(data, "until"), Names.Shown(Str(data, "code"), 20), Yes(data, "claims"));
        if (status.Perks != had)
            owner.Profiles.Refresh(); // what only supporters have is on our card, or isn't any more
    }

    internal void Reset() => status = SupporterStatus.Unknown;
}
