// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The window: title bar, menu, one page and the voice bar. Or only the small bar, or the first visit. Draws with
/// nothing but ImGui, so that it also runs outside of the game.
/// </summary>
internal sealed class MainWindow
{
    public const string Id = "LPChat###LPChat";
    public const string BarId = "LPChat###LPChat-bar";

    /// <summary>
    /// Whoever closes it is asked first about what they have changed and not saved. While the game hides the windows
    /// this stays as it is.
    /// </summary>
    public bool Open
    {
        get;
        set
        {
            if (!value && field && shared.Unsaved.Stays("close", () => Open = false))
                return;
            field = value;
        }
    }

    private readonly Shared shared;
    private readonly VoiceSettings settings;
    private readonly VoiceController voice;
    private readonly Dock dock;
    private readonly Setup setup;
    private readonly PeoplePages people;
    private readonly CommunityPage venues;
    private readonly CommunityPage groups;
    private readonly CallsPage calls;
    private readonly SettingsPage options;
    private readonly Notices notices;
    private readonly Trail trail;
    private readonly RejoinBox rejoin;
    private bool scrollUp; // the page goes back to its top, because there is something new
    private (Page, string, string?) lastShown;

    public MainWindow(Shared shared, Ringer ringer, Action<Action<string>> chooseFile)
    {
        (this.shared, settings, voice) = (shared, shared.Settings, shared.Voice);
        dock = new(shared)
        {
            VenueOnScreen = status => shared.Page == Page.Venues ? venues!.Shown(status) : null,
            Close = () => Open = false,
        };
        setup = new(shared);
        people = new(shared);
        venues = new(shared, CommunityKind.Venue);
        groups = new(shared, CommunityKind.Group);
        calls = new(shared);
        shared.Left += calls.Find;
        options = new(shared, ringer, chooseFile, () => setup.Start());
        shared.EnterCode = () => setup.Start(code: true);
        notices = new(shared);
        trail = new(shared, () => CommunityPageOnScreen);
        rejoin = new(shared, () => CommunityPageOnScreen);
        shared.Offline.Went += End;
        shared.Offline.Came += () => Open = true;
        shared.ShowWindow = () =>
        {
            Open = true;
            if (settings.SmallBar)
                shared.Set(() => settings.SmallBar = false);
        };
    }

    private CommunityPage? CommunityPageOnScreen =>
        shared.Page switch
        {
            Page.Venues => venues,
            Page.Groups => groups,
            _ => null,
        };

    /// <summary>
    /// A click on the icon in the game's top bar. The small window comes and goes with it, and the big one becomes the
    /// small one. While we are offline it is the way back.
    /// </summary>
    public void TopClick()
    {
        if (shared.Offline.Is)
            shared.Offline.Back();
        else if (Open && (Small || FirstVisit))
            Open = false;
        else
        {
            Open = true;
            if (!settings.SmallBar)
                Shrink(); // before consent the setup shows all the same
        }
    }

    private void Shrink()
    {
        if (!shared.Unsaved.Stays("shrink", Shrink))
            shared.Set(() => settings.SmallBar = true);
    }

    /// <summary>The picture in the title bar. In the game Dalamud loads it.</summary>
    public Func<ImTextureID>? Logo { get; set; }

    /// <summary>The place whose on-screen button is held to talk, if any.</summary>
    public Slot? Holding => dock.Holding;
    public bool HoldingMegaphone => dock.HoldingMegaphone;
    public bool MouseStillDown => dock.MouseStillDown;
    public KeySlot? CapturingKey => options.Keys.Capturing ?? setup.Keys.Capturing;
    private bool takesEscape;
    private long drawnAt;

    /// <summary>
    /// Escape closes something here, so the game's menu must not open. Only counts while this is drawn: in a cutscene
    /// it isn't, and there Escape belongs to the game.
    /// </summary>
    public bool TakesEscape => takesEscape && Environment.TickCount64 - drawnAt < 250;

    /// <summary>The same for an arrow while Alt is down: it goes back or forward here.</summary>
    public bool TakesArrows => Open && trail.TakesArrows;

    /// <summary>The same for the arrows up and down while they move a line of a list.</summary>
    public bool MovesLines =>
        Open && CommunityPageOnScreen is { } communities && (communities.MovesLines || communities.MovesPeople);

    public bool FirstVisit => !settings.HasConsent || !settings.AskedAutoJoin || setup.Again;
    private bool Small => settings.SmallBar && !FirstVisit;

    /// <summary>The size of the small bar, or 1 if it isn't there. The letters are loaded in this size.</summary>
    public float Zoom =>
        Open && Small
            ? Math.Clamp(settings.SmallBarSize, VoiceSettings.SmallestBar, VoiceSettings.BiggestBar) / 100f
            : 1;

    /// <summary>The window or the small bar is there and says who calls. Otherwise a box of its own does.</summary>
    public bool ShowsCalls => Open && !FirstVisit;

    /// <summary>The whole window is there, and not only the small bar.</summary>
    public bool ShowsPages => Open && !Small;

    public void Draw(VoiceStatus status)
    {
        Theme.Wear(settings);
        (takesEscape, drawnAt) = (false, Environment.TickCount64);
        shared.Update(status);
        shared.Unsaved.Update();
        shared.Textures.Begin();
        shared.Flyers.Begin();
        shared.Card.Begin();
        dock.Begin();
        var visit = FirstVisit;
        voice.SetLineOpen(
            Open
                && (
                    visit
                        ? setup.NeedsServer
                        : !Small
                            && (
                                shared.Card.Open
                                || shared.Page is Page.Calls or Page.Venues or Page.Groups
                                || options.NeedsServer
                            )
                )
        );
        if (!Open || !visit)
            setup.Hidden();
        if (!Open || Small)
        {
            options.Keys.Stop();
            options.Hidden();
        }
        if (!Open)
            return;
        Theme.Push(Zoom);
        if (Small)
            DrawSmall(status);
        else
            DrawWindow(status, visit);
        Theme.Pop();
    }

    /// <summary>
    /// We have gone offline. A test of the microphone, a key that is being chosen and a setup that was begun once more
    /// end with the window.
    /// </summary>
    private void End()
    {
        shared.Unsaved.Drop();
        Open = false;
        setup.Hidden();
        options.Hidden();
    }

    private Vector2? barAt;

    private void DrawSmall(VoiceStatus status)
    {
        var (screen, size) = (ImGui.GetMainViewport(), new Vector2(dock.SmallWide(status), Dock.SmallHigh));
        ImGui.SetNextWindowPos(
            screen.Pos + screen.Size * new Vector2(0.5f, 0.12f),
            ImGuiCond.FirstUseEver,
            new(0.5f, 0)
        );
        if (dock.Foot is { } foot)
            ImGui.SetNextWindowPos((barAt = foot - new Vector2(0, size.Y)).Value);
        // on another monitor it stays where it was put
        if (barAt is { } was && Vector2.Clamp(was, screen.Pos, screen.Pos + screen.Size) == was)
        {
            var fits = Vector2.Max(screen.Pos, Vector2.Min(was, screen.Pos + screen.Size - size));
            // after growing it still has to be on the screen
            if (fits != was)
                ImGui.SetNextWindowPos(fits);
        }
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Dock.SmallHigh / 2);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Glass(Theme.Nav));
        if (
            ImGui.Begin(
                BarId,
                ImGuiWindowFlags.NoDecoration
                    | ImGuiWindowFlags.NoMove
                    | ImGuiWindowFlags.NoFocusOnAppearing
                    | ImGuiWindowFlags.NoNav
            )
        )
        {
            Theme.Width = 860;
            barAt = ImGui.GetWindowPos();
            if (dock.DrawSmall(status))
                shared.Set(() => settings.SmallBar = false);
        }
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
    }

    // This window was clicked last, not another one and not the game.
    private bool selected;

    private void DrawWindow(VoiceStatus status, bool visit)
    {
        var capturing = CapturingKey != null; // the Escape that ends it in this picture is for nothing else
        ImGui.SetNextWindowSize(new(Theme.Px(860), Theme.Px(660)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new(Theme.Px(320), Theme.Px(420)), new(Theme.Px(1200), Theme.Px(1600)));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero); // see DrawGrounds
        if (
            ImGui.Begin(
                Id,
                ImGuiWindowFlags.NoTitleBar
                    | ImGuiWindowFlags.NoCollapse
                    | ImGuiWindowFlags.NoScrollbar
                    | ImGuiWindowFlags.NoScrollWithMouse
                    | ImGuiWindowFlags.NoMove
                    | (Theme.OnScrollbar ? ImGuiWindowFlags.NoResize : 0)
            )
        )
        {
            Theme.Width = ImGui.GetWindowWidth() / Theme.U;
            var (at, size) = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
            var bar = Theme.Px(42);
            // a menu that was opened from here is a window of its own, but doesn't end it
            selected = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || (selected && shared.Menu.Shown);
            var (menu, bottom) = visit ? (0, 0) : (Theme.Px(Theme.Narrow ? 58 : 178), dock.High(status));
            DrawGrounds(at, size, bar, menu, bottom);
            DrawTitle(status, at, size.X, visit);
            if (visit)
            {
                DrawVisit(status, at + new Vector2(0, bar), size - new Vector2(0, bar));
                // a key that is in use already, for example
                notices.Toast(status, at + new Vector2(0, size.Y), size.X, problems: true);
            }
            else
            {
                var (from, room) = (at + new Vector2(0, bar), new Vector2(size.X, size.Y - bar - bottom));
                DrawMenu(status, from, new(menu, room.Y));
                DrawPage(status, from + new Vector2(menu, 0), room - new Vector2(menu, 0));
                if (shared.Card.Open)
                {
                    shared.Flyers.Shut();
                    DrawCard(status, from, room);
                }
                else
                    shared.Flyers.DrawOpen(status, from, room);
                dock.Draw(status, new(at.X, at.Y + size.Y - bottom), new(size.X, bottom));
                notices.Toast(status, from + new Vector2(menu, room.Y), room.X - menu);
                trail.Note();
                trail.Look(CapturingKey != null);
            }
            // Escape closes what is on top, and only while the player is in this window.
            if (dock.VolumesOpen || ColorField.TakesEscape || Theme.TicksOpen)
                takesEscape = true;
            else if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            {
                var closes =
                    !visit
                    && (
                        shared.Card.Open || shared.Flyers.Shown || CommunityPageOnScreen is { Asks: true } || calls.Asks
                    );
                capturing |= CapturingKey != null;
                takesEscape = closes || capturing;
                if (closes && !capturing && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                {
                    if (shared.Card.Open)
                        shared.Card.Escape();
                    else if (shared.Flyers.Shown)
                        shared.Flyers.Shut();
                    else if (CommunityPageOnScreen is { Asks: true } communities)
                        communities.Escape();
                    else
                        calls.Escape();
                }
            }
        }
        ImGui.End();
        ImGui.PopStyleColor();
    }

    /// <summary>
    /// What all the rest lies on, and the lines between. Each place gets one ground, see <see cref="Theme.Glass"/>.
    /// Menu, bottom: how much of the window they take, 0 at the first visit, which has neither.
    /// </summary>
    private void DrawGrounds(Vector2 at, Vector2 size, float bar, float menu, float bottom)
    {
        var (draw, round) = (ImGui.GetWindowDrawList(), Theme.Px(8));
        var (page, end, line) = (
            at + new Vector2(menu, bar),
            at + size - new Vector2(0, bottom),
            Theme.U32(Theme.Line)
        );
        var (win, nav) = (Theme.U32(Theme.Glass(Theme.Win)), Theme.U32(Theme.Glass(Theme.Nav)));
        draw.AddRectFilled(
            at,
            new(end.X, page.Y),
            Theme.U32(Theme.TitleGlass(selected).Painted),
            round,
            ImDrawFlags.RoundCornersTop
        );
        if (bottom == 0)
            draw.AddRectFilled(page, end, win, round, ImDrawFlags.RoundCornersBottom);
        else
        {
            draw.AddRectFilled(new(at.X, page.Y), new(page.X, end.Y), nav);
            draw.AddRectFilled(page, end, win);
            draw.AddRectFilled(new(at.X, end.Y), at + size, nav, round, ImDrawFlags.RoundCornersBottom);
            draw.AddLine(page, new(page.X, end.Y), line);
            Theme.Rule(new(at.X, end.Y), size.X);
        }
        Theme.Rule(new(at.X, page.Y), size.X);
    }

    // ---- title bar ----

    private bool standingOpen; // the menu below the status, when the mouse was last pressed on that

    private static readonly string testBuild = $"Version {Texts.Version}. A test build, not for other people.";

    private void DrawTitle(VoiceStatus status, Vector2 at, float width, bool visit)
    {
        var (draw, high) = (ImGui.GetWindowDrawList(), Theme.Px(42));
        using var _ = Theme.OnTitle(selected);
        void Go(float x, float h) => ImGui.SetCursorScreenPos(new(x, at.Y + (high - h) / 2));

        // From the right, so that closing and shrinking never move and nothing covers them.
        var (left, titleWide) = (at.X + Theme.Px(12 + 26 + 9), Theme.Wide("LPChat", Size.Logo));
        var right = at.X + width - Theme.Px(8) - Theme.Px(32);
        Go(right, Theme.Px(32));
        if (Theme.Ico("close", Icon.X, Theme.Dim, "Close. Voice keeps running.", 32, 32, 20))
            Open = false;
        Unsaved.Way();
        if (!visit)
        {
            right -= Theme.Px(32);
            Go(right, Theme.Px(32));
            if (Theme.Ico("shrink", Icon.Min, Theme.Dim, "Shrink to a small bar", 32, 32, 20))
                Shrink();
            Unsaved.Way();
            var (name, color) = shared.Standing(status);
            var wordWide = Theme.Px(8) + Theme.Wide(name, Size.Small);
            // the dot always fits, the word only beside our own name
            var showWord = Theme.Width > 384 && right - Theme.Px(11 + 20 + 6 + 32 + 4) - wordWide >= left + titleWide;
            var pill = new Vector2(
                Theme.Px(11 + 20) + (showWord ? wordWide : 0),
                MathF.Max(Theme.Px(28), Theme.High(Size.Small))
            );
            right -= pill.X + Theme.Px(6);
            Go(right, pill.Y);
            var clicked = Theme.Hit("status", pill);
            var corner = ImGui.GetItemRectMin();
            if (ImGui.IsItemActivated())
                standingOpen = shared.Menu.Shown; // this very press closes it, and it doesn't open again
            if (clicked && !standingOpen)
                shared.Menu.Open(corner + new Vector2(0, pill.Y + Theme.Px(4)), shared.Menus.Standing);
            Theme.Tip(
                shared.Lost ? "Not connected. Trying again."
                : settings.DoNotDisturb ? "Calls are silent. Click to change your status."
                : "Click to change your status."
            );
            if (ImGui.IsItemHovered())
                draw.AddRectFilled(corner, corner + pill, Theme.U32(Theme.Up2), pill.Y / 2);
            Theme.Status(corner + new Vector2(Theme.Px(15.5f), pill.Y / 2), Theme.Px(5.5f), color);
            if (showWord)
                Theme.Put(
                    corner + new Vector2(Theme.Px(10 + 11 + 8), (pill.Y - Theme.High(Size.Small)) / 2),
                    name,
                    Theme.Text,
                    Size.Small
                );
            if (voice.CharacterName is { } me)
            {
                right -= Theme.Px(32 + 4);
                Go(right, Theme.Px(32));
                if (Theme.Hit("me", new(Theme.Px(32))))
                    shared.Card.Show(me);
                Theme.Tip("Your profile");
                var middle = ImGui.GetItemRectMin() + new Vector2(Theme.Px(16));
                if (ImGui.IsItemHovered())
                    Theme.Disc(middle, Theme.Px(16), Theme.Gold);
                Face.Draw(shared, middle, 28, me, voice.Profiles.Own.Look);
            }
        }

        var x = at.X + Theme.Px(12);
        if (Logo?.Invoke() is { } logo && !logo.IsNull)
        {
            var corner = new Vector2(x, at.Y + (high - Theme.Px(26)) / 2);
            draw.AddImageRounded(
                logo,
                corner,
                corner + new Vector2(Theme.Px(26)),
                Vector2.Zero,
                Vector2.One,
                uint.MaxValue,
                Theme.Px(13)
            );
        }
        x = left;
        var gap = Theme.Px(Theme.Width > 404 ? 9 : 4);
        if (x + titleWide <= right) // the whole name, or only the logo
        {
            Theme.Put(new(x, at.Y + (high - Theme.High(Size.Logo)) / 2), "LPChat", Theme.Gold, Size.Logo);
            x += titleWide + gap;
        }
        if (Release.IsTest && Theme.Wide("TEST", Size.Small) is var wide && x + wide + Theme.Px(10) <= right)
        {
            var corner = new Vector2(x, at.Y + (high - Theme.High(Size.Small)) / 2);
            draw.AddRectFilled(
                corner,
                corner + new Vector2(wide + Theme.Px(10), Theme.High(Size.Small)),
                Theme.U32(Theme.Up2),
                Theme.Px(4)
            );
            Theme.Put(corner + new Vector2(Theme.Px(5), 0), "TEST", Theme.Dim, Size.Small);
            Theme.TipHere(corner, new(wide + Theme.Px(10), Theme.High(Size.Small)), testBuild);
            x += wide + Theme.Px(10 + 4);
        }
        var second = Theme.Px(32 - 4) + gap; // the two pictures stand a little closer than the rest
        if (!visit && x + second + Theme.Px(32) < right)
        {
            Go(x, Theme.Px(32));
            if (Theme.Hit("kofi", new(Theme.Px(32))))
            {
                shared.Card.Close();
                shared.Flyers.Shut();
                shared.Go(Page.Settings, SupportPage.Section);
            }
            Unsaved.Way();
            Theme.Tip("Support LPChat");
            Icons.Draw(
                draw,
                Icon.Kofi,
                ImGui.GetItemRectMin() + new Vector2(Theme.Px(6)),
                Theme.Px(20),
                ImGui.IsItemHovered() ? Theme.KofiHover : Theme.Dim with { W = 0.75f }
            );
            Drag(at, new(x - at.X, high), "drag-left");
            x += second;
            Go(x, Theme.Px(32));
            if (Theme.Hit("discord", new(Theme.Px(32))))
                shared.Browse(Shared.Discord);
            Theme.Tip("LPChat on Discord: news, alerts and help");
            Icons.Draw(
                draw,
                Icon.Discord,
                ImGui.GetItemRectMin() + new Vector2(Theme.Px(6)),
                Theme.Px(20),
                ImGui.IsItemHovered() ? Theme.Discord : Vector4.Lerp(Theme.TitleGlass(selected).Solid, Theme.Dim, 0.75f)
            );
            x += Theme.Px(32);
            Drag(new(x, at.Y), new(right - x, high), "drag");
        }
        else
            Drag(at, new(right - at.X, high), "drag");
    }

    /// <summary>
    /// The window is moved by its title bar only, or dragging a slider beside its knob would move it.
    /// </summary>
    private static void Drag(Vector2 at, Vector2 size, string id)
    {
        if (size.X < 1)
            return;
        ImGui.SetCursorScreenPos(at);
        ImGui.InvisibleButton(id, size);
        if (ImGui.IsItemActive())
            ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
    }

    // ---- menu ----

    private static readonly (Page Page, string Name, Icon Icon)[] pages =
    [
        (Page.Nearby, "Nearby", Icon.Near),
        (Page.Party, "Party", Icon.Party),
        (Page.Venues, "Venues", Icon.Venue),
        (Page.Groups, "Groups", Icon.Group),
        (Page.Calls, "Calls", Icon.Phone),
    ];

    private static readonly string[] pageIds = [.. Enum.GetNames<Page>().Select(p => "page-" + p)];

    private void DrawMenu(VoiceStatus status, Vector2 at, Vector2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        var high = MathF.Min(
            Theme.High(Size.Normal) + Theme.Px(20),
            MathF.Floor((size.Y - Theme.Px(20 + 3 * pages.Length)) / (pages.Length + 1))
        ); // in the lowest window they stand closer together

        void Item(float y, Page page, string name, Icon icon, string mark, string why, bool live = false)
        {
            var (corner, box) = (new Vector2(at.X + Theme.Px(8), y), new Vector2(size.X - Theme.Px(16), high));
            ImGui.SetCursorScreenPos(corner);
            if (Theme.Hit(pageIds[(int)page], box))
                shared.Go(page);
            if (page != shared.Page)
                Unsaved.Way();
            if (ImGui.IsItemHovered())
                Theme.Tip(
                    !Theme.Narrow ? why
                    : why == "" ? name
                    : $"{name}\n{why}"
                );
            var on = shared.Page == page;
            var raised = on || ImGui.IsItemHovered();
            if (raised)
                draw.AddRectFilled(corner, corner + box, Theme.U32(on ? Theme.Chosen : Theme.Up), Theme.Px(6));
            var ink = on ? Theme.Text : Theme.Dim;
            var picture = new Vector2(
                Theme.Narrow ? corner.X + (box.X - Theme.Px(20)) / 2 : corner.X + Theme.Px(11),
                corner.Y + (high - Theme.Px(20)) / 2
            );
            Icons.Draw(draw, icon, picture, Theme.Px(20), on ? Theme.Gold : ink);
            if (!Theme.Narrow)
                Theme.Put(
                    new(corner.X + Theme.Px(11 + 20 + 11), corner.Y + (high - Theme.High(Size.Normal)) / 2),
                    name,
                    ink
                );
            var end = new Vector2(corner.X + box.X, corner.Y);
            if (mark != "")
                Theme.Number(
                    Theme.Narrow
                        ? end + new Vector2(Theme.Px(-7), Theme.Px(9))
                        : end + new Vector2(-Theme.Px(9) - Theme.NumberSize(mark).X / 2, high / 2),
                    mark,
                    !Theme.Narrow ? null
                        : raised ? (corner, corner + box, Theme.Nav)
                        : (picture, picture + new Vector2(Theme.Px(20)), Theme.Nav)
                );
            else if (live)
                Theme.Disc(
                    Theme.Narrow
                        ? end + new Vector2(Theme.Px(-8), Theme.Px(9))
                        : end + new Vector2(Theme.Px(-14), high / 2),
                    Theme.Px(4),
                    Theme.Live
                );
        }

        var y = at.Y + Theme.Px(10);
        var news = shared.Waits;
        bool Alarm(Page of) => status.Communities.Alarms.Any(a => Shared.PageOf(a.Kind) == of);

        (string, string) Number(int n, Page of) =>
            (Theme.UpTo9(n), string.Join("\n", shared.News().Where(x => x.On == of).Select(x => x.Text)));

        foreach (var (page, name, icon) in pages)
        {
            var (mark, why) = page switch
            {
                Page.Calls when shared.Incoming is { } ring => ("!", $"{Who.Name(ring.Name)} is calling you"),
                Page.Calls when news.Calls > 0 => Number(news.Calls, page),
                Page.Venues or Page.Groups when Alarm(page) => (
                    "!",
                    $"Something happened in your {(page == Page.Groups ? "group" : "venue")}"
                ),
                Page.Venues
                or Page.Groups
                    when status.Communities.List.Any(v => v.Announced.Count > 0 && Shared.PageOf(v) == page) => (
                    "!",
                    $"A role in your {(page == Page.Groups ? "group" : "venue")} has changed"
                ),
                Page.Venues when news.Venues > 0 => Number(news.Venues, page),
                Page.Groups when news.Groups > 0 => Number(news.Groups, page),
                _ => ("", ""),
            };
            // Where our voice is. It can be in all of them at once.
            var live = page switch
            {
                Page.Nearby => status.Nearby.State == VoiceState.Connected && status.Pause == NearbyPause.None,
                Page.Party => status.Party.State == VoiceState.Connected,
                Page.Venues or Page.Groups => status.Channel
                    is { State: VoiceState.Connected, Where: Destination.Channel there }
                    && Shared.PageOf(there.Kind) == page,
                Page.Calls => status.Calls.Current is { Phase: not CallPhase.Ringing },
                _ => false,
            };
            Item(
                y,
                page,
                name,
                icon,
                mark,
                why != "" ? why
                    : live ? "You are in voice here"
                    : "",
                live
            );
            y += high + Theme.Px(3);
        }
        Item(at.Y + size.Y - high - Theme.Px(10), Page.Settings, "Settings", Icon.Cog, "", "");
    }

    // ---- the page ----

    private void DrawPage(VoiceStatus status, Vector2 at, Vector2 size)
    {
        var (side, up) = (Theme.Px(Theme.Narrow ? 12 : 20), Theme.Px(Theme.Narrow ? 12 : 18));
        // Not on the page with the contacts, where the caller's own line has the buttons.
        if (
            shared.Incoming is { } ring
            && !shared.Quietly
            && !shared.Card.Open
            && !shared.Flyers.Shown
            && !(shared.Page == Page.Calls && calls.Shows(ring))
        )
        {
            IncomingLine.Draw(shared, "page", at + new Vector2(side, up), size.X - 2 * side, Theme.Win);
            at.Y += IncomingLine.High + up;
            size.Y -= IncomingLine.High + up;
        }
        // what is over the page covers these as well
        var invites =
            shared.Card.Open || shared.Flyers.Shown || CommunityPageOnScreen is { ShowsInvite: true }
                ? []
                : shared.Invites.On(status, shared.Page);
        // the first one stays in view while the page scrolls, unless it takes too much of it
        if (invites is [var first, ..] && InviteBox.High(first, size.X - 2 * side) is var high && high <= size.Y / 2)
        {
            shared.Invites.Draw(first, at + new Vector2(side, up), size.X - 2 * side);
            invites = [.. invites.Skip(1)];
            at.Y += high + up;
            size.Y -= high + up;
        }
        ImGui.SetCursorScreenPos(at);
        var visible = Theme.BeginScroll(
            "page",
            size,
            new(side, up),
            shared.Card.Open || shared.Flyers.Shown ? ImGuiWindowFlags.NoInputs : 0
        );
        if (visible)
        {
            CommunityPageOnScreen?.Follow(status);
            if (notices.News(status))
                scrollUp = true;
            if (scrollUp || lastShown != (shared.Page, shared.Section, shared.Venue))
                ImGui.SetScrollY(0);
            (scrollUp, lastShown) = (false, (shared.Page, shared.Section, shared.Venue));
            foreach (var invite in invites)
            {
                shared.Invites.Draw(invite, ImGui.GetCursorScreenPos(), Theme.Room);
                Theme.Gap(14);
            }
            rejoin.Draw(status);
            if (shared.Page == Page.Settings)
                options.Above();
            notices.Draw(status);
            switch (shared.Page)
            {
                case Page.Nearby:
                    people.DrawNearby(status);
                    break;
                case Page.Party:
                    people.DrawParty(status);
                    break;
                case Page.Venues or Page.Groups:
                    CommunityPageOnScreen!.Draw(status);
                    break;
                case Page.Calls:
                    calls.Draw(status);
                    break;
                case Page.Settings:
                    options.Draw(status);
                    break;
            }
            Theme.Gap(4); // in addition to the padding
        }
        Theme.EndScroll();
        if (shared.Page != Page.Settings || shared.Card.Open)
            options.Hidden();
    }

    /// <summary>Over the page and the menu, never over the title bar or the voice bar.</summary>
    private void DrawCard(VoiceStatus status, Vector2 at, Vector2 size)
    {
        ImGui.SetCursorScreenPos(at);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Behind);
        var visible = Theme.BeginScroll("card", size, new(Theme.Px(14)));
        ImGui.PopStyleColor();
        if (visible)
            shared.Card.Draw(status);
        Theme.EndScroll();
    }

    private void DrawVisit(VoiceStatus status, Vector2 at, Vector2 size)
    {
        ImGui.SetCursorScreenPos(at);
        var pad = Theme.Tight ? new Vector2(Theme.Px(14), Theme.Px(16)) : new(Theme.Px(24));
        var wide = MathF.Min(size.X, Theme.Px(560));
        var visible = Theme.BeginScroll("setup", size, new(pad.X + (size.X - wide) / 2, pad.Y));
        if (visible)
        {
            switch (setup.Draw(status))
            {
                case Setup.End.Closed:
                    Open = false;
                    break;
                case Setup.End.Back:
                    shared.Go(Page.Settings);
                    break;
                case Setup.End.Finished:
                    shared.Go(Page.Nearby);
                    break;
            }
        }
        Theme.EndScroll();
    }
}
