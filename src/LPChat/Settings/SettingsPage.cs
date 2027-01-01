// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The settings, in sections, each for one question that a player comes with.
/// </summary>
internal sealed class SettingsPage(Shared shared, Ringer ringer, Action<Action<string>> chooseFile, Action setUpAgain)
{
    private static readonly (string Id, string Name, string About)[] sections =
    [
        ("mic", "Microphone and keys", "Choose your mic, test it, set your talk keys"),
        ("dist", "Distance and focus", "How far you hear, and how fast voices fade"),
        ("who", "Who you hear", "Everyone or people you know, joining automatically, blocked list"),
        ("pty", "Party", "Joining automatically, lowering other voices"),
        ("call", "Calls and ringtone", "Do not disturb, ringtone, who can call you"),
        ("scr", "On your screen", "Theme, text size, small window, icons over heads"),
        ("adv", "Privacy", "Your consent, and the version you have"),
        ("about", "About", "The version you have"),
        ("cmd", "Commands", "Everything you can type in chat"),
        (SupportPage.Section, "Support LPChat", "Tips and supporter perks"),
    ];

    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private readonly DataBox dataBox = new(shared);
    private readonly SupportPage support = new(shared);
    private bool testing;

    public KeyPicker Keys { get; } = new(shared);

    /// <summary>What is on screen comes from the server.</summary>
    public bool NeedsServer => shared is { Page: Page.Settings, Section: SupportPage.Section };

    /// <summary>The page is closed: it stops waiting for a key and ends the microphone test.</summary>
    public void Hidden()
    {
        Keys.Stop();
        Test(false);
        support.Hidden();
    }

    private void Test(bool on)
    {
        if (testing == on)
            return;
        voice.SetMicTest(testing = on);
    }

    public void Draw(VoiceStatus status)
    {
        if (testing && !status.MicTest)
            testing = false; // the device failed, or somebody logged out
        if (shared.Section != "mic")
        {
            Keys.Stop();
            Test(false);
        }
        if (shared.Section != SupportPage.Section)
            support.Hidden();
        if (sections.FirstOrDefault(section => section.Id == shared.Section) is { Id: { } id, Name: var name })
        {
            if (CommunityPage.Back("all-settings", "All settings"))
            {
                shared.Go(Page.Settings);
                return;
            }
            Theme.Title(name);
            Theme.Gap(14);
            switch (id)
            {
                case "mic":
                    Mic(status);
                    break;
                case "dist":
                    Distance();
                    break;
                case "who":
                    Hearing();
                    break;
                case "pty":
                    Party();
                    break;
                case "call":
                    Calls();
                    break;
                case "scr":
                    OnScreen();
                    break;
                case "adv":
                    Privacy();
                    break;
                case "about":
                    About();
                    break;
                case "cmd":
                    Commands();
                    break;
                case SupportPage.Section:
                    support.Draw(status);
                    break;
            }
            return;
        }
        Theme.Title("Settings");
        Theme.Gap(14);
        Theme.Rows(sections.Length, (i, at, full) =>
        {
            if (
                Theme.Words2(
                    "section-" + sections[i].Id,
                    at + new Vector2(Theme.Px(2), Theme.Px(4)),
                    full - Theme.Px(30),
                    Theme.RowHigh - Theme.Px(8),
                    sections[i].Name,
                    sections[i].About,
                    arrow: false
                )
            )
                shared.Go(Page.Settings, sections[i].Id);
            Icons.Draw(
                ImGui.GetWindowDrawList(),
                Icon.Go,
                at + new Vector2(full - Theme.Px(24), (Theme.RowHigh - Theme.Px(20)) / 2),
                Theme.Px(20),
                Theme.Dim
            );
        });
        Theme.Gap(16);
        if (Theme.Button("setup-again", "Run the setup again"))
            setUpAgain();
    }

    // ---- lines ----

    private void Level(string id, string title, float value, Action<float> set, string hint = "", float most = 1)
    {
        if (Theme.SliderLine(id, title, ref value, 0, most, Theme.Percent(value), out var done, hint))
            set(value);
        if (done)
            shared.Save();
    }

    private void Yalms(
        string id,
        string title,
        float value,
        Action<float> set,
        float least = 1,
        float most = 30,
        string hint = "",
        float? shown = null
    )
    {
        value = Math.Clamp(value, least, most);
        if (Theme.SliderLine(id, title, ref value, least, most, Theme.Yalms(shown ?? value), out var done, hint))
            set(MathF.Round(value));
        if (done)
            shared.Save();
    }

    // ---- microphone and keys ----

    internal static readonly (TransmitMode Mode, string Name, string About)[] Modes =
    [
        (TransmitMode.PushToTalk, "Push to talk", "Your mic is on only while you hold the key or the mic button."),
        (TransmitMode.Toggle, "Toggle", "Press once to turn your mic on, again to turn it off."),
        (
            TransmitMode.AlwaysOn,
            "Always on",
            "Your mic stays on until you turn it off. It comes back by itself after a lost connection."
        ),
        (TransmitMode.AlwaysOff, "Always off", "You only listen. Your mic is never opened, except for the test above."),
    ];

    private void Mic(VoiceStatus status)
    {
        Theme.Box();
        Theme.BoxHead("Check your mic");
        Theme.Words("Talk normally. The bar should pass the gold line. Anything quieter isn't sent.", Theme.Dim);
        Theme.Gap(12);
        Theme.Meter(status.MicTest ? status.MicLevel : 0, settings.ActivationThreshold);
        Theme.Gap(6);
        var threshold = settings.ActivationThreshold;
        if (Theme.Slider("sensitivity", ref threshold, 0, 0.6f, Theme.Percent(threshold), Theme.Room, out var set, 52))
            settings.ActivationThreshold = threshold;
        if (set)
            shared.Save();
        Theme.Gap(6);
        if (
            Theme.Button(
                "mic-test",
                status.MicTest ? "Stop the test" : "Test my mic",
                status.MicTest ? Kind.Bad : Kind.Go,
                Icon.Mic
            )
        )
            Test(!testing);
        var echo = status.PartyInfo.EchoTest ? "Echo test: on" : "Echo test";
        Theme.Beside(Theme.ButtonWide(echo, status.PartyInfo.EchoTest ? Icon.Ok : null));
        if (
            Theme.Button(
                "echo",
                echo,
                icon: status.PartyInfo.EchoTest ? Icon.Ok : null,
                tip: "Hear yourself through the server, a second later. Your real party isn't in it."
            )
        )
            voice.SetEchoTest(!status.PartyInfo.EchoTest);
        Theme.Gap(6);
        Theme.Hint(
            status.MicTest
                ? "You hear exactly what others would hear. Nobody else does. Use headphones."
                : "The test plays your own voice back to you, so use headphones."
        );
        Theme.EndBox();
        shared.Devices.Line("Microphone", true);
        shared.Devices.Line("Speakers", false);
        Theme.Opt(
            "Can you hear us?",
            "Plays a short sound on the speakers above.",
            Theme.ButtonWide("Play a test sound", Icon.Volume)
        );
        if (Theme.Button("test-sound", "Play a test sound", icon: Icon.Volume))
            voice.PlayTestTone();
        Theme.Done();
        if (Theme.Link("refresh-devices", "Something missing? Refresh the lists"))
            shared.Devices.Refresh();
        Theme.Gap(12);
        if (Theme.Switch("noise", "Reduce background noise", settings.NoiseSuppression, "Fans, keyboards and hum."))
            shared.Set(() => settings.NoiseSuppression = !settings.NoiseSuppression);
        Level("mic-volume", "Mic volume", settings.MicVolume, v => settings.MicVolume = v, most: 2);

        Theme.Heading("How you talk");
        var names = Modes.Select(m => m.Name).ToArray();
        var on = Array.FindIndex(Modes, m => m.Mode == settings.Mode);
        if (Theme.Seg("mode", names, on) is >= 0 and var picked)
            shared.Change(() => settings.Mode = Modes[picked].Mode);
        Theme.Gap(6);
        Theme.Words(Modes[Math.Max(0, on)].About, Theme.Dim);
        Theme.Gap(12);
        if (settings.Mode != TransmitMode.AlwaysOff)
        {
            if (settings.OneKey)
                Keys.Row(
                    KeySlot.Near,
                    "Talk",
                    "Talks to the place picked at the bottom of the window.",
                    removable: true
                );
            else
            {
                Keys.Row(KeySlot.Near, "Talk to nearby", removable: true);
                Keys.Row(KeySlot.Channel, "Talk to your venue or group", removable: true);
                Keys.Row(KeySlot.Party, "Talk to party", removable: true);
                Keys.Row(KeySlot.Call, "Talk in a call", removable: true);
            }
            Keys.Row(KeySlot.Announce, "Announce in a venue", "For owners, staff and DJs.", removable: true);
        }
        Keys.Row(KeySlot.Music, "Mute music on or off", removable: true);
        if (settings.Mode != TransmitMode.AlwaysOff)
        {
            KeyPicker.Late(settings);
            if (
                Theme.Switch(
                    "separate-keys",
                    "Use separate keys",
                    !settings.OneKey,
                    "One key each for nearby, venue or group, party and calls."
                )
            )
                Keys.Separate(settings.OneKey);
            Theme.Hint(
                $"{(settings.Mode == TransmitMode.PushToTalk ? "Until you let go, the same people hear you, whatever else you press. " : "")}Mouse buttons and combos like Ctrl + T work too. Keys only work while the game is in front. The game sees them too, so pick ones it doesn't use."
            );
            Theme.Gap(12);
        }
        if (settings.Mode == TransmitMode.PushToTalk)
        {
            float tail = settings.PttTailMs;
            if (
                Theme.SliderLine(
                    "release-delay",
                    "Keep your mic on after you let go",
                    ref tail,
                    0,
                    500,
                    $"{tail:F0} ms",
                    out var done,
                    "So the end of your last word isn't cut off."
                )
            )
                settings.PttTailMs = (int)tail;
            if (done)
                shared.Save();
        }
        // short names where there is little room. The line above says the rest
        string[][] lengths = [newAreaNames, ["On", "Off", "No change"], ["On", "Off", "Same"]];
        var rules = lengths.FirstOrDefault(n => Theme.SegWide(n) <= Theme.Room, lengths[^1]);
        var who = settings.Mode is TransmitMode.Toggle or TransmitMode.AlwaysOn
            ? "Your"
            : "With Toggle or Always on, your"; // push to talk has nothing that could stay on
        Theme.Opt(
            "When you change places",
            who
                + (
                    settings.NewArea switch
                    {
                        NewAreaMic.DefaultOn => " mic turns on",
                        NewAreaMic.KeepLastState => " mic stays as it was",
                        _ => " mic turns off",
                    }
                )
                + " in a new area, party, venue or group.",
            Theme.SegWide(rules)
        );
        var chosen = Array.IndexOf(newAreaRules, settings.NewArea);
        if (Theme.Seg("new-area-mic", rules, chosen, Theme.SegWide(rules)) is >= 0 and var rule)
            shared.Set(() => settings.NewArea = newAreaRules[rule]);
        Theme.Done();
        if (Texts.InDuties(settings) is { } note)
            Theme.HintWith(note, Theme.Room, "In", "duties:");
    }

    // ---- commands ----

    /// <summary>All chat commands, in their short form unless another plugin has that one.</summary>
    private void Commands()
    {
        Theme.HintWith(
            $"Type these in chat, or put them in a game macro for your hotbar or controller.{(shared.ShortCommand ? $" {ChatCommands.Long} works too." : "")}",
            ChatCommands.Long
        );
        Theme.Gap(12);
        Theme.Pairs([.. Actions.Words.Select(w => ($"{shared.Command} {w.Word}".TrimEnd(), w.About))]);
    }

    // ---- distance and focus ----

    private static readonly string[] outsides = ["Silent", "Quiet", "Half"]; // as VoiceSettings.Outsides

    private void Distance()
    {
        shared.Ring.Page(Environment.TickCount64); // shows the ring on the floor in the game
        var below = Picture();
        ImGui.PushClipRect(below.Min, below.Max, true); // what scrolls is neither seen nor clicked behind the picture
        Theme.Gap(8);
        Theme.Hint(
            $"{(settings.Proximity ? "Dotted line: the farthest you can hear." : "You hear the whole area.")}{(settings.Earmuffs ? $" {Texts.Rings.Inner} ring: full volume ends. {Texts.Rings.Outer} ring: the fade ends." : "")}{(settings.Proximity || settings.Earmuffs ? $" You see {(settings.Earmuffs ? "these" : "it")} on the ground in the game while this page is open." : "")}"
        );
        Theme.Gap(14);
        if (settings.Proximity)
            Yalms(
                "range",
                "How far you hear",
                settings.MaxDistance,
                v => settings.MaxDistance = v,
                10,
                80,
                "Only people within this distance hear you, or are heard."
            );
        Level("floor-muffle", "Muffle from other floors and rooms", settings.FloorMuffle, v =>
            settings.FloorMuffle = v
        );
        if (
            Theme.Switch(
                "whole-area",
                "Hear the whole area",
                !settings.Proximity,
                "Everyone your game shows hears you, at any distance. People farther away than that never do."
            )
        )
            shared.Set(() => settings.Proximity = !settings.Proximity);
        Theme.Heading("Focus");
        if (
            Theme.Switch(
                "focus",
                "Turn on focus",
                settings.Earmuffs,
                "People close to you stay clear. Sound from farther away gets quieter. Party, calls and groups don't change."
            )
        )
            shared.Set(() => settings.Earmuffs = !settings.Earmuffs);
        if (settings.Earmuffs)
        {
            Yalms("focus-distance", "Full volume within", settings.EarmuffDistance, v => settings.EarmuffDistance = v);
            Yalms(
                "focus-fade",
                "Fades out by",
                settings.EarmuffFalloff,
                v => settings.EarmuffFalloff = v,
                shown: FocusZone.Of(settings).End // where the fade ends, as in the picture
            );
            var most = Theme.SegWide(outsides);
            var wide = Theme.Opt("Volume outside", "", most);
            var outside = Array.IndexOf(VoiceSettings.Outsides, settings.EarmuffOutside);
            // with large letters in a narrow window they get smaller, so that all three stay in one row
            if (
                Theme.Seg("focus-outside", outsides, outside, MathF.Min(wide, most), stretch: most > wide)
                is >= 0
                    and var picked
            )
                shared.Set(() => settings.EarmuffOutside = VoiceSettings.Outsides[picked]);
            Theme.Done();
            if (Theme.Switch("focus-ring", "Always show the ring on the floor", settings.EarmuffRingAlways))
                shared.Set(() => settings.EarmuffRingAlways = !settings.EarmuffRingAlways);
        }
        Theme.Gap(12);
        Theme.Hint("Your party is never affected, and others hear you as before.");
        ImGui.PopClipRect();
    }

    /// <summary>
    /// The rings stay at the top while the rest of the page scrolls, so they are seen moving with every slider. In a
    /// low window they are smaller, and where too little room would be left for the rest they scroll away with it.
    /// Gives the part of the page where the rest is.
    /// </summary>
    private (Vector2 Min, Vector2 Max) Picture()
    {
        var (page, size, at) = (ImGui.GetWindowPos(), ImGui.GetWindowSize(), ImGui.GetCursorScreenPos());
        var top = page.Y + ImGui.GetCursorStartPos().Y + ImGui.GetScrollY(); // of what is in the page
        var most = MathF.Floor(size.Y * 0.4f);
        var under = Theme.Px(10);
        if (page.Y + size.Y - top - most - under < Theme.Txt(120))
        {
            ZoneMap.Draw(settings, Theme.Room, settings.Earmuffs);
            return (page, page + size);
        }
        ImGui.SetCursorScreenPos(at with { Y = MathF.Max(at.Y, top) });
        ZoneMap.Draw(settings, Theme.Room, settings.Earmuffs, most);
        var (high, line) = (ImGui.GetItemRectSize().Y + under, ImGui.GetItemRectMax().Y + under);
        Theme.Rule(new(page.X, line), size.X);
        ImGui.SetCursorScreenPos(at with { Y = at.Y + high });
        return (new(page.X, line + 1), page + size);
    }

    // ---- who you hear ----

    private void Hearing()
    {
        var wide = Theme.SegWide("Everyone", "People I know");
        Theme.Opt(
            "People near you",
            settings.KnownOnly ? "Only friends, Free Company, contacts and party." : "Anyone near you who uses LPChat.",
            wide
        );
        if (Theme.Seg("known", ["Everyone", "People I know"], settings.KnownOnly ? 1 : 0, wide) is >= 0 and var known)
            shared.Set(() => settings.KnownOnly = known == 1);
        Theme.Done();
        if (
            Theme.Switch(
                "auto-join",
                "Join nearby voice automatically",
                settings.AutoJoinMap,
                $"When you enter an area. {Texts.MicThere(settings)}"
            )
        )
            shared.Set(() => settings.AutoJoinMap = !settings.AutoJoinMap);
        if (Theme.Switch("goofy", "Goofy mode", settings.GoofyMode == true, Texts.GoofyMode))
            shared.Change(() => settings.GoofyMode = settings.GoofyMode != true);
        if (settings.GoofyMode == true)
        {
            var delay = Math.Clamp(settings.MuteDeadDelay, 0, DeadMute.MaxDelay);
            if (
                Theme.SliderLine(
                    "mute-dead-after",
                    "Dead players go quiet after",
                    ref delay,
                    0,
                    DeadMute.MaxDelay,
                    Theme.Seconds(delay),
                    out var set
                )
            )
                settings.MuteDeadDelay = MathF.Round(delay * 2) / 2;
            if (set)
                shared.Save();
            if (
                Theme.Switch(
                    "never-mute-party",
                    "Never mute my party",
                    settings.NeverMuteParty,
                    "You hear them when they're dead, too."
                )
            )
                shared.Set(() => settings.NeverMuteParty = !settings.NeverMuteParty);
        }
        Theme.Heading("Blocked people");
        var blocked = voice.BlockedPeople;
        if (blocked.Count == 0)
            Theme.Words("Nobody. To block someone, click their name.", Theme.Dim);
        foreach (var (player, before) in blocked)
        {
            var (at, full, high) = (ImGui.GetCursorScreenPos(), Theme.Room, Theme.RowHigh);
            var size = Theme.Narrow ? 36 : 40;
            var (button, left) = (Theme.ButtonWide("Unblock"), Theme.Px(size + 10));
            var (look, was) = (voice.BlockedLook(player), before == "" ? "" : $"Blocked as {Who.Full(before)}");
            var own = shared.IdOf(look);
            Theme.Rule(at, full);
            ImGui.Dummy(new(full, high));
            var after = ImGui.GetCursorScreenPos();
            Face.Draw(shared, at + new Vector2(Theme.Px(size) / 2f, high / 2), size, player, look);
            if (
                Theme.Words2(
                    "blocked " + player,
                    at + new Vector2(left, Theme.Px(4)),
                    full - left - button - Theme.Px(10),
                    high - Theme.Px(8),
                    Who.Full(player),
                    own == null ? was
                        : was == "" ? Who.Full(player)
                        : $"{Who.Full(player)} \u00b7 {was}",
                    own: own,
                    player: player
                )
            )
                shared.Card.Show(player);
            ImGui.SetCursorScreenPos(at + new Vector2(full - button, (high - Theme.Px(38)) / 2));
            if (Theme.Button("unblock " + player, "Unblock"))
            {
                voice.SetBlocked(player, false);
                shared.Save();
            }
            ImGui.SetCursorScreenPos(after);
        }
    }

    // ---- party ----

    private void Party()
    {
        if (Theme.Switch("auto-party", "Join party voice automatically", settings.AutoJoinParty))
            shared.Change(() => settings.AutoJoinParty = !settings.AutoJoinParty);
        if (
            Theme.Switch(
                "lower-area",
                "Lower other voices when party talks",
                settings.LowerArea,
                "Nearby and channel voices, not music or announcements."
            )
        )
            shared.Set(() => settings.LowerArea = !settings.LowerArea);
        if (settings.LowerArea)
            Level("lower-area-to", "Lower them to", settings.LowerAreaTo, v => settings.LowerAreaTo = v);
        Theme.Gap(12);
        Theme.Hint(
            "You only talk with people whose game shows you in their party, too.",
            Theme.Gold
        );
    }

    // ---- calls ----

    private static readonly string[] callChoices = ["Contacts only", "Contacts and party", "Nobody"];

    private void Calls()
    {
        if (Theme.Switch("dnd", "Do not disturb", settings.DoNotDisturb, Texts.DoNotDisturb))
            shared.Actions.DoNotDisturb();
        if (
            Theme.Switch(
                "calls-in-duties",
                "Let calls ring in duties",
                settings.CallsInDuties,
                "Off: they go to your missed calls until the duty ends."
            )
        )
            shared.Set(() => settings.CallsInDuties = !settings.CallsInDuties);
        var file = string.IsNullOrEmpty(settings.RingFile) ? null : System.IO.Path.GetFileName(settings.RingFile);
        var (play, choose, back) = (
            MathF.Max(Theme.ButtonWide("Play"), Theme.ButtonWide("Stop")),
            Theme.ButtonWide("Use your own file"),
            Theme.ButtonWide("Use linkpearl")
        );
        Theme.Opt(
            "Ringtone",
            file ?? "Linkpearl",
            play + Theme.Px(8) + choose + (file == null ? 0 : Theme.Px(8) + back)
        );
        if (Theme.Button("ringtone-play", ringer.Previewing ? "Stop" : "Play", width: play))
            ringer.Preview(!ringer.Previewing);
        Theme.Beside(choose);
        if (
            Theme.Button(
                "ringtone-file",
                "Use your own file",
                tip: "mp3, wav and most others, the first 30 seconds of it. It stays on this PC, and only you hear it."
            )
        )
            chooseFile(path => shared.Set(() => settings.RingFile = path));
        if (file != null)
        {
            Theme.Beside(back);
            if (Theme.Button("ringtone-linkpearl", "Use linkpearl"))
                shared.Set(() => settings.RingFile = null);
        }
        Theme.Done();
        if (file != null && ringer.BadFile)
            Warn("That file can't be played" + (ringer.ChatSound ? "." : ", so the linkpearl rings instead."));
        if (ringer.ChatSound)
            Warn(
                "The linkpearl's sound can't be read from the game right now, so a chat sound rings instead. How loud it is follows the game's sound settings."
            );

        void Warn(string text)
        {
            Theme.Gap(6);
            Theme.Hint(text, Theme.Gold);
            Theme.Gap(6);
        }

        Level("ringtone-volume", "Ringtone volume", settings.RingVolume, v => settings.RingVolume = v);
        if (
            Theme.PickLine("allow-calls", "Who can call you", callChoices, callChoices[(int)settings.AllowCalls])
            is >= 0
                and var who
        )
            shared.Set(() => settings.AllowCalls = (AllowCalls)who);
        if (
            Theme.Switch(
                "stranger-invites",
                "Invites from strangers",
                settings.StrangerInvites,
                "When off, only friends, Free Company, contacts and party can invite you."
            )
        )
            shared.Set(() => settings.StrangerInvites = !settings.StrangerInvites);
        Theme.Gap(12);
        Theme.Hint(
            "In cutscenes calls never ring and go to your missed calls. Nobody is told that you're in a duty or a cutscene: to the caller it looks as if nobody answers."
        );
    }

    // ---- on your screen ----

    private static readonly string[] sideChoices = ["Right side", "Left side"];
    private static readonly string[] ownIconChoices = ["Always", "When I talk", "Never"];

    // in the order on the page. Their numbers are what is saved
    private static readonly NewAreaMic[] newAreaRules =
    [
        NewAreaMic.DefaultOn,
        NewAreaMic.DefaultOff,
        NewAreaMic.KeepLastState,
    ];

    private static readonly string[] newAreaNames = ["Turn it on", "Turn it off", "No change"];

    private float? heldLetters; // the text size before the player took its slider
    private float? sliderTop;

    /// <summary>
    /// While the slider for the text size is held, all that is above it keeps its size. Otherwise the slider would move
    /// away from under the mouse with every step.
    /// </summary>
    public void Above()
    {
        if (heldLetters is { } before)
            Theme.Relettered(before);
    }

    private void Looks()
    {
        Theme.Rule(ImGui.GetCursorScreenPos(), Theme.Room);
        Theme.Gap(12);
        Theme.Words("Theme");
        Theme.Gap(8);
        var (names, at, full, gap) = (
            Enum.GetValues<ThemeName>()[..Palette.All.Length],
            ImGui.GetCursorScreenPos(),
            Theme.Room,
            Theme.Px(10)
        );
        var each = full < Theme.Px(460) ? 2 : 3;
        var (wide, high) = (MathF.Floor((full - (each - 1) * gap) / each), Theme.TileHigh + gap);
        for (var i = 0; i < names.Length; i++)
        {
            ImGui.SetCursorScreenPos(at + new Vector2(i % each * (wide + gap), i / each * high));
            if (Theme.Tile("theme-" + names[i], names[i], settings.Theme == names[i], wide))
                shared.Set(() => settings.Theme = names[i]);
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(full, (names.Length + each - 1) / each * high - gap));
        Theme.Gap(14);

        var (row, percent, now) = (ImGui.GetCursorScreenPos().Y, (float)settings.TextSize, Theme.Letters);
        if (
            Theme.LetterLine(
                "text-size",
                "Text size",
                ref percent,
                VoiceSettings.SmallestText,
                VoiceSettings.BiggestText,
                10,
                out var done
            )
        )
            settings.TextSize = (int)percent;
        if (Theme.SliderHeld)
        {
            heldLetters ??= now;
            sliderTop = row;
            Theme.Resize();
            Theme.Relettered(settings.TextSize / 100f);
        }
        else if (heldLetters != null)
            heldLetters = null; // from the next frame on the rest follows
        else if (sliderTop is { } was)
        {
            ImGui.SetScrollY(ImGui.GetScrollY() + row - was); // and the slider stays where it was let go
            sliderTop = null;
        }
        if (done)
            shared.Save();

        var opacity = Theme.Opacity(settings.SeeThrough);
        if (Theme.SliderLine("opacity", "Opacity", ref opacity, 80, 100, $"{opacity:0.#}%", out done, step: 1))
            settings.SeeThrough = Theme.SeeThroughOf(opacity);
        if (done)
            shared.Save();
        if (
            Theme.Switch(
                "colorblind",
                "Colorblind mode",
                settings.Colorblind,
                "Safer colors, and a small shape for each kind of voice."
            )
        )
            shared.Set(() => settings.Colorblind = !settings.Colorblind);
    }

    private void OnScreen()
    {
        Looks();
        shared.Place();
        if (Theme.Switch("head-icons", "Mic icon over other people", settings.HeadIcons, Texts.IconColors))
            shared.Set(() => settings.HeadIcons = !settings.HeadIcons);
        var own = settings.OwnIcon ?? OwnMicIcon.Always;
        Theme.Opt(
            "Mic icon over my own head",
            own switch
            {
                OwnMicIcon.Talking => "Pops up while you talk.",
                OwnMicIcon.Never => "You never see your own.",
                _ => "Also shows when your mic is off.",
            },
            Theme.SegWide(ownIconChoices)
        );
        if (Theme.Seg("own-icon", ownIconChoices, (int)own, Theme.SegWide(ownIconChoices)) is >= 0 and var when)
            shared.Set(() => settings.OwnIcon = (OwnMicIcon)when);
        Theme.Done();
        if (settings.HeadIcons || own != OwnMicIcon.Never)
        {
            var (size, height, aside) = ((float)settings.HeadIconSize, settings.HeadIconHeight, settings.HeadIconSide);
            if (Theme.SliderLine("icon-size", "Icon size", ref size, 50, 200, $"{size:F0}%", out var done, step: 5))
                settings.HeadIconSize = (int)size;
            if (done)
                shared.Save();
            if (Theme.SliderLine("icon-height", "Icon height", ref height, -3, 6, $"{height:+0.0;-0.0;0}", out done))
                settings.HeadIconHeight = MathF.Round(height * 2) / 2;
            if (done)
                shared.Save();
            if (
                Theme.SliderLine(
                    "icon-side",
                    "Icon left or right",
                    ref aside,
                    -6,
                    6,
                    aside == 0 ? "Middle" : $"{(aside < 0 ? "Left" : "Right")} {MathF.Abs(aside):0.#}",
                    out done
                )
            )
                settings.HeadIconSide = MathF.Round(aside * 2) / 2;
            if (done)
                shared.Save();
        }
        if (
            Theme.PickLine(
                "party-side",
                "Party list buttons",
                sideChoices,
                sideChoices[settings.PartyButtonsLeft ? 1 : 0]
            )
            is >= 0
                and var side
        )
            shared.Set(() => settings.PartyButtonsLeft = side == 1);
        float bar = settings.SmallBarSize;
        if (
            Theme.SliderLine(
                "small-size",
                "Small window size",
                ref bar,
                VoiceSettings.SmallestBar,
                VoiceSettings.BiggestBar,
                $"{bar:F0}%",
                out var sized,
                "You can also drag its right corners. The right edge only makes it wider.",
                step: 5
            )
        )
            settings.SmallBarSize = (int)bar;
        if (sized)
            shared.Save();
        if (
            Theme.Switch(
                "character-names",
                "Always show character names",
                settings.CharacterNames,
                "You see real names instead of custom IDs."
            )
        )
            shared.Set(() => settings.CharacterNames = !settings.CharacterNames);
        if (
            shared.TopIcon is var (on, set)
            && Theme.Switch("top-icon", "Icon in the top bar", on(), "Opens the small window. Right-click it for more.")
        )
            set(!on());
        if (
            Theme.Switch(
                "house-prompts",
                "Offer to join when I enter a venue",
                settings.HousePrompts,
                "Shows a Join button in houses that have a venue.",
                tip: "Turned off, the voice server isn't asked about the house you enter, and your guests don't get the button from you."
            )
        )
            shared.Set(() => settings.HousePrompts = !settings.HousePrompts);
        if (Theme.Switch("show-flyers", "Show venue flyers", settings.ShowFlyers))
            shared.Set(() => settings.ShowFlyers = !settings.ShowFlyers);
    }

    // ---- privacy ----

    private void Privacy()
    {
        Theme.Words("Other players never see your IP address.");
        if (OurServer.IsBuiltIn)
        {
            Theme.Gap(6);
            Theme.Hint(Texts.Promise);
        }
        Theme.Gap(14);
        if (
            Theme.Button(
                "withdraw",
                Theme.Short(Theme.Room - Theme.Px(28), "Withdraw consent and disconnect", "Withdraw consent"),
                Kind.Bad
            )
        )
            shared.Change(settings.Withdraw);
        Theme.Gap(14);
        dataBox.Draw();
        Theme.Hint("LPChat version " + version);
    }

    private static readonly string version =
        Texts.Version + (Release.IsTest ? ". A test build, not for other people." : "");

    // ---- about ----

    private void About()
    {
        const float most = 256; // the logo's own size, and it is never drawn bigger
        var (at, full, side, beside) = (ImGui.GetCursorScreenPos(), Theme.Room, 0f, 0f);
        if (shared.Logo?.Invoke() is { } logo && !logo.IsNull)
        {
            side = MathF.Min(Theme.Px(96), most);
            beside = side + Theme.Px(16);
            ImGui
                .GetWindowDrawList()
                .AddImageRounded(
                    logo,
                    at,
                    at + new Vector2(side),
                    Vector2.Zero,
                    Vector2.One,
                    uint.MaxValue,
                    Theme.Px(8)
                );
        }
        var (wide, versionLine) = (full - beside, "Version " + version);
        var high =
            Theme.High(Size.Logo)
            + Theme.WrappedHigh(Setup.Slogan, Size.Normal, wide)
            + Theme.WrappedHigh(versionLine, Size.Small, wide);
        ImGui.SetCursorScreenPos(at + new Vector2(beside, MathF.Max(0, MathF.Floor((side - high) / 2))));
        ImGui.BeginGroup();
        Theme.Words("LPChat", Theme.Gold, Size.Logo, wide);
        Theme.Words(Setup.Slogan, width: wide);
        Theme.Words(versionLine, Theme.Dim, Size.Small, wide);
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new(full, MathF.Max(side, high)));
        Theme.Gap(14);
        Theme.Hint(
            "Free and open source under the AGPL-3.0 license. You may share it and change it, and there is no warranty."
        );
        Theme.Hint(
            "Copyright (c) 2026 LPChat. The whole license is in the file LICENSE and at gnu.org/licenses/agpl-3.0."
        );
    }
}
