// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// The two addresses that one server can have. The second one is for when nobody answers at the first. It is still the
/// same server: whoever answers there has to show the same key, and everything we keep about it stays under its first
/// address. There is one second address at most, and only the server at the first one can name it.
/// </summary>
internal sealed class Ways(VoiceSettings settings)
{
    private const int Longest = 200;
    private readonly Lock sync = new();
    private string elsewhere = ""; // the server that is called at its second address for now, by its first one
    private bool isLost; // nothing of ours is connected to it, so it may be at either address by now
    private int asked; // how often we have looked for it since we were connected

    /// <summary>Where this server is called now.</summary>
    public Uri Now(Uri server)
    {
        lock (sync)
            return elsewhere == AccountClient.Address(server) && Second(server) is { } second ? second : server;
    }

    /// <summary>
    /// Where to look for this server. Once it was lost that is at both addresses at the same time, so whichever of them
    /// is off costs no time.
    /// </summary>
    public Uri[] Where(Uri server)
    {
        lock (sync)
        {
            asked++;
            var now = Now(server);
            return isLost && Second(server) is { } second ? [now, Same(now, server) ? second : server] : [now];
        }
    }

    /// <summary>
    /// With two addresses nobody waits long for one of them at first. After some tries whoever has a slow line gets as
    /// much time as with one address.
    /// </summary>
    public bool IsBrief(Uri server)
    {
        lock (sync)
            return asked <= 6 && Second(server) != null;
    }

    /// <summary>It has answered there.</summary>
    public void Found(Uri server, Uri at)
    {
        lock (sync)
            elsewhere = Same(at, server) ? "" : AccountClient.Address(server);
    }

    /// <summary>
    /// Nothing of ours is connected any more, or nobody has answered. True if the next try goes to an address that the
    /// last one didn't ask.
    /// </summary>
    public bool Gone(Uri server)
    {
        lock (sync)
            return !isLost && (isLost = Second(server) != null);
    }

    /// <summary>It may be at either address, see <see cref="Gone"/>.</summary>
    public bool IsLost
    {
        get
        {
            lock (sync)
                return isLost;
        }
    }

    /// <summary>We are connected there, so everything else goes there as well.</summary>
    public void Stay(Uri server, Uri at)
    {
        lock (sync)
        {
            Found(server, at);
            (isLost, asked) = (false, 0);
        }
    }

    /// <summary>The next one to be called is the first address again.</summary>
    public void StartOver()
    {
        lock (sync)
            (elsewhere, isLost, asked) = ("", false, 0);
    }

    /// <summary>
    /// Keeps the second address that a server names when we have signed in, or forgets it if it names none. What is
    /// said about it at the second address changes nothing. True if there is something to save.
    /// </summary>
    /// <param name="key">The key that the server has just proved.</param>
    public bool Learn(Uri server, Uri at, string key, JsonElement answer)
    {
        if (!Same(at, server))
            return false;
        var address = AccountClient.Address(server);
        var named =
            answer.TryGetProperty("spare", out var spare)
            && ServerConnection.Str(spare, "url") is { } url
            && Read(server, url) != null
            && Keys.Signed(key, $"xvp-spare-1\n{address}\n{url}", ServerConnection.Str(spare, "sign"))
                ? url
                : "";
        lock (settings.Gate)
        {
            if (
                settings.Servers.GetValueOrDefault(address) is not { } known
                || known.Print != Keys.Print(key)
                || known.Spare == named
            )
                return false;
            settings.Servers = new(settings.Servers)
            {
                [address] = new()
                {
                    Print = known.Print,
                    Checks = known.Checks,
                    Spare = named,
                },
            };
            return true;
        }
    }

    private Uri? Second(Uri server) =>
        Read(server, settings.Servers.GetValueOrDefault(AccountClient.Address(server))?.Spare);

    /// <summary>
    /// A second address as it is named or kept, or null if it can't be one. It is an https address with a name, unless
    /// the first one is without https or without a name itself, as at home. There is nothing behind the name but a
    /// port.
    /// </summary>
    internal static Uri? Read(Uri first, string? url)
    {
        if (
            url is not { Length: > 0 and <= Longest }
            || !Uri.TryCreate(url, UriKind.Absolute, out var second)
            || (second.Scheme != "https" && (second.Scheme != "http" || first.Scheme != "http"))
            || (IsNamed(first) && !IsNamed(second))
        )
            return null;
        try
        {
            ServerPolicy.Validate(url);
        }
        catch (VoiceException)
        {
            return null;
        }
        return AccountClient.Address(second) == url && !Same(second, first) ? second : null;
    }

    /// <summary>It has a name, and not one that only this PC or this network knows.</summary>
    private static bool IsNamed(Uri server) =>
        server.HostNameType == UriHostNameType.Dns && !server.IsLoopback && server.IdnHost.Contains('.');

    private static bool Same(Uri one, Uri other) => AccountClient.Address(one) == AccountClient.Address(other);
}
