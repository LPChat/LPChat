// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// What a button is for. Go: the thing to do here. Bad: takes something away. End and Yes: hang up and answer.
/// </summary>
internal enum Kind
{
    Plain,
    Go,
    Bad,
    End,
    Yes,
    Call,
}

/// <summary>
/// Sizes of text. Big: the top of a page, in a narrow window Mid. Logo: the lettering of the name. Title: the steps of
/// the setup. Tiny: the initials in the title bar.
/// </summary>
internal enum Size
{
    Small,
    Normal,
    Big,
    Huge,
    Logo,
    Title,
    Tiny,
    Mid,
}

/// <summary>
/// The colours of one theme. What a theme doesn't name is as in the default one. What a colour means is the same in all
/// of them. Who talks where: green nearby, yellow in a venue or group, aqua in the party, pink in a call, orange for
/// announcing. Besides, a darker green is for whatever is on or connected, and red for off, locked or over. Every text
/// has a contrast of at least 4.5 to 1 against what is behind it.
/// </summary>
internal sealed record Palette(string Name)
{
    public static Vector4 Hex(int rgb, float alpha = 1) =>
        new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, alpha);

    // Surfaces, from the window to a button under the mouse, and lines. Edge: around a window. Behind: over the page
    // when a profile is open. Map: under the picture of the distances.
    public Vector4 Win { get; init; } = Hex(0x121b36);
    public Vector4 Nav { get; init; } = Hex(0x0c132a);
    public Vector4 Up { get; init; } = Hex(0x1b274b);
    public Vector4 Up2 { get; init; } = Hex(0x25335f);
    public Vector4 Up3 { get; init; } = Hex(0x31427a);
    public Vector4 Card { get; init; } = Hex(0x182142);
    public Vector4 Line { get; init; } = Hex(0x2f3e6e);
    public Vector4? Edge { get; init; }
    public Vector4 Behind { get; init; } = Hex(0x070c1c, 0.8f);
    public Vector4 Map { get; init; } = Hex(0x0c132a);

    // A dark red of its own for the title bar of the window that was clicked last, and for the chosen page in the menu.
    // Nothing else has it, or it would be taken for the red that means off. Null: this theme shows neither that way.
    public Vector4? Selected { get; init; }

    // Text. Faint: how opaque the hint in an empty field is.
    public Vector4 Text { get; init; } = Hex(0xf4f0e6);
    public Vector4 Dim { get; init; } = Hex(0xb3bedb);
    public float Faint { get; init; } = 0.7f;

    // The colour of the theme, under the mouse, as a link under the mouse, and what is written on it.
    public Vector4 Gold { get; init; } = Hex(0xecc26a);
    public Vector4 GoldHover { get; init; } = Hex(0xf7d58b);
    public Vector4? LinkHover { get; init; }
    public Vector4 OnGold { get; init; } = Hex(0x1b1505);

    // Who talks where, and what is written on it.
    public Vector4 Nearby { get; init; } = Hex(0x5df58a);
    public Vector4 OnNearby { get; init; } = Hex(0x06261a);
    public Vector4 Venue { get; init; } = Hex(0xfff04a);
    public Vector4 OnVenue { get; init; } = Hex(0x221d00);
    public Vector4 Party { get; init; } = Hex(0x2fe6ff);
    public Vector4 OnParty { get; init; } = Hex(0x04222b);
    public Vector4 Call { get; init; } = Hex(0xff8fe3);
    public Vector4 OnCall { get; init; } = Hex(0x380a2c);
    public Vector4 Orange { get; init; } = Hex(0xffa04d);

    /// <summary>The colour of a place, and what is written on it. A channel is one of a venue or a group.</summary>
    public (Vector4 Color, Vector4 Ink) Of(Slot place) =>
        place switch
        {
            Slot.Channel => (Venue, OnVenue),
            Slot.Party => (Party, OnParty),
            Slot.Call => (Call, OnCall),
            _ => (Nearby, OnNearby),
        };

    // Colours with another meaning.
    public Vector4 Live { get; init; } = Hex(0x74e2b4);
    public Vector4 OnLive { get; init; } = Hex(0x06261a);
    public Vector4 Off { get; init; } = Hex(0xf39385);
    public Vector4 OffHover { get; init; } = Hex(0xf39d90);
    public Vector4 Red { get; init; } = Hex(0xff5560);
    public Vector4 Silver { get; init; } = Hex(0xdfe5ee);
    public Vector4 Discord { get; init; } = Hex(0x8d97ff);
    public Vector4 Twitch { get; init; } = Hex(0xb48aff);

    // Behind a name, with Silver and Live: a crown is gold and a gem is purple, whatever the colour of the theme.
    public Vector4 Crown { get; init; } = Hex(0xecc26a);
    public Vector4 Gem { get; init; } = Hex(0xdba6ff);

    // Never a text: dots, tracks, grips.
    public Vector4 Away { get; init; } = Hex(0x5b6a99);
    public Vector4 Idle { get; init; } = Hex(0x4b5b8c);
    public Vector4 Track { get; init; } = Hex(0x46547f);
    public Vector4 Grip { get; init; } = Hex(0x7e8dbd);

    // What shows on hover is dark in every theme.
    public Vector4 TipBack { get; init; } = Hex(0x060b1c);

    private Palette? dark;
    private Palette? safe;
    private bool isSafe;
    private Dictionary<Vector4, Palette>? inked;
    private (Palette Of, Dictionary<Vector4, Palette> Known)? over; // a copy of this one makes its own
    private Vector4? hardest;

    /// <summary>
    /// The same with colours for who talks where that can be told apart with every kind of sight. They are for signs
    /// and buttons: some of them can be seen on a window, but a text in them couldn't be read. Only what is said about
    /// an announcement is written in its colour.
    /// </summary>
    public Palette Safe =>
        safe ??= (
            IsLight
                ? this with
                {
                    Nearby = Hex(0x236d50),
                    Venue = Hex(0x767c13),
                    Party = Hex(0x695df7),
                    Call = Hex(0x6b2190),
                }
                : this with
                {
                    Nearby = Hex(0xa5e0bc),
                    Venue = Hex(0xfeff37),
                    Party = Hex(0x5a6bea),
                    OnParty = Hex(0x00060d),
                    Call = Hex(0xf0b3f6),
                }
        ) with
        {
            Orange = SafeOrange,
            isSafe = true,
            dark = null,
            safe = null,
            inked = null,
        };

    private Vector4 SafeOrange => Hex(IsLight ? 0x752b00 : 0xfe7b0a);

    /// <summary>
    /// The sign of whoever announces. What is written about that is in Orange, which may have to be stronger. In
    /// colorblind mode the sign stays as it is, or it couldn't be told apart from those of the places.
    /// </summary>
    public Vector4 Announcing => isSafe ? SafeOrange : Orange;

    private bool IsLight => Name == All[(int)ThemeName.Light].Name;

    /// <summary>The same with another color of text.</summary>
    public Palette Inked(Vector4 text)
    {
        inked ??= [];
        return inked.TryGetValue(text, out var known) ? known : inked[text] = this with { Text = text };
    }

    private bool LightText => Text.X + Text.Y + Text.Z > Win.X + Win.Y + Win.Z;

    /// <summary>
    /// A ground with so much of the game in it, at its worst for what is written there: something bright behind light
    /// letters, something dark behind dark ones.
    /// </summary>
    public Vector4 Worst(Vector4 ground, float through) =>
        Vector4.Lerp(ground, LightText ? Theme.White : Readable.Black, through);

    /// <summary>
    /// The ground in a window on which a color that isn't from here is hardest to read: a line while it is dragged, or
    /// the page with some of the game in it.
    /// </summary>
    public Vector4 Hardest => hardest ?? Up2;

    /// <summary>
    /// The same for the whole window. Letters are hardest to read on the page if they are light, and on the bars if
    /// they are dark.
    /// </summary>
    public Palette Over(float through, bool keep) => Over(LightText ? Win : Nav, through, keep);

    /// <summary>
    /// The same for a ground through which so much of the game is seen. Each color is as much stronger as it takes to
    /// read it there, and no more. Keep: not the ones for who talks where, which were chosen to be told apart. Orange
    /// always, because what is said about an announcement is written in it.
    /// </summary>
    public Palette Over(Vector4 ground, float through, bool keep)
    {
        if (through == 0)
            return this;
        ground = Worst(ground, through);
        if (over is not var (of, all) || !ReferenceEquals(of, this))
            over = (this, all = []);
        if (all.TryGetValue(ground, out var known))
            return known;

        Vector4 Ink(Vector4 color) => Readable.On(ground, color);
        Vector4 Voice(Vector4 color) => keep ? color : Ink(color);

        // as far as the color it belongs to, or the mouse would make no difference any more
        Vector4 Hover(Vector4 color, Vector4 usual) =>
            Readable.Stronger(ground, color, Readable.Missing(ground, usual));

        return all[ground] = this with
        {
            Text = Ink(Text),
            Dim = Ink(Dim),
            Gold = Ink(Gold),
            GoldHover = Hover(GoldHover, Gold),
            LinkHover = LinkHover is { } link ? Hover(link, Gold) : null,
            Nearby = Voice(Nearby),
            Venue = Voice(Venue),
            Party = Voice(Party),
            Call = Voice(Call),
            Orange = Ink(Orange),
            Live = Ink(Live),
            Off = Ink(Off),
            OffHover = Hover(OffHover, Off),
            Red = Ink(Red),
            Silver = Ink(Silver),
            Discord = Ink(Discord),
            Twitch = Ink(Twitch),
            Crown = Ink(Crown),
            Gem = Ink(Gem),
            hardest = Readable.Contrast(Text, ground) < Readable.Contrast(Text, Up2) ? ground : Up2,
            dark = OnDark, // nothing is seen through what shows on hover
            safe = null,
            inked = null,
        };
    }

    /// <summary>
    /// For whatever lies on a dark ground in this theme too: what shows on hover, and the picture of the distances.
    /// </summary>
    public Palette OnDark =>
        dark ??= (
            !IsLight ? this
            : isSafe ? All[0].Safe
            : All[0]
        ) with
        {
            Text = Hex(0xf4f0e6),
            Dim = Hex(0xc3cbe0),
            Line = Hex(0x5a5f70),
            Edge = null,
            TipBack = TipBack,
            Map = Map,
            dark = null,
            safe = null,
            inked = null,
        };

    /// <summary>In the order of <see cref="ThemeName"/>.</summary>
    public static readonly Palette[] All =
    [
        new("Default"),
        new("Simple")
        {
            Win = Hex(0x1f2023),
            Nav = Hex(0x161719),
            Up = Hex(0x292a2e),
            Up2 = Hex(0x3a3b41),
            Up3 = Hex(0x4a4b52),
            Card = Hex(0x26272b),
            Line = Hex(0x3f4046),
            Behind = Hex(0x0b0b0d, 0.8f),
            Map = Hex(0x161719),
            TipBack = Hex(0x0c0c0e),
            Text = Hex(0xf2f2f3),
            Dim = Hex(0xb6b7bd),
            Gold = Hex(0xe6e6ea),
            GoldHover = Hex(0xffffff),
            OnGold = Hex(0x17181a),
            OffHover = Hex(0xf3aa9f),
            Away = Hex(0x7a7b84),
            Idle = Hex(0x5b5c64),
            Track = Hex(0x5b5c64),
            Grip = Hex(0x8b8c95),
        },
        new("Light")
        {
            Win = Hex(0xf7f3ea),
            Nav = Hex(0xe9e2d3),
            Up = Hex(0xefe8da),
            Up2 = Hex(0xddd3bf),
            Up3 = Hex(0xcfc3aa),
            Card = Hex(0xfbf8f1),
            Line = Hex(0xcabfa8),
            Edge = Hex(0xb3a78e),
            Behind = Hex(0x3b3528, 0.6f),
            Map = Hex(0x262b3a),
            TipBack = Hex(0x1d1a14),
            Text = Hex(0x28231a),
            Dim = Hex(0x5a5242),
            Faint = 0.88f,
            Gold = Hex(0x80560a),
            GoldHover = Hex(0x956710),
            LinkHover = Hex(0x6a490e),
            OnGold = Hex(0xffffff),
            Nearby = Hex(0x077327),
            OnNearby = Hex(0xffffff),
            Venue = Hex(0x6c6303),
            OnVenue = Hex(0xffffff),
            Party = Hex(0x036d7b),
            OnParty = Hex(0xffffff),
            Call = Hex(0xb9058c),
            OnCall = Hex(0xffffff),
            Orange = Hex(0x9d4b04),
            Live = Hex(0x1b7048),
            OnLive = Hex(0xffffff),
            Off = Hex(0xa32a1f),
            OffHover = Hex(0x95291e),
            Red = Hex(0xbd1f2c),
            Silver = Hex(0x566479),
            Discord = Hex(0x4650c8),
            Twitch = Hex(0x6a3bc4),
            Crown = Hex(0x80560a),
            Gem = Hex(0x8038b8),
            Away = Hex(0x8d846f),
            Idle = Hex(0xa89d86),
            Track = Hex(0xa89d86),
            Grip = Hex(0x857b66),
        },
        new("Rose")
        {
            Win = Hex(0x2a1626),
            Nav = Hex(0x1e0f1b),
            Up = Hex(0x371e32),
            Up2 = Hex(0x512c49),
            Up3 = Hex(0x653a5c),
            Card = Hex(0x331b2e),
            Line = Hex(0x5e3755),
            Behind = Hex(0x12070f, 0.8f),
            Map = Hex(0x1e0f1b),
            TipBack = Hex(0x140911),
            Text = Hex(0xfbeff5),
            Dim = Hex(0xd6b7ca),
            Gold = Hex(0xff9cc2),
            GoldHover = Hex(0xffb8d4),
            OnGold = Hex(0x2e0b1c),
            OffHover = Hex(0xf4a398),
            Away = Hex(0x8f6184),
            Idle = Hex(0x7a4c6f),
            Track = Hex(0x7a4c6f),
            Grip = Hex(0xb184a5),
        },
        new("Tavern")
        {
            Win = Hex(0x2a1e16),
            Nav = Hex(0x1d140e),
            Up = Hex(0x37281d),
            Up2 = Hex(0x523c2b),
            Up3 = Hex(0x664b36),
            Card = Hex(0x33251a),
            Line = Hex(0x5c4532),
            Behind = Hex(0x0f0a06, 0.8f),
            Map = Hex(0x1d140e),
            TipBack = Hex(0x120c08),
            Text = Hex(0xf8eddd),
            Dim = Hex(0xd2bca1),
            Gold = Hex(0xeeb867),
            GoldHover = Hex(0xf8cf90),
            OnGold = Hex(0x25160a),
            OffHover = Hex(0xf5b4a6),
            Away = Hex(0x907459),
            Idle = Hex(0x7a5f48),
            Track = Hex(0x7a5f48),
            Grip = Hex(0xae9274),
        },
        new("High contrast")
        {
            Win = Hex(0x000000),
            Nav = Hex(0x000000),
            Up = Hex(0x121212),
            Up2 = Hex(0x2c2c2c),
            Up3 = Hex(0x444444),
            Card = Hex(0x0c0c0c),
            Line = Hex(0x8c8c8c),
            Behind = Hex(0x000000, 0.8f),
            Map = Hex(0x000000),
            TipBack = Hex(0x000000),
            Text = Hex(0xffffff),
            Dim = Hex(0xe2e2e2),
            Gold = Hex(0xffdd4d),
            GoldHover = Hex(0xffe98a),
            OnGold = Hex(0x000000),
            Live = Hex(0x5dffb0),
            Off = Hex(0xffa195),
            OffHover = Hex(0xffa195),
            Red = Hex(0xff6b75),
            Crown = Hex(0xffdd4d),
            Away = Hex(0x999999),
            Idle = Hex(0x7a7a7a),
            Track = Hex(0x777777),
            Grip = Hex(0xc0c0c0),
        },
        new("Classic")
        {
            Win = Hex(0x121213),
            Nav = Hex(0x0b0b0c),
            Up = Hex(0x232325),
            Up2 = Hex(0x38383b),
            Up3 = Hex(0x4a4a4e),
            Card = Hex(0x1a1a1c),
            Line = Hex(0x3c3c40),
            Behind = Hex(0x000000, 0.7f),
            Map = Hex(0x0b0b0c),
            Selected = Hex(0x6e2222),
            TipBack = Hex(0x0a0a0b),
            Text = Hex(0xf4f4f5),
            Dim = Hex(0xc6c6ca),
            OffHover = Hex(0xf3aa9f),
            Away = Hex(0x7a7a80),
            Idle = Hex(0x5b5b60),
            Track = Hex(0x5b5b60),
            Grip = Hex(0x8f8f95),
        },
    ];
}

/// <summary>
/// The fonts by size of text, all of them loaded. Big: the text size times the zoom they are made for.
/// </summary>
internal sealed record Letterset(Func<Size, ImFontPtr> Of, float Big);

/// <summary>
/// The look in one place: colours, sizes and every control. Sizes are given in design pixels; <see cref="Px"/> turns
/// them into pixels of this screen, so everything grows and shrinks with the text size chosen in Dalamud. Nothing
/// outside of this file names a colour.
/// </summary>
internal static class Theme
{
    // ---- colours ----

    /// <summary>
    /// What is drawn into the game's world, over heads and on the floor, and in its own bar, looks the same in every
    /// theme.
    /// </summary>
    public static Palette World { get; private set; } = Palette.All[0];
    private static Palette palette = World;

    /// <summary>Colours alone aren't enough: a small shape says the same.</summary>
    public static bool Shapes { get; private set; }

    public static Vector4 Win => palette.Win;
    public static Vector4 Nav => palette.Nav;
    public static Vector4 Up => palette.Up;
    public static Vector4 Up2 => palette.Up2;
    public static Vector4 Up3 => palette.Up3;
    public static Vector4 Card => palette.Card;
    public static Vector4 Line => palette.Line;
    public static Vector4 Behind => palette.Behind;
    public static Vector4 Map => palette.Map;

    /// <summary>The ground of the chosen page in the menu.</summary>
    public static Vector4 Chosen => palette.Selected ?? palette.Up2;
    public static Vector4 Text => palette.Text;
    public static Vector4 Dim => palette.Dim;

    /// <summary>The hint in an empty field.</summary>
    public static Vector4 Faint => palette.Dim with { W = palette.Faint };
    public static Vector4 Gold => palette.Gold;
    public static Vector4 GoldHover => palette.GoldHover;
    public static Vector4 LinkHover => palette.LinkHover ?? palette.GoldHover;
    public static Vector4 OnGold => palette.OnGold;
    public static Vector4 Nearby => palette.Nearby;
    public static Vector4 Venue => palette.Venue;

    /// <summary>
    /// The colour of a place: whoever talks there, "Talk to", and our microphone while it is on there.
    /// </summary>
    public static Vector4 Voice(Slot place) => palette.Of(place).Color;

    /// <summary>What is written on that.</summary>
    public static Vector4 OnVoice(Slot place) => palette.Of(place).Ink;

    public static Vector4 Live => palette.Live;
    public static Vector4 OnLive => palette.OnLive;
    public static Vector4 Party => palette.Party;
    public static Vector4 OnParty => palette.OnParty;
    public static Vector4 Call => palette.Call;
    public static Vector4 OnCall => palette.OnCall;
    public static Vector4 Orange => palette.Orange;
    public static Vector4 Announcing => palette.Announcing;
    public static Vector4 Off => palette.Off;
    public static Vector4 Red => palette.Red;
    public static Vector4 Silver => palette.Silver;
    public static Vector4 Discord => palette.Discord;
    public static Vector4 Twitch => palette.Twitch;
    public static Vector4 Crown => palette.Crown;
    public static Vector4 Gem => palette.Gem;
    public static Vector4 Away => palette.Away;
    public static Vector4 Idle => palette.Idle;
    public static Vector4 Track => palette.Track;
    public static Vector4 GripDots => palette.Grip;
    public static Vector4 TipBack => palette.TipBack;

    /// <summary>The same in every theme, because what lies on them is.</summary>
    public static readonly Vector4 White = new(1),
        End = Palette.Hex(0xc93f45),
        EndHover = Palette.Hex(0xb8353b),
        Yes = Palette.Hex(0x277d5a),
        YesHover = Palette.Hex(0x1f6b4c),
        Badge = Palette.Hex(0xd5333c),
        Busy = Palette.Hex(0xef4b55),
        SwitchOn = Palette.Hex(0x3fae83),
        KofiHover = Palette.Hex(0xff8f86),
        Ring = Palette.Hex(0xf05252),
        RingWord = Palette.Hex(0xff7a7a),
        FloorRed = new(0.94f, 0.12f, 0.14f, 1);

    /// <summary>A button while we announce with it, and what is drawn on that.</summary>
    public static Vector4 OrangeOn => Shapes ? World.Orange : Palette.Hex(0xff9838);
    public static readonly Vector4 OnOrange = Palette.Hex(0x1a0f02);

    /// <summary>Behind the tag 18+, which is white.</summary>
    public static readonly Vector4 Adult = Palette.Hex(0xb8303a);

    /// <summary>
    /// The icon in the game's top bar isn't on a window of the plugin, so it has the logo's own colours.
    /// </summary>
    public static (Vector4 Ring, Vector4 Pearl, Vector4 Bars) PearlColors(PearlLook state) => pearls[(int)state];

    private static readonly (Vector4, Vector4, Vector4)[] pearls =
    [
        (Palette.Hex(0xa88c54), Palette.Hex(0x707582), Palette.Hex(0x1c1f2a)),
        (Palette.Hex(0xe8bc5c), Palette.Hex(0x42d68c), Palette.Hex(0x083c28)),
        (Palette.Hex(0x685c46), Palette.Hex(0x464a56), Palette.Hex(0x1e212c)),
        (Palette.Hex(0xe8bc5c), Palette.Hex(0x54beff), Palette.Hex(0x0a2254)),
        (Palette.Hex(0x8c8c8c), Palette.Hex(0x707070), Palette.Hex(0x262626)),
    ];

    public static readonly Vector4 PearlSlash = Palette.Hex(0xff6060);
    public static readonly Vector4 PearlEdge = Palette.Hex(0x14161f);

    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);

    /// <summary>Takes on the look that the player chose. Called before anything is drawn.</summary>
    public static void Wear(VoiceSettings settings) =>
        Wear(settings.Theme, settings.TextSize, settings.Colorblind, settings.SeeThrough);

    public static void Wear(ThemeName theme, int percent, bool colorblind = false, int seeThrough = 0)
    {
        palette = Palette.All[Math.Clamp((int)theme, 0, Palette.All.Length - 1)];
        World = Palette.All[0];
        Shapes = colorblind;
        if (colorblind)
            (palette, World) = (palette.Safe, World.Safe);
        SeeThrough = Math.Clamp(seeThrough, 0, 100) / 100f;
        palette = palette.Over(Through, colorblind);
        Letters = chosenLetters = Math.Clamp(percent, VoiceSettings.SmallestText, VoiceSettings.BiggestText) / 100f;
    }

    /// <summary>
    /// How much of the game can be seen through our windows: 0 for nothing, 1 for as much as possible.
    /// </summary>
    public static float SeeThrough { get; private set; }

    /// <summary>
    /// What the player reads for <see cref="VoiceSettings.SeeThrough"/>: how solid the windows are, 80 to 100 percent.
    /// </summary>
    public static float Opacity(int seeThrough) => 100 - 100 * MostThrough * Math.Clamp(seeThrough, 0, 100) / 100;

    /// <summary>And back.</summary>
    public static int SeeThroughOf(float opacity) =>
        (int)MathF.Round(Math.Clamp((100 - opacity) / MostThrough, 0, 100));

    private const float MostThrough = 0.2f;

    /// <summary>The part of what is behind them that this is, a fifth at the most.</summary>
    private static float Through => MostThrough * SeeThrough;

    /// <summary>
    /// The ground of a page, of the menu, of a bar, as it is painted. Each place has one and no other below it, because
    /// where two lie on each other less of the game is seen. Boxes, buttons and fields on it are solid.
    /// </summary>
    public static Vector4 Glass(Vector4 ground) => ground with { W = 1 - Through };

    /// <summary>
    /// The same for the title bar, with the solid color. Half as much again is seen through it, but not through the
    /// dark red one, where the golden name couldn't be read any more. Selected: the window was clicked last.
    /// </summary>
    public static (Vector4 Painted, Vector4 Solid) TitleGlass(bool selected)
    {
        var (solid, through) = Title(selected);
        return (solid with { W = 1 - through }, solid);
    }

    private static (Vector4 Solid, float Through) Title(bool selected) =>
        selected && palette.Selected is { } red ? (red, Through) : (palette.Nav, 1.5f * Through);

    /// <summary>A ground with as much of the game in it as is seen now, where it makes reading hardest.</summary>
    public static Vector4 Worst(Vector4 ground) => palette.Worst(ground, Through);

    /// <summary>The ground in the windows that a color has to be readable on which isn't one of the theme.</summary>
    public static Vector4 Hardest => palette.Hardest;

    public readonly ref struct Ground(Palette before)
    {
        public void Dispose() => palette = before;
    }

    /// <summary>Until it is disposed, colours that can be read on something dark, whatever the theme.</summary>
    public static Ground OnDark()
    {
        var was = palette;
        palette = was.OnDark;
        return new(was);
    }

    /// <summary>Until it is disposed, colours that can be read on the title bar, whatever is seen through it.</summary>
    public static Ground OnTitle(bool selected)
    {
        var (was, (solid, through)) = (palette, Title(selected));
        palette = was.Over(solid, through, Shapes);
        return new(was);
    }

    /// <summary>Until it is disposed, this is the usual color of text.</summary>
    public static Ground Inked(Vector4 color)
    {
        var was = palette;
        if (color != was.Text)
            palette = was.Inked(color);
        return new(was);
    }

    /// <summary>If on, what is drawn until this is disposed can't be seen.</summary>
    public readonly ref struct Veil(bool on)
    {
        public void Dispose()
        {
            if (on)
                ImGui.PopStyleVar();
        }
    }

    /// <summary>
    /// For the tools of a line: they show only while the mouse is on it, so that a long list is calm, but keep their
    /// place. Not for something that is on in red, which always has to show.
    /// </summary>
    public static Veil Tools(Vector2 at, Vector2 size)
    {
        var shows =
            ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseHoveringRect(at, at + size);
        if (!shows)
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0f);
        return new(!shows);
    }

    private static readonly int[] hues = [212, 268, 322, 18, 158, 188, 240, 292];

    /// <summary>The colour of somebody without a picture, from their name: one of eight, always the same one.</summary>
    public static Vector4 ColorOf(string name)
    {
        var sum = 7u;
        foreach (var c in name)
            sum = sum * 31 + c;
        var hue = hues[sum % 8];
        const float light = 0.34f;
        const float strong = 0.38f;

        float Part(int n)
        {
            var k = (n + hue / 30f) % 12;
            return light - strong * light * Math.Clamp(Math.Min(k - 3, 9 - k), -1, 1);
        }

        return new(Part(0), Part(8), Part(4), 1);
    }

    // ---- sizes ----

    /// <summary>One design pixel in pixels of this screen.</summary>
    public static float U { get; private set; } = 1;

    public static float Px(float design) => MathF.Round(design * U);

    /// <summary>For what isn't in a window: the size of Dalamud's own text.</summary>
    public static float Em => ImGui.GetFontSize();

    /// <summary>
    /// The width of the window that is drawn, in design pixels. The layout changes at the widths below.
    /// </summary>
    public static float Width { get; set; } = 860;
    public static bool Narrow => Width <= 624;
    public static bool Tight => Width <= 444;

    // ---- text ----

    /// <summary>
    /// The text size that the player chose: 0.8 to 1.5. Only text and what holds it follow it, not icons and spaces.
    /// </summary>
    public static float Letters { get; private set; } = 1;
    private static float chosenLetters = 1;

    /// <summary>
    /// How much the window that is drawn right now is enlarged: 1, or for the small bar what the player made of it.
    /// </summary>
    public static float Zoom { get; private set; } = 1;

    private static long lastResize = -1000;

    /// <summary>
    /// The player is changing the text size or the zoom. Until they let go the loaded fonts are stretched, and only
    /// then loaded in the new size.
    /// </summary>
    public static bool Resizing => Environment.TickCount64 - lastResize < 100;

    public static void Resize() => lastResize = Environment.TickCount64;

    private static ReadOnlySpan<float> Pixels => [14, 16, 22, 30, 20, 26, 11, 19];

    /// <summary>In design pixels, without the player's own text size.</summary>
    public static float Usual(Size size) => Pixels[(int)size];

    public static float Of(Size size) => Usual(size) * Letters;

    /// <summary>
    /// How much more height so many lines need than at the usual text size, or less. In pixels of this screen.
    /// </summary>
    public static float More(int normal, int small = 0) =>
        MathF.Round((normal * 23.2f + small * 20.3f) * (Letters - 1) * U);

    /// <summary>
    /// The height of something that holds so many lines and grows with them. Least: what the buttons in it need, if it
    /// may get lower than designed.
    /// </summary>
    public static float Tall(float design, int normal, int small = 0, float least = 0) =>
        MathF.Max(Px(least > 0 ? least : design), Px(design) + More(normal, small));

    /// <summary>
    /// The width of something that holds words. It grows with them and never gets less than designed.
    /// </summary>
    public static float Txt(float design) => Px(design * MathF.Max(1, Letters));

    /// <summary>The height of one line of text.</summary>
    public static float High(Size size) => Px(Of(size) * (size is Size.Small or Size.Normal ? 1.45f : 1.25f));

    /// <summary>How far below the top of a line its letters stand.</summary>
    public static float Baseline(Size size)
    {
        using var _ = Use(size);
        var (font, high) = (ImGui.GetFont(), ImGui.GetFontSize());
        return MathF.Round((High(size) - high) / 2) + MathF.Round(MathF.Round(font.Ascent) * high / font.FontSize);
    }

    /// <summary>
    /// Sizes that have the letters of European languages. The others only have the English ones that names need.
    /// </summary>
    public static bool Reads(Size size) => size is Size.Small or Size.Normal or Size.Big or Size.Mid;

    /// <summary>
    /// The fonts for these sizes, made from the font chosen in Dalamud, or null until they are loaded: then Dalamud's
    /// own is scaled. Fonts of the same size differ in width, so <see cref="Fit"/> says how much bigger than Dalamud's
    /// text they have to be for lines to get as long as designed.
    /// </summary>
    internal static Letterset? Fonts { get; set; }

    /// <summary>The same for the small bar, if it is enlarged or reduced.</summary>
    internal static Letterset? BarFonts { get; set; }
    public const string Measure = "Talk with players around you who also use LPChat.";
    public const float MeasureWide = 354.9f; // how wide that line is designed to be, at 16 pixels

    /// <summary>To be called while Dalamud's own font is in use.</summary>
    public static float Fit() =>
        Math.Clamp(MeasureWide * ImGui.GetFontSize() / 16 / MathF.Max(1, ImGui.CalcTextSize(Measure).X), 0.8f, 1.9f);

    private static float fit = 1.35f;
    private static Letterset? fontSet;
    private static bool fontsReady;
    private static Size? current;

    public readonly ref struct Scope(bool font, bool scale, Size? before)
    {
        public void Dispose()
        {
            if (scale)
                ImGui.SetWindowFontScale(1);
            if (font)
                ImGui.PopFont();
            if (font || scale)
                current = before;
        }
    }

    /// <summary>
    /// Until it is disposed, text has this size. For a text with letters that the plugin's fonts don't have, Dalamud's
    /// font is scaled.
    /// </summary>
    public static Scope Use(Size size, string? text = null)
    {
        var plain = true;
        if (text != null && text.AsSpan().ContainsAnyExceptInRange('\0', Reads(size) ? '\u024F' : '~'))
            foreach (var c in text)
                if (c > (Reads(size) ? '\u024F' : '~') && !(Reads(size) && c is >= '\u2010' and <= '\u203A'))
                {
                    plain = false;
                    break;
                }
        if (fontsReady && plain)
        {
            if (current == size)
                return default;
            var before = current;
            ImGui.PushFont(fontSet!.Of(size));
            current = size;
            return new(true, false, before);
        }
        var was = current;
        if (fontsReady)
            ImGui.PushFont(dalamudFont);
        ImGui.SetWindowFontScale(fit * Of(size == Size.Logo ? Size.Big : size) / 16 * Zoom);
        current = null;
        return new(fontsReady, true, was);
    }

    private static ImFontPtr dalamudFont;

    private static readonly Size[] sizes = Enum.GetValues<Size>();
    private const int StyleVars = 12;

    /// <summary>
    /// Before each window of the plugin, with <see cref="Pop"/> after it. Zoom: only the small bar has one.
    /// </summary>
    public static void Push(float zoom = 1)
    {
        Zoom = zoom;
        windowsBefore = WindowsSoFar;
        U = ImGui.GetFontSize() / 16 * zoom;
        fit = Fit();
        dalamudFont = ImGui.GetFont();
        fontSet = SetFor(zoom);
        fontsReady = fontSet != null && !fontSet.Of(Size.Normal).IsNull;
        Stretch();
        UseMeasured(zoom != 1 ? 1 : 0);
        if (!ReferenceEquals(colorsOf, palette))
            (colorsOf, colors) = (palette, Colors(palette));
        foreach (var (slot, c) in colors)
            ImGui.PushStyleColor(slot, c);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Px(8));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Px(8));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(6));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new Vector2(Px(6)));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, Px(BarRoom));
        ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 0.45f);
        if (!fontsReady)
            return;
        ImGui.PushFont(fontSet!.Of(Size.Normal));
        current = Size.Normal;
    }

    /// <summary>Scales the fonts to the wanted size, which they only lack while the player is changing it.</summary>
    private static void Stretch()
    {
        if (!fontsReady)
            return;
        var by = Letters * Zoom / fontSet!.Big;
        foreach (var size in sizes)
            if (fontSet.Of(size) is var font && font.Scale != by)
                font.Scale = by;
    }

    private static Letterset? SetFor(float zoom) => zoom != 1 && BarFonts != null ? BarFonts : Fonts;

    /// <summary>From here on everything has this zoom. Tips have the same one over every window.</summary>
    private static void Zoomed(float zoom)
    {
        if (zoom == Zoom)
            return;
        U *= zoom / Zoom;
        Zoom = zoom;
        if (fontsReady)
        {
            fontSet = SetFor(zoom);
            Stretch();
            ImGui.PopFont();
            ImGui.PushFont(fontSet!.Of(Size.Normal));
        }
        UseMeasured(zoom != 1 ? 1 : 0);
    }

    /// <summary>From here on text in this window has another size. Not to be called within <see cref="Use"/>.</summary>
    public static void Relettered(float letters)
    {
        if (letters == Letters)
            return;
        Letters = letters;
        Stretch();
        UseMeasured(
            letters != chosenLetters ? 2
            : Zoom != 1 ? 1
            : 0
        );
        if (!fontsReady)
            return;
        ImGui.PopFont();
        ImGui.PushFont(fontSet!.Of(Size.Normal));
    }

    private static Palette? colorsOf;
    private static (ImGuiCol, Vector4)[] colors = [];

    private static (ImGuiCol, Vector4)[] Colors(Palette theme) =>
        [
            (ImGuiCol.WindowBg, theme.Win),
            (ImGuiCol.ChildBg, default),
            (ImGuiCol.PopupBg, theme.Up),
            (ImGuiCol.Border, theme.Edge ?? theme.Line),
            (ImGuiCol.Text, theme.Text),
            (ImGuiCol.TextDisabled, theme.Dim with { W = theme.Faint }),
            (ImGuiCol.FrameBg, theme.Nav),
            (ImGuiCol.FrameBgHovered, theme.Nav),
            (ImGuiCol.FrameBgActive, theme.Nav),
            (ImGuiCol.Header, theme.Up2),
            (ImGuiCol.HeaderHovered, theme.Up2),
            (ImGuiCol.HeaderActive, theme.Up3),
            // these are drawn in DrawScrollbars
            (ImGuiCol.ScrollbarBg, default),
            (ImGuiCol.ScrollbarGrab, default),
            (ImGuiCol.ScrollbarGrabHovered, default),
            (ImGuiCol.ScrollbarGrabActive, default),
            (ImGuiCol.ResizeGrip, default),
            (ImGuiCol.ResizeGripHovered, theme.Gold with { W = 0.5f }),
            (ImGuiCol.ResizeGripActive, theme.Gold),
            (ImGuiCol.TextSelectedBg, theme.Gold with { W = 0.35f }),
        ];

    public static void Pop()
    {
        DrawScrollbars();
        if (fontsReady)
            ImGui.PopFont();
        current = null;
        ImGui.PopStyleVar(StyleVars);
        ImGui.PopStyleColor(colors.Length);
    }

    // ---- scrollbars ----

    private const float BarRoom = 13; // each one has so much for itself, and takes the mouse on all of it
    private const float BarThin = 5; // as wide as it is drawn
    private const float BarWide = 11; // and while the mouse is on it or holds it
    private const float BarSeconds = 0.1f; // from one to the other

    // how far each one is on its way from one to the other
    private static readonly Dictionary<uint, float> wideBars = [];
    private static int windowsBefore; // so many windows were there in this frame before ours

    /// <summary>The scrollbars that were drawn last: the grip, and all that takes the mouse.</summary>
    internal static List<((Vector2 Min, Vector2 Max) Grip, (Vector2 Min, Vector2 Max) Room)> Bars { get; } = [];
    private static int barsAt;

    private static unsafe int WindowsSoFar => ImGui.GetCurrentContext().Handle->WindowsActiveCount;

    /// <summary>What a scrollbar takes from the width of a list or a field, once there is one.</summary>
    public static float ScrollbarRoom => Px(BarRoom);

    /// <summary>And what it takes in the window that is drawn now. 0: it has none.</summary>
    public static unsafe float ScrollbarHere => ImGui.GetCurrentContext().Handle->CurrentWindow->ScrollbarSizes.X;

    /// <summary>
    /// The mouse is on a scrollbar or holds one, and nothing else holds the mouse. Over one the window isn't resized,
    /// or its edge would take away a part of it.
    /// </summary>
    public static unsafe bool OnScrollbar
    {
        get
        {
            ImGuiContext* context = ImGui.GetCurrentContext().Handle;
            if (context->ActiveId != 0 && context->ActiveIdAllowOverlap == 0)
                return context->ActiveIdWindow != null
                    && context->ActiveId
                        == ImGuiP.GetWindowScrollbarID((ImGuiWindowPtr)context->ActiveIdWindow, ImGuiAxis.Y);
            foreach (var (_, room) in Bars)
                if (ImGui.IsMouseHoveringRect(room.Min, room.Max, false))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// A part of the window that scrolls, with this space around what is in it. Its scrollbar stands in the space at
    /// the right, so nothing moves when it comes or goes. <see cref="EndScroll"/> after it, whatever this says.
    /// </summary>
    public static bool BeginScroll(string id, Vector2 size, Vector2 space, ImGuiWindowFlags flags = 0)
    {
        var right = MathF.Max(space.X, Px(BarRoom + 1));
        ImGui.SetNextWindowContentSize(new(size.X - space.X - right, 0));
        ImGuiP.SetNextWindowScroll(new(0, -1)); // there is nothing beside it to scroll to
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, space);
        var visible = ImGui.BeginChild(id, size, false, ImGuiWindowFlags.AlwaysUseWindowPadding | flags);
        ImGui.PopStyleVar();
        // ImGui cuts off more at the sides, and still more beside a scrollbar
        var at = ImGui.GetWindowPos();
        ImGui.PushClipRect(at, at + size - new Vector2(ScrollbarHere, 0), false);
        return visible;
    }

    public static void EndScroll()
    {
        ImGui.PopClipRect();
        ImGui.EndChild();
    }

    /// <summary>
    /// ImGui gives a scrollbar its place, length and room, and moves it. We draw it, and it gets wider while the mouse
    /// is on it or holds it. It only grows inside its own room, so nothing beside it moves or is covered.
    /// </summary>
    private static unsafe void DrawScrollbars()
    {
        if (barsAt != ImGui.GetFrameCount())
        {
            Bars.Clear();
            barsAt = ImGui.GetFrameCount();
        }
        var step = ImGui.GetIO().DeltaTime / BarSeconds;
        ImGuiContext* context = ImGui.GetCurrentContext().Handle;
        for (var i = 0; i < context->Windows.Size; i++)
        {
            ImGuiWindow* window = context->Windows[i];
            if (window->Active == 0 || window->ScrollbarY == 0 || window->BeginOrderWithinContext < windowsBefore)
                continue;
            var bar = ImGuiP.GetWindowScrollbarRect((ImGuiWindowPtr)window, ImGuiAxis.Y);
            var size = bar.Max - bar.Min;
            if (size.Y < 2 * Em)
                continue; // hardly to be seen
            var margin = Math.Clamp(MathF.Floor((size.Y - 2) / 2), 0, 3);
            var (room, shown) = (size.Y - 2 * margin, window->InnerRect.Max.Y - window->InnerRect.Min.Y);
            var all = window->ContentSize.Y + 2 * window->WindowPadding.Y;
            var least = MathF.Min(ImGui.GetStyle().GrabMinSize, room);
            var length = Math.Clamp(room * shown / MathF.Max(1, MathF.Max(all, shown)), least, room);
            var down = Math.Clamp(window->Scroll.Y / MathF.Max(1, all - shown), 0, 1) * (room - length);

            var id = ImGuiP.GetWindowScrollbarID((ImGuiWindowPtr)window, ImGuiAxis.Y);
            Take(context, window, id, bar, margin, room, down, length);
            var (hovered, held) = (ImGuiP.GetHoveredID(), ImGuiP.GetActiveID());
            var on = id == held || id == hovered;
            var part = Math.Clamp(wideBars.GetValueOrDefault(id) + (on ? step : -step), 0, 1);
            if (part > 0)
                wideBars[id] = part;
            else
                wideBars.Remove(id);
            var wide = float.Lerp(Px(BarThin), Px(BarWide), part * part * (3 - 2 * part));
            var from = new Vector2(MathF.Round(bar.Min.X + (size.X - wide) / 2), bar.Min.Y + margin + down);
            var to = new Vector2(MathF.Round(from.X + wide), from.Y + length);
            // only what is in view: the line around our window isn't, and there its edge can be taken
            var (min, max) = (
                Vector2.Max(bar.Min, window->OuterRectClipped.Min),
                Vector2.Min(bar.Max, window->OuterRectClipped.Max)
            );
            Bars.Add(((from, to), (min, max)));
            var draw = (ImDrawListPtr)window->DrawList;
            draw.PushClipRect(min, max, false);
            draw.AddRectFilled(from, to, U32(on ? Up3 : Track), wide / 2);
            draw.PopClipRect();
        }
    }

    /// <summary>
    /// ImGui itself only takes the mouse in the middle of a scrollbar's room. Here all of it counts, and once it is
    /// held, ImGui goes on with it.
    /// </summary>
    private static unsafe void Take(
        ImGuiContext* context,
        ImGuiWindow* window,
        uint id,
        ImRect bar,
        float margin,
        float room,
        float down,
        float length
    )
    {
        var current = context->CurrentWindow;
        var before = context->ActiveId;
        var (hovered, held) = (false, false);
        context->CurrentWindow = window;
        ImGuiP.ButtonBehavior(bar, id, ref hovered, ref held, (ImGuiButtonFlags)ImGuiButtonFlagsPrivate.NoNavFocus);
        context->CurrentWindow = current;
        if (before == id || context->ActiveId != id)
            return;
        // As ImGui has it: the grip stays where it was taken, and on a press beside it, it comes to the mouse.
        var mouse = ImGui.GetIO().MousePos.Y - bar.Min.Y - margin;
        context->ScrollbarClickDeltaToGrabCenter =
            mouse < down || mouse > down + length ? 0 : (mouse - down - length / 2) / room;
    }

    // The same texts are drawn in every frame, so how wide they are, where they are cut and where their lines end is
    // worked out once for each font. Not for Dalamud's own while it stands in for the others.
    private sealed class Measured
    {
        public readonly Dictionary<string, float>[] Wides =
        [
            .. Enum.GetValues<Size>().SelectMany(_ => new Dictionary<string, float>[] { [], [] }),
        ];

        public readonly Dictionary<int, float>[] Steps =
        [
            .. Enum.GetValues<Size>().Select(_ => new Dictionary<int, float>()),
        ];

        public readonly Dictionary<(string, float, Size, bool), string> Cuts = [];
        public readonly Dictionary<(string, float, Size, bool), string[]> Lines = [];
        public readonly Dictionary<(string, float, int), string> Tops = [];
        public readonly Dictionary<Size, float> Digits = [];
        public (float, float, nint, float) Font;
    }

    // the windows, the small bar, and what is above the slider for the text size while that is dragged
    private static readonly Measured[] measurements = [new(), new(), new()];
    private static Measured measured = measurements[0];

    private static unsafe void UseMeasured(int which)
    {
        measured = measurements[which];
        var font = (U, fit, fontsReady ? (nint)fontSet!.Of(Size.Normal).Handle : 0, Letters);
        var count = 0;
        foreach (var w in measured.Wides)
            count += w.Count;
        if (measured.Font == font && count < 4000 && measured.Cuts.Count < 2000 && measured.Lines.Count < 500)
            return;
        measured.Font = font;
        foreach (var w in measured.Wides)
            w.Clear();
        foreach (var w in measured.Steps)
            w.Clear();
        measured.Digits.Clear();
        measured.Cuts.Clear();
        measured.Lines.Clear();
        measured.Tops.Clear();
    }

    public static float Wide(string text, Size size = Size.Normal, bool bold = false)
    {
        var wides = measured.Wides[2 * (int)size + (bold ? 1 : 0)];
        if (fontsReady && wides.TryGetValue(text, out var known))
            return known;
        using var _ = Use(size, text);
        var wide = LengthOf(text, size, bold);
        if (fontsReady)
            wides[text] = wide;
        return wide;
    }

    // The fonts have no bold, so the letters are drawn again beside themselves. In a title that is more than one pixel,
    // so there they are thickened downwards as well and stand a little further apart.
    private static float Thick(Size size) => Heavy(size) ? Of(size) * U * 0.08f : MathF.Max(1, Of(size) * U * 0.062f);

    private static bool Heavy(Size size) => Usual(size) >= 19;

    private static float Step(Rune r, Size size)
    {
        if (fontsReady && measured.Steps[(int)size].TryGetValue(r.Value, out var known))
            return known;
        var step = MathF.Round(ImGui.CalcTextSize(Letter(r)).X + (r.Value == ' ' ? 0 : Thick(size) * 0.45f));
        if (fontsReady)
            measured.Steps[(int)size][r.Value] = step;
        return step;
    }

    private static readonly string[] letters = new string[0x250];

    private static string Letter(Rune r) =>
        r.Value >= letters.Length ? r.ToString() : letters[r.Value] ??= r.ToString();

    // A text that ends in a running time, like "Call 12:34", or in what is left of one, like "4:32 left.". In many
    // fonts a 1 is narrower than a 0, so each digit gets as much room as the widest one, and nothing moves when they
    // change.
    private const string LeftOfIt = " left.";

    private static int TimeEnd(string text) =>
        text.Length - (text.EndsWith(LeftOfIt, StringComparison.Ordinal) ? LeftOfIt.Length : 0);

    private static bool EndsInTime(string text) =>
        TimeEnd(text) is > 3 and var end
        && text[end - 3] == ':'
        && char.IsAsciiDigit(text[end - 1])
        && char.IsAsciiDigit(text[end - 2])
        && char.IsAsciiDigit(text[end - 4]);

    private static int TimeStart(string text)
    {
        var i = TimeEnd(text);
        while (i > 0 && (char.IsAsciiDigit(text[i - 1]) || text[i - 1] == ':'))
            i--;
        return i;
    }

    private static float DigitWide(Size size)
    {
        if (fontsReady && measured.Digits.TryGetValue(size, out var known))
            return known;
        var most = 0f;
        for (var c = '0'; c <= '9'; c++)
            most = MathF.Max(most, ImGui.CalcTextSize(Letter(new(c))).X);
        most = MathF.Ceiling(most);
        if (fontsReady)
            measured.Digits[size] = most;
        return most;
    }

    /// <summary>
    /// How long a text is that ends in a time. With ink it is drawn as well.
    /// </summary>
    private static float TimedLine(string text, Size size, Vector2 at, uint? ink)
    {
        var (from, to) = (TimeStart(text), TimeEnd(text));
        var x = from == 0 ? 0 : MathF.Ceiling(ImGui.CalcTextSize(text[..from]).X);
        if (ink is { } all && from > 0)
            ImGui.GetWindowDrawList().AddText(at, all, text[..from]);
        foreach (var r in text.AsSpan(from, to - from).EnumerateRunes())
        {
            var own = ImGui.CalcTextSize(Letter(r)).X;
            var room = r.Value == ':' ? MathF.Ceiling(own) : DigitWide(size);
            if (ink is { } one)
                ImGui.GetWindowDrawList().AddText(new(at.X + x + MathF.Round((room - own) / 2), at.Y), one, Letter(r));
            x += room;
        }
        if (to == text.Length)
            return x;
        if (ink is { } rest)
            ImGui.GetWindowDrawList().AddText(new(at.X + x, at.Y), rest, LeftOfIt);
        return x + ImGui.CalcTextSize(LeftOfIt).X;
    }

    /// <summary>How long this is in the font that is in use.</summary>
    private static float LengthOf(string text, Size size, bool bold)
    {
        if (!bold || !Heavy(size))
            return (EndsInTime(text) ? TimedLine(text, size, default, null) : ImGui.CalcTextSize(text).X)
                + (bold ? Thick(size) : 0);
        var x = Thick(size);
        foreach (var r in text.EnumerateRunes())
            x += Step(r, size);
        return x;
    }

    /// <summary>One line in the font that is in use.</summary>
    private static unsafe void DrawLine(Vector2 at, uint ink, string text, Size size, bool bold)
    {
        var draw = ImGui.GetWindowDrawList();
        if (!bold)
        {
            if (EndsInTime(text))
                TimedLine(text, size, at, ink);
            else
                draw.AddText(at, ink, text);
            return;
        }
        var thick = Thick(size);
        uint Weaker(float part) => (ink & 0xFFFFFF) | ((uint)((ink >> 24) * part) << 24); // for a part of a pixel
        if (!Heavy(size))
        {
            var timed = EndsInTime(text);
            for (var i = 0; i <= (int)thick; i++)
                Again(i, ink);
            if (thick % 1 > 0.1f)
                Again((int)thick + 1, Weaker(thick % 1));
            return;

            void Again(int aside, uint with)
            {
                if (timed)
                    TimedLine(text, size, at + new Vector2(aside, 0), with);
                else
                    draw.AddText(at + new Vector2(aside, 0), with, text);
            }
        }
        // Letter by letter and each of them several times, so without a new string for every one.
        var down = MathF.Max(1, MathF.Round(thick / 3));
        var letter = stackalloc byte[4];
        foreach (var r in text.EnumerateRunes())
        {
            var end = letter + r.EncodeToUtf8(new(letter, 4));
            for (var i = 0; i <= (int)thick; i++)
                ImGuiNative.AddText(draw.Handle, at + new Vector2(i, 0), ink, letter, end);
            if (thick % 1 > 0.1f)
                ImGuiNative.AddText(draw.Handle, at + new Vector2((int)thick + 1, 0), Weaker(thick % 1), letter, end);
            for (var i = 0; i <= (int)thick; i++)
                ImGuiNative.AddText(draw.Handle, at + new Vector2(i, down), Weaker(0.45f), letter, end);
            at.X += Step(r, size);
        }
    }

    /// <summary>One line at this place.</summary>
    public static void Put(Vector2 at, string text, Vector4 color, Size size = Size.Normal, bool bold = false)
    {
        using var _ = Use(size, text);
        at.Y += MathF.Round((High(size) - ImGui.GetFontSize()) / 2);
        at.X = MathF.Round(at.X);
        DrawLine(at, U32(color), text, size, bold);
        if (Written != null)
            Wrote(text, at, new(LengthOf(text, size, bold), ImGui.GetFontSize()));
    }

    /// <summary>
    /// One line that ends in dots if it is wider than there is room. True if it was cut: then the whole text has to
    /// show on hover.
    /// </summary>
    public static bool PutCut(
        Vector2 at,
        float width,
        string text,
        Vector4 color,
        Size size = Size.Normal,
        bool bold = false
    )
    {
        var shown = Cut(text, width, size, bold);
        Put(at, shown, color, size, bold);
        return !ReferenceEquals(shown, text);
    }

    /// <summary>The same for a line that begins in another color: `first`, and right behind it `rest`.</summary>
    public static bool PutCut(
        Vector2 at,
        float width,
        string first,
        Vector4 firstColor,
        string rest,
        Vector4 color,
        Size size = Size.Small
    )
    {
        if (first != "" && PutCut(at, width, first, firstColor, size))
            return true;
        if (rest == "")
            return false;
        var used = Wide(first, size);
        return width - used < MathF.Min(Px(20), Wide(rest, size))
            || PutCut(at + new Vector2(used, 0), width - used, rest, color, size);
    }

    /// <summary>
    /// The same for letters with colors of their own, of which some aren't in <see cref="IdLetters"/>: as they are in
    /// the windows, with colors that go evenly from one to the other. The glow is made of copies all around that can
    /// hardly be seen.
    /// </summary>
    public static unsafe bool PutCut(Vector2 at, float width, Painted text, Size size)
    {
        var shown = Cut(text.Text, width, size, bold: true);
        using var _ = Use(size, text.Text);
        var (draw, high, (near, far)) = (ImGui.GetWindowDrawList(), ImGui.GetFontSize(), IdPainter.Shadows(text));
        at = new(MathF.Round(at.X), at.Y + MathF.Round((High(size) - high) / 2));
        var (first, wide) = (draw.VtxBuffer.Size, LengthOf(text.Text, size, bold: true));
        if (text.Glow > 0)
        {
            Around(far, 14, 1.8f);
            Around(far, 10, 0.9f);
            Around(near, 8, 1.5f);
            Around(near, 6, 0.7f);
        }
        DrawLine(at, U32(White), shown, size, bold: true);
        for (var i = first; i < draw.VtxBuffer.Size; i++)
        {
            var corner = draw.VtxBuffer.Data + i;
            var part = text.Down
                ? IdPainter.Down((corner->Pos.Y - at.Y) / high)
                : (corner->Pos.X - at.X) / MathF.Max(1, wide);
            var color = IdPainter.Between(text.Color, text.Into ?? text.Color, part);
            corner->Col = (corner->Col & 0xFF000000) | (ImGui.ColorConvertFloat4ToU32(new(color, 0)) & 0xFFFFFF);
        }
        if (Written != null)
            Wrote(shown, at, new(LengthOf(shown, size, bold: true), high));
        return !ReferenceEquals(shown, text.Text);

        void Around(IdPainter.Shadow shadow, int count, float reach)
        {
            var ink = U32(White with { W = shadow.Strength / 2 / count });
            for (var i = 0; i < count; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / count);
                DrawLine(at + new Vector2(cos, sin) * (shadow.Spread * U * reach), ink, shown, size, bold: false);
            }
        }
    }

    public static string Cut(string text, float width, Size size = Size.Normal, bool bold = false)
    {
        if (Wide(text, size, bold) <= width)
            return text;
        if (fontsReady && measured.Cuts.TryGetValue((text, width, size, bold), out var known))
            return known;
        using var _ = Use(size, text);
        var room = width - LengthOf("...", size, bold);
        var (fits, over) = (0, text.Length);
        while (over - fits > 1)
        {
            var half = (fits + over) / 2;
            if (LengthOf(text[..half], size, bold) <= room)
                fits = half;
            else
                over = half;
        }
        if (fits > 0 && char.IsHighSurrogate(text[fits - 1]))
            fits--;
        var cut = text.AsSpan(0, fits).TrimEnd().ToString() + "...";
        if (fontsReady)
            measured.Cuts[(text, width, size, bold)] = cut;
        return cut;
    }

    public static float WrappedHigh(string text, Size size, float width, bool bold = false)
    {
        if (text == "")
            return 0;
        using var _ = Use(size, text);
        return Lines(text, size, width, bold).Length * High(size);
    }

    /// <summary>
    /// The first lines of a text, with dots at the end, or the same text if it has no more than these.
    /// </summary>
    public static string Top(string text, int lines, float width)
    {
        if (fontsReady && measured.Tops.TryGetValue((text, width, lines), out var known))
            return known;
        using var _ = Use(Size.Normal, text);
        var all = Lines(text, Size.Normal, width, false);
        var top = text;
        if (all.Length > lines)
        {
            var last = all[lines - 1].TrimEnd(' ', '.');
            while (last != "" && LengthOf(last + "...", Size.Normal, false) > width)
                last = last[..^(char.IsLowSurrogate(last[^1]) ? 2 : 1)].TrimEnd(' ', '.');
            top = string.Join('\n', all.Take(lines - 1).Append(last + "..."));
        }
        return fontsReady ? measured.Tops[(text, width, lines)] = top : top;
    }

    /// <summary>The text in lines of this width, in the font that is in use.</summary>
    private static string[] Lines(string text, Size size, float width, bool bold)
    {
        if (fontsReady && measured.Lines.TryGetValue((text, width, size, bold), out var known))
            return known;
        var all = new List<string>();
        foreach (var part in text.Split('\n'))
        {
            var left = part;
            do
            {
                all.Add(FirstLine(left, width, size, bold));
                left = left[all[^1].Length..].TrimStart();
            } while (left != "");
        }
        return fontsReady ? measured.Lines[(text, width, size, bold)] = [.. all] : [.. all];
    }

    /// <summary>The width of a line that is easy to read: about 60 letters.</summary>
    private static float Readable => Txt(60 * 8.6f);

    /// <summary>
    /// A text of several lines at the cursor, which goes on below it. Width: 0 for one that is easy to read.
    /// </summary>
    public static void Words(
        string text,
        Vector4? color = null,
        Size size = Size.Normal,
        float width = 0,
        bool bold = false
    )
    {
        if (text == "")
            return;
        if (width <= 0)
            width = MathF.Min(Room, Readable);
        var at = ImGui.GetCursorScreenPos();
        var start = at;
        using (Use(size, text))
        {
            var ink = U32(color ?? Text);
            var (high, shift) = (High(size), MathF.Round((High(size) - ImGui.GetFontSize()) / 2));
            foreach (var line in Lines(text, size, width, bold))
            {
                DrawLine(at + new Vector2(0, shift), ink, line, size, bold);
                if (Written != null)
                    Wrote(line, at, new(LengthOf(line, size, bold), ImGui.GetFontSize()));
                at.Y += high;
            }
        }
        ImGui.Dummy(new(width, at.Y - start.Y));
    }

    /// <summary>As much of it as fits into one line, up to a space if there is one.</summary>
    private static string FirstLine(string text, float width, Size size = Size.Normal, bool bold = false) =>
        FirstLine(text, width, part => LengthOf(part, size, bold));

    internal static string FirstLine(string text, float width, Func<string, float> length)
    {
        if (length(text) <= width)
            return text;
        var end = 0;
        for (var next = text.IndexOf(' '); next >= 0; next = text.IndexOf(' ', next + 1))
        {
            if (length(text[..next]) > width)
                break;
            end = next;
        }
        if (end > 0)
            return text[..end];
        end = text.IndexOf(' ') is var space and > 0 ? space : text.Length;
        while (end > 1 && length(text[..end]) > width)
            end--;
        return text[..end];
    }

    public static void Title(string text) =>
        Words(text, Text, Wide(text, Size.Big, bold: true) > Room ? Size.Mid : Size.Big, Room, bold: true);

    /// <summary>A heading inside a page.</summary>
    public static void Heading(string text, bool first = false)
    {
        if (!first)
            Gap(24);
        Put(ImGui.GetCursorScreenPos(), text, Text, bold: true);
        ImGui.Dummy(new(Room, High(Size.Normal)));
        Gap(8);
    }

    /// <summary>What a box is about, at its top.</summary>
    public static void BoxHead(string text, Vector4? color = null)
    {
        Words(text, color, bold: true);
        Gap(4);
    }

    /// <summary>A sentence that begins with a few bold words.</summary>
    public static void Lead(string bold, string text, Size size = Size.Normal)
    {
        var (at, width, start) = (
            ImGui.GetCursorScreenPos(),
            MathF.Min(Room, Readable),
            Wide(bold + " ", size, bold: true)
        );
        // not even the first word fits beside the bold ones
        if (start + Wide(text[..(text.IndexOf(' ') is var space and > 0 ? space : text.Length)], size) > width)
        {
            Words(bold, size: size, width: width, bold: true);
            Words(text, size: size, width: width);
            return;
        }
        string first;
        using (Use(size, text))
            first = FirstLine(text, width - start, size);
        Put(at, bold, Text, size, bold: true);
        Put(at + new Vector2(start, 0), first, Text, size);
        ImGui.Dummy(new(width, High(size)));
        Words(text[first.Length..].TrimStart(), size: size, width: width);
    }

    /// <summary>
    /// A box to tick, for what the player has to say themselves. Its words count as the box. True when it is clicked.
    /// </summary>
    public static bool Tick(string id, string text, bool on)
    {
        var (at, draw, full, box, side) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), Room, Px(20), Px(12));
        var words = full - 2 * side - box - Px(10);
        var tall = WrappedHigh(text, Size.Normal, words);
        var size = new Vector2(full, MathF.Max(box, tall) + 2 * Px(10));
        var hit = Hit(id, size);
        draw.AddRectFilled(at, at + size, U32(ImGui.IsItemHovered() ? Up2 : Up), Px(8));
        var corner = at + new Vector2(side, (size.Y - box) / 2);
        draw.AddRectFilled(corner, corner + new Vector2(box), U32(on ? Gold : Win), Px(4));
        draw.AddRect(corner, corner + new Vector2(box), U32(on ? Gold : Dim), Px(4), ImDrawFlags.None, Px(1.5f));
        if (on)
            Icons.Draw(draw, Icon.Ok, corner + new Vector2(Px(1)), box - Px(2), OnGold, 3);
        ImGui.SetCursorScreenPos(at + new Vector2(side + box + Px(10), (size.Y - tall) / 2));
        Words(text, width: words);
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
        return hit;
    }

    /// <summary>
    /// The first of these that fits into this line: for a button or a link that has a shorter name, too.
    /// </summary>
    public static string Short(float width, params ReadOnlySpan<string> texts)
    {
        foreach (var t in texts)
            if (Wide(t) <= width)
                return t;
        return texts[^1];
    }

    public static void Hint(string text, Vector4? color = null) => Words(text, color ?? Dim, Size.Small);

    /// <summary>
    /// The same, with words in it that stand out. None of them may have a space in it, or it could end up in two lines.
    /// </summary>
    public static void HintWith(string text, params string[] strong) =>
        HintWith(text, MathF.Min(Room, Readable), strong);

    /// <summary>The same in so much room.</summary>
    public static void HintWith(string text, float width, params string[] strong)
    {
        var at = ImGui.GetCursorScreenPos();
        var start = at;
        using (Use(Size.Small, text))
        {
            var (high, shift) = (High(Size.Small), MathF.Round((High(Size.Small) - ImGui.GetFontSize()) / 2));
            foreach (var line in Lines(text, Size.Small, width, false))
            {
                var done = 0;

                void Upto(int end, bool stands)
                {
                    if (end > done)
                        DrawLine(
                            at + new Vector2(LengthOf(line[..done], Size.Small, false), shift),
                            U32(stands ? Text : Dim),
                            line[done..end],
                            Size.Small,
                            stands
                        );
                    done = end;
                }

                for (var i = 0; i < line.Length; i++)
                {
                    if (i > 0 && line[i - 1] != ' ')
                        continue;
                    if (
                        strong.FirstOrDefault(w =>
                            line.AsSpan(i).StartsWith(w)
                            && (i + w.Length == line.Length || !char.IsLetter(line[i + w.Length]))
                        )
                        is not { } word
                    )
                        continue;
                    Upto(i, false);
                    Upto(i + word.Length, true);
                }
                Upto(line.Length, false);
                if (Written != null)
                    Wrote(line, at, new(LengthOf(line, Size.Small, false), ImGui.GetFontSize()));
                at.Y += high;
            }
        }
        ImGui.Dummy(new(width, at.Y - start.Y));
    }

    /// <summary>
    /// Two columns with one line for each pair: a bold name, and what there is to say about it. If they don't fit
    /// beside each other, all of it is drawn smaller. The lines stay as far apart, or the page could need a scrollbar
    /// only because it has one.
    /// </summary>
    public static void Pairs(IReadOnlyList<(string Name, string About)> rows)
    {
        var (at, full, gap, between) = (ImGui.GetCursorScreenPos(), Room, Px(Narrow ? 8 : 12), Px(9));
        var step = High(Size.Small) + between;
        using (Use(Size.Small))
        {
            var (names, abouts) = (
                rows.Max(r => LengthOf(r.Name, Size.Small, true)),
                rows.Max(r => LengthOf(r.About, Size.Small, false))
            );
            var part = MathF.Min(1, MathF.Max(1, full - gap - 1) / (names + abouts));
            var (draw, font, size) = (ImGui.GetWindowDrawList(), ImGui.GetFont(), ImGui.GetFontSize() * part);

            void Cell(Vector2 place, string text, Vector4 color, bool bold)
            {
                place.Y += MathF.Round((High(Size.Small) - size) / 2);
                for (var i = 0; i <= (bold ? (int)MathF.Ceiling(Thick(Size.Small) * part) : 0); i++)
                    draw.AddText(font, size, place + new Vector2(i, 0), U32(color), text);
                if (Written != null)
                    Wrote(text, place, new(LengthOf(text, Size.Small, bold) * part, size));
            }

            for (var i = 0; i < rows.Count; i++)
            {
                Cell(at + new Vector2(0, i * step), rows[i].Name, Text, true);
                Cell(at + new Vector2(MathF.Ceiling(names * part) + gap, i * step), rows[i].About, Dim, false);
            }
        }
        ImGui.Dummy(new(full, step * rows.Count - between));
    }

    // ---- layout ----

    /// <summary>How wide something may be from here to the right edge, of the page or of the box around it.</summary>
    public static float Room => ImGui.GetContentRegionAvail().X - inset;

    public static void Gap(float design) => ImGui.Dummy(new(1, Px(design)));

    /// <summary>Stay on this line if something this wide still fits after a gap, otherwise go on below.</summary>
    public static void Beside(float width, float gap = 8)
    {
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - inset;
        if (ImGui.GetItemRectMax().X + Px(gap) + width <= right + 1)
            ImGui.SameLine(0, Px(gap));
        else
            Gap(gap);
    }

    private static float inset; // of the box around what is drawn

    /// <summary>A raised box around everything until <see cref="EndBox"/>. Not one inside another.</summary>
    /// <param name="bar">The colour of a line along its left side.</param>
    public static void Box(Vector4? outline = null, float below = 14, Vector4? bar = null)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        var pad = new Vector2(Px(16), Px(14));
        if (Tight)
            pad = new(Px(12));
        (boxAt, boxWide, boxLine, boxBar, boxPad, boxBelow) = (
            ImGui.GetCursorScreenPos(),
            Room,
            outline,
            bar,
            pad,
            below
        );
        inset = pad.X; // from here on
        ImGui.SetCursorScreenPos(boxAt + pad);
        ImGui.BeginGroup();
    }

    private static Vector2 boxAt;
    private static Vector2 boxPad;
    private static float boxWide;
    private static float boxBelow;
    private static Vector4? boxLine;
    private static Vector4? boxBar;

    public static void EndBox()
    {
        ImGui.EndGroup();
        var draw = ImGui.GetWindowDrawList();
        var end = new Vector2(boxAt.X + boxWide, ImGui.GetItemRectMax().Y + boxPad.Y);
        draw.ChannelsSetCurrent(0);
        if (boxBar is { } b)
            draw.AddRectFilled(boxAt, end, U32(b), Px(8));
        draw.AddRectFilled(boxBar == null ? boxAt : boxAt + new Vector2(Px(3), 0), end, U32(Up), Px(8));
        if (boxLine is { } c)
            draw.AddRect(boxAt, end, U32(c), Px(8));
        draw.ChannelsMerge();
        inset = 0;
        ImGui.SetCursorScreenPos(new(boxAt.X, end.Y));
        Gap(boxBelow);
    }

    /// <summary>
    /// A box with a few words at the left and its buttons at the right, or below them where there is little room. Gives
    /// the number of the button that was clicked, or -1.
    /// </summary>
    public static int Offer(
        string title,
        string text,
        (string Id, string Label, Kind Kind, bool Enabled)[] buttons,
        Vector4? bar = null
    )
    {
        Box(bar: bar);
        var gap = Px(8);
        var (at, full, wide) = (
            ImGui.GetCursorScreenPos(),
            Room,
            buttons.Sum(b => ButtonWide(b.Label)) + gap * Math.Max(0, buttons.Length - 1)
        );
        var beside = !Narrow && buttons.Length > 0;
        var words = beside ? full - wide - Px(16) : full;
        Words(title, width: words, bold: true);
        if (text != "")
            Words(text, Dim, Size.Small, words);
        var (end, clicked) = (ImGui.GetCursorScreenPos(), -1);
        if (beside)
            ImGui.SetCursorScreenPos(at + new Vector2(full - wide, MathF.Max(0, (end.Y - at.Y - Tall(38, 1)) / 2)));
        else if (buttons.Length > 0)
            Gap(10);
        for (var i = 0; i < buttons.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine(0, gap);
            if (Button(buttons[i].Id, buttons[i].Label, buttons[i].Kind, enabled: buttons[i].Enabled))
                clicked = i;
        }
        if (beside && ImGui.GetCursorScreenPos().Y < end.Y)
            ImGui.SetCursorScreenPos(end);
        EndBox();
        return clicked;
    }

    public static void Rule(Vector2 at, float width) =>
        ImGui.GetWindowDrawList().AddLine(at, at + new Vector2(width, 0), U32(Line));

    private static Vector2 after;

    /// <summary>
    /// A line of a page: what it is, with a hint below, and room for a control on the right, or below the words when
    /// the window is narrow. Leaves the cursor where the control goes and gives its width; <see cref="Done"/> comes
    /// after the control. Mark: a word with a check mark beside the title, for something that is so now.
    /// </summary>
    public static float Opt(
        string title,
        string hint,
        float width,
        float height = 38,
        bool fold = true,
        bool line = true,
        string mark = ""
    )
    {
        var (at, full, high) = (ImGui.GetCursorScreenPos(), Room, Px(height));
        var beside = mark == "" ? 0 : Wide(title) + Px(14 + 16 + 6) + Wide(mark);
        var below = fold && (full < Txt(430) || beside > full - width - Px(14));
        var words = below ? full : full - width - Px(14);
        var text = WrappedHigh(title, Size.Normal, words) + WrappedHigh(hint, Size.Small, words);
        var total = (below ? text + Px(8) + high : MathF.Max(text, high)) + Px(24);
        if (line)
            Rule(at, full);
        ImGui.Dummy(new(full, total));
        after = ImGui.GetCursorScreenPos();
        var y = at.Y + (below ? Px(12) : (total - text) / 2);
        ImGui.SetCursorScreenPos(new(at.X, y));
        Words(title, width: words);
        Words(hint, Dim, Size.Small, words);
        if (mark != "")
        {
            var check = new Vector2(at.X + Wide(title) + Px(14), y + (High(Size.Normal) - Px(16)) / 2);
            Icons.Draw(ImGui.GetWindowDrawList(), Icon.Ok, check, Px(16), Live);
            Put(new(check.X + Px(16 + 6), y), mark, Live);
        }
        ImGui.SetCursorScreenPos(
            below ? new(at.X, y + text + Px(8)) : new(at.X + full - width, at.Y + (total - high) / 2)
        );
        return below ? full : width;
    }

    /// <param name="below">Where what stands there ends, if it may take more than one line.</param>
    public static void Done(float below = float.MinValue) =>
        ImGui.SetCursorScreenPos(after with { Y = MathF.Max(after.Y, below) });

    /// <summary>
    /// The top of a page: its name, a sentence, and room for buttons on the right, or below when the window is too
    /// narrow for both. Leaves the cursor where the buttons go; <see cref="Done"/> comes after them. `instead`: draws
    /// something else where the sentence is, in so much room, and nothing below it moves. `look`: how the name of a
    /// venue or group looks.
    /// </summary>
    public static void Head(
        string title,
        string text,
        float buttons = 0,
        float gap = 0,
        Action<Vector2, float>? instead = null,
        NameLook? look = null
    )
    {
        var (at, full, size) = (ImGui.GetCursorScreenPos(), Room, Narrow ? Size.Mid : Size.Big);
        var below = buttons > 0 && full - buttons < Txt(110);
        var rows = buttons > full + 1 ? 2 : 1; // then Beside puts one of them on a line of its own
        var wide = full - (buttons > 0 && !below ? buttons + Px(12) : 0);
        var readable = MathF.Min(wide, Readable);
        var first = PlaceName.FirstLine(title, look, wide, size);
        var second = title[first.Length..].TrimStart(); // a name may need two lines
        var (big, words) = (
            High(size) * (second == "" ? 1 : 2),
            text == "" ? 0 : Px(4) + (Narrow ? High(Size.Small) : WrappedHigh(text, Size.Normal, readable))
        );
        var high =
            MathF.Max(
                big + words,
                below ? 0
                    : buttons > 0 ? Px(38)
                    : 0
            ) + (below ? Px(10) + rows * Px(38) + (rows - 1) * Px(8) : 0);
        ImGui.Dummy(new(full, high));
        Gap(
            gap > 0 ? gap
            : Narrow ? 10
            : 16
        );
        after = ImGui.GetCursorScreenPos();
        PlaceName.Put(at, wide, first, look, size);
        if (PlaceName.Put(at + new Vector2(0, High(size)), wide, second, look, size))
            TipHere(at, new(wide, big), title);
        if (text != "")
        {
            var line = at + new Vector2(0, big + Px(4));
            if (instead != null)
                instead(line, wide);
            else if (Narrow)
            {
                if (PutCut(line, wide, text, Dim, Size.Small))
                    TipHere(line, new(wide, High(Size.Small)), text);
            }
            else
            {
                ImGui.SetCursorScreenPos(line);
                Words(text, Dim, width: readable);
            }
        }
        ImGui.SetCursorScreenPos(
            below
                ? new(at.X, at.Y + big + words + Px(10))
                : new(at.X + full - buttons, at.Y + (Narrow ? MathF.Round((high - Px(38)) / 2) : 0))
        );
    }

    /// <summary>
    /// One line of a list, with a name and what there is to say about it below. In pixels of this screen.
    /// </summary>
    public static float RowHigh => Tall(61, 1, 1, 50);

    /// <summary>
    /// Lines of the same height below each other. Only those in view are drawn; a full zone has hundreds.
    /// </summary>
    public static void Rows(int count, Action<int, Vector2, float> draw, float high = 0)
    {
        if (count == 0)
            return;
        var (start, full, step) = (ImGui.GetCursorScreenPos(), Room, high > 0 ? high : RowHigh);
        var (top, bottom) = (
            ImGui.GetWindowPos().Y - start.Y,
            ImGui.GetWindowPos().Y + ImGui.GetWindowHeight() - start.Y
        );
        var (first, last) =
            Seen != null
                ? (0, count)
                : (Math.Clamp((int)(top / step), 0, count), Math.Clamp((int)(bottom / step) + 1, 0, count));
        for (var i = first; i < last; i++)
        {
            var at = start + new Vector2(0, i * step);
            Rule(at, full);
            draw(i, at, full);
        }
        if (last == count)
            Rule(start + new Vector2(0, count * step), full);
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new(full, count * step + 1));
    }

    /// <summary>
    /// Where something would land that the mouse carries: a little golden, with a dashed line around it. ImGui has no
    /// dashed lines, so each dash is drawn by itself.
    /// </summary>
    public static void Landing(Vector2 min, Vector2 max)
    {
        var (draw, round, dash) = (ImGui.GetWindowDrawList(), Px(8), Px(6));
        // a channel with many people in it is long, and most of it out of view
        var (above, below) = (draw.GetClipRectMin().Y - 2 * round, draw.GetClipRectMax().Y + 2 * round);
        (min, max) = (new(min.X + 1, MathF.Max(min.Y + 1, above)), new(max.X - 1, MathF.Min(max.Y - 1, below)));
        draw.AddRectFilled(min, max, U32(Gold with { W = 0.08f }), round);
        // Clockwise from the upper right corner: a quarter of a circle in each, and the sides are what lies between two
        // of them.
        var line = new List<Vector2>();
        for (var corner = 0; corner < 4; corner++)
        {
            var middle = new Vector2(
                corner is 0 or 1 ? max.X - round : min.X + round,
                corner is 1 or 2 ? max.Y - round : min.Y + round
            );
            for (var n = 0; n <= 6; n++)
            {
                var (sin, cos) = MathF.SinCos((corner - 1 + n / 6f) * MathF.PI / 2);
                line.Add(middle + new Vector2(cos, sin) * round);
            }
        }
        line.Add(line[0]);
        var (on, left, ink) = (true, dash, U32(Gold));
        for (var i = 1; i < line.Count; i++)
        {
            var (from, way) = (line[i - 1], Vector2.Distance(line[i - 1], line[i]));
            for (var gone = 0f; gone < way; )
            {
                var step = MathF.Min(left, way - gone);
                if (on)
                    draw.AddLine(
                        Vector2.Lerp(from, line[i], gone / way),
                        Vector2.Lerp(from, line[i], (gone + step) / way),
                        ink,
                        Px(2)
                    );
                (gone, left) = (gone + step, left - step);
                if (left <= 0)
                    (on, left) = (!on, dash);
            }
        }
    }

    /// <summary>
    /// The words of a line in <see cref="Rows"/>: a name that opens something, and what there is to say about it below.
    /// All of it can be clicked. What is cut off shows on hover. Marks: draws icons behind the name and gives back how
    /// much room they took. They are drawn before the line, because one may be a <see cref="LinkIcon"/>, and what comes
    /// first gets the click. Own: the custom ID of this player, which then stands there instead of the name. Look: how
    /// the name of a venue or group looks.
    /// </summary>
    public static bool Words2(
        string id,
        Vector2 at,
        float width,
        float high,
        string name,
        string more,
        bool arrow = true,
        Vector4? moreColor = null,
        Func<Vector2, float>? marks = null,
        float marksWide = 0,
        string tail = "",
        Vector4 tailColor = default,
        bool click = true,
        CustomId? own = null,
        string player = "",
        NameLook? look = null
    )
    {
        var two = High(Size.Normal) + (more == "" ? 0 : High(Size.Small));
        var y = at.Y + MathF.Round((high - two) / 2);
        var room = width - (arrow ? Px(5 + 15) : 0) - marksWide;
        var end =
            at.X + (own != null ? PersonName.Wide(player, own, most: room) : PlaceName.Wide(name, look, most: room));
        onLink = false;
        var behind = marks?.Invoke(new(end + Px(5), y)) ?? 0;
        ImGui.SetCursorScreenPos(at);
        var hit = Hit(id, new(width, high)) && click;
        var on = ImGui.IsItemHovered() && !onLink; // for ImGui the line is under the mouse as well
        var over = click && on;
        if (!click)
            Trace(id, false);
        var cut =
            own != null
                ? PersonName.Put(new(at.X, y), room, player, own, Text)
                : PlaceName.Put(new(at.X, y), room, name, look);
        if (over)
            ImGui
                .GetWindowDrawList()
                .AddLine(new(at.X, y + High(Size.Normal) - Px(3)), new(end, y + High(Size.Normal) - Px(3)), U32(Text));
        end += behind;
        if (arrow)
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Go,
                new(end + Px(5), y + (High(Size.Normal) - Px(15)) / 2),
                Px(15),
                over ? Gold : Dim
            );
        var cutBelow =
            more != "" && PutCut(new(at.X, y + High(Size.Normal)), width, more, moreColor ?? Dim, tail, tailColor);
        if (on && own != null)
            ShowTip(PersonName.Tip(player, own) + (cutBelow ? $"\n{more}{tail}" : ""));
        else if (on && (cut || cutBelow))
            ShowTip(more == "" ? name : $"{name}\n{more}{tail}");
        return hit;
    }

    private static bool onLink;

    /// <summary>
    /// An icon behind a name that leads somewhere by itself, in a line of this height. It is a control of its own: a
    /// click on it doesn't click or drag the line. The cursor stays where it was.
    /// </summary>
    public static bool LinkIcon(string id, Icon icon, Vector2 at, float high, Vector4 color, string tip)
    {
        var (before, tall, size) = (ImGui.GetCursorScreenPos(), MathF.Min(high, Px(27)), Px(19));
        ImGui.SetCursorScreenPos(new(at.X - Px(2), at.Y + MathF.Round((high - tall) / 2)));
        var hit = Hit(id, new(size + Px(4), tall));
        onLink = ImGui.IsItemHovered();
        Tip(tip);
        Icons.Draw(ImGui.GetWindowDrawList(), icon, at + new Vector2(0, MathF.Round((high - size) / 2)), size, color);
        ImGui.SetCursorScreenPos(before);
        return hit;
    }

    // ---- controls ----

    /// <summary>
    /// Something that was drawn in the last frame. Clip: the upper and lower edge of what is in view there. Of: what it
    /// was drawn in. On: whether it can be clicked.
    /// </summary>
    internal readonly record struct Spot(
        Vector2 Min,
        Vector2 Max,
        Vector2 Clip,
        Vector2 ClipMin,
        Vector2 ClipMax,
        nint Of,
        bool On = true
    );

    /// <summary>Test hook: every control by its id, and every text. Null in the game.</summary>
    internal static Dictionary<string, Spot>? Seen { get; set; }
    internal static List<(string Text, Spot At)>? Written { get; set; }

    /// <summary>Notes the last control for the window tests, by its id.</summary>
    public static void Trace(string id, bool on = true)
    {
        if (Seen != null)
            Seen[id] = Here(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), on);
    }

    /// <summary>Notes a text for the window tests that isn't drawn by <see cref="Put"/>.</summary>
    internal static void Wrote(string text, Vector2 at, Vector2 size) =>
        Written?.Add((text, Here(at, at + size, true)));

    private static unsafe Spot Here(Vector2 min, Vector2 max, bool on)
    {
        var draw = ImGui.GetWindowDrawList();
        var (from, to) = (draw.GetClipRectMin(), draw.GetClipRectMax());
        return new(min, max, new(from.Y, to.Y), from, to, (nint)draw.Handle, on);
    }

    /// <summary>The place for something to click. Nothing is drawn yet.</summary>
    public static bool Hit(string id, Vector2 size, bool enabled = true)
    {
        if (!enabled)
            ImGui.BeginDisabled();
        var hit = ImGui.InvisibleButton(id, Vector2.Max(size, Vector2.One));
        if (!enabled)
            ImGui.EndDisabled();
        Trace(id, enabled);
        return hit && enabled;
    }

    /// <summary>
    /// What shows when the mouse rests on the last thing drawn. Also on something that can't be clicked now, to say
    /// why.
    /// </summary>
    public static void Tip(string text)
    {
        if (text != "" && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ShowTip(text);
    }

    public static void TipHere(Vector2 at, Vector2 size, string text)
    {
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(at, at + size))
            ShowTip(text);
    }

    /// <summary>
    /// A menu is open. No tips show meanwhile, or they would lie over it.
    /// </summary>
    public static bool Hushed;

    public static void ShowTip(string text)
    {
        if (Hushed)
            return;
        BeginTip();
        Words(text, size: Size.Small, width: MathF.Min(Txt(298), Wide(text, Size.Small) + 1));
        EndTip();
    }

    public static void BeginTip(float side = 10, float above = 5)
    {
        zoomBeforeTip = Zoom;
        Zoomed(1); // also over the small bar, whatever its size
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(side), Px(above)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Px(6));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Px(6));
        beforeTip = palette;
        palette = palette.OnDark;
        ImGui.PushStyleColor(ImGuiCol.PopupBg, TipBack);
        ImGui.PushStyleColor(ImGuiCol.Border, Line);
        ImGui.BeginTooltip();
    }

    private static Palette beforeTip = World;
    private static float zoomBeforeTip = 1;

    public static void EndTip()
    {
        ImGui.EndTooltip();
        Zoomed(zoomBeforeTip);
        palette = beforeTip;
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
    }

    public static float ButtonWide(string text, Icon? icon = null) =>
        MathF.Ceiling(
            (text == "" ? 0 : Wide(text))
                + (icon == null ? 0 : Px(20))
                + (text != "" && icon != null ? Px(8) : 0)
                + Px(text == "" ? 18 : 28)
        );

    /// <summary>
    /// A button with words, an icon or both. Without words it is a square, and has no box then, as <see cref="Ico"/>,
    /// unless its color says what it does. Most: for a long name in it, how wide it may be.
    /// </summary>
    public static bool Button(
        string id,
        string text,
        Kind kind = Kind.Plain,
        Icon? icon = null,
        bool enabled = true,
        string tip = "",
        float width = 0,
        bool round = false,
        float high = 38,
        float most = float.MaxValue
    )
    {
        if (text == "" && icon is { } alone && kind is Kind.Plain or Kind.Bad)
            return Ico(id, alone, kind == Kind.Bad ? Red : Text, tip, high, high, enabled: enabled);
        var size = new Vector2(
            width > 0 ? width
                : text == "" ? Px(high)
                : MathF.Min(most, ButtonWide(text, icon)),
            Px(high)
        );
        var hit = Hit(id, size, enabled);
        Tip(tip);
        var (at, over, draw) = (ImGui.GetItemRectMin(), enabled && ImGui.IsItemHovered(), ImGui.GetWindowDrawList());
        var (back, ink) = kind switch
        {
            Kind.Go => (over ? GoldHover : Gold, OnGold),
            Kind.End => (over ? EndHover : End, White),
            Kind.Yes => (over ? YesHover : Yes, White),
            Kind.Call => (over ? Vector4.Lerp(Call, OnCall, 0.12f) : Call, OnCall),
            Kind.Bad => (over ? Up3 : Up2, over ? palette.OffHover : Off),
            _ => (over ? Up3 : Up2, Text),
        };
        if (!enabled)
            (back.W, ink.W) = (0.45f, 0.45f);
        draw.AddRectFilled(at, at + size, U32(back), round ? size.Y / 2 : Px(6));
        var shown = text == "" ? "" : Cut(text, size.X - Px(12) - (icon == null ? 0 : Px(28)));
        var wide =
            (text == "" ? 0 : Wide(shown)) + (icon == null ? 0 : Px(20)) + (text != "" && icon != null ? Px(8) : 0);
        var x = at.X + (size.X - wide) / 2;
        if (icon is { } picture)
        {
            Icons.Draw(
                draw,
                picture,
                new(x, at.Y + (size.Y - Px(20)) / 2),
                Px(20),
                ink,
                turn: kind == Kind.End && picture == Icon.Phone ? 0.75f * MathF.PI : 0
            );
            x += Px(28);
        }
        if (text != "")
            Put(
                new(x, at.Y + (size.Y - High(Size.Normal)) / 2),
                shown,
                ink,
                bold: kind is Kind.Go or Kind.End or Kind.Yes or Kind.Call
            );
        return hit;
    }

    /// <summary>As the red numbers show it.</summary>
    public static string UpTo9(int n) =>
        n > 9
            ? "9+"
            : n switch
            {
                1 => "1",
                2 => "2",
                3 => "3",
                _ => n.ToString(),
            };

    public static Vector2 NumberSize(string text) =>
        new Vector2(MathF.Max(Px(19), Wide(text, Size.Tiny, true) + Px(11)), MathF.Max(Px(19), High(Size.Tiny)));

    /// <summary>
    /// The red number: something waits for the player here. From, to: what it is cut out of, and the color behind that.
    /// Beside it nothing is painted, or a ring would be seen on a ground that lets the game through.
    /// </summary>
    public static void Number(Vector2 middle, string text, (Vector2 From, Vector2 To, Vector4 Behind)? outOf = null)
    {
        var (half, draw) = (NumberSize(text) / 2, ImGui.GetWindowDrawList());
        if (outOf is var (from, to, behind))
        {
            draw.PushClipRect(from, to, true);
            draw.AddRectFilled(
                middle - half - new Vector2(Px(2)),
                middle + half + new Vector2(Px(2)),
                U32(behind),
                half.Y + Px(2)
            );
            draw.PopClipRect();
        }
        draw.AddRectFilled(middle - half, middle + half, U32(Badge), half.Y);
        Put(middle - new Vector2(Wide(text, Size.Tiny, true), High(Size.Tiny)) / 2, text, White, Size.Tiny, bold: true);
    }

    /// <summary>The last thing drawn was clicked with the right button. Also if it can't be used now.</summary>
    public static bool RightClicked() =>
        ImGui.IsMouseClicked(ImGuiMouseButton.Right) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);

    /// <summary>The same for a whole line of a list.</summary>
    public static bool RightClicked(Vector2 at, Vector2 size) =>
        ImGui.IsMouseClicked(ImGuiMouseButton.Right)
        && ImGui.IsWindowHovered()
        && ImGui.IsMouseHoveringRect(at, at + size);

    /// <summary>
    /// An icon that can be clicked, without a box around it. Over: its color while the mouse is on it. Turn: by how
    /// much it is turned.
    /// </summary>
    public static bool Ico(
        string id,
        Icon icon,
        Vector4 color,
        string tip,
        float wide = 30,
        float high = 34,
        float size = 21,
        bool enabled = true,
        Vector4? over = null,
        float turn = 0
    )
    {
        var hit = Hit(id, new(Px(wide), Px(high)), enabled);
        Tip(tip);
        var at = ImGui.GetItemRectMin();
        if (!enabled)
            color.W *= 0.45f;
        else if (ImGui.IsItemHovered())
            color = over ?? color;
        else
            color.W *= 0.88f;
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            icon,
            at + new Vector2(Px(wide) - Px(size), Px(high) - Px(size)) / 2,
            Px(size),
            color,
            turn: turn
        );
        return hit;
    }

    /// <summary>Underlined words that lead somewhere.</summary>
    public static bool Link(string id, string text, Size size = Size.Small)
    {
        var wide = Wide(text, size);
        var hit = Hit(id, new(wide, High(size)));
        var at = ImGui.GetItemRectMin();
        Put(at, text, ImGui.IsItemHovered() ? LinkHover : Gold, size);
        ImGui
            .GetWindowDrawList()
            .AddLine(new(at.X, at.Y + High(size) - Px(2)), new(at.X + wide, at.Y + High(size) - Px(2)), U32(Gold));
        return hit;
    }

    /// <summary>
    /// A crossed-out microphone and crossed-out headphones, for somebody who hears nobody right now and can't talk
    /// either. As wide as <see cref="DeafWide"/>, or with only the headphones as <see cref="EarWide"/>. True while the
    /// mouse is on them.
    /// </summary>
    public static bool Deafened(string id, Vector2 at, float high, string tip = Texts.CantHear, bool onlyEar = false)
    {
        var (draw, size, wide) = (ImGui.GetWindowDrawList(), Px(19), onlyEar ? EarWide : DeafWide);
        var y = at.Y + MathF.Round((high - size) / 2);
        if (!onlyEar)
            Icons.Draw(draw, Icon.MicOff, new(at.X, y), size, Dim);
        Icons.Draw(draw, Icon.EarOff, new(at.X + wide - size, y), size, Dim);
        TipHere(at, new(wide, high), tip);
        if (Seen != null)
            Seen["deafened " + id] = Here(at, at + new Vector2(wide, high), false);
        return ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(at, at + new Vector2(wide, high));
    }

    public static float DeafWide => 2 * Px(19) + Px(3);
    public static float EarWide => Px(19);

    private static void Knob(Vector2 at, bool on)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + new Vector2(Px(44), Px(25)), U32(on ? SwitchOn : Track), Px(12.5f));
        var middle = at + new Vector2(Px(on ? 31.5f : 12.5f), Px(12.5f));
        Disc(middle, Px(9.5f), White);
        if (Shapes && on)
            Icons.Draw(draw, Icon.Ok, middle - new Vector2(Px(7)), Px(14), Yes, 3.5f);
    }

    /// <summary>
    /// The place for a line with a switch. Only the switch can be clicked, and a little around it. Whatever is asked
    /// about the last thing drawn, as if the mouse is on it, is about all of the line.
    /// </summary>
    /// <param name="knob">Where the switch is drawn.</param>
    private static bool HitSwitch(string id, Vector2 size, Vector2 knob, bool enabled = true)
    {
        var (at, more) = (ImGui.GetCursorScreenPos(), new Vector2(Px(6)));
        var (from, to) = (knob - more, knob + new Vector2(Px(44), Px(25)) + more);
        // the room of the scrollbar is its own, also while there is none
        to.X = MathF.Min(to.X, ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - ScrollbarRoom);
        var (line, place) = (new ImRect(at, at + Vector2.Max(size, Vector2.One)), new ImRect(from, to));
        var (item, hit, hovered, held) = (ImGui.GetID(id), false, false, false);
        if (!enabled)
            ImGui.BeginDisabled();
        ImGuiP.ItemSize(line);
        if (ImGuiP.ItemAdd(line, item, ref place))
            hit = ImGuiP.ButtonBehavior(place, item, ref hovered, ref held);
        if (!enabled)
            ImGui.EndDisabled();
        if (Seen != null)
            Seen[id] = Here(from, to, enabled);
        return hit && enabled;
    }

    /// <summary>A line with an on/off switch at its right end.</summary>
    public static bool Switch(string id, string title, bool on, string hint = "", bool enabled = true, string tip = "")
    {
        var (at, full) = (ImGui.GetCursorScreenPos(), Room);
        var words = full - Px(44 + 14);
        var text = WrappedHigh(title, Size.Normal, words) + WrappedHigh(hint, Size.Small, words);
        var total = MathF.Max(text, Px(25)) + Px(24);
        var knob = new Vector2(at.X + full - Px(44), at.Y + (total - Px(25)) / 2);
        var hit = HitSwitch(id, new(full, total), knob, enabled);
        Tip(tip);
        var next = ImGui.GetCursorScreenPos();
        Rule(at, full);
        ImGui.SetCursorScreenPos(new(at.X, at.Y + (total - text) / 2));
        Words(title, enabled ? Text : Dim, width: words);
        Words(hint, Dim, Size.Small, words);
        Knob(knob, on);
        ImGui.SetCursorScreenPos(next);
        return hit;
    }

    public static float SmallSwitchWide(string text) => Wide(text, Tool) + Px(10 + 44);

    public static float SmallSwitchHigh => MathF.Max(Px(25), High(Tool));

    /// <summary>What stands above a list is a little smaller in a narrow window.</summary>
    private static Size Tool => Narrow ? Size.Small : Size.Normal;

    /// <summary>Words and a switch, as wide as they are.</summary>
    public static bool SmallSwitch(string id, string text, bool on)
    {
        var (at, high) = (ImGui.GetCursorScreenPos(), SmallSwitchHigh);
        var knob = new Vector2(at.X + Wide(text, Tool) + Px(10), at.Y + (high - Px(25)) / 2);
        var hit = HitSwitch(id, new(SmallSwitchWide(text), high), knob);
        Put(new(at.X, at.Y + (high - High(Tool)) / 2), text, Text, Tool);
        Knob(knob, on);
        return hit;
    }

    public static float SegWide(params ReadOnlySpan<string> names)
    {
        var wide = 2 * Px(3); // rounded as in Seg, or the last one would go to a second line
        foreach (var n in names)
            wide += Wide(n, Tool) + 2 * Px(13);
        return MathF.Ceiling(wide);
    }

    private const float ShapeRoom = 16 + 5; // for the shape of a place before its name

    /// <summary>
    /// How much wider that makes each choice in <see cref="Seg"/>. They stand a little closer, or the words beside them
    /// would lose too much.
    /// </summary>
    public static float ShapeWide => Shapes ? Px(ShapeRoom - 10) : 0;

    /// <summary>
    /// How choices share one line, and how big their letters are in it: each gets the same room, with all of its words.
    /// If a long name needs more than that and may be cut (give), the others take what they need and it gets the rest.
    /// Mark: how much wider each is with a shape before its name. 0 if there is no room for them, because the words say
    /// more.
    /// </summary>
    private static Size Share(ReadOnlySpan<string> names, float room, int give, Span<float> wides, ref float mark)
    {
        var each = MathF.Floor(room / names.Length);
        for (var font = Size.Normal; ; font = font == Size.Normal ? Size.Small : Size.Tiny)
        {
            var (longest, needs) = (0f, 0f);
            for (var i = 0; i < names.Length; i++)
            {
                var words = Wide(names[i], font) + mark;
                longest = MathF.Max(longest, words);
                needs += wides[i] = words + Px(12);
            }
            var last = font == Size.Tiny;
            var rest = give < 0 ? 0 : room - (needs - wides[give]);
            var fit = longest <= each - Px(4);
            if (fit || (last && rest < Px(24) + mark))
            {
                if (!fit && mark > 0)
                {
                    mark = 0;
                    return Share(names, room, give, wides, ref mark);
                }
                wides.Fill(each);
                return font;
            }
            if (give < 0 || (!last && rest < MathF.Min(wides[give], Px(88) + mark)))
                continue;
            var more = MathF.Max(0, room - needs) / names.Length;
            wides[give] = MathF.Min(wides[give], rest);
            foreach (ref var wide in wides)
                wide = MathF.Floor(wide + more);
            return font;
        }
    }

    /// <summary>
    /// A few choices side by side, one of them on. Goes over several lines if it has to. Gives the one that was
    /// clicked, or -1. Off: one that can't be chosen now. Stretch: all in one line, see <see cref="Share"/>, and give
    /// is for that. Full: all of the words, if some of the names come cut already. They show when the mouse is on it.
    /// Places: which ones these are. In colorblind mode each has its shape before the name. Lit: one whose menu is
    /// open.
    /// </summary>
    public static int Seg(
        string id,
        ReadOnlySpan<string> names,
        int on,
        float width = 0,
        bool stretch = false,
        int off = -1,
        int give = -1,
        ReadOnlySpan<string> full = default,
        ReadOnlySpan<Slot> places = default,
        int lit = -1
    )
    {
        var (at, draw, picked) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), -1);
        SegMenu = -1;
        var (pad, high, most) = (Px(3), High(Size.Normal) + Px(stretch ? 8 : 10), width > 0 ? width : Room);
        Span<float> wides = stackalloc float[names.Length];
        var mark = places.IsEmpty || !Shapes ? 0 : Px(ShapeRoom);
        var (side, font) = (Px(13), stretch ? Share(names, most - 2 * pad, give, wides, ref mark) : Tool);
        var spot = at + new Vector2(pad);
        var wide = 0f;
        Span<Vector4> boxes = stackalloc Vector4[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var own = stretch ? wides[i] : Wide(names[i], font) + 2 * side + (mark > 0 ? ShapeWide : 0);
            if (spot.X + own > at.X + most - pad + 1 && spot.X > at.X + pad)
                spot = new(at.X + pad, spot.Y + high);
            boxes[i] = new(spot.X, spot.Y, own, high);
            spot.X += own;
            wide = MathF.Max(wide, spot.X - at.X + pad);
        }
        var size = new Vector2(wide, spot.Y + high + pad - at.Y);
        draw.AddRectFilled(at, at + size, U32(Nav), Px(7));
        for (var i = 0; i < names.Length; i++)
        {
            var corner = new Vector2(boxes[i].X, boxes[i].Y);
            var box = new Vector2(boxes[i].Z, boxes[i].W);
            ImGui.SetCursorScreenPos(corner);
            if (Hit($"{id}-{i}", box, i != off))
                picked = i;
            if (RightClicked())
                SegMenu = i;
            if (i == on || i == lit)
                draw.AddRectFilled(corner, corner + box, U32(Up2), Px(5));
            if (i == lit)
                draw.AddRect(corner, corner + box, U32(Gold), Px(5), ImDrawFlags.None, Px(1.5f));
            var (name, whole) = (Cut(names[i], box.X - Px(4) - mark, font), full.IsEmpty ? names[i] : full[i]);
            if (!ReferenceEquals(name, whole))
                Tip(whole);
            var ink = i == on || i == lit || ImGui.IsItemHovered() ? Text : Dim;
            if (i == off)
                ink.W *= 0.45f;
            var left = corner.X + (box.X - Wide(name, font) - mark) / 2;
            if (mark > 0)
                new Talking(places[i]).Shape(new(left + Px(8), corner.Y + box.Y / 2), 16);
            Put(new(left + mark, corner.Y + (box.Y - High(font)) / 2), name, ink, font);
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
        return picked;
    }

    /// <summary>Which choice of the last <see cref="Seg"/> was clicked with the right button, or -1.</summary>
    public static int SegMenu { get; private set; } = -1;

    /// <summary>The slider drawn last is being held, also when the mouse rests.</summary>
    public static bool SliderHeld { get; private set; }

    /// <summary>
    /// A slider with its value beside it. True while it is dragged. Done: it was let go, which is the moment to save.
    /// Arrows: whoever got to it with the keyboard moves it with the arrow keys, step by step.
    /// </summary>
    public static bool Slider(
        string id,
        ref float value,
        float min,
        float max,
        string text,
        float width,
        out bool done,
        float valueWide = 74,
        float high = 38,
        float step = 0,
        bool arrows = false
    )
    {
        var at = ImGui.GetCursorScreenPos();
        var size = new Vector2(width - Txt(valueWide) - (valueWide > 0 ? Px(12) : 0), Px(high));
        Hit(id, size);
        var (knob, changed) = (Px(8), false);
        if (arrows && ImGui.GetIO().NavVisible && ImGui.IsItemFocused())
        {
            var way =
                ImGui.IsKeyPressed(ImGuiKey.LeftArrow) ? -1
                : ImGui.IsKeyPressed(ImGuiKey.RightArrow) ? 1
                : 0;
            var next = Math.Clamp(value + way * step, min, max);
            (changed, value, SliderHeld) = (next != value, next, false);
        }
        else if (SliderHeld = ImGui.IsItemActive())
        {
            var next =
                min + Math.Clamp((ImGui.GetIO().MousePos.X - at.X - knob) / (size.X - 2 * knob), 0, 1) * (max - min);
            if (step > 0)
                next = Math.Clamp(MathF.Round(next / step) * step, min, max);
            changed = next != value;
            value = next;
        }
        done = ImGui.IsItemDeactivated();
        var draw = ImGui.GetWindowDrawList();
        var y = at.Y + size.Y / 2;
        var x = at.X + knob + (size.X - 2 * knob) * Math.Clamp((value - min) / (max - min), 0, 1);
        draw.AddRectFilled(new(at.X, y - Px(3)), new(at.X + size.X, y + Px(3)), U32(Track), Px(3));
        draw.AddRectFilled(new(at.X, y - Px(3)), new(x, y + Px(3)), U32(Gold), Px(3));
        Disc(new(x, y), knob, ImGui.IsItemHovered() || ImGui.IsItemActive() ? GoldHover : Gold);
        if (valueWide > 0)
        {
            ImGui.SameLine(0, 0);
            var wide = Wide(text);
            Put(new(at.X + width - wide, at.Y + (size.Y - High(Size.Normal)) / 2), text, Dim);
            ImGui.Dummy(new(width - size.X, size.Y));
        }
        return changed;
    }

    /// <summary>A line of a page with a slider.</summary>
    public static bool SliderLine(
        string id,
        string title,
        ref float value,
        float min,
        float max,
        string text,
        out bool done,
        string hint = "",
        float step = 0
    )
    {
        var width = Opt(title, hint, Px(270));
        var changed = Slider(id, ref value, min, max, text, width, out done, step: step);
        Done();
        return changed;
    }

    /// <summary>The line for the text size: between a small A and a big one, with a mark at each step.</summary>
    public static bool LetterLine(
        string id,
        string title,
        ref float percent,
        float min,
        float max,
        float step,
        out bool done
    )
    {
        var (width, at, draw) = (Opt(title, "", Px(310)), ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList());
        var (small, big, value) = (Nearest(14), Nearest(24), Wide("150%"));
        void A(float x, Size size) => Put(new(x, at.Y + (Px(38) - High(size)) / 2), "A", Text, size);
        A(at.X, small);
        var left = at.X + Wide("A", small) + Px(12);
        var right = at.X + width - value - Px(14) - Wide("A", big) - Px(12);
        for (var n = 0; n <= (max - min) / step + 0.5f; n++)
        {
            var x = MathF.Round(left + Px(8) + (right - left - 2 * Px(8)) * n * step / (max - min));
            draw.AddLine(new(x, at.Y + Px(19 + 9)), new(x, at.Y + Px(19 + 13)), U32(Dim));
        }
        ImGui.SetCursorScreenPos(new(left, at.Y));
        var changed = Slider(id, ref percent, min, max, "", right - left, out done, 0, step: step);
        A(right + Px(12), big);
        var shown = $"{percent:F0}%";
        Put(new(at.X + width - Wide(shown), at.Y + (Px(38) - High(Size.Normal)) / 2), shown, Dim);
        Done();
        return changed;
    }

    public static float TileHigh => Px(2 * 5 + 74 + 7) + High(Size.Small);

    /// <summary>
    /// A small picture of the window in the colours of this theme, with its name. All of it can be clicked.
    /// </summary>
    public static bool Tile(string id, ThemeName theme, bool on, float width)
    {
        var (shown, size, draw) = (Palette.All[(int)theme], new Vector2(width, TileHigh), ImGui.GetWindowDrawList());
        var hit = Hit(id, size);
        var at = ImGui.GetItemRectMin();
        if (on || ImGui.IsItemHovered())
            draw.AddRect(
                at + new Vector2(Px(1)),
                at + size - new Vector2(Px(1)),
                U32(on ? Gold : Line),
                Px(9),
                ImDrawFlags.None,
                Px(2)
            );
        var (from, to) = (at + new Vector2(Px(5)), at + new Vector2(width - Px(5), Px(5 + 74)));
        var (left, inner) = (from.X + MathF.Round((to.X - from.X) * 0.26f), from.Y + Px(12));
        draw.AddRectFilled(from, to, U32(shown.Nav), Px(6));
        draw.AddRectFilled(new(left, inner), new(to.X, to.Y - Px(14)), U32(shown.Win));
        if (shown.Selected is { } title)
            draw.AddRectFilled(from, new(to.X, inner), U32(title), Px(6), ImDrawFlags.RoundCornersTop);
        var (x, y, room) = (left + Px(8), inner + Px(7), to.X - left - Px(16));
        draw.AddRectFilled(new(x, y), new(x + room * 0.58f, y + Px(5)), U32(shown.Text), Px(3));
        draw.AddRectFilled(new(x, y + Px(10)), new(x + room * 0.82f, y + Px(15)), U32(shown.Dim), Px(3));
        draw.AddRectFilled(new(x, y + Px(20)), new(x + room * 0.34f, y + Px(29)), U32(shown.Gold), Px(3));
        Disc(new(from.X + Px(10.5f), to.Y - Px(7)), Px(4.5f), shown.Live);
        draw.AddRect(from, to, U32(shown.Line), Px(6));
        var name = Cut(shown.Name, width - Px(4), Size.Small);
        Put(new(at.X + (width - Wide(name, Size.Small)) / 2, to.Y + Px(5)), name, Text, Size.Small);
        return hit;
    }

    public static string Yalms(float v) => v is >= 0.5f and < 1.5f ? "1 yalm" : $"{v:F0} yalms";

    public static string Percent(float v) => $"{v * 100:F0}%";

    public static string Seconds(float v) =>
        MathF.Round(v * 2) / 2 is 1 ? "1 second" : $"{MathF.Round(v * 2) / 2:0.#} seconds";

    /// <summary>
    /// A level with a gold line where the voice has to get to, or without one. In colorblind mode there is a tick
    /// behind it while the voice gets there.
    /// </summary>
    public static void Meter(float level, float mark, Vector4? color = null)
    {
        var (at, size, draw) = (ImGui.GetCursorScreenPos(), new Vector2(Room, Px(14)), ImGui.GetWindowDrawList());
        ImGui.Dummy(size);
        if (Shapes && mark > 0)
        {
            size.X -= Px(24); // all the time, so that the bar stays as long as it is
            if (level >= mark)
                Icons.Draw(draw, Icon.Ok, at + new Vector2(size.X + Px(6), Px(-2)), Px(18), Live, 3);
        }
        draw.AddRectFilled(at, at + size, U32(Nav), Px(7));
        var wide = size.X * Math.Clamp(level, 0, 1);
        if (wide > Px(4))
            draw.AddRectFilled(at, at + size with { X = wide }, U32(color ?? (level >= mark ? Live : Dim)), Px(7));
        if (mark <= 0)
            return;
        var x = at.X + size.X * Math.Clamp(mark, 0, 1);
        draw.AddRectFilled(new(x - Px(1.5f), at.Y), new(x + Px(1.5f), at.Y + size.Y), U32(Gold));
    }

    /// <summary>A list to pick from. Gives the index picked, or -1.</summary>
    public static int Pick(string id, IReadOnlyList<string> options, string current, float width)
    {
        using var _ = Use(Size.Normal, current);
        ImGui.PushStyleVar(
            ImGuiStyleVar.FramePadding,
            new Vector2(Px(10), MathF.Round((Px(38) - ImGui.GetFontSize()) / 2))
        );
        ImGui.SetNextItemWidth(width);
        var (picked, at) = (-1, ImGui.GetCursorScreenPos());
        // for the list, and it has to be set before that opens
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(5)));
        var open = ImGui.BeginCombo(
            "##" + id,
            Cut(current, width - Px(40)),
            ImGuiComboFlags.HeightLarge | ImGuiComboFlags.NoArrowButton
        );
        ImGui.PopStyleVar(2);
        if (!open)
        {
            Trace(id);
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Go,
                at + new Vector2(width - Px(26), Px(11)),
                Px(16),
                Dim,
                turn: MathF.PI / 2
            );
            return -1;
        }
        var item = Tall(32, 1);
        for (var i = 0; i < options.Count; i++)
        {
            var spot = ImGui.GetCursorScreenPos();
            var wide = MathF.Max(ImGui.GetContentRegionAvail().X, Wide(options[i]) + Px(20));
            if (ImGui.Selectable("##" + i, options[i] == current, ImGuiSelectableFlags.None, new(wide, item)))
                picked = i;
            if (Seen != null)
                Trace("pick " + options[i]);
            Put(spot + new Vector2(Px(10), (item - High(Size.Normal)) / 2), options[i], Text);
        }
        ImGui.EndCombo();
        return picked;
    }

    /// <summary>
    /// A list in which several things can be ticked. True while it is open: what is in it comes then, and <see
    /// cref="EndTicks"/> after that. It stays open until somebody clicks beside it or presses Escape.
    /// </summary>
    public static bool Ticks(string id, string current, float width)
    {
        using var _ = Use(Size.Normal, current);
        var (at, shown) = (ImGui.GetCursorScreenPos(), Cut(current, width - Px(40)));
        if (Seen != null)
            Seen[id] = Here(at, at + new Vector2(width, Px(38)), true);
        ImGui.PushStyleVar(
            ImGuiStyleVar.FramePadding,
            new Vector2(Px(10), MathF.Round((Px(38) - ImGui.GetFontSize()) / 2))
        );
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(5)));
        ImGui.SetNextItemWidth(width);
        var open = ImGui.BeginCombo("##" + id, shown, ImGuiComboFlags.HeightLargest | ImGuiComboFlags.NoArrowButton);
        ImGui.PopStyleVar(2);
        if (open)
        {
            ticksAt = ImGui.GetFrameCount();
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                ImGui.CloseCurrentPopup();
            return true;
        }
        if (!ReferenceEquals(shown, current))
            Tip(current);
        Icons.Draw(
            ImGui.GetWindowDrawList(),
            Icon.Go,
            at + new Vector2(width - Px(26), Px(11)),
            Px(16),
            Dim,
            turn: MathF.PI / 2
        );
        return false;
    }

    public static void EndTicks() => ImGui.EndCombo();

    private static int ticksAt = -1;

    /// <summary>Such a list is open. Escape closes that, and not the box it is in as well.</summary>
    public static bool TicksOpen => ticksAt == ImGui.GetFrameCount();

    /// <summary>Looks like a closed list to pick from, and opens something else. True when it was clicked.</summary>
    public static bool ListField(string id, string text, float width)
    {
        using var _ = Use(Size.Normal, text);
        var (at, size, draw) = (ImGui.GetCursorScreenPos(), new Vector2(width, Px(38)), ImGui.GetWindowDrawList());
        var hit = Hit(id, size);
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(ImGuiCol.FrameBg), Px(6));
        draw.AddRect(at, at + size, ImGui.GetColorU32(ImGuiCol.Border), Px(6));
        if (PutCut(at + new Vector2(Px(10), (size.Y - High(Size.Normal)) / 2), width - Px(40), text, Text))
            Tip(text);
        Icons.Draw(draw, Icon.Go, at + new Vector2(width - Px(26), Px(11)), Px(16), Dim, turn: MathF.PI / 2);
        return hit;
    }

    /// <summary>A line of a page with a list to pick from.</summary>
    public static int PickLine(string id, string title, IReadOnlyList<string> options, string current, string hint = "")
    {
        var width = Opt(title, hint, Px(230));
        var picked = Pick(id, options, current, width);
        Done();
        return picked;
    }

    public static bool Input(
        string id,
        string hint,
        ref string value,
        int most,
        float width,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None
    )
    {
        using var _ = Use(Size.Normal, value);
        ImGui.PushStyleVar(
            ImGuiStyleVar.FramePadding,
            new Vector2(Px(10), MathF.Round((Px(38) - ImGui.GetFontSize()) / 2))
        );
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputTextWithHint("##" + id, hint, ref value, most, flags);
        ImGui.PopStyleVar();
        Trace(id);
        return changed;
    }

    /// <summary>
    /// A field and a button that belongs to it. True if the button, or Enter in the field, was pressed with something
    /// typed. Empty: also with nothing typed, for a caller that then says what is missing.
    /// </summary>
    public static bool Ask(
        string id,
        string hint,
        ref string value,
        int most,
        string button,
        bool enabled = true,
        Kind kind = Kind.Go,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None,
        string buttonId = "",
        bool empty = false
    )
    {
        var full = Room;
        var (wide, below) = (ButtonWide(button), full < Txt(300));
        var field = below ? full : full - wide - Px(8);
        var enter = Input(id, hint, ref value, most, field, flags | ImGuiInputTextFlags.EnterReturnsTrue);
        if (below)
            Gap(8);
        else
            ImGui.SameLine(0, Px(8));
        enabled &= empty || value.Trim() != "";
        return Button(buttonId == "" ? id + "-go" : buttonId, button, kind, enabled: enabled) || (enter && enabled);
    }

    private static (string Id, long At) asked;

    public static bool Asking(string id) => asked.Id == id && Environment.TickCount64 - asked.At < 4000;

    /// <summary>As if that button had been pressed once, by something else that needs the same question.</summary>
    public static void AskFirst(string id) => asked = (id, Environment.TickCount64);

    /// <summary>
    /// As wide as the longer text, so that the second click finds the button where the first one did.
    /// </summary>
    public static float TwiceWide(string text, string question) => MathF.Max(ButtonWide(text), ButtonWide(question));

    /// <summary>
    /// For something that can't simply be undone: the first press asks, the second within four seconds does it.
    /// </summary>
    public static bool Twice(
        string id,
        string text,
        string question,
        Kind kind = Kind.Bad,
        bool enabled = true,
        float width = 0
    )
    {
        var asking = Asking(id);
        if (
            !Button(
                id,
                asking ? question : text,
                asking ? Kind.End : kind,
                enabled: enabled,
                width: width > 0 ? width : MathF.Min(Room, TwiceWide(text, question))
            )
        )
            return false;
        asked = asking ? ("", 0) : (id, Environment.TickCount64);
        return asking;
    }

    // ---- circles ----

    private static readonly Vector2[][] corners = new Vector2[65][];

    private static Vector2[] Corners(int n) =>
        corners[n] ??= [
            .. Enumerable
                .Range(0, n)
                .Select(i => new Vector2(MathF.Cos(i * MathF.Tau / n), MathF.Sin(i * MathF.Tau / n))),
        ];

    private static ReadOnlySpan<Vector2> Around(Span<Vector2> points, Vector2 middle, float radius)
    {
        var unit = Corners(points.Length);
        for (var i = 0; i < points.Length; i++)
            points[i] = middle + unit[i] * radius;
        return points;
    }

    /// <summary>So many corners that no edge is more than a tenth of a pixel away from the circle.</summary>
    private static int Enough(float radius) => Math.Clamp((int)MathF.Ceiling(7 * MathF.Sqrt(radius)), 12, 64);

    /// <summary>
    /// A filled circle. ImGui's own works out its corners anew every time, and there are many circles.
    /// </summary>
    public static void Disc(Vector2 middle, float radius, Vector4 color)
    {
        var points = Around(stackalloc Vector2[Enough(radius)], middle, radius);
        ImGui
            .GetWindowDrawList()
            .AddConvexPolyFilled(ref MemoryMarshal.GetReference(points), points.Length, U32(color));
    }

    /// <summary>
    /// The ground around a dot that lies on the edge of something round. Only as far as that goes: beside it the ground
    /// may let the game through, and this doesn't.
    /// </summary>
    public static void CutOut(Vector2 dot, float radius, Vector2 middle, float edge, Vector4 ground)
    {
        Span<Vector2> points = stackalloc Vector2[Enough(radius)];
        Around(points, dot, radius);
        edge += 1; // its smooth edge as well
        foreach (ref var p in points)
            if (Vector2.Distance(p, middle) is var far && far > edge)
                p = middle + (p - middle) * (edge / far);
        ImGui
            .GetWindowDrawList()
            .AddConvexPolyFilled(ref MemoryMarshal.GetReference(points), points.Length, U32(ground));
    }

    /// <summary>A ring between these two distances from the middle.</summary>
    public static void Hoop(Vector2 middle, float from, float to, Vector4 color)
    {
        var points = Around(stackalloc Vector2[Enough(to)], middle, (from + to) / 2);
        ImGui
            .GetWindowDrawList()
            .AddPolyline(
                ref MemoryMarshal.GetReference(points),
                points.Length,
                U32(color),
                ImDrawFlags.Closed,
                to - from
            );
    }

    // ---- people ----

    private static readonly Dictionary<string, (string Letters, Vector4 Color)> bubbles = [];

    public static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0
            ? "?"
            : (parts.Length == 1 ? parts[0][..1] : $"{parts[0][0]}{parts[1][0]}").ToUpperInvariant();
    }

    /// <summary>
    /// For letters that belong to a picture and stay as big as they are, whatever text size the player likes: the font
    /// that is closest to it right now.
    /// </summary>
    public static Size Nearest(float design)
    {
        var best = Size.Small;
        foreach (var size in sizes)
            if (size != Size.Logo && MathF.Abs(Of(size) - design) < MathF.Abs(Of(best) - design))
                best = size;
        return best;
    }

    /// <summary>
    /// The part of a picture that fills a place of this shape: as much of it as possible, from its middle.
    /// </summary>
    public static (Vector2 From, Vector2 To) Cover(float width, float height, Vector2 place)
    {
        var share = place / new Vector2(width, height);
        share /= MathF.Max(share.X, share.Y);
        return ((Vector2.One - share) / 2, (Vector2.One + share) / 2);
    }

    /// <summary>
    /// The dot for somebody's status, or for whether anybody is inside. In colorblind mode do not disturb has a bar
    /// across it, and where nobody is only the edge is left.
    /// </summary>
    public static void Status(Vector2 middle, float radius, Vector4 color)
    {
        if (Shapes && (color == Away || color == Idle))
        {
            Hoop(middle, radius * 0.55f, radius, color);
            return;
        }
        Disc(middle, radius, color);
        if (!Shapes || color != Busy)
            return;
        var half = new Vector2(radius * 0.6f, MathF.Max(1, radius * 0.22f));
        ImGui.GetWindowDrawList().AddRectFilled(middle - half, middle + half, U32(White), half.Y);
    }

    /// <summary>
    /// A round bubble with initials, or with a picture and the part of it to show. Dot: their status at its edge. Ring:
    /// where they talk. Behind: what the dot is cut out of.
    /// </summary>
    public static void Bubble(
        Vector2 middle,
        float size,
        string name,
        Vector4? dot = null,
        Talking? ring = null,
        Vector4? behind = null,
        (Texture Texture, Vector2 From, Vector2 To)? picture = null
    )
    {
        var radius = Px(size) / 2f;
        if (ring is { Color: var ringColor })
        {
            Hoop(middle, radius + Px(4), radius + Px(7), ringColor with { W = 0.15f });
            Hoop(middle, radius + Px(2), radius + Px(4), ringColor);
        }
        if (picture is var (texture, from, to))
            ImGui
                .GetWindowDrawList()
                .AddImageRounded(
                    texture.Id,
                    middle - new Vector2(radius),
                    middle + new Vector2(radius),
                    from,
                    to,
                    U32(White),
                    radius
                );
        else
            PutInitials(middle, size, name, radius);
        // at the lower right, or above that if there is a dot already
        ring?.Shape(middle + new Vector2(0.78f * radius, (dot == null ? 0.78f : -0.78f) * radius));
        if (dot is not { } dotColor)
            return;
        var at = middle + new Vector2(radius - Px(5.5f));
        CutOut(at, Px(6.5f), middle, ring == null ? radius : radius + Px(7), behind ?? Win);
        Status(at, Px(4.5f), dotColor);
    }

    /// <summary>The initials on the color that belongs to the name.</summary>
    private static void PutInitials(Vector2 middle, float size, string name, float radius)
    {
        if (!bubbles.TryGetValue(name, out var known))
        {
            if (bubbles.Count > 4000)
                bubbles.Clear();
            bubbles[name] = known = (Initials(name), ColorOf(name));
        }
        Disc(middle, radius, known.Color);
        var letters = known.Letters;
        var kind = Nearest(
            size > 60 ? 30
            : size < 30 ? 11
            : 14
        );
        Put(middle - new Vector2(Wide(letters, kind, true), High(kind)) / 2, letters, White, kind, bold: true);
    }
}
