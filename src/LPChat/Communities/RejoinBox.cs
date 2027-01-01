// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Above every page for a while after the login or an update: the offer to go back into the channel in which the game
/// or the plugin was closed. Never by itself, and with the microphone off.
/// </summary>
internal sealed class RejoinBox(Shared shared, Func<CommunityPage?> currentPage)
{
    private readonly Glance glance = new();

    public void Draw(VoiceStatus status)
    {
        // it appears by itself, so a click right then doesn't count
        var seen = glance.Seen(status.Communities.Back is { } offer ? (offer.Community.Id, offer.Channel.Id) : null);
        if (status.Communities.Back is not { } back)
            return;
        var since =
            back.WentOffline ? "you went offline"
            : back.LoggedOut ? "you logged out"
            : "LPChat closed";
        var picked = Theme.Offer(
            $"Rejoin {back.Channel.Name}?",
            $"You were in {back.Community.Name} before {since}. {Texts.MicThere(shared, Slot.Channel)}",
            [("rejoin", "Rejoin", Kind.Go, seen), ("no-rejoin", "No thanks", Kind.Plain, true)]
        );
        if (picked == 1)
            shared.Voice.Communities.GoBack(false);
        if (picked == 0)
            Rejoin(back);
    }

    private void Rejoin(WayBack back)
    {
        if (shared.Unsaved.Stays("rejoin", () => Rejoin(back)))
            return;
        shared.GoCommunity(back.Community.Id);
        if (!back.Channel.CanEnter)
            currentPage()?.AskPassword(back.Community.Id, back.Channel.Id);
        shared.Voice.Communities.GoBack(true);
    }
}
