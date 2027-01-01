// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>
/// The menu that a right-click opens: one at a time, in a window of its own, also over the game. Whoever opens it fills
/// it again for each frame. It closes on a choice, on Escape, on a click beside it, and when its lines change, so that
/// no line turns into another one under the mouse. Only boxes are ticked one after the other while it stays open.
/// </summary>
internal sealed class Menu
{
    private enum LineKind
    {
        Head,
        Label,
        Rule,
        Item,
        Choice,
        Tick,
        Box,
        Volume,
    }

    private sealed record Line(
        LineKind Kind,
        string Id = "",
        string Text = "",
        string More = "",
        Icon? Icon = null,
        Vector4? Ink = null,
        bool On = false,
        bool Enabled = true,
        bool Down = false,
        float Value = 0,
        bool? Done = null,
        Action? Do = null,
        Action<float, bool>? Turn = null
    );

    private readonly List<Line> lines = [];
    private Action<Menu>? fill;
    private Vector2 at;
    private float above;
    private bool opened;
    private string? shape;
    private bool escaped; // Escape has closed it in the last picture
    private long drawnAt;
    private bool held; // a mouse button was down in the last picture

    public bool Shown => fill != null;

    /// <summary>The control that opened it, or "".</summary>
    public string From { get; private set; } = "";

    /// <summary>
    /// Escape closes this, so it isn't for the game. That still counts in the picture that closed it: the game may look
    /// at the key only after that.
    /// </summary>
    public bool TakesEscape => (fill != null || escaped) && Environment.TickCount64 - drawnAt < 250;

    /// <summary>
    /// Above: where it ends if there is no room for it below, so that it doesn't cover the field that opens it. The
    /// second click of a double click would be one in the menu then.
    /// </summary>
    public void Open(Vector2 where, Action<Menu> what, string from = "", float above = 0)
    {
        // held: the click that opens it may still be down, and isn't one beside it
        (fill, at, opened, shape, held) = (what, where, true, null, true);
        (From, this.above) = (from, above);
    }

    public void Close() => fill = null;

    // ---- what can be in it ----

    public void Head(string text, string more = "") => lines.Add(new(LineKind.Head, Text: text, More: more));

    /// <summary>What the lines below are about.</summary>
    public void Label(string text) => lines.Add(new(LineKind.Label, Text: text));

    /// <summary>A line between two groups. Never two in a row, and none at the top or the bottom.</summary>
    public void Rule() => lines.Add(new(LineKind.Rule));

    /// <summary>Down: turns the receiver of the icon down, for hanging up.</summary>
    public void Item(
        string id,
        string text,
        Icon icon,
        Action click,
        Vector4? ink = null,
        bool enabled = true,
        bool down = false
    ) => lines.Add(new(LineKind.Item, id, text, Icon: icon, Ink: ink, Enabled: enabled, Down: down, Do: click));

    /// <summary>
    /// The menu stays open after the click and shows what came of it. Done: with a green check mark at the right.
    /// </summary>
    public void Once(string id, string text, Icon icon, bool done, Action click, bool enabled) =>
        lines.Add(new(LineKind.Item, id, text, Icon: icon, Enabled: enabled, Done: done, Do: click));

    /// <summary>Without an icon, where all of them would have the same one.</summary>
    public void Plain(string id, string text, Action click) => lines.Add(new(LineKind.Item, id, text, Do: click));

    /// <summary>One of several, of which one is chosen.</summary>
    public void Choice(string id, string text, bool on, Action pick, bool enabled = true) =>
        lines.Add(new(LineKind.Choice, id, text, On: on, Enabled: enabled, Do: pick));

    public void Tick(string id, string text, bool on, Action change) =>
        lines.Add(new(LineKind.Tick, id, text, On: on, Do: change));

    /// <summary>One of several that can all be on. The menu stays open. Icon: what it stands for, behind it.</summary>
    public void Box(string id, string text, bool on, Action change, Icon icon, Vector4 ink) =>
        lines.Add(new(LineKind.Box, id, text, Icon: icon, Ink: ink, On: on, Do: change));

    /// <summary>From nothing to twice as loud. Turn: the new value, and whether the mouse has let go of it.</summary>
    public void Volume(string id, float value, Action<float, bool> turn) =>
        lines.Add(new(LineKind.Volume, id, Value: value, Turn: turn));

    // ---- on the screen ----

    private static float High(Line line) =>
        line.Kind switch
        {
            LineKind.Head => Theme.Px(11) + Theme.High(Size.Normal) + (line.More == "" ? 0 : Theme.High(Size.Small)),
            LineKind.Label => Theme.Px(6) + Theme.High(Size.Small),
            LineKind.Rule => Theme.Px(11),
            LineKind.Volume => Theme.Px(46),
            _ => Theme.Tall(36, 1),
        };

    private static float Wide(Line line) =>
        line.Kind switch
        {
            LineKind.Head => MathF.Max(
                Theme.Wide(line.Text, bold: true),
                line.More == "" ? 0 : Theme.Wide(line.More, Size.Small)
            ),
            LineKind.Label => Theme.Wide(line.Text, Size.Small),
            LineKind.Item => Theme.Wide(line.Text) + Theme.Px(line.Done == null ? 28 : 28 + 24),
            LineKind.Choice => Theme.Wide(line.Text) + Theme.Px(28),
            LineKind.Tick => Theme.Wide(line.Text) + Theme.Px(30),
            LineKind.Box => Theme.Wide(line.Text) + Theme.Px(2 * 28),
            _ => 0,
        };

    public void Draw()
    {
        Theme.Hushed = false; // hover texts show in the menu, and not for what lies below it
        Show();
        Theme.Hushed = fill != null;
    }

    private void Show()
    {
        (escaped, drawnAt) = (false, Environment.TickCount64);
        if (fill is not { } make)
            return;
        lines.Clear();
        make(this);
        while (lines is [.., { Kind: LineKind.Rule }])
            lines.RemoveAt(lines.Count - 1);
        for (var i = lines.Count - 1; i >= 0; i--)
            if (lines[i].Kind == LineKind.Rule && (i == 0 || lines[i - 1].Kind == LineKind.Rule))
                lines.RemoveAt(i);
        var newShape = string.Join('\n', lines.Select(l => l.Id));
        if (lines.Count == 0 || (shape != null && shape != newShape))
        {
            fill = null;
            return;
        }
        shape = newShape;
        Theme.Push();
        var pad = Theme.Px(6);
        var size = new Vector2(
            // a word alone doesn't need the room of a list
            Math.Clamp(lines.Max(Wide) + 2 * Theme.Px(16), Theme.Txt(lines.Count == 1 ? 130 : 210), Theme.Txt(330)),
            2 * pad + lines.Sum(High)
        );
        var (screen, room) = (ImGui.GetMainViewport().Pos, ImGui.GetMainViewport().Size);
        // with more lines than the screen has room for they scroll below the head
        var scrolls = size.Y > room.Y - 2 * pad;
        if (scrolls)
            size = new(size.X + Theme.ScrollbarRoom, room.Y - 2 * pad);
        var place = at;
        // on another monitor it opens where the mouse is
        if (Vector2.Clamp(at, screen, screen + room) == at)
        {
            place = Vector2.Max(screen + new Vector2(pad), Vector2.Min(at, screen + room - size - new Vector2(pad)));
            if (place.Y < at.Y && above - size.Y > screen.Y)
                place.Y = above - size.Y;
        }
        ImGui.SetNextWindowPos(place, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size);
        if (opened)
            ImGui.SetNextWindowFocus();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.Px(9));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Card);
        var visible = ImGui.Begin(
            "##lpchat-menu",
            ImGuiWindowFlags.NoDecoration
                | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoNav
        );
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        Line? chosen = null;
        if (visible)
        {
            var (spot, wide, fixedLines) = (
                place + new Vector2(pad),
                size.X - 2 * pad,
                scrolls ? lines.TakeWhile(l => l.Kind == LineKind.Head).Count() : lines.Count
            );

            void Lines(IEnumerable<Line> some)
            {
                foreach (var line in some)
                {
                    if (DrawLine(line, spot, wide))
                        chosen = line;
                    spot.Y += High(line);
                }
            }

            Lines(lines.Take(fixedLines));
            if (scrolls)
            {
                ImGui.SetCursorScreenPos(new(place.X, spot.Y));
                if (Theme.BeginScroll("lines", new(size.X, place.Y + size.Y - pad - spot.Y), new(pad, 0)))
                {
                    if (opened)
                        ImGui.SetScrollY(0); // another one may have been scrolled before
                    (spot, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
                    var top = spot;
                    Lines(lines.Skip(fixedLines));
                    ImGui.SetCursorScreenPos(top);
                    ImGui.Dummy(spot - top + new Vector2(1, 0));
                }
                Theme.EndScroll();
            }
            var click =
                ClickedInGame()
                || ImGui.IsMouseClicked(ImGuiMouseButton.Left)
                || ImGui.IsMouseClicked(ImGuiMouseButton.Right);
            escaped = !opened && ImGui.IsKeyPressed(ImGuiKey.Escape, false);
            if (escaped || (!opened && click && !ImGui.IsWindowHovered(
                        ImGuiHoveredFlags.AllowWhenBlockedByActiveItem | ImGuiHoveredFlags.ChildWindows
                    )))
                fill = null;
            opened = false;
        }
        ImGui.End();
        Theme.Pop();
        if (chosen is not { Do: { } act })
            return;
        if (chosen.Kind != LineKind.Box && chosen.Done == null)
            fill = null;
        act(); // it may open another one
    }

    /// <summary>
    /// A click on the game itself. Dalamud gives those to the game alone, so our windows never hear of them. This is
    /// only asked while the menu is there and the game is in front.
    /// </summary>
    private bool ClickedInGame()
    {
        const int Left = 1;
        const int Right = 2;
        var was = held;
        held = PushToTalkKey.GameHasFocus() && (PushToTalkKey.IsDown(Left) || PushToTalkKey.IsDown(Right));
        return held && !was;
    }

    private static bool DrawLine(Line line, Vector2 at, float wide)
    {
        var (draw, high, side) = (ImGui.GetWindowDrawList(), High(line), Theme.Px(10));
        switch (line.Kind)
        {
            case LineKind.Head:
                if (Theme.PutCut(at + new Vector2(side, Theme.Px(6)), wide - 2 * side, line.Text, Theme.Text, bold: true))
                    Theme.TipHere(at, new(wide, high), line.Text);
                if (line.More != "")
                    Theme.PutCut(
                        at + new Vector2(side, Theme.Px(6) + Theme.High(Size.Normal)),
                        wide - 2 * side,
                        line.More,
                        Theme.Dim,
                        Size.Small
                    );
                return false;
            case LineKind.Label:
                Theme.PutCut(at + new Vector2(side, Theme.Px(5)), wide - 2 * side, line.Text, Theme.Dim, Size.Small);
                return false;
            case LineKind.Rule:
                Theme.Rule(at + new Vector2(Theme.Px(6), Theme.Px(5)), wide - 2 * Theme.Px(6));
                return false;
            case LineKind.Volume:
                ImGui.SetCursorScreenPos(at + new Vector2(side, Theme.Px(2)));
                var value = line.Value;
                var turned = Theme.Slider(
                    "menu-" + line.Id,
                    ref value,
                    0,
                    2,
                    Theme.Percent(value),
                    wide - 2 * side,
                    out var done,
                    48
                );
                if (turned || done)
                    line.Turn!(value, done);
                return false;
        }
        ImGui.SetCursorScreenPos(at);
        var hit = Theme.Hit("menu-" + line.Id, new(wide, high), line.Enabled);
        if (line.Enabled && ImGui.IsItemHovered())
            draw.AddRectFilled(at, at + new Vector2(wide, high), Theme.U32(Theme.Up2), Theme.Px(6));
        if (line.Kind == LineKind.Box)
        {
            DrawBox(line, at, wide, high);
            return hit;
        }
        var ink = line.Ink ?? Theme.Text;
        var (dim, faint) = (line.Ink ?? Theme.Dim, line.Enabled ? 1 : 0.45f);
        ink.W *= faint;
        dim.W *= faint;
        var x = at.X + side;
        if (line.Icon is { } icon)
        {
            Icons.Draw(
                draw,
                icon,
                new(x, at.Y + (high - Theme.Px(18)) / 2),
                Theme.Px(18),
                dim,
                turn: line.Down ? 0.75f * MathF.PI : 0
            );
            x += Theme.Px(28);
        }
        else if (line.Kind == LineKind.Choice)
        {
            var middle = new Vector2(x + Theme.Px(9), at.Y + high / 2);
            draw.AddCircle(
                middle,
                Theme.Px(7),
                Theme.U32((line.On ? Theme.Gold : Theme.GripDots) with { W = faint }),
                24,
                Theme.Px(2)
            );
            if (line.On)
                Theme.Disc(middle, Theme.Px(3.5f), Theme.Gold with { W = faint });
            x += Theme.Px(28);
        }
        var end = at.X + wide - side - (line.Kind == LineKind.Tick || line.Done != null ? Theme.Px(24) : 0);
        var y = at.Y + (high - Theme.High(Size.Normal)) / 2;
        if (Theme.PutCut(new(x, y), end - x, line.Text, ink))
            Theme.Tip(line.Text);
        if (line is { Kind: LineKind.Tick, On: true } or { Done: true })
            Icons.Draw(
                draw,
                Icon.Ok,
                new(at.X + wide - side - Theme.Px(18), at.Y + (high - Theme.Px(18)) / 2),
                Theme.Px(18),
                line.Done == true ? Theme.Live : Theme.Gold
            );
        return hit;
    }

    private static void DrawBox(Line line, Vector2 at, float wide, float high)
    {
        var (draw, side, box, icon) = (ImGui.GetWindowDrawList(), Theme.Px(10), Theme.Px(18), Theme.Px(18));
        var corner = at + new Vector2(side, MathF.Round((high - box) / 2));
        draw.AddRectFilled(corner, corner + new Vector2(box), Theme.U32(line.On ? Theme.Gold : Theme.Win), Theme.Px(4));
        draw.AddRect(
            corner,
            corner + new Vector2(box),
            Theme.U32(line.On ? Theme.Gold : Theme.Dim),
            Theme.Px(4),
            ImDrawFlags.None,
            Theme.Px(1.5f)
        );
        if (line.On)
            Icons.Draw(draw, Icon.Ok, corner + new Vector2(Theme.Px(1)), box - Theme.Px(2), Theme.OnGold, 3);
        var (from, end) = (at.X + side + Theme.Px(28), at.X + wide - side - icon);
        Theme.PutCut(
            new(from, at.Y + (high - Theme.High(Size.Normal)) / 2),
            end - Theme.Px(6) - from,
            line.Text,
            Theme.Text
        );
        Icons.Draw(draw, line.Icon!.Value, new(end, at.Y + (high - icon) / 2), icon, line.Ink!.Value);
    }
}
