// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Choosing how the name of a venue or group looks. It stands above the choices as it would be, and nothing of it is
/// sent from here.
/// </summary>
internal sealed class NameEdit(Shared shared)
{
    private static readonly NameLook first = new(0);
    private readonly LookEdit edit = new(shared, "name");
    private readonly IdPictures.Preview preview = new();
    private NameLook? saved; // as the server has it

    public NameLook? Chosen { get; private set; }

    public bool Changed => Chosen != saved;

    /// <summary>One color can be chosen, and nothing else.</summary>
    private bool OnlyColor => shared.Voice.Features < ServerFeatures.NameLooks;

    public string Title => OnlyColor ? "Name color" : "Name colors and glow";

    /// <summary>Takes over what the server has now. What the player has chosen here stays.</summary>
    public void Follow(NameLook? now)
    {
        if (!Changed)
            Chosen = now;
        saved = now;
    }

    /// <summary>Forgets what the player has chosen here.</summary>
    public void Reset(NameLook? now = null) => (saved, Chosen) = (now, now);

    public void Draw(string name)
    {
        var (at, room, draw) = (ImGui.GetCursorScreenPos(), Theme.Room, ImGui.GetWindowDrawList());
        var (size, padding) = (new Vector2(room, Theme.High(Size.Mid) + Theme.Px(2 * 16)), Theme.Px(16));
        draw.AddRectFilled(at, at + size, Theme.U32(Theme.Win), Theme.Px(8));
        draw.AddRect(at, at + size, Theme.U32(Theme.Line), Theme.Px(8)); // or a page with the same ground shows no box
        draw.PushClipRect(at, at + size, true); // the glow stays inside
        var isCut = PlaceName.Put(at + new Vector2(padding), room - 2 * padding, name, Chosen, Size.Mid, preview);
        draw.PopClipRect();
        if (isCut)
            Theme.TipHere(at, size, name);
        ImGui.Dummy(size);
        var look = Chosen;
        if (edit.Draw(ref look, first, room, canBeNone: true, onlyColor: OnlyColor))
            Chosen = look;
    }
}
