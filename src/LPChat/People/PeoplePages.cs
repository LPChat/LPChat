// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>Nearby and Party: who is there, how far away, who talks, and one button to mute them.</summary>
internal sealed class PeoplePages(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private readonly Sorted near = new();
    private readonly Sorted party = new();
    private readonly Twice twice = new();
    private bool showGone;

    /// <summary>
    /// Nearest first. But rows must not jump away from the mouse, so the order stays while it is over the list.
    /// </summary>
    internal sealed class Sorted
    {
        private readonly Dictionary<string, int> places = []; // only while the mouse is over the list
        private readonly List<PeerView> all = [];
        private readonly List<int> order = [];
        public string Search = "";

        public IReadOnlyList<PeerView> Of(IReadOnlyList<PeerView> here) =>
            Of(
                here,
                ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            );

        public IReadOnlyList<PeerView> Of(IReadOnlyList<PeerView> here, bool stay)
        {
            if (!stay)
                places.Clear();
            else if (places.Count == 0)
                // as they stood when the mouse came. Two people can have the same name.
                foreach (var p in all)
                    places.TryAdd(p.Name, places.Count);
            if (Still(here))
                return all;
            Sort(here);
            return all;
        }

        /// <summary>Whether the order is still right, as it is in most frames. That takes one look at each.</summary>
        private bool Still(IReadOnlyList<PeerView> here)
        {
            all.Clear();
            if (order.Count != here.Count)
                return false;
            foreach (var i in order)
            {
                all.Add(here[i]);
                if (all.Count > 1 && Compare(all[^2], all[^1]) > 0)
                    return false;
            }
            return true;
        }

        private void Sort(IReadOnlyList<PeerView> here)
        {
            order.Clear();
            for (var i = 0; i < here.Count; i++)
                order.Add(i);
            order.Sort((a, b) => Compare(here[a], here[b]) is var c and not 0 ? c : a - b);
            all.Clear();
            foreach (var i in order)
                all.Add(here[i]);
        }

        private int Compare(PeerView a, PeerView b)
        {
            var (x, y) =
                places.Count == 0
                    ? (Far(a), Far(b))
                    : (places.GetValueOrDefault(a.Name, int.MaxValue), places.GetValueOrDefault(b.Name, int.MaxValue));
            return x != y ? x.CompareTo(y) : string.CompareOrdinal(a.Name, b.Name);
        }

        private static float Far(PeerView p) =>
            p.Distance is { } d ? MathF.Round(d)
            : p.InParty ? 9000
            : 9001;
    }

    /// <summary>
    /// Who shares a name with somebody else in the list. Found out again when somebody comes, goes or passes another.
    /// </summary>
    internal sealed class Twice
    {
        private readonly List<string> list = [];
        private HashSet<string> twins = [];

        public IReadOnlySet<string> Of(IReadOnlyList<PeerView> people)
        {
            var same = list.Count == people.Count;
            for (var i = 0; same && i < list.Count; i++)
                same = list[i] == people[i].Name;
            if (same)
                return twins;
            list.Clear();
            foreach (var p in people)
                list.Add(p.Name);
            return twins = [.. Who.Twins(list)];
        }
    }

    /// <summary>On the pages of those who are quiet now, so that nobody wonders why.</summary>
    public static void OnlyParty(Shared shared)
    {
        if (!shared.Voice.OnlyParty)
            return;
        const string Text = "You only hear your party right now.";
        const string All = "Hear everyone";
        Theme.Box();
        var (at, full, wide) = (ImGui.GetCursorScreenPos(), Theme.Room, Theme.ButtonWide(All));
        if (Theme.Wide(Text) + Theme.Px(12) + wide <= full)
        {
            Theme.Put(at + new Vector2(0, (Theme.Px(38) - Theme.High(Size.Normal)) / 2), Text, Theme.Text);
            ImGui.SetCursorScreenPos(at + new Vector2(full - wide, 0));
        }
        else
        {
            Theme.Words(Text);
            Theme.Gap(8);
        }
        if (Theme.Button("hear-everyone", All))
            shared.Voice.SetOnlyParty(false);
        Theme.EndBox();
    }

    /// <summary>
    /// The people around us, whatever else we are in. While nearby voice is paused nobody is listed and a box says why,
    /// also to whoever hasn't joined it.
    /// </summary>
    public void DrawNearby(VoiceStatus status)
    {
        if (status.Pause != NearbyPause.None || status.Nearby.Where == null)
        {
            Theme.Head("Nearby", "Talk with players around you who also use LPChat.");
            Theme.Done();
            if (status.Pause != NearbyPause.None)
                Paused(status.Pause);
            else
                NearbyOff(status.Nearby);
            Gone(); // those from before can still be reported here
            return;
        }
        OnlyParty(shared);
        Theme.Head(
            "Nearby",
            $"{Here(status)}{(settings.Proximity ? "The closer someone is, the louder they are." : "You hear everyone your game shows, at any distance.")}",
            Theme.ButtonWide("Leave")
        );
        if (Theme.Button("leave", "Leave"))
            voice.LeaveNearby();
        Theme.Done();
        State(status.Nearby);
        var all = near.Of(status.Nearby.Peers);
        if (Theme.Seg("known", ["Everyone", "People I know"], settings.KnownOnly ? 1 : 0) is >= 0 and var known)
            shared.Set(() => settings.KnownOnly = known == 1);
        Next(Theme.SmallSwitchWide("Focus"), Theme.SmallSwitchHigh);
        if (Theme.SmallSwitch("focus", "Focus", settings.Earmuffs))
            shared.Set(() => settings.Earmuffs = !settings.Earmuffs);
        if (ImGui.IsItemHovered() && shared.Ring.Hover(Environment.TickCount64, ImGui.GetFrameCount()))
            ZoneMap.Tip(settings);
        Next(Theme.Wide("Adjust distance", Size.Small), Theme.High(Size.Small));
        if (Theme.Link("adjust-distance", "Adjust distance"))
            shared.Go(Page.Settings, "dist");
        Search(near, "search-near", all.Count);
        Theme.Gap(12);
        if (settings.KnownOnly)
        {
            Theme.Hint("You only hear friends, Free Company, contacts and party.");
            Theme.Gap(10);
        }
        var shown = Matching(
            all,
            near,
            p => Listed(status, p),
            p => shared.IdOf(p.Look)
        );
        if (shown.Count == 0 && status.Nearby.State == VoiceState.Connected)
            Theme.Words(
                near.Search.Trim() != "" ? "Nobody here has that name."
                    : all.Count > 0 ? "None of them is here right now."
                    : "Nobody else with LPChat is here yet.",
                Theme.Dim
            );
        List(status, shown, status.Party.Peers, false);
        Gone();
    }

    private bool Listed(VoiceStatus status, PeerView p) =>
        !settings.KnownOnly || p.InParty || p.Relation != Relation.None || IsContact(status, p.Name);

    /// <summary>The area and how many people are in the list, whatever is typed in the search.</summary>
    private string Here(VoiceStatus status)
    {
        var count = 0;
        foreach (var p in status.Nearby.Peers)
            if (Listed(status, p))
                count++;
        var area = status.Nearby.Label is "" or "Area voice" ? "" : status.Nearby.Label;
        var people =
            count == 0 ? ""
            : count == 1 ? "1 person"
            : $"{count} people";
        var both = area != "" && people != "" ? " \u00b7 " : "";
        return area + people == "" ? "" : $"{area}{both}{people}. ";
    }

    private void NearbyOff(RoomStatus room)
    {
        Theme.Box();
        Theme.BoxHead("Nearby voice is off");
        Theme.Words(Texts.MicThere(shared, Slot.Nearby), Theme.Dim);
        Theme.Gap(10);
        if (Theme.Button("join", "Join nearby voice", Kind.Go))
            voice.JoinNearby();
        Theme.EndBox();
        State(room);
    }

    /// <summary>In a match it can't be turned on: one would hear the other team.</summary>
    private void Paused(NearbyPause why)
    {
        var back = $"It comes back when you leave. {Texts.MicThere(shared, Slot.Nearby)}";
        var duty = why == NearbyPause.Duty;
        Theme.Box();
        Theme.BoxHead(duty ? "Paused in duties" : "Paused in PvP");
        Theme.Words(duty ? back : "So nobody hears the other team. " + back, Theme.Dim);
        if (duty)
        {
            Theme.Gap(10);
            if (Theme.Button("nearby-anyway", "Turn on Goofy mode", tip: Texts.GoofyMode))
                shared.Change(() => settings.GoofyMode = true);
        }
        Theme.EndBox();
    }

    public void DrawParty(VoiceStatus status)
    {
        const string Text = "Your party hears you at any distance.";
        if (status.PartyInfo.EchoTest)
        {
            Theme.Head(
                "Echo test",
                "Only you, and an echo that repeats you a second later. Your real party isn't in it.",
                Theme.ButtonWide("Stop")
            );
            if (Theme.Button("stop-echo", "Stop"))
                voice.SetEchoTest(false);
            Theme.Done();
            State(status.Party);
            List(status, party.Of(status.Party.Peers), [], true);
            return;
        }
        if (status.Party.Where == null)
        {
            Theme.Head("Party", Text);
            Theme.Done();
            Theme.Box();
            if (status.PartyInfo.InParty)
            {
                Theme.BoxHead($"You're in a party of {status.PartyInfo.Size}");
                Theme.Words(Texts.MicThere(shared, Slot.Party), Theme.Dim);
                Theme.Gap(10);
                if (Theme.Button("join-party", "Join party voice", Kind.Go))
                    voice.JoinParty();
            }
            else
            {
                Theme.BoxHead("You're not in a party");
                Theme.Words("Join one in the game, and you can talk with it here.", Theme.Dim);
            }
            Theme.EndBox();
            State(status.Party);
            NewPeople(status);
            return;
        }
        if (status.PartyInfo.InNew)
        {
            const string Leave = "Leave new party voice";
            Theme.Head("New party", "Everyone who joined the new party voice hears you.", Theme.ButtonWide(Leave));
            if (Theme.Button("leave-new-party", Leave))
                voice.LeaveNewParty();
        }
        else
        {
            Theme.Head(
                "Party",
                status.PartyInfo.Mixed ? "Only your friends hear you, at any distance." : Text,
                Theme.ButtonWide("Leave")
            );
            if (Theme.Button("leave-party", "Leave"))
                voice.LeaveParty();
        }
        Theme.Done();
        State(status.Party);
        var all = party.Of(status.Party.Peers);
        if (all.Count > 8 || party.Search != "")
        {
            Search(party, "search-party", all.Count, first: true);
            Theme.Gap(12);
        }
        var shown = Matching(all, party, _ => true);
        if (all.Count == 0 && status.Party.State == VoiceState.Connected)
            Theme.Words(
                status.PartyInfo.InNew ? "Nobody else has joined it yet."
                    : status.PartyInfo.Mixed ? "None of your friends is here right now."
                    : "Nobody else from your party is in voice yet.",
                Theme.Dim
            );
        List(status, shown, status.Nearby.Peers, true);
        Theme.Gap(14);
        NewPeople(status);
        if (
            Theme.Switch(
                "only-party",
                "Only hear my party",
                voice.OnlyParty,
                "Good for raids. Turns off by itself when the duty ends."
            )
        )
            shared.Actions.OnlyParty();
    }

    /// <summary>
    /// Friends and people from the duty finder are in the party, and we aren't in the voice of all of them. It is there
    /// also for whoever isn't in party voice at all.
    /// </summary>
    private void NewPeople(VoiceStatus status)
    {
        if (status.PartyInfo is not { Mixed: true, InNew: false })
            return;
        Theme.Box();
        Theme.BoxHead("New people joined your party");
        Theme.Words("You switch from your friends' party voice to the new one. Leave it to go back.", Theme.Dim);
        Theme.Gap(10);
        if (Theme.Button("join-new-party", "Join new party voice", Kind.Go))
            voice.JoinNewParty();
        Theme.EndBox();
    }

    // ---- parts ----

    /// <summary>Beside what was drawn last and level with it, or on the next line if there is no room.</summary>
    private static void Next(float wide, float high)
    {
        var (top, bottom) = (ImGui.GetItemRectMin().Y, ImGui.GetItemRectMax().Y);
        Theme.Beside(wide, Theme.Narrow ? 14 : 22);
        var at = ImGui.GetCursorScreenPos();
        if (at.Y < bottom)
            ImGui.SetCursorScreenPos(new(at.X, MathF.Round((top + bottom - high) / 2)));
    }

    private static void State(RoomStatus room)
    {
        if (Texts.State(room) is not { Length: > 0 } text)
            return;
        Theme.Hint(text, room.Error != null ? Theme.Off : Theme.Gold);
        Theme.Gap(10);
    }

    private static bool IsContact(VoiceStatus status, string name)
    {
        foreach (var c in status.Calls.Contacts)
            if (c.Name == name)
                return true;
        return false;
    }

    private static void Search(Sorted list, string id, int count, bool first = false)
    {
        if (count <= 8 && list.Search == "")
            return;
        if (!first)
            Theme.Beside(Theme.Px(150), Theme.Narrow ? 14 : 22);
        Theme.Input(id, "Search", ref list.Search, 40, MathF.Min(Theme.Px(200), Theme.Room));
    }

    private static readonly List<PeerView> found = [];

    /// <summary>Own: the custom ID that stands in the list for somebody. The search finds it and the name.</summary>
    private static List<PeerView> Matching(
        IReadOnlyList<PeerView> all,
        Sorted list,
        Func<PeerView, bool> also,
        Func<PeerView, CustomId?>? own = null
    )
    {
        found.Clear();
        var search = list.Search.Trim();
        foreach (var p in all)
            if (PersonName.Has(p.Name, own?.Invoke(p), search) && also(p))
                found.Add(p);
        return found;
    }

    private void List(VoiceStatus status, IReadOnlyList<PeerView> people, IReadOnlyList<PeerView> elsewhere, bool party)
    {
        var twins = twice.Of(people);
        var contacts = status.Calls.Contacts;
        var there = elsewhere.Count == 0 ? null : elsewhere.DistinctBy(p => p.Name).ToDictionary(p => p.Name);
        talkingInCall =
            status.Calls.Current is { Phase: CallPhase.On } call && CallBox.TheyTalk(status) ? call.Name : null;
        announcer = voice.Stage.AnnouncerTalks ? status.Stage?.Announcer : null;
        Theme.Rows(people.Count, (i, at, full) =>
        {
            // whoever is in our channel as well may be talking there
            var inChannel = Shared.In(status.Channel.Peers, people[i].Name);
            var peer = Shared.Both(people[i], inChannel);
            var other = there?.GetValueOrDefault(peer.Name);
            var where = Where(peer.Name, party ? people[i] : other, inChannel);
            // a press belongs to the person, even if the rows move
            ImGui.PushID(i > 0 && people[i - 1].Name == peer.Name ? peer.Name + "2" : peer.Name);
            Row(peer, other, where, Who.In(twins, peer.Name), contacts.Any(c => c.Name == peer.Name), at, full, party);
            ImGui.PopID();
        });
    }

    private string? talkingInCall;
    private string? announcer; // whose announcement is heard at this moment

    /// <summary>
    /// Where they talk, if they do. That doesn't depend on the page: it is the same place as over their head.
    /// </summary>
    private Talking Where(string player, PeerView? inParty, PeerView? inChannel) =>
        talkingInCall == player ? Slot.Call
        : inParty?.Speaking == true ? Slot.Party
        : announcer == player ? new Talking(Slot.Channel, Announcing: true)
        : inChannel?.Speaking == true ? Slot.Channel
        : Slot.Nearby;

    private void Row(
        PeerView peer,
        PeerView? other,
        Talking where,
        string name,
        bool contact,
        Vector2 at,
        float full,
        bool party
    )
    {
        var (muted, high, size, gap) = (
            voice.IsMuted(peer.Name),
            Theme.RowHigh,
            Theme.Narrow ? 36 : 40,
            Theme.Px(Theme.Narrow ? 8 : 12)
        );
        var quiet = !party && other == null && voice.OnlyParty && !peer.InParty;
        var talking =
            !peer.Blocked
            && !muted
            && !peer.Dead
            && !shared.Deaf
            && !quiet
            && ((peer.Speaking && peer.InRange) || (other is { Speaking: true } && (party ? other.InRange : true)));
        talking |= talkingInCall == peer.Name || announcer == peer.Name;
        Face.Draw(
            shared,
            at + new Vector2(Theme.Px(4) + Theme.Px(size) / 2f, high / 2),
            size,
            peer.Name,
            peer.Look,
            ring: talking ? where : null
        );
        var left = at.X + Theme.Px(4 + size) + gap;
        var right = at.X + full - Theme.Px(2) - (peer.Blocked ? 0 : Theme.Px(38) + gap);
        if (peer.Deafened || other?.Deafened == true)
        {
            right -= Theme.DeafWide + gap;
            Theme.Deafened(peer.Name, new(right + gap, at.Y + Theme.Px(5)), high - Theme.Px(10), Texts.CantHear);
        }
        if (
            Theme.Words2(
                "person " + peer.Name,
                new(left, at.Y + Theme.Px(5)),
                right - left,
                high - Theme.Px(10),
                name,
                About(peer, other, muted, talking, contact, party, quiet),
                marks: spot => Marks.Mega(shared, peer.Name, spot, Theme.High(Size.Normal)),
                marksWide: Marks.MegaWide(shared, peer.Name),
                // the game's own party list has the character names
                own: party ? null : shared.IdOf(peer.Look),
                player: peer.Name
            )
        )
            shared.Card.Show(peer.Name);
        if (Theme.RightClicked(at, new(full, high)))
            shared.OpenMenu(m => shared.Menus.Person(m, peer.Name));
        if (peer.Blocked)
            return; // neither of us hears the other
        // always in the same place, whatever comes before it
        ImGui.SetCursorScreenPos(new(at.X + full - Theme.Px(2 + 38), at.Y + (high - Theme.Px(38)) / 2));
        if (
            Theme.Button(
                "mute " + peer.Name,
                "",
                muted ? Kind.Bad : Kind.Plain,
                muted ? Icon.VolumeOff : Icon.Volume,
                tip: (muted ? "Unmute " : "Mute ") + Who.Name(peer.Name)
            )
        )
            shared.Mute(peer.Name, !muted);
    }

    private readonly List<string> tags = [];

    private string About(PeerView peer, PeerView? other, bool muted, bool talking, bool contact, bool party, bool quiet)
    {
        tags.Clear();
        if (peer.Blocked)
            tags.Add("Blocked");
        else if (muted)
            tags.Add("Muted");
        else if (!peer.InRange && other == null)
            tags.Add("Too far");
        else if (quiet)
            tags.Add("Quiet");
        else if (peer.Deafened || other?.Deafened == true)
            tags.Add("Deafened");
        if (peer.Dead && !peer.Blocked)
            tags.Add("Dead"); // quiet for us, and this is why
        if ((peer.Distance ?? other?.Distance) is { } d)
            tags.Add(Theme.Yalms(d));
        if (talking)
            tags.Add("Talking");
        if (peer.InParty && !party)
            tags.Add("Party");
        if (peer.Relation.HasFlag(Relation.Friend))
            tags.Add("Friend");
        if (peer.Relation.HasFlag(Relation.Company))
            tags.Add("Free Company");
        if (contact && !peer.InParty && peer.Relation == Relation.None)
            tags.Add("Contact"); // or it says already how we know them
        return tags.Count == 0
            ? party
                ? "In party voice"
                : ""
            : string.Join(" \u00b7 ", tags);
    }

    /// <summary>Whoever just left, so that they can still be reported or blocked.</summary>
    private void Gone()
    {
        var count = voice.Reports.HaveLeft;
        if (count == 0)
            return;
        Theme.Heading("Here recently");
        if (Theme.Button("gone", showGone ? "Hide" : $"Show {count}"))
            showGone = !showGone;
        if (!showGone)
            return;
        Theme.Gap(8);
        var names = voice.Reports.Gone.Take(50).ToList();
        var twins = Who.Twins(names);
        Theme.Rows(
            names.Count,
            (i, at, full) =>
            {
                if (
                    Theme.Words2(
                        "gone " + names[i],
                        at + new Vector2(Theme.Px(2), Theme.Px(3)),
                        full - Theme.Px(4),
                        Theme.Tall(38, 1),
                        Who.In(twins, names[i]),
                        ""
                    )
                )
                    shared.Card.Show(names[i]);
                if (Theme.RightClicked())
                    shared.OpenMenu(m => shared.Menus.Person(m, names[i]));
            },
            Theme.Tall(44, 1)
        );
    }
}
