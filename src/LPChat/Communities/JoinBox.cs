// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Joining with a code or an invite: first a preview of what it leads to, then Join. The preview shows the name, the
/// tags and the bio, and of a venue its hours.
/// </summary>
internal sealed class JoinBox(Shared shared)
{
    private readonly Glance glance = new();
    private readonly BioBox bio = new("join-bio");
    private BeforeJoining? found;
    private Task<string?>? request; // the last request: what a code leads to, or joining

    internal const string Adults = "This venue is for adults only.";
    private const string GroupAdults = "This group is for adults only.";

    /// <summary>
    /// On the button that joins a venue or group for adults, here and at its house. With this click the player confirms
    /// their age.
    /// </summary>
    internal static string OfAge => Theme.Short(Theme.Room - Theme.Px(28), "I'm 18 or older, join", "I'm 18+, join");

    /// <summary>There is a preview to show in place of the box with the code.</summary>
    public bool Open => found != null;

    /// <summary>The invite that the preview is about, or null.</summary>
    public Invite? Invite => found?.Invite;

    /// <summary>Still waiting for an answer.</summary>
    public bool Busy => request is { IsCompleted: false };

    /// <summary>
    /// Asks what this code leads to. An error is shown above the voice bar, and the box stays as it is.
    /// </summary>
    public void Ask(string code)
    {
        if (Busy)
            return;
        shared.Quiet(); // the last message was about another code
        request = shared.Voice.Communities.Look(code, v => found = v);
    }

    /// <summary>The same for an invite.</summary>
    public void Ask(Invite invite)
    {
        Close();
        shared.Quiet();
        request = shared.Voice.Communities.Look(invite, v => found = v);
    }

    public void Close()
    {
        found = null;
        glance.Seen(null);
    }

    /// <summary>
    /// The preview. `joined`: gets the id of the community. `declined`: the player doesn't want to join.
    /// </summary>
    public void Draw(Action<string> joined, Action declined)
    {
        if (found is not { } community)
            return;
        if (community.Member)
        {
            Close();
            shared.Say(
                shared.Now.Communities.Find(community.Id) is { } known
                    ? $"You are already in {known.Name}."
                    : "You are already in it."
            );
            joined(community.Id);
            return;
        }
        // the kind of what was found: a code of the other page works here too, and opens there
        var (isGroup, noun) = (community.Kind == CommunityKind.Group, Texts.Noun(community.Kind));
        var page = community.Page;
        Theme.Box();
        Theme.Hint($"You're about to join this {noun}");
        PlaceName.Title(community.Name, page.Look);
        if (page.Tags.Count > 0)
        {
            Theme.Gap(6);
            VenueAbout.Tags(page.Tags);
        }
        if (page.Bio != "")
        {
            Theme.Gap(8);
            bio.Draw(page.Bio);
        }
        if ((community.Closed || community.VipsOnly) && !isGroup)
        {
            Theme.Gap(6);
            Theme.Hint(Texts.Shut(community.VipsOnly ? Door.VipsOnly : Door.Closed));
        }
        else if (VenueHours.Line(page.Hours, DateTimeOffset.Now) is { Text.Length: > 0 } hours)
        {
            Theme.Gap(6);
            DrawHours(hours);
        }
        Theme.Gap(10);
        Theme.Hint("Run by players, not by LPChat.");
        if (page.ForAdults)
        {
            Theme.Gap(10);
            Theme.Hint(isGroup ? GroupAdults : Adults, Theme.Red);
        }
        Theme.Gap(10);
        var (right, joinText) = (ImGui.GetCursorScreenPos().X + Theme.Room, page.ForAdults ? OfAge : "Join");
        // The preview appears by itself, and the last click may have been meant for what was there before.
        if (Theme.Button("join-go", joinText, Kind.Go, enabled: glance.Seen(community) && !Busy))
            request = community.Invite is { } invite
                ? shared.Voice.Communities.Join(invite, joined)
                : shared.Voice.Communities.Join(community.Code, joined, community.Name);
        Theme.Beside(Theme.ButtonWide("Not now") + Theme.Px(8 + 26)); // and the flag, at the right
        if (Theme.Button("join-no", "Not now"))
            declined();
        var (declineAt, below, place) = (
            ImGui.GetItemRectMin(),
            ImGui.GetCursorScreenPos(),
            "join " + (community.Invite?.Id ?? community.Code)
        );
        ImGui.SetCursorScreenPos(new(right - Theme.Px(26), declineAt.Y + Theme.Px((38 - 26) / 2)));
        if (Theme.Ico("join-report", Icon.Flag, Theme.Dim with { W = 0.55f }, $"Report this {noun}", 26, 26, 16))
            shared.VenueReport.Toggle(place);
        ImGui.SetCursorScreenPos(below);
        shared.VenueReport.Draw(
            place,
            $"Report {community.Name}",
            (reason, text) => shared.Voice.Communities.Report(community, reason, text),
            community.Kind,
            boxed: false
        );
        Theme.EndBox();
    }

    /// <summary>The first words in a color of their own. What has no room beside them goes below.</summary>
    private static void DrawHours((string Text, int Lead, bool Good) hours)
    {
        var (at, lead, rest) = (ImGui.GetCursorScreenPos(), hours.Text[..hours.Lead], hours.Text[hours.Lead..]);
        var width = lead == "" ? 0 : Theme.Wide(lead, Size.Small);
        if (lead != "")
        {
            Theme.Put(at, lead, hours.Good ? Theme.Live : Theme.Off, Size.Small);
            ImGui.Dummy(new(width, Theme.High(Size.Small)));
        }
        if (width + Theme.Wide(rest, Size.Small) > Theme.Room)
            rest = rest.TrimStart(' ', '\u00b7');
        else
            ImGui.SetCursorScreenPos(at + new Vector2(width, 0));
        Theme.Words(rest, Theme.Text, Size.Small, Theme.Room);
    }
}
