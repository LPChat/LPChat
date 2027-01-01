// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>The people of a community for its owner and staff, and who is banned.</summary>
internal sealed partial class CommunityPage
{
    private void DrawPeople(CommunityView community)
    {
        if (
            Theme.Seg(
                "people",
                [$"People {community.People.Count}", $"Banned {community.Banned.Count}"],
                showBanned ? 1 : 0
            )
            is >= 0
                and var segment
        )
            (showBanned, search) = (segment == 1, "");
        if ((showBanned ? community.Banned : community.People).Count > 8 || search != "")
        {
            Theme.Beside(Theme.Px(150), 10);
            Theme.Input("search-people", "Search people", ref search, 40, Theme.Room);
        }
        Theme.Gap(8);
        if (showBanned)
        {
            DrawBanned(community);
            return;
        }
        var found = Matching(community.People);
        if (found.Count == 0)
            Theme.Words("Nobody here has that name.", Theme.Dim);
        else if (community.People.Count == 1)
            Theme.Words(
                community.Me.Owner
                    ? "Nobody else yet. Copy the code in Manage and send it to them."
                    : "Nobody else yet.",
                Theme.Dim
            );
        var twins = Who.Twins(found.Select(p => p.Name));
        Theme.Rows(found.Count, (n, at, full) =>
        {
            ImGui.PushID(found[n].Id);
            DrawMember(community, found[n], twins, at, full);
            ImGui.PopID();
        });
    }

    /// <summary>Whom the search finds.</summary>
    private IReadOnlyList<CommunityPerson> Matching(IReadOnlyList<CommunityPerson> all) =>
        search.Trim() == "" ? all : [.. all.Where(p => PersonName.Has(p.Name, shared.IdOf(p.Look), search.Trim()))];

    private void DrawMember(
        CommunityView community,
        CommunityPerson person,
        IReadOnlySet<string> twins,
        Vector2 at,
        float full
    )
    {
        var (rowHeight, right) = (Theme.RowHigh, at.X + full - Theme.Px(2));

        void Place(float width, float height)
        {
            right -= width;
            ImGui.SetCursorScreenPos(new(right, at.Y + (rowHeight - Theme.Px(height)) / 2));
        }

        // in a narrow window that is only on the card, like the roles
        var (canRemove, canMute) = (MayRemove(community, person), MayAct(community, person) && !Theme.Tight);
        var canPick = !Theme.Tight && Marks.MayPick(voice, community, person);
        if (canRemove || canMute)
        {
            // The microphones line up, also beside a DJ, whom staff can't kick or ban.
            Place(Theme.Px(30), 34);
            if (
                canRemove
                && Theme.Ico("ban " + person.Name, Icon.Ban, Theme.Red, $"Ban from this {Texts.Noun(community)}")
            )
                shared.Card.Ask(person.Name, person.Id, ban: true);
            Place(Theme.Px(30), 34);
            using (Theme.Tools(at, new(full, rowHeight)))
                if (
                    canRemove
                    && Theme.Ico(
                        "kick " + person.Name,
                        Icon.Boot,
                        Theme.Text,
                        $"Kick from this {Texts.Noun(community)}"
                    )
                )
                    shared.Card.Ask(person.Name, person.Id, ban: false);
            if (canMute)
            {
                var silenced = person.StaffMuted || person.StaffDeafened;
                Place(Theme.Px(30), 34);
                using (silenced ? default : Theme.Tools(at, new(full, rowHeight)))
                    if (
                        Theme.Ico(
                            "server-mute " + person.Name,
                            silenced ? Icon.MicOff : Icon.Mic,
                            silenced ? Theme.Red : Theme.Text,
                            StaffWords.MuteTip(community, person, TimedMute.Left(voice, person.MutedUntil))
                        )
                    )
                        StaffActs.Mute(shared, community, person);
            }
            right -= Theme.Px(8);
        }
        else if (canPick)
            right -= Theme.Px(3 * 30 + 8); // the owner's own, in line with the others
        if (canPick)
        {
            Place(Theme.Px(Theme.Narrow ? 130 : 170), 38);
            Marks.Pick(shared, community, person, "role " + person.Name, Theme.Px(Theme.Narrow ? 130 : 170));
            right -= Theme.Px(8);
        }
        var textAt = at + new Vector2(Theme.Px(2), Theme.Px(5));
        var room = right - textAt.X - Theme.Px(4);
        var whereabouts =
            community.Channels.FirstOrDefault(c => c.Inside.Any(i => i.Id == person.Id))?.Name is { } channelName
                ? $"In {channelName}"
            : person.Here ? "In a channel"
            : "Not in voice";
        var own = shared.IdOf(person.Look);
        if (own != null)
            whereabouts = $"{Who.In(twins, person.Name)} \u00b7 {whereabouts}";
        var staffState = StaffWords.Quiet(community, person, TimedMute.Left(voice, person.MutedUntil));
        // In red after the channel. Without room for both it comes first, so that the channel's name is cut off.
        var staffStateFirst = staffState != "" && Theme.Wide($"{whereabouts} \u00b7 {staffState}", Size.Small) > room;
        var (more, tail) =
            staffStateFirst ? (staffState, $" \u00b7 {whereabouts}")
            : staffState != "" ? ($"{whereabouts} \u00b7 ", staffState)
            : (whereabouts, "");
        if (
            Theme.Words2(
                "member " + person.Name,
                textAt,
                room,
                rowHeight - Theme.Px(10),
                Who.In(twins, person.Name),
                more,
                moreColor: staffStateFirst ? Theme.Red : null,
                marks: spot => Marks.Draw(spot, person, Theme.High(Size.Normal), community, shared),
                marksWide: Marks.Wide(person, community, shared),
                tail: tail,
                tailColor: staffStateFirst ? Theme.Dim : Theme.Red,
                own: own,
                player: person.Name
            )
        )
            shared.Card.Show(person.Name, person.Id);
        if (person.Name != voice.CharacterName && Theme.RightClicked(at, new(full, rowHeight)))
            shared.OpenMenu(m => shared.Menus.Person(m, person.Name, community.Id, person.Id));
    }

    // ---- who is banned ----

    /// <summary>
    /// The rows of the banned as they are laid out. Every note has to be measured for that, so it is only done again
    /// when the list, the search, the width or the font changes. Tops: where each row begins, and the end of the last
    /// one. Short: the notes seen so far, cut to fit.
    /// </summary>
    private sealed record BanLayout(
        IReadOnlyList<CommunityPerson> All,
        string Search,
        float Width,
        float LetterWidth,
        IReadOnlyList<CommunityPerson> Found,
        IReadOnlySet<string> Twins,
        float[] Tops,
        string?[] Short
    );

    private BanLayout? banLayout;

    private BanLayout LayOutBans(IReadOnlyList<CommunityPerson> banned, float width)
    {
        var letterWidth = Theme.Wide(Theme.Measure, Size.Small);
        if (
            banLayout is { } layout
            && layout.All == banned
            && layout.Search == search
            && layout.Width == width
            && layout.LetterWidth == letterWidth
        )
            return layout;
        var found = Matching(banned);
        var tops = new float[found.Count + 1];
        for (var i = 0; i < found.Count; i++)
            tops[i + 1] = tops[i] + BanHeight(found[i].Ban, width);
        return banLayout = new(
            banned,
            search,
            width,
            letterWidth,
            found,
            Who.Twins(found.Select(p => p.Name)).ToHashSet(),
            tops,
            new string?[found.Count]
        );
    }

    private void DrawBanned(CommunityView community)
    {
        if (community.Banned.Count == 0)
        {
            Theme.Words($"Nobody is banned from this {Texts.Noun(community)}.", Theme.Dim);
            return;
        }
        var layout = LayOutBans(community.Banned, Theme.Room);
        var (start, count) = (ImGui.GetCursorScreenPos(), layout.Found.Count);
        if (count == 0)
            Theme.Words("Nobody here has that name.", Theme.Dim);
        else
        {
            // Only what is in view is drawn.
            var (top, bottom) = (
                ImGui.GetWindowPos().Y - start.Y,
                ImGui.GetWindowPos().Y + ImGui.GetWindowHeight() - start.Y
            );
            if (Theme.Seen != null)
                (top, bottom) = (0, float.MaxValue);
            var i = Array.BinarySearch(layout.Tops, top);
            for (i = i >= 0 ? i : Math.Max(0, ~i - 1); i < count && layout.Tops[i] < bottom; i++)
            {
                var at = start + new Vector2(0, layout.Tops[i]);
                Theme.Rule(at, layout.Width);
                ImGui.PushID(layout.Found[i].Id);
                DrawBan(community, layout, i, at);
                ImGui.PopID();
            }
            Theme.Rule(start + new Vector2(0, layout.Tops[count]), layout.Width);
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new(layout.Width, layout.Tops[count] + 1));
        }
        Theme.Gap(12);
        Theme.Hint("Only the owner and staff see this list and its notes.");
    }

    private const int NoteLines = 2;

    /// <summary>The width of the text beside the button.</summary>
    private static float BanWidth(float full) => full - Theme.ButtonWide("Unban") - Theme.Px(2 + 12 + 2);

    /// <summary>The width of a note inside its box.</summary>
    private static float NoteWidth(float full) => BanWidth(full) - Theme.Px(3 + 10 + 10);

    /// <summary>The height of that box: one line, or two for any longer note.</summary>
    private static float NoteHeight(string note, float full) =>
        Theme.Px(2 * 6) + (Theme.Wide(note, Size.Small) <= NoteWidth(full) ? 1 : NoteLines) * Theme.High(Size.Small);

    private static float BanHeight(BanInfo? ban, float full) =>
        Theme.Px(2 * 12)
        + Theme.High(Size.Normal)
        + Theme.High(Size.Small) * (Texts.BannedBy(ban) == "" ? 1 : 2)
        + (ban is { Note: { Length: > 0 } note } ? Theme.Px(5) + NoteHeight(note, full) : Theme.High(Size.Small));

    /// <summary>Who, until when, by whom, and why.</summary>
    private void DrawBan(CommunityView community, BanLayout layout, int index, Vector2 at)
    {
        var (person, bannedBy, textWidth, smallLine) = (
            layout.Found[index],
            Texts.BannedBy(layout.Found[index].Ban),
            BanWidth(layout.Width),
            Theme.High(Size.Small)
        );
        var lineAt = at + new Vector2(Theme.Px(2), Theme.Px(12));
        Theme.Words2(
            "banned " + person.Name,
            lineAt,
            textWidth,
            Theme.High(Size.Normal) + smallLine,
            Who.In(layout.Twins, person.Name),
            Texts.BanEnd(person.Ban),
            arrow: false,
            moreColor: Theme.Text,
            click: false
        );
        lineAt.Y += Theme.High(Size.Normal) + smallLine;
        if (bannedBy != "")
        {
            Theme.PutCut(lineAt, textWidth, bannedBy, Theme.Dim, Size.Small);
            lineAt.Y += smallLine;
        }
        if (person.Ban is not { Note: { Length: > 0 } note })
            Theme.Put(lineAt, "No note", Theme.Dim, Size.Small);
        else
        {
            var (shortNote, draw) = (
                layout.Short[index] ??= Shorten(note, NoteWidth(layout.Width)),
                ImGui.GetWindowDrawList()
            );
            var box = new Vector2(textWidth, NoteHeight(note, layout.Width));
            lineAt.Y += Theme.Px(5);
            draw.AddRectFilled(lineAt, lineAt + box, Theme.U32(Theme.Nav), Theme.Px(4));
            draw.AddRectFilled(
                lineAt,
                lineAt + new Vector2(Theme.Px(3), box.Y),
                Theme.U32(Theme.Red),
                Theme.Px(4),
                ImDrawFlags.RoundCornersLeft
            );
            ImGui.SetCursorScreenPos(lineAt + new Vector2(Theme.Px(3 + 10), Theme.Px(6)));
            Theme.Words(shortNote, Theme.Text, Size.Small, NoteWidth(layout.Width));
            if (!ReferenceEquals(shortNote, note))
                Theme.TipHere(lineAt, box, note);
        }
        ImGui.SetCursorScreenPos(
            new(at.X + layout.Width - Theme.ButtonWide("Unban") - Theme.Px(2), at.Y + Theme.Px(12))
        );
        if (Theme.Button("unban " + person.Name, "Unban"))
            StaffActs.Unban(shared, community, person);
    }

    /// <summary>As much of a note as fits into its lines, with dots at the end if that isn't all of it.</summary>
    private static string Shorten(string note, float width)
    {
        bool Fits(string text) =>
            Theme.WrappedHigh(text, Size.Small, width) < (NoteLines + 0.5f) * Theme.High(Size.Small);

        string Cut(int length) =>
            note[..(length > 0 && char.IsHighSurrogate(note[length - 1]) ? length - 1 : length)].TrimEnd() + "...";

        if (Fits(note))
            return note;
        var (fits, over) = (0, note.Length);
        while (over - fits > 1)
        {
            var half = (fits + over) / 2;
            if (Fits(Cut(half)))
                fits = half;
            else
                over = half;
        }
        return Cut(fits);
    }
}
