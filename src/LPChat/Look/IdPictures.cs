// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The painted custom IDs and names of venues and groups on the graphics card. Each is painted once for its look and
/// its size, off the game's thread. It is kept while it is drawn, and given back when nobody has looked at it for a
/// while. Make: gives a picture to the graphics card.
/// </summary>
internal sealed class IdPictures(Func<IdPainter.Picture, Texture> make) : IDisposable
{
    internal const int Most = 100;
    internal const int AtOnce = 2; // so many are painted at the same time
    private const int KeepMs = 10_000;

    /// <summary>
    /// Shown and Size: as for <see cref="IdPainter.Paint"/>. Unit: dots of the screen per design pixel.
    /// </summary>
    internal readonly record struct Key(Painted Id, int Shown, float Size, float Unit);

    /// <summary>Ready to draw: the picture, how big it is, and where in it the first letter begins.</summary>
    internal sealed record Ready(Texture Texture, int Width, int Height, int Left, int Baseline);

    /// <summary>
    /// A place where somebody chooses how a name looks. The last picture stays there until the next one is ready, and
    /// only one is painted for it at a time: then the newest.
    /// </summary>
    internal sealed class Preview
    {
        internal Key? Shown; // what stands there
        internal Key? Next; // what is being painted for it
    }

    private sealed class Entry(Task<IdPainter.Picture> painting, Preview? only)
    {
        public Task<IdPainter.Picture>? Painting = painting;
        public Ready? Ready;
        public long Drawn = Environment.TickCount64;
        public Preview? Only = only; // nothing else has asked for it
    }

    private readonly Dictionary<Key, Entry> entries = [];
    private readonly List<Key> passed = []; // a preview had them, and has a newer one now
    private long nextSweep;

    /// <summary>How many there are, painted or being painted, and how many are being painted right now.</summary>
    internal int Count => entries.Count;
    internal int Painting => entries.Values.Count(e => e.Painting is { IsCompleted: false });

    /// <summary>One that was asked for isn't ready to draw yet.</summary>
    internal bool Busy => entries.Values.Any(e => e.Ready == null);

    /// <summary>Null until it is painted, or if there are too many at once.</summary>
    public Ready? Of(Key key)
    {
        if ((Known(key) ?? Paint(key)) is not { } entry)
            return null;
        entry.Only = null;
        return entry.Ready;
    }

    /// <summary>
    /// The same for a preview: until it is painted the last picture of the same letters, and null if there is none.
    /// </summary>
    public Ready? Of(Key key, Preview preview)
    {
        if (preview.Shown is { } last && !entries.ContainsKey(last))
            preview.Shown = null; // it wasn't drawn for a while
        if (preview.Next is { } next && Known(next) is not { Painting.IsCompleted: false })
        {
            preview.Next = null;
            if (preview.Shown == key)
                Pass(next, preview); // what stands there is wanted again
            else
                Show(next, preview);
        }
        if (preview.Shown != key && preview.Next == null)
        {
            var entry = Known(key) ?? Paint(key, preview);
            if (entry is { Painting: null })
                Show(key, preview); // something else has it already
            else if (entry != null)
                preview.Next = key;
        }
        return preview.Shown is { } shown && shown.Id.Text == key.Id.Text ? Known(shown)?.Ready : null;
    }

    private void Show(Key key, Preview preview)
    {
        Pass(preview.Shown, preview);
        preview.Shown = key;
    }

    /// <summary>
    /// The preview doesn't need it any more. It may still be drawn in this frame, so it goes with the next one.
    /// </summary>
    private void Pass(Key? key, Preview preview)
    {
        if (key is { } old && entries.TryGetValue(old, out var entry) && entry.Only == preview)
            passed.Add(old);
    }

    /// <summary>Null if there are too many at once.</summary>
    private Entry? Paint(Key key, Preview? only = null)
    {
        var now = Environment.TickCount64;
        if (Painting >= AtOnce || !Room(now))
            return null;
        return entries[key] = new(Task.Run(() => IdPainter.Paint(key.Id, key.Shown, key.Size, key.Unit)), only);
    }

    /// <summary>One that was asked for before. Once it is painted the graphics card gets it.</summary>
    private Entry? Known(Key key)
    {
        if (!entries.TryGetValue(key, out var entry))
            return null;
        entry.Drawn = Environment.TickCount64;
        if (entry.Painting is { IsCompletedSuccessfully: true, Result: var painted })
        {
            entry.Painting = null;
            try
            {
                entry.Ready = new(make(painted), painted.Width, painted.Height, painted.Left, painted.Baseline);
            }
            catch (Exception)
            {
                // the graphics card doesn't take it: the plain letters stay, and the window is drawn to its end
            }
        }
        return entry;
    }

    /// <summary>
    /// Once per frame, before anything is drawn: gives back what a preview has passed, and what hasn't been drawn for
    /// a while.
    /// </summary>
    public void Begin()
    {
        foreach (var key in passed)
            if (
                entries.TryGetValue(key, out var entry)
                && entry.Only is { } only
                && only.Shown != key
                && only.Next != key
            )
                Remove(key, entry);
        passed.Clear();
        var now = Environment.TickCount64;
        if (now < nextSweep)
            return;
        nextSweep = now + 1000;
        foreach (var (key, entry) in entries.Where(e => now - e.Value.Drawn > KeepMs).ToList())
            Remove(key, entry);
    }

    /// <summary>
    /// Whether one more may be painted. If there are as many as there can be, the one that wasn't drawn for the longest
    /// time goes, unless it still stands on the screen.
    /// </summary>
    private bool Room(long now)
    {
        if (entries.Count < Most)
            return true;
        var (key, oldest) = entries.MinBy(e => e.Value.Drawn);
        if (now - oldest.Drawn < 1000)
            return false;
        Remove(key, oldest);
        return true;
    }

    private void Remove(Key key, Entry entry)
    {
        entries.Remove(key);
        entry.Ready?.Texture.Owner.Dispose();
    }

    public void Dispose()
    {
        foreach (var entry in entries.Values)
            entry.Ready?.Texture.Owner.Dispose();
        entries.Clear();
    }
}
