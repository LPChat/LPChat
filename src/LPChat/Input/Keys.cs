// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>What a key is for, in the order of the settings. The last one doesn't talk.</summary>
internal enum KeySlot
{
    Near,
    Channel,
    Party,
    Call,
    Announce,
    Music,
}

/// <summary>Buttons to choose the talk keys, for the settings and the first visit.</summary>
internal sealed class KeyPicker(Shared shared)
{
    private KeySlot? waiting;
    private KeyCapture capture = new();
    private long drawnAt;

    /// <summary>
    /// A key is being chosen, and the keys don't talk meanwhile. Only counts while its row is drawn: if the page is
    /// gone nobody chooses any more, and they would stay dead.
    /// </summary>
    public KeySlot? Capturing => Environment.TickCount64 - drawnAt < 250 ? waiting : null;

    public void Stop() => waiting = null;

    public static int Of(VoiceSettings settings, KeySlot slot) =>
        slot switch
        {
            KeySlot.Channel => settings.ChannelPttKey ?? 0,
            KeySlot.Party => settings.PartyPttKey,
            KeySlot.Call => settings.CallPttKey,
            KeySlot.Announce => settings.AnnounceKey,
            KeySlot.Music => settings.MuteMusicKey,
            _ => settings is { OneKey: false, KeyMoved: true } ? 0 : settings.PttKey, // it talks to nobody yet
        };

    private static void Set(VoiceSettings settings, KeySlot slot, int key) =>
        _ = slot switch
        {
            KeySlot.Channel => settings.ChannelPttKey = key,
            KeySlot.Party => settings.PartyPttKey = key,
            KeySlot.Call => settings.CallPttKey = key,
            KeySlot.Announce => settings.AnnounceKey = key,
            KeySlot.Music => settings.MuteMusicKey = key,
            _ => settings.PttKey = key,
        };

    private string For(KeySlot slot) =>
        slot switch
        {
            KeySlot.Channel => "talk to your venue or group",
            KeySlot.Party => "talk to your party",
            KeySlot.Call => "talk in a call",
            KeySlot.Announce => "announce",
            KeySlot.Music => "mute music",
            _ => shared.Settings.OneKey ? "talk" : "talk to nearby players",
        };

    /// <summary>
    /// With one key for everything those for a channel, the party and a call are kept, but nothing listens to them.
    /// </summary>
    private static bool Counts(VoiceSettings settings, KeySlot slot) =>
        !settings.OneKey || slot is KeySlot.Near or KeySlot.Announce or KeySlot.Music;

    /// <summary>The talk keys that count, as the player chose them. 0: none.</summary>
    public static IEnumerable<int> All(VoiceSettings settings) =>
        Enum.GetValues<KeySlot>()
            .Where(slot => slot != KeySlot.Music && Counts(settings, slot))
            .Select(slot => Of(settings, slot));

    public void Row(KeySlot slot, string title, string hint = "", bool removable = false)
    {
        waiting = Capturing;
        var key = Of(shared.Settings, slot);
        var (on, clear) = (waiting == slot, removable && key != 0 && waiting != slot);
        if (on)
            drawnAt = Environment.TickCount64;
        var text =
            !on ? TalkKey.Name(key)
            : capture.Held == 0 ? "Press a key..."
            : TalkKey.Together(capture.Held) + "...";
        // Combinations have long names. One that has no room beside the words goes below them, then closer together,
        // and at the very last it is cut off and the mouse shows all of it.
        var (all, aside) = (text, clear ? Theme.Px(38 + 8) : 0);
        var most = Theme.Room - aside;
        if (Theme.ButtonWide(text) > most)
            text = text.Replace(" + ", "+");
        var wide = MathF.Min(most, MathF.Max(Theme.Px(46), Theme.ButtonWide(text)));
        Theme.Opt(title, hint, wide + aside, fold: most - wide < Theme.Px(14 + 110));
        if (clear)
        {
            if (Theme.Button("clear-key-" + slot, "", icon: Icon.X, tip: "Remove this key"))
                Put(slot, 0);
            ImGui.SameLine(0, Theme.Px(8));
        }
        if (
            Theme.Button(
                "key-" + slot,
                text,
                width: wide,
                tip: on ? "Escape cancels" : (text == all ? "" : all + ". ") + "Click to change it"
            )
        )
            (waiting, capture, drawnAt) = (on ? null : slot, new(), Environment.TickCount64);
        else if (on && capture.Look(PushToTalkKey.GameHasFocus(), PushToTalkKey.IsDown) is var pressed and not 0)
            Take(slot, pressed);
        if (on)
            ImGui
                .GetWindowDrawList()
                .AddRect(
                    ImGui.GetItemRectMin(),
                    ImGui.GetItemRectMax(),
                    Theme.U32(Theme.Gold),
                    Theme.Px(6),
                    ImDrawFlags.None,
                    Theme.Px(2)
                );
        Theme.Done();
    }

    /// <summary>
    /// One key never talks to two places, so one that is in use is refused. The same if the two can't be told apart,
    /// see <see cref="TalkKey.Clash"/>. The one that mutes the music shares no key with the others, not even with Ctrl:
    /// a talk key counts whatever else is held.
    /// </summary>
    public void Take(KeySlot slot, int key)
    {
        if (key == TalkKey.Esc)
        {
            waiting = null;
            return;
        }
        foreach (var other in Enum.GetValues<KeySlot>())
        {
            var used = Of(shared.Settings, other);
            var same =
                (slot == KeySlot.Music || other == KeySlot.Music) && used != 0 && TalkKey.Key(used) == TalkKey.Key(key);
            if (other == slot || !Counts(shared.Settings, other) || !(same || TalkKey.Clash(used, key)))
                continue;
            var (mine, theirs) = (TalkKey.Name(key), TalkKey.Name(used));
            shared.Say(
                used == key ? $"{mine} is already used to {For(other)}."
                    : same ? $"{mine} and {theirs} are the same key, and {theirs} is used to {For(other)}."
                    : $"{mine} and {theirs} both need {TalkKey.Name(TalkKey.Modifier(key) | TalkKey.Modifier(used))}, and {theirs} is used to {For(other)}.",
                true
            );
            capture = new(); // what is still down belonged to this one, and letting go of it chooses nothing
            return;
        }
        waiting = null;
        Put(slot, key);
        shared.Say($"Key changed to {TalkKey.Name(key)}.");
    }

    private void Put(KeySlot slot, int key) =>
        shared.Change(() =>
        {
            var settings = shared.Settings;
            Set(settings, slot, key);
            if (slot == KeySlot.Near && key != 0 && !settings.OneKey)
                settings.KeyMoved = false; // they have just read beside it whom it reaches
        });

    /// <summary>
    /// One key for every place, or one for each. Those for a channel, the party and a call are as they were, except for
    /// one that has been given to something else since.
    /// </summary>
    public void Separate(bool on)
    {
        waiting = null;
        shared.Change(() =>
        {
            var settings = shared.Settings;
            settings.SeparateKeys = on;
            if (!on)
                return;
            foreach (var slot in new[] { KeySlot.Channel, KeySlot.Party, KeySlot.Call })
                if (
                    Enum.GetValues<KeySlot>()
                        .Any(other =>
                            (other < slot || other is KeySlot.Announce or KeySlot.Music)
                            && TalkKey.Clash(Of(settings, other), Of(settings, slot))
                        )
                )
                    Set(settings, slot, 0);
        });
    }

    /// <summary>What there is to know about keys that need others as well.</summary>
    public static void Late(VoiceSettings settings)
    {
        var (keys, any) = (All(settings).ToArray(), false);
        foreach (var key in keys)
        foreach (var larger in keys)
        {
            if (!TalkKey.Within(key, larger))
                continue;
            Theme.Hint(
                $"{TalkKey.Name(key)} starts a tenth of a second late, because it could still become {TalkKey.Name(larger)}."
            );
            any = true;
            break;
        }
        if (any)
            Theme.Gap(10);
    }
}

/// <summary>
/// Once in every frame of the game: whatever is held, on the keyboard or on the screen, goes to the microphones. The
/// rules are in <see cref="TalkKeys"/>.
/// </summary>
internal sealed class HeldKeys(Shared shared, MainWindow window, CallBox box)
{
    private readonly TalkKeys keys = new();
    private TalkKeys? idle; // the same keys while we are offline and they do nothing
    private bool lost;
    private bool? musicKey; // it was down in the last look. Null: nobody looked

    /// <summary>
    /// Gives what there is to say about a key, once: that we are offline, or that the music can't be muted.
    /// </summary>
    public string? Tick(bool loggedIn, bool typing)
    {
        if (shared.Offline.Is)
        {
            musicKey = null;
            return Idle(loggedIn, typing);
        }
        idle = null;
        // A button on the screen ends as a key does when another program comes to the front. If the mouse is let go
        // there we aren't told, so it has to be pressed anew.
        var (front, mouse) = (
            PushToTalkKey.GameHasFocus(),
            window.Holding != null || window.HoldingMegaphone || window.MouseStillDown || box.Holding
        );
        lost = mouse && (lost || !front);
        mouse &= !lost;
        var listens = front && loggedIn && window.CapturingKey == null;
        if (
            keys.Tell(
                shared.Voice,
                shared.Settings,
                !mouse ? null
                    : box.Holding ? Slot.Call
                    : window.Holding,
                mouse && window.HoldingMegaphone,
                listens,
                typing,
                PushToTalkKey.IsDown,
                mouse && window.MouseStillDown
            ) is
            { } place
        )
            shared.Actions.Pressed(place);
        return MusicKeyPressed(listens && shared.Settings.HasConsent, typing) ? shared.Actions.MuteMusic() : null;
    }

    /// <summary>
    /// Once for each press, with exactly the Ctrl, Alt and Shift that belong to it. As with the talk keys, one that was
    /// down before we looked doesn't count.
    /// </summary>
    private bool MusicKeyPressed(bool listens, bool typing)
    {
        var code = shared.Settings.MuteMusicKey;
        if (!listens || code == 0)
        {
            musicKey = null;
            return false;
        }
        var (was, down) = (musicKey, PushToTalkKey.IsDown(TalkKey.Key(code)));
        musicKey = down;
        return down
            && was == false
            && (TalkKey.Modifier(code) != 0 || TalkKey.Held(PushToTalkKey.IsDown) == TalkKey.With(code))
            && !(typing && TalkKey.Types(code));
    }

    /// <summary>
    /// The microphones are told that nothing is held. So a key that is down when we go online again counts only after
    /// a new press, as one that was down before the game came to the front.
    /// </summary>
    private string? Idle(bool loggedIn, bool typing)
    {
        keys.Tell(shared.Voice, shared.Settings, null, false, listen: false, typing, PushToTalkKey.IsDown);
        if (shared.Offline.Said)
            return null; // then no key is asked for any more
        idle ??= new();
        var place = idle.Look(
            shared.Settings,
            Slot.Nearby,
            null,
            megaphone: false,
            mayAnnounce: true,
            PushToTalkKey.GameHasFocus() && loggedIn,
            typing,
            PushToTalkKey.IsDown,
            Environment.TickCount64
        );
        return place != null || idle.Announces ? shared.Offline.Says() : null;
    }
}

/// <summary>
/// Whether the Escape that is down was meant for our windows, asked once in every frame of the game. It stays so until
/// it is let go: what it closed is gone by the next picture, and the rest of the same press would open the game's menu.
/// While the player types in the game's chat it is the chat's.
/// </summary>
internal sealed class OurEscape(MainWindow window, Menu menu)
{
    private bool ours;

    public bool Is(bool down, bool chatting) =>
        ours = down && !chatting && (ours || window.TakesEscape || menu.TakesEscape);
}
