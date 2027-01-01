// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// For the owner of a venue or group: who did what in it, with the buttons to undo it, what was deleted and can be
/// brought back, and the alarms at the top of the page. `kind`: of the page that this is on, which only shows its own.
/// </summary>
internal sealed class HistoryBox(VoiceController voice, CommunityKind kind)
{
    private readonly string noun = Texts.Noun(kind);
    private string? confirmingHourOf; // whose last hour is to be undone, while that is being confirmed
    private bool shown;
    private bool keepRole;
    private bool scrollPending; // scroll to the top of it once it is no longer `previous`
    private CommunityHistory? previous;

    public void Close() => (confirmingHourOf, shown, scrollPending) = (null, false, false);

    /// <summary>For the community that is opened next.</summary>
    public void Show() => (shown, confirmingHourOf, scrollPending, previous) = (true, null, true, null);

    // ---- at the top of the page ----

    /// <summary>
    /// The alarms: too many removals, or a new recovery code. Gives the community whose history the owner wants to see
    /// now, or null.
    /// </summary>
    public string? DrawAlarms(CommunitiesStatus status)
    {
        string? chosenId = null;
        foreach (var alarms in status.Alarms.Where(alarm => alarm.Kind == kind).GroupBy(alarm => alarm.CommunityId))
        {
            Theme.Box(alarms.Any(alarm => alarm.Tried != "new-code") ? Theme.Off : Theme.Gold);
            Theme.BoxHead(alarms.First().CommunityName);
            foreach (var alarm in alarms.Where(alarm => alarm.Tried == "new-code"))
                Theme.Words(
                    $"A new recovery code was made, {Day(alarm.At)}, {Time(alarm.At)}. If that wasn't you, somebody else was in your account and can take the {noun} with that code. Open it and make a new one now, under Manage.",
                    Theme.Gold
                );
            foreach (var alarm in alarms.Where(alarm => alarm.Tried != "new-code"))
                Theme.Words(
                    $"{Tried(alarm.Own ? "You" : Who.Full(alarm.Name), alarm.Tried)}, {Day(alarm.At)}, {Time(alarm.At)}. The rest was refused.{(alarm.Own ? " If that wasn't you, somebody else has your account." : "")}",
                    Theme.Off
                );
            Theme.Gap(10);
            var isOwner = status.List.Any(v => v.Id == alarms.Key && v.Me.Owner);
            if (isOwner && Theme.Button("alarm " + alarms.Key, "See the history", Kind.Go))
                chosenId = alarms.Key;
            if (isOwner)
                Theme.Beside(Theme.ButtonWide("OK"));
            if (Theme.Button("seen " + alarms.Key, "OK"))
                voice.Communities.DismissAlarms(alarms.Key);
            Theme.EndBox();
        }
        if (chosenId != null)
            voice.Communities.DismissAlarms(chosenId);
        return chosenId;
    }

    /// <summary>
    /// Tells the owner once who can't announce. Gives the community whose people the owner wants to see now, or null.
    /// </summary>
    public string? DrawAnnounced(CommunitiesStatus status)
    {
        string? chosenId = null;
        foreach (var community in status.List.Where(v => v.Kind == kind && v.Me.Owner && v.Announced.Count > 0))
        {
            Theme.Box(Theme.Gold);
            Theme.BoxHead(community.Name);
            Theme.Words(
                $"You, your staff and your DJs can announce here. {Some([.. community.Announced.Select(Who.Name)], community.AnnouncedInAll)} {(community.AnnouncedInAll > 1 ? "are guests" : "is a guest")} and can't."
            );
            Theme.Gap(10);
            if (Theme.Button("people " + community.Id, "See people", Kind.Go))
                chosenId = community.Id;
            Theme.Beside(Theme.ButtonWide("OK"));
            if (Theme.Button("read " + community.Id, "OK") || chosenId == community.Id)
                voice.Communities.SeenAnnounced(community);
            Theme.EndBox();
        }
        return chosenId;
    }

    public void DrawResult(UndoResult result, CommunityView community)
    {
        Theme.Box();
        Theme.BoxHead(
            result.Done == 0
                ? "Nothing could be taken back."
                : $"Taken back: {Count(result.Done, "change", "changes")}{(result.Person == "" ? "" : $" by {Who.Full(result.Person)}")}.",
            result.Done == 0 ? Theme.Gold : Theme.Live
        );
        if (result.Left.Count > 0)
            Theme.Hint(
                "Left as it is: "
                    + string.Join("; ", result.Left.Select(l => $"{Thing(l, noun)} ({Why(l, noun)})"))
                    + ".",
                Theme.Gold
            );
        if (result.Came.Count > 0)
            Theme.Hint(
                $"Came in with these invites and still here: {Some(result.Came, result.CameInAll)}. You can remove them under People.",
                Theme.Gold
            );
        if (result.ShutOut.Count > 0)
            Theme.Hint(
                $"Were here before and don't get into hidden channels any more that these invites led to: {Some(result.ShutOut, result.ShutOutInAll)}. Choose them for the channel if they should."
            );
        if (result.Person != "" && result.Done > 0)
            Theme.Hint(
                community.People.Any(p => p.Name == result.Person && !p.Trusted)
                    ? $"{Who.Full(result.Person)} is still in the {noun}, as a {Texts.Guest(community)}. If they shouldn't be, ban them under People, and set a new code and new passwords, because they may know them."
                    : $"{Who.Full(result.Person)} may still know passwords and the {noun}'s code. Set new ones if they shouldn't come back.",
                Theme.Gold
            );
        Theme.Gap(10);
        if (Theme.Button("undone", "OK"))
            voice.Communities.DismissUndone();
        Theme.EndBox();
    }

    // ---- below the list ----

    public void DrawDeleted(IReadOnlyList<DeletedThing> all, bool ready)
    {
        if (all.All(deleted => deleted.Kind != kind))
            return;
        Theme.Heading("Deleted");
        Theme.Hint("They come back with their people, roles, bans and locks, and get a new code.");
        Theme.Gap(4);
        foreach (var deleted in all)
            if (deleted.Kind == kind && BringBackButton(deleted, ready))
                voice.Communities.BringBack(deleted);
    }

    private static bool BringBackButton(DeletedThing deleted, bool ready = true)
    {
        Theme.Opt(deleted.Name, $"Until {Day(deleted.Until)}", Theme.ButtonWide("Bring back"));
        var clicked = Theme.Button("back " + deleted.Id, "Bring back", enabled: ready);
        Theme.Done();
        return clicked;
    }

    // ---- under Manage ----

    public void Draw(CommunityView community)
    {
        var top = ImGui.GetCursorPosY();
        Theme.Heading("History");
        Theme.Hint(
            "What you and your staff did in the last 30 days. Only you can see it. Undo takes a thing back; what somebody else changed since then stays."
        );
        Theme.Gap(10);
        if (Theme.Button("history", shown ? "Hide" : "Show"))
        {
            if (shown)
                Close();
            else
                Show();
        }
        if (!shown)
            return;
        Theme.Gap(10);
        if (community.Deleted.Count > 0)
        {
            Theme.Hint("Deleted channels:");
            Theme.Gap(4);
            foreach (var deleted in community.Deleted)
                if (BringBackButton(deleted))
                    voice.Communities.BringBack(community, deleted);
        }
        if (voice.Communities.History(community.Id) is not { } history)
        {
            Theme.Hint("Loading...");
            return;
        }
        if (history.Newest)
            foreach (var hour in history.LastHours)
                DrawHour(community, hour);
        Theme.Gap(4);
        if (scrollPending && history != previous)
        {
            ImGui.SetScrollY(history.Newest ? top : ImGui.GetCursorPosY());
            scrollPending = false;
        }
        if (history.Entries.Count == 0)
            Theme.Hint(history.Newest ? "Nothing yet." : "Nothing older.");
        var (day, undoWidth) = ("", Theme.Wide("Undo", Size.Small) + Theme.Px(14));
        foreach (var entry in history.Entries)
        {
            if (Day(entry.When) != day)
            {
                Theme.Gap(8);
                Theme.Words(day = Day(entry.When), Theme.Text, Size.Small);
                Theme.Gap(4);
            }
            var at = ImGui.GetCursorScreenPos();
            if (entry.CanUndo && Theme.Link("undo " + entry.Number, "Undo"))
                voice.Communities.Undo(community, entry);
            // the sentences line up, with a button or without
            ImGui.SetCursorScreenPos(new(at.X + undoWidth, at.Y));
            ImGui.BeginGroup();
            Theme.Hint(
                $"{Sentence(entry, noun)}, {Time(entry.When)}{(entry.Undone ? " (undone)" : "")}",
                entry.Undone ? null
                    : entry.What == "removal-limit" ? Theme.Off
                    : Theme.Text
            );
            ImGui.EndGroup();
            Theme.Gap(6);
        }
        Theme.Gap(4);
        if (history.More && Theme.Button("older", "Show older"))
        {
            (scrollPending, previous) = (true, history);
            voice.Communities.ShowOlder();
        }
        if (history.Newest)
            return;
        if (history.More)
            Theme.Beside(Theme.ButtonWide("Back to the newest"));
        if (Theme.Button("newest", "Back to the newest"))
        {
            (scrollPending, previous) = (true, history);
            voice.Communities.ShowNewest();
        }
    }

    /// <summary>One button for everything somebody did in their last hour, with one question before it.</summary>
    private void DrawHour(CommunityView community, LastHour hour)
    {
        var name = Who.Full(hour.Name);
        var when =
            $"{Day(hour.Until)}, {(Time(hour.From) == Time(hour.Until) ? Time(hour.Until) : $"{Time(hour.From)} to {Time(hour.Until)}")}";
        if (confirmingHourOf != hour.Id)
        {
            Theme.Opt(
                name,
                $"{Count(hour.Count, "change", "changes")}, {when}",
                Theme.ButtonWide("Undo their last hour")
            );
            if (Theme.Button("hour " + hour.Id, "Undo their last hour"))
                (confirmingHourOf, keepRole) = (hour.Id, false);
            Theme.Done();
            return;
        }
        Theme.Box(Theme.Gold);
        Theme.BoxHead(
            $"Take back {(hour.Count == 1 ? "the change" : $"all {hour.Count} changes")} {name} made on {when}?",
            Theme.Gold
        );
        Theme.Hint(
            $"People they removed are back with what they had, and people they let back in are banned again. Channels are as they were, and the ones they added are deleted.{(hour.Staff && !keepRole ? " They lose their role, or they could go on." : "")} What somebody else changed since then stays. You can take this back as well."
        );
        if (hour.Staff && Theme.Switch("keep-role", "They keep their role", keepRole))
            keepRole = !keepRole;
        Theme.Gap(10);
        if (Theme.Button("hour-yes", "Undo all of it", Kind.End))
        {
            voice.Communities.UndoHour(community, hour, keepRole);
            confirmingHourOf = null;
        }
        Theme.Beside(Theme.ButtonWide("Cancel"));
        if (Theme.Button("hour-no", "Cancel"))
            confirmingHourOf = null;
        Theme.EndBox();
    }

    // ---- in plain words ----

    public static string Day(DateTimeOffset time) =>
        time.LocalDateTime.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    public static string Time(DateTimeOffset time) =>
        time.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// "A", "A and B", "A, B and C", or "A, B and 7 more" if not all of them are named.
    /// </summary>
    internal static string Some(IReadOnlyList<string> names, int total) =>
        total > names.Count ? $"{string.Join(", ", names)} and {total - names.Count} more"
        : names.Count < 2 ? string.Concat(names)
        : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    private static string RoleName(string role) =>
        role switch
        {
            "dj" => "DJ",
            "vip" => "VIP",
            _ => "staff",
        };

    private static string Tried(string who, string what) =>
        who
        + " tried to "
        + what switch
        {
            "ban" => "ban too many people at once",
            "kick" => "kick too many people at once",
            "remove" => "take too many people out of channels at once",
            "unban" => "unban too many people at once",
            "delete-channel" => "delete too many channels at once",
            "delete-server" => "delete too many venues or groups at once",
            _ => "do too much at once",
        };

    /// <summary>One entry as a sentence: who did what, and to whom.</summary>
    public static string Sentence(HistoryEntry entry, string noun = "venue")
    {
        var who = entry.Own ? "You" : entry.Who;
        var times = entry.Times > 1 ? $" ({entry.Times} times)" : "";
        return entry.What switch
        {
            "server-renamed" => entry.From == entry.To
                ? $"{who} renamed the {noun}, and back to {entry.To}{times}"
                : $"{who} renamed the {noun} from {entry.From} to {entry.To}{times}",
            "server-open" => $"{who} {(entry.On ? "let new people join" : "stopped letting new people join")}{times}",
            "server-closed" =>
                $"{who} {(entry.Vips ? "made the venue VIPs only" : entry.On ? "closed the venue for the night" : "opened the venue")}{times}",
            "server-hours" => $"{who} {(entry.On ? "changed the opening hours" : "removed the opening hours")}{times}",
            "server-skip" =>
                $"{who} {(entry.On ? "cancelled the next opening" : "took back a cancelled opening")}{times}",
            "server-house" => $"{who} {(entry.On ? "linked a house" : "removed the link to the house")}{times}",
            "server-booth" => $"{who} {(entry.On ? "saved a DJ booth" : "cleared the DJ booth")}{times}",
            "server-place" => $"{who} {(entry.On ? "changed the address" : "removed the address")}{times}",
            // a group only has a bio and tags
            "server-about" when noun == Texts.Noun(CommunityKind.Group) =>
                $"{who} {(entry.On ? "changed the bio or tags" : "removed the bio and tags")}{times}",
            "server-about" =>
                $"{who} {(entry.On ? "changed the bio, tags or Discord" : "removed the bio, tags and Discord")}{times}",
            "discord-refused" => "LPChat's own Discord link was removed",
            "server-code" => $"{who} replaced the {noun}'s code{times}",
            // LPChat staff are no character, so there is no name with it
            "server-flyer" =>
                $"{(who is "" or "?" ? "LPChat staff" : who)} {(entry.On ? "changed" : "removed")} the flyer{times}",
            "server-banner" =>
                $"{(who is "" or "?" ? "LPChat staff" : who)} {(entry.On ? "changed" : "removed")} the banner{times}",
            "server-color" =>
                $"{who} {(entry.On ? "changed how the name looks" : "took the colors off the name")}{times}",
            "server-deleted" => $"{who} deleted the {noun}",
            "server-restored" => $"{who} brought the {noun} back",
            "owner-changed" => $"{who} made {entry.About} the owner{times}",
            "recovery-made" => $"{who} made a new recovery code{times}",
            "recovery-used" => $"{who} became the owner with the recovery code",
            "channel-added" => $"{who} added the channel {entry.About}",
            "channel-renamed" => entry.From == entry.To
                ? $"{who} renamed the channel {entry.To}, and back{times}"
                : $"{who} renamed the channel {entry.From} to {entry.To}{times}",
            "channel-access" =>
                $"{who} {entry.Access switch { "open" => $"unlocked {entry.About}", "password" => $"locked {entry.About} with a password", "chosen" => $"locked {entry.About} for everyone but chosen people", "vips" => $"locked {entry.About} for everyone but VIPs and staff", _ => $"locked {entry.About} for everyone but staff" }}{times}",
            "channel-distance" =>
                $"{who} {(entry.On ? $"made voices in {entry.About} get quieter with distance" : $"let everyone in {entry.About} hear each other from anywhere")}{times}",
            "channel-hidden" => entry switch
            {
                { On: false } => $"{who} let everyone see {entry.About}{times}",
                { Sight: { } sight } when Texts.Seers(sight, 0) is { Length: > 0 } seers =>
                    $"{who} let only {seers} see {entry.About}{times}",
                _ => $"{who} hid {entry.About}{times}",
            },
            "channel-seen" => entry.Added + entry.Removed == 1
                ? $"{who} {(entry.Added == 1 ? $"let {entry.Person} see {entry.About}" : $"took {entry.Person} off the list of who sees {entry.About}")}"
                : $"{who} changed who sees {entry.About}{(entry.Added + entry.Removed == 0 ? "" : $": {entry.Added} added, {entry.Removed} taken off")}",
            "channel-chosen" => entry.Added + entry.Removed == 1
                ? $"{who} {(entry.Added == 1 ? $"let {entry.Person} into {entry.About}" : $"took {entry.Person} off the list for {entry.About}")}"
                : $"{who} changed who may enter {entry.About}{(entry.Added + entry.Removed == 0 ? "" : $": {entry.Added} added, {entry.Removed} taken off")}",
            "channel-deleted" => $"{who} deleted the channel {entry.About}",
            "channel-restored" => $"{who} brought the channel {entry.About} back",
            "kicked" => $"{who} kicked {entry.About}",
            "banned" =>
                $"{who} banned {entry.About}{(entry.Days == 0 ? "" : $" for {Count(entry.Days, "day", "days")}")}",
            "unbanned" => $"{who} unbanned {entry.About}",
            "removed" => $"{who} took {entry.About} out of {entry.Where}",
            "moved" => $"{who} moved {entry.About} to {entry.Where}{times}",
            "server-muted" =>
                $"{who} {(entry.On ? $"{noun} muted" : $"undid the {noun} mute of")} {entry.About}{(entry.On ? TimedMute.For(entry.Minutes) : "")}{times}",
            "server-deafened" =>
                $"{who} {(entry.On ? $"{noun} deafened" : $"undid the {noun} deafen of")} {entry.About}{times}",
            // announcing as a role of its own
            "role" when entry.Role == "announcer" =>
                $"{who} {(entry.On ? $"let {entry.About} announce" : $"no longer let {entry.About} announce")}{times}",
            "role" when entry.Icon =>
                $"{who} {(entry.On ? "put" : "took")} the {RoleName(entry.Role)} icon {(entry.On ? "beside" : "away from")} {(entry.Own ? "your" : "their")} crown{times}",
            "role" => entry.On
                ? $"{who} made {entry.About} {(entry.Role is "dj" or "vip" ? "a " : "")}{RoleName(entry.Role)}{times}"
                : $"{who} took away {entry.About}'s role as {RoleName(entry.Role)}{times}",
            "invite-made" =>
                $"{who} made {(entry.Times > 1 ? $"{entry.Times} invites" : entry.About == "" ? "an invite" : $"an invite to {entry.About}")}{(entry.Came > 0 ? $"; {Count(entry.Came, "person", "people")} who came in with {(entry.Times > 1 ? "them" : "it")} {(entry.Came == 1 ? "is" : "are")} still here" : "")}",
            "invite-cancelled" =>
                $"{who} cancelled {(entry.Times > 1 ? $"{entry.Times} invites" : $"the invite {entry.About}...")}",
            "invites-ended" => $"{who} cancelled all invites{times}",
            "undone" => entry.Hour
                ? $"{who} took back what {entry.About} did in an hour: {Count(entry.Times, "change", "changes")}"
            : entry.First is { } first ? $"{who} took back: {Sentence(first, noun)}"
            : $"{who} took back something {entry.About} did",
            // by LPChat staff, so there is no name with it
            "page-cleared" when noun == Texts.Noun(CommunityKind.Group) =>
                $"LPChat staff removed the bio and tags{times}",
            "page-cleared" => $"LPChat staff removed the bio, tags and Discord{times}",
            "removal-limit" => Tried(who, entry.Tried) + times,
            _ => $"{who} changed something",
        };
    }

    internal static string Thing(LeftAlone left, string noun = "venue") =>
        left.What switch
        {
            "server-renamed" => $"the {noun}'s name",
            "server-open" => "who can join",
            "server-closed" => "whether the venue is closed",
            "server-house" => "the linked house",
            "server-booth" => "the DJ booth",
            "server-about" when noun == Texts.Noun(CommunityKind.Group) => "the bio and tags",
            "server-about" => "the bio, tags and Discord",
            "server-banner" => "the banner",
            "server-color" => "how the name looks",
            "invite-made" => "the invites",
            "server-place" => "the address",
            "channel-renamed" => $"the name of {left.About}",
            "channel-access" => $"the lock of {left.About}",
            "channel-hidden" or "channel-seen" => $"who can see {left.About}",
            "channel-distance" => $"whether voices in {left.About} get quieter with distance",
            "channel-chosen" => $"who may enter {left.About}",
            "server-hours" => "the opening hours",
            "server-skip" => "whether the next opening is cancelled",
            "channel-added" or "channel-deleted" or "channel-restored" => $"the channel {left.About}",
            "role" => $"the role of {left.About}",
            _ => left.About,
        };

    private static string Why(LeftAlone left, string noun) =>
        left.Why switch
        {
            "changed" => "changed since then",
            "gone" => left.What is "kicked" or "banned" or "role" ? "not here any more" : "not there any more",
            "too-many-channels" => "there are 20 channels already",
            "too-many-servers" => "they are in 50 venues and groups already",
            "server-full" => $"the {noun} is full",
            "last-channel" => $"a {noun} needs a channel",
            "removal-limit" => "too many people were removed already",
            "ban-over" => "that ban would be over by now",
            _ => "that didn't work",
        };
}
