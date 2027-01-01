// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Net;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>Takes addresses out of a text that is going to be shown or kept.</summary>
public static partial class Addresses
{
    private const string Instead = "(address)";

    // Everything that could be one. IPAddress says whether it is: a time of day has colons as well, and a version dots.
    [GeneratedRegex(
        @"(?<![\w:.])\[?(?:[0-9A-Fa-f]{0,4}:[0-9A-Fa-f:]*:[0-9A-Fa-f:.]*|\d{1,3}(?:\.\d{1,3}){3})(?:%\w+)?\]?(?![\w.])",
        RegexOptions.CultureInvariant,
        200
    )]
    private static partial Regex Numbers();

    /// <summary>Servers: addresses in the settings, whose names are taken out as well.</summary>
    public static string Hide(string text, params string[] servers)
    {
        try
        {
            foreach (var server in servers)
                if (Uri.TryCreate(server, UriKind.Absolute, out var u))
                    foreach (var name in (ReadOnlySpan<string>)[u.Host, u.IdnHost])
                        if (name.Length > 3)
                            text = text.Replace(name, Instead, StringComparison.OrdinalIgnoreCase);
            return Numbers().Replace(text, m => IPAddress.TryParse(m.Value.Trim('[', ']'), out _) ? Instead : m.Value);
        }
        catch (RegexMatchTimeoutException)
        {
            return "(a line that took too long to look through)";
        }
    }
}
