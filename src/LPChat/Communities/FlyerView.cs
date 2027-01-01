// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The flyer of a venue: the word in the row of tags, the picture beside it while the mouse is on it, large over the
/// page after a click, and what the owner and staff change about it. It is only loaded once somebody looks at it, and
/// never with "Show venue flyers" off.
/// </summary>
internal sealed class FlyerView
{
    private const string Label = "Flyer";
    private const string Loading = "Loading...";

    // nothing was sent: the texts saved with it were refused, or the player has cancelled
    private const string NotSent = "not-sent";
    internal const int DoubleClickMs = 300;

    private readonly Shared shared;
    private readonly VoiceSettings settings;
    private readonly VoiceController voice;
    private string? openId; // the venue whose flyer is large over the page
    private long openedAt;
    private bool turnedOff; // flyers are turned off, and the loaded ones are forgotten

    public FlyerView(Shared shared)
    {
        (this.shared, settings, voice) = (shared, shared.Settings, shared.Voice);
        shared.Left += Shut;
    }

    public bool Shown => openId != null;

    /// <summary>Closes the large one.</summary>
    public void Shut() => openId = null;

    /// <summary>
    /// The box to change it was closed: what was chosen there is gone, and a flyer that is being sent is stopped.
    /// </summary>
    public void Close()
    {
        session.Cancel();
        Leave();
    }

    /// <summary>
    /// Another venue is on the page. The same, except that a flyer that is being sent still gets there.
    /// </summary>
    public void Leave()
    {
        Shut();
        Reset("");
    }

    /// <summary>Called once per frame, whatever is on screen.</summary>
    public void Begin()
    {
        if (settings.ShowFlyers)
            turnedOff = false;
        else if (!turnedOff)
        {
            turnedOff = true;
            Shut();
            _ = voice.Flyers.Forget();
        }
        if (saving is var (itsSession, _, saved) && saved.IsCompleted)
        {
            saving = null;
            var code = saved.IsCompletedSuccessfully ? saved.Result : "error";
            if (code == NotSent) { } // explained beside the texts, and what was chosen stays for the next try
            else if (itsSession == session && code != null)
                refused = Explain(code);
            else if (itsSession == session)
                Reset(editedId); // everything was sent
            else if (!itsSession.IsCancellationRequested)
                // the box is closed, so it is said here
                shared.Say(code == null ? "Saved." : Explain(code), bad: code != null);
        }
    }

    /// <summary>
    /// The flyer, or the text to show as long as there is none. The core keeps its bytes as long as somebody looks at
    /// it.
    /// </summary>
    private (Texture? Picture, string Says) PictureOf(CommunityView community, ServerPicture flyer)
    {
        if (voice.Flyers.Get(community, flyer) is { } jpeg)
            return shared.Textures.Of(jpeg, flyer.Width, flyer.Height) is var (picture, broken) && broken
                ? (null, Unfit)
                : (picture, Loading);
        return (
            null,
            voice.Flyers.Why(flyer) switch
            {
                "" => Loading,
                "bad-picture" => Unfit,
                var code => Texts.Explain(code),
            }
        );
    }

    private const string Unfit = "This flyer can't be shown.";

    // ---- the word ----

    /// <summary>Whether there is one to look at. Then the row of tags has the word in it.</summary>
    public bool Has(CommunityView community) => settings.ShowFlyers && community.Page.Flyer != null;

    public float WordWide => Theme.Px(4 + 18 + 5 + 4) + Theme.Wide(Label, Size.Small);

    /// <summary>
    /// The word "Flyer", where the next chip goes. The picture stands beside it while the mouse is on it, and a click
    /// keeps it open.
    /// </summary>
    public void Word(CommunityView community, Vector2 at, float height)
    {
        if (community.Page.Flyer is not { } flyer)
            return;
        var size = new Vector2(WordWide, height);
        ImGui.SetCursorScreenPos(at);
        if (Theme.Hit("flyer-word", size))
        {
            (openId, openedAt) = (community.Id, Environment.TickCount64);
            shared.Card.Close();
        }
        var (hovered, draw) = (ImGui.IsItemHovered(), ImGui.GetWindowDrawList());
        var (x, y) = (at.X + Theme.Px(4 + 18 + 5), at.Y + MathF.Round((height - Theme.High(Size.Small)) / 2));
        Icons.Draw(
            draw,
            Icon.Picture,
            new(at.X + Theme.Px(4), at.Y + MathF.Round((height - Theme.Px(18)) / 2)),
            Theme.Px(18),
            Theme.Gold
        );
        Theme.Put(new(x, y), Label, Theme.Gold, Size.Small);
        if (!hovered)
            return;
        y += Theme.High(Size.Small) - Theme.Px(1);
        draw.AddLine(new(x, y), new(at.X + size.X - Theme.Px(4), y), Theme.U32(Theme.Gold));
        if (!Shown && !Theme.Hushed)
            DrawBeside(community, flyer, at, at + size);
    }

    /// <summary>Its own size, or smaller if there is less room. Never cut off.</summary>
    internal static Vector2 Fit(ServerPicture flyer, Vector2 most)
    {
        var size = new Vector2(flyer.Width, flyer.Height) * Theme.U;
        size *= MathF.Min(1, MathF.Min(most.X / size.X, most.Y / size.Y));
        return new(MathF.Max(1, MathF.Floor(size.X)), MathF.Max(1, MathF.Floor(size.Y)));
    }

    /// <summary>
    /// Right of the word if there is room, else left of it, below or above. So it never covers the word under the
    /// mouse, except on a screen that is too small for that.
    /// </summary>
    internal static Vector2 Place(Vector2 size, Vector2 min, Vector2 max, Vector2 from, Vector2 to)
    {
        var gap = Theme.Px(10);
        (from, to) = (from + new Vector2(Theme.Px(6)), to - new Vector2(Theme.Px(6)) - size); // where its corner may be
        static float Keep(float value, float least, float most) => MathF.Max(least, MathF.Min(most, value));
        var (x, y) = (Keep(min.X, from.X, to.X), Keep(min.Y, from.Y, to.Y));
        if (max.X + gap <= to.X)
            return new(max.X + gap, y);
        if (min.X - gap - size.X >= from.X)
            return new(min.X - gap - size.X, y);
        if (max.Y + gap <= to.Y)
            return new(x, max.Y + gap);
        return min.Y - gap - size.Y >= from.Y ? new(x, min.Y - gap - size.Y) : new(MathF.Max(from.X, to.X), y);
    }

    /// <summary>The game's window, or if ours stands outside of it, the monitor it is on.</summary>
    private static (Vector2 From, Vector2 To) Screen(Vector2 at)
    {
        static bool In(Vector2 point, Vector2 from, Vector2 size) => Vector2.Clamp(point, from, from + size) == point;
        var game = ImGui.GetMainViewport();
        if (!In(at, game.Pos, game.Size))
            foreach (var monitor in ImGui.GetPlatformIO().Monitors.AsSpan())
                if (In(at, monitor.MainPos, monitor.MainSize))
                    return (monitor.WorkPos, monitor.WorkPos + monitor.WorkSize);
        return (game.Pos, game.Pos + game.Size);
    }

    /// <summary>The picture in a tooltip, so our window can be as small as it wants, and it takes no clicks.</summary>
    private void DrawBeside(CommunityView community, ServerPicture flyer, Vector2 min, Vector2 max)
    {
        var ((from, to), (picture, says)) = (Screen(min), PictureOf(community, flyer));
        var exact = Fit(flyer, Vector2.Min(new(Theme.Px(320), Theme.Px(440)), to - from - new Vector2(Theme.Px(14))));
        var size = SizeFor(exact, picture, says);
        ImGui.SetNextWindowPos(Place(size + new Vector2(2), min, max, from, to));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Theme.Px(8));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.Px(8));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.Nav);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Line);
        ImGui.BeginTooltip();
        var at = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        Theme.Trace("flyer-beside", false);
        Draw(at, size, exact, picture, says, Theme.Px(7));
        ImGui.EndTooltip();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
    }

    /// <summary>
    /// The size of the picture, or without one at least what the text in its place needs. Margin: the space above and
    /// below that text.
    /// </summary>
    private static Vector2 SizeFor(Vector2 exact, Texture? picture, string says, float margin = 10)
    {
        if (picture != null)
            return exact;
        var width = MathF.Max(exact.X, Theme.Txt(170));
        return new(
            width,
            MathF.Max(exact.Y, Theme.WrappedHigh(says, Size.Small, width - Theme.Px(20)) + 2 * Theme.Px(margin))
        );
    }

    /// <summary>
    /// Draws the picture in the middle of this place, or the text without one. Exact: the size of the picture.
    /// </summary>
    private static void Draw(Vector2 at, Vector2 size, Vector2 exact, Texture? picture, string says, float rounding)
    {
        if (picture != null)
        {
            at = new(at.X + MathF.Floor((size.X - exact.X) / 2), at.Y + MathF.Floor((size.Y - exact.Y) / 2));
            ImGui
                .GetWindowDrawList()
                .AddImageRounded(picture.Id, at, at + exact, Vector2.Zero, Vector2.One, uint.MaxValue, rounding);
            return;
        }
        var width = MathF.Min(size.X - Theme.Px(20), Theme.Wide(says, Size.Small) + 1);
        ImGui.SetCursorScreenPos(
            at
                + new Vector2(
                    (size.X - width) / 2,
                    MathF.Max(0, (size.Y - Theme.WrappedHigh(says, Size.Small, width)) / 2)
                )
        );
        Theme.Words(says, Theme.Dim, Size.Small, width);
        ImGui.SetCursorScreenPos(at + new Vector2(0, size.Y));
    }

    // ---- large, over the page ----

    /// <summary>
    /// Over the page and the menu like the card of a person, never over the title bar or the voice bar.
    /// </summary>
    public void DrawOpen(VoiceStatus status, Vector2 at, Vector2 size)
    {
        if (openId == null)
            return;
        // removed, or we aren't in it any more
        if (status.Communities.Find(openId) is not { Page.Flyer: { } flyer } community || !Has(community))
        {
            Shut();
            return;
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Behind);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(14)));
        var visible = ImGui.BeginChild(
            "flyer",
            size,
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
        );
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (visible)
            DrawLarge(community, flyer);
        ImGui.EndChild();
    }

    private void DrawLarge(CommunityView community, ServerPicture flyer)
    {
        var (corner, room) = (ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail());
        if (shared.Incoming != null && !shared.Quietly)
        {
            var width = MathF.Min(room.X, Theme.Px(360));
            IncomingLine.Draw(
                shared,
                "flyer",
                corner + new Vector2(MathF.Round((room.X - width) / 2), 0),
                width,
                Theme.Card
            );
            corner.Y += IncomingLine.High + Theme.Px(10);
            room.Y -= IncomingLine.High + Theme.Px(10);
        }
        var (picture, says) = PictureOf(community, flyer);
        var (border, button) = (new Vector2(1), Theme.Px(32));
        var exact = Fit(flyer, Vector2.Max(Vector2.One, new(room.X - 2, MathF.Min(Theme.Px(520), room.Y - 2))));
        // room for both buttons even on the smallest one, clear of the text
        var inside = Vector2.Max(
            SizeFor(exact, picture, says, 8 + 32 + 8),
            new(2 * button + Theme.Px(24), button + Theme.Px(16))
        );
        var at =
            corner
            + Vector2.Max(
                Vector2.Zero,
                new(MathF.Round((room.X - inside.X) / 2 - 1), MathF.Round((room.Y - inside.Y) / 2 - 1))
            );
        var (end, draw) = (at + inside + 2 * border, ImGui.GetWindowDrawList());
        draw.AddRectFilled(at, end, Theme.U32(Theme.Nav), Theme.Px(9));
        Draw(at + border, inside, exact, picture, says, Theme.Px(8));
        draw.AddRect(at, end, Theme.U32(Theme.Line), Theme.Px(9));
        if (RoundButton("flyer-close", Icon.X, new(end.X - Theme.Px(8) - button, at.Y + Theme.Px(8))))
            Shut();
        if (!community.Me.Owner && !community.Me.Trusted)
        {
            var sent = shared.VenueReport.Reported(flyer);
            if (
                RoundButton(
                    "flyer-report",
                    Icon.Flag,
                    at + new Vector2(Theme.Px(8)),
                    sent ? "Report sent" : "Report this flyer",
                    !sent
                )
            )
            {
                // the form opens on the page below it
                var place = VenueReport.PlaceOf(ShownPart.Flyer, community.Id);
                if (!shared.VenueReport.In(place))
                    shared.VenueReport.Toggle(place);
                Shut();
            }
        }
        // A click beside it closes it, but not the second one of a double click on the word.
        if (
            ImGui.IsWindowHovered()
            && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && !ImGui.IsAnyItemHovered()
            && !ImGui.IsMouseHoveringRect(at, end)
            && Environment.TickCount64 - openedAt > DoubleClickMs
        )
            Shut();
    }

    /// <summary>A round button that can be seen on any picture.</summary>
    internal static bool RoundButton(string id, Icon icon, Vector2 at, string tip = "", bool enabled = true)
    {
        ImGui.SetCursorScreenPos(at);
        var clicked = Theme.Hit(id, new(Theme.Px(32)), enabled);
        Theme.Tip(tip);
        var (draw, hovered) = (ImGui.GetWindowDrawList(), enabled && ImGui.IsItemHovered());
        draw.AddCircleFilled(
            at + new Vector2(Theme.Px(16)),
            Theme.Px(16),
            Theme.U32(Theme.TipBack with { W = 0.8f }),
            32
        );
        using (Theme.OnDark())
            Icons.Draw(
                draw,
                icon,
                at + new Vector2(Theme.Px(6)),
                Theme.Px(20),
                (hovered ? Theme.Gold : Theme.White) with
                {
                    W = enabled ? 1 : 0.45f,
                }
            );
        return clicked;
    }

    // ---- in the box "About this venue" ----

    private string editedId = ""; // the venue it is open for

    // this opening of the box: what was chosen in an earlier one is ignored
    private CancellationTokenSource session = new();
    private Shrunk? chosen;
    private bool removed;
    private Task<Shrunk>? reading;

    // Picture: a new one is sent, not only the old one removed
    private (CancellationTokenSource Session, bool Picture, Task<string?> Answer)? saving;
    private volatile int percent;
    private string refused = ""; // the reason as text

    private void Reset(string communityId) =>
        (editedId, chosen, removed, reading, refused, session) = (communityId, null, false, null, "", new());

    /// <summary>A picture was chosen or taken away since the box was opened.</summary>
    public bool Changed => reading != null || chosen != null || removed;

    /// <summary>
    /// For the owner and staff: the picture, Choose and Remove. Nothing is sent before <see cref="Save"/>.
    /// </summary>
    public void Edit(CommunityView community)
    {
        if (editedId != community.Id)
            Reset(community.Id);
        if (community.Page.NoFlyer)
        {
            Theme.Hint(Texts.Explain("flyer-stopped"));
            return;
        }
        if (reading is { IsCompleted: true } finished)
            TakeChosen(finished.Result);
        // busy: only one at a time
        var (at, busy, hasPicture) = (
            ImGui.GetCursorScreenPos(),
            saving != null || reading != null,
            chosen != null || (!removed && community.Page.Flyer != null)
        );
        var beside = hasPicture ? Theme.Px(62 + 12) : 0;
        var room = Theme.Room - beside;
        if (hasPicture)
            DrawSmall(at, community);
        ImGui.SetCursorScreenPos(at + new Vector2(beside, 0));
        ImGui.BeginGroup();
        var choose = hasPicture ? "Change" : "Choose a picture";
        if (Theme.Button("flyer-choose", choose, enabled: !busy))
        {
            var itsSession = session;
            shared.ChoosePicture(path =>
            {
                if (itsSession == session)
                    (reading, refused) = (Task.Run(() => Shrink.Read(path)), "");
            });
        }
        if (hasPicture)
        {
            Theme.Beside(Theme.ButtonWide("Remove"));
            if (Theme.Button("flyer-remove", "Remove", Kind.Bad, enabled: !busy))
                (chosen, removed, refused) = (null, community.Page.Flyer != null, "");
        }
        Theme.Gap(6);
        Theme.Words(
            saving is { Picture: true } ? $"Sending the flyer, {percent} %"
                : reading != null ? Loading
                : "PNG or JPG, up to 20 MB. No NSFW (lewd okay, no nudity or sex).",
            Theme.Dim,
            Size.Small,
            room
        );
        if (refused != "" && !busy)
        {
            Theme.Gap(4);
            Theme.Words(refused, Theme.Off, Size.Small, room);
        }
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(new(at.X, MathF.Max(ImGui.GetItemRectMax().Y, at.Y + (hasPicture ? Theme.Px(84) : 0))));
    }

    /// <summary>
    /// A small preview of the chosen picture, or else of the current one. It fills its place, so a wide one is cut at
    /// its sides.
    /// </summary>
    private void DrawSmall(Vector2 at, CommunityView community)
    {
        var (size, draw) = (new Vector2(Theme.Px(62), Theme.Px(84)), ImGui.GetWindowDrawList());
        var (jpeg, width, height) =
            chosen is { } picked ? (picked.Jpeg, picked.Width, picked.Height)
            : community.Page.Flyer is { } flyer ? (voice.Flyers.Get(community, flyer), flyer.Width, flyer.Height)
            : (null, 1, 1);
        if (jpeg == null || shared.Textures.Of(jpeg, width, height).Picture is not { } picture)
        {
            draw.AddRectFilled(at, at + size, Theme.U32(Theme.Nav), Theme.Px(5));
            Icons.Draw(draw, Icon.Picture, at + (size - new Vector2(Theme.Px(20))) / 2, Theme.Px(20), Theme.Dim);
            return;
        }
        var share = size / new Vector2(width, height);
        share /= MathF.Max(share.X, share.Y);
        draw.AddImageRounded(
            picture.Id,
            at,
            at + size,
            (Vector2.One - share) / 2,
            (Vector2.One + share) / 2,
            uint.MaxValue,
            Theme.Px(5)
        );
    }

    /// <summary>Takes over the chosen file once it has been read.</summary>
    private void TakeChosen(Shrunk result)
    {
        reading = null;
        if (result.Error == "")
            (chosen, removed) = (result, false);
        else
            shared.Say(Explain(result.Error), bad: true);
    }

    internal static string Explain(string code) =>
        code switch
        {
            Shrink.NoPicture => "Use a PNG or JPG picture",
            Shrink.TooManyBytes => "That picture is bigger than 20 MB",
            _ => Texts.Explain(code),
        };

    /// <summary>
    /// Sends the chosen picture, or removes the current one, once `texts` gives null: the texts saved with it were
    /// accepted. It waits for that by itself, wherever the player goes meanwhile. Gives the error code, or null when it
    /// worked. What was chosen stays until then, for another try.
    /// </summary>
    public Task<string?> Save(CommunityView community, Task<string?> texts)
    {
        (percent, refused) = (0, "");
        var answer = Send(community, texts, reading, chosen, removed, session.Token);
        saving = (session, reading != null || chosen != null, answer);
        return answer;
    }

    /// <summary>
    /// Leaves the game's thread at its first wait. Of what is drawn it only changes `percent`, which is volatile.
    /// </summary>
    private async Task<string?> Send(
        CommunityView community,
        Task<string?> texts,
        Task<Shrunk>? reading,
        Shrunk? picture,
        bool removed,
        CancellationToken stop
    )
    {
        if (await texts != null || stop.IsCancellationRequested)
            return NotSent;
        if (reading != null)
            picture = await reading;
        if (picture == null)
            return removed ? await voice.Communities.RemoveFlyer(community) : null;
        return picture.Error != ""
            ? picture.Error
            : await voice.Flyers.Send(community, picture.Jpeg, done => percent = done, stop);
    }
}
