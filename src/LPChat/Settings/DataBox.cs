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
/// Settings > Privacy: deletes the player's data on the server after one question that says what goes and what stays.
/// Whoever still owns a venue or group reads what to do about it first. Once the server has done it this page is gone,
/// so what follows is in <see cref="VoiceController"/> and <see cref="VoicePlugin"/>.
/// </summary>
internal sealed class DataBox(Shared shared)
{
    private static readonly string[] goes =
    [
        "Your name, contacts and blocks",
        "Your profile and Twitch link",
        "Your memberships and roles",
    ];

    private static readonly string[] stays =
    [
        "Your other characters",
        "Bans, warnings, mutes and blocks by others",
        "What you added to venues, without your name",
        "Reports of the last 30 days",
        "What is in a venue's history, for 30 days",
        "The server's log, for up to three months",
        "Backups, until they are too old",
        "What the law asks us to keep, for as long as it says",
    ];

    private readonly VoiceController voice = shared.Voice;

    private bool open;
    private bool settingsToo; // the settings on this PC as well. Only the player ticks it
    private string error = "";
    private int lastFrame; // the frame in which this was drawn last
    private Task<string?>? deleting;

    public void Draw()
    {
        var (was, busy) = (lastFrame, deleting is { IsCompleted: false });
        var elsewhere = (lastFrame = ImGui.GetFrameCount()) - was > 1;
        if (elsewhere && !busy)
            (open, settingsToo, error, deleting) = (false, false, "", null); // back from another page: asks anew
        if (deleting is { IsCompletedSuccessfully: true, Result: var why })
            (deleting, error) = (null, why ?? "");
        if (!open)
        {
            if (Theme.Button("delete-data", "Delete my data", Kind.Bad))
                (open, settingsToo, error) = (true, false, "");
            Theme.Gap(14);
            return;
        }

        var before = voice.BeforeDeleting();
        var owned = shared.Now.Communities.List.Where(v => v.Me.Owner).ToList();
        var may = before == "" && owned.Count == 0;
        Theme.Box();
        Theme.BoxHead("Delete your data?");
        if (may || busy)
            Question(busy);
        else if (before != "")
            Theme.Words(before == "connecting" ? "Connecting..." : Why(before));
        else
            Owned(owned);
        if (error != "" && error != before)
        {
            Theme.Gap(8);
            Theme.Words(Why(error), Theme.Off);
        }
        Theme.Gap(10);
        if (may || busy)
        {
            if (Theme.Button("delete-data-yes", busy ? "Deleting..." : "Delete my data", Kind.End, enabled: !busy))
                (deleting, error) = (voice.DeleteMyData(settingsToo), "");
            Theme.Beside(Theme.ButtonWide("Cancel"));
        }
        if (Theme.Button("delete-data-no", "Cancel", enabled: !busy))
            open = false;
        Theme.EndBox();
    }

    private void Question(bool busy)
    {
        Theme.Words($"This is for {Who.Full(voice.CharacterName ?? "")}. It can't be undone.");
        Theme.Gap(10);
        Points("Deleted on the server:", goes);
        Theme.Gap(8);
        Points("What stays:", stays);
        Theme.Gap(8);
        Theme.Words("Voice goes off, and your contacts just don't see you any more.");
        Theme.Gap(10);
        if (Theme.Tick("delete-settings", "Also delete my settings on this PC", settingsToo) && !busy)
            settingsToo = !settingsToo;
        if (settingsToo)
            Theme.Hint(
                OurServer.IsBuiltIn
                    ? "Your keys, volumes and notes, and whom you muted or blocked."
                    : "Your keys, volumes and notes, whom you muted or blocked, and your connection code."
            );
    }

    /// <summary>The venues and groups that the player has to hand over or delete first.</summary>
    private void Owned(List<CommunityView> owned)
    {
        Theme.Words("Give these to someone else or delete them first:");
        Theme.Gap(8);
        for (var i = 0; i < owned.Count; i++)
        {
            if (i > 0)
                Theme.Beside(MathF.Min(Theme.ButtonWide(owned[i].Name), Theme.Room));
            if (Theme.Button("owned " + owned[i].Id, owned[i].Name, most: Theme.Room))
                shared.GoCommunity(owned[i].Id);
        }
    }

    private static void Points(string head, string[] lines)
    {
        Theme.Words(head, bold: true);
        foreach (var line in lines)
        {
            var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
            ImGui
                .GetWindowDrawList()
                .AddCircleFilled(
                    at + new Vector2(Theme.Px(5), Theme.High(Size.Normal) / 2),
                    Theme.Px(2.5f),
                    Theme.U32(Theme.Gold),
                    12
                );
            ImGui.BeginGroup();
            ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(18), 0));
            Theme.Words(line, width: wide - Theme.Px(18));
            ImGui.EndGroup();
        }
    }

    /// <summary>
    /// Why the data isn't deleted. After it is, the page of the first visit shows instead of this one.
    /// </summary>
    internal static string Why(string code) =>
        code switch
        {
            "connect-first" => "Connect first. The server has to delete it.",
            "delete-unsure" => "The connection was lost. Nothing on this PC is deleted. Try again.",
            "delete-not-yet" => "The server still has your data. Try again.",
            "bad-request" => OurTexts.Named("This voice server is too old for that. Ask whoever runs it."),
            _ => Texts.Explain(code),
        };
}
