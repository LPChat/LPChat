// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace LPChat;

/// <summary>
/// Our icon in the game's server info bar, at the top of the screen. That bar only takes text. So what stands there is
/// a dot in a text as wide as the icon, which the game treats like the others: the player can move it, and it can be
/// clicked. The icon is drawn over it. If the bar doesn't say where that is, it says LP in letters. The player can
/// switch it off. While we are offline another one stands in for it then, because it is the way back.
/// </summary>
internal sealed class TopBar : IDisposable
{
    private const string Title = "LPChat";
    private const string StandInTitle = "LPChat offline";
    private const string Bar = "_DTR";

    // in the bar's own measure: a line of its text, our icon, and the icon with room for the number at its corner
    private const float LineHigh = 22;
    private const float High = 24;
    private const float Wide = 31;
    private const int Patience = 3000; // ms

    // The game takes an entry without any letters out of the bar, and then nobody knows where it is. So there is a dot.
    // The bar's text ends at the right, and the spaces push the dot to the left, behind the pearl. It is black, because
    // the pearl can be seen through while we aren't connected.
    private const string Under = ".     ";
    private const ushort Black = 558; // in the game's list of colours

    private static SeString Dot =>
        new SeStringBuilder()
            .AddUiForeground(Black)
            .AddUiGlow(Black)
            .AddText(Under)
            .AddUiGlowOff()
            .AddUiForegroundOff()
            .Build();

    private readonly IDtrBar bar;
    private readonly IGameGui gui;
    private readonly ITextureProvider textures;
    private readonly Shared shared;
    private readonly MainWindow window;
    private readonly Func<IReadOnlyList<(Vector2 Min, Vector2 Max)>> windows; // the game's own
    private readonly Action<string> log;
    private readonly IDtrBarEntry? own;
    private IDtrBarEntry? standIn; // made when it is first needed, and only shown while it is
    private IDtrBarEntry? entry; // whichever of them it is now
    private bool noStandIn;
    private readonly Dictionary<(PearlLook, bool), IDalamudTextureWrap> pictures = [];
    private int dots;
    private bool shapes; // whether they were painted for colorblind mode
    private string tip = "";
    private string letters = "";
    private long? lostAt;
    private bool plain; // in letters until the bar is built again: going back and forth would flicker
    private bool clicked;
    private bool menu;

    public TopBar(
        IDtrBar bar,
        IGameGui gui,
        ITextureProvider textures,
        Shared shared,
        MainWindow window,
        Func<IReadOnlyList<(Vector2 Min, Vector2 Max)>> windows,
        Action<string> log
    )
    {
        (this.bar, this.gui, this.textures, this.shared, this.window, this.windows, this.log) = (
            bar,
            gui,
            textures,
            shared,
            window,
            windows,
            log
        );
        entry = own = Make(Title);
        if (own != null)
            shared.TopIcon = (() => !own.UserHidden, on => own.UserHidden = !on);
    }

    private IDtrBarEntry? Make(string title)
    {
        try
        {
            var made = bar.Get(title, Dot);
            letters = Under;
            made.MinimumWidth = (ushort)Wide;
            // it takes effect in the next frame
            made.OnClick = e => _ = e.ClickType == MouseClickType.Right ? menu = true : clicked = true;
            return made;
        }
        catch (Exception e)
        {
            log($"no icon in the server info bar: {e.Message}"); // everything else works without it
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var one in new[] { own, standIn })
        {
            if (one != null)
                one.OnClick = null;
            one?.Remove();
        }
        foreach (var p in pictures.Values)
            p.Dispose();
        pictures.Clear();
    }

    /// <summary>
    /// Once in every frame. The game's interface and our windows are hidden together, and then this isn't called.
    /// </summary>
    public void Draw()
    {
        StandIn();
        if (entry == null || entry.UserHidden)
            return;
        var (look, says) = shared.Pearl();
        if (says != tip)
            entry.Tooltip = tip = says;
        if (clicked)
            window.TopClick();
        var news = shared.Mark;

        var addon = gui.GetAddonByName(Bar);
        if (addon.IsNull || !addon.IsVisible)
            (lostAt, plain) = (null, false);
        else if (plain || Place(addon.Scale) is not var (at, scale))
        {
            // The bar is there, and doesn't say where our part of it is. For a moment that is normal, while it is laid
            // out.
            lostAt ??= Environment.TickCount64;
            plain |= Environment.TickCount64 - lostAt > Patience;
            if (plain)
                Write(news == "" ? "LP" : $"LP {news}");
            if (menu)
                OpenMenu(ImGui.GetMousePos());
        }
        else
        {
            lostAt = null;
            Write(Under);
            Icon(at, scale, look, news);
            if (menu)
                OpenMenu(at + new Vector2(0, (High + 6) * scale));
        }
        (clicked, menu) = (false, false);
    }

    /// <summary>
    /// Whether the icon is there is the player's choice, and Dalamud keeps it. So nothing is changed about theirs.
    /// </summary>
    private void StandIn()
    {
        var needed = own is { UserHidden: true } && shared.Offline.Is;
        if (needed == (entry != own))
            return;
        if (needed && standIn == null)
        {
            if (noStandIn || (standIn = Make(StandInTitle)) == null)
            {
                noStandIn = true;
                return;
            }
        }
        standIn!.Shown = needed;
        entry = needed ? standIn : own;
        entry!.Text = Dot;
        (letters, tip, lostAt, plain, clicked, menu) = (Under, "", null, false, false, false);
    }

    private void OpenMenu(Vector2 where)
    {
        if (window.FirstVisit && !shared.Offline.Is)
            window.TopClick();
        else
            shared.Menu.Open(where, shared.Menus.Top);
    }

    private void Write(string text)
    {
        if (text == letters)
            return;
        letters = text;
        entry!.Text = text == Under ? Dot : text;
    }

    /// <summary>
    /// The upper left corner of the icon, and how big the bar is. The game gives the corner in dots of the screen, but
    /// width and height in the bar's own measure.
    /// </summary>
    private (Vector2 At, float Scale)? Place(float scale)
    {
        var (from, to) = entry!.ScreenBounds;
        var screen = ImGui.GetMainViewport();
        if (
            scale is not (>= 0.3f and <= 5)
            || to.X - from.X < Wide - 1
            || from == Vector2.Zero
            || from.X < 0
            || from.Y < 0
            || from.X + Wide * scale > screen.Size.X + 1
            || from.Y + LineHigh * scale > screen.Size.Y + 1
        )
            return null;
        var at = screen.Pos + from + new Vector2(0, (LineHigh - High) / 2 * scale);
        return (new(MathF.Round(at.X), MathF.Round(at.Y)), scale);
    }

    private void Icon(Vector2 at, float scale, PearlLook look, string news)
    {
        var size = (int)MathF.Round(High * scale);
        if (size != dots || shapes != Theme.Shapes)
        {
            foreach (var old in pictures.Values)
                old.Dispose();
            pictures.Clear();
            (dots, shapes) = (size, Theme.Shapes);
        }
        if (!pictures.TryGetValue((look, shared.Lost), out var picture))
            picture = pictures[(look, shared.Lost)] = textures.CreateFromRaw(
                RawImageSpecification.Rgba32(size, size),
                Pearl.Paint(size, look, shared.Lost),
                "LPChat icon"
            );
        Pearl.OnScreen(picture.Handle, at, size, shared.Buzz(), scale, news, windows());
    }
}
