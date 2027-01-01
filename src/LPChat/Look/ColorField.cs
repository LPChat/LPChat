// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Choosing any color at all: a square in that color, which opens a picker, and beside it a field for the hex code.
/// Every place that has them holds one of these for itself. Id: what the ids of its controls begin with.
/// </summary>
internal sealed class ColorField(Shared shared, string id)
{
    private readonly (string Square, string Picker, string Code) ids = (id + "-any", id + "-picker", id + "-hex");
    private bool open; // the picker

    // as the picker has it, which is finer than the color we keep: a gray would lose its hue
    private Vector3 fine;

    // the field for the code, and what stood there before somebody typed
    private string hex = "";
    private string shownHex = "";
    private bool typing;
    private int drawnIn; // which frame

    private static int busyIn = -1; // the last frame in which one of them had a picker open or a code typed

    /// <summary>
    /// One of them has a picker open or a code typed, or had until this frame: the key that ended it was for that
    /// alone.
    /// </summary>
    public static bool TakesEscape => ImGui.GetFrameCount() - busyIn is 0 or 1;

    /// <summary>The mouse holds the picker, so the last change isn't over.</summary>
    public bool Held { get; private set; }

    /// <summary>
    /// Gives the color that was chosen in this frame, 0xRRGGBB, or null. Shown: the one that counts now, or null for
    /// none. Begin: where the picker begins if there is none.
    /// </summary>
    public int? Draw(int? shown, int begin, float inner)
    {
        if (ImGui.GetFrameCount() - drawnIn > 1)
            typing = false; // it was out of sight, so nobody types there any more
        drawnIn = ImGui.GetFrameCount();
        var (square, high, gap) = (ImGui.GetCursorScreenPos(), Theme.Px(38), Theme.Px(8));
        var (corner, draw) = (square + new Vector2(high), ImGui.GetWindowDrawList());
        if (Theme.Hit(ids.Square, new(high)))
            ImGui.OpenPopup(ids.Picker);
        Theme.Tip("Pick any color");
        draw.AddRectFilled(square, corner, Theme.U32(shown is { } ink ? Palette.Hex(ink) : Theme.Up2), Theme.Px(6));
        var line = ImGui.IsItemHovered() || open ? Theme.Gold : Theme.Line;
        draw.AddRect(square, corner, Theme.U32(line), Theme.Px(6));
        var chosen = Picker(shown ?? begin, square, high);

        const string Code = "Hex code";
        var (wide, words) = (Theme.Txt(104), Theme.Wide(Code, Size.Small) + Theme.Px(9));
        var row =
            square
            + (high + Theme.Px(12) + words + wide <= inner ? new Vector2(high + Theme.Px(12), 0) : new(0, high + gap));
        Theme.Put(row + new Vector2(0, (high - Theme.High(Size.Small)) / 2), Code, Theme.Dim, Size.Small);
        ImGui.SetCursorScreenPos(row + new Vector2(words, 0));
        if (!typing)
            hex = shownHex = shown is { } now ? Profile.Hex(now) : "";
        Theme.Input(ids.Code, "#3F6FD6", ref hex, 16, MathF.Min(wide, inner - words));
        var wasTyping = typing;
        typing = ImGui.IsItemActive();
        if (typing)
            busyIn = ImGui.GetFrameCount();
        if (wasTyping && !typing)
            chosen = Typed() ?? chosen;
        else if (typing && hex != shownHex && hex.Trim().TrimStart('#').Length == 6 && Profile.Hex(hex) is { } full)
            chosen = full; // three could be the beginning of six
        ImGui.SetCursorScreenPos(new(square.X, row.Y));
        ImGui.Dummy(new(inner, high));
        return chosen;
    }

    /// <summary>
    /// The place closes. Gives what is typed there, because the click that closes it takes the field away before that
    /// notices.
    /// </summary>
    public int? Close()
    {
        var typed = typing ? Typed() : null;
        (open, typing) = (false, false);
        return typed;
    }

    /// <summary>The field for the code was left.</summary>
    private int? Typed()
    {
        if (hex == shownHex)
            return null;
        var color = Profile.Hex(hex);
        if (color == null)
            shared.Say("That is not a hex code. Try one like #3F6FD6", bad: true);
        return color;
    }

    /// <summary>Below its square, so that the code beside that can be read. Above it where the screen ends.</summary>
    private int? Picker(int rgb, Vector2 square, float high)
    {
        var (screen, below) = (ImGui.GetMainViewport(), square.Y + high + Theme.Px(6));
        var above = below + Theme.Px(230) > screen.Pos.Y + screen.Size.Y;
        ImGui.SetNextWindowPos(
            new(square.X, above ? square.Y - Theme.Px(6) : below),
            ImGuiCond.Always,
            new(0, above ? 1 : 0)
        );
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(10)));
        open = ImGui.BeginPopup(ids.Picker);
        ImGui.PopStyleVar();
        Held = false;
        if (!open)
            return null;
        busyIn = ImGui.GetFrameCount();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            ImGui.CloseCurrentPopup();
        if (Rgb(fine) != rgb)
            fine = new Vector3(rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255) / 255;
        ImGui.SetNextItemWidth(Theme.Px(220));
        int? picked = ImGui.ColorPicker3(
            "##any",
            ref fine,
            ImGuiColorEditFlags.NoAlpha
                | ImGuiColorEditFlags.NoInputs
                | ImGuiColorEditFlags.NoLabel
                | ImGuiColorEditFlags.NoSidePreview
                | ImGuiColorEditFlags.NoSmallPreview
                | ImGuiColorEditFlags.NoOptions
                | ImGuiColorEditFlags.NoTooltip
                | ImGuiColorEditFlags.PickerHueBar
        )
            ? Rgb(fine)
            : null;
        Held = ImGui.IsItemActive();
        Theme.Trace(ids.Picker);
        ImGui.EndPopup();
        return picked;
    }

    /// <summary>As 0xRRGGBB.</summary>
    public static int Rgb(Vector3 color)
    {
        static int Part(float part) => (int)MathF.Round(Math.Clamp(part, 0, 1) * 255);
        return Part(color.X) << 16 | Part(color.Y) << 8 | Part(color.Z);
    }
}
