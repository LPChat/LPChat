// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text;

namespace LPChat.Core;

/// <summary>
/// A text of several lines for a field that can't break a long line itself. So we put breaks in, and remember which
/// ones are ours, because nobody typed them.
/// </summary>
/// <param name="most">How many letters the player can type.</param>
/// <param name="breaks">How many breaks the player can type.</param>
/// <param name="wide">Measures a line in the letters of the field.</param>
public sealed class Folded(int most, int breaks, Func<string, float> wide)
{
    private readonly HashSet<int> ours = []; // where in Shown
    private (float Wide, float Letters) room = (float.MaxValue, 0);
    private bool due; // the width has changed since the lines were folded

    /// <summary>What was typed.</summary>
    public string Text { get; private set; } = "";

    /// <summary>The same with our breaks: this is what the field gets.</summary>
    public string Shown { get; private set; } = "";

    /// <summary>
    /// What a field can hold: it knows no letters beyond the first 65,536, and would turn them into something else.
    /// </summary>
    public static string Plain(string text) =>
        text.Any(char.IsSurrogate) ? string.Concat(text.Where(c => !char.IsSurrogate(c))) : text;

    /// <summary>Another text. Not while the player is in the field.</summary>
    public void Set(string text)
    {
        text = Plain(text);
        Text = text.Length > most ? text[..most] : text;
        Fold(0);
    }

    /// <summary>
    /// How wide a line can be now, and how big the letters are. `typing`: the player is in the field, which has a copy
    /// of Shown until they leave. So nothing moves before that, or before the next key.
    /// </summary>
    public void Fit(float width, float letters, bool typing)
    {
        if (room != (width, letters))
            (room, due) = ((width, letters), true);
        if (due && !typing)
            Fold(0);
    }

    /// <summary>
    /// The player has made `now` out of Shown. Gives where the cursor belongs in the new Shown. Cursor: where it is
    /// now, right behind what is new, or -1 if we don't know. `back`: with the key that takes away what stands before
    /// it. If the text gets too long, what is new is cut, never what was there.
    /// </summary>
    public int Edited(string now, int cursor, bool back)
    {
        // so many letters are the same at the beginning, and at the end
        var (start, end, least) = (0, 0, Math.Min(now.Length, Shown.Length));
        while (end < least && (cursor < 0 || end < now.Length - cursor) && now[^(end + 1)] == Shown[^(end + 1)])
            end++;
        while (start < least - end && now[start] == Shown[start])
            start++;
        var (came, gone) = (now.Length - end - start, Shown.Length - end - start);
        if (came == 0 && gone == 1 && ours.Contains(start))
        {
            // only a break of ours, which comes back at once: they meant the letter beside it
            var at = start - ours.Count(i => i < start) - (back ? 1 : 0);
            if (at >= 0 && at < Text.Length)
                Text = Text.Remove(at, 1);
            return Fold(Math.Max(0, at));
        }
        bool New(int i) => i >= start && i < start + came;
        bool Ours(int i) => ours.Contains(i < start ? i : i - came + gone);
        var (left, lines) = (most, breaks);
        for (var i = 0; i < now.Length; i++)
        {
            if (New(i) || Ours(i))
                continue;
            left--;
            if (now[i] == '\n')
                lines--;
        }
        var (text, spot) = (new StringBuilder(now.Length), -1);
        for (var i = 0; i < now.Length; i++)
        {
            if (i == cursor)
                spot = text.Length;
            var c = now[i];
            if (!New(i))
            {
                if (!Ours(i))
                    text.Append(c);
                continue;
            }
            if (c == '\n' && lines <= 0)
            {
                if (came == 1)
                    continue;
                c = ' '; // in a longer text that was pasted, so that its words don't run together
            }
            if (left <= 0 || c == '\uFFFD' || char.IsSurrogate(c) || (c != '\n' && char.IsControl(c)))
                continue;
            left--;
            if (c == '\n')
                lines--;
            text.Append(c);
        }
        Text = text.ToString();
        return Fold(spot < 0 ? Text.Length : spot);
    }

    /// <summary>What was typed between these two places of Shown: for whoever copies it.</summary>
    public string Between(int from, int to) =>
        string.Concat(Shown.Where((_, i) => i >= from && i < to && !ours.Contains(i)));

    /// <summary>Puts our breaks in. Gives where the letter with this number stands afterwards.</summary>
    private int Fold(int at)
    {
        due = false;
        ours.Clear();
        var (shown, before) = (new StringBuilder(Text), 0);
        for (var start = 0; start < Text.Length; start++) // over the break that was typed
        {
            var end = Text.IndexOf('\n', start) is >= 0 and var typed ? typed : Text.Length;
            for (var fits = Fits(Text[start..end]); start + fits < end; fits = Fits(Text[start..end]))
            {
                start += fits;
                if (start <= at)
                    before++;
                shown.Insert(start + ours.Count, '\n');
                ours.Add(start + ours.Count);
            }
            start = end;
        }
        Shown = shown.ToString();
        return at + before;
    }

    /// <summary>How many letters of this line fit, at least one. Spaces at its end need no room.</summary>
    private int Fits(string line)
    {
        bool In(int letters) => wide(line[..letters].TrimEnd(' ')) <= room.Wide;
        if (line == "" || In(line.Length))
            return line.Length;
        var fits = 0;
        for (var i = 1; i < line.Length; i++)
        {
            if (line[i - 1] != ' ' || line[i] == ' ')
                continue; // no word begins here
            if (!In(i))
                break;
            fits = i;
        }
        if (fits > 0)
            return fits;
        for (fits = 1; fits < line.Length - 1 && In(fits + 1); fits++) { } // a word that is longer than a line
        return fits;
    }
}
