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
/// The channels of a community: who can enter and see them, who is inside, and how the owner and staff change them.
/// </summary>
internal sealed partial class CommunityPage
{
    private static string LockName(ChannelAccess access) =>
        access switch
        {
            ChannelAccess.Password => "Needs a password",
            ChannelAccess.Chosen => "Chosen people",
            ChannelAccess.Vips => "VIPs only",
            ChannelAccess.Staff => "Staff only",
            _ => "",
        };

    /// <summary>The same for the middle of a sentence.</summary>
    private static string LockNameInText(ChannelAccess access) =>
        access == ChannelAccess.Vips ? LockName(access) : LockName(access).ToLowerInvariant();

    /// <summary>By <see cref="ChannelAccess"/>, for the list of who can enter.</summary>
    private static readonly string[] accessNames =
    [
        "Everyone",
        "People with a password",
        "Chosen people",
        "VIPs",
        "Staff only",
    ];

    private static readonly ChannelAccess[] locks = [ChannelAccess.Password, ChannelAccess.Vips, ChannelAccess.Staff];

    private void DrawChannels(CommunityView community, VoiceStatus status, Destination.Channel? here)
    {
        if (here != null)
            PeoplePages.OnlyParty(shared);
        // Why we didn't get in, or were removed.
        if (
            Texts.State(status.Channel) is { Length: > 0 } state
            && (here != null || (status.Channel.Where == null && status.Channel.Error != null))
        )
        {
            Theme.Hint(state, status.Channel.Error != null ? Theme.Off : Theme.Gold);
            Theme.Gap(10);
        }
        // no longer staff, or somebody has deleted it
        if (editedChannelId != null && (!community.Me.Trusted || Edited(community) == null))
            CloseEdit();
        foreach (var channel in community.Channels)
        {
            ImGui.PushID(channel.Id);
            var top = ImGui.GetCursorScreenPos();
            DrawChannel(community, channel, status, here?.ChannelId == channel.Id);
            DropOn(channel, top);
            ImGui.PopID();
        }
        UpdateDrag(community);
        Theme.Rule(ImGui.GetCursorScreenPos(), Theme.Room);
        if (!community.Me.Trusted)
            return;
        Theme.Gap(14);
        if (community.Channels.Count(c => !c.Visit) < 20)
        {
            DrawAdd(community);
            Theme.Gap(10);
        }
        if (!community.IsGroup)
            DrawDoor(community); // only a venue closes for the night
    }

    private void DrawAdd(CommunityView community)
    {
        if (adding is { IsCompleted: true } answer)
        {
            adding = null;
            // an error is shown above the voice bar, and what was typed stays
            if (answer is { IsCompletedSuccessfully: true, Result: null })
                (channelName, addingChannel) = ("", false);
        }
        if (!addingChannel)
        {
            if (Theme.Button("add-channel", "Add a channel"))
                (addingChannel, channelName) = (true, "");
            return;
        }
        var top = ImGui.GetCursorScreenPos();
        if (Theme.Ask("channel-name", "Name of the new channel", ref channelName, 40, "Add", adding == null))
            adding = voice.Communities.AddChannel(community, channelName);
        if (besideNew.Closes("new", top, stays: adding != null))
            (channelName, addingChannel) = ("", false);
    }

    // ---- what was changed and not saved ----

    private ChannelView? Edited(CommunityView community) =>
        community.Channels.FirstOrDefault(channel => channel.Id == editedChannelId);

    private void CloseEdit() =>
        (editedChannelId, editSection, password, typedName, channelRename, changing, ticked) = (
            null,
            "",
            "",
            "",
            "",
            null,
            null
        );

    private bool NewName(ChannelView channel) =>
        editSection == "rename" && channelRename.Trim() is { Length: > 0 } name && name != channel.Name;

    private bool NewPassword(ChannelView channel) =>
        password.Trim() != "" && (editSection == "password" || channel.Access == ChannelAccess.Password);

    public bool Saving => changing is { IsCompleted: false };

    public bool Changed =>
        !Saving
        && editedChannelId != null
        && Shown(shared.Now) is { } community
        && Edited(community) is { } channel
        && (NewName(channel) || NewPassword(channel));

    public bool Save()
    {
        if (Shown(shared.Now) is not { } community || Edited(community) is not { } channel)
            return false;
        var (name, word) = (NewName(channel), NewPassword(channel));
        changing = Task.WhenAll(
            name ? Rename(community, channel) : Task.CompletedTask,
            word ? SetPassword(community, channel) : Task.CompletedTask
        );
        return true;
    }

    public void Leave()
    {
        CloseEdit();
        (addingChannel, channelName, adding, passwordChannelId, askedDoor) = (false, "", null, null, null);
    }

    private Task Rename(CommunityView community, ChannelView channel) =>
        Then(voice.Communities.RenameChannel(community, channel, channelRename), () =>
        {
            if (editedChannelId == channel.Id && editSection == "rename")
                editSection = "";
        });

    private Task SetPassword(CommunityView community, ChannelView channel) =>
        Then(voice.Communities.SetAccess(community, channel, ChannelAccess.Password, password), () =>
        {
            // unless another channel is edited by now
            if (editedChannelId == channel.Id)
                password = "";
            shared.Say("Password set.");
        });

    // ---- for the night ----

    private static readonly string[] doors = ["Open", "VIPs only", "Closed"];

    /// <summary>
    /// Who gets into the venue right now, for its staff to choose. Whatever sends people out of voice is asked about
    /// first. Without <see cref="ServerFeatures.VipNights"/> it is only a button to close.
    /// </summary>
    private void DrawDoor(CommunityView community)
    {
        var hasNights = voice.Features >= ServerFeatures.VipNights;
        if (askedDoor <= community.Door || (askedDoor == Door.VipsOnly && !hasNights))
            askedDoor = null; // somebody else has done it meanwhile, or this server can't do it
        if (hasNights)
        {
            var width = Theme.Opt("Tonight", "", Theme.SegWide(doors));
            if (Theme.Seg("door", doors, (int)community.Door, width) is >= 0 and var picked)
            {
                (askedDoor, framesToScroll) = ((Door)picked > community.Door ? (Door)picked : null, 4);
                if ((Door)picked < community.Door)
                    SetDoor(community, (Door)picked);
            }
            Theme.Done();
        }
        else if (community.Closed)
            return;
        else if (askedDoor == null)
        {
            if (Theme.Button("close-venue", "Close for the night"))
                (askedDoor, framesToScroll) = (Door.Closed, 4);
            return;
        }
        if (askedDoor is not { } asked)
            return;
        var forVips = asked == Door.VipsOnly;
        Theme.Gap(6);
        Theme.Box();
        Theme.BoxHead(forVips ? "VIPs only?" : "Close for the night?");
        Theme.Words(
            forVips ? "Everyone who isn't a VIP, a DJ or staff leaves voice. Nobody is removed from the venue."
                : DjsAreStaff
                    ? "Music fades out, guests leave voice and every channel is locked. Nobody is removed from the venue."
                : "Music fades out, everyone but staff leaves voice and every channel is locked. Nobody is removed from the venue.",
            Theme.Dim
        );
        Theme.Gap(10);
        if (Theme.Button("close-yes", forVips ? "VIPs only" : "Close the venue", Kind.Go))
        {
            SetDoor(community, asked);
            askedDoor = null;
        }
        Theme.Beside(Theme.ButtonWide("Cancel"));
        if (Theme.Button("close-no", "Cancel"))
            askedDoor = null;
        Theme.EndBox();
        if (framesToScroll-- <= 0)
            return;
        var below = ImGui.GetCursorScreenPos().Y - ImGui.GetWindowPos().Y - ImGui.GetWindowHeight();
        if (below > 0)
            ImGui.SetScrollY(ImGui.GetScrollY() + below);
    }

    private void SetDoor(CommunityView community, Door door)
    {
        if (door == Door.VipsOnly)
            voice.Communities.CloseButForVips(community);
        else
            voice.Communities.Close(community, door == Door.Closed);
    }

    /// <summary>
    /// The access that counts now: while a venue is closed for the night only staff can enter, and while it is for VIPs
    /// only, nobody else can enter a channel that is open.
    /// </summary>
    private static ChannelAccess AccessNow(CommunityView community, ChannelView channel) =>
        community.Door switch
        {
            Door.Closed => ChannelAccess.Staff,
            Door.VipsOnly when channel.Access == ChannelAccess.Open => ChannelAccess.Vips,
            _ => channel.Access,
        };

    private void DrawChannel(CommunityView community, ChannelView channel, VoiceStatus status, bool here)
    {
        var access = AccessNow(community, channel);
        var (staff, locked) = (community.Me.Trusted && !channel.Visit, access != ChannelAccess.Open);
        var (at, full, rowHeight, compact) = (
            ImGui.GetCursorScreenPos(),
            Theme.Room,
            Theme.RowHigh,
            Theme.Narrow && community.Me.Trusted
        );
        Theme.Rule(at, full);
        ImGui.Dummy(new(full, rowHeight));
        var below = ImGui.GetCursorScreenPos();

        // Every channel can be unfolded. The one we are in is unfolded by itself.
        var isUnfolded = unfolded.GetValueOrDefault(channel.Id, here);

        // From the right: enter or leave, eye, lock, edit. In a narrow window the first is only an icon, and the last
        // is only there while the channel is unfolded, so that there is room for the name.
        var gap = Theme.Px(Theme.Narrow ? 4 : 8);
        var right = at.X + full - Theme.Px(2);

        void Place(float width, float height = 38)
        {
            right -= width;
            ImGui.SetCursorScreenPos(new(right, at.Y + (rowHeight - Theme.Px(height)) / 2));
        }

        var action = here ? "Leave" : "Enter";
        var possible = here || channel.CanEnter || access == ChannelAccess.Password;
        var doorWidth = compact ? Theme.Px(27) : MathF.Max(Theme.ButtonWide("Leave"), Theme.ButtonWide("Enter"));
        var door = (here ? "leave " : "enter ") + channel.Name;
        var doorTip =
            !possible ? (community.Closed ? Texts.Shut(community.Door) : LockName(access)) + "."
            : compact ? $"{action} {channel.Name}"
            : "";
        Place(doorWidth, compact ? 34 : 38);
        if (Theme.RightClicked(at, new(full, rowHeight)))
            shared.OpenMenu(m => ChannelMenu(m, community.Id, channel.Id));
        if (
            compact
                ? Theme.Ico(door, here ? Icon.Leave : Icon.Enter, Theme.Text, doorTip, 27, enabled: possible)
                : Theme.Button(door, action, enabled: possible, tip: doorTip, width: doorWidth)
        )
        {
            if (here)
                voice.LeaveChannel();
            else
                Enter(community, channel);
        }
        if (passwordChannelId == channel.Id)
            besidePassword.Opener();
        right -= compact ? 0 : gap; // the icons stand right beside each other
        if (staff)
        {
            Place(Theme.Px(compact ? 27 : 30), 34);
            if (
                Theme.Ico(
                    "eye " + channel.Name,
                    channel.Hidden ? Icon.EyeOff : Icon.Eye,
                    channel.Hidden ? Theme.Red : Theme.Text,
                    channel.Hidden
                        ? $"{WhoSees(community, channel)}. Click to show it to everyone."
                        : "Everyone here can see this. Click to hide it.",
                    compact ? 27 : 30
                )
            )
                ToggleHidden(community, channel);
            if (editedChannelId == channel.Id)
                besideEdit.Opener(); // its box stays open and shows what has changed
            Place(Theme.Px(compact ? 27 : 30), 34);
            if (
                Theme.Ico(
                    "lock " + channel.Name,
                    locked ? Icon.Lock : Icon.Unlock,
                    locked ? Theme.Red : Theme.Text,
                    community.Closed
                            ? $"{Texts.Shut(community.Door)}. When it opens: {(channel.Access == ChannelAccess.Open ? "everyone here can enter" : LockNameInText(channel.Access))}. Click to change that."
                        : locked ? $"Locked: {LockNameInText(access)}. Click to unlock it for everyone."
                        : "Unlocked: everyone here can enter. Click to lock it.",
                    compact ? 27 : 30
                )
            )
            {
                if (community.Closed)
                    ToggleEdit(channel);
                else
                    ToggleLock(community, channel);
            }
            if (editedChannelId == channel.Id)
                besideEdit.Opener();
            if (!compact)
                using (Theme.Tools(at, new(full, rowHeight)))
                    Pencil();
            else if (isUnfolded)
                Pencil();

            void Pencil()
            {
                Place(Theme.Px(compact ? 27 : 30), 34);
                if (Theme.Ico("edit " + channel.Name, Icon.Pen, Theme.Text, "Edit channel", compact ? 27 : 30))
                    ToggleEdit(channel);
                if (editedChannelId == channel.Id)
                    besideEdit.Opener();
            }
        }
        else if (locked)
        {
            Place(Theme.Px(30), 34);
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Lock,
                new(right + Theme.Px(4.5f), at.Y + (rowHeight - Theme.Px(21)) / 2),
                Theme.Px(21),
                Theme.Red
            );
            Theme.TipHere(new(right, at.Y), new(Theme.Px(30), rowHeight), $"Locked: {LockNameInText(access)}");
        }

        isUnfolded = unfolded.GetValueOrDefault(channel.Id, here); // the pencil unfolds it
        var count = channel.Count == 1 ? "1 person" : $"{channel.Count} people";
        var details = $"{(here ? "You are here \u00b7 " : "")}{count}{(locked ? " \u00b7 " + LockName(access) : "")}";
        var left = at.X + Theme.Px(2 + 20 + (Theme.Narrow ? 5 : 8));
        ImGui.SetCursorScreenPos(new(at.X, at.Y + Theme.Px(5)));
        if (Theme.Hit("fold " + channel.Name, new(left - at.X, rowHeight - Theme.Px(10))))
            isUnfolded = unfolded[channel.Id] = !isUnfolded;
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Go,
            new(at.X + Theme.Px(2), at.Y + (rowHeight - Theme.Px(20)) / 2),
            Theme.Px(20),
            isUnfolded ? Theme.Gold : Theme.Dim,
            turn: isUnfolded ? MathF.PI / 2 : 0
        );
        if (
            Theme.Words2(
                "channel " + channel.Name,
                new(left, at.Y + Theme.Px(5)),
                right - gap - left,
                rowHeight - Theme.Px(10),
                channel.Name,
                details,
                arrow: false,
                tail: channel.Hidden ? $" \u00b7 {WhoSees(community, channel)}" : "",
                tailColor: Theme.Red
            )
        )
            isUnfolded = unfolded[channel.Id] = !isUnfolded;
        // folding a channel also closes its edit box and clears what was typed there
        if (!isUnfolded && editedChannelId == channel.Id)
            CloseEdit();

        ImGui.SetCursorScreenPos(below);
        if (passwordChannelId == channel.Id && !here)
        {
            if (
                Theme.Ask(
                    "channel-password",
                    "Password",
                    ref password,
                    64,
                    "Enter",
                    flags: ImGuiInputTextFlags.Password
                )
            )
            {
                voice.JoinChannel(community, channel, password);
                (passwordChannelId, password) = (null, "");
            }
            else if (besidePassword.Closes(channel.Id, below))
                (passwordChannelId, password) = (null, "");
            Theme.Gap(12);
        }
        if (isUnfolded)
            DrawInside(community, channel, status, here);
        if (!staff || editedChannelId != channel.Id)
            return;
        var top = ImGui.GetCursorScreenPos();
        DrawEdit(community, channel);
        // a press on another tab or page asks first if something was changed
        if (
            besideEdit.Closes(channel.Id, top, stays: Saving || shared.Unsaved.WillAsk)
            && editedChannelId == channel.Id
        )
            CloseEdit();
    }

    private void ToggleEdit(ChannelView channel)
    {
        (passwordChannelId, changing) = (null, null);
        (editedChannelId, editSection, channelRename, typedName, password) = (
            editedChannelId == channel.Id ? null : channel.Id,
            "",
            channel.Name,
            "",
            ""
        );
        ticked = null;
        if (editedChannelId != null)
            unfolded[channel.Id] = true;
    }

    private void Enter(CommunityView community, ChannelView channel)
    {
        if (channel.CanEnter)
            voice.JoinChannel(community, channel);
        else
            (passwordChannelId, password) = (passwordChannelId == channel.Id ? null : channel.Id, "");
    }

    /// <summary>Opens the page of a community with the password box of one of its channels.</summary>
    public void AskPassword(string communityId, string channelId)
    {
        Show(communityId, (int)Tab.Channels);
        (passwordChannelId, password) = (channelId, "");
    }

    // ---- who can see it ----

    /// <summary>For a hidden channel, in red in its row: who sees it, or from whom it is hidden.</summary>
    private string WhoSees(CommunityView community, ChannelView channel) =>
        voice.Features >= ServerFeatures.ChannelSight
            ? Texts.SeenBy(channel, community.Me.Owner)
            : $"Hidden from {Texts.Guests(community)}";

    // What was ticked counts at once. The new list comes a moment later, and until then the page shows this.
    private ChannelSight? ticked;
    private Task<string?>? ticking;
    private long tickedAt;
    private const int TickedMs = 3000;

    private bool namesOpen; // the list of people is, and may still be empty
    private string nameSearch = "";

    /// <summary>
    /// Who can still see it while it is hidden. Now: as the server says. Whoever can't any more and is in there stays
    /// until they leave.
    /// </summary>
    private void DrawSight(CommunityView community, ChannelView channel, ChannelSight now)
    {
        if (
            ticked != null
            && (
                ticked.Same(now)
                || Environment.TickCount64 - tickedAt > TickedMs
                || ticking is { IsCompleted: true } and not { IsCompletedSuccessfully: true, Result: null }
            )
        )
            ticked = null;
        var seen = ticked ?? now;

        void Let(ChannelSight next) =>
            (ticked, tickedAt, ticking) = (
                next,
                Environment.TickCount64,
                voice.Communities.SetSight(community, channel, next)
            );

        var seers = Texts.Seers(seen, seen.People.Count);
        var width = Theme.Opt("Who can still see it", "", MathF.Min(Theme.Px(230), Theme.Room), line: false);
        if (!Theme.Ticks("sight", seers == "" ? "Only the owner" : char.ToUpperInvariant(seers[0]) + seers[1..], width))
        {
            (namesOpen, nameSearch) = (false, "");
            Theme.Done();
            return;
        }
        if (!community.IsGroup)
        {
            if (Tick("sees-vips", "VIPs", seen.Vips))
                Let(seen with { Vips = !seen.Vips });
            if (Tick("sees-djs", "DJs", seen.Djs))
                Let(seen with { Djs = !seen.Djs });
        }
        if (
            Tick(
                "sees-staff",
                "Staff",
                seen.Staff,
                enabled: community.Me.Owner,
                tip: community.Me.Owner ? "" : "Only the owner can change that."
            )
        )
            Let(seen with { Staff = !seen.Staff });
        namesOpen |= seen.People.Count > 0;
        if (Tick("sees-people", "Certain people", namesOpen))
        {
            namesOpen = !namesOpen;
            if (!namesOpen && seen.People.Count > 0)
                Let(seen with { People = [] });
        }
        if (namesOpen)
        {
            ImGui.Indent(Theme.Px(12));
            var people = community.People.Where(p => !p.Owner && !(p.Trusted && seen.Staff)).ToList();
            if (people.Count == 0)
                Theme.Hint($"Nobody else is in this {Texts.Noun(community)} yet.");
            else if (people.Count > MostNames)
            {
                Theme.Input("sees-search", "Search", ref nameSearch, 40, Theme.Room);
                Theme.Gap(4);
                var word = nameSearch.Trim();
                people = [.. people.Where(p => Who.Full(p.Name).Contains(word, StringComparison.OrdinalIgnoreCase))];
                if (people.Count == 0)
                    Theme.Hint("Nobody here has that name.");
            }
            if (Picked("seers", people, seen.People) is { } picks)
                Let(seen with { People = [.. picks] });
            ImGui.Unindent(Theme.Px(12));
        }
        Theme.Gap(4);
        Theme.Hint("The owner always sees it.");
        Theme.Gap(4);
        Theme.EndTicks();
        Theme.Done();
    }

    /// <summary>
    /// Who can enter. Only while it is locked, because the padlock in its row says the rest. While the venue is closed
    /// that one shows something else, so then the channel is unlocked and locked here.
    /// </summary>
    private void DrawLock(CommunityView community, ChannelView channel, bool line)
    {
        if (editSection == "password" && channel.Access == ChannelAccess.Password)
            editSection = ""; // the password was set
        var access = editSection == "password" ? ChannelAccess.Password : channel.Access;
        if (access == ChannelAccess.Open && !community.Closed)
            return;
        var choices = locks.Where(a => a != ChannelAccess.Vips || !community.IsGroup).ToList();
        if (community.Closed)
            choices.Insert(0, ChannelAccess.Open);
        var width = Theme.Opt(
            "Who can enter",
            access is ChannelAccess.Open or ChannelAccess.Staff ? "" : "Staff can always enter.",
            MathF.Min(Theme.Px(230), Theme.Room),
            line: line
        );
        var picked = Theme.Pick(
            "access",
            [.. choices.Select(a => accessNames[(int)a])],
            accessNames[(int)access],
            width
        );
        Theme.Done();
        if (picked >= 0)
        {
            // The first password has to be typed before it counts. One that the channel had before does again at once.
            var next = choices[picked];
            var needsPassword = next == ChannelAccess.Password && channel.Access != next && channel.LockedAs != next;
            (editSection, password) = (needsPassword ? "password" : "", "");
            if (!needsPassword)
                voice.Communities.SetAccess(community, channel, next);
        }
        if (editSection != "password" && channel.Access != ChannelAccess.Password)
            return;
        if (Theme.Ask("new-password", "Type a new password", ref password, 64, "Set password"))
            changing = SetPassword(community, channel);
        if (editSection == "password")
        {
            Theme.Gap(4);
            Theme.Hint("People already inside stay.");
        }
        Theme.Gap(12);
    }

    /// <summary>A line with a box to tick. All of it can be clicked.</summary>
    private static bool Tick(string id, string text, bool on, bool enabled = true, string tip = "")
    {
        var (at, room) = (ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail().X);
        var hit = Theme.Hit(id, new(room, Theme.Px(38)), enabled);
        Theme.Tip(tip);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(
            at + new Vector2(Theme.Px(2), Theme.Px(9)),
            at + new Vector2(Theme.Px(22), Theme.Px(29)),
            Theme.U32(on ? Theme.SwitchOn : Theme.Track),
            Theme.Px(5)
        );
        if (on)
            Icons.Draw(draw, Icon.Ok, at + new Vector2(Theme.Px(4), Theme.Px(11)), Theme.Px(16), Theme.Text);
        Theme.Put(
            at + new Vector2(Theme.Px(32), (Theme.Px(38) - Theme.High(Size.Normal)) / 2),
            Theme.Cut(text, room - Theme.Px(40)),
            enabled ? Theme.Text : Theme.Dim
        );
        return hit;
    }

    /// <summary>
    /// A list of people to tick, some of them at a time. Gives all that are ticked from now on once somebody clicks,
    /// otherwise null.
    /// </summary>
    private static IEnumerable<string>? Picked(
        string id,
        IReadOnlyList<CommunityPerson> people,
        IReadOnlyList<string> on
    )
    {
        if (people.Count == 0)
            return null;
        IEnumerable<string>? next = null;
        if (ImGui.BeginChild(id, new(Theme.Room, Math.Min(people.Count, MostNames) * Theme.Px(38)), false))
            foreach (var person in people)
            {
                if (Theme.Seen == null && !ImGui.IsRectVisible(new(1, Theme.Px(38))))
                {
                    ImGui.Dummy(new(1, Theme.Px(38)));
                    continue;
                }
                var isOn = on.Contains(person.Id);
                ImGui.PushID(person.Id);
                if (Tick("choose " + person.Name, Who.Full(person.Name), isOn))
                    next = isOn ? on.Where(x => x != person.Id) : on.Append(person.Id);
                ImGui.PopID();
            }
        ImGui.EndChild();
        return next;
    }

    private const int MostNames = 6;

    /// <summary>
    /// Shows the channel to everybody, or hides it from whom it was hidden before. Whoever is inside stays.
    /// </summary>
    private void ToggleHidden(CommunityView community, ChannelView channel)
    {
        Then(voice.Communities.Hide(community, channel, !channel.Hidden), () =>
            shared.Say(
                channel.Hidden ? $"Everyone can see {channel.Name} now."
                : voice.Communities.HiddenFor is not { } seen ? $"{channel.Name} is hidden now."
                : Texts.Seers(seen, seen.People.Count) is { Length: > 0 } seers
                    ? $"Only {seers} can see {channel.Name} now."
                : $"Only you can see {channel.Name} now."
            )
        );
    }

    /// <summary>
    /// Opens the channel for everybody, or locks it the way it was locked before. Whoever is inside stays.
    /// </summary>
    private void ToggleLock(CommunityView community, ChannelView channel)
    {
        var locks = channel.Access == ChannelAccess.Open;
        Then(voice.Communities.Lock(community, channel, locks), () =>
            shared.Say(
                locks
                    ? $"{channel.Name} is locked: {LockNameInText(channel.LockedAs ?? ChannelAccess.Staff)}."
                    : $"{channel.Name} is open to everyone."
            )
        );
    }

    /// <summary>The same as the buttons in its row.</summary>
    private void ChannelMenu(Menu menu, string communityId, string channelId)
    {
        var status = shared.Now;
        if (
            status.Communities.List.FirstOrDefault(v => v.Id == communityId) is not { } community
            || community.Channels.FirstOrDefault(c => c.Id == channelId) is not { } channel
        )
            return;
        var locked = AccessNow(community, channel) != ChannelAccess.Open;
        menu.Head(channel.Name, locked ? LockName(AccessNow(community, channel)) : "Open to everyone");
        if (status.Channel.Where is Destination.Channel current && current.ChannelId == channel.Id)
            menu.Item("leave", "Leave", Icon.Leave, () => voice.LeaveChannel());
        else
            menu.Item(
                "enter",
                "Enter",
                Icon.Enter,
                () => Enter(community, channel),
                enabled: channel.CanEnter || AccessNow(community, channel) == ChannelAccess.Password
            );
        if (!community.Me.Trusted || channel.Visit)
            return;
        menu.Rule();
        if (!community.Closed)
            menu.Item(
                locked ? "unlock" : "lock",
                locked ? "Unlock" : "Lock",
                locked ? Icon.Lock : Icon.Unlock,
                () => ToggleLock(community, channel),
                locked ? Theme.Red : null
            );

        menu.Item(
            channel.Hidden ? "show" : "hide",
            channel.Hidden ? "Show to everyone" : "Hide",
            channel.Hidden ? Icon.EyeOff : Icon.Eye,
            () => ToggleHidden(community, channel),
            channel.Hidden ? Theme.Red : null
        );
        menu.Item("edit", "Edit", Icon.Cog, () =>
        {
            if (editedChannelId != channel.Id)
                ToggleEdit(channel);
        });
    }

    private readonly List<(string Name, CommunityPerson? Person, PeerView? Peer)> occupants = [];

    /// <summary>Who is in a channel, ourselves first. Names are only known for channels that we can enter.</summary>
    private void DrawInside(CommunityView community, ChannelView channel, VoiceStatus status, bool here)
    {
        var ownName = voice.CharacterName ?? "";
        occupants.Clear();
        if (channel.Inside.Count > 0)
        {
            var peers = here ? status.Channel.Peers.DistinctBy(p => p.Name).ToDictionary(p => p.Name) : null;
            foreach (var person in channel.Inside)
                occupants.Insert(
                    person.Name == ownName ? 0 : occupants.Count,
                    (person.Name, person, peers?.GetValueOrDefault(person.Name))
                );
        }
        else if (here)
        {
            occupants.Add((ownName, null, null));
            foreach (var peer in status.Channel.Peers)
                occupants.Add((peer.Name, null, peer));
        }
        var indent = Theme.Px(Theme.Tight ? 22 : 30);
        var (start, full) = (ImGui.GetCursorScreenPos() + new Vector2(indent, 0), Theme.Room - indent);
        if (occupants.Count == 0)
        {
            Theme.Put(
                start,
                Theme.Cut(
                    channel.Count > 0 ? "Names show once you can enter." : "Nobody is here right now.",
                    full,
                    Size.Small
                ),
                Theme.Dim,
                Size.Small
            );
            ImGui.Dummy(new(full, Theme.High(Size.Small)));
            Theme.Gap(12);
            return;
        }
        // Somebody can have several icons, and their name still has to be read beside them.
        var icons = 0f;
        foreach (var (_, person, _) in occupants)
            icons = MathF.Max(icons, Marks.Lasting(shared, person, community));
        var least = Theme.Txt(200) + MathF.Max(0, icons - Theme.Px(Marks.Step));
        var columns = Math.Max(1, (int)((full + Theme.Px(14)) / (least + Theme.Px(14))));
        var width = MathF.Floor((full - (columns - 1) * Theme.Px(14)) / columns);
        var (rowHeight, rows) = (Theme.Tall(32, 1), (occupants.Count + columns - 1) / columns);
        var twins = Who.Twins(occupants.Select(p => p.Name));

        void DrawOne(int i)
        {
            var (name, person, peer) = occupants[i];
            ImGui.PushID(person?.Id ?? name);
            DrawPerson(
                community,
                channel,
                status,
                name,
                name == ownName ? "You" : Who.In(twins, name),
                person,
                peer,
                start + new Vector2(i % columns * (width + Theme.Px(14)), i / columns * rowHeight),
                width
            );
            ImGui.PopID();
        }

        var (top, bottom) = (
            ImGui.GetWindowPos().Y - start.Y,
            ImGui.GetWindowPos().Y + ImGui.GetWindowHeight() - start.Y
        );
        var (first, last) =
            Theme.Seen != null
                ? (0, rows)
                : (Math.Clamp((int)(top / rowHeight), 0, rows), Math.Clamp((int)(bottom / rowHeight) + 1, 0, rows));
        var (begin, end) = (first * columns, Math.Min(last * columns, occupants.Count));
        for (var i = begin; i < end; i++)
            DrawOne(i);
        if (
            draggedPerson is { Person.Id: var heldId }
            && occupants.FindIndex(p => p.Person?.Id == heldId) is >= 0 and var heldIndex
            && (heldIndex < begin || heldIndex >= end)
        )
            DrawOne(heldIndex); // out of view, but still being dragged
        ImGui.SetCursorScreenPos(start with { X = start.X - indent });
        ImGui.Dummy(new(full + indent, rows * rowHeight));
        Theme.Gap(10);
    }

    private void DrawPerson(
        CommunityView community,
        ChannelView channel,
        VoiceStatus status,
        string player,
        string shownName,
        CommunityPerson? person,
        PeerView? peer,
        Vector2 at,
        float width
    )
    {
        var (draw, height, isMe) = (ImGui.GetWindowDrawList(), Theme.Tall(30, 1), shownName == "You");
        // Their roles here. Without a list of names only the owner and the DJs are known.
        var known =
            person == null
                ? isMe && community.Me.Owner
                    // our own rights would be more than what we show beside the crown
                    ? community.People.FirstOrDefault(p => p.Owner) ?? new CommunityPerson("", player, Owner: true)
                    : new CommunityPerson(
                        "",
                        player,
                        player == community.OwnerName,
                        isMe && community.Me.Trusted,
                        isMe
                            ? community.Me.Dj
                            : status.Stage is { } stage
                                && (stage.Dj == player || stage.OtherDjs.Any(x => x.Name == player))
                    )
                    {
                        Vip = isMe && community.Me.Vip,
                    }
                : community.People.FirstOrDefault(p => p.Id == person.Id) ?? person;
        // What staff did about them is known from the list of people, the connection or our own membership, whichever
        // comes first.
        var (staffMuted, staffDeafened) = (
            known.StaffMuted
                || person?.StaffMuted == true
                || peer?.StaffMuted == true
                || (isMe && community.Me.StaffMuted),
            known.StaffDeafened
                || person?.StaffDeafened == true
                || peer?.StaffDeafened == true
                || (isMe && community.Me.StaffDeafened)
        );
        if ((staffMuted, staffDeafened) != (known.StaffMuted, known.StaffDeafened))
            known = known with { StaffMuted = staffMuted, StaffDeafened = staffDeafened };
        // How much of a mute is left, if we know when it ends.
        var mutedUntil = Math.Max(known.MutedUntil, isMe ? community.Me.MutedUntil : person?.MutedUntil ?? 0);
        var timeLeft = staffMuted && !staffDeafened ? TimedMute.Left(voice, mutedUntil) : "";
        var timeWide = timeLeft == "" ? 0 : Theme.Wide(timeLeft, Size.Small) + Theme.Px(8);
        var (silenced, mayAct) = (staffMuted || staffDeafened, !isMe && person != null && MayAct(community, known));
        var isDragged = Dragging && mayAct && draggedPerson!.Person.Id == known.Id;
        if (isDragged)
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.4f);
        using var faded = new Theme.Veil(isDragged);
        if (!Dragging && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(at, at + new Vector2(width, height)))
            draw.AddRectFilled(at, at + new Vector2(width, height), Theme.U32(Theme.Up), Theme.Px(5));
        if (mayAct)
            PersonDots(known, player, at, height);
        var x = at.X + (mayAct ? Theme.Px(18) : 0);
        var mutedByUs = !isMe && peer != null && voice.IsMuted(player);
        var speaking =
            !silenced
            && (
                isMe
                    ? status.Speaking && status.Talk == Slot.Channel
                    : peer is { Speaking: true, Dead: false }
                        && !mutedByUs
                        && !shared.Deaf
                        && (!voice.OnlyParty || voice.InParty(player))
            );
        if (mutedByUs)
        {
            Icons.Draw(draw, Icon.VolumeOff, new(x, at.Y + (height - Theme.Px(15)) / 2), Theme.Px(15), Theme.Red);
            Theme.TipHere(new(x, at.Y), new(Theme.Px(16), height), "Muted by you.");
        }
        else
        {
            var dot = new Vector2(x + Theme.Px(7), at.Y + height / 2);
            var announces = isMe ? status.Stage is { Announcing: true } : status.Stage?.Announcer == player;
            if (speaking)
                new Talking(Slot.Channel, announces).Dot(dot);
            else
                Theme.Disc(dot, Theme.Px(5), Theme.Idle);
        }
        x += Theme.Px(15 + 8);
        var selfDeafened = !staffDeafened && (isMe ? shared.Deaf : peer?.Deafened == true);
        var staffIconsWidth =
            mayAct || !silenced ? 0
            : staffDeafened ? Theme.DeafWide
            : Theme.Px(19);
        // a dead player is quiet for us, and this says why
        var deadWidth = peer?.Dead == true ? Theme.Wide("Dead", Size.Small) + Theme.Px(6) : 0;
        var marksWide = Marks.Wide(known, community, shared);

        float ForName(bool tight, bool onlyEar) =>
            at.X
            + width
            - x
            - (mayAct ? 2 * Theme.Px(tight ? 26 : 28) : 0)
            - (marksWide > 0 ? marksWide + Theme.Px(4) : 0)
            - (selfDeafened ? (onlyEar ? Theme.EarWide : Theme.DeafWide) + Theme.Px(4) : 0)
            - (staffIconsWidth > 0 ? staffIconsWidth + Theme.Px(4) : 0);

        // Where hardly anything of the name would remain, the rest makes room. All of it is on their card as well.
        // First the crossed microphone, because whoever hears nobody can't talk either. Then the icons, from the end.
        var enough = Theme.Txt(50);
        var tight = Theme.Tight || ForName(false, false) < enough;
        var onlyEar = ForName(tight, false) < enough;
        while (marksWide > 0 && ForName(tight, onlyEar) < Theme.Wide("..."))
            marksWide = MathF.Max(0, marksWide - Theme.Px(Marks.Step));
        var nameRoom = ForName(tight, onlyEar);
        var toolSize = tight ? 26 : 28;
        var right = at.X + width - (mayAct ? 2 * Theme.Px(toolSize) : 0);
        // It stands where the tool is that only shows under the mouse, so that the name keeps its room.
        var timeOverTools = mayAct && timeWide <= Theme.Px(toolSize);
        // Either is left out if there is no room. The button's tip has the time.
        if (nameRoom - deadWidth < enough)
            deadWidth = 0;
        nameRoom -= deadWidth;
        if (!timeOverTools)
        {
            if (nameRoom - timeWide < enough)
                timeWide = 0;
            nameRoom -= timeWide;
        }
        var own = isMe ? null : shared.IdOf(person?.Look ?? peer?.Look);
        var cutName = own == null ? Theme.Cut(shownName, nameRoom) : shownName;
        var nameWidth = own == null ? Theme.Wide(cutName) : PersonName.Wide(player, own, most: nameRoom);
        ImGui.SetCursorScreenPos(new(x, at.Y));
        // no wider than the name, because the marks come right after it
        var clicked = Theme.Hit("inside " + player, new(MathF.Max(1, nameWidth), height));
        if (mayAct)
            DragHandle(known);
        if (clicked && draggedPerson is not { Started: true })
            shared.Card.Show(player, person?.Id);
        var hovered = ImGui.IsItemHovered() && !Dragging;
        if (hovered && own != null)
            Theme.ShowTip(PersonName.Tip(player, own));
        else if (hovered && !ReferenceEquals(cutName, shownName))
            Theme.ShowTip(shownName);
        if (!isMe && Theme.RightClicked(at, new(width, height)))
            shared.OpenMenu(m => shared.Menus.Person(m, player, community.Id, person?.Id));
        var y = at.Y + (height - Theme.High(Size.Normal)) / 2;
        if (own == null)
            Theme.Put(new(x, y), cutName, Theme.Text);
        else
            PersonName.Put(new(x, y), nameRoom, player, own, Theme.Text);
        if (hovered)
            draw.AddLine(
                new(x, y + Theme.High(Size.Normal) - Theme.Px(3)),
                new(x + nameWidth, y + Theme.High(Size.Normal) - Theme.Px(3)),
                Theme.U32(Theme.Text)
            );
        x += nameWidth + Theme.Px(4);
        x += Marks.Draw(new(x, at.Y), known, height, community, shared, marksWide);
        if (selfDeafened)
        {
            Theme.Deafened(
                player,
                new(x, at.Y),
                height,
                isMe ? "You're deafened: you can't hear or talk right now." : Texts.CantHear,
                onlyEar
            );
            x += (onlyEar ? Theme.EarWide : Theme.DeafWide) + Theme.Px(4);
        }
        if (staffIconsWidth > 0)
        {
            var iconAt = new Vector2(x, at.Y + MathF.Round((height - Theme.Px(19)) / 2));
            Icons.Draw(draw, Icon.MicOff, iconAt, Theme.Px(19), Theme.Red);
            if (staffDeafened)
                Icons.Draw(draw, Icon.EarOff, iconAt with { X = x + Theme.Px(19 + 3) }, Theme.Px(19), Theme.Red);
            Theme.TipHere(
                new(x, at.Y),
                new(staffIconsWidth, height),
                staffDeafened ? "Deafened by staff: can't hear or talk here" : "Muted by staff"
            );
            x += staffIconsWidth + Theme.Px(4);
        }

        void PutTime(float from) =>
            Theme.Put(new(from, at.Y + (height - Theme.High(Size.Small)) / 2), timeLeft, Theme.Red, Size.Small);

        if (timeWide > 0 && !timeOverTools)
        {
            PutTime(x);
            x += timeWide;
        }
        if (deadWidth > 0)
        {
            Theme.Put(
                new(x + Theme.Px(2), at.Y + (height - Theme.High(Size.Small)) / 2),
                "Dead",
                Theme.Dim,
                Size.Small
            );
            Theme.TipHere(new(x + Theme.Px(2), at.Y), new(deadWidth, height), Texts.QuietAsDead);
        }
        if (!mayAct)
            return;

        // An active one always shows, the others only while the mouse is on this line.
        bool Tool(string id, Icon icon, bool active, string tip)
        {
            ImGui.SetCursorScreenPos(new(right, at.Y + (height - Theme.Px(30)) / 2));
            right += Theme.Px(toolSize);
            using (active ? default : Theme.Tools(at, Dragging ? default : new(width, height)))
                return Theme.Ico(id + player, icon, active ? Theme.Red : Theme.Text, tip, toolSize, 30, 18);
        }

        if (
            Tool(
                "server-mute ",
                silenced ? Icon.MicOff : Icon.Mic,
                silenced,
                StaffWords.MuteTip(community, known, timeLeft)
            )
        )
            StaffActs.Mute(shared, community, known);
        var underMouse =
            !Dragging
            && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseHoveringRect(at, at + new Vector2(width, height));
        if (timeWide > 0 && timeOverTools && !underMouse)
        {
            PutTime(right + Theme.Px(2));
            return; // the other tool is only there while the mouse is
        }
        if (Tool("out ", Icon.Leave, false, $"Remove from {channel.Name}"))
            StaffActs.TakeOut(shared, community, channel, known);
    }

    private void DrawEdit(CommunityView community, ChannelView channel)
    {
        ImGui.Indent(Theme.Px(24));
        if (community.Closed)
        {
            Theme.Hint(
                community.VipsOnly
                    ? "VIPs only right now. What you choose here counts on top of that."
                    : "The venue is closed. What you choose here counts once it opens."
            );
            Theme.Gap(6);
        }
        if (channel.Sight is { } seen)
            DrawSight(community, channel, seen);
        DrawLock(community, channel, line: channel.Sight != null);
        if (!community.IsGroup)
        {
            if (
                Theme.Switch(
                    "by-distance",
                    "Voices get quieter with distance",
                    channel.ByDistance,
                    channel.ByDistance
                        ? "People hear who is close to them at the venue. Somebody who is somewhere else hears nobody."
                        : "Everyone in this channel hears each other, wherever they are. Good for staff."
                )
            )
                voice.Communities.SetByDistance(community, channel, !channel.ByDistance);
            Theme.Gap(4);
        }
        if (Theme.Button("rename", "Rename"))
            (editSection, channelRename) = (editSection == "rename" ? "" : "rename", channel.Name);
        if (community.Me.Owner && community.Channels.Count > 1)
        {
            Theme.Beside(Theme.ButtonWide("Delete"));
            if (Theme.Button("delete", "Delete", Kind.Bad))
                (editSection, typedName) = (editSection == "delete" ? "" : "delete", "");
        }
        if (editSection == "rename")
        {
            Theme.Gap(10);
            if (
                Theme.Ask(
                    "channel-rename",
                    "Channel name",
                    ref channelRename,
                    40,
                    "Save",
                    channelRename.Trim() != channel.Name
                )
            )
                changing = Rename(community, channel);
        }
        if (editSection == "delete")
        {
            Theme.Gap(10);
            Theme.Hint(
                $"To delete this channel, type {channel.Name}. Everyone inside is disconnected. For 30 days you can bring it back, under Manage, History."
            );
            Theme.Gap(6);
            if (
                Theme.Ask(
                    "channel-delete",
                    "The channel's name",
                    ref typedName,
                    40,
                    "Delete channel",
                    typedName == channel.Name,
                    Kind.End
                )
            )
            {
                voice.Communities.DeleteChannel(community, channel, typedName);
                (editedChannelId, editSection, typedName) = (null, "", "");
            }
        }
        shared.Unsaved.Draw(this);
        ImGui.Unindent(Theme.Px(24));
        Theme.Gap(16);
    }
}
