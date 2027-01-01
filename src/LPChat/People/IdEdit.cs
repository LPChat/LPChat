// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Choosing our custom ID: its letters and how it looks. The card shows at once what is chosen, and nothing of it is
/// sent before "Save ID". If the server refuses it, everything stays as it was typed.
/// </summary>
internal sealed class IdEdit(Shared shared)
{
    /// <summary>What the first choice begins with, for whoever has no ID yet.</summary>
    private static readonly CustomId first = new("My-ID", 5, null, false, 50, 50, Stars.Left);

    private readonly Profiles mine = shared.Voice.Profiles;
    private readonly LookEdit edit = new(shared, "id");
    private CustomId? saved; // as the server has it
    private CustomId? chosen; // null: nothing is different from that
    private string typed = "";
    private bool? shows; // what the switch was turned to, until the server has it as well
    private string refused = ""; // why, as a code
    private int opening; // another number each time the box closes

    // Says: once it worked. Opening: in which the button was pressed
    private (Task<string?> Answer, string Says, bool Removes, int Opening)? asked;

    /// <summary>For the card. Null: nothing has been chosen.</summary>
    public CustomId? Chosen => chosen;

    /// <summary>What the next choice changes.</summary>
    private CustomId Now => chosen ?? saved ?? first;

    private void Choose(CustomId id) => (chosen, refused) = (id == saved ? null : id, "");

    /// <summary>Forgets what wasn't saved.</summary>
    public void Close()
    {
        (saved, chosen, typed, shows, refused) = (null, null, "", null, "");
        opening++;
    }

    /// <summary>
    /// Called once per frame, because an answer can also come after the box was closed. Perks: they aren't over. If
    /// they are, there is nothing to say about it.
    /// </summary>
    public void Begin(bool perks)
    {
        if (asked is not var (answer, says, removes, begun) || !answer.IsCompleted)
            return;
        asked = null;
        var code = answer.IsCompletedSuccessfully ? answer.Result : "error";
        if (code == null)
        {
            if (says != "")
                shared.Say(says);
            if (removes && begun == opening)
                (chosen, typed) = (null, "");
            return;
        }
        shows = null;
        if (!perks)
            return;
        if (begun == opening)
            refused = code;
        else
            shared.Say(Texts.Explain(code), bad: true);
    }

    /// <summary>Takes over what the server has now. What the player has chosen here stays.</summary>
    private void Follow(OwnId? own)
    {
        if (own?.Shown == shows)
            shows = null;
        if (chosen != null && chosen == own?.Id)
            chosen = null; // it is saved
        if (saved == own?.Id)
            return;
        saved = own?.Id;
        if (chosen == null)
            typed = saved?.Text ?? "";
    }

    private void Ask(Task<string?> answer, string says = "", bool removes = false) =>
        (asked, refused) = ((answer, says, removes, opening), "");

    private void Save()
    {
        var text = CustomId.Tidy(typed);
        if (!CustomId.IsGood(text))
        {
            refused = "bad-id"; // nothing is sent
            return;
        }
        typed = text;
        var id = Now with { Text = text };
        Choose(id);
        Ask(mine.SaveId(id), $"Your ID is {text}");
    }

    // ---- drawing ----

    /// <summary>True: Escape was only for the field, and took back what was typed there.</summary>
    public bool Draw(float inner)
    {
        var own = mine.Own.OwnId;
        Follow(own);
        PersonCard.Section(inner, "Custom ID");
        ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 1f); // it takes only a moment, and fading would flicker
        ImGui.BeginDisabled(asked != null); // no changes while the server is asked
        var (enter, escape) = DrawField(inner);
        var look = (chosen ?? saved)?.Look;
        if (edit.Draw(ref look, first.Look, inner) && look != null)
            Choose(new(Now.Text, look, Now.Stars));
        LookEdit.Head("Symbol", inner);
        var stars = (chosen ?? saved)?.Stars ?? Stars.Left;
        if (Theme.Seg("id-star", ["Left", "Right", "Both"], (int)stars, inner) is >= 0 and var side)
            Choose(Now with { Stars = (Stars)side });
        if (own != null)
        {
            Theme.Gap(10);
            var on = shows ?? own.Shown;
            if (
                Theme.Switch(
                    "id-shown",
                    "Show my custom ID",
                    on,
                    "Off: people see your character name. Your ID stays yours."
                )
            )
            {
                shows = !on;
                Ask(mine.ShowId(!on));
            }
        }
        Theme.Gap(10);
        if (Theme.Button("id-save", "Save ID", Kind.Go, enabled: asked == null) || enter)
            Save();
        if (own != null)
        {
            Theme.Beside(Theme.ButtonWide("Remove"));
            if (Theme.Button("id-remove", "Remove"))
                Ask(mine.RemoveId(), "Your character name shows again", removes: true);
        }
        ImGui.EndDisabled();
        ImGui.PopStyleVar();
        if (refused != "")
        {
            // beside the button that was pressed, because the field may be out of view
            Theme.Gap(6);
            Theme.Words(Texts.Explain(refused), Theme.Off, Size.Small, inner);
        }
        return escape;
    }

    /// <summary>What can be an ID stands on the card while it is typed. Enter saves it.</summary>
    private (bool Enter, bool Escape) DrawField(float inner)
    {
        if (Theme.Input("id-text", "Pick an ID", ref typed, CustomId.Longest, inner))
        {
            refused = "";
            var text = CustomId.Tidy(typed);
            if (CustomId.IsGood(text) && text != (chosen ?? saved)?.Text)
                Choose(Now with { Text = text });
        }
        var left = ImGui.IsItemDeactivated();
        var (enter, escape) = (
            left && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)),
            left && ImGui.IsKeyPressed(ImGuiKey.Escape, false)
        );
        Theme.Gap(6);
        Theme.Words(
            "2 to 15 letters, numbers, spaces or dashes. Hovering over it shows your character name."
                + (mine.Own.IdFree ? "" : " You can change it 3 times in 30 days."),
            Theme.Dim,
            Size.Small,
            inner
        );
        return (enter, escape);
    }
}
