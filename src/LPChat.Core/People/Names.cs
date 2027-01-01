// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>Checks and cleans what a server sends before it is on our screen.</summary>
public static partial class Names
{
    /// <summary>First Last@World, as the game allows them.</summary>
    [GeneratedRegex(@"^(?=[^@]{5,21}@)[A-Z][A-Za-z'-]{1,14} [A-Z][A-Za-z'-]{1,14}@[A-Z][A-Za-z]{2,19}\z")]
    private static partial Regex CharacterRule();

    [GeneratedRegex(@"^[a-z-]{1,40}\z")]
    private static partial Regex CodeRule();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex TokenRule();

    public static bool IsCharacter(string? name) => name != null && CharacterRule().IsMatch(name);

    /// <summary>A character's name, or a question mark for something no character can be called.</summary>
    public static string Character(string? name) => IsCharacter(name) ? name! : "?";

    /// <summary>
    /// Codes for what only the plugin itself finds out, about the server or about this PC. From a server they count as
    /// "error".
    /// </summary>
    private static readonly HashSet<string> ownCodes =
    [
        "server-changed",
        "server-unproven",
        "server-unchecked",
        ServerConnection.Misbehaves,
        "server-not-secure",
        "https-required",
        "bad-server-url",
        "different-server",
        "bad-connection-code",
        "consent-required",
        "offline",
        "cant-protect",
        "verify-unknown-page",
        "announcer-stopped",
        "announcer-deafened",
        "music-taken-over",
        "music-stopped",
        "music-source-closed",
        "music-source-is-game",
        "music-capture-failed",
        "too-long-ago",
        "moved-too-often",
        "microphone-failed",
        "microphone-stopped",
        "input-device-missing",
        "output-device-missing",
        "output-device-default",
        "output-device-failed",
    ];

    /// <summary>Why the server refused, as one of its codes.</summary>
    public static string Code(string? code) =>
        code != null && CodeRule().IsMatch(code) && !ownCodes.Contains(code) ? code : "error";

    /// <summary>
    /// An area as a hash, for one venue or group: two people there can compare theirs. It is only sent by whoever
    /// announces or plays music, and only for as long.
    /// </summary>
    public static string Place(string communityId, string room) =>
        Convert
            .ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"xvp-place\n{communityId}\n{room}")))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    [GeneratedRegex(@"^[A-Za-z0-9_-]{43}\z")]
    private static partial Regex PlaceRule();

    /// <summary>Null for anything else.</summary>
    public static string? PlaceOf(string? text) => text != null && PlaceRule().IsMatch(text) ? text : null;

    /// <summary>The text if it has the form of an id or of a code to give away, or "".</summary>
    public static string Token(string? text) => text != null && TokenRule().IsMatch(text) ? text : "";

    // invisible characters outside of the categories that are left out below
    private static readonly HashSet<int> unseen =
    [
        0x34F,
        0x115F,
        0x1160,
        0x17B4,
        0x17B5,
        0x2800,
        0x3164,
        0xFFA0,
        0xFFFD,
        .. Enumerable.Range(0x180B, 5),
        .. Enumerable.Range(0xFE00, 16),
        .. Enumerable.Range(0xE0100, 240),
    ];

    /// <summary>
    /// The name of a venue, group or channel, or a sentence of whoever runs the server, without characters that are
    /// invisible or turn text around, with at most two marks on a letter, and never longer than fits.
    /// </summary>
    public static string Shown(string? text, int most = 60)
    {
        var shown = new StringBuilder();
        var marks = 0;
        // reads only this far, because characters that are left out don't count below
        foreach (var rune in text.AsSpan(0, Math.Min(text?.Length ?? 0, 20 * most)).EnumerateRunes())
        {
            if (shown.Length >= most)
                break;
            var kind = Rune.GetUnicodeCategory(rune);
            var space = Rune.IsWhiteSpace(rune);
            if (
                !space
                && (
                    unseen.Contains(rune.Value)
                    || kind
                        is UnicodeCategory.Control
                            or UnicodeCategory.Format
                            or UnicodeCategory.PrivateUse
                            or UnicodeCategory.OtherNotAssigned
                            or UnicodeCategory.Surrogate
                )
            )
                continue;
            marks = kind
                is UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.EnclosingMark
                    or UnicodeCategory.SpacingCombiningMark
                ? marks + 1
                : 0;
            if (
                marks > 2
                || (shown.Length > 0 && ((space && shown[^1] == ' ') || (rune.Value == '#' && shown[^1] == '#')))
            )
                continue; // two # end a label for the window library
            shown.Append(space ? " " : rune.ToString());
        }
        return shown.ToString().Trim();
    }

    /// <summary>The same for a text of several lines, with at most one empty line between two.</summary>
    public static string Lines(string? text, int most, int lines = 11)
    {
        var all = (text ?? "")[..Math.Min(text?.Length ?? 0, 20 * most)]
            .ReplaceLineEndings("\n")
            .Split('\n')
            .Select(l => Shown(l, most))
            .ToList();
        for (var i = all.Count - 1; i > 0; i--)
            if (all[i] == "" && all[i - 1] == "")
                all.RemoveAt(i);
        var joined = string.Join(
                '\n',
                all.Count > lines
                    ? [.. all.Take(lines - 1), string.Join(' ', all.Skip(lines - 1).Where(l => l != ""))]
                    : all
            )
            .Trim();
        return joined.Length <= most
            ? joined
            : joined[..(char.IsHighSurrogate(joined[most - 1]) ? most - 1 : most)].TrimEnd();
    }

    private static readonly System.Buffers.SearchValues<char> quotes = System.Buffers.SearchValues.Create(
        "\"\u00AB\u00BB\u201C\u201D\u201E\u201F\u2033\u2036\u275D\u275E\u276E\u276F\u2E42\u300C\u300D\u300E\u300F\u301D\u301E\u301F\uFF02"
    );

    /// <summary>
    /// A sentence of whoever runs the server. It is shown between quotation marks, so its own become apostrophes.
    /// </summary>
    public static string Said(string? text) =>
        string.Concat(Shown(text, 200).Select(c => quotes.Contains(c) ? '\'' : c));
}
