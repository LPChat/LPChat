// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// When a venue is open: a line in the reader's own time, the week below it, and for the owner and staff the box to
/// change it. Closing for the night doesn't depend on it.
/// </summary>
internal sealed class VenueHours(Shared shared) : IEdit
{
    private static readonly string[] days = Enum.GetNames<DayOfWeek>(); // Sunday first, as in DayOfWeek
    private static readonly OpeningDay usual = new(DayOfWeek.Friday, new(21, 0), new(1, 0));

    /// <summary>A row of the box, as it was typed.</summary>
    private sealed class Row(OpeningDay day)
    {
        public DayOfWeek Day = day.Day;
        public string From = Opening.Clock(day.From);
        public string To = Opening.Clock(day.To);

        /// <summary>Null as long as it can't be saved: one of the two isn't a time, or they are the same.</summary>
        public OpeningDay? Parsed =>
            Opening.Time(From) is { } from && Opening.Time(To) is { } to && from != to ? new(Day, from, to) : null;
    }

    private bool open;
    private readonly List<Row> rows = [];
    private OpeningHours? source; // the hours that the rows were made from
    private OpeningDay[] loaded = []; // and the days in them, to notice changes
    private string activeField = ""; // the field being typed in: an unfinished time isn't marked as wrong
    private (Task<string?> Answer, bool Closes)? saving;
    private string? editedId; // whose, for the owner and staff. For readers null

    /// <summary>Another venue is opened, or the player went elsewhere. Discards what wasn't saved.</summary>
    public void Close()
    {
        (open, source, loaded, activeField, saving, editedId) = (false, null, [], "", null, null);
        rows.Clear();
    }

    // ---- what was changed and not saved ----

    private bool Differs => !rows.Select(r => r.Parsed).SequenceEqual(loaded);

    public bool Saving => saving != null;
    public bool Changed => editedId != null && !Saving && Differs;

    public bool Save()
    {
        if (rows.Any(r => r.Parsed == null) || shared.Now.Communities.Find(editedId) is not { } community)
            return false;
        var (hours, now) = (community.Page.Hours, DateTimeOffset.UtcNow);
        Send(community, hours, hours == null ? null : ViewOf(hours, now), now);
        return true;
    }

    /// <summary>The week that somebody only reads stays open.</summary>
    public void Leave()
    {
        if (editedId != null)
            Close();
    }

    public void Draw(CommunityView community)
    {
        if (saving is var (answer, closes) && answer.IsCompleted)
        {
            saving = null;
            if (closes && answer is { IsCompletedSuccessfully: true, Result: null })
                Close(); // otherwise what was typed stays, and the error is shown above the voice bar
        }
        var (hours, staff, now) = (
            community.Page.Hours,
            community.Me.Owner || community.Me.Trusted,
            DateTimeOffset.UtcNow
        );
        if (hours == null && !staff)
        {
            if (open)
                Close();
            return;
        }
        if (DrawLine(community, hours, staff, now))
        {
            if (open)
                Close();
            else
                open = true;
        }
        if (!open)
            return;
        if (!staff && editedId != null)
        {
            // no longer staff: from now on they only read it
            Close();
            open = true;
        }
        var view = hours == null ? null : ViewOf(hours, now);
        Theme.Box();
        Theme.BoxHead("Opening hours");
        Theme.Hint(
            view is { Week: null }
                ? $"These times are in the time zone \"{hours!.Zone}\", and this PC doesn't know that one."
            : staff ? "Type them in your own time. Everyone sees them in theirs."
            : "Shown in your own time."
        );
        if (staff)
            DrawEdit(community, hours, view, now);
        else
            foreach (var day in view?.Week ?? hours!.Week)
                DrawDay(day);
        Theme.EndBox();
    }

    // ---- the hours as text ----

    /// <summary>
    /// What the hours say in this minute and on this PC. It is kept for that minute, because the list of venues is
    /// drawn every frame.
    /// </summary>
    private sealed record HoursView(
        long Minute,
        TimeZoneInfo Here,
        (string Text, int Lead, bool Good) Line,
        IReadOnlyList<OpeningDay>? Week,
        bool Cancelled,
        DateTimeOffset? ToCancel
    );

    // changed hours are another object, and the entry of the old ones goes with them
    private static readonly ConditionalWeakTable<OpeningHours, HoursView> cache = new();

    private static HoursView ViewOf(OpeningHours hours, DateTimeOffset now)
    {
        var (minute, here) = (now.UtcTicks / TimeSpan.TicksPerMinute, TimeZoneInfo.Local);
        if (cache.TryGetValue(hours, out var view) && view.Minute == minute && ReferenceEquals(view.Here, here))
            return view;
        cache.AddOrUpdate(
            hours,
            view = new(
                minute,
                here,
                Opening.Line(hours, now, here),
                Opening.Week(hours, now, here),
                Opening.Cancelled(hours, now),
                Opening.ToCancel(hours, now)
            )
        );
        return view;
    }

    /// <summary>
    /// "Open now \u00b7 closes 1:00 AM", "Opens today 9:00 PM", or "" without hours, or if this PC doesn't know their
    /// time zone. Lead: how many letters at the start have a color of their own. Good: green, otherwise red.
    /// </summary>
    public static (string Text, int Lead, bool Good) Line(OpeningHours? hours, DateTimeOffset now) =>
        hours == null ? ("", 0, false) : ViewOf(hours, now).Line;

    /// <summary>
    /// The same for a venue that we are in. While it is closed for the night, or for VIPs only, it says only that.
    /// </summary>
    public static (string Text, int Lead, bool Good) LineOf(CommunityView community, DateTimeOffset now) =>
        Texts.Shut(community.Door) is { Length: > 0 } shut ? (shut, 0, false) : Line(community.Page.Hours, now);

    /// <summary>The line under the venue's name, all of it one button. True when it was clicked.</summary>
    private bool DrawLine(CommunityView community, OpeningHours? hours, bool staff, DateTimeOffset now)
    {
        var (text, lead, good) =
            hours == null && community.Door == Door.Open ? ("No opening hours set", 0, false) : LineOf(community, now);
        if (text == "")
            text = "Opening hours"; // this PC doesn't know their time zone, but they can be read as they were typed
        var (first, rest, link) = (text[..lead], text[lead..], hours == null ? "Add hours" : "Edit");
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.Px(Theme.Narrow ? 4 : 10)); // closer to the line above
        var (at, draw, height, gap, endWidth) = (
            ImGui.GetCursorScreenPos(),
            ImGui.GetWindowDrawList(),
            Theme.High(Size.Small),
            Theme.Px(8),
            staff ? Theme.Wide(link, Size.Small) : Theme.Px(16)
        );
        var textWidth = MathF.Min(
            Theme.Wide(first, Size.Small) + Theme.Wide(rest, Size.Small) + 1,
            Theme.Room - gap - endWidth
        );
        var clicked = Theme.Hit("hours", new(textWidth + gap + endWidth, height));
        var hovered = ImGui.IsItemHovered();
        if (Theme.PutCut(at, textWidth, first, good ? Theme.Live : Theme.Off, rest, Theme.Text) && hovered)
            Theme.ShowTip(text);
        var end = at + new Vector2(textWidth + gap, 0);
        if (staff)
        {
            Theme.Put(end, link, hovered ? Theme.LinkHover : Theme.Gold, Size.Small);
            draw.AddLine(
                end + new Vector2(0, height - Theme.Px(2)),
                end + new Vector2(endWidth, height - Theme.Px(2)),
                Theme.U32(Theme.Gold)
            );
        }
        else
            Icons.Draw(
                draw,
                Icon.Go,
                end + new Vector2(0, (height - endWidth) / 2),
                endWidth,
                hovered ? Theme.Gold : Theme.Dim,
                turn: open ? MathF.PI / 2 : 0
            );
        Theme.Gap(Theme.Narrow ? 10 : 14);
        return clicked;
    }

    /// <summary>
    /// A day of the week for readers, with its times at the end of the line, or below it if there is no room.
    /// </summary>
    private static void DrawDay(OpeningDay day)
    {
        Theme.Gap(8);
        var (at, full, name, times) = (
            ImGui.GetCursorScreenPos(),
            MathF.Min(Theme.Room, Theme.Txt(440)),
            days[(int)day.Day],
            $"{Opening.Clock(day.From)} to {Opening.Clock(day.To)}"
        );
        if (Theme.Wide(name) + Theme.Px(12) + Theme.Wide(times) > full)
        {
            Theme.Words(name, width: full);
            Theme.Words(times, Theme.Dim, width: full);
            return;
        }
        Theme.Put(at, name, Theme.Text);
        Theme.Put(at + new Vector2(full - Theme.Wide(times), 0), times, Theme.Text);
        ImGui.Dummy(new(full, Theme.High(Size.Normal)));
    }

    // ---- the box of the owner and staff ----

    private void DrawEdit(CommunityView community, OpeningHours? hours, HoursView? view, DateTimeOffset now)
    {
        editedId = community.Id;
        // Somebody else may change the hours while this is open. What was typed here stays, and counts when it is
        // saved. If nothing was, the rows follow.
        if (!Differs && !(hours?.Zone == source?.Zone && (hours?.Week ?? []).SequenceEqual(source?.Week ?? [])))
        {
            (source, loaded) = (hours, [.. view?.Week ?? hours?.Week ?? []]);
            rows.Clear();
            rows.AddRange(loaded.Select(d => new Row(d)));
        }
        var (removedIndex, invalid) = (-1, false);
        for (var i = 0; i < rows.Count; i++)
            if (DrawRow(i, rows[i], ref invalid))
                removedIndex = i;
        if (removedIndex >= 0)
            rows.RemoveAt(removedIndex);
        var same = rows.Any(r => Opening.Time(r.From) is { } from && from == Opening.Time(r.To));
        if (invalid || same)
        {
            Theme.Gap(8);
            Theme.Hint(
                invalid ? "That is not a time. Type one like 9:00 PM." : "It can't close at the same time as it opens.",
                Theme.Off
            );
        }

        Theme.Gap(10);
        if (Theme.Button("hours-add", "Add a day", enabled: rows.Count < VenuePage.MostOpenings))
            rows.Add(
                new(
                    rows is [.., var last]
                        ? new(
                            (DayOfWeek)(((int)last.Day + 1) % 7),
                            Opening.Time(last.From) ?? usual.From,
                            Opening.Time(last.To) ?? usual.To
                        )
                        : usual
                )
            );
        // This takes effect at once, on the saved hours and not on what is typed here.
        if (hours != null && view is { } current && (current.Cancelled || current.ToCancel != null))
        {
            var label = current.Cancelled ? "Undo cancel" : "Cancel the next opening";
            Theme.Beside(Theme.ButtonWide(label));
            if (
                Theme.Button(
                    "hours-skip",
                    label,
                    current.Cancelled ? Kind.Plain : Kind.Bad,
                    enabled: saving == null,
                    most: Theme.Room
                )
            )
                saving = (
                    shared.Voice.Communities.SetHours(
                        community,
                        hours with
                        {
                            Skip = current.Cancelled ? null : current.ToCancel,
                        }
                    ),
                    false
                );
        }
        if (shared.Unsaved.AsksIn(this))
        {
            shared.Unsaved.Draw(this);
            return;
        }
        var changed = Differs;
        Theme.Beside(Theme.ButtonWide(changed ? "Save" : "Done"));
        if (!changed)
        {
            if (Theme.Button("hours-done", "Done", Kind.Go))
                Close();
        }
        else if (
            Theme.Button("hours-save", "Save", Kind.Go, enabled: saving == null && rows.All(r => r.Parsed != null))
        )
            Send(community, hours, view, now);
        shared.Unsaved.Draw(this);
    }

    private void Send(CommunityView community, OpeningHours? hours, HoursView? view, DateTimeOffset now) =>
        saving = (shared.Voice.Communities.SetHours(community, ToSave(hours, view, now)), true);

    /// <summary>
    /// The hours to save, in our own time zone, whoever typed them before. If this PC doesn't know theirs, they stay in
    /// that. Null: no hours any more.
    /// </summary>
    private OpeningHours? ToSave(OpeningHours? hours, HoursView? view, DateTimeOffset now)
    {
        OpeningDay[] week = [.. rows.Select(r => r.Parsed).OfType<OpeningDay>().Distinct()];
        return week.Length == 0
            ? null
            : Opening.Keeping(
                view is { Week: null } ? hours! with { Week = week } : Opening.Typed(week, now, TimeZoneInfo.Local),
                hours?.Skip,
                now
            );
    }

    /// <summary>
    /// The day, from, to, and an X to remove it. In a narrow window the times stand below the day, and with large
    /// letters below each other. True: it is to be removed.
    /// </summary>
    private bool DrawRow(int index, Row row, ref bool invalid)
    {
        Theme.Gap(8);
        var (at, full, gap, height, toWidth, timeWidth) = (
            ImGui.GetCursorScreenPos(),
            MathF.Min(Theme.Room, Theme.Txt(440)),
            Theme.Px(Theme.Narrow ? 6 : 8),
            Theme.Px(38),
            Theme.Wide("to"),
            Theme.Wide("12:00 PM") + Theme.Px(24)
        );
        var fieldWidth = MathF.Max(Theme.Px(112), timeWidth);
        var dayWidth = full - 2 * fieldWidth - toWidth - height - 4 * gap;
        var (fromAt, toAt, untilAt) = (
            new Vector2(dayWidth + gap, 0),
            new Vector2(dayWidth + fieldWidth + 2 * gap, 0),
            new Vector2(dayWidth + fieldWidth + toWidth + 3 * gap, 0)
        );
        if (dayWidth < Theme.Wide("Wednesday") + Theme.Px(42))
        {
            (dayWidth, fieldWidth) = (full - height - gap, (full - toWidth - 2 * gap) / 2);
            (fromAt, toAt, untilAt) = (
                new(0, height + gap),
                new(fieldWidth + gap, height + gap),
                new(fieldWidth + toWidth + 2 * gap, height + gap)
            );
            if (fieldWidth < timeWidth)
                (fromAt, toAt, untilAt, fieldWidth) = (
                    new(toWidth + gap, height + gap),
                    new(0, 2 * (height + gap)),
                    new(toWidth + gap, 2 * (height + gap)),
                    full - toWidth - gap
                );
        }
        if (Theme.Pick("hours-day " + index, days, days[(int)row.Day], dayWidth) is >= 0 and var picked)
            row.Day = (DayOfWeek)picked;
        ImGui.SetCursorScreenPos(at + fromAt);
        invalid |= TimeField("hours-from " + index, ref row.From, fieldWidth);
        Theme.Put(at + toAt + new Vector2(0, (height - Theme.High(Size.Normal)) / 2), "to", Theme.Dim);
        ImGui.SetCursorScreenPos(at + untilAt);
        invalid |= TimeField("hours-to " + index, ref row.To, fieldWidth);
        ImGui.SetCursorScreenPos(at + new Vector2(full - height, 0));
        var removed = Theme.Button("hours-remove " + index, "", icon: Icon.X, tip: "Remove this day");
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(full, untilAt.Y + height));
        return removed;
    }

    /// <summary>
    /// A field for a time, written out as soon as it is left. True if it isn't a time and nobody is typing in it.
    /// </summary>
    private bool TimeField(string id, ref string text, float width)
    {
        var invalid = activeField != id && Opening.Time(text) == null;
        if (invalid)
            foreach (var color in (ReadOnlySpan<ImGuiCol>)[ImGuiCol.Text, ImGuiCol.Border])
                ImGui.PushStyleColor(color, Theme.Off);
        Theme.Input(id, "9:00 PM", ref text, 16, width);
        if (invalid)
            ImGui.PopStyleColor(2);
        if (invalid && Theme.Shapes)
            Theme.Put(
                new(
                    ImGui.GetItemRectMax().X - Theme.Px(12),
                    (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y - Theme.High(Size.Normal)) / 2
                ),
                "!",
                Theme.Off,
                bold: true
            );
        if (ImGui.IsItemActive())
            activeField = id;
        else if (activeField == id)
            activeField = "";
        if (ImGui.IsItemDeactivated() && Opening.Time(text) is { } time)
            text = Opening.Clock(time);
        return invalid;
    }
}
