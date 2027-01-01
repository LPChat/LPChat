// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>Contacts and who of them is online, calling them, and the calls that were missed.</summary>
internal sealed class CallsPage(Shared shared)
{
    private readonly VoiceController voice = shared.Voice;
    private bool adding;
    private bool copying;
    private string code = "";
    private string codeBefore = "";

    /// <summary>Something is open that Escape closes.</summary>
    public bool Asks => adding && shared.Page == Page.Calls;

    public void Escape() => adding = false;

    private const float Golden = 0.11f; // how much the line of whoever calls is

    private CallView? hidden;
    private bool scrollToCaller = true;
    private bool inView;

    private bool favorites; // the tab with only those
    private string search = "";
    private readonly List<(string Name, Contact? Contact)> rows = []; // that stand in the list now

    /// <summary>
    /// The player comes to this page, or clicks on its name once more: whoever calls, or is in a call with us, has to
    /// be in the list then.
    /// </summary>
    public void Find()
    {
        (scrollToCaller, hidden) = (true, null);
        var calls = shared.Now.Calls;
        if (calls.Current is { } call && !Has(call.Name, calls.Contacts.FirstOrDefault(c => c.Name == call.Name)))
            (favorites, search) = (false, "");
    }

    /// <summary>Whether this tab and what was typed beside it leave them in the list.</summary>
    private bool Has(string player, Contact? contact) =>
        (!favorites || (contact != null && voice.IsFavorite(player)))
        && PersonName.Has(player, shared.IdOf(contact?.Look), search.Trim());

    /// <summary>
    /// The row of whoever calls has been in view all the time. Once it wasn't, a line above the page has the buttons:
    /// one that comes and goes would push the rows up and down.
    /// </summary>
    public bool Shows(CallView call) => hidden != call;

    private readonly HashSet<MissedCall> fresh = []; // they say "New" for as long as the player stays here
    private int frame;

    public void Draw(VoiceStatus status)
    {
        var calls = status.Calls;
        var lastFrame = frame;
        frame = ImGui.GetFrameCount();
        if (frame - lastFrame > 1)
            fresh.Clear();
        foreach (var missed in calls.Missed)
            if (!missed.Seen)
                fresh.Add(missed with { Seen = true });
        voice.Calls.SeenMissed();
        Theme.Head("Calls", "Call a contact anywhere in the game.", Theme.ButtonWide("Add contact"));
        if (Theme.Button("add-contact", "Add contact", Kind.Go))
            adding = !adding;
        Theme.Done();
        if (Texts.Line(calls) is { Length: > 0 } line)
        {
            Theme.Hint(line, calls.Error != null ? Theme.Off : Theme.Gold);
            Theme.Gap(10);
        }
        if (adding)
            DrawAdd(calls);
        foreach (var request in calls.Asked.Take(20))
        {
            Theme.Box();
            var at = ImGui.GetCursorScreenPos();
            Theme.Bubble(at + new Vector2(Theme.Px(20)), 40, Who.Name(request.Name), behind: Theme.Up);
            var words = Theme.Room - Theme.Px(52);
            var text = $"{Who.Full(request.Name)} wants to be a contact";
            var high = MathF.Max(Theme.Px(40), Theme.WrappedHigh(text, Size.Normal, words, bold: true));
            if (Theme.Hit("asks " + request.Name, new(Theme.Room, high)))
                shared.Card.Show(request.Name);
            var over = ImGui.IsItemHovered();
            Theme.Tip("Open profile");
            var next = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(
                at + new Vector2(Theme.Px(52), (high - Theme.WrappedHigh(text, Size.Normal, words, bold: true)) / 2)
            );
            Theme.Words(text, over ? Theme.LinkHover : null, width: words, bold: true);
            ImGui.SetCursorScreenPos(next);
            Theme.Gap(10);
            if (Theme.Button("accept " + request.Name, "Accept", Kind.Go))
                voice.Calls.AnswerContact(request, true);
            Theme.Beside(Theme.ButtonWide("Ignore"));
            if (Theme.Button("decline " + request.Name, "Ignore"))
                voice.Calls.AnswerContact(request, false);
            Theme.EndBox();
        }
        var current = calls.Current;
        if (calls.Missed.Count > 0)
        {
            Theme.Heading("Missed", first: true);
            var missedTwins = Who.Twins(calls.Missed.Select(m => m.Name).Distinct());
            Theme.Rows(calls.Missed.Count, (i, at, full) =>
            {
                ImGui.PushID($"{calls.Missed[i].At.Ticks} {calls.Missed[i].Name}");
                Missed(calls.Missed[i], Who.In(missedTwins, calls.Missed[i].Name), calls, at, full);
                ImGui.PopID();
            });
            Theme.Gap(8);
            if (Theme.Link("clear-missed", "Clear list"))
                voice.Calls.ClearMissed();
        }
        Theme.Heading("Contacts", first: calls.Missed.Count == 0);
        Tabs(calls.Contacts.Count);
        rows.Clear();
        // Whoever we are in a call with has a row as well, without being a contact: somebody from the party, for
        // example.
        if (current != null && calls.Contacts.All(p => p.Name != current.Name) && Has(current.Name, null))
            rows.Add((current.Name, null));
        var contacts = InOrder(calls.Contacts);
        foreach (var contact in contacts)
            if (Has(contact.Name, contact))
                rows.Add((contact.Name, contact));
        if (rows.Count == 0)
            Theme.Words(
                calls.Contacts.Count == 0
                    ? calls.Line == VoiceState.Connected
                        ? "Nobody yet. Add somebody, and you can call them wherever they are."
                        : "They show once you're connected."
                    : favorites && !calls.Contacts.Any(c => voice.IsFavorite(c.Name))
                        ? "No favorites yet. Click the star next to a contact."
                        : "Nobody here has that name.",
                Theme.Dim
            );
        var twins = Who.Twins(calls.Contacts.Select(p => p.Name));
        var ringing = shared.Incoming;
        if (ringing != null && scrollToCaller && rows.FindIndex(r => r.Name == ringing.Name) is >= 0 and var place)
            ImGui.SetScrollFromPosY(ImGui.GetCursorPosY() - ImGui.GetScrollY() + (place + 0.5f) * Theme.RowHigh, 0.5f);
        inView = false;
        var (start, movable) = (ImGui.GetCursorScreenPos(), favorites && rows.Count(r => r.Contact != null) > 1);
        if (dragged != null)
            MoveUnderMouse(contacts, start.Y);
        var held = false;
        var width = 0f;
        Theme.Rows(rows.Count, (i, at, full) =>
        {
            var (name, contact) = rows[i];
            width = full;
            ImGui.PushID(name); // a press stays with the contact while their line moves
            if (dragged != null && contact?.Id == dragged)
                Theme.Landing(
                    at + new Vector2(Theme.Px(3)),
                    at + new Vector2(full, Theme.RowHigh) - new Vector2(Theme.Px(3))
                );
            else
                Row(
                    name,
                    Who.In(twins, name),
                    contact,
                    current?.Name == name ? current : null,
                    current != null,
                    status,
                    at,
                    full,
                    movable ? Grip : 0
                );
            if (movable && contact != null)
                held |= Dots(contact, at);
            ImGui.PopID();
        });
        if (dragged != null && rows.Find(r => r.Contact?.Id == dragged) is { Contact: { } moving })
            DrawMoving(moving, Who.In(twins, moving.Name), start, width);
        if (dragged != null && !held)
        {
            dragged = null;
            shared.Save();
        }
        if (ringing != null && !scrollToCaller && !inView && hidden == null)
            hidden = ringing;
        else if (ringing == null)
            hidden = null;
        scrollToCaller = false;
    }

    // ---- the player's own order of their favorites ----

    private static float Grip => Theme.Px(22); // how much room the dots take

    private string? dragged; // the contact whose line follows the mouse
    private float gripOffset; // how far below the top of the line the mouse holds it

    /// <summary>
    /// Everybody by name. The favorites as well until the player moves one of them, and new ones are at the end after
    /// that.
    /// </summary>
    private List<Contact> InOrder(IReadOnlyList<Contact> contacts) =>
        favorites && shared.Settings.FavoriteOrder is { Count: > 0 } order
            ? [.. contacts.OrderBy(c => order.IndexOf(c.Id) is >= 0 and var place ? place : int.MaxValue)]
            : [.. contacts];

    /// <summary>
    /// The line follows the mouse, and the others make room as soon as it is over them. Whoever isn't in the list right
    /// now, because of the tab or the search, keeps their place.
    /// </summary>
    private void MoveUnderMouse(List<Contact> contacts, float top)
    {
        var from = rows.FindIndex(r => r.Contact?.Id == dragged);
        var first = rows.FindIndex(r => r.Contact != null); // a caller who is no contact stays above them
        if (from < 0)
            return;
        var to = Math.Clamp((int)((ImGui.GetIO().MousePos.Y - top) / Theme.RowHigh), first, rows.Count - 1);
        if (to == from)
            return;
        var (moved, there) = (rows[from], contacts.IndexOf(rows[to].Contact!));
        rows.RemoveAt(from);
        rows.Insert(to, moved);
        contacts.Remove(moved.Contact!);
        contacts.Insert(there, moved.Contact!);
        var ids = contacts.Where(c => voice.IsFavorite(c.Name)).Select(c => c.Id).ToList();
        // the others are no favorites any more, or belong to another character or voice server
        shared.Settings.FavoriteOrder = [.. ids, .. shared.Settings.FavoriteOrder.Except(ids).Take(1000)];
    }

    /// <summary>The dots that a line is moved by. True while they are held.</summary>
    private bool Dots(Contact contact, Vector2 at)
    {
        var (spot, size) = (at + new Vector2(0, (Theme.RowHigh - Theme.Px(44)) / 2), new Vector2(Grip, Theme.Px(44)));
        ImGui.SetCursorScreenPos(spot);
        Theme.Hit("grip " + contact.Name, size);
        var (over, held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
        if (over || held)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        Theme.Tip(dragged != null ? "" : "Drag to reorder");
        if (ImGui.IsItemActivated())
            (dragged, gripOffset) = (contact.Id, ImGui.GetIO().MousePos.Y - at.Y);
        else if (dragged != contact.Id)
            DrawDots(spot, size, over && dragged == null);
        return held;
    }

    private static void DrawDots(Vector2 spot, Vector2 size, bool over)
    {
        var draw = ImGui.GetWindowDrawList();
        if (over)
            draw.AddRectFilled(spot, spot + size, Theme.U32(Theme.Up), Theme.Px(5));
        Icons.Draw(
            draw,
            Icon.Grip,
            spot + (size - new Vector2(Theme.Px(20))) / 2,
            Theme.Px(20),
            over ? Theme.Gold : Theme.GripDots,
            3.2f
        );
    }

    /// <summary>Whoever is being moved, at the mouse.</summary>
    private void DrawMoving(Contact contact, string name, Vector2 start, float full)
    {
        var (high, size, draw) = (Theme.RowHigh, Theme.Narrow ? 36 : 40, ImGui.GetWindowDrawList());
        var at = new Vector2(
            start.X,
            Math.Clamp(
                ImGui.GetIO().MousePos.Y - gripOffset,
                start.Y - high / 2,
                start.Y + high * (rows.Count - 0.5f)
            )
        );
        draw.AddRectFilled(at, at + new Vector2(full, high), Theme.U32(Theme.Up2), Theme.Px(8));
        draw.AddRect(at, at + new Vector2(full, high), Theme.U32(Theme.Gold), Theme.Px(8));
        DrawDots(at + new Vector2(0, (high - Theme.Px(44)) / 2), new(Grip, Theme.Px(44)), false);
        Face.Draw(shared, at + new Vector2(Grip + Theme.Px(6) + Theme.Px(size) / 2f, high / 2), size, contact.Name, contact.Look);
        var left = Grip + Theme.Px(6 + size) + Theme.Px(Theme.Narrow ? 8 : 12);
        Theme.PutCut(
            at + new Vector2(left, (high - Theme.High(Size.Normal)) / 2),
            full - left - Theme.Px(10),
            name,
            Theme.Text,
            bold: true
        );
    }

    /// <summary>All of them or the favorites, and beside that the search if there are many.</summary>
    private void Tabs(int contacts)
    {
        if (contacts == 0)
        {
            (favorites, search) = (false, "");
            return;
        }
        if (Theme.Seg("contacts", ["All", "Favorites"], favorites ? 1 : 0) is >= 0 and var tab)
            favorites = tab == 1;
        if (contacts > 8 || search != "")
        {
            Theme.Beside(Theme.Px(150), 10);
            Theme.Input("search-contacts", "Search contacts", ref search, 40, Theme.Room);
        }
        Theme.Gap(8);
    }

    private void Missed(MissedCall missed, string name, CallsStatus calls, Vector2 at, float full)
    {
        var (high, size, gap, contact) = (
            Theme.RowHigh,
            Theme.Narrow ? 36 : 40,
            Theme.Px(Theme.Narrow ? 8 : 12),
            calls.Contacts.FirstOrDefault(p => p.Name == missed.Name)
        );
        var (blocked, small) = (voice.IsBlocked(missed.Name), full < Theme.Txt(430));
        Face.Draw(
            shared,
            at + new Vector2(Theme.Px(6) + Theme.Px(size) / 2f, high / 2),
            size,
            missed.Name,
            contact?.Look,
            contact == null ? null
                : blocked || !contact.Online ? Theme.Away
                : contact.Dnd ? Theme.Busy
                : Theme.Live
        );
        var back = Theme.Px(38);
        var right = at.X + full - Theme.Px(2) - back;
        ImGui.SetCursorScreenPos(new(right, at.Y + (high - Theme.Px(38)) / 2));
        var can = !blocked && (contact is { Online: true } || (contact == null && voice.InParty(missed.Name)));
        var why =
            blocked ? "You blocked them."
            : !can
                ? contact == null ? "They aren't a contact."
                    : $"{Who.Name(missed.Name)} is offline."
            : calls.Current != null ? "You're in a call already."
            : "Call back";
        if (
            Theme.Ico("call-back", Icon.Phone, Theme.Text, why, 38, 38, enabled: can && calls.Current == null)
        )
            voice.Calls.Ring(missed.Name);
        right -= Theme.Px(8 + 30);
        ImGui.SetCursorScreenPos(new(right, at.Y + (high - Theme.Px(34)) / 2));
        using (Theme.Tools(at, new(full, high)))
            if (Theme.Ico("forget", Icon.X, Theme.Text, "Remove from this list"))
                voice.Calls.Forget(missed);
        var left = at.X + Theme.Px(6 + size) + gap;
        var when =
            missed.At.Date == DateTime.Now.Date
                ? small
                    ? $"{missed.At:HH:mm}"
                    : $"Called at {missed.At:HH:mm}"
                : small
                    ? missed.At.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)
                    : $"Called on {missed.At.ToString("d MMM", CultureInfo.InvariantCulture)} at {missed.At:HH:mm}";
        var isNew = fresh.Contains(missed with { Seen = true });
        if (
            Theme.Words2(
                "missed " + missed.Name,
                new(left, at.Y + Theme.Px(5)),
                right - gap - left,
                high - Theme.Px(10),
                name,
                isNew ? "New" : when,
                moreColor: isNew ? Theme.Gold : null,
                tail: isNew ? $" \u00b7 {when}" : "",
                tailColor: Theme.Dim
            )
        )
            shared.Card.Show(missed.Name);
        if (Theme.RightClicked(at, new(full, high)))
            shared.OpenMenu(menu => shared.Menus.Person(menu, missed.Name));
    }

    private void Row(
        string player,
        string name,
        Contact? contact,
        CallView? call,
        bool busy,
        VoiceStatus status,
        Vector2 at,
        float full,
        float indent
    )
    {
        var (high, size, gap, blocked) = (
            Theme.RowHigh,
            Theme.Narrow ? 36 : 40,
            Theme.Px(Theme.Narrow ? 8 : 12),
            voice.IsBlocked(player)
        );
        var ringing = call is { Phase: CallPhase.Ringing };
        var shake = 0f;
        if (ringing)
        {
            // the frame and the name move, and never a button
            var (draw, edge) = (ImGui.GetWindowDrawList(), at + new Vector2(shake = shared.Shake(), 0));
            draw.AddRectFilled(
                edge + Vector2.One,
                edge + new Vector2(full, high) - Vector2.One,
                Theme.U32(Theme.Gold with { W = Golden }),
                Theme.Px(6)
            );
            draw.AddRect(
                edge + Vector2.One,
                edge + new Vector2(full, high) - Vector2.One,
                Theme.U32(Theme.Gold with { W = 0.53f }),
                Theme.Px(6)
            );
            var (upper, lower) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight());
            inView = at.Y >= upper && at.Y + high <= lower;
        }
        var online = contact?.Online == true && !blocked;
        Face.Draw(
            shared,
            at + new Vector2(shake + indent + Theme.Px(6) + Theme.Px(size) / 2f, high / 2),
            size,
            player,
            contact?.Look,
            contact == null ? null
                : !online ? Theme.Away
                : contact.Dnd ? Theme.Busy
                : Theme.Live,
            call is { Phase: CallPhase.On } && CallBox.TheyTalk(status) ? Slot.Call : null
        );
        var left = at.X + shake + indent + Theme.Px(6 + size) + gap;
        var small = full < Theme.Txt(430);
        float answer = small ? Theme.Px(38) : Theme.ButtonWide("Answer", Icon.Phone);
        float ignore = small ? Theme.Px(38) : Theme.ButtonWide("Ignore", Icon.Phone);
        var buttons = ringing ? answer + Theme.Px(8) + ignore : Theme.Px(38);
        var right = at.X + full - Theme.Px(ringing ? 8 : 2) - buttons;
        var words = right - gap;
        // In a very narrow window with big letters there is no room for it. Then it is in the menu and on the card.
        var star = right - Theme.Px(8 + Favorite.Wide);
        if (contact != null && !blocked && star - gap - left >= Theme.Txt(70))
        {
            ImGui.SetCursorScreenPos(new(star, at.Y + (high - Theme.Px(34)) / 2));
            Favorite.Draw(shared, "favorite " + player, player);
            words = star - gap;
        }
        if (call is { Phase: CallPhase.On } && status.Call.Peers.Any(p => p.Deafened))
        {
            words -= Theme.DeafWide + gap;
            Theme.Deafened("in the call " + player, new(words + gap, at.Y + Theme.Px(5)), high - Theme.Px(10));
        }
        var (more, color) = call?.Phase switch
        {
            CallPhase.Ringing => (
                "Calling you...",
                Readable.On(Vector4.Lerp(Theme.Worst(Theme.Win), Theme.Gold, Golden), Theme.Gold)
            ),
            CallPhase.Calling => (status.Calls.WontRing ? "Won't ring for them" : "Ringing...", Theme.Dim),
            CallPhase.On => (
                status.Call.State != VoiceState.Connected || status.Call.Peers.Count == 0 ? "Connecting..."
                : voice.Calls.Seconds is { } seconds ? $"In a call · {Calls.Time(seconds)}"
                : "In a call",
                Theme.Dim
            ),
            _ => (
                blocked ? "Blocked"
                : !online ? "Offline"
                : contact!.Dnd ? "Do not disturb"
                : "Online",
                Theme.Dim
            ),
        };
        // whoever rings or is in a call with us stands there with their character name
        var own = call == null ? shared.IdOf(contact?.Look) : null;
        if (
            Theme.Words2(
                "contact " + player,
                new(left, at.Y + Theme.Px(5)),
                words - left,
                high - Theme.Px(10),
                name,
                own == null ? more : $"{name} \u00b7 {more}",
                moreColor: color,
                own: own,
                player: player
            )
        )
            shared.Card.Show(player);
        if (Theme.RightClicked(at, new(full, high)))
            shared.OpenMenu(m => shared.Menus.Person(m, player));
        ImGui.SetCursorScreenPos(new(right, at.Y + (high - Theme.Px(38)) / 2));
        if (ringing)
        {
            if (shared.Quietly || Shows(call!))
                IncomingLine.Buttons(shared, "row", call!, small);
        } // otherwise the line above the page has the buttons
        else if (call != null)
        {
            // the receiver as it lies when somebody hangs up
            if (
                Theme.Ico(
                    "hang " + player,
                    Icon.Phone,
                    Theme.Off,
                    call.Phase == CallPhase.On ? "Hang up" : "Cancel",
                    38,
                    38,
                    turn: 0.75f * MathF.PI
                )
            )
                voice.Calls.Stop();
        }
        else if (
            Theme.Ico(
                "call " + player,
                Icon.Phone,
                Theme.Text,
                blocked ? "You blocked them."
                    : !online ? $"{Who.Name(player)} is offline."
                    : busy ? "You're in a call already."
                    : "Call",
                38,
                38,
                enabled: online && !busy
            )
        )
            voice.Calls.Ring(player);
    }

    private void DrawAdd(CallsStatus calls)
    {
        var ready = calls.Line == VoiceState.Connected;
        Theme.Box();
        Theme.BoxHead("Two ways to add someone");
        Theme.Lead("They're near you:", "right-click them in the game and choose Add contact.");
        Theme.Lead("They're somewhere else:", "swap a code. It works once, for one day.");
        Theme.Gap(10);
        // The code comes from the server, so it is copied a moment after the click.
        if (copying && calls.MyCode != "" && calls.MyCode != codeBefore)
            Copy(calls.MyCode);
        if (Theme.Button("my-code", "Copy my code", enabled: ready))
        {
            if (calls.MyCode != "")
                Copy(calls.MyCode);
            else
                RequestCode(calls);
        }
        Theme.Beside(Theme.Px(300));
        if (Theme.Ask("their-code", "Paste their code", ref code, 40, "Add", ready))
        {
            voice.Calls.UseCode(code);
            code = "";
        }
        if (calls.MyCode != "")
        {
            Theme.Gap(10);
            var (at, text) = (ImGui.GetCursorScreenPos(), "Your code: ");
            var wide = Theme.Wide(text, Size.Small) + Theme.Wide(calls.MyCode, Size.Small);
            Theme.Put(at, text, Theme.Dim, Size.Small);
            Theme.Put(at + new Vector2(Theme.Wide(text, Size.Small), 0), calls.MyCode, Theme.Gold, Size.Small);
            ImGui.Dummy(new(wide, Theme.High(Size.Small)));
            Theme.Beside(Theme.Wide("Make a new one", Size.Small), 14);
            if (Theme.Link("new-code", "Make a new one"))
                RequestCode(calls);
        }
        Theme.EndBox();
    }

    private void RequestCode(CallsStatus calls)
    {
        (copying, codeBefore) = (true, calls.MyCode);
        voice.Calls.NewCode();
    }

    private void Copy(string text)
    {
        copying = false;
        ImGui.SetClipboardText(text);
        shared.Say("Code copied. It works once, for one day.");
    }
}
