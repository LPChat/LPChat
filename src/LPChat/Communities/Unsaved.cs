// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace LPChat;

/// <summary>A box in which something about a venue or group is changed.</summary>
internal interface IEdit
{
    /// <summary>Something in it differs from what is saved, and isn't on its way either.</summary>
    bool Changed { get; }

    /// <summary>Something is on its way, and the answer isn't here yet.</summary>
    bool Saving { get; }

    /// <summary>A picture can be chosen for it, which takes a while.</summary>
    bool Picks => false;

    /// <summary>False if it can't be saved like this. The box says why.</summary>
    bool Save();

    /// <summary>
    /// The player goes elsewhere: it closes, and what wasn't saved is gone. What is on its way still gets there.
    /// </summary>
    void Leave();
}

/// <summary>
/// Closes these boxes when the player goes to another tab or page, or closes the window. If something in one of them
/// was changed, it first asks there what to do with it. It only knows what the player did: while the game hides the
/// windows nothing closes.
/// </summary>
internal sealed class Unsaved(Shared shared)
{
    private readonly List<IEdit> edits = [];
    private readonly HashSet<IEdit> left = []; // the player is elsewhere, but still chooses a picture for these
    private (string To, Action Go)? asked; // where the player wants to go
    private Action? next; // what they have chosen, for the next frame
    private bool saves;
    private int framesToScroll;
    private bool wasPicking;

    /// <summary>A picture is being chosen, in a window of its own.</summary>
    public bool Picking { get; set; }

    /// <summary>It asks, and Escape is for that.</summary>
    public bool Asks => asked != null && !saves;

    /// <summary>It asks in this box, so that leaves out its own button to save.</summary>
    public bool AsksIn(IEdit edit) => Asks && Changed == edit;

    public void Add(IEdit edit)
    {
        if (!edits.Contains(edit))
            edits.Add(edit);
    }

    private IEdit? Changed => edits.FirstOrDefault(edit => !left.Contains(edit) && edit.Changed);

    /// <summary>
    /// The player wants to go elsewhere. True: they stay for now, because they are asked first. `go` is called when
    /// they have decided. Whoever wants the same once more doesn't want to be asked.
    /// </summary>
    public bool Stays(string to, Action go)
    {
        if (asked?.To != to && Changed != null)
        {
            (asked, next, saves, framesToScroll) = ((to, go), null, false, 4);
            // it is on the page below them
            if (shared.Card.Open)
                shared.Card.Close();
            shared.Flyers.Shut();
            return true;
        }
        (asked, next, saves) = (null, null, false);
        foreach (var edit in edits)
            if (Picking && edit.Picks)
                left.Add(edit);
            else
                edit.Leave();
        return false;
    }

    public void Keep() => (asked, next, saves) = (null, null, false);

    /// <summary>Everything closes, and nobody is asked.</summary>
    public void Drop()
    {
        Keep();
        (Picking, wasPicking) = (false, false);
        left.Clear();
        foreach (var edit in edits)
            edit.Leave();
    }

    /// <summary>Once for each frame, before anything is drawn.</summary>
    public void Update()
    {
        if (wasPicking && !Picking)
        {
            foreach (var edit in left)
                edit.Leave();
            left.Clear();
        }
        wasPicking = Picking;
        if (asked is not var (_, go))
            return;
        if (next != null)
        {
            var chosen = next;
            next = null;
            chosen();
        }
        else if (saves)
        {
            if (edits.Any(edit => edit.Saving))
                return;
            if (Changed != null)
                Keep(); // it wasn't taken, and the box says why
            else
            {
                go();
                Keep();
            }
        }
        else if (Changed == null)
            Keep(); // saved or put back in the box itself, or that is gone
    }

    private void Save()
    {
        saves = true;
        foreach (var edit in edits.Where(edit => !left.Contains(edit) && edit.Changed).ToList())
            if (!edit.Save())
                saves = false;
        if (!saves)
            asked = null;
    }

    /// <summary>In each of these boxes, below everything else in it.</summary>
    public void Draw(IEdit edit)
    {
        left.Remove(edit); // the player is back
        if (asked is not var (_, go) || !AsksIn(edit))
            return;
        var top = ImGui.GetCursorScreenPos().Y;
        Theme.Gap(12);
        Theme.Hint("You haven't saved your changes.", Theme.Gold);
        Theme.Gap(8);
        if (Theme.Button("unsaved-save", "Save", Kind.Go))
            next = Save;
        Theme.Beside(Theme.ButtonWide("Discard"));
        if (Theme.Button("unsaved-discard", "Discard", Kind.Bad))
            next = go; // the same as wanting it once more
        Theme.Beside(Theme.ButtonWide("Keep editing"));
        if (Theme.Button("unsaved-keep", "Keep editing"))
            next = Keep;
        if (framesToScroll <= 0)
            return;
        framesToScroll--;
        var (above, below) = (
            ImGui.GetWindowPos().Y - top,
            ImGui.GetCursorScreenPos().Y + Theme.Px(14) - ImGui.GetWindowPos().Y - ImGui.GetWindowHeight()
        );
        if (above > 0)
            ImGui.SetScrollY(ImGui.GetScrollY() - above);
        else if (below > 0)
            ImGui.SetScrollY(ImGui.GetScrollY() + below);
    }

    // ---- what leads elsewhere ----

    private static int pressedAt = -1;

    /// <summary>Right after a control that leads elsewhere.</summary>
    public static void Way()
    {
        if (ImGui.IsItemActivated())
            pressedAt = ImGui.GetFrameCount();
    }

    /// <summary>The mouse was pressed on one of them just now, and something would be lost.</summary>
    public bool WillAsk => pressedAt == ImGui.GetFrameCount() && Changed != null;
}
