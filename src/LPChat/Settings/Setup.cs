// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The first visit, in five steps. Nothing is recorded or sent before the player has agreed in the first one.
/// </summary>
internal sealed class Setup(Shared shared)
{
    public enum End
    {
        None,
        Closed,
        Back,
        Finished,
    }

    /// <summary>On the first page of a first visit, and on the page about LPChat.</summary>
    public const string Slogan = "Linking voices together";

    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private readonly Connect connect = new(shared);
    private readonly Glance glance = new();
    private int step = -1;

    private enum Paper
    {
        None,
        Rules,
        Sent,
    }

    private Paper paper; // what is being read instead of the first page

    private bool agrees; // the box is ticked. Only the player does that
    private bool autoJoin;
    private bool knownOnly;
    private bool testing;
    private bool keySuggested;
    private bool showsCode;
    private long heardAt;
    private long sinceStep;
    private long toneAt;

    private float roomHigh; // the height that there is for the page
    private float pageHigh; // the height of the page

    // The first page, as measured in the last frame, for Fit. The first two heights are without spaces.
    private float textHigh; // what is to be read, which scrolls if it has to
    private float fixedHigh; // what is always in view
    private float spaces; // all spaces at their full size
    private float textSpaces; // those within what is to be read
    private float spaceShare = 1; // how much of each space there is room for
    private float textShown; // how much of what is to be read there is room for

    public KeyPicker Keys { get; } = new(shared);

    /// <summary>
    /// The setup was started again from the settings. What the player agreed to and chose stays until they change it.
    /// </summary>
    public bool Again { get; private set; }

    /// <summary>Whether a character has to be confirmed is only known with a connection to the server.</summary>
    public bool NeedsServer => step == 1 && settings.HasConsent;

    /// <summary>
    /// What is chosen at first under "When you enter an area": to join automatically, or what the player chose before.
    /// </summary>
    private bool AutoJoinAtFirst => !settings.AskedAutoJoin || settings.AutoJoinMap;

    /// <param name="code">Begin with the step where a connection code goes.</param>
    public void Start(bool code = false)
    {
        (Again, step, paper, agrees, showsCode) = (true, code ? 1 : 0, Paper.None, false, code);
        (autoJoin, knownOnly) = (AutoJoinAtFirst, settings.KnownOnly);
    }

    public void Hidden()
    {
        Again = agrees = false;
        Keys.Stop();
        Test(false);
        if (settings.AskedAutoJoin)
            step = -1;
    }

    /// <summary>The microphone is only open during the step that checks it.</summary>
    private void Test(bool on)
    {
        if (testing == on)
            return;
        testing = on;
        voice.SetMicTest(on, hear: false); // speakers would feed back into it
    }

    private void Go(int to)
    {
        (step, sinceStep, heardAt, toneAt) = (to, Environment.TickCount64, 0, 0);
        Keys.Stop();
        ImGui.SetScrollY(0);
    }

    public End Draw(VoiceStatus status)
    {
        if (step < 0)
            (step, autoJoin, knownOnly, sinceStep) = (
                settings.HasConsent ? 1 : 0,
                AutoJoinAtFirst,
                settings.KnownOnly,
                Environment.TickCount64
            );
        if (!settings.HasConsent)
            step = 0;
        Test(step == 2 && settings.HasConsent);
        // In the middle, if there is room.
        roomHigh = ImGui.GetContentRegionAvail().Y;
        var welcome = step == 0 && paper == Paper.None;
        if (welcome)
            pageHigh = Fit();
        if (roomHigh > pageHigh)
            ImGui.Dummy(new(1, (roomHigh - pageHigh) / 2));
        var top = ImGui.GetCursorPosY();
        var (at, draw, end) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), End.None);
        var part = (Theme.Room - 4 * Theme.Px(6)) / 5;
        var all = Again || !settings.AskedAutoJoin; // otherwise there is only the page to agree on
        for (var i = 0; all && i < 5; i++)
            draw.AddRectFilled(
                at + new Vector2(i * (part + Theme.Px(6)), 0),
                at + new Vector2(i * (part + Theme.Px(6)) + part, Theme.Px(5)),
                Theme.U32(i <= step ? Theme.Gold : Theme.Up2),
                Theme.Px(3)
            );
        if (all)
            Theme.Gap(5 + 22);
        end = step switch
        {
            0 => paper != Paper.None ? Read() : Welcome(),
            1 => Confirm(status),
            2 => Sound(status),
            3 => Talking(),
            _ => Hearing(status),
        };
        pageHigh = ImGui.GetCursorPosY() - top;
        if (welcome)
            fixedHigh = pageHigh - textShown - Given(spaces) + Given(textSpaces);
        return end;
    }

    /// <summary>
    /// Fits the first page into the window and gives its height. Where there isn't room for all of it, its spaces get
    /// smaller, and where that isn't enough, what is to be read scrolls by itself. So the box to tick and the buttons
    /// are always in view. This comes before the page is drawn: a height that is wrong for one frame would bring a
    /// scrollbar, the text would need more lines beside it, and the page would never lie still.
    /// </summary>
    private float Fit()
    {
        spaceShare = Math.Clamp((roomHigh - textHigh - fixedHigh) / MathF.Max(spaces, 1), 0.3f, Theme.Tight ? 0.5f : 1);
        var around = fixedHigh + Given(spaces) - Given(textSpaces);
        textShown = MathF.Max(1, MathF.Min(textHigh + Given(textSpaces), MathF.Max(roomHigh - around, Theme.Px(60))));
        return around + textShown;
    }

    /// <summary>How big these spaces get, in whole pixels.</summary>
    private float Given(float all) => MathF.Floor(all * spaceShare);

    /// <summary>
    /// A space on the first page. All of them together never take a pixel more than there is room for.
    /// </summary>
    private void Gap(float design)
    {
        var before = Given(spaces);
        spaces += Theme.Px(design);
        ImGui.Dummy(new(1, Given(spaces) - before));
    }

    private const string Dot = " \u00b7 ";

    private void Tick(string text)
    {
        var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
        Icons.Draw(ImGui.GetWindowDrawList(), Icon.Ok, at + new Vector2(0, Theme.Px(2)), Theme.Px(20), Theme.Gold);
        ImGui.BeginGroup();
        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(32), 0));
        Theme.Words(text, width: wide - Theme.Px(32));
        ImGui.EndGroup();
        Gap(12);
    }

    private static void Risk() =>
        Theme.Lead(
            "Use LPChat at your own risk.",
            "Third-party tools are against the game's rules, and LPChat isn't connected to Square Enix.",
            Size.Small
        );

    private static void Head(string title, string text)
    {
        Theme.Words(title, size: Size.Title, width: Theme.Room, bold: true);
        Theme.Gap(4);
        if (text != "")
            Theme.Words(text, Theme.Dim);
    }

    /// <summary>Back and Next. True for Next.</summary>
    private bool Foot(string next = "Next", bool plain = false)
    {
        Theme.Gap(24);
        var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
        if (Theme.Button("back", "Back"))
            Go(step - 1);
        ImGui.SetCursorScreenPos(new(at.X + wide - Theme.ButtonWide(next), at.Y));
        return Theme.Button("next", next, plain ? Kind.Plain : Kind.Go);
    }

    private End Welcome()
    {
        var (title, text, first) = settings switch
        {
            { HasConsent: true } or { ConsentVersion: < VoiceSettings.CurrentConsent } or { RulesVersion: 0 } => (
                "Talk to the players around you",
                "LPChat adds voice to parties, venues, and anyone nearby.",
                true
            ),
            _ => (Texts.NewRulesHead, Texts.NewRules, false),
        };
        spaces = 0;
        var room = Theme.Room;
        ImGui.SetNextWindowContentSize(new(room, 0)); // the scrollbar stands beside the lines and doesn't narrow them
        if (ImGui.BeginChild("reading", new(room + ImGui.GetStyle().ScrollbarSize, textShown)))
        {
            var (top, before) = (ImGui.GetCursorPosY(), spaces);
            if (first)
            {
                Theme.Words(Slogan, Theme.Gold, Size.Logo, room);
                Gap(4);
            }
            Head(title, text);
            Gap(18);
            Tick(
                settings is { Mode: TransmitMode.Toggle or TransmitMode.AlwaysOn, NewArea: NewAreaMic.DefaultOn }
                    ? "Your mic follows the setting you chose."
                    : "Your mic starts off. You choose when to talk."
            );
            Tick("Other players never see your IP address.");
            Tick("We can't control what people say. You can mute, block or report anyone.");
            Gap(6);
            Theme.Hint(
                "The voice server sees your character name, your area and who is near you. It passes your voice on and doesn't record it."
            );
            Gap(10);
            Risk();
            textSpaces = spaces - before;
            textHigh = ImGui.GetCursorPosY() - top - Given(textSpaces);
        }
        ImGui.EndChild();
        Gap(10);
        if (Theme.Link("rules", "Rules"))
            Open(Paper.Rules);
        ImGui.SameLine(0, 0);
        Theme.Put(ImGui.GetCursorScreenPos(), Dot, Theme.Dim, Size.Small);
        ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(Theme.Wide(Dot, Size.Small), 0));
        if (Theme.Link("terms", "What is sent and stored"))
            Open(Paper.Sent);
        Gap(14);
        if (Theme.Tick("agrees", "I'm 18 or older and I agree to the rules.", agrees))
            agrees = !agrees;
        Gap(24);
        var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
        // whoever has set it up already is back where they were
        var agree = settings.AskedAutoJoin && !Again ? "I agree" : "I agree, set me up";
        if (Theme.ButtonWide("Not now") + Theme.Px(8) + Theme.ButtonWide(agree) > wide)
            agree = "I agree"; // for big letters in a narrow window
        if (Theme.Button("not-now", "Not now"))
        {
            var back = Again;
            Again = false;
            return back ? End.Back : End.Closed;
        }
        ImGui.SetCursorScreenPos(new(at.X + wide - Theme.ButtonWide(agree), at.Y));
        if (!Theme.Button("agree", agree, Kind.Go, enabled: agrees))
            return End.None;
        if (!settings.HasConsent)
            shared.Change(settings.Agree);
        Go(1);
        if (settings is { AskedAutoJoin: true, AutoJoinMap: true } && !Again)
            voice.JoinNearby(); // it was set up before and only waited for this
        return End.None;
    }

    private void Open(Paper which)
    {
        paper = which;
        ImGui.SetScrollY(0);
    }

    /// <summary>One of several, with a dot before it.</summary>
    private static void Point(string line, Size size)
    {
        var (at, wide) = (ImGui.GetCursorScreenPos(), Theme.Room);
        ImGui
            .GetWindowDrawList()
            .AddCircleFilled(
                at + new Vector2(Theme.Px(5), Theme.High(size) / 2),
                Theme.Px(2.5f),
                Theme.U32(Theme.Gold),
                12
            );
        ImGui.BeginGroup();
        ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(18), 0));
        Theme.Words(line, size: size, width: wide - Theme.Px(18));
        ImGui.EndGroup();
        Theme.Gap(8);
    }

    /// <summary>The rules, or what is sent and stored.</summary>
    private End Read()
    {
        var rules = paper == Paper.Rules;
        if (rules)
            Head("Rules", "");
        else
            Head(
                "What is sent and stored",
                "Nothing is sent until you agree."
            );
        Theme.Gap(10);
        foreach (var line in rules ? Texts.Rules : OurTexts.Terms)
            Point(line, Size.Normal);
        if (!rules)
            Theme.Hint(OurTexts.TermsEnd);
        Theme.Gap(18);
        if (Theme.Button("terms-back", "Back", Kind.Go))
            Open(Paper.None);
        return End.None;
    }

    private End Confirm(VoiceStatus status)
    {
        var me = voice.CharacterName;
        var seen = glance.Seen(Notices.About(status)); // once in every frame
        Head(
            "Confirm your character",
            "This stops people from pretending to be you."
        );
        Theme.Gap(18);
        var done = false;
        Theme.Box();
        if (me == null)
        {
            Theme.BoxHead("Log in with a character first");
            Theme.Hint("Then this goes on by itself.");
        }
        else if (status.Hold is { } hold)
        {
            var (title, text, button) = Texts.Hold(hold, Who.Name(me));
            Theme.BoxHead(title, Theme.Gold);
            Theme.Words(text);
            Theme.Gap(10);
            if (Theme.Button("go-on", button, Kind.Go, enabled: seen))
                voice.GoOn();
            Notices.StartOver(shared, hold, seen);
            if (hold.Code == "server-changed" && !OurServer.IsBuiltIn)
            {
                Theme.Gap(14);
                connect.Draw();
            }
        }
        else if (status.Proof.Needed)
            Notices.DrawProof(shared, status.Proof, seen, box: false);
        else if (status.Calls.Line == VoiceState.Connected)
        {
            done = true;
            Theme.BoxHead(status.NamesUnchecked ? "Nothing to do here" : $"{Who.Name(me)} is confirmed");
            Theme.Words(
                status.NamesUnchecked
                    ? "This is a test server. It doesn't check who people are, so anyone on it can use any name."
                    : "You only do this once per character.",
                Theme.Dim
            );
        }
        else
        {
            Theme.BoxHead(
                status.Calls.Error == null ? "Connecting to the voice server..."
                : OurServer.IsBuiltIn ? "No connection to LPChat yet"
                : "Connect to a voice server"
            );
            if (status.Calls.Error != null)
                Theme.Hint(Texts.Explain(status.Calls.Error), Theme.Off);
            if (!OurServer.IsBuiltIn)
            {
                Theme.Gap(10);
                connect.Draw();
            }
        }
        Theme.EndBox();
        if (done && !OurServer.IsBuiltIn)
        {
            // The only place for the code of another server.
            if (Theme.Link("other-code", "Use a connection code"))
                showsCode = !showsCode;
            if (showsCode)
            {
                Theme.Gap(10);
                Theme.Box();
                connect.Draw();
                Theme.EndBox();
            }
        }
        if (Foot(done ? "Next" : "Do this later", plain: !done))
            Go(2);
        return End.None;
    }

    private End Sound(VoiceStatus status)
    {
        var now = Environment.TickCount64;
        if (status.MicLevel >= MathF.Max(0.02f, settings.ActivationThreshold))
            heardAt = now;
        Head("Check your sound", "Say something. The bar should pass the gold line when you talk.");
        Theme.Gap(20);
        Theme.Meter(status.MicLevel, settings.ActivationThreshold);
        Theme.Gap(8);
        if (status.MicError != null)
            Theme.Words(Texts.Explain(status.MicError), Theme.Off);
        else
            Theme.Words(
                heardAt > 0 && now - heardAt < 4000 ? "We can hear you."
                : now - Math.Max(sinceStep, heardAt) > 8000 ? "We can't hear you. Is it the right microphone?"
                : "Listening..."
            );
        Theme.Gap(12);
        shared.Devices.Line("Microphone", true);
        if (Theme.Switch("noise", "Reduce background noise", settings.NoiseSuppression))
            shared.Set(() => settings.NoiseSuppression = !settings.NoiseSuppression);
        Theme.Heading("Can you hear us?");
        shared.Devices.Line("Speakers or headphones", false);
        if (status.SpeakerError != null)
            Theme.Words(Texts.Explain(status.SpeakerError), Theme.Off);
        Theme.Opt(
            toneAt > 0
                ? "If you heard the sound, you're set. If not, choose another device above."
                : "Make sure voices will come out of the right device.",
            "",
            Theme.ButtonWide("Play a test sound", Icon.Volume)
        );
        if (Theme.Button("test-sound", "Play a test sound", icon: Icon.Volume))
        {
            toneAt = now;
            voice.PlayTestTone();
        }
        Theme.Done();
        if (Foot())
            Go(3);
        return End.None;
    }

    /// <summary>One of a few big choices.</summary>
    private static bool Choice(string id, string title, string text, bool on, float width, float high = 0)
    {
        var (at, draw, pad) = (
            ImGui.GetCursorScreenPos(),
            ImGui.GetWindowDrawList(),
            new Vector2(Theme.Px(18), Theme.Px(15))
        );
        var size = new Vector2(width, high > 0 ? high : ChoiceHigh(text, width));
        pad.Y += (size.Y - ChoiceHigh(text, width)) / 2;
        var hit = Theme.Hit(id, size);
        draw.AddRectFilled(at, at + size, Theme.U32(ImGui.IsItemHovered() ? Theme.Up2 : Theme.Up), Theme.Px(8));
        if (on)
            draw.AddRect(
                at + Vector2.One,
                at + size - Vector2.One,
                Theme.U32(Theme.Gold),
                Theme.Px(8),
                ImDrawFlags.None,
                Theme.Px(2)
            );
        ImGui.SetCursorScreenPos(at + pad);
        ImGui.BeginGroup();
        Theme.Put(at + pad, title, Theme.Text, bold: true);
        ImGui.SetCursorScreenPos(at + pad + new Vector2(0, Theme.High(Size.Normal)));
        Theme.Words(text, Theme.Dim, width: width - 2 * pad.X);
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
        return hit;
    }

    private static float ChoiceHigh(string text, float width) =>
        Theme.High(Size.Normal) + Theme.WrappedHigh(text, Size.Normal, width - 2 * Theme.Px(18)) + 2 * Theme.Px(15);

    private End Talking()
    {
        if (!keySuggested && settings is { PttKey: 0, PartyPttKey: 0, AskedAutoJoin: false })
            shared.Change(() => settings.PttKey = 0x56); // V. This step shows it, and the player can change it
        keySuggested = true;
        Head("How do you want to talk?", "");
        Theme.Gap(14);
        foreach (
            var (mode, name, text) in new[]
            {
                (
                    TransmitMode.PushToTalk,
                    "Push to talk",
                    "Your mic is on only while you hold a key. Best for most people."
                ),
                (TransmitMode.Toggle, "Toggle", "Press once to turn your mic on, again to turn it off."),
                (TransmitMode.AlwaysOn, "Always on", "Your mic stays on until you turn it off."),
            }
        )
        {
            if (Choice("talk-" + mode, name, text, settings.Mode == mode, Theme.Room))
                shared.Change(() => settings.Mode = mode);
            Theme.Gap(10);
        }
        Theme.Gap(8);
        if (settings.Mode != TransmitMode.AlwaysOn)
        {
            Keys.Row(KeySlot.Near, settings.OneKey ? "Talk" : "Talk to nearby");
            if (!settings.OneKey)
                Keys.Row(KeySlot.Party, "Talk to your party");
            Theme.Hint(
                $"Click {(settings.OneKey ? "the" : "a")} key to change it. Mouse side buttons and combos like Ctrl + T work too. The game sees these keys as well, so pick ones it doesn't use."
            );
        }
        if (Foot())
            Go(4);
        return End.None;
    }

    private End Hearing(VoiceStatus status)
    {
        Head("Hearing the players around you", "");

        void Two(
            string id,
            bool first,
            (string Title, string Text) one,
            (string Title, string Text) other,
            Action<bool> pick
        )
        {
            var (side, at) = (Theme.Tight ? Theme.Room : (Theme.Room - Theme.Px(10)) / 2, ImGui.GetCursorScreenPos());
            // beside each other both are as high as the higher one
            var high = Theme.Tight ? 0 : MathF.Max(ChoiceHigh(one.Text, side), ChoiceHigh(other.Text, side));
            if (Choice(id + "-0", one.Title, one.Text, first, side, high))
                pick(true);
            if (Theme.Tight)
                Theme.Gap(10);
            else
                ImGui.SetCursorScreenPos(at + new Vector2(side + Theme.Px(10), 0));
            if (Choice(id + "-1", other.Title, other.Text, !first, side, high))
                pick(false);
            if (!Theme.Tight)
                ImGui.SetCursorScreenPos(at + new Vector2(0, high));
            ImGui.Dummy(new(1, 0));
        }

        Theme.Gap(14);
        Theme.Heading("When you enter an area", first: true);
        Two(
            "auto",
            autoJoin,
            ("Join automatically", "Hear nearby players as soon as you enter an area. " + Texts.MicThere(settings)),
            ("I'll join myself", "Nothing happens until you press Join."),
            x => autoJoin = x
        );
        Theme.Heading("Who do you want to hear?");
        Two(
            "hear",
            !knownOnly,
            ("Everyone", "Anyone near you who uses LPChat."),
            ("People I know", "Friends, Free Company, contacts and party."),
            x => knownOnly = !x
        );
        Theme.Gap(14);
        Theme.HintWith(
            $"You can change all of this in Settings. To open this window again, type {shared.Commands}.",
            "Settings",
            ChatCommands.Long,
            ChatCommands.Short
        );
        if (!Foot("Finish"))
            return End.None;
        shared.Set(() =>
            (settings.AskedAutoJoin, settings.AutoJoinMap, settings.KnownOnly) = (true, autoJoin, knownOnly)
        );
        if (autoJoin)
            voice.JoinNearby();
        (Again, step) = (false, -1);
        return End.Finished;
    }
}

/// <summary>
/// The box for a connection code. It never shows the address of a server, because players share pictures of the window.
/// </summary>
internal sealed class Connect(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;

    private string code = "";
    private string askedPrint = ""; // the identity in the code that the player was asked about
    public (string Text, bool Bad) Note { get; private set; } = ("", false);

    public void Draw()
    {
        if (Theme.Ask("connection-code", "Connection code", ref code, 1000, "Use this code"))
            Use(code);
        Theme.Gap(6);
        Theme.Hint(
            Note.Text != ""
                ? Note.Text
                : "Whoever runs the server gives it to you. It holds the address, the access key, and how LPChat recognises the server.",
            Note.Bad ? Theme.Off : null
        );
    }

    /// <summary>
    /// If the code gives a server that the player knows another identity, they have to press the button twice.
    /// </summary>
    public void Use(string text) =>
        Try(() =>
        {
            var given = ConnectionCode.Read(text);
            var known = settings.Servers.GetValueOrDefault(given.Address)?.Print;
            if (known != null && known != given.Print && askedPrint != given.Print)
            {
                (code, askedPrint) = (text.Trim(), given.Print);
                Note = (
                    $"You know this server. The code says that it has another identity now: {LPChat.Core.Keys.Short(given.Print)} instead of {LPChat.Core.Keys.Short(known)}. If whoever runs it gave you the code because the server has new keys, that is right: press the button again. If it came from anybody else, don't use it.",
                    true
                );
                return;
            }
            voice.Use(given);
            (code, askedPrint) = ("", "");
            Note = (
                known == null
                    ? "You're using this code now. You haven't been on its server before."
                    : "You're using this code now.",
                false
            );
            shared.Save();
        });

    public void Try(Action action)
    {
        Note = ("", false);
        try
        {
            action();
        }
        catch (VoiceException e)
        {
            Note = (Texts.Explain(e.Code), true);
        }
    }
}
