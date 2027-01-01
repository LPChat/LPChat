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
/// Where a venue is: a line that guests copy with a click, and for the owner and staff the box to change it. Nothing is
/// sent before Save.
/// </summary>
internal sealed class AddressBox(Shared shared) : IEdit
{
    private static readonly string[] kinds = ["House", "Apartment"];
    private static readonly string[] buildings = ["Main", "Subdivision"];
    private static readonly string[] wards = Numbers(VenueAddress.Wards);
    private static readonly string[] plots = Numbers(VenueAddress.Plots);
    private static readonly string[] apartments = Numbers(VenueAddress.Apartments);

    private static string[] Numbers(int last) => [.. Enumerable.Range(1, last).Select(n => n.ToString())];

    private bool open;

    // the saved address as last seen, and the one in the box
    private VenueAddress? saved;
    private VenueAddress? draft;

    // what was in the box before a switch between House and Apartment, for switching back
    private VenueAddress? otherKind;
    private (Task<string?> Task, bool Removes)? saving;
    private string? shownId; // whose

    public void Close() => (open, saved, draft, otherKind, saving) = (false, null, null, null, null);

    // ---- what was changed and not saved ----

    public bool Saving => saving != null;
    public bool Changed => open && !Saving && draft != null && draft != saved;

    public bool Save()
    {
        if (shared.Now.Communities.Find(shownId) is not { } community)
            return false;
        Send(community, draft);
        return true;
    }

    public void Leave() => Close();

    private void SetDraft(VenueAddress? address) => (draft, otherKind) = (address, null);

    public void Draw(CommunityView community)
    {
        shownId = community.Id;
        var worlds = shared.Game.Worlds();
        var text = worlds.Words(community.Page.Address); // "" also for a world that the game doesn't know
        if (!community.Me.Owner && !community.Me.Trusted)
        {
            if (open)
                Close(); // no longer staff
            if (text != "" && DrawLine(text, "", "Click to copy the address"))
                shared.Actions.Copy(text, "Address copied.");
            return;
        }
        var current = text == "" ? null : community.Page.Address;
        if (DrawLine(text == "" ? "No address set" : text, text == "" ? "Add address" : "Edit", ""))
        {
            var opens = !open;
            Close();
            if (opens)
                (open, saved, draft) = (true, current, current);
        }
        if (!open)
            return;
        if (saving is var (task, removes) && task.IsCompleted)
        {
            saving = null;
            // an error is shown above the voice bar
            if (task is { IsCompletedSuccessfully: true, Result: null })
            {
                if (!removes)
                {
                    Close();
                    return;
                }
                SetDraft(null);
            }
        }
        // changed by somebody else: what was picked here stays
        if (saved != current)
            (draft, saved) = (draft == saved ? current : draft, current);
        DrawBox(community, worlds, current);
    }

    /// <summary>
    /// The pin, the address, which may take two lines, and a link. All of it is one button. True when it was clicked.
    /// </summary>
    private static bool DrawLine(string text, string link, string tip)
    {
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.Px(Theme.Narrow ? 4 : 10)); // closer to the line above
        var (at, left, linkWidth) = (
            ImGui.GetCursorScreenPos(),
            Theme.Px(17 + 8),
            link == "" ? 0 : Theme.Px(8) + Theme.Wide(link, Size.Small)
        );
        var width = MathF.Min(Theme.Room - left - linkWidth, MathF.Ceiling(Theme.Wide(text, Size.Small)));
        var size = new Vector2(
            left + width + linkWidth,
            MathF.Max(Theme.Px(18), Theme.WrappedHigh(text, Size.Small, width))
        );
        var clicked = Theme.Hit("address", size);
        var hovered = ImGui.IsItemHovered();
        Theme.Tip(tip);
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Pin,
            at + new Vector2(0, MathF.Round((Theme.High(Size.Small) - Theme.Px(17)) / 2)),
            Theme.Px(17),
            Theme.Gold
        );
        ImGui.SetCursorScreenPos(at + new Vector2(left, 0));
        Theme.Words(text, Theme.Text, Size.Small, width);
        if (link != "")
        {
            var (linkAt, underline) = (
                at + new Vector2(left + width + Theme.Px(8), 0),
                Theme.High(Size.Small) - Theme.Px(2)
            );
            Theme.Put(linkAt, link, hovered ? Theme.LinkHover : Theme.Gold, Size.Small);
            ImGui
                .GetWindowDrawList()
                .AddLine(
                    linkAt + new Vector2(0, underline),
                    new(at.X + size.X, at.Y + underline),
                    Theme.U32(Theme.Gold)
                );
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
        Theme.Gap(12);
        return clicked;
    }

    private void DrawBox(CommunityView community, GameWorlds worlds, VenueAddress? current)
    {
        Theme.Box();
        Theme.BoxHead("Address");
        Theme.Hint("Everyone in this venue can see it.");
        Theme.Gap(10);
        if (Theme.Button("address-here", "Use where I am now", icon: Icon.Pin, enabled: saving == null))
        {
            if (shared.Game.Here() is { } here && worlds.Find(here.World) != null)
            {
                SetDraft(here);
                shared.Say("Address taken from where you are.");
            }
            else
                shared.Say("Go to the house or its plot first.", bad: true);
        }
        if (draft is { } address)
        {
            Theme.Gap(12);
            if (
                Theme.Seg("address-kind", kinds, address.IsApartment ? 1 : 0) is >= 0 and var kind
                && kind == 1 != address.IsApartment
            )
            {
                var target = otherKind
                    ?? (
                        address.IsApartment
                            ? address with
                            {
                                Plot = 1,
                                Apartment = 0,
                                Subdivision = false,
                            }
                            : address with
                            {
                                Plot = 0,
                                Apartment = 1,
                            }
                    );
                (draft, otherKind) = (
                    address with
                    {
                        Plot = target.Plot,
                        Apartment = target.Apartment,
                        Subdivision = target.Subdivision,
                    },
                    address
                );
            }
            Theme.Gap(12);
            DrawPicks(address, worlds);
        }
        Theme.Gap(10);
        if (draft == null)
        {
            if (Theme.Button("address-type", "Type it in"))
                SetDraft(FirstAddress(worlds));
        }
        else if (Theme.Button("address-remove", "Remove address", Kind.Bad, enabled: saving == null))
        {
            if (current == null)
                SetDraft(null); // it was never saved
            else
                Send(community, null);
        }
        var save = draft != null && draft != current;
        if (!shared.Unsaved.AsksIn(this))
        {
            Theme.Beside(Theme.ButtonWide(save ? "Save" : "Done"));
            if (Theme.Button("address-done", save ? "Save" : "Done", Kind.Go, enabled: saving == null))
            {
                if (save)
                    Send(community, draft);
                else
                    Close();
            }
        }
        shared.Unsaved.Draw(this);
        Theme.EndBox();
    }

    private void Send(CommunityView community, VenueAddress? address) =>
        saving = (shared.Voice.Communities.SetAddress(community, address), address == null);

    /// <summary>What typing begins with: the first plot, on the home world of our character.</summary>
    private VenueAddress? FirstAddress(GameWorlds worlds)
    {
        var homeWorld = Who.World(shared.Voice.CharacterName ?? "");
        return
            (
                worlds.Centers.SelectMany(c => c.Worlds).FirstOrDefault(world => world.Name == homeWorld)
                ?? worlds.Centers.FirstOrDefault()?.Worlds[0]
            )
                is { } world
            ? new(world.Id, 0, 1, 1)
            : null;
    }

    /// <summary>
    /// The choice lists, two in a row, each with its title above it. In a very narrow window data center and world have
    /// a row each.
    /// </summary>
    private void DrawPicks(VenueAddress address, GameWorlds worlds)
    {
        if (worlds.Find(address.World) is not var (center, world))
            return;
        var (at, gap, total, titleHeight) = (
            ImGui.GetCursorScreenPos(),
            Theme.Px(10),
            MathF.Min(Theme.Room, Theme.Txt(440)),
            Theme.High(Size.Small) + Theme.Px(3)
        );
        var (half, rowHeight) = (MathF.Floor((total - gap) / 2), titleHeight + Theme.Px(38));
        var next = Vector2.Zero; // where the next list goes

        int Pick(string id, string title, IReadOnlyList<string> options, string current, bool full = false)
        {
            var (from, width) = (at + next, full ? total : half);
            Theme.Put(from, Theme.Cut(title, width, Size.Small), Theme.Dim, Size.Small);
            ImGui.SetCursorScreenPos(from + new Vector2(0, titleHeight));
            var picked = Theme.Pick(id, options, current, width);
            next = full || next.X > 0 ? new(0, next.Y + rowHeight + gap) : new(half + gap, next.Y);
            return picked;
        }

        if (
            Pick(
                "address-center",
                "Data center",
                [.. worlds.Centers.Select(x => x.Name)],
                center.Name,
                full: Theme.Tight
            )
                is >= 0
                    and var centerIndex
            && worlds.Centers[centerIndex] != center
        )
            draft = address with { World = worlds.Centers[centerIndex].Worlds[0].Id };
        if (
            Pick("address-world", "Server", [.. center.Worlds.Select(x => x.Name)], world.Name, full: Theme.Tight)
            is >= 0
                and var worldIndex
        )
            draft = address with { World = center.Worlds[worldIndex].Id };
        if (
            Pick(
                "address-district",
                "District",
                VenueAddress.Districts,
                VenueAddress.Districts[address.District],
                full: true
            )
            is >= 0
                and var district
        )
            draft = address with { District = district };
        if (Pick("address-ward", "Ward", wards, wards[address.Ward - 1]) is >= 0 and var ward)
            draft = address with { Ward = ward + 1 };
        if (address.IsApartment)
        {
            if (
                Pick("address-apartment", "Apartment number", apartments, apartments[address.Apartment - 1])
                is >= 0
                    and var apartment
            )
                draft = address with { Apartment = apartment + 1 };
            if (
                Pick("address-building", "Building", buildings, buildings[address.Subdivision ? 1 : 0], full: true)
                is >= 0
                    and var building
            )
                draft = address with { Subdivision = building == 1 };
        }
        else if (Pick("address-plot", "Plot", plots, plots[address.Plot - 1]) is >= 0 and var plot)
            draft = address with { Plot = plot + 1 };
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(total, next.Y - gap));
    }
}
