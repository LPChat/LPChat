// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The box "About this venue" or "About this group", where the owner and staff edit the bio and the tags, and of a
/// venue the flyer and Discord. With perks the owner also has the look of its name and the banner here. Nothing but the
/// banner is sent before Save, and what they typed stays until all of it has been accepted.
/// </summary>
internal sealed class AboutBox(Shared shared) : IEdit
{
    /// <summary>The part of the box that a refusal is about. Rest: none of the fields.</summary>
    [Flags]
    private enum Part
    {
        Rest = 1,
        Bio = 2,
        Tags = 4,
        Discord = 8,
    }

    private readonly VoiceController voice = shared.Voice;
    private readonly BannerEdit banner = new(shared);
    private readonly NameEdit name = new(shared);
    private LongField bio = new(VenuePage.ShortBio, breaks: 10);
    private string? communityId; // the one this box is open for
    private bool isGroup;

    // the page as last received: what differs from it was changed by the player
    private VenuePage page = VenuePage.None;
    private IReadOnlyList<string> tags = [];
    private string invite = "";
    private string search = "";

    // Set after a tag was picked by typing: the search field gets the focus back. Otherwise that takes a click, because
    // the field takes the keyboard from the game, and the talk key with it.
    private bool refocusSearch;

    // Flyer: null if it wasn't changed. It waits for the texts by itself
    private (Task<string?> Texts, Task<string?> Name, Task<string?>? Flyer)? saving;
    private (string Code, Part About)? refused;

    public bool Open => communityId != null;

    /// <summary>Whether the box and its buttons are shown.</summary>
    public static bool MayEdit(CommunityView community) => community.Me.Owner || community.Me.Trusted;

    /// <summary>Whether the look of the name is in this box.</summary>
    private static bool MayPaint(CommunityView community) => community is { Perks: true, Me.Owner: true };

    private int LongestBio => isGroup ? VenuePage.ShortBio : VenuePage.LongestBio;

    public void Show(CommunityView community)
    {
        Close();
        (communityId, isGroup, page, tags, invite) = (
            community.Id,
            community.IsGroup,
            community.Page,
            community.Page.Tags,
            community.Page.Discord
        );
        name.Reset(community.Page.Look);
        bio = new(LongestBio, breaks: 10) { Text = community.Page.Bio };
        shared.Unsaved.Add(this);
    }

    /// <summary>
    /// Discards what wasn't saved, also a chosen picture, and ignores an answer that is still on its way.
    /// </summary>
    public void Close()
    {
        if (communityId == null)
            return;
        (communityId, search, refocusSearch, saving, refused) = (null, "", false, null, null);
        banner.Close();
        if (!isGroup)
            shared.Flyers.Close();
    }

    // ---- what was changed and not saved ----

    public bool Picks => true;
    public bool Saving => saving != null;

    public bool Changed =>
        Open
        && !Saving
        && (
            Bio != page.Bio
            || TagsChanged
            || invite.Trim() != page.Discord
            || name.Changed
            || (!isGroup && shared.Flyers.Changed)
        );

    public bool Save()
    {
        if (shared.Now.Communities.Find(communityId) is { } community)
            Save(community);
        return Saving;
    }

    public void Leave()
    {
        if (!Open)
            return;
        if (!isGroup)
            shared.Flyers.Leave(); // first, because closing the box stops a flyer that is being sent
        Close();
    }

    /// <summary>
    /// The bio as it would be saved. As long as nobody has typed it is the one of the page, because the field can't
    /// hold every letter.
    /// </summary>
    private string Bio => bio.Text == Folded.Plain(page.Bio) ? page.Bio : Names.Lines(bio.Text, LongestBio);
    private bool TagsChanged => !tags.SequenceEqual(page.Tags);

    /// <summary>
    /// Called before anything is drawn: handles a finished save and what others have changed. It may close the box.
    /// </summary>
    public void Update(CommunityView community)
    {
        if (!community.Perks)
            banner.Stop(community); // also one that is still on its way after the box was closed
        if (communityId == null)
            return;
        // the role can be lost while the box is open
        if (communityId != community.Id || !MayEdit(community))
        {
            Close();
            return;
        }
        if (!MayPaint(community))
            name.Reset(community.Page.Look);
        if (
            saving is ({ IsCompleted: true } texts, { IsCompleted: true } painted, var flyer)
            && flyer is null or { IsCompleted: true }
        )
        {
            saving = null;
            if (ErrorOf(texts) is { } code)
                refused = (code, PartOf(code));
            else if (ErrorOf(painted) is { } why)
                refused = (why, Part.Rest);
            else if (flyer == null || ErrorOf(flyer) == null) // a refused flyer is explained in its own part of the box
            {
                shared.Say("Saved.");
                Close();
                return;
            }
        }
        if (bio.Typing)
            return;
        if (!ReferenceEquals(community.Page, page))
            Merge(community.Page);
    }

    private static string? ErrorOf(Task<string?> answer) => answer.IsCompletedSuccessfully ? answer.Result : "error";

    /// <summary>
    /// Takes over what somebody else has changed. Where the player has typed, that stays, and counts once it is saved.
    /// </summary>
    private void Merge(VenuePage latest)
    {
        if (!TagsChanged)
            tags = latest.Tags;
        if (invite == page.Discord)
            invite = latest.Discord;
        name.Follow(latest.Look);
        if (Bio == page.Bio)
            bio.Text = latest.Bio;
        page = latest;
    }

    private void Save(CommunityView community)
    {
        if ((invite.Trim() == "" ? "" : Tags.Invite(invite)) is not { } inviteCode)
        {
            refused = ("bad-discord", Part.Discord);
            return;
        }
        refused = null;
        var texts =
            Bio == page.Bio && !TagsChanged && inviteCode == page.Discord
                ? Task.FromResult<string?>(null)
                : voice.Communities.SetAbout(community, Bio, tags, inviteCode);
        saving = (
            texts,
            !name.Changed || !MayPaint(community)
                ? Task.FromResult<string?>(null)
                : voice.Communities.SetNameLook(community, name.Chosen),
            !isGroup && shared.Flyers.Changed ? shared.Flyers.Save(community, texts) : null
        );
    }

    /// <summary>
    /// The part that an error code is about. A refused word is in the text that was changed, or if both were, in
    /// either.
    /// </summary>
    private Part PartOf(string code) =>
        code switch
        {
            "refused-word" => Bio != page.Bio == TagsChanged ? Part.Bio | Part.Tags
            : TagsChanged ? Part.Tags
            : Part.Bio,
            "bad-bio" => Part.Bio,
            "bad-tag" => Part.Tags,
            "bad-discord" or "own-discord" => Part.Discord,
            _ => Part.Rest,
        };

    // ---- drawing ----

    public void Draw(CommunityView community)
    {
        Theme.Box();
        Theme.BoxHead(isGroup ? "About this group" : "About this venue");
        Theme.Hint(
            "People see this before they join, and at the top of the page."
                + LastChanged(community.Page, voice.CharacterName)
        );
        Theme.Gap(10);
        ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 1f); // saving takes only a moment, and fading would flicker
        ImGui.BeginDisabled(saving != null); // no changes while it is being saved
        var (before, most) = (bio.Text, LongestBio);
        bio.Draw(
            "about-bio",
            isGroup ? "Who is it for? When do you meet?" : "What kind of place is it? What can people expect?",
            most > VenuePage.ShortBio ? 6 : 4,
            Theme.Room
        );
        if (bio.Text != before)
            ClearRefusal(Part.Bio);
        Theme.Gap(4);
        var counter = $"{bio.Text.Length} of {most}";
        Theme.Put(
            ImGui.GetCursorScreenPos() + new Vector2(Theme.Room - Theme.Wide(counter, Size.Small), 0),
            counter,
            Theme.Dim,
            Size.Small
        );
        ImGui.Dummy(new(Theme.Room, Theme.High(Size.Small)));
        DrawRefusal(Part.Bio);
        if (!isGroup || voice.Features >= ServerFeatures.GroupTags)
        {
            Section("Tags");
            DrawTags();
            DrawRefusal(Part.Tags);
        }
        if (!isGroup)
        {
            Section("Flyer (optional)");
            shared.Flyers.Edit(community);
            Section("Discord (optional)");
            DrawDiscord();
            DrawRefusal(Part.Discord);
        }
        if (MayPaint(community))
        {
            Section(name.Title);
            name.Draw(community.Name);
        }
        if (BannerEdit.Has(community))
        {
            Section("Banner");
            banner.Buttons(community);
            Theme.Gap(6);
            banner.Words(community);
        }
        DrawRefusal(Part.Rest);
        Theme.Gap(10);
        var asks = shared.Unsaved.AsksIn(this);
        if (!asks && Theme.Button("about-save", "Save", Kind.Go, enabled: saving == null))
            Save(community);
        ImGui.EndDisabled();
        ImGui.PopStyleVar();
        if (!asks)
        {
            Theme.Beside(Theme.ButtonWide("Cancel"));
            if (Theme.Button("about-cancel", "Cancel"))
                Close();
        }
        shared.Unsaved.Draw(this);
        Theme.EndBox();
    }

    private static void Section(string title)
    {
        Theme.Gap(12);
        Theme.Words(title, Theme.Dim, Size.Small, bold: true);
        Theme.Gap(8);
    }

    private void DrawRefusal(Part part)
    {
        if (refused is not { } refusal || !refusal.About.HasFlag(part))
            return;
        Theme.Gap(4);
        Theme.Hint(Texts.Explain(refusal.Code), Theme.Off);
    }

    private void ClearRefusal(Part part)
    {
        if (refused is { } refusal && refusal.About.HasFlag(part))
            refused = null;
    }

    /// <summary>" Last changed Dec 26 by you.", to follow another sentence, or "" if that isn't known.</summary>
    internal static string LastChanged(VenuePage page, string? ownName)
    {
        if (page.EditedAt is not { } editedAt)
            return "";
        var day = editedAt.LocalDateTime.ToString(
            editedAt.LocalDateTime.Year == DateTime.Now.Year ? "MMM d" : "MMM d, yyyy",
            CultureInfo.InvariantCulture
        );
        return $" Last changed {day}{(Names.IsCharacter(page.EditedBy) ? $" by {(page.EditedBy == ownName ? "you" : Who.Name(page.EditedBy))}" : "")}.";
    }

    private void DrawTags()
    {
        string? removed = null;
        string? picked = null;
        var (typed, focus) = (search.Trim() != "", refocusSearch);
        refocusSearch = false;
        if (tags.Count > 0)
        {
            var chips = new Chips(Theme.High(Size.Small) + Theme.Px(10), 7);
            foreach (var tag in tags)
                if (chips.Button("untag " + tag, tag, picked: true))
                    removed = tag;
            chips.End();
            Theme.Gap(10);
        }
        if (tags.Count >= VenuePage.MostTags)
            Theme.Hint($"That's all {VenuePage.MostTags}. Remove one to add another.");
        else
        {
            if (focus)
                ImGui.SetKeyboardFocusHere();
            var entered = Theme.Input(
                "about-search",
                "Search tags or make your own",
                ref search,
                60,
                Theme.Room,
                ImGuiInputTextFlags.EnterReturnsTrue
            );
            var (found, hint, invalid) = Tags.Suggest(
                search,
                tags,
                isGroup ? CommunityKind.Group : CommunityKind.Venue
            );
            typed = search.Trim() != "";
            Theme.Gap(typed ? 4 : 8);
            if (typed)
                foreach (var suggestion in found)
                {
                    if (Row("tag " + suggestion.Tag, suggestion.Tag, suggestion.Own ? "Your own tag" : ""))
                        picked = suggestion.Tag;
                }
            else
            {
                var chips = new Chips(Theme.High(Size.Small) + Theme.Px(8), 7);
                foreach (var suggestion in found)
                    if (chips.Button("tag " + suggestion.Tag, suggestion.Tag, picked: false))
                        picked = suggestion.Tag;
                chips.End();
            }
            if (hint != "")
            {
                // in line with the text of the rows
                ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(Theme.Px(10), Theme.Px(3)));
                Theme.Hint(hint, invalid ? Theme.Off : null);
            }
            if (entered && typed && found.Count > 0)
                picked = found[0].Tag;
        }
        if (removed == null && picked == null)
            return;
        if (removed != null)
            tags = [.. tags.Where(tag => tag != removed)];
        if (picked != null)
            (tags, search, refocusSearch) = (Tags.With(tags, picked), "", typed);
        ClearRefusal(Part.Tags);
    }

    /// <summary>A search result over the whole width. True when it was clicked.</summary>
    private static bool Row(string id, string text, string more)
    {
        var (padding, gap, size) = (
            Theme.Px(10),
            Theme.Px(12),
            new Vector2(Theme.Room, Theme.High(Size.Normal) + Theme.Px(12))
        );
        var clicked = Theme.Hit(id, size);
        var (at, textWidth) = (ImGui.GetItemRectMin(), size.X - 2 * padding);
        if (ImGui.IsItemHovered())
            ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(Theme.Up2), Theme.Px(6));
        if (Theme.PutCut(at + new Vector2(padding, Theme.Px(6)), textWidth, text, Theme.Text))
            Theme.Tip(text);
        var (free, moreWidth) = (textWidth - Theme.Wide(text) - gap, Theme.Wide(more, Size.Small));
        if (more != "" && free >= moreWidth)
            Theme.Put(
                at + new Vector2(size.X - padding - moreWidth, (size.Y - Theme.High(Size.Small)) / 2),
                more,
                Theme.Dim,
                Size.Small
            );
        return clicked;
    }

    private void DrawDiscord()
    {
        const string Prefix = "discord.gg/";
        var (at, full, icon, gap, height) = (
            ImGui.GetCursorScreenPos(),
            Theme.Room,
            Theme.Px(19),
            Theme.Px(6),
            Theme.Px(38)
        );
        var fieldLeft = icon + gap + Theme.Wide(Prefix) + gap;
        var below = full - fieldLeft < Theme.Txt(140); // in a narrow window the field has a line of its own
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Discord,
            at + new Vector2(0, (height - icon) / 2),
            icon,
            Theme.Discord
        );
        Theme.Put(at + new Vector2(icon + gap, (height - Theme.High(Size.Normal)) / 2), Prefix, Theme.Dim);
        if (below)
            ImGui.Dummy(new(full, height));
        else
            ImGui.SetCursorScreenPos(at + new Vector2(fieldLeft, 0));
        if (Theme.Input("about-invite", "your invite", ref invite, 200, below ? full : full - fieldLeft))
            ClearRefusal(Part.Discord);
        Theme.Gap(6);
        Theme.Hint("Use an invite that never expires. Discord's normal ones stop working after a while.");
    }
}
