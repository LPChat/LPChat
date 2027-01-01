// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Going offline and online again, and the little there is of LPChat meanwhile: the icon in the game's top bar with its
/// menu, and one line in the chat.
/// </summary>
internal sealed class Offline(Shared shared)
{
    private const int OnItsWayMs = 2000;

    /// <summary>The icon says this when the mouse is on it.</summary>
    public const string Tip = "LPChat is offline. Click to go online.";

    public bool Is => shared.Settings.Offline;

    /// <summary>
    /// A key or a command was used since we went offline, and the player knows why nothing came of it.
    /// </summary>
    public bool Said { get; private set; }

    private long? cameAt;

    /// <summary>
    /// We have only just gone online again. Whatever needs a connection asks for it in a moment, so that there is none
    /// yet isn't worth a word.
    /// </summary>
    public bool JustBack => cameAt is { } at && Environment.TickCount64 - at < OnItsWayMs;

    /// <summary>Whatever is open closes for good, and isn't there again afterwards.</summary>
    public event Action? Went;

    /// <summary>The window comes back.</summary>
    public event Action? Came;

    /// <summary>Saved at once: it stays like this through a new start of the game.</summary>
    public void Go()
    {
        if (!shared.Settings.IsOn)
            return;
        shared.Set(shared.Voice.GoOffline);
        Said = false;
        shared.Menu.Close();
        shared.Card.Close();
        shared.Flyers.Shut();
        shared.Quiet();
        Went?.Invoke();
    }

    public void Back()
    {
        if (!Is)
            return;
        shared.Set(shared.Voice.GoOnline);
        cameAt = Environment.TickCount64;
        shared.Menu.Close();
        Came?.Invoke();
    }

    /// <summary>
    /// What a key or a command does now: nothing. The first one says why, and after that there is no word about it.
    /// </summary>
    public string? Says()
    {
        if (Said)
            return null;
        Said = true;
        return "LPChat is offline.";
    }

    /// <summary>
    /// For every frame, before anything is drawn. While we are offline this draws all there is and gives true, and then
    /// nothing else may be drawn. `topBar`: draws the icon.
    /// </summary>
    public bool Draw(VoiceStatus status, Action topBar)
    {
        if (!status.Offline)
            return false;
        Theme.Wear(shared.Settings);
        shared.Update(status);
        shared.Textures.Begin(); // gives back what was on the screen before
        topBar();
        shared.Menu.Draw();
        return true;
    }
}
