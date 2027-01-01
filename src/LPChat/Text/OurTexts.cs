// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Linq;
using System.Text.RegularExpressions;

namespace LPChat;

/// <summary>
/// What is said differently in a plugin that was built for our own server, see <see cref="OurServer"/>: nobody there
/// has a connection code, and whoever runs the server is LPChat.
/// </summary>
internal static partial class OurTexts
{
    [GeneratedRegex(@"\bwhoever runs (?:it|the (?:voice )?server|this (?:voice )?server)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhoeverRunsIt();

    /// <summary>A text that names whoever runs the server, for this plugin.</summary>
    public static string Named(string text) => OurServer.IsBuiltIn ? WhoeverRunsIt().Replace(text, "LPChat") : text;

    // LPChat can't promise anything for a server that somebody else runs
    private static readonly string[] elsewhere =
    [
        "This copy isn't connected to LPChat's own server. Whoever runs the server you use decides what happens to your information.",
        .. Texts
            .Terms.Skip(1)
            .Select(line =>
                line.Replace("our server", "the server")
                    .Replace("Our server", "The server")
                    .Replace(" We never record or store them.", "")
            ),
    ];

    /// <summary>See <see cref="Texts.Terms"/>.</summary>
    public static string[] Terms => OurServer.IsBuiltIn ? Texts.Terms : elsewhere;

    /// <summary>See <see cref="Texts.TermsEnd"/>.</summary>
    public static string TermsEnd =>
        OurServer.IsBuiltIn
            ? "LPChat can't control what people say, and other people can record what they hear. Use LPChat at your own risk: third-party tools are against the game's rules, and LPChat isn't connected to Square Enix."
            : Texts.TermsEnd;

    /// <summary>Instead of the sentence in <see cref="Texts.Explain"/>, or null if that one is right.</summary>
    public static string? Explain(string code) =>
        !OurServer.IsBuiltIn
            ? null
            : code switch
            {
                "bad-access-key" or "version-mismatch" =>
                    "This version doesn't fit our server any more. Get the newest one from where you always get the plugin.",
                "server-unreachable" => "Can't reach our server. It tries again by itself.",
                "server-not-secure" =>
                    "Our server's certificate isn't right, so nothing was sent. Look whether the date and time of this PC are right.",
                "wrong-address" => "Our server isn't ready yet. It tries again by itself.",
                _ => null,
            };

    /// <summary>Instead of the text in <see cref="Texts.Hold"/>, or null if that one is right.</summary>
    public static (string Title, string Text, string Button)? Hold(string code) =>
        !OurServer.IsBuiltIn
            ? null
            : code switch
            {
                "server-changed" => (
                    "This isn't the server you know",
                    "Either our server has a new key, or somebody else answers in its place. It got nothing from you, and your mic is off. "
                        + "Look for a new version in /xlplugins: it knows the right server. If there is none yet, wait for it.",
                    "Try again"
                ),
                "server-unchecked" => (
                    "This server stopped checking names",
                    "Our server only lets in people who confirmed their character. This one lets anybody use any name, so something is wrong with it. The connection is closed and your mic is off. Try again later.",
                    "Try again"
                ),
                _ => null,
            };
}
