// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Offers the venue that belongs to the house we have just entered. Can be dragged, and goes away with either button or
/// on leaving the house.
/// </summary>
internal sealed class HouseBox(Shared shared)
{
    private readonly Glance glance = new();

    public void Draw(VoiceStatus status)
    {
        if (!shared.Settings.HasConsent)
            return;
        if (
            status.Communities.Here is not { } community
            || (status.Channel.Where is Destination.Channel channel && channel.CommunityId == community.Id)
        )
        {
            glance.Seen(null);
            return;
        }
        Theme.Push();
        var screen = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(
            screen.Pos + screen.Size * new Vector2(0.5f, 0.2f),
            ImGuiCond.FirstUseEver,
            new(0.5f, 0)
        );
        ImGui.SetNextWindowSize(new(Theme.Px(360), 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(16), Theme.Px(14)));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Card);
        var visible = ImGui.Begin(
            "##lpchat-house",
            ImGuiWindowFlags.NoDecoration
                | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoFocusOnAppearing
                | ImGuiWindowFlags.NoNav
        );
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
        if (visible)
        {
            var spot = ImGui.GetCursorScreenPos();
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Venue,
                spot + new Vector2(0, Theme.Px(4)),
                Theme.Px(20),
                Theme.Gold
            );
            var room = Theme.Room - Theme.Px(30);
            if (
                Theme.PutCut(
                    spot + new Vector2(Theme.Px(30), 0),
                    room,
                    community.Name,
                    Theme.Text,
                    Size.Big,
                    bold: true
                )
            )
                Theme.TipHere(spot, new(Theme.Room, Theme.High(Size.Big)), community.Name);
            ImGui.Dummy(new(1, Theme.High(Size.Big)));
            Theme.Gap(4);
            Theme.Words(
                $"This house has voice{(community.OwnerName == "" ? "" : $", run by {Who.Full(community.OwnerName)}")}. {Texts.MicThere(shared.Settings)}",
                Theme.Dim,
                width: Theme.Room
            );
            if (community.ForAdults)
            {
                Theme.Gap(10);
                Theme.Hint(JoinBox.Adults, Theme.Red);
            }
            Theme.Gap(12);
            // the box appears by itself, so a click right then doesn't count
            if (
                Theme.Button(
                    "house-join",
                    community.ForAdults ? JoinBox.OfAge : "Join voice",
                    Kind.Go,
                    enabled: glance.Seen(community)
                )
            )
                shared.Voice.Communities.JoinHouse();
            Theme.Beside(Theme.ButtonWide("Not now"));
            if (Theme.Button("house-no", "Not now"))
                shared.Voice.Communities.DismissHouse();
        }
        ImGui.End();
        Theme.Pop();
    }
}
