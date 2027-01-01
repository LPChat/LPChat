// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What only the owner of a venue or group can change: how people get in, the house of a venue, who owns it, and taking
/// back what somebody did.
/// </summary>
internal sealed class ManageTab(Shared shared, HistoryBox history) : IEdit
{
    private readonly VoiceController voice = shared.Voice;
    private readonly OwnCodeBox ownCode = new(shared);
    private readonly Outside besideCode = new();
    private CommunityView? shown; // as it was drawn last
    private Task? renaming; // on its way
    private bool confirmingReplace;
    private bool showDanger;
    private string newName = "";
    private string typedName = "";
    private string openSection = "";
    private string? newOwnerId;

    public void Close()
    {
        (confirmingReplace, showDanger, newName, typedName, openSection, newOwnerId) = (false, false, "", "", "", null);
        (shown, renaming) = (null, null);
        ownCode.Close();
    }

    // ---- what was changed and not saved ----

    public bool Saving => renaming is { IsCompleted: false };

    public bool Changed =>
        !Saving
        && openSection == "rename-venue"
        && shown != null
        && newName.Trim() is { Length: > 0 } name
        && name != shown.Name;

    public bool Save()
    {
        if (shown == null)
            return false;
        Rename(shown);
        return true;
    }

    public void Leave() => Close();

    private void Rename(CommunityView community) =>
        renaming = CommunityPage.Then(voice.Communities.Rename(community, newName), () =>
        {
            if (openSection == "rename-venue")
                openSection = "";
        });

    public void Draw(CommunityView community)
    {
        shown = community;
        Theme.Heading("Invite people", first: true);
        DrawCode(community);
        if (!community.IsGroup)
            DrawHouse(community);

        Theme.Heading("Ownership");
        var isNewCode = HandOver.HasNewCode(community);
        const string Make = "Make a new one";
        const string Sure = "Replace the old code?";
        Theme.Opt(
            "Recovery code",
            $"Gets your {Texts.Noun(community)} back if this PC is lost.",
            Theme.TwiceWide(Make, Sure)
        );
        if (Theme.Twice("new-recovery", Make, Sure, Kind.Plain))
            voice.Communities.NewRecovery(community);
        Theme.Done();
        Theme.Hint(Texts.Recovery(community, isNewCode), isNewCode || !community.HasRecovery ? Theme.Gold : null);
        if (community.OldCodesUntil > DateTimeOffset.Now)
            Theme.Hint(
                $"This {Texts.Noun(community)} got a new owner. Until {HistoryBox.Day(community.OldCodesUntil)} the recovery code from before still takes it back, in case somebody had got into the owner's account.",
                Theme.Gold
            );
        Theme.Gap(10);
        if (Theme.Switch("danger", "Show rename, transfer and delete", showDanger))
            (showDanger, openSection, newName, typedName) = (!showDanger, "", community.Name, "");
        if (showDanger)
            DrawDanger(community);
        history.Draw(community);
    }

    private void DrawHouse(CommunityView community)
    {
        Theme.Heading("Your house");
        var (link, remove) = (community.House != null ? "Link this one" : "Link", "Remove link");
        Theme.Opt(
            "Link this house",
            community.House != null
                ? "A house is linked. Whoever enters it gets a Join button while new people can join and you or your staff are there."
                : "Visitors get a Join button while you or your staff are there.",
            ButtonsWidth(link, community.House != null ? remove : "")
        );
        if (Theme.Button("link-house", link))
            voice.Communities.LinkHouse(community, true);
        if (community.House != null)
        {
            ImGui.SameLine(0, Theme.Px(8));
            if (Theme.Button("unlink-house", remove))
                voice.Communities.LinkHouse(community, false);
        }
        Theme.Done();
    }

    private static float ButtonsWidth(string first, string second) =>
        Theme.ButtonWide(first) + (second == "" ? 0 : Theme.Px(8) + Theme.ButtonWide(second));

    /// <summary>The code that people join with, and the button to replace it.</summary>
    private void DrawCode(CommunityView community)
    {
        const string Customize = "Customize";
        var width = ButtonsWidth("Copy", "Replace") + (community.Perks ? Theme.Px(8) + Theme.ButtonWide(Customize) : 0);
        Theme.Opt(
            $"{Texts.NounBig(community)} code",
            $"{community.Code} \u00b7 {(community.Open ? "never expires" : "stopped for now")}",
            width,
            // in a narrow window with large letters one of them stands in a line of its own
            height: width > Theme.Room + 1 ? 38 + 8 + 38 : 38
        );
        if (Theme.Button("copy-code", "Copy"))
            shared.Actions.Copy(community.Code, "Code copied.");
        ImGui.SameLine(0, Theme.Px(8));
        if (Theme.Button("replace-code", "Replace"))
        {
            confirmingReplace = !confirmingReplace;
            ownCode.Close();
        }
        if (community.Perks)
        {
            Theme.Beside(Theme.ButtonWide(Customize));
            if (Theme.Button("own-code-box", Customize))
            {
                ownCode.Toggle(community);
                confirmingReplace = false;
            }
            besideCode.Opener();
        }
        Theme.Done();
        if (ownCode.Open)
        {
            var top = ImGui.GetCursorScreenPos();
            ownCode.Draw(community);
            // a press on another tab or page asks first if something was changed
            if (besideCode.Closes(community.Id, top, stays: ownCode.Saving || shared.Unsaved.WillAsk))
                ownCode.Close();
        }
        if (confirmingReplace)
        {
            Theme.Box();
            Theme.BoxHead($"The code {community.Code} stops working at once.", Theme.Gold);
            Theme.Words("Everyone who has joined stays.", Theme.Dim);
            Theme.Gap(10);
            if (Theme.Button("replace-yes", "Replace the code", Kind.End))
            {
                voice.Communities.NewCode(community);
                confirmingReplace = false;
            }
            Theme.Beside(Theme.ButtonWide("Keep the old one"));
            if (Theme.Button("replace-no", "Keep the old one"))
                confirmingReplace = false;
            Theme.EndBox();
        }
        if (
            Theme.Switch(
                "open",
                "Let new people join",
                community.Open,
                "Turn off to stop the code for now. Everyone already in stays."
            )
        )
            voice.Communities.SetOpen(community, !community.Open);
    }

    private void DrawDanger(CommunityView community)
    {
        void Choose(string id, string text, Kind kind = Kind.Plain)
        {
            if (Theme.Button(id, text, kind))
                (openSection, newName, typedName, newOwnerId) = (openSection == id ? "" : id, community.Name, "", null);
        }

        var (noun, delete) = (Texts.Noun(community), $"Delete {Texts.Noun(community)}");
        Choose("rename-venue", $"Rename {noun}");
        Theme.Beside(Theme.ButtonWide("Transfer"));
        Choose("transfer", "Transfer");
        Theme.Beside(Theme.ButtonWide(delete));
        Choose("delete-venue", delete, Kind.Bad);
        Theme.Gap(12);
        switch (openSection)
        {
            case "rename-venue":
                if (Theme.Ask("venue-rename", "New name", ref newName, 40, "Save", newName.Trim() != community.Name))
                    Rename(community);
                shared.Unsaved.Draw(this);
                break;
            case "transfer":
                var others = community.People.Where(p => !p.Owner).ToList();
                Theme.Hint(others.Count == 0 ? $"Nobody else is in this {noun} yet." : HandOver.Words(community));
                if (others.Count == 0)
                    break;
                Theme.Gap(6);
                if (
                    Theme.Pick(
                        "new-owner",
                        [.. others.Select(p => Who.Full(p.Name))],
                        others.FirstOrDefault(p => p.Id == newOwnerId) is { } chosen
                            ? Who.Full(chosen.Name)
                            : "Choose the new owner",
                        MathF.Min(Theme.Px(320), Theme.Room)
                    )
                    is >= 0
                        and var index
                )
                    newOwnerId = others[index].Id;
                Theme.Gap(8);
                if (
                    others.FirstOrDefault(p => p.Id == newOwnerId) is { } newOwner
                    && HandOver.Button("transfer-yes", voice, community, newOwner)
                )
                    (newOwnerId, openSection) = (null, "");
                break;
            case "delete-venue":
                Theme.Hint(
                    $"To delete the {noun}, type {community.Name}. Everyone is disconnected. For 30 days you can bring it back, from the list of {noun}s.{(community.HasRecovery ? " So can whoever has the recovery code." : "")}"
                );
                Theme.Gap(6);
                // closes all of it, or it would be one press away from being deleted again once it is brought back
                if (
                    Theme.Ask(
                        "venue-delete",
                        $"The {noun}'s name",
                        ref typedName,
                        40,
                        delete,
                        typedName == community.Name,
                        Kind.End
                    )
                )
                    CommunityPage.Then(voice.Communities.Delete(community, typedName), Close);
                break;
        }
        Theme.Gap(4);
    }
}
