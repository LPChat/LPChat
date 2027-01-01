// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The page for venues, or for groups: the list of them, or one with its channels, music, people and settings. What
/// somebody may not do isn't drawn.
/// </summary>
internal sealed partial class CommunityPage : IEdit
{
    private enum Tab
    {
        Channels,
        Music,
        People,
        Manage,
    }

    private readonly Shared shared;
    private readonly VoiceSettings settings;
    private readonly VoiceController voice;
    private readonly CommunityKind kind;
    private readonly string noun;
    private readonly string createLabel;
    private readonly HistoryBox history;
    private readonly MusicTab music;
    private readonly ManageTab manage;
    private readonly BannerView banner;
    private readonly VenueAbout about;
    private readonly AddressBox address;
    private readonly VenueHours hours;
    private readonly JoinBox joining;

    // the community on screen, and the one whose channel we were in at the last look
    private string? openedId;
    private string? lastCommunityId;

    // what a code led to: opens once it is in our list, unless the player does something else first
    private string? awaitedId;
    private int lastFrame; // the frame it was drawn in last

    private string lastCreatedId = "";
    private string openBox = ""; // open above the list: "join", "invite", "make" or "recover"
    private string joinCode = "";
    private string newName = "";
    private string recoveryCode = "";
    private string channelName = "";
    private string password = "";
    private string typedName = "";
    private string channelRename = "";
    private string search = "";
    private Tab tab;

    // the channel whose password is asked for, and the one that is edited
    private string? passwordChannelId;
    private string? editedChannelId;
    private string editSection = ""; // what is open in its edit box: "password", "rename" or "delete"

    private bool addingChannel;
    private Task<string?>? adding; // on its way
    private Task? changing; // the name or password of the channel that is edited, on its way
    private bool toTop; // the page scrolls up to its top

    // each closes when the mouse is pressed beside it
    private readonly Outside besideNew = new();
    private readonly Outside besidePassword = new();
    private readonly Outside besideEdit = new();
    private bool showBanned;
    private Door? askedDoor; // while the page asks whether the venue should really be that from now on
    private int framesToScroll; // for so many more frames that question is brought into view

    // a guest asks staff for help
    private bool confirmingHelp;
    private bool sendingHelp;
    private long helpSentUntil; // until then the request counts as sent, even if it isn't confirmed yet
    private readonly Glance helpGlance = new();
    private readonly Dictionary<string, bool> unfolded = [];

    // the line of the list that follows the mouse, and the one that the arrow keys move
    private string? draggedLine;
    private string? pickedLine;
    private float gripOffset;
    private long lineKeysAt = long.MinValue / 2;

    public CommunityPage(Shared shared, CommunityKind kind)
    {
        (this.shared, settings, voice, this.kind, noun) = (
            shared,
            shared.Settings,
            shared.Voice,
            kind,
            Texts.Noun(kind)
        );
        createLabel = $"Create a {noun}";
        history = new(voice, kind);
        music = new(shared);
        manage = new(shared, history);
        (banner, about, address, hours, joining) = (new(shared), new(shared), new(shared), new(shared), new(shared));
        foreach (var edit in (ReadOnlySpan<IEdit>)[address, hours, this, manage])
            shared.Unsaved.Add(edit);
    }

    /// <summary>An invite is open here, so no box offers it or another one.</summary>
    public bool ShowsInvite => shared.Viewing != null || (shared.Venue == null && openBox == "invite");

    /// <summary>For going back and forward.</summary>
    public int ShownTab => (int)tab;

    /// <summary>Null: the list. A tab that we can't see becomes the first one when it is drawn.</summary>
    public void Show(string? id, int tabIndex)
    {
        Open(shared.Venue = id);
        tab = (Tab)tabIndex;
    }

    /// <summary>The one on screen, if we are in it.</summary>
    public CommunityView? Shown(VoiceStatus status) => FindOnPage(status, shared.Venue);

    /// <summary>The community with this id, if it belongs on this page.</summary>
    private CommunityView? FindOnPage(VoiceStatus status, string? id) =>
        status.Communities.Find(id) is { } community && community.Kind == kind ? community : null;

    /// <summary>Something is open that Escape closes.</summary>
    public bool Asks =>
        shared.Page == Shared.PageOf(kind)
        && (
            shared.Unsaved.Asks
            || Dragging
            || openBox != ""
            || passwordChannelId != null
            || editedChannelId != null
            || addingChannel
            || askedDoor != null
            || confirmingHelp
            || about.Asks
        );

    public void Escape()
    {
        if (shared.Unsaved.Asks)
            shared.Unsaved.Keep();
        else if (Dragging)
            draggedPerson!.Cancelled = true;
        else if (passwordChannelId != null)
            passwordChannelId = null;
        else if (editSection != "")
            editSection = "";
        else if (editedChannelId != null)
            editedChannelId = null;
        else if (addingChannel)
            addingChannel = false;
        else if (askedDoor != null)
            askedDoor = null;
        else if (confirmingHelp)
            confirmingHelp = false;
        else if (about.Asks)
            about.Escape();
        else
            openBox = "";
    }

    /// <summary>
    /// Whom we can mute, deafen, move and take out of a channel. For staff that is everybody but the owner and other
    /// staff, so also a DJ.
    /// </summary>
    public static bool MayAct(CommunityView community, CommunityPerson person) =>
        !person.Owner && (community.Me.Owner || (community.Me.Trusted && !person.Trusted));

    /// <summary>Whom we can kick and ban. Never ourselves, and only the owner can do it to a DJ.</summary>
    public static bool MayRemove(CommunityView community, CommunityPerson person) =>
        !person.Owner && (community.Me.Owner || (community.Me.Trusted && !person.Staff));

    /// <summary>
    /// Opens what a code led to, once it is in our list. It may belong on the other page, so this comes before anything
    /// is drawn.
    /// </summary>
    public void Follow(VoiceStatus status)
    {
        var previousFrame = lastFrame;
        var elsewhere = (lastFrame = ImGui.GetFrameCount()) - previousFrame > 1;
        if (elsewhere)
            pickedLine = null;
        if (elsewhere || ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            awaitedId = null; // too late: it would open unexpectedly, or under a click
        if (status.Communities.Find(awaitedId) is not { } community)
            return;
        awaitedId = null;
        shared.GoCommunity(community.Id);
    }

    public void Draw(VoiceStatus status)
    {
        var here = status.Channel.Where as Destination.Channel;
        if (shared.Viewing is { } invite && invite.Kind == kind)
        {
            shared.Viewing = null;
            // it comes before whatever would open by itself below
            (lastCommunityId, lastCreatedId) = (here?.CommunityId, status.Communities.Recovery.CommunityId);
            Open(shared.Venue = null);
            (openBox, listLastFrame) = ("invite", lastFrame);
            joining.Ask(invite);
        }
        if (
            here?.CommunityId != lastCommunityId
            && (here == null || status.Communities.Find(here.CommunityId) != null)
            && FindOnPage(status, lastCommunityId = here?.CommunityId) != null
        )
            GoTo(lastCommunityId); // show the one we just entered
        if (
            status.Communities.Recovery.CommunityId is var createdId
            && createdId != lastCreatedId
            && (createdId == "" || status.Communities.Find(createdId) != null)
            && FindOnPage(status, lastCreatedId = createdId) != null
        )
            GoTo(createdId); // a new one opens by itself, with the code to save
        if (shared.Venue != openedId)
            Open(shared.Venue);
        if (Texts.Line(status.Calls) is { Length: > 0 } line)
        {
            Theme.Hint(line, status.Calls.Error != null ? Theme.Off : Theme.Gold);
            Theme.Gap(10);
        }
        if (history.DrawAlarms(status.Communities) is { } alarmedId)
            GoTo(alarmedId, Tab.Manage, history.Show);
        if (history.DrawAnnounced(status.Communities) is { } announcedId)
            GoTo(announcedId, Tab.People);
        if (Shown(status) is { } community)
            DrawCommunity(community, status, here?.CommunityId == community.Id ? here : null);
        else
        {
            if (openedId != null)
                shared.Unsaved.Drop(); // it is gone, or we aren't in it any more
            DrawList(status);
        }
    }

    /// <summary>To another one, or to one of its tabs from outside of it. Null: to the list.</summary>
    private void GoTo(string? id, Tab? next = null, Action? then = null)
    {
        if (next == null && id == shared.Venue)
            return;
        if (shared.Unsaved.Stays($"{id} {next}", () => GoTo(id, next, then)))
            return;
        Open(shared.Venue = id);
        tab = next ?? Tab.Channels;
        then?.Invoke();
    }

    private void GoTab(Tab next)
    {
        if (next != tab && shared.Unsaved.Stays("tab " + next, () => GoTab(next)))
            return;
        (tab, toTop) = (next, true);
    }

    private void Open(string? id)
    {
        (openedId, pickedLine) = (id, null);
        hours.Close();
        history.Close();
        if (shared.Unsaved.Picking)
            shared.Flyers.Shut(); // the box stays until the picture is chosen
        else
        {
            if (kind == CommunityKind.Venue)
                shared.Flyers.Leave(); // first, because closing the box stops a flyer that is being sent
            about.Close();
        }
        manage.Close();
        address.Close();
        Leave();
        (openBox, tab, showBanned, confirmingHelp, search) = ("", Tab.Channels, false, false, "");
        (draggedPerson, movedByKeys) = (null, null);
        unfolded.Clear();
    }

    // ---- one community ----

    /// <summary>They get in wherever staff do, and can't ask them for help.</summary>
    private bool DjsAreStaff => voice.Features < ServerFeatures.VipNights;

    private bool IsStaff(CommunityPerson me) => me.Owner || me.Trusted || (me.Dj && DjsAreStaff);

    private void DrawCommunity(CommunityView community, VoiceStatus status, Destination.Channel? here)
    {
        voice.Communities.SeenRole(community.Id);
        var announcer = here == null ? null : shared.Announced.By;
        var look = community.Page.Look;
        var (color, line, onBanner) = (NameColor.First(look), ImGui.GetCursorScreenPos(), banner.Has(community));
        if (onBanner)
            banner.Draw(
                community,
                color,
                NameColor.Second(look) ?? color,
                announcer == null ? Theme.Dim : Theme.Orange
            );
        if (Back("all-venues", community.IsGroup ? "All groups" : "All venues", onBanner))
        {
            GoTo(null);
            if (shared.Venue == null)
                return;
        }
        if (onBanner)
            banner.Below(community, line);
        var role = community.Me.Owner
            ? $"You own this {noun}."
            : $"You are {Marks.InText(community.Me, community)} here. {(community.OwnerName == "" ? "" : $"It belongs to {Who.Name(community.OwnerName)}.")}";
        var confirmation = $"Really leave this {noun}?";
        var leaveWidth = community.Me.Owner
            ? 0
            : Theme.ButtonWide(Theme.Asking("leave-venue") ? confirmation : "Leave");
        using (Theme.Inked(color))
            Theme.Head(
                community.Name,
                role,
                leaveWidth,
                community.Me.Owner || community.Code == "" ? 0 : 4,
                announcer == null
                    ? null
                    : (at, room) =>
                        shared.Announced.Line(
                            announcer,
                            at,
                            room,
                            Theme.Narrow ? Size.Small : Size.Normal,
                            onPage: true
                        ),
                look
            );
        if (!community.Me.Owner && Theme.Twice("leave-venue", "Leave", confirmation, Kind.Plain, width: leaveWidth))
        {
            voice.Communities.Leave(community);
            shared.Unsaved.Drop();
            shared.Venue = null;
        }
        Theme.Done();
        if (!community.Me.Owner && community.Code != "")
            DrawCode(community);
        about.Draw(community);
        if (!community.IsGroup)
        {
            address.Draw(community);
            hours.Draw(community);
        }
        DrawGiven(community, status);
        DrawTimedOut(community, status, here);
        if (
            community.Door != Door.Open
            && Theme.Offer(
                Texts.Shut(community.Door),
                WhoGetsIn(community),
                community.Me.Trusted ? [("open-venue", "Open the venue", Kind.Go, true)] : []
            ) == 0
        )
            voice.Communities.Close(community, false);
        DrawHelp(community);

        (Tab Tab, string Name)[] tabs = community.IsGroup
            ? community.Me.Owner
                ? [(Tab.Channels, "Channels"), (Tab.People, "People"), (Tab.Manage, "Manage")]
                : [(Tab.Channels, "Channels"), (Tab.People, "People")]
            : community.Me.Owner
                ? [(Tab.Channels, "Channels"), (Tab.Music, "Music"), (Tab.People, "People"), (Tab.Manage, "Manage")]
                : community.Me.Trusted
                    ? [(Tab.Channels, "Channels"), (Tab.People, "People"), (Tab.Music, "Music")]
                    : [(Tab.Channels, "Channels"), (Tab.Music, "Music")];
        if (tabs.All(t => t.Tab != tab))
        {
            tab = Tab.Channels;
            manage.Close(); // the role is lost
        }
        DrawTabs(
            tabs,
            help: !community.IsGroup
                && !IsStaff(community.Me)
                && !community.Closed
                && community.Asked == null
                && !confirmingHelp
                && Environment.TickCount64 > helpSentUntil
        );
        switch (tab)
        {
            case Tab.Channels:
                DrawChannels(community, status, here);
                break;
            case Tab.Music:
                music.Draw(community, status, here);
                break;
            case Tab.People when community.Me.Owner || community.Me.Trusted:
                DrawPeople(community);
                break;
            case Tab.People:
                DrawInVoice(community);
                break;
            case Tab.Manage:
                manage.Draw(community);
                break;
        }
    }

    /// <summary>While not everybody does. Whoever gets in without being staff needs no words for that.</summary>
    private string WhoGetsIn(CommunityView community) =>
        IsStaff(community.Me)
            ? community.Door == Door.VipsOnly
                ? "The owner, staff, DJs and VIPs can enter."
                : DjsAreStaff
                    ? "Only the owner, staff and DJs can enter."
                    : "Only the owner and staff can enter."
            : community.Closed
                ? "Come back when they open again."
                : "";

    /// <summary>The people of a group for its members: who is in voice in the channels they can enter.</summary>
    private void DrawInVoice(CommunityView community)
    {
        var inVoice = community
            .Channels.SelectMany(c => c.Inside.Select(p => (Person: p, Where: c.Name)))
            .OrderBy(x =>
                x.Person.Owner ? 0
                : x.Person.Staff ? 1
                : 2
            )
            .ThenBy(x => x.Person.Name, StringComparer.Ordinal)
            .ToList();
        if (inVoice.Count == 0)
            Theme.Words("Nobody is in voice in the channels you can enter.", Theme.Dim);
        var twins = Who.Twins(inVoice.Select(x => x.Person.Name));
        Theme.Rows(inVoice.Count, (n, at, full) =>
        {
            var ((person, channelName), height) = (inVoice[n], Theme.RowHigh);
            var (name, own) = (Who.In(twins, person.Name), shared.IdOf(person.Look));
            ImGui.PushID(person.Id);
            if (
                Theme.Words2(
                    "member " + person.Name,
                    at + new Vector2(Theme.Px(2), Theme.Px(5)),
                    full - Theme.Px(4),
                    height - Theme.Px(10),
                    name,
                    own == null ? $"In {channelName}" : $"{name} \u00b7 In {channelName}",
                    marks: spot => Marks.Draw(spot, person, Theme.High(Size.Normal), community),
                    marksWide: Marks.Wide(person, community),
                    own: own,
                    player: person.Name
                )
            )
                shared.Card.Show(person.Name, person.Id);
            if (person.Name != voice.CharacterName && Theme.RightClicked(at, new(full, height)))
                shared.OpenMenu(m => shared.Menus.Person(m, person.Name, community.Id, person.Id));
            ImGui.PopID();
        });
        Theme.Gap(12);
        Theme.Hint("Only the owner and staff see everyone who is in this group.");
    }

    /// <summary>How high the line with the way back is, without the gap below it.</summary>
    internal static float BackHigh => Theme.High(Size.Normal) + Theme.Px(6);

    private static readonly Vector4 onPicture = Palette.Hex(0x0b1127);

    /// <summary>The way back to a list. Over: it lies on a picture, so it is white on something dark.</summary>
    public static bool Back(string id, string text, bool over = false)
    {
        var (left, right) = over ? (Theme.Px(6), Theme.Px(12)) : (0, Theme.Px(6));
        var size = new Vector2(left + Theme.Px(20 + 6) + Theme.Wide(text) + right, BackHigh);
        var clicked = Theme.Hit(id, size);
        Unsaved.Way();
        var (at, hovered) = (ImGui.GetItemRectMin(), ImGui.IsItemHovered());
        var color =
            over ? Theme.White
            : hovered ? Theme.Text
            : Theme.Dim;
        if (over)
            ImGui
                .GetWindowDrawList()
                .AddRectFilled(at, at + size, Theme.U32(onPicture with { W = hovered ? 0.9f : 0.72f }), size.Y / 2);
        at.X += left;
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Back,
            at + new Vector2(0, (Theme.High(Size.Normal) + Theme.Px(6) - Theme.Px(20)) / 2),
            Theme.Px(20),
            color
        );
        Theme.Put(at + new Vector2(Theme.Px(26), Theme.Px(3)), text, color);
        Theme.Gap(Theme.Narrow ? 2 : 8);
        return clicked;
    }

    /// <summary>The code, for everybody but the owner, who has it under Manage.</summary>
    private void DrawCode(CommunityView community)
    {
        var text = $"Code: {community.Code}{(community.Open ? "" : ". Nobody new can join right now.")}";
        Theme.Put(ImGui.GetCursorScreenPos(), Theme.Cut(text, Theme.Room, Size.Small), Theme.Dim, Size.Small);
        ImGui.Dummy(new(MathF.Min(Theme.Room, Theme.Wide(text, Size.Small)), Theme.High(Size.Small)));
        Theme.Beside(Theme.Wide("Copy", Size.Small), 14);
        if (Theme.Link("copy-code", "Copy"))
            shared.Actions.Copy(community.Code, "Code copied.");
        Theme.Gap(12);
    }

    private (string Code, UndoResult? Undone) lastGiven = ("", null);

    /// <summary>What has just come for this community: a recovery code to save, and the result of an undo.</summary>
    private void DrawGiven(CommunityView community, VoiceStatus status)
    {
        // Shown at the top, while its button is further down: the page scrolls up when it comes.
        var given = (
            Code: status.Communities.Recovery.CommunityId == community.Id ? status.Communities.Recovery.Code : "",
            Undone: status.Communities.Undone?.CommunityId == community.Id ? status.Communities.Undone : null
        );
        if (
            (given.Code != "" && given.Code != lastGiven.Code)
            || (given.Undone != null && given.Undone != lastGiven.Undone)
        )
            ImGui.SetScrollY(0);
        lastGiven = given;
        if (status.Communities.Recovery is var (communityId, newCode) && communityId == community.Id)
        {
            Theme.Box(Theme.Gold);
            Theme.BoxHead("Save this recovery code somewhere safe", Theme.Gold);
            Theme.Words(
                $"It is shown only now, and it is the only way to get your {noun} back if this PC loses its settings, or if somebody gets into your account and takes it. Whoever has it can take the {noun}."
            );
            Theme.Gap(6);
            Theme.Words(newCode, Theme.Gold);
            Theme.Gap(10);
            if (Theme.Button("copy-recovery", "Copy", Kind.Go))
                shared.Actions.Copy(newCode, "Recovery code copied. Now save it somewhere.");
            Theme.Beside(Theme.ButtonWide("I saved it"));
            if (Theme.Button("saved-recovery", "I saved it"))
                voice.Communities.DismissRecovery();
            Theme.EndBox();
        }
        if (status.Communities.Undone is { } undone && undone.CommunityId == community.Id)
            history.DrawResult(undone, community);
    }

    /// <summary>Staff have muted us here for a while: how much of that is left.</summary>
    private void DrawTimedOut(CommunityView community, VoiceStatus status, Destination.Channel? here)
    {
        // while we are in voice here the connection says so first, and our list of venues can be behind
        var (muted, deafened, until) =
            here != null && status.Channel.State == VoiceState.Connected
                ? (status.StaffMuted, status.StaffDeafened, status.MutedUntil)
                : (community.Me.StaffMuted, community.Me.StaffDeafened, community.Me.MutedUntil);
        if (muted && !deafened && TimedMute.Left(voice, until) is { Length: > 0 } left)
            Theme.Offer(
                Texts.TimedOut(community.Name, left),
                "Nobody here hears you. Nearby, party and calls still work.",
                [],
                Theme.Red
            );
    }

    /// <summary>Guests ask for staff, and staff see who needs them and where.</summary>
    private void DrawHelp(CommunityView community)
    {
        // they appear by themselves, so a click right then doesn't count
        var seen = helpGlance.Seen(
            community.Help.Count == 0 ? null : string.Join(' ', community.Help.Select(request => request.Id))
        );
        // Unanswered ones first, the longest waiting on top, then those we go to ourselves.
        const int MostShown = 5;
        IReadOnlyList<HelpAsked> requests =
            community.Help.Count < 2
                ? community.Help
                :
                [
                    .. community.Help.OrderBy(request =>
                        request.Staff == "" ? 0
                        : request.Own ? 1
                        : 2
                    ),
                ];
        foreach (var request in requests.Take(MostShown))
        {
            var where =
                (request.Channel == "" ? "Not in a channel right now" : $"In {request.Channel}")
                + (
                    request.Own ? " \u00b7 You're on your way"
                    : request.Staff == "" ? ""
                    : $" \u00b7 {Who.Name(request.Staff)} is on the way"
                );
            (string, string, Kind, bool) done = ("done " + request.Name, "Done", Kind.Plain, seen);
            var picked = Theme.Offer(
                $"{Who.Name(request.Name)} needs staff",
                where,
                request.Staff == "" ? [("coming " + request.Name, "On my way", Kind.Go, seen), done] : [done],
                Theme.Red
            );
            if (picked == 0 && request.Staff == "")
                voice.Communities.OnMyWay(community, request);
            else if (picked >= 0)
                voice.Communities.HelpDone(community, request);
        }
        if (requests.Skip(MostShown).Count(request => request.Staff == "") is > 0 and var hidden)
        {
            Theme.Hint(hidden == 1 ? "1 more needs staff." : $"{hidden} more need staff.");
            Theme.Gap(10);
        }
        if (community.IsGroup || IsStaff(community.Me) || community.Closed)
            return;
        if (community.Asked is { } asked)
        {
            (confirmingHelp, helpSentUntil) = (false, 0);
            var unanswered = asked.Staff == "";
            if (
                Theme.Offer(
                    unanswered ? "Staff have been asked" : $"{Who.Name(asked.Staff)} is on the way",
                    unanswered ? "You'll see it here when someone answers."
                        : asked.Owner ? "Owner"
                        : "Staff",
                    [(unanswered ? "ask-cancel" : "ask-done", unanswered ? "Cancel" : "Done", Kind.Plain, true)]
                ) == 0
            )
                voice.Communities.CancelAsk(community);
        }
        else if (Environment.TickCount64 <= helpSentUntil)
            Theme.Offer(
                "Staff have been asked",
                "You'll see it here when someone answers.",
                [("ask-cancel", "Cancel", Kind.Plain, false)]
            );
        else if (confirmingHelp)
        {
            var picked = Theme.Offer(
                "Ask staff for help?",
                "They see your name and which channel you're in. Other guests don't.",
                [("ask-staff", "Ask staff", Kind.Go, !sendingHelp), ("ask-no", "Cancel", Kind.Plain, true)]
            );
            if (picked == 1)
                confirmingHelp = false;
            if (picked != 0)
                return;
            sendingHelp = true;
            _ = voice
                .Communities.AskStaff(community)
                .ContinueWith(
                    task =>
                        (sendingHelp, confirmingHelp, helpSentUntil) = (
                            false,
                            false,
                            task is { IsCompletedSuccessfully: true, Result: null } ? Environment.TickCount64 + 3000 : 0
                        ),
                    TaskScheduler.Default
                );
        }
    }

    private void DrawTabs((Tab Tab, string Name)[] tabs, bool help)
    {
        const string GetStaff = "Get staff";
        var (at, room, padding, height) = (
            ImGui.GetCursorScreenPos(),
            Theme.Room,
            Theme.Px(Theme.Narrow ? 8 : 13),
            Theme.High(Size.Normal) + Theme.Px(19)
        );
        var tabsRoom = help ? room - Theme.Wide(GetStaff) - Theme.Px(18 + 6 + 8) : room;
        // In a narrow window the tabs stand closer together, and if that isn't enough, they get smaller.
        var (namesWidth, size) = (tabs.Sum(t => Theme.Wide(t.Name)), Size.Normal);
        if (namesWidth + 2 * padding * tabs.Length > tabsRoom)
        {
            foreach (var smaller in (ReadOnlySpan<Size>)[Size.Small, Size.Tiny])
                if (namesWidth + 2 * Theme.Px(3) * tabs.Length > tabsRoom)
                    (namesWidth, size) = (tabs.Sum(t => Theme.Wide(t.Name, smaller)), smaller);
            padding = Math.Clamp(MathF.Floor((tabsRoom - namesWidth) / 2 / tabs.Length), 1, padding);
        }
        var x = at.X;
        Theme.Rule(at + new Vector2(0, height), room);
        foreach (var (item, title) in tabs)
        {
            var width = Theme.Wide(title, size) + 2 * padding;
            ImGui.SetCursorScreenPos(new(x, at.Y));
            if (Theme.Hit("tab-" + item, new(width, height)))
                GoTab(item);
            if (tab != item)
                Unsaved.Way();
            Theme.Put(
                new(x + padding, at.Y + Theme.Px(8) + (Theme.High(Size.Normal) - Theme.High(size)) / 2),
                title,
                tab == item || ImGui.IsItemHovered() ? Theme.Text : Theme.Dim,
                size
            );
            if (tab == item)
                ImGui
                    .GetWindowDrawList()
                    .AddRectFilled(
                        new(x, at.Y + height - Theme.Px(2)),
                        new(x + width, at.Y + height + Theme.Px(1)),
                        Theme.U32(Theme.Gold)
                    );
            x += width + Theme.Px(Theme.Narrow ? 0 : 4);
        }
        if (toTop)
            ImGui.SetScrollY(0);
        toTop = false;
        if (help)
        {
            var helpAt = new Vector2(at.X + room - Theme.Wide(GetStaff, size) - Theme.Px(18 + 6 + 8), at.Y);
            ImGui.SetCursorScreenPos(helpAt);
            if (Theme.Hit("get-staff", new(at.X + room - helpAt.X, height)))
                confirmingHelp = true;
            var color = ImGui.IsItemHovered() ? Theme.Text : Theme.Gold;
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Hand,
                helpAt + new Vector2(Theme.Px(4), (height - Theme.Px(18)) / 2),
                Theme.Px(18),
                color
            );
            Theme.Put(
                helpAt
                    + new Vector2(Theme.Px(4 + 18 + 6), Theme.Px(8) + (Theme.High(Size.Normal) - Theme.High(size)) / 2),
                GetStaff,
                color,
                size
            );
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(room, height + 1));
        Theme.Gap(Theme.Narrow ? 8 : 14);
    }

    internal static Task Then(Task<string?> request, Action onSuccess) =>
        request.ContinueWith(
            task =>
            {
                if (task is { IsCompletedSuccessfully: true, Result: null })
                    onSuccess();
            },
            TaskScheduler.Default
        );
}
