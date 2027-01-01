// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// What a voice server can do, by number. It says its own number when it lets us in, see <see
/// cref="VoiceController.Features"/>, and can do everything up to that. What it can't do isn't offered.
/// </summary>
public static class ServerFeatures
{
    /// <summary>Staff can mute somebody for a while.</summary>
    public const int TimedMute = 1;

    /// <summary>Somebody can have every role at once.</summary>
    public const int SeveralRoles = 1;

    /// <summary>A venue can be for VIPs only, and a DJ isn't staff.</summary>
    public const int VipNights = 1;

    /// <summary>An announcement can be for one channel, and not only for the whole venue.</summary>
    public const int AnnounceToChannel = 1;

    /// <summary>DJs can save the booth, too, and not only the owner.</summary>
    public const int BoothByDj = 1;

    /// <summary>Every 3 dollars of a tip count.</summary>
    public const int TipsByAmount = 1;

    /// <summary>The name of a venue or group can have a second color and a glow, and not only one color.</summary>
    public const int NameLooks = 2;

    /// <summary>A name and a custom ID can have any color, and not only those of <see cref="LightColors"/>.</summary>
    public const int AnyColor = 3;

    /// <summary>A group can have tags, as a venue has.</summary>
    public const int GroupTags = 3;

    /// <summary>Who can see a channel is chosen by roles and people, and not only whether it is hidden.</summary>
    public const int ChannelSight = 4;

    /// <summary>Interests and a short bio on the card of a player.</summary>
    public const int AboutPlayers = 4;

    /// <summary>Whoever is deafened, by themselves or by staff, still gets the music of a channel.</summary>
    public const int MusicForDeaf = 4;

    /// <summary>Somebody can be invited to a venue or group by right-clicking them, see <see cref="Core.Invites"/>.</summary>
    public const int Invites = 5;
}
