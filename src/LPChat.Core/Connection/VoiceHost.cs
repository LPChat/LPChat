// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Net;
using System.Net.Sockets;

namespace LPChat.Core;

/// <summary>
/// Where voice goes if the server names another address for it than its own. Only an address on the internet counts, or
/// a server could make us send something to this PC or to whatever else is in the player's network. One at home may
/// name one at home.
/// </summary>
internal static class VoiceHost
{
    private enum Kind
    {
        Never,
        Internet,
        Home,
        Link, // only without a router in between
        Here,
    }

    /// <summary>The address in this text, or null if it is none, or not one that voice may go to.</summary>
    /// <param name="reached">Where the server itself was reached. Null: we don't know.</param>
    public static IPAddress? Read(string text, IPAddress? reached)
    {
        if (
            text.Length is 0 or > 45
            || text.AsSpan().ContainsAny("%[]/")
            || !IPAddress.TryParse(text, out var address)
            || (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != text) // like "127.1"
        )
            return null;
        var kind = KindOf(address);
        if (kind == Kind.Internet)
            return address;
        if (kind == Kind.Never || reached == null)
            return null;
        var its = KindOf(reached.IsIPv4MappedToIPv6 ? reached.MapToIPv4() : reached);
        return its == kind || its == Kind.Here ? address : null;
    }

    private static Kind KindOf(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (b.Length == 4)
            return (b[0], b[1]) switch
            {
                (127, _) => Kind.Here,
                (10, _) or (172, >= 16 and <= 31) or (192, 168) or (100, >= 64 and <= 127) => Kind.Home,
                (169, 254) => Kind.Link,
                (0 or >= 224, _) or (198, 18 or 19) => Kind.Never,
                (192, 0) when b[2] == 0 => Kind.Never,
                _ => Kind.Internet,
            };
        if (IPAddress.IsLoopback(address))
            return Kind.Here;
        if (address.IsIPv6UniqueLocal)
            return Kind.Home;
        if (address.IsIPv6LinkLocal)
            return Kind.Link;
        // two kinds have an address of version 4 in them, which could be any
        var hidesAnother = address.IsIPv6Teredo || (b[0], b[1]) == (0x20, 0x02);
        return (b[0] & 0xE0) == 0x20 && !hidesAnother ? Kind.Internet : Kind.Never;
    }
}
