// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Changing what is on our own card: a short bio, the color of the banner, the languages and the interests, and for
/// supporters their custom ID and their pictures. What is chosen shows at once; <see cref="Profiles"/> knows when the
/// server is told.
/// </summary>
internal sealed class ProfileEdit
{
    // Bright: a white tick wouldn't be seen on it.
    private static readonly (string Name, int Color, bool Bright)[] common =
    [
        ("Red", 0xd93a3a, false),
        ("Orange", 0xf0852d, false),
        ("Yellow", 0xf2cf3b, true),
        ("Green", 0x3da35d, false),
        ("Light blue", 0x5bbcf0, true),
        ("Blue", 0x3f6fd6, false),
        ("Purple", 0x8a4fd3, false),
        ("Pink", 0xec6fae, false),
        ("Brown", 0x8a5a3b, false),
        ("White", 0xf2f2f2, true),
        ("Gray", 0x8b93a3, false),
        ("Black", 0x15171f, false),
    ];

    private const int Rows = 5; // of what a search finds
    private readonly Shared shared;
    private readonly Profiles mine;
    private readonly IdEdit id;
    private readonly PictureEdit pictures;
    private readonly ColorField anyColor;
    private bool focus;
    private bool cleared;
    private string searchText = "";
    private (string Text, int Picked, (Language Is, string Others)[] All) found = ("", 0, []);
    private string likeText = "";
    private bool likeFocus;
    private string bio = ""; // as it is typed
    private volatile bool bioKept; // the server said no to it, so it is still in the field the next time

    public ProfileEdit(Shared shared)
    {
        (this.shared, mine, id, pictures) = (shared, shared.Voice.Profiles, new(shared), new(shared));
        anyColor = new(shared, "color");
        mine.NotSaved = error => shared.Say($"Your profile wasn't saved. {Texts.Explain(error)}", bad: true);
        mine.TextsRefused = (error, aboutBio, aboutInterests) =>
        {
            bioKept |= aboutBio;
            var what =
                !aboutBio ? "Your interests weren't"
                : aboutInterests ? "Your bio and interests weren't"
                : "Your bio wasn't";
            shared.Say($"{what} saved. {Texts.Explain(error)}", bad: true);
        };
    }

    /// <summary>It is being changed.</summary>
    public bool On { get; private set; }

    /// <summary>The custom ID that is being chosen, for the card. Null: none is.</summary>
    public CustomId? Chosen => On ? id.Chosen : null;

    /// <summary>What only supporters can change is there. Without perks nothing says that it could be.</summary>
    private bool Perks => shared.Voice.Supporter.Status.Perks;

    private (bool Perks, DateTimeOffset? Until) last; // as it was in the last frame

    /// <summary>
    /// Called once per frame, whatever is on screen: the server may answer after the card was closed.
    /// </summary>
    public void Begin()
    {
        // They end by our clock, and once more when the server says so, because its clock may be behind ours.
        var now = (Perks, shared.Voice.Supporter.Status.Until);
        if (!now.Perks && last.Until != null && now != last)
            mine.Refresh(); // our card is to show what others see
        last = now;
        id.Begin(Perks);
        pictures.Begin(Perks);
    }

    /// <summary>The player is done, or the card closes.</summary>
    public void End()
    {
        if (!On)
            return;
        if (anyColor.Close() is { } typed)
            mine.Paint(typed);
        if (HasTexts && mine.Shown.TextsOff == "")
            mine.Write(bio);
        (On, searchText, likeText) = (false, "", "");
        id.Close();
        pictures.Close();
        mine.Done();
    }

    /// <summary>Ends it, unless the same key has just emptied a field.</summary>
    public void Escape()
    {
        if (!cleared)
            End();
    }

    /// <summary>The pencil on our own card, which begins it. Until it is done there is none.</summary>
    public void Pencil(float high)
    {
        if (On)
            return;
        On = Theme.Ico(
            "profile-edit",
            Icon.Pen,
            Theme.Text,
            mine.Known ? "Edit profile" : "Not connected yet. The voice server keeps your profile.",
            Favorite.Wide,
            high,
            enabled: mine.Known
        );
        if (On && !bioKept)
            bio = mine.Shown.Bio;
        bioKept &= !On;
    }

    public void Draw(string player, float inner)
    {
        cleared = false;
        if (!mine.Known)
            End();
        if (On)
        {
            if (Perks)
                cleared = id.Draw(inner);
            else
            {
                // they are over
                id.Close();
                pictures.Close();
            }
            if (HasTexts)
                Bio(mine.Shown, inner);
            Banner(player, mine.Shown, inner);
            Spoken(mine.Shown.Languages, inner);
            if (HasTexts)
                Liked(mine.Shown, inner);
            PersonCard.Section(inner);
            if (Theme.Button("profile-done", "Done", Kind.Go))
                End();
        }
    }

    // ---- the bio ----

    /// <summary>There is a place for a bio and for interests.</summary>
    private bool HasTexts => shared.Voice.Features >= ServerFeatures.AboutPlayers;

    private void Bio(Profile shown, float inner)
    {
        PersonCard.Section(inner, "Short bio");
        if (shown.TextsOff != "")
        {
            Theme.Words(Texts.Explain(shown.TextsOff), Theme.Dim, Size.Small, inner);
            return;
        }
        var typed = bio;
        var enter = Paper.Input("bio", "A few words about you", ref bio, Profile.LongestBio, inner);
        var done = ImGui.IsItemDeactivated();
        if (done && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            cleared |= typed != bio; // it is as it was before
        if (done || enter)
            mine.Write(bio);
        Theme.Gap(4);
        var counter = $"{bio.Length} of {Profile.LongestBio}";
        Theme.Put(
            ImGui.GetCursorScreenPos() + new Vector2(inner - Theme.Wide(counter, Size.Small), 0),
            counter,
            Theme.Dim,
            Size.Small
        );
        ImGui.Dummy(new(inner, Theme.High(Size.Small)));
    }

    // ---- the color ----

    private void Banner(string player, Profile shown, float inner)
    {
        PersonCard.Section(inner, "Banner color");
        var (at, draw, gap) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), Theme.Px(8));
        var side = MathF.Min(Theme.Px(34), MathF.Floor((inner - 5 * gap) / 6)); // two rows of six, however narrow it is
        for (var i = 0; i < common.Length; i++)
        {
            var (name, color, bright) = common[i];
            ImGui.SetCursorScreenPos(at + new Vector2(i % 6, i / 6) * (side + gap));
            if (Swatch.Draw("color " + name, name, Palette.Hex(color), side, shown.Color == color, bright))
                mine.Paint(color);
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(inner, 2 * side + gap));
        Theme.Gap(12);

        var rgb = shown.Color ?? NameColor.Rgb(Theme.ColorOf(Who.Name(player)));
        if (anyColor.Draw(rgb, rgb, inner) is { } chosen)
            mine.Paint(chosen);
        if (anyColor.Held)
            mine.Hold();
        if (!Perks)
            return;
        Theme.Gap(12);
        pictures.Draw(inner);
    }

    // ---- the languages ----

    private void Spoken(IReadOnlyList<Language> picked, float inner)
    {
        PersonCard.Section(inner, "Languages you speak");
        if (picked.Count == 0)
            Theme.Words("None picked yet.", Theme.Dim, Size.Small, inner);
        else if (Chips(picked, inner, take: true) is >= 0 and var gone)
        {
            mine.Unspeak(picked[gone]);
            focus = true;
        }
        if (picked.Count < Languages.Most)
            Search(picked, inner);
        else
            (searchText, focus) = ("", false);
        HowMany(picked.Count, Languages.Most, inner);
    }

    private static void HowMany(int picked, int most, float inner)
    {
        Theme.Gap(8);
        Theme.Words(
            picked < most ? $"Up to {most}. {picked} picked." : $"That's all {most}. Remove one to add another.",
            Theme.Dim,
            Size.Small,
            inner
        );
    }

    private void Search(IReadOnlyList<Language> picked, float inner)
    {
        Theme.Gap(10);
        if (focus)
            ImGui.SetKeyboardFocusHere(); // to the next one without the mouse
        focus = false;
        var typed = searchText;
        var enter = Theme.Input(
            "language-find",
            "Search languages",
            ref searchText,
            40,
            inner,
            ImGuiInputTextFlags.EnterReturnsTrue
        );
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            (searchText, cleared) = ("", cleared || typed != "");
        if (searchText.Trim() == "")
            return;
        if (found.Text != searchText || found.Picked != picked.Count)
            found = (
                searchText,
                picked.Count,
                [.. Languages.Search(searchText, picked).Select((l, i) => (l, i < Rows ? Drawn(l.Others) : ""))]
            );
        Theme.Gap(4);
        var all = found.All;
        if (all.Length == 0)
            Line(
                Languages.Search(searchText, []).Count > 0
                    ? "You already picked that one."
                    : $"No language found for \"{searchText.Trim()}\".",
                inner
            );
        var take = enter && all.Length > 0 ? all[0].Is : null;
        for (var i = 0; i < Math.Min(Rows, all.Length); i++)
        {
            var (language, others) = all[i];
            if (Row("language " + language.Id, language.Name, others, i == 0, inner))
                take = language;
        }
        if (all.Length > Rows)
            Line($"{all.Length - Rows} more. Keep typing.", inner);
        focus |= enter; // Enter would leave the field
        if (take == null)
            return;
        mine.Speak(take);
        (searchText, focus) = ("", true);
    }

    /// <summary>Something that a search has found. First: that is what Enter takes. True when it was clicked.</summary>
    private static bool Row(string id, string name, string others, bool first, float inner)
    {
        var (at, size) = (ImGui.GetCursorScreenPos(), new Vector2(inner, Theme.Tall(39, 1)));
        var hit = Theme.Hit(id, size);
        if (first || ImGui.IsItemHovered())
            ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Theme.U32(Theme.Up2), Theme.Px(6));
        var room = inner - 2 * Theme.Px(10);
        if (
            Theme.PutCut(at + new Vector2(Theme.Px(10), (size.Y - Theme.High(Size.Normal)) / 2), room, name, Theme.Text)
        )
            Theme.Tip(name);
        room -= Theme.Wide(name) + Theme.Px(12);
        if (others == "" || room < Theme.Px(30))
            return hit;
        others = Theme.Cut(others, room, Size.Small);
        Theme.Put(
            at
                + new Vector2(
                    inner - Theme.Px(10) - Theme.Wide(others, Size.Small),
                    (size.Y - Theme.High(Size.Small)) / 2
                ),
            others,
            Theme.Dim,
            Size.Small
        );
        return hit;
    }

    private static void Line(string text, float inner)
    {
        Theme.Gap(7);
        ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(Theme.Px(10), 0));
        Theme.Words(text, Theme.Dim, Size.Small, inner - 2 * Theme.Px(10));
        Theme.Gap(7);
    }

    /// <summary>
    /// Of the names that others give a language, the ones that the font can show. Scripts whose letters join or run
    /// from right to left, as Arabic, Hindi or Thai, are left out: they would come out wrong even with every letter
    /// there.
    /// </summary>
    private static unsafe string Drawn(string names)
    {
        using var _ = Theme.Use(Size.Small, names);
        var (font, drawn) = (ImGui.GetFont(), new List<string>());
        foreach (var name in names.Split(' '))
        {
            var all = true;
            foreach (var c in name)
                all &=
                    c is not (>= '\u0590' and <= '\u109F' or >= '\u1780' and <= '\u18AF')
                    && !char.IsSurrogate(c)
                    && font.FindGlyphNoFallback(c) != null;
            if (all)
                drawn.Add(name);
        }
        return string.Join(' ', drawn);
    }

    // ---- the interests ----

    private void Liked(Profile shown, float inner)
    {
        PersonCard.Section(inner, "Interests");
        var picked = shown.Interests;
        if (picked.Count == 0)
            Theme.Words("None picked yet.", Theme.Dim, Size.Small, inner);
        else if (Chips([.. picked.Select(x => ("likes " + x, x))], inner, take: true) is >= 0 and var gone)
            mine.Unlike(picked[gone]);
        if (picked.Count < Interests.Most)
            SearchInterests(picked, own: shown.TextsOff == "", inner);
        else
            (likeText, likeFocus) = ("", false);
        HowMany(picked.Count, Interests.Most, inner);
    }

    /// <summary>
    /// The field is only typed in again after somebody has typed. Otherwise that takes a click, because it takes the
    /// keyboard from the game, and the talk key with it.
    /// </summary>
    private void SearchInterests(IReadOnlyList<string> picked, bool own, float inner)
    {
        Theme.Gap(10);
        if (likeFocus)
            ImGui.SetKeyboardFocusHere();
        likeFocus = false;
        var before = likeText;
        var enter = Theme.Input(
            "interest-find",
            own ? "Search or make your own" : "Search interests",
            ref likeText,
            40,
            inner,
            ImGuiInputTextFlags.EnterReturnsTrue
        );
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            (likeText, cleared) = ("", cleared || before != "");
        var typed = likeText.Trim() != "";
        var (found, says, wrong) = Interests.Suggest(likeText, picked, own);
        string? take = enter && typed && found.Count > 0 ? found[0].Tag : null;
        Theme.Gap(typed ? 4 : 8);
        if (typed)
            for (var i = 0; i < found.Count; i++)
            {
                if (Row("interest " + found[i].Tag, found[i].Tag, found[i].Own ? "Your own" : "", i == 0, inner))
                    take = found[i].Tag;
            }
        else
        {
            var chips = new Chips(Theme.High(Size.Small) + Theme.Px(8), 7);
            foreach (var (interest, _) in found)
                if (chips.Button("interest " + interest, interest, picked: false))
                    take = interest;
            chips.End();
        }
        if (says != "")
        {
            ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(Theme.Px(10), Theme.Px(3)));
            Theme.Words(says, wrong ? Theme.Off : Theme.Dim, Size.Small, inner - 2 * Theme.Px(10));
        }
        likeFocus |= enter; // Enter would leave the field
        if (take == null)
            return;
        mine.Like(take);
        (likeText, likeFocus) = ("", typed);
    }

    internal static int Chips(IReadOnlyList<Language> all, float inner, bool take = false) =>
        Chips([.. all.Select(l => ("speaks " + l.Id, l.Name))], inner, take);

    /// <summary>
    /// Languages or interests beside each other, as many as fit into a line. Take: they can be clicked away, and it
    /// gives which one was. Otherwise -1.
    /// </summary>
    internal static int Chips(IReadOnlyList<(string Id, string Name)> all, float inner, bool take = false)
    {
        var (start, draw, high) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), Theme.Tall(30, 0, 1));
        var (at, gap, more) = (Vector2.Zero, Theme.Px(7), 2 * Theme.Px(13) + (take ? Theme.Px(6 + 14) : 0));
        var gone = -1;
        for (var i = 0; i < all.Count; i++)
        {
            var (id, name) = all[i];
            var wide = MathF.Min(inner, Theme.Wide(name, Size.Small, bold: take) + more);
            if (at.X > 0 && at.X + wide > inner)
                at = new(0, at.Y + high + gap);
            var corner = start + at;
            var back = Theme.Up2;
            if (take)
            {
                ImGui.SetCursorScreenPos(corner);
                if (Theme.Hit(id, new(wide, high)))
                    gone = i;
                Theme.Tip("Remove " + name);
                back = ImGui.IsItemHovered() ? Theme.GoldHover : Theme.Gold;
            }
            draw.AddRectFilled(corner, corner + new Vector2(wide, high), Theme.U32(back), high / 2);
            Theme.PutCut(
                corner + new Vector2(Theme.Px(13), (high - Theme.High(Size.Small)) / 2),
                wide - more,
                name,
                take ? Theme.OnGold : Theme.Text,
                Size.Small,
                bold: take
            );
            if (take)
                Icons.Draw(
                    draw,
                    Icon.X,
                    corner + new Vector2(wide - Theme.Px(13 + 14), (high - Theme.Px(14)) / 2),
                    Theme.Px(14),
                    Theme.OnGold
                );
            at.X += wide + gap;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new(inner, at.Y + high));
        return gone;
    }
}
