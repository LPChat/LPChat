// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>
/// Paths in a text that is going to be shown or kept. The folders of a PC have the name of the person in them who uses
/// it.
/// </summary>
public static partial class Folders
{
    // A drive or another PC, and all folders behind it. What comes after the last one is the file. An apostrophe can be
    // part of a name, but not before a space or at the end, where it closes the path. The two slashes of a web address
    // stand behind a colon.
    [GeneratedRegex(
        @"(?:(?<!\w)[A-Za-z]:|(?<![\w:])[\\/]{2}[^\\/\s""<>|:*?]+)[\\/]+(?:(?:(?!'(?:\W|\z))[^\\/\r\n""<>|:*?])+[\\/]+)*",
        RegexOptions.CultureInvariant,
        200
    )]
    private static partial Regex Before();

    /// <summary>Of every path only the name of the file is left.</summary>
    public static string Hide(string text)
    {
        try
        {
            return Before().Replace(text, "");
        }
        catch (RegexMatchTimeoutException)
        {
            return "(a line that took too long to look through)";
        }
    }

    /// <summary>
    /// Where a file is, for the player who has to find it. In place of their own folder stands what Windows calls it,
    /// which works in the Explorer as well.
    /// </summary>
    public static string Short(string path)
    {
        foreach (
            var (folder, name) in new[]
            {
                (Environment.SpecialFolder.ApplicationData, "%AppData%"),
                (Environment.SpecialFolder.LocalApplicationData, "%LocalAppData%"),
                (Environment.SpecialFolder.UserProfile, "%UserProfile%"),
            }
        )
            if (
                Environment.GetFolderPath(folder) is { Length: > 0 } whole
                && path.StartsWith(whole + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            )
                return name + path[whole.Length..];
        return path;
    }
}
