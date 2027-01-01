// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// A field for a text of several lines. ImGui's own doesn't wrap a long line, so <see cref="Folded"/> breaks the lines:
/// ImGui calls back after every change and takes the text with the breaks where they belong now.
/// </summary>
internal sealed class LongField
{
    private readonly Folded text;
    private readonly ImGui.ImGuiInputTextCallbackDelegate callback;
    private readonly int bytes; // much more than fits: a text that is too long is cut and not refused
    private (int From, int To) marked; // of what the field shows

    public LongField(int most, int breaks)
    {
        text = new(most, breaks, line => ImGui.CalcTextSize(line).X);
        callback = OnChange;
        bytes = 20 * most;
    }

    /// <summary>
    /// What the player typed. Not to be set while they are in the field: until they leave it, ImGui keeps its own text.
    /// </summary>
    public string Text
    {
        get => text.Text;
        set
        {
            using var _ = Theme.Use(Size.Normal, value); // its lines are measured in these letters
            text.Set(value);
        }
    }

    public bool Typing { get; private set; }

    /// <summary>`lines`: how many show at once. Hint: what an empty one is for.</summary>
    public void Draw(string id, string hint, int lines, float width)
    {
        float letters;
        using (Theme.Use(Size.Normal, text.Shown))
            letters = ImGui.GetFontSize();
        var (at, pad) = (ImGui.GetCursorScreenPos(), new Vector2(Theme.Px(10), Theme.Px(8)));
        var words = width - 2 * pad.X;
        var size = new Vector2(
            width,
            MathF.Max(lines * letters, Theme.WrappedHigh(hint, Size.Normal, words)) + 2 * pad.Y
        );
        // ImGui has no hint for such a field. So the background is drawn here with the hint on it, and the field lies
        // over both without a background of its own.
        ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(Theme.Nav), Theme.Px(6));
        if (text.Text == "")
        {
            ImGui.SetCursorScreenPos(at + pad);
            Theme.Words(hint, Theme.Faint, width: words);
            ImGui.SetCursorScreenPos(at);
        }
        using var _ = Theme.Use(Size.Normal, text.Shown);
        // as if the scrollbar were always there, or everything would move when it comes
        text.Fit(words - Theme.ScrollbarRoom - 1, letters, Typing);
        var copied =
            Typing
            && ImGui.GetIO().KeyCtrl
            && (ImGui.IsKeyPressed(ImGuiKey.C, false) || ImGui.IsKeyPressed(ImGuiKey.X, false))
                ? text.Between(marked.From, marked.To)
                : "";
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, pad);
        var now = text.Shown;
        // Without undo: that would put letters where they were before the breaks came in.
        ImGui.InputTextMultiline(
            "##" + id,
            ref now,
            bytes,
            size,
            ImGuiInputTextFlags.CallbackEdit
                | ImGuiInputTextFlags.CallbackAlways
                | ImGuiInputTextFlags.NoHorizontalScroll
                | ImGuiInputTextFlags.NoUndoRedo,
            callback
        );
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        Typing = ImGui.IsItemActive();
        Theme.Trace(id);
        if (copied != "")
            ImGui.SetClipboardText(copied); // without the breaks
        if (now != text.Shown && !ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            text.Edited(now, -1, false); // Escape would bring back the first text. Here what was typed stays
    }

    /// <summary>ImGui calls it in every frame while the player is in the field, and after every change.</summary>
    private int OnChange(ref ImGuiInputTextCallbackData data)
    {
        try
        {
            var all = data.BufTextSpan;
            if (data.EventFlag == ImGuiInputTextFlags.CallbackEdit)
            {
                var now = Encoding.UTF8.GetString(all);
                var at = text.Edited(now, Letters(all, data.CursorPos), ImGui.IsKeyPressed(ImGuiKey.Backspace));
                if (text.Shown != now)
                {
                    data.DeleteChars(0, data.BufTextLen);
                    data.InsertChars(0, text.Shown);
                    data.CursorPos =
                        data.SelectionStart =
                        data.SelectionEnd =
                            Encoding.UTF8.GetByteCount(text.Shown.AsSpan(0, at));
                    all = data.BufTextSpan;
                }
            }
            var (a, b) = (Letters(all, data.SelectionStart), Letters(all, data.SelectionEnd));
            marked = (Math.Min(a, b), Math.Max(a, b));
        }
        catch (Exception)
        { /* An exception that passes through ImGui would end the game. The text stays as it was typed. */
        }
        return 0;
    }

    /// <summary>How many letters so many bytes are. ImGui counts bytes.</summary>
    private static int Letters(ReadOnlySpan<byte> text, int bytes) =>
        Encoding.UTF8.GetCharCount(text[..Math.Clamp(bytes, 0, text.Length)]);
}
