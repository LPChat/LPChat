// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Linq;
using System.Numerics;
using LPChat.Core;

namespace LPChat;

/// <summary>What is in the menus. Every line but "Invite to" has a button somewhere else as well.</summary>
internal sealed class Menus(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;

    /// <summary>
    /// For the icon in the game's top bar and for the small bar: what is needed without opening the window.
    /// </summary>
    public void Top(Menu menu)
    {
        if (shared.Offline.Is)
        {
            menu.Item("online", "Go online", Icon.Enter, shared.Offline.Back);
            return;
        }
        var status = shared.Now;
        if (shared.Incoming is { } ring)
        {
            menu.Head($"{Who.Name(ring.Name)} is calling");
            menu.Item(
                "answer",
                "Answer",
                Icon.Phone,
                () => voice.Calls.Answer(ring),
                Theme.Live,
                enabled: shared.Seen("menu", ring, Vector2.Zero)
            );
            menu.Item("ignore", "Ignore", Icon.Phone, () => voice.Calls.Ignore(ring), Theme.Off, down: true);
            menu.Rule();
        }
        else if (status.Calls.Current is { } call)
        {
            var on = call.Phase == CallPhase.On;
            menu.Head(
                on ? $"Call with {Who.Name(call.Name)}" : $"Calling {Who.Name(call.Name)}",
                on && voice.Calls.Seconds is { } seconds ? Calls.Time(seconds) : ""
            );
            menu.Item(
                on ? "hang-up" : "cancel",
                on ? "Hang up" : "Cancel",
                Icon.Phone,
                voice.Calls.Stop,
                Theme.Off,
                down: true
            );
            menu.Rule();
        }
        foreach (var news in shared.News())
            menu.Item("news-" + news.Id, news.Text, news.Icon, () =>
            {
                news.Open();
                shared.ShowWindow();
            });
        menu.Rule();
        // In Push to talk the microphone is only open while the key is held, so there is nothing to turn on.
        if (settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn)
        {
            var room = status[status.To];
            var able = room.State == VoiceState.Connected && !room.Traffic.Off && !status.MicTest;
            menu.Item(
                room.MicOn ? "mic-off" : "mic-on",
                room.MicOn ? "Turn mic off" : "Turn mic on",
                room.MicOn ? Icon.Mic : Icon.MicOff,
                () => shared.Actions.Mic(),
                enabled: able && !shared.Deaf
            );
        }
        menu.Item(
            shared.Deaf ? "undeafen" : "deafen",
            shared.Deaf ? "Undeafen" : "Deafen",
            shared.Deaf ? Icon.EarOff : Icon.Ear,
            shared.Actions.Deafen,
            shared.Deaf ? Theme.Off : null
        );
        if (shared.Places(status) is { Count: > 1 } places)
        {
            menu.Rule();
            menu.Label("Talk to");
            foreach (var (slot, name) in places)
                menu.Choice("to-" + slot, slot == Slot.Call ? "Call" : name, slot == status.To, () =>
                    voice.TalkTo(slot)
                );
            menu.Item("leave-all", "Leave all voice", Icon.Leave, () => voice.LeaveAll());
        }
        menu.Rule();
        OnlyParty(menu, status);
        menu.Tick("dnd", "Do not disturb", settings.DoNotDisturb, shared.Actions.DoNotDisturb);
        menu.Item("offline", "Go offline", Icon.Leave, shared.Offline.Go);
        menu.Item("open", "Open LPChat", Icon.Go, shared.ShowWindow);
    }

    /// <summary>
    /// For one of the places to talk to: only the way out of it, as on its own page. Without a line, and so closed,
    /// once we aren't there any more.
    /// </summary>
    public void Place(Menu menu, Slot place)
    {
        var status = shared.Now;
        if (place != Slot.Call)
        {
            if (status[place].Where != null)
                menu.Item("leave", "Leave", Icon.Leave, () => shared.Actions.LeavePlace(place));
        }
        else if (status.Calls.Current is { Phase: not CallPhase.Ringing and var phase })
            menu.Item(
                phase == CallPhase.On ? "hang-up" : "cancel",
                phase == CallPhase.On ? "Hang up" : "Cancel",
                Icon.Phone,
                voice.Calls.Stop,
                Theme.Off,
                down: true
            );
    }

    /// <summary>For the word in the title bar: what we are to our contacts.</summary>
    public void Standing(Menu menu)
    {
        void Disturb(bool not)
        {
            if (settings.DoNotDisturb != not)
                shared.Actions.DoNotDisturb();
        }

        menu.Choice("online", "Online", !settings.DoNotDisturb, () => Disturb(false));
        menu.Choice("dnd", "Do not disturb", settings.DoNotDisturb, () => Disturb(true));
        menu.Choice("offline", "Go offline", false, shared.Offline.Go);
    }

    private void OnlyParty(Menu menu, VoiceStatus status)
    {
        if (status.Party.Where is Destination.Party { Echo: false })
            menu.Tick("only-party", "Only hear my party", voice.OnlyParty, shared.Actions.OnlyParty);
    }

    /// <summary>
    /// For somebody in a list or in the game. The ids say where the click was, for the owner and staff of that venue or
    /// group; without them it is the one that both of us are in. A line that becomes its opposite has another id, so
    /// the menu closes then.
    /// </summary>
    public void Person(Menu menu, string player, string? communityId = null, string? personId = null)
    {
        var status = shared.Now;
        var here = Shared.Find(status, player);
        var contact = status.Calls.Contacts.FirstOrDefault(c => c.Name == player);
        var (blocked, muted) = (voice.IsBlocked(player), voice.IsMuted(player));
        menu.Head(
            Who.Name(player),
            string.Join(
                " \u00b7 ",
                PersonCard
                    .Relations(player, here, contact != null, world: false)
                    .Prepend(
                        blocked ? "Blocked"
                        : muted ? "Muted"
                        : ""
                    )
                    .Where(t => t != "")
            )
        );
        if (blocked)
            menu.Item("unblock", "Unblock", Icon.Ban, () => shared.Set(() => voice.SetBlocked(player, false)));
        else
        {
            menu.Volume("volume", shared.Of(player).Volume, (volume, done) =>
            {
                voice.SetPerson(player, volume, voice.IsMuted(player));
                if (done)
                    shared.Save();
            });
            menu.Item(muted ? "unmute" : "mute", muted ? "Unmute" : "Mute", muted ? Icon.VolumeOff : Icon.Volume, () =>
                shared.Mute(player, !muted)
            );
            var current = status.Calls.Current;
            if (current?.Name == player && current.Phase != CallPhase.Ringing)
                menu.Item(
                    current.Phase == CallPhase.On ? "hang-up" : "cancel",
                    current.Phase == CallPhase.On ? "Hang up" : "Cancel",
                    Icon.Phone,
                    voice.Calls.Stop,
                    Theme.Off,
                    down: true
                );
            else if (contact != null || voice.InParty(player))
                menu.Item(
                    "call",
                    "Call",
                    Icon.Phone,
                    () => voice.Calls.Ring(player),
                    enabled: contact is not { Online: false } && current == null
                );
            if (contact == null && voice.IdOf(player) is { } peer)
                menu.Item("add", "Add contact", Icon.PersonPlus, () => voice.Calls.AskContact(peer, player));
            else if (contact != null && voice.IsFavorite(player) is var on)
                menu.Item("favorite", Favorite.Words(on), Favorite.Of(on), () => shared.SetFavorite(player, !on));
            if (
                voice.Features >= ServerFeatures.Invites
                && player != voice.CharacterName
                && status.Communities.List.Count > 0
                && (contact != null || voice.IdOf(player) != null)
            )
                menu.Item(
                    "invite",
                    "Invite to",
                    Icon.Enter,
                    () => shared.OpenMenu(m => Invite(m, player)),
                    enabled: voice.Invites.Reaches(player)
                );
        }
        menu.Item("profile", "Open profile", Icon.Note, () =>
        {
            shared.Card.Show(player, personId, communityId);
            shared.ShowWindow();
        });
        var community =
            communityId == null
                ? PersonCard.CommunityOfBoth(status, player)
                : status.Communities.List.FirstOrDefault(v => v.Id == communityId);
        if (
            community == null
            || PersonCard.Find(community, player, personId) is not { } person
            || !CommunityPage.MayAct(community, person)
        )
            return;

        void Ask(bool ban) // the card asks first
        {
            shared.Card.Ask(player, person.Id, ban, community.Id);
            shared.ShowWindow();
        }

        menu.Rule();
        menu.Label(community.Name);
        menu.Item(
            person.StaffMuted ? "server-unmute" : "server-mute",
            StaffWords.Mute(community, person.StaffMuted),
            person.StaffMuted ? Icon.MicOff : Icon.Mic,
            () => StaffActs.Mute(shared, community, person),
            person.StaffMuted ? Theme.Off : null
        );
        if (community.Channels.FirstOrDefault(c => c.Inside.Any(i => i.Id == person.Id)) is { } channel)
            menu.Item("out", "Remove from channel", Icon.Leave, () =>
                StaffActs.TakeOut(shared, community, channel, person)
            );
        if (!CommunityPage.MayRemove(community, person))
            return; // only the owner can remove a DJ
        menu.Item("kick", $"Kick from {Texts.Noun(community)}", Icon.Boot, () => Ask(false));
        menu.Item("ban", "Ban", Icon.Ban, () => Ask(true), Theme.Off);
    }

    /// <summary>
    /// Our venues and groups, each in the player's own order, to invite somebody to. One invite to them can be open at a
    /// time. It looks the same whatever they do with it.
    /// </summary>
    private void Invite(Menu menu, string player)
    {
        var (sentTo, minutes) = (voice.Invites.SentTo(player), voice.Invites.Minutes(player));
        menu.Head(
            $"Invite {Who.Name(player)} to",
            sentTo is { Length: > 0 } ? "Invite sent"
                : minutes > 0 ? $"You can invite again in {Texts.Many(minutes, "minute")}."
                : ""
        );
        var can = sentTo == null && minutes == 0 && voice.Invites.Reaches(player);
        foreach (var kind in (CommunityKind[])[CommunityKind.Venue, CommunityKind.Group])
        {
            if (kind == CommunityKind.Group && shared.Now.Communities.List.Any(v => !v.IsGroup))
                menu.Rule();
            foreach (
                var community in shared
                    .Now.Communities.List.Where(v => v.Kind == kind)
                    .OrderBy(v => settings.VenueOrder.IndexOf(v.Id))
            )
                menu.Once(
                    "invite-to " + community.Id,
                    community.Name,
                    community.IsGroup ? Icon.Group : Icon.Venue,
                    community.Id == sentTo,
                    () => voice.Invites.Send(player, community),
                    can && community.Open && !IsIn(community, player)
                );
        }
    }

    /// <summary>As far as we can know: most members aren't told who the others are.</summary>
    private static bool IsIn(CommunityView community, string player) =>
        community.OwnerName == player
        || community.People.Any(p => p.Name == player)
        || community.Channels.Any(c => c.Inside.Any(p => p.Name == player));

    /// <summary>
    /// Whom the megaphone is for in the venue we are in: all of it, or with <see
    /// cref="ServerFeatures.AnnounceToChannel"/> one of its channels.
    /// </summary>
    public void AnnounceTo(Menu menu)
    {
        if (Dock.Venue(shared.Now) is not { } venue)
            return;
        var (aim, chosen) = voice.Stage.Aim(venue);
        menu.Head("Announce to");
        menu.Choice("announce-all", "Whole venue", aim == AnnounceAim.Venue, () => voice.Stage.AimAt(venue, null));
        if (voice.Features < ServerFeatures.AnnounceToChannel)
            return;
        foreach (var channel in voice.Stage.Aims(venue))
            menu.Choice("announce-" + channel.Id, channel.Name, channel.Id == chosen?.Id, () =>
                voice.Stage.AimAt(venue, channel)
            );
    }

    public void Venue(Menu menu, string communityId)
    {
        var status = shared.Now;
        if (status.Communities.List.FirstOrDefault(v => v.Id == communityId) is not { } community)
            return;
        menu.Head(community.Name, community.Me.Owner ? "You own this" : Marks.Name(community.Me, community));
        if (status.Channel.Where is Destination.Channel at && at.CommunityId == communityId)
            menu.Item("leave", "Leave voice", Icon.Leave, () => voice.LeaveChannel());
        else if (community.Channels.FirstOrDefault(c => c.CanEnter && !c.Hidden) is { } first)
            menu.Item(
                "join",
                $"Join {first.Name}",
                Icon.Enter,
                () => voice.JoinChannel(community, first),
                enabled: status.Calls.Line == VoiceState.Connected
            );
        menu.Item("open", "Open", community.IsGroup ? Icon.Group : Icon.Venue, () => shared.GoCommunity(communityId));
        if ((community.Me.Owner || community.Me.Trusted) && community.Code != "")
            menu.Item("code", $"Copy {Texts.Noun(community)} code", Icon.Note, () =>
                shared.Actions.Copy(community.Code, "Code copied.")
            );
        if (shared.Game.Worlds().Words(community.Page.Address) is { Length: > 0 } where)
            menu.Item("address", "Copy address", Icon.Pin, () => shared.Actions.Copy(where, "Address copied."));
        if (community.Me.Owner)
            return;
        menu.Rule();
        menu.Item(
            "quit",
            $"Leave this {Texts.Noun(community)}",
            Icon.X,
            () =>
            {
                shared.GoCommunity(communityId);
                Theme.AskFirst("leave-venue"); // the button there asks whether they are sure
            },
            Theme.Off
        );
    }

    /// <summary>
    /// For how long staff mute somebody. It goes away when they may not any more, or when the voice server can't end a
    /// mute by itself: that one would last until somebody takes it back.
    /// </summary>
    public void MuteFor(Menu menu, string communityId, string personId)
    {
        if (
            shared.Now.Communities.List.FirstOrDefault(v => v.Id == communityId) is not { } community
            || PersonCard.Find(community, "", personId) is not { } person
            || !CommunityPage.MayAct(community, person)
            || !TimedMute.Offered(voice)
        )
            return;
        menu.Head(Who.Name(person.Name), StaffWords.Mute(community, false));
        foreach (var minutes in TimedMute.Lengths)
            menu.Plain("mute-" + minutes, TimedMute.Words(minutes), () =>
                StaffActs.Mute(shared, community, person, true, minutes)
            );
        menu.Plain("mute-custom", "Custom", () =>
        {
            shared.Card.AskMute(person.Name, person.Id, community.Id);
            shared.ShowWindow();
        });
        menu.Plain("mute-open", "Until I unmute", () => StaffActs.Mute(shared, community, person, true));
    }

    public void Mic(Menu menu)
    {
        menu.Head("How you talk");
        foreach (var (mode, name, _) in SettingsPage.Modes)
            if (mode != TransmitMode.AlwaysOff || settings.Mode == mode)
                menu.Choice("mode-" + mode, name, settings.Mode == mode, () =>
                    shared.Change(() => settings.Mode = mode)
                );
        menu.Rule();
        menu.Label("Microphone");
        Devices(menu, true);
        menu.Rule();
        menu.Item("mic-settings", "Mic settings", Icon.Cog, () => shared.Go(Page.Settings, "mic"));
    }

    public void Speakers(Menu menu)
    {
        menu.Head("Speakers");
        Devices(menu, false);
        menu.Item("test-sound", "Play a test sound", Icon.Volume, voice.PlayTestTone);
        menu.Rule();
        OnlyParty(menu, shared.Now);
    }

    private void Devices(Menu menu, bool input)
    {
        var (names, now) = shared.Devices.All(input);
        foreach (var name in names)
            menu.Choice($"{(input ? "in" : "out")} {name}", name, name == now, () =>
                shared.Devices.Choose(input, name)
            );
    }
}
