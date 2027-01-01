// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text;

namespace LPChat.Core;

/// <summary>
/// A language somebody can say they speak. Others: its own name and what else people call it, to find it by.
/// </summary>
public sealed record Language(string Id, string Name, string Others);

/// <summary>The languages there are to choose from. Only their ids are sent.</summary>
public static class Languages
{
    public const int Most = 5;
    public static readonly IReadOnlyList<Language> All = Load();
    private static readonly Dictionary<string, Language> byId = All.ToDictionary(l => l.Id);

    private static readonly (Language Is, string Name, string[] Words, string Others)[] searchable =
    [
        .. All.Select(l => (l, Plain(l.Name), Plain(l.Name).Split(' ', '('), Plain(l.Others))),
    ];

    public static Language? Find(string? id) => id != null && byId.TryGetValue(id, out var l) ? l : null;

    /// <summary>
    /// What somebody may mean who types this, the best guess first: the name begins with it, then a word of the name
    /// does, then another name, then it is somewhere in them. Without: what is picked already.
    /// </summary>
    public static IReadOnlyList<Language> Search(string text, IReadOnlyCollection<Language> without)
    {
        var typed = Plain(text).Trim();
        if (typed == "")
            return [];
        bool Begins(string word) => word.StartsWith(typed, StringComparison.Ordinal);

        int Rank(string name, string[] words, string others) =>
            Begins(name) ? 0
            : words.Any(Begins) ? 1
            : Begins(others) || others.Contains(" " + typed, StringComparison.Ordinal) ? 2
            : name.Contains(typed, StringComparison.Ordinal) || others.Contains(typed, StringComparison.Ordinal) ? 3
            : 4;

        return
        [
            .. searchable
                .Where(l => !without.Contains(l.Is))
                .Select(l => (l.Is, l.Name, Rank: Rank(l.Name, l.Words, l.Others)))
                .Where(l => l.Rank < 4)
                .OrderBy(l => l.Rank)
                .ThenBy(l => l.Name, StringComparer.Ordinal)
                .Select(l => l.Is),
        ];
    }

    /// <summary>Without accents, apostrophes and capitals: "espanol" is Español, "olelo" is ʻŌlelo.</summary>
    private static string Plain(string text)
    {
        var result = new StringBuilder();
        // Normalize throws for half of a surrogate pair, and no name has one
        foreach (
            var c in new string([.. text.Where(c => !char.IsSurrogate(c) && c < '\uFFFE')]).Normalize(
                NormalizationForm.FormD
            )
        )
            if (c is not (>= '\u0300' and <= '\u036F' or '\'' or '\u2019' or '\u02BB'))
                result.Append(
                    char.ToLowerInvariant(c) switch
                    {
                        'ø' => 'o',
                        'ə' => 'e',
                        'ʋ' => 'v',
                        var low => low,
                    }
                );
        return result.ToString();
    }

    private static Language[] Load()
    {
        using var file = new StreamReader(typeof(Languages).Assembly.GetManifestResourceStream("Languages.txt")!);
        return
        [
            .. file.ReadToEnd()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split('|'))
                .Select(p => new Language(p[0], p[1], p[2])),
        ];
    }
}
