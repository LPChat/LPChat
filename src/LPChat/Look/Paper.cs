// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>
/// A field of three lines for a text without line breaks. ImGui doesn't wrap a long line, so within the field the last
/// space before the edge becomes a line break, and outside a space again. Enter means done, as in a field of one line.
/// </summary>
internal static class Paper
{
    private static float room; // for a line
    private static int lettersLeft; // how many letters it still takes
    private static int lettersChosen; // how many letters the next one would replace
    private static bool cursorToEnd; // the cursor goes behind the last letter

    /// <param name="most">How many letters it takes, in every language.</param>
    /// <param name="begin">The player can type at once, without a click.</param>
    public static bool Input(string id, string hint, ref string value, int most, float width, bool begin = false)
    {
        var (at, pad) = (ImGui.GetCursorScreenPos(), new Vector2(Theme.Px(10), Theme.Px(8)));
        float letters;
        using (Theme.Use(Size.Normal, value))
            letters = ImGui.GetFontSize();
        var size = new Vector2(width, MathF.Ceiling(3 * letters + 2 * pad.Y));
        ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(Theme.Nav), Theme.Px(6));
        if (value == "")
        {
            ImGui.SetCursorScreenPos(at + pad - new Vector2(0, MathF.Round((Theme.High(Size.Normal) - letters) / 2)));
            Theme.Words(hint, Theme.Faint, width: width - 2 * pad.X);
            ImGui.SetCursorScreenPos(at);
        }
        using var _ = Theme.Use(Size.Normal, value);
        // with more than three lines there is a scrollbar
        (room, lettersLeft) = (width - 2 * pad.X - Theme.ScrollbarRoom, most - value.Length + lettersChosen);
        var text = Encoding.UTF8.GetBytes(value);
        Break(text);
        value = Encoding.UTF8.GetString(text);
        if (begin)
            ImGui.SetKeyboardFocusHere();
        cursorToEnd |= begin;
        ImGui.PushStyleColor(ImGuiCol.FrameBg, 0u); // the hint is behind it
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, pad);
        var enter = ImGui.InputTextMultiline(
            "##" + id,
            ref value,
            4 * most,
            size,
            ImGuiInputTextFlags.EnterReturnsTrue
                | ImGuiInputTextFlags.CtrlEnterForNewLine
                | ImGuiInputTextFlags.CallbackCharFilter
                | ImGuiInputTextFlags.CallbackEdit
                | ImGuiInputTextFlags.CallbackAlways,
            OnInput
        );
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        Theme.Trace(id);
        if (!ImGui.IsItemActive())
            lettersChosen = 0;
        value = value.Replace('\n', ' ');
        return enter;
    }

    /// <summary>
    /// ImGui calls it for every letter before it takes it, and in every frame while the player types. It never changes
    /// the length of the text, because ImGui's undo counts on that. An exception that gets out would end the game.
    /// </summary>
    private static unsafe int OnInput(scoped ref ImGuiInputTextCallbackData data)
    {
        try
        {
            if (data.EventFlag == ImGuiInputTextFlags.CallbackCharFilter)
            {
                if (data.EventChar == '\n')
                    data.EventChar = ' ';
                return lettersLeft-- > 0 ? 0 : 1;
            }
            if (cursorToEnd)
                data.CursorPos = data.SelectionStart = data.SelectionEnd = data.BufTextLen;
            cursorToEnd = false;
            var text = new Span<byte>(data.Buf, data.BufTextLen);
            // Not after an undo: a new line break would be the next thing to undo, so nobody could undo any further.
            var undo = ImGui.GetIO().KeyCtrl && (ImGui.IsKeyPressed(ImGuiKey.Z) || ImGui.IsKeyPressed(ImGuiKey.Y));
            if (data.EventFlag == ImGuiInputTextFlags.CallbackEdit && !undo && Break(text))
                data.BufDirty = 1;
            var (a, b) = (data.SelectionStart, data.SelectionEnd);
            lettersChosen = Encoding.UTF8.GetCharCount(text[Math.Min(a, b)..Math.Max(a, b)]);
        }
        catch (Exception)
        { /* Then this line is longer than the field. */
        }
        return 0;
    }

    /// <summary>
    /// Puts the line breaks where they belong. A space and a line break are one byte each, so the cursor stays where it
    /// is. True if something changed.
    /// </summary>
    private static bool Break(Span<byte> text)
    {
        var was = text.ToArray();
        text.Replace((byte)'\n', (byte)' ');
        var (start, lastSpace) = (0, -1); // where this line begins, and the last space in it
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != (byte)' ')
                continue;
            if (lastSpace >= start && ImGui.CalcTextSize(text[start..i]).X > room)
            {
                text[lastSpace] = (byte)'\n';
                start = lastSpace + 1;
            }
            lastSpace = i;
        }
        return !text.SequenceEqual(was);
    }
}
