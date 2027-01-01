// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text;

namespace LPChat.Core;

/// <summary>
/// Name@World of the people in one of the game's lists, by their place in it. The lists are read many times a second,
/// so a name is put together once and kept. It is used again only as long as the game's own letters and the number of
/// the world are the very same, because a place goes on to somebody else.
/// </summary>
public sealed class NameBook
{
    private sealed record Entry(byte[] Letters, uint World, string Name);

    private readonly Dictionary<int, Entry> places = [];

    /// <summary>
    /// `read` puts the name together. It is asked only for somebody new, and is given `from`, so that asking for the
    /// same people again makes no garbage.
    /// </summary>
    public string Of<T>(int place, ReadOnlySpan<byte> letters, uint world, T from, Func<T, string> read)
    {
        if (places.TryGetValue(place, out var known) && known.World == world && letters.SequenceEqual(known.Letters))
            return known.Name;
        return (places[place] = new(letters.ToArray(), world, read(from))).Name;
    }

    /// <summary>
    /// For a list that has the letters in a field of their own, with a 0 behind the last one. Null for nobody.
    /// </summary>
    public string? Of(int place, ReadOnlySpan<byte> field, uint world, string? worldName)
    {
        var letters = field.IndexOf((byte)0) is var end and >= 0 ? field[..end] : field;
        if (letters.Length == 0 || string.IsNullOrEmpty(worldName))
            return null;
        if (places.TryGetValue(place, out var known) && known.World == world && letters.SequenceEqual(known.Letters))
            return known.Name;
        return (places[place] = new(letters.ToArray(), world, $"{Encoding.UTF8.GetString(letters)}@{worldName}")).Name;
    }
}
