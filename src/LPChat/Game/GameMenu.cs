// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>What we add to the menu of the game when a player is right-clicked there.</summary>
internal sealed class GameMenu(Shared shared)
{
    private readonly VoiceController voice = shared.Voice;

    /// <summary>
    /// Empty for people voice has nothing to do with, to keep the menu short. In a match also for everybody outside our
    /// party, so that it says nothing about the other team.
    /// </summary>
    public IReadOnlyList<(string Label, Action Click)> For(string player, Func<Vector2> cursor)
    {
        var status = voice.Status();
        if (status.InMatch && !voice.InParty(player))
            return [];
        var calls = status.Calls;
        var contact = calls.Contacts.Any(c => c.Name == player);
        var (here, blocked) = (voice.Knows(player), voice.IsBlocked(player));
        if (
            !shared.Settings.IsOn
            || !(
                here || contact || blocked || shared.Settings.People.ContainsKey(player) || voice.Reports.Knows(player)
            )
        )
            return [];
        var muted = voice.IsMuted(player);
        List<(string, Action)> menu =
        [
            (muted ? "Unmute voice" : "Mute voice", () => shared.Mute(player, !muted)),
            ("Voice settings", () => shared.Menu.Open(cursor(), m => shared.Menus.Person(m, player))),
        ];
        if (blocked)
            return menu;
        if (calls.Current is null && (contact || (here && voice.InParty(player))))
            menu.Add(("Call", () => voice.Calls.Ring(player)));
        if (!contact && voice.IdOf(player) is { } id)
            menu.Add(("Add contact", () => voice.Calls.AskContact(id, player)));
        return menu;
    }
}
