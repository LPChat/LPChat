// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Everything about one person in one place, over the page: who they are to us, our note, how loud they are, and what
/// can be done. For staff also what they may do about them in their venue or group. A custom ID stands in the place of
/// their name, with the name in small letters below it. Everything that is done here is about the name.
/// </summary>
internal sealed class PersonCard(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private const string Place = "card";

    private string? who;
    private string? communityId; // the venue or group that the card is about, for its owner and staff
    private string? personId; // their id there, if the click was on one of its people

    private bool editingNote;
    private bool startsTyping; // the field that has just opened gets the keyboard

    // as the buttons show it: while the card is open, only a click on them changes it
    private bool muted;
    private bool blocked;
    private string note = "";
    private string removal = ""; // "kick" or "ban", while the card asks about it, or "owner" for making them that
    private string banNote = "";
    private string muteMinutes = ""; // as they are typed, while `removal` is "mute"
    private bool onlyAsks; // the card opened just for those minutes, and closes after that
    private float high; // of the card in the last frame

    private bool opened; // just now: the click that did it doesn't close the card
    private bool mine; // it was our own when it opened
    private readonly ProfileEdit own = new(shared);
    private readonly IdPictures.Preview preview = new(); // of our own ID

    // how their card was asked for. It stays the same one, so that nothing is lost when they go out of sight
    private CardOf? requested;
    private long since; // when it opened

    // what they say about themselves: bio, languages and interests
    private bool aboutShown;
    private bool aboutLate; // it came when the card was on the screen already
    private float lateHigh; // how much of the height it added then
    private Profile says = Profile.Empty; // whose of it is shown
    private readonly BioBox bio = new("card-bio", 3);
    private int banLength; // which of Texts.BanDays
    private const int BanNoteMost = 200;
    private (float Top, float Bottom)? question; // where it stands on the screen
    private int framesToScroll; // for so many more frames the question is brought into view

    public bool Open => who != null;

    /// <summary>Called once per frame, whatever is on screen.</summary>
    public void Begin() => own.Begin();

    /// <summary>The custom ID that is being chosen on our own card. Null: none is.</summary>
    public CustomId? Chosen => mine && Open ? own.Chosen : null;

    /// <param name="person">The id in a venue or group, if the click was on one of its people.</param>
    /// <param name="community">The id of that venue or group, if it isn't the one on screen.</param>
    public void Show(string player, string? person = null, string? community = null)
    {
        Close();
        (who, personId, communityId, high, opened) = (player, person, community, 0, true);
        (requested, since, lateHigh, aboutShown, mine) = (
            null,
            Environment.TickCount64,
            0,
            false,
            player == voice.CharacterName
        );
        (muted, blocked) = (voice.IsMuted(player), voice.IsBlocked(player));
    }

    /// <summary>With the question whether they really should go.</summary>
    public void Ask(string player, string person, bool ban, string? community = null)
    {
        Show(player, person, community);
        Question(ban);
    }

    /// <summary>With the question for how many minutes staff mute them.</summary>
    public void AskMute(string player, string person, string community)
    {
        var asks = who != player || communityId != community || (personId ?? person) != person;
        if (asks)
            Show(player, person, community);
        KeepNote();
        Unasked();
        (removal, muteMinutes, onlyAsks) = ("mute", "", asks);
        (startsTyping, question, framesToScroll) = (true, null, 4);
    }

    private void Question(bool ban)
    {
        (removal, banLength) = (ban ? "ban" : "kick", Array.IndexOf(Texts.BanDays, 7));
        (banNote, question, framesToScroll) = ("", null, 4);
    }

    /// <summary>With the question whether the venue or group should really be theirs.</summary>
    public void AskHandOver(string player, string person, string community)
    {
        Show(player, person, community);
        (removal, question, framesToScroll) = ("owner", null, 4);
    }

    private void Unasked() => (removal, banNote) = ("", "");

    public void Close()
    {
        KeepNote();
        own.End();
        shared.Report.Close(Place);
        (who, personId, communityId) = (null, null, null);
        Unasked();
    }

    /// <summary>Closes what is on top.</summary>
    public void Escape()
    {
        if (shared.Report.In(Place))
            shared.Report.Close(Place);
        else if (removal != "")
            Unasked();
        else if (editingNote)
            KeepNote();
        else if (own.On)
            own.Escape();
        else
            Close();
    }

    private void KeepNote()
    {
        if (!editingNote || who == null)
            return;
        editingNote = false;
        var text = new string([.. note.Trim().Take(VoiceSettings.NoteMost)]);
        if (settings.Notes.GetValueOrDefault(who, "") == text)
            return;
        shared.Set(() =>
        {
            if (text == "")
                settings.Notes.Remove(who);
            else
                settings.Notes[who] = text;
        });
        shared.Say(text == "" ? "Note removed." : "Note saved on this PC.");
    }

    public void Draw(VoiceStatus status)
    {
        if (who is not { } player)
            return;
        // logged out, or in as somebody else: it isn't the same card any more
        if (mine != (player == voice.CharacterName))
        {
            Close();
            return;
        }
        var (corner, free) = (ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail());
        var wide = MathF.Min(free.X, Theme.Px(360));
        var left = corner.X + MathF.Round((free.X - wide) / 2);
        var top = corner.Y;
        if (shared.Incoming != null && !shared.Quietly)
        {
            IncomingLine.Draw(shared, "card", new(left, top), wide, Theme.Card);
            top += IncomingLine.High + Theme.Px(10);
        }
        var size = new Vector2(wide, high > 0 ? high : Theme.Px(440)); // as high as in the last frame
        // Languages come later and push down what is below them. The card itself stays where it is, so from the
        // beginning it leaves room under it for two lines of them. It only moves up if there is far more to say.
        var (room, before) = (free.Y - (top - corner.Y), size.Y - lateHigh);
        var spare =
            aboutShown && !aboutLate
                ? 0
                : Theme.Px(14 + 12 + 8 + 7) + Theme.High(Size.Small) + 2 * Theme.Tall(30, 0, 1);
        var down = MathF.Min(MathF.Min((room - before) / 2, room - before - spare), room - size.Y);
        var at = new Vector2(left, top + MathF.Round(MathF.Max(0, down)));
        var card =
            player == voice.CharacterName ? voice.Profiles.Shown
            : Seen(requested != null ? voice.Profiles.Of(requested, player) : null, player);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, Theme.U32(Theme.Card), Theme.Px(12));
        DrawBanner(at, wide, player, card);
        draw.AddRect(at, at + size, Theme.U32(Theme.Line), Theme.Px(12));
        ImGui.SetCursorScreenPos(at);
        ImGui.SetNextWindowContentSize(new(wide - Theme.Px(16), 0)); // as much space at the right as at the left
        if (ImGui.BeginChild("profile", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            Content(player, status, at, wide, card);
        ImGui.EndChild();
        if (framesToScroll > 0 && question is var (first, last))
        {
            framesToScroll--;
            var (upper, lower) = (ImGui.GetWindowPos().Y, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight());
            // no further than it takes, and its first line stays in view
            var by = first < upper ? first - upper : Math.Clamp(last - lower, 0, first - upper);
            if (by != 0)
                ImGui.SetScrollY(ImGui.GetScrollY() + by);
        }
        // A click beside it closes it, but not while something is being written.
        if (
            !opened
            && who == player
            && !shared.Report.In(Place)
            && banNote == ""
            && (removal != "mute" || muteMinutes == "")
            && ImGui.IsWindowHovered()
            && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
        )
            Close();
        opened = false;
    }

    /// <summary>Of somebody we have blocked as we saw it last, if the server says nothing.</summary>
    private Profile? Seen(Profile? card, string player) =>
        card == null || (card.Look == null && card.Banner == null && !SaysAnything(card))
            ? voice.BlockedCard(player) ?? card
            : card;

    /// <summary>
    /// Behind the top of the card, from edge to edge: their banner, or their color as long as there is none. It has
    /// faded out where the name begins, and whatever lies on it has a ground of its own. So everything can be read,
    /// however bright the banner is.
    /// </summary>
    private void DrawBanner(Vector2 at, float wide, string player, Profile? card)
    {
        var picture =
            card?.Banner is { } banner && shared.Textures.Of(banner) is { } texture
                ? (texture, banner.Width, banner.Height)
                : ((Texture, float, float)?)null;
        Fade.Draw(
            at,
            new(wide, Theme.Px(BannerHigh)),
            card?.Color is { } color ? Palette.Hex(color) : Theme.ColorOf(Who.Name(player)),
            Theme.Px(12),
            picture
        );
    }

    private const float BannerHigh = 152;
    private const float NameFrom = 150; // where the name begins

    /// <summary>
    /// What a supporter shows of themselves. The lists know at once when that has changed, and a card only when it is
    /// asked for again.
    /// </summary>
    private PersonLook? LookOf(
        string player,
        Contact? contact,
        PeerView? here,
        CommunityPerson? person,
        Profile? card
    ) =>
        player == voice.CharacterName ? card?.Look
        : contact != null ? contact.Look ?? voice.BlockedLook(player)
        : here != null ? here.Look
        : person != null ? person.Look
        : card?.Look;

    private void Content(string player, VoiceStatus status, Vector2 at, float wide, Profile? card)
    {
        var me = player == voice.CharacterName;
        var name = Who.Name(player);
        var draw = ImGui.GetWindowDrawList();
        var contact = status.Calls.Contacts.FirstOrDefault(c => c.Name == player);
        var here = Shared.Find(status, player);
        // It stays the same one from then on, or a question would go away because whoever it is about leaves voice.
        communityId ??= (personId == null ? CommunityOfBoth(status, player)?.Id : null)
            ?? (shared.Page is Page.Nearby or Page.Party or Page.Calls or Page.Settings ? null : shared.Venue);
        var community = status.Communities.List.FirstOrDefault(v => v.Id == communityId);
        var person = Find(community, player, personId);
        if (!me)
            requested ??= voice.Profiles.Way(
                status,
                player,
                community != null && (personId ?? person?.Id) is { } inside
                    ? new(CommunityId: community.Id, Person: inside)
                    : null,
                exactly: personId != null
            );
        var look = LookOf(player, contact, here, person, card);
        // Our own as others see it, whatever we have chosen for ourselves in the settings.
        var id = me ? Chosen ?? look?.Id : shared.IdOf(look);

        ImGui.SetCursorScreenPos(at + new Vector2(wide - Theme.Px(40), Theme.Px(8)));
        var close = Theme.Hit("card-close", new(Theme.Px(32)));
        draw.AddCircleFilled(
            at + new Vector2(wide - Theme.Px(24), Theme.Px(24)),
            Theme.Px(16),
            Theme.U32(Theme.TipBack with { W = 0.8f }),
            32
        );
        using (Theme.OnDark())
            Icons.Draw(
                draw,
                Icon.X,
                at + new Vector2(wide - Theme.Px(34), Theme.Px(14)),
                Theme.Px(20),
                ImGui.IsItemHovered() ? Theme.Gold : Theme.White
            );
        draw.AddCircleFilled(
            at + new Vector2(Theme.Px(16 + 46), Theme.Px(96)),
            Theme.Px(46),
            Theme.U32(Theme.Card),
            64
        );
        Face.Draw(shared, at + new Vector2(Theme.Px(16 + 46), Theme.Px(96)), 84, player, look);
        if (me || contact != null)
        {
            var (state, color) =
                me ? shared.Standing(status)
                : blocked || !contact!.Online ? ("Offline", Theme.Away)
                : contact.Dnd ? ("Do not disturb", Theme.Busy)
                : ("Online", Theme.Live);
            var pill = at + new Vector2(Theme.Px(120), Theme.Px(104));
            var tall = MathF.Max(Theme.Px(28), Theme.High(Size.Small));
            var star = blocked ? 0 : 6 + Favorite.Wide; // on our own card the pencil has its place
            // big text in a narrow window
            var room = wide - Theme.Px(120 + 43 + 12 + star);
            var letters = Theme.Wide(state, Size.Small) <= room ? Size.Small : Size.Tiny;
            var words = Theme.Cut(state, room, letters);
            var end = Theme.Px(12 + 11 + 8 + 12) + Theme.Wide(words, letters);
            draw.AddRectFilled(pill, pill + new Vector2(end, tall), Theme.U32(Theme.Nav), tall / 2);
            Theme.Status(pill + new Vector2(Theme.Px(17.5f), tall / 2), Theme.Px(5.5f), color);
            Theme.Put(pill + new Vector2(Theme.Px(31), (tall - Theme.High(letters)) / 2), words, Theme.Text, letters);
            if (words != state)
                Theme.TipHere(pill, new(end, tall), state);
            if (star > 0)
            {
                ImGui.SetCursorScreenPos(pill + new Vector2(end + Theme.Px(6), (tall - Theme.Px(30)) / 2));
                if (me)
                    own.Pencil(30);
                else
                    Favorite.Draw(shared, "card-favorite", player, 30);
            }
        }

        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(16), Theme.Px(NameFrom)));
        ImGui.BeginGroup();
        inner = wide - Theme.Px(32);
        var spot = ImGui.GetCursorScreenPos();
        var marks = Marks.Wide(person, community, shared);
        var size = id == null ? Size.Big : Fitting(player, id);
        var taken = id == null ? Theme.Wide(name, size, true) : PersonName.Wide(player, id, size, bold: true);
        var beside = taken + Theme.Px(6) + marks <= inner;
        if (id == null)
            Theme.Words(name, Theme.Text, size, inner, bold: true);
        else
        {
            PersonName.Put(spot, inner, player, id, Theme.Text, size, bold: true, me ? preview : null);
            ImGui.Dummy(new(inner, Theme.High(size)));
            Theme.TipHere(spot, new(MathF.Min(inner, taken), Theme.High(size)), PersonName.Tip(player, id));
        }
        var below = ImGui.GetCursorScreenPos();
        if (marks > 0 && beside)
            Marks.Draw(spot + new Vector2(taken + Theme.Px(6), 0), person!, Theme.High(size), community, shared);
        ImGui.SetCursorScreenPos(below);
        if (marks > 0 && !beside)
        {
            Marks.Draw(ImGui.GetCursorScreenPos(), person!, Theme.High(Size.Normal), community, shared);
            ImGui.Dummy(new(inner, Theme.High(Size.Normal)));
        }
        Theme.Gap(2);
        var about = Relations(player, here, contact != null, world: id == null);
        if (id != null)
            about = about.Prepend(Who.Full(player));
        Theme.Words(string.Join(" \u00b7 ", about), Theme.Dim, Size.Small, inner);
        lateHigh = 0;
        if (!me || !own.On)
            Arrive(me ? voice.Profiles.Known : aboutShown || SaysAnything(card), card, at, wide);
        if (aboutShown && !own.On)
            Late(() =>
            {
                if (says.Bio == "")
                    return;
                Theme.Gap(6);
                bio.Draw(says.Bio);
                Theme.Gap(4);
            });
        if (here is { Blocked: false } && !me)
            Theme.Words(
                here.InRange && !muted && !here.Dead && !shared.Deaf
                        ? $"You hear them at {Theme.Percent(here.Hearing)}."
                    : muted ? "You don't hear them: muted."
                    : shared.Deaf ? "You're deafened, so you don't hear them."
                    : here.Dead ? "They're dead, so they are quiet for you."
                    : "Too far away to hear.",
                Theme.Dim,
                Size.Small,
                inner
            );
        if (aboutShown && !own.On)
            Late(() =>
            {
                if (mine || says.Languages.Count > 0)
                    Section(inner, "Languages");
                if (says.Languages.Count > 0)
                    ProfileEdit.Chips(says.Languages, inner);
                else if (mine)
                    Theme.Words("None picked yet.", Theme.Dim, Size.Small, inner);
                if (says.Interests.Count == 0)
                    return;
                Section(inner, "Interests");
                ProfileEdit.Chips([.. says.Interests.Select(x => ("", x))], inner);
            });
        if (me)
        {
            own.Draw(player, inner);
            // what an owner shows beside their crown
            if (!own.On && community != null && person != null && Marks.MayPick(voice, community, person))
            {
                Section();
                Head(community);
                Roles(community, person);
            }
        }
        else
        {
            Note(player);
            Voice(player, name, status, contact);
            if (community != null && person != null && CommunityPage.MayAct(community, person))
            {
                var top = ImGui.GetCursorScreenPos().Y;
                Staff(community, person, name);
                question = (top, ImGui.GetCursorScreenPos().Y + Theme.Px(16));
            }
        }
        Theme.Gap(16);
        ImGui.EndGroup();
        high = ImGui.GetCursorPosY();
        if (close)
            Close();
    }

    private float inner;

    /// <summary>
    /// How big the letters of an ID can be. It is one line, and with a big text size a long one gets smaller before any
    /// of it is cut off.
    /// </summary>
    private Size Fitting(string player, CustomId id) =>
        PersonName.Wide(player, id, Size.Big, bold: true) <= inner ? Size.Big
        : PersonName.Wide(player, id, Size.Mid, bold: true) <= inner ? Size.Mid
        : Size.Normal;

    private void Section() => Section(inner);

    /// <summary>A line across the card, and what is below it.</summary>
    internal static void Section(float inner, string head = "")
    {
        Theme.Gap(14);
        Theme.Rule(ImGui.GetCursorScreenPos(), inner);
        Theme.Gap(12);
        if (head == "")
            return;
        Theme.Words(head, Theme.Dim, Size.Small, inner, bold: true);
        Theme.Gap(8);
    }

    private static bool SaysAnything(Profile? card) =>
        card != null && (card.Bio != "" || card.Languages.Count > 0 || card.Interests.Count > 0);

    /// <summary>
    /// What they say about themselves, once we know it. It pushes down what is below it, so when the card has been open
    /// for a while it waits until the mouse isn't there. That of others stays as it came until the card closes.
    /// </summary>
    private void Arrive(bool known, Profile? card, Vector2 at, float wide)
    {
        var top = ImGui.GetCursorScreenPos().Y;
        if (!known)
            aboutShown = false;
        else if (
            !aboutShown
            && (
                Environment.TickCount64 - since < 500
                || !ImGui.IsMouseHoveringRect(new(at.X, top), at + new Vector2(wide, high))
            )
        )
        {
            (aboutShown, aboutLate, says) = (true, high > 0, card!);
            if (removal != "")
                framesToScroll = 4; // the question is further down now
        }
        if (aboutShown && mine)
            says = card!.ForOthers();
    }

    /// <summary>Draws some of that, and counts how much higher the card is with it.</summary>
    private void Late(Action draw)
    {
        var top = ImGui.GetCursorScreenPos().Y;
        draw();
        if (aboutLate)
            lateHigh += ImGui.GetCursorScreenPos().Y - top;
    }

    /// <summary>
    /// The venue or group that both of us are in voice in. The card is about that one when somebody is clicked
    /// elsewhere: nearby, in the party or in the game.
    /// </summary>
    internal static CommunityView? CommunityOfBoth(VoiceStatus status, string player) =>
        Dock.Venue(status) is { } community && Find(community, player, null) is { Here: true } ? community : null;

    /// <summary>
    /// Who that is in the venue or group. Without an id only if nobody else there has the same name, because this is
    /// about removing people.
    /// </summary>
    internal static CommunityPerson? Find(CommunityView? community, string player, string? id)
    {
        if (community == null)
            return null;
        var all = community.People.Where(p => id != null ? p.Id == id : p.Name == player).Take(2).ToList();
        // for a guest only the channels have people in them
        return all.Count == 1 ? all[0]
            : id == null ? null
            : community.Channels.SelectMany(c => c.Inside).FirstOrDefault(p => p.Id == id);
    }

    internal static IEnumerable<string> Relations(string player, PeerView? here, bool contact, bool world = true)
    {
        if (world && Who.World(player) is { Length: > 0 } home)
            yield return "@ " + home;
        if (here?.Distance is { } far)
            yield return Theme.Yalms(far);
        if (here?.InParty == true)
            yield return "Party";
        if (here?.Relation.HasFlag(Relation.Friend) == true)
            yield return "Friend";
        if (here?.Relation.HasFlag(Relation.Company) == true)
            yield return "Free Company";
        if (contact)
            yield return "Contact";
    }

    private void Note(string player)
    {
        Section();
        var saved = settings.Notes.GetValueOrDefault(player, "");
        if (editingNote)
        {
            Theme.Words("Your note", width: inner, bold: true);
            Theme.Gap(6);
            var typed = note;
            var enter = Paper.Input(
                "note-text",
                "Where you met, what they like...",
                ref note,
                VoiceSettings.NoteMost,
                inner,
                begin: startsTyping
            );
            startsTyping = false;
            if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                note = typed; // Escape would bring back what stood there before
            Theme.Gap(8);
            const string Only = "Only you can see this.";
            if (Theme.Wide(Only, Size.Small) + Theme.Px(8) + Theme.ButtonWide("Done") > inner)
            {
                Theme.Words(Only, Theme.Dim, Size.Small, inner);
                Theme.Gap(8);
            }
            else
                Theme.Put(
                    ImGui.GetCursorScreenPos() + new Vector2(0, (Theme.Px(38) - Theme.High(Size.Small)) / 2),
                    Only,
                    Theme.Dim,
                    Size.Small
                );
            ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(inner - Theme.ButtonWide("Done"), 0));
            if (Theme.Button("note-done", "Done", Kind.Go) || enter)
                KeepNote();
            return;
        }
        var text = saved == "" ? "Only you can see it." : saved;
        var words = inner - Theme.Px(4 + 20 + 11 + 4);
        var size = new Vector2(
            inner,
            Theme.High(Size.Normal) + Theme.WrappedHigh(text, Size.Small, words) + Theme.Px(8)
        );
        var hit = Theme.Hit("note-edit", size);
        var (corner, next, draw) = (ImGui.GetItemRectMin(), ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList());
        if (ImGui.IsItemHovered())
            draw.AddRectFilled(corner, corner + size, Theme.U32(Theme.Up2), Theme.Px(6));
        Icons.Draw(draw, Icon.Note, corner + new Vector2(Theme.Px(4), Theme.Px(6)), Theme.Px(20), Theme.Text);
        Theme.Put(
            corner + new Vector2(Theme.Px(35), Theme.Px(4)),
            saved == "" ? "Add note" : "Your note",
            Theme.Text,
            bold: true
        );
        ImGui.SetCursorScreenPos(corner + new Vector2(Theme.Px(35), Theme.Px(4) + Theme.High(Size.Normal)));
        Theme.Words(text, Theme.Dim, Size.Small, words);
        ImGui.SetCursorScreenPos(next);
        if (hit)
            (editingNote, startsTyping, note) = (true, true, saved);
    }

    private void Voice(string player, string name, VoiceStatus status, Contact? contact)
    {
        Section();
        if (!blocked)
        {
            if (
                Theme.Ico(
                    "card-mute",
                    muted ? Icon.VolumeOff : Icon.Volume,
                    muted ? Theme.Red : Theme.Text,
                    muted ? "Muted. Click to unmute." : "Mute",
                    high: 38
                )
            )
                shared.Mute(player, muted = !muted);
            ImGui.SameLine(0, Theme.Px(8));
            var volume = shared.Of(player).Volume;
            if (
                Theme.Slider(
                    "card-volume",
                    ref volume,
                    0,
                    2,
                    Theme.Percent(volume),
                    inner - Theme.Px(38),
                    out var done,
                    52
                )
            )
                voice.SetPerson(player, volume, muted);
            if (done)
                shared.Save();
            Theme.Gap(12);
        }
        var start = true;

        void Next(string text, Icon? icon = null)
        {
            if (!start)
                Beside(Theme.ButtonWide(text, icon));
            start = false;
        }

        var current = status.Calls.Current;
        if (!blocked && current?.Name == player && current.Phase != CallPhase.Ringing)
        {
            Next("Hang up");
            if (Theme.Button("card-hang-up", "Hang up", Kind.Bad))
                voice.Calls.Stop();
        }
        else if (!blocked && (contact != null || voice.InParty(player)))
        {
            Next("Call", Icon.Phone);
            var why =
                contact is { Online: false } ? $"{name} is offline."
                : current != null ? "You're in a call already."
                : "";
            if (Theme.Button("card-call", "Call", icon: Icon.Phone, enabled: why == "", tip: why))
                voice.Calls.Ring(player);
        }
        if (!blocked && contact == null && voice.IdOf(player) is { } peer)
        {
            Next("Add contact");
            if (Theme.Button("card-add", "Add contact"))
                voice.Calls.AskContact(peer, player);
        }
        if (voice.Reports.Knows(player))
        {
            Next("Report");
            if (Theme.Button("card-report", "Report"))
            {
                if (shared.Report.In(Place))
                    shared.Report.Close(Place);
                else
                    shared.Report.Open(Place);
            }
        }
        var block = blocked ? "Unblock" : "Block";
        var removes = contact != null && !blocked; // that can't be undone without the other one
        var asks = removes && Theme.Asking("card-block");
        Next(removes ? "Yes" : block);
        if (removes ? Theme.Twice("card-block", block, "Yes") : Theme.Button("card-block", block, Kind.Bad))
        {
            voice.SetBlocked(player, blocked = !blocked);
            shared.Save();
            if (contact != null)
                requested = null; // they have to be asked about in another way now
        }
        if (contact != null)
        {
            Next("Really remove?");
            if (Theme.Twice("card-remove", "Remove contact", "Really remove?"))
                voice.Calls.RemoveContact(contact);
        }
        if (asks && !blocked)
        {
            Theme.Gap(8);
            Theme.Words("Are you sure you want to block them? This also removes you from each other's contacts.", Theme.Dim, Size.Small, inner);
        }
        if (blocked)
        {
            Theme.Gap(8);
            Theme.Words("Blocked: neither of you hears the other, anywhere.", Theme.Dim, Size.Small, inner);
            StillInOurs(player);
        }
        if (!shared.Report.In(Place))
            return;
        Theme.Gap(12);
        Theme.Box(below: 0);
        shared.Report.Draw(player);
        Theme.EndBox();
    }

    /// <summary>A block keeps nobody out of a venue or group, so their owner can ban them there as well.</summary>
    private void StillInOurs(string player)
    {
        foreach (var community in shared.Now.Communities.List)
        {
            if (
                !community.Me.Owner
                || Find(community, player, null) is not { } person
                || !CommunityPage.MayRemove(community, person)
            )
                continue;
            Theme.Gap(10);
            Theme.Words($"They're still in {community.Name}.", width: inner);
            Theme.Gap(6);
            if (!Theme.Button("ban-too " + community.Id, "Ban them there", Kind.Bad, Icon.Ban))
                continue;
            Ask(player, person.Id, ban: true, community.Id);
            return;
        }
    }

    /// <summary>How much of their mute is left, and the menu that gives it another length.</summary>
    private void MutedFor(CommunityView community, CommunityPerson person)
    {
        var left = TimedMute.Left(voice, person.MutedUntil);
        var (at, says) = (
            ImGui.GetCursorScreenPos(),
            $"{Texts.NounBig(community)} muted{(left == "" ? " until staff undo it." : $". {left} left.")}"
        );
        Theme.Put(at, says, Theme.Red, Size.Small);
        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Wide(says, Size.Small) + Theme.Px(12), 0));
        if (Theme.Link("card-mute-time", "Change"))
            shared.OpenMenu(m => shared.Menus.MuteFor(m, community.Id, person.Id));
        Theme.Gap(8);
    }

    /// <summary>For how long staff mute them, if it is none of the lengths in the menu.</summary>
    private void HowLong(CommunityView community, CommunityPerson person, string name)
    {
        Theme.Words($"Mute {name} for how many minutes?", width: inner, bold: true);
        Theme.Gap(10);
        if (startsTyping)
            ImGui.SetKeyboardFocusHere();
        startsTyping = false;
        var enter = Theme.Input(
            "mute-minutes",
            $"1 to {TimedMute.Longest}",
            ref muteMinutes,
            6,
            Theme.Px(110),
            ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.EnterReturnsTrue
        );
        var minutes = TimedMute.Typed(muteMinutes);
        Beside(Theme.ButtonWide("Mute"));
        if (Theme.Button("mute-yes", "Mute", Kind.Go, enabled: minutes > 0) || (enter && minutes > 0))
        {
            StaffActs.Mute(shared, community, person, true, minutes);
            if (onlyAsks)
                Close();
            else
                Unasked();
            return;
        }
        Beside(Theme.ButtonWide("Cancel"));
        if (Theme.Button("mute-no", "Cancel"))
            Unasked();
    }

    /// <summary>What the owner and staff can do about them in this venue or group.</summary>
    private void Staff(CommunityView community, CommunityPerson person, string name)
    {
        Section();
        Head(community);
        if (removal == "owner" && community.Me.Owner)
        {
            Theme.Words($"Make {name} the owner?", width: inner, bold: true);
            Theme.Words(HandOver.Words(community), Theme.Dim, Size.Small, inner);
            Theme.Gap(10);
            if (HandOver.Button("card-owner-yes", voice, community, person))
            {
                Close();
                return;
            }
            Beside(Theme.ButtonWide("Cancel"));
            if (Theme.Button("remove-no", "Cancel"))
                Unasked();
            return;
        }
        var remove = CommunityPage.MayRemove(community, person);
        if (removal is "kick" or "ban" && remove)
        {
            var ban = removal == "ban";
            Theme.Words(
                ban ? $"Ban {name}?" : $"Kick {name} from this {Texts.Noun(community)}?",
                width: inner,
                bold: true
            );
            Theme.Words(
                ban
                    ? "They leave now and can't join while the ban lasts."
                    : "They leave now, but can join again with the code.",
                Theme.Dim,
                Size.Small,
                inner
            );
            Theme.Gap(10);
            if (ban)
            {
                const string Long = "How long";
                var (at, wide) = (
                    ImGui.GetCursorScreenPos(),
                    MathF.Min(inner - Theme.Wide(Long) - Theme.Px(12), Theme.Px(260))
                );
                Theme.Put(at + new Vector2(0, (Theme.Px(38) - Theme.High(Size.Normal)) / 2), Long, Theme.Text);
                ImGui.SetCursorScreenPos(at + new Vector2(inner - wide, 0));
                if (Theme.Pick("ban-length", Texts.BanNames, Texts.BanNames[banLength], wide) is >= 0 and var picked)
                    banLength = picked;
                Theme.Gap(12);
                Theme.Input("ban-note", "Why? (optional)", ref banNote, BanNoteMost, inner);
                Theme.Gap(6);
                Theme.Words("Only the owner and staff see the note.", Theme.Dim, Size.Small, inner);
                Theme.Gap(10);
            }
            if (Theme.Button("remove-yes", ban ? "Ban" : "Kick", Kind.End))
            {
                voice.Communities.Kick(community, person, ban, ban ? Texts.BanDays[banLength] : 0, banNote);
                Close();
                return;
            }
            Beside(Theme.ButtonWide("Cancel"));
            if (Theme.Button("remove-no", "Cancel"))
                Unasked();
            return;
        }
        if (Marks.MayPick(voice, community, person))
        {
            Roles(community, person);
            Theme.Gap(12);
        }
        if (removal == "mute" && TimedMute.Offered(voice))
        {
            HowLong(community, person, name);
            return;
        }
        var (mute, kick) = (StaffWords.Mute(community, person.StaffMuted), $"Kick from {Texts.Noun(community)}");
        if (person.StaffMuted && TimedMute.Offered(voice))
            MutedFor(community, person);
        if (
            Theme.Button(
                "card-server-mute",
                mute,
                person.StaffMuted ? Kind.Bad : Kind.Plain,
                person.StaffMuted ? Icon.MicOff : Icon.Mic
            )
        )
            StaffActs.Mute(shared, community, person);
        if (community.Channels.FirstOrDefault(c => c.Inside.Any(i => i.Id == person.Id)) is { } channel)
        {
            Beside(Theme.ButtonWide("Remove from channel", Icon.Leave));
            if (Theme.Button("card-out", "Remove from channel", icon: Icon.Leave, tip: channel.Name))
                StaffActs.TakeOut(shared, community, channel, person);
        }
        if (!remove)
            return; // only the owner can remove a DJ
        Beside(Theme.ButtonWide(kick, Icon.Boot));
        if (Theme.Button("card-kick", kick, icon: Icon.Boot))
            Question(false);
        Beside(Theme.ButtonWide("Ban", Icon.Ban));
        if (Theme.Button("card-ban", "Ban", Kind.Bad, Icon.Ban))
            Question(true);
    }

    /// <summary>Which venue or group what is below is about.</summary>
    private void Head(CommunityView community)
    {
        Theme.PutCut(ImGui.GetCursorScreenPos(), inner, community.Name, Theme.Gold, Size.Small, bold: true);
        ImGui.Dummy(new(inner, Theme.High(Size.Small)));
        Theme.Gap(8);
    }

    private void Roles(CommunityView community, CommunityPerson person)
    {
        var at = ImGui.GetCursorScreenPos();
        Theme.Put(at + new Vector2(0, (Theme.Px(38) - Theme.High(Size.Normal)) / 2), "Roles", Theme.Text);
        ImGui.SetCursorScreenPos(at + new Vector2(inner - Theme.Px(210), 0));
        Marks.Pick(shared, community, person, "card-role", Theme.Px(210));
    }

    private void Beside(float width)
    {
        var right = ImGui.GetWindowPos().X + Theme.Px(16) + inner;
        if (ImGui.GetItemRectMax().X + Theme.Px(8) + width <= right + 1)
            ImGui.SameLine(0, Theme.Px(8));
        else
            Theme.Gap(8);
    }
}
