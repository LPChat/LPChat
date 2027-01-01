// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// At the top of a venue: its tags, flyer, Discord and bio. A group only has a bio and tags. The owner and staff can
/// change them, see <see cref="AboutBox"/>, and everybody else can report them. The forms for reports about the flyer
/// and the banner open here too.
/// </summary>
internal sealed class VenueAbout(Shared shared)
{
    // the first one that fits
    private static readonly string[] addTexts =
    [
        "Add a bio, flyer, tags and Discord",
        "Add a bio and tags",
        "Add a bio",
    ];

    private static readonly ShownPart[] parts = Enum.GetValues<ShownPart>();

    private readonly AboutBox box = new(shared);
    private readonly BioBox bio = new("page-bio");
    private string? shownId; // the venue or group on screen
    private string[] reportPlaces = []; // where the form for each of the parts belongs

    /// <summary>Closes what was open here: another one is on screen, or the player went elsewhere.</summary>
    public void Close()
    {
        box.Close();
        if (ReportOpen)
            shared.VenueReport.Close();
        (shownId, reportPlaces) = (null, []);
    }

    private bool ReportOpen
    {
        get
        {
            foreach (var place in reportPlaces)
                if (shared.VenueReport.In(place))
                    return true;
            return false;
        }
    }

    /// <summary>Something is open that Escape closes.</summary>
    public bool Asks => box.Open || ReportOpen;

    public void Escape()
    {
        if (box.Open)
            box.Close();
        else
            shared.VenueReport.Close();
    }

    public void Draw(CommunityView community)
    {
        if (shownId != community.Id)
            (shownId, reportPlaces) = (
                community.Id,
                [.. parts.Select(part => VenueReport.PlaceOf(part, community.Id))]
            );
        box.Update(community);
        if (box.Open)
            box.Draw(community); // in place of what it changes
        else if (community.IsGroup && community.Page.Tags.Count == 0)
            DrawGroup(community);
        else
            DrawPage(community);
    }

    private void DrawPage(CommunityView community)
    {
        var (page, staff, hasFlyer) = (community.Page, AboutBox.MayEdit(community), shared.Flyers.Has(community));
        if (page.Tags.Count == 0 && page.Bio == "" && page.Discord == "" && (staff ? page.Flyer == null : !hasFlyer))
        {
            if (
                staff
                && Theme.Link(
                    "about-add",
                    addTexts.FirstOrDefault(text => Theme.Wide(text, Size.Small) <= Theme.Room, addTexts[^1])
                )
            )
                box.Show(community);
            if (staff)
                Theme.Gap(14);
            DrawReport(community);
            return;
        }
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.Px(6)); // closer to the name above
        var chips = new Chips(MathF.Max(Chips.TagHigh, Theme.Px(27)));
        foreach (var tag in page.Tags)
            chips.Tag(tag);
        if (hasFlyer)
            shared.Flyers.Word(community, chips.Next(shared.Flyers.WordWide, Chips.TagHigh), Chips.TagHigh);
        if (page.Discord != "")
        {
            ImGui.SetCursorScreenPos(chips.Next(Theme.Px(27), Theme.Px(27)));
            if (
                Theme.Ico(
                    "venue-discord",
                    Icon.Discord,
                    Theme.Discord,
                    $"Join their Discord: discord.gg/{page.Discord}",
                    27,
                    27,
                    19
                ) && LPChat.Core.Tags.InvitePage(page.Discord) is { } invitePage
            )
                shared.Browse(invitePage);
        }
        if (staff)
        {
            ImGui.SetCursorScreenPos(chips.Next(Theme.Wide("Edit", Size.Small), Theme.High(Size.Small)));
            if (Theme.Link("about-edit", "Edit"))
                box.Show(community);
        }
        else
        {
            ImGui.SetCursorScreenPos(chips.Next(Theme.Px(26), Theme.Px(26)));
            Flag(community, "Report this bio or its tags");
        }
        chips.End();
        if (page.Bio != "")
            Theme.Gap(8);
        bio.Draw(page.Bio);
        DrawReport(community);
        if (!ReportOpen)
            Theme.Gap(14); // the form has a gap of its own
    }

    /// <summary>A group without tags.</summary>
    private void DrawGroup(CommunityView community)
    {
        var hasTags = shared.Voice.Features >= ServerFeatures.GroupTags;
        var (written, staff) = (community.Page.Bio != "", AboutBox.MayEdit(community));
        if (written || staff)
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.Px(6)); // closer to the name above
        bio.Draw(community.Page.Bio);
        if (written)
            Theme.Gap(4);
        if (staff)
        {
            var text =
                written ? "Edit"
                : hasTags ? addTexts[^2]
                : addTexts[^1];
            if (Theme.Link(written ? "about-edit" : "about-add", text))
                box.Show(community);
        }
        else if (written)
            Flag(community, "Report this bio");
        DrawReport(community);
        if ((written || staff) && !ReportOpen)
            Theme.Gap(14); // the form has a gap of its own
    }

    private void Flag(CommunityView community, string tip)
    {
        if (Theme.Ico("about-report", Icon.Flag, Theme.Dim with { W = 0.55f }, tip, 26, 26, 16))
            shared.VenueReport.Toggle(VenueReport.PlaceOf(ShownPart.Page, community.Id));
    }

    /// <summary>The form for a report, if one is open here. It closes when what it is about is gone.</summary>
    private void DrawReport(CommunityView community)
    {
        for (var i = 0; i < parts.Length; i++)
        {
            if (!shared.VenueReport.In(reportPlaces[i]))
                continue;
            var part = parts[i];
            var picture = part switch
            {
                ShownPart.Flyer => community.Page.Flyer,
                ShownPart.Banner => community.Page.Banner,
                _ => null,
            };
            if (part != ShownPart.Page && picture == null)
                shared.VenueReport.Close();
            else
                shared.VenueReport.Draw(
                    reportPlaces[i],
                    part switch
                    {
                        ShownPart.Flyer => "Report this flyer",
                        ShownPart.Banner => "Report this banner",
                        _ => $"Report {community.Name}",
                    },
                    (reason, text) => shared.Voice.Communities.Report(community, part, reason, text),
                    community.Kind,
                    picture
                );
            return;
        }
    }

    /// <summary>The tags as chips, "18+" first and red. Also in the preview before joining.</summary>
    public static void Tags(IReadOnlyList<string> tags)
    {
        if (tags.Count == 0)
            return;
        var chips = new Chips(Chips.TagHigh);
        foreach (var tag in tags)
            chips.Tag(tag);
        chips.End();
    }
}
