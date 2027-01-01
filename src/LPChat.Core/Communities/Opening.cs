// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Globalization;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>
/// What the opening hours of a venue mean on a clock. They are kept as somebody typed them, with their time zone, and
/// each opening is worked out on its own date there: so "Friday 9 PM" stays that when the clocks change. Reader and
/// mine: the zone of this PC. Hours are only to be read, nothing opens or closes by them.
/// </summary>
public static partial class Opening
{
    private const string Now = "Open now";
    private const string Off = "Next opening cancelled";
    private const string Dot = " \u00b7 ";

    /// <summary>
    /// So long after it began an opening can still be cancelled. A little less than a day, because the server's clock
    /// may be another one than ours.
    /// </summary>
    private static readonly TimeSpan CancelWindow = TimeSpan.FromHours(23);

    /// <summary>
    /// By the name that Windows has for it. Null if this PC doesn't know it: then nobody here can say when that is.
    /// </summary>
    public static TimeZoneInfo? Zone(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;

    /// <summary>
    /// This time on that day. One that the clocks skip is as long after midnight as it is on other days, and of one
    /// that comes twice it is the first.
    /// </summary>
    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        return new(
            local,
            zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local)
        );
    }

    private static (DateTimeOffset From, DateTimeOffset To) On(DateOnly day, OpeningDay opening, TimeZoneInfo zone) =>
        (At(day, opening.From, zone), At(opening.To > opening.From ? day : day.AddDays(1), opening.To, zone));

    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    /// <summary>
    /// Every time it is open, from a week ago, because one of them may have lasted since, to two weeks ahead. Those
    /// that touch or overlap are one: "9 PM to 12 AM" and "12 AM to 2 AM" are one evening. Empty if this PC doesn't
    /// know the zone.
    /// </summary>
    private static List<(DateTimeOffset From, DateTimeOffset To)> All(OpeningHours hours, DateTimeOffset now)
    {
        List<(DateTimeOffset From, DateTimeOffset To)> all = [];
        if (Zone(hours.Zone) is not { } zone)
            return all;
        var each = Enumerable
            .Range(-7, 22)
            .Select(Today(now, zone).AddDays)
            .SelectMany(day =>
                hours.Week.Where(opening => opening.Day == day.DayOfWeek).Select(opening => On(day, opening, zone))
            );
        // on the night when an hour is skipped there may be nothing left of one
        foreach (var (from, to) in each.Where(time => time.To > time.From).OrderBy(time => time.From))
            if (all.Count > 0 && from <= all[^1].To)
                all[^1] = (all[^1].From, to > all[^1].To ? to : all[^1].To);
            else
                all.Add((from, to));
        return all;
    }

    /// <summary>
    /// The one that is on, if any, and those of the next two weeks, one after the other. The one that was cancelled
    /// isn't among them.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> Next(
        OpeningHours hours,
        DateTimeOffset now
    ) => [.. All(hours, now).Where(time => time.To > now && time.From != hours.Skip)];

    /// <summary>
    /// When the opening begins that would be cancelled now: the one that is on, or else the next one. Null if there is
    /// none.
    /// </summary>
    public static DateTimeOffset? ToCancel(OpeningHours hours, DateTimeOffset now) =>
        Next(hours with { Skip = null }, now)
            .Select(time => (DateTimeOffset?)time.From)
            .FirstOrDefault(from => from > now - CancelWindow);

    /// <summary>
    /// One of these is cancelled, and people still have to know: up to a day after it would have begun, or until
    /// another one has. In a zone that this PC doesn't know nobody can say which one.
    /// </summary>
    public static bool Cancelled(OpeningHours hours, DateTimeOffset now) =>
        hours.Skip > now.AddDays(-1)
        && (
            Zone(hours.Zone) == null
            || (
                All(hours, now) is var all
                && all.Any(time => time.From == hours.Skip)
                && !all.Any(time => time.From > hours.Skip && time.From <= now)
            )
        );

    /// <summary>
    /// What was cancelled stays cancelled in new hours, if they still have an opening that begins then, or nobody here
    /// can say.
    /// </summary>
    public static OpeningHours Keeping(OpeningHours hours, DateTimeOffset? skip, DateTimeOffset now) =>
        hours with
        {
            Skip =
                skip > now - CancelWindow
                && (Zone(hours.Zone) == null || All(hours, now).Any(time => time.From == skip))
                    ? skip
                    : null,
        };

    // ---- the same week elsewhere ----

    /// <summary>
    /// The week for whoever reads it, in the order in which it was typed. It may be another day there. Null if this PC
    /// doesn't know the zone.
    /// </summary>
    public static IReadOnlyList<OpeningDay>? Week(OpeningHours hours, DateTimeOffset now, TimeZoneInfo reader) =>
        Zone(hours.Zone) is { } zone ? Turned(hours.Week, now, zone, reader) : null;

    /// <summary>
    /// Hours that were typed on this PC, as they are sent. If Windows has no such zone, or this PC goes without its
    /// daylight saving time, its name would mean something else to others: then the times are turned into UTC.
    /// </summary>
    public static OpeningHours Typed(IReadOnlyList<OpeningDay> week, DateTimeOffset now, TimeZoneInfo mine) =>
        Zone(mine.Id) is { } known && known.HasSameRules(mine)
            ? new(mine.Id, week)
            : new(TimeZoneInfo.Utc.Id, Turned(week, now, mine, TimeZoneInfo.Utc));

    /// <summary>
    /// Each as it will be the next time, or is right now: two countries that change their clocks on different days
    /// aren't always as many hours apart. One of the next two times may fall into an hour that is skipped.
    /// </summary>
    private static IReadOnlyList<OpeningDay> Turned(
        IReadOnlyList<OpeningDay> week,
        DateTimeOffset now,
        TimeZoneInfo from,
        TimeZoneInfo to
    )
    {
        if (from.HasSameRules(to))
            return week; // letter for letter, also what isn't there on the night when the clocks change
        var days = Enumerable.Range(-1, 16).Select(Today(now, from).AddDays).ToArray();
        return
        [
            .. week.SelectMany(opening =>
                    days.Where(day => day.DayOfWeek == opening.Day)
                        .Select(day => On(day, opening, from))
                        .Where(time => time.To > now && time.To > time.From)
                        .Take(1)
                )
                .Select(time =>
                {
                    var (a, z) = (TimeZoneInfo.ConvertTime(time.From, to), TimeZoneInfo.ConvertTime(time.To, to));
                    return new OpeningDay(
                        a.DayOfWeek,
                        TimeOnly.FromDateTime(a.DateTime),
                        TimeOnly.FromDateTime(z.DateTime)
                    );
                })
                .Distinct(),
        ];
    }

    // ---- in words ----

    /// <summary>
    /// "Open now · closes 1:00 AM", "Opens today 9:00 PM", "Next opening cancelled · Opens Friday 9:00 PM", or "Closed"
    /// if there is nothing in the next two weeks. "" without hours, and if this PC doesn't know their zone. Lead: how
    /// many letters at the start have a color of their own. Good: green, otherwise red. It is the same for a whole
    /// minute.
    /// </summary>
    public static (string Text, int Lead, bool Good) Line(OpeningHours? hours, DateTimeOffset now, TimeZoneInfo reader)
    {
        if (hours == null || Zone(hours.Zone) == null)
            return ("", 0, false);
        var all = Next(hours, now);
        if (all.Count == 0)
            return ("Closed", 0, false);
        var (today, from, to) = (
            TimeZoneInfo.ConvertTime(now, reader).Date,
            TimeZoneInfo.ConvertTime(all[0].From, reader),
            TimeZoneInfo.ConvertTime(all[0].To, reader)
        );

        // From a week on the name of a day would be taken for the one that comes first.
        string When(DateTimeOffset t) =>
            $"{(t.Date - today).Days switch { 0 => "today", 1 => "tomorrow", < 7 => t.DayOfWeek.ToString(), _ => t.ToString("MMM d,", CultureInfo.InvariantCulture) }} {Clock(t)}";

        string Clock(DateTimeOffset t) => Opening.Clock(TimeOnly.FromDateTime(t.DateTime));
        var open = from <= now;
        var text =
            !open ? $"Opens {When(from)}"
            : to > now.AddDays(7) ? Now /* it never closes */
            : $"{Now}{Dot}closes {(to < now.AddDays(1) ? Clock(to) : When(to))}";
        // If another one comes before the one that is cancelled, that isn't the next.
        return Cancelled(hours, now) && !all.Any(time => time.From > now && time.From < hours.Skip)
            ? (Off + Dot + text, Off.Length, false)
            : (text, open ? Now.Length : 0, open);
    }

    /// <summary>"9:00 PM", as the plugin writes every time.</summary>
    public static string Clock(TimeOnly time) => time.ToString("h:mm tt", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^([0-9]{1,2})(?::?([0-9]{2}))?(am|pm)?\z")]
    private static partial Regex TimeRule();

    /// <summary>
    /// "9 PM", "9:30pm", "21:00" and "2130" are times, also with other spaces and with dots in them. Null for
    /// everything else, and for a "9" by itself: that could be both.
    /// </summary>
    public static TimeOnly? Time(string typed)
    {
        var match = TimeRule()
            .Match(string.Concat(typed.Where(c => c != '.' && !char.IsWhiteSpace(c))).ToLowerInvariant());
        if (!match.Success || (!match.Groups[2].Success && !match.Groups[3].Success))
            return null;
        var (hour, minute, half) = (
            int.Parse(match.Groups[1].ValueSpan),
            match.Groups[2].Success ? int.Parse(match.Groups[2].ValueSpan) : 0,
            match.Groups[3].Value
        );
        if (half != "")
        {
            if (hour is 0 or > 12)
                return null;
            hour = hour % 12 + (half == "pm" ? 12 : 0);
        }
        return hour < 24 && minute < 60 ? new(hour, minute) : null;
    }
}
