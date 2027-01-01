// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>A picture on the graphics card. Disposing the owner frees it.</summary>
internal sealed record Texture(ImTextureID Id, IDisposable Owner);

/// <summary>
/// The pictures from the voice server on the graphics card: those of supporters, and flyers. Each is made when it is
/// drawn for the first time, off the game's thread, stays as long as it is drawn, and is given back when nobody has
/// looked at it for a while.
/// </summary>
internal sealed class Textures(Shared shared) : IDisposable
{
    private const int MostAtOnce = 3; // are made at the same time
    private const int Most = 150;
    private const long MostMemory = 96_000_000; // bytes, for all of them together
    private const int IdleMs = 5000;

    private sealed class Drawn(Task<Texture> made, long memory)
    {
        public readonly Task<Texture> Made = made;
        public readonly long Memory = memory;
        public long LastUse;
        public int LastFrame;
    }

    // by the picture, or by its bytes for one that has none on the server
    private readonly Dictionary<object, Drawn> all = [];
    private long memory; // that all of them take
    private int making; // how many aren't finished
    private int frame;
    private bool noRoom; // one had to wait in this frame, because there are too many

    /// <summary>Null until it is there, or if it can't be had.</summary>
    public Texture? Of(ServerPicture picture)
    {
        if (shared.MakeTexture == null)
            return null;
        if (!all.TryGetValue(picture, out var drawn))
        {
            if (shared.Voice.Pictures.Get(picture) is not { } jpeg)
                return null;
            drawn = Make(picture, jpeg, picture.Width, picture.Height);
        }
        return Use(drawn).Picture;
    }

    /// <summary>
    /// The same for the bytes of one that has passed all checks, or was made on this PC. They have to be the same array
    /// each time. Broken: it can't be drawn.
    /// </summary>
    public (Texture? Picture, bool Broken) Of(byte[] jpeg, int width, int height) =>
        Use(all.GetValueOrDefault(jpeg) ?? Make(jpeg, jpeg, width, height));

    private (Texture? Picture, bool Broken) Use(Drawn? drawn)
    {
        if (drawn == null)
            return (null, false);
        (drawn.LastUse, drawn.LastFrame) = (Environment.TickCount64, frame);
        return drawn.Made.IsCompletedSuccessfully ? (drawn.Made.Result, false) : (null, drawn.Made.IsCompleted);
    }

    /// <summary>Null: it has to wait for others, and is asked for again in the next frame.</summary>
    private Drawn? Make(object key, byte[] jpeg, int width, int height)
    {
        if (shared.MakeTexture is not { } make || making >= MostAtOnce)
            return null;
        var needs = 4L * width * height;
        if (all.Count >= Most || memory + needs > MostMemory)
        {
            noRoom = true;
            return null;
        }
        making++;
        memory += needs;
        return all[key] = new(Task.Run(() => make(jpeg)), needs);
    }

    /// <summary>
    /// Called once per frame before anything is drawn, whatever is on screen. Only here one is given back, so never one
    /// that this frame still draws.
    /// </summary>
    public void Begin()
    {
        var now = Environment.TickCount64;
        (object Key, Drawn Drawn)? oldest = null;
        making = 0;
        foreach (var (key, drawn) in all)
            if (!drawn.Made.IsCompleted)
                making++;
            else if (now - drawn.LastUse > IdleMs)
                Remove(key, drawn);
            else if (drawn.LastFrame != frame && (oldest is not { } other || drawn.LastUse < other.Drawn.LastUse))
                oldest = (key, drawn);
        // one that isn't on the screen any more makes room for one that is
        if (noRoom && oldest is var (unseen, last))
            Remove(unseen, last);
        noRoom = false;
        frame++;
    }

    private void Remove(object key, Drawn drawn)
    {
        all.Remove(key);
        memory -= drawn.Memory;
        GiveBack(drawn);
    }

    private static void GiveBack(Drawn drawn) =>
        drawn.Made.ContinueWith(
            task =>
            {
                if (task.IsCompletedSuccessfully)
                    task.Result.Owner.Dispose();
            },
            TaskContinuationOptions.ExecuteSynchronously
        );

    public void Dispose()
    {
        foreach (var drawn in all.Values)
            GiveBack(drawn);
        all.Clear();
    }
}
