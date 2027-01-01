// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// One talk key as the number that is saved: what Windows calls the key or mouse button and, above that, Ctrl, Alt and
/// Shift if they belong to it. 0: none.
/// </summary>
public static class TalkKey
{
    public const int Shift = 0x10000;
    public const int Ctrl = 0x20000;
    public const int Alt = 0x40000;
    public const int Esc = 0x1B;
    internal const int CtrlAlt = Ctrl | Alt;
    internal const int All = CtrlAlt | Shift;

    /// <summary>The key or mouse button itself.</summary>
    public static int Key(int code) => code & ~All;

    /// <summary>What has to be held with it.</summary>
    public static int With(int code) => code & All;

    /// <summary>Which of Ctrl, Alt and Shift this key is, left and right alike, or 0.</summary>
    public static int Modifier(int key) =>
        key switch
        {
            0xA0 or 0xA1 => Shift,
            0xA2 or 0xA3 => Ctrl,
            0xA4 or 0xA5 => Alt,
            _ => 0,
        };

    /// <summary>Ctrl, Alt and Shift as far as they are down, on either side.</summary>
    public static int Held(Func<int, bool> isDown)
    {
        var held = 0;
        for (var key = 0xA0; key <= 0xA5; key++)
            if (isDown(key))
                held |= Modifier(key);
        return held;
    }

    /// <summary>
    /// Typing uses it, so it doesn't count while the player types: letters, everything with only Shift, and letters
    /// with Ctrl and Alt together, which is how @ is typed on many keyboards.
    /// </summary>
    public static bool Types(int code) =>
        With(code) switch
        {
            Shift => true,
            0 or CtrlAlt or All => Key(code)
                is (>= 0x30 and <= 0x5A)
                    or 0x20
                    or (>= 0x60 and <= 0x6F)
                    or (>= 0xBA and <= 0xDF),
            _ => false,
        };

    /// <summary>The larger one is the same key with more held, like Ctrl + V for V.</summary>
    public static bool Within(int small, int large) =>
        small != large && small != 0 && Key(small) == Key(large) && (With(small) & ~With(large)) == 0;

    /// <summary>
    /// These can't belong to two places: they are the same, or one is Ctrl, Alt or Shift alone and the other needs it.
    /// When that one goes down it isn't clear yet which is meant.
    /// </summary>
    public static bool Clash(int a, int b) =>
        a != 0 && b != 0 && (a == b || (Modifier(a) & With(b)) != 0 || (Modifier(b) & With(a)) != 0);

    /// <summary>"Ctrl + Alt + ", to put in front of a key.</summary>
    public static string Together(int with) =>
        ((with & Ctrl) != 0 ? "Ctrl + " : "")
        + ((with & Alt) != 0 ? "Alt + " : "")
        + ((with & Shift) != 0 ? "Shift + " : "");

    public static string Name(int code) =>
        (code is Ctrl or Alt or Shift)
            ? Together(code)[..^3]
            : Together(code)
                + Key(code) switch
                {
                    0 => "Not set",
                    4 => "Middle mouse",
                    5 => "Mouse 4",
                    6 => "Mouse 5",
                    >= 0x30 and <= 0x5A and var letter => ((char)letter).ToString(),
                    0xC0 => "` (backtick)",
                    0xA0 => "Left Shift",
                    0xA1 => "Right Shift",
                    0xA2 => "Left Ctrl",
                    0xA3 => "Right Ctrl",
                    0xA4 => "Left Alt",
                    0xA5 => "Right Alt",
                    0x14 => "Caps Lock",
                    0x20 => "Space",
                    >= 0x70 and <= 0x87 and var f => $"F{f - 0x6F}",
                    >= 0x60 and <= 0x69 and var pad => $"Numpad {pad - 0x60}",
                    var other => $"Key 0x{other:X2}",
                };
}

/// <summary>
/// Which place the talk keys talk to, looked at once for every frame. It is only told which keys are down. A place has
/// the microphone only while all of its keys are down, the game is in front and the player isn't typing with them.
/// Where the voice goes is decided when it begins, and until that key is let go it goes there or nowhere: with V for
/// nearby and Ctrl + V for the party, Ctrl pressed later changes nothing, and Ctrl let go of ends it, without falling
/// back to nearby. V alone waits for a moment before it begins, because Ctrl may follow, and nobody gets anything until
/// then. Of several keys the one pressed last counts, and if it isn't clear who is meant, it is nobody. What was down
/// before the game came to the front, the chat was closed or a key was chosen counts only after a new press. The key
/// that announces is held in every mode; only it and the key for the channel don't wait for each other. With one key
/// for everything, what it was held for is over when "Talk to" moves.
/// </summary>
public sealed class TalkKeys
{
    /// <summary>How long a key waits for Ctrl, Alt or Shift, which may be pressed a moment later.</summary>
    public const int WaitMs = 100;

    // The buttons in the windows count as keys with these numbers, one for each place. No real key has one so high.
    private const int Buttons = 0x200;
    private const int KeyCount = 5;

    /// <summary>
    /// One key from going down to coming up. Which: the talk key it stands for as far as we can see, or -1. Since: when
    /// that became so.
    /// </summary>
    private sealed class Press(int key)
    {
        public readonly int Key = key;
        public int Which = -1;
        public long Since;
    }

    // for nearby, the channel, the party, the call and to announce, and the same again for the buttons
    private readonly int[] keys = [0, 0, 0, 0, 0, Buttons, Buttons + 1, Buttons + 2, Buttons + 3, Buttons + 4];
    private readonly HashSet<int> down = []; // those of them that were down in the last look

    // Presses that can still talk, the newest last. One that is over isn't in here, even while its key is still down.
    private readonly List<Press> presses = [];

    // Presses that have begun. Until that key is let go nobody else can.
    private Press? talkPress;
    private Press? announcePress;
    private bool listened;
    private bool typing;
    private bool pushToTalk;
    private bool announcing;
    private bool stillDown; // its announcement is over, and the key or the megaphone hasn't been let go since
    private int[] chosen = [0, 0, 0, 0, 0]; // as in the settings
    private Slot? to; // where the one key goes, or null with separate keys
    private int held;

    /// <summary>
    /// A key is down, but it isn't clear yet, or at all, who is meant: nobody gets anything now, not even whoever still
    /// hears us in the release delay.
    /// </summary>
    public bool Elsewhere { get; private set; }

    /// <summary>The key that announces is held, or the megaphone.</summary>
    public bool Announces { get; private set; }

    private bool AnnounceIsDown => down.Contains(TalkKey.Key(keys[KeyCount - 1])) || down.Contains(keys[^1]);

    private static bool IsAnnounceKey(int which) => which % KeyCount == KeyCount - 1;

    private static bool IsChannelKey(int which) => which % KeyCount == (int)Slot.Channel;

    private static Slot PlaceOf(int which) => (Slot)(which % KeyCount);

    /// <summary>
    /// Who has the microphone now, or null. In the other modes a press turns one on or off: then it is who was pressed
    /// just now, once for each press. `to`: where "Talk to" points. `button`: the place whose hold-to-talk button is
    /// held down with the mouse. `megaphone`: that is held down. `mayAnnounce`: if not, the key for that does nothing,
    /// and nobody waits for it. `listen`: the game is in front, and the keys aren't needed for anything else. If not,
    /// no key is even asked for.
    /// </summary>
    public Slot? Look(
        VoiceSettings settings,
        Slot to,
        Slot? button,
        bool megaphone,
        bool mayAnnounce,
        bool listen,
        bool typing,
        Func<int, bool> isDown,
        long now
    )
    {
        bool Down(int key) =>
            key < Buttons ? key != 0 && listen && isDown(key)
            : key == Buttons + KeyCount - 1 ? megaphone
            : button == (Slot)(key - Buttons);

        var (pushToTalk, oneKey) = (settings.Mode == TransmitMode.PushToTalk, settings.OneKey);
        int[] chosen = oneKey
            ? [settings.PttKey, 0, 0, 0, settings.AnnounceKey]
            :
            [
                settings.KeyMoved ? 0 : settings.PttKey,
                settings.ChannelPttKey ?? 0,
                settings.PartyPttKey,
                settings.CallPttKey,
                settings.AnnounceKey,
            ];
        var sameSetup =
            listen
            && listened
            && pushToTalk == this.pushToTalk
            && oneKey == (this.to != null)
            && this.chosen.AsSpan().SequenceEqual(chosen);
        var talkToMoved = sameSetup && oneKey && to != this.to;
        // otherwise a key that is down now may have gone down for something else
        var steady = sameSetup && typing == this.typing;
        for (var i = presses.Count - 1; !steady && i >= 0; i--)
            if (pushToTalk != this.pushToTalk || (presses[i].Key < Buttons && !(sameSetup && Begun(presses[i]))))
                presses.RemoveAt(i);
        if (!sameSetup)
            down.RemoveWhere(static key => key < Buttons);
        (listened, this.typing, this.pushToTalk, Elsewhere, Announces) = (listen, typing, pushToTalk, false, false);
        (this.chosen, this.to) = (chosen, oneKey ? to : null);
        for (var i = 0; i < KeyCount; i++)
            keys[i] =
                !oneKey || IsAnnounceKey(i) ? chosen[i]
                : i == (int)to ? chosen[0]
                : 0;
        if (talkToMoved) // the key stays in `down`, so that it only counts again once it was let go
        {
            Elsewhere = talkPress is { Key: < Buttons } && announcePress == null;
            presses.RemoveAll(p => p != announcePress && p.Key == TalkKey.Key(chosen[0]));
        }

        Press? releasedEarly = null; // let go before it was clear who was meant
        foreach (var code in keys)
        {
            var key = TalkKey.Key(code);
            if (!Down(key))
            {
                if (down.Remove(key))
                    releasedEarly = RemovePress(key) ?? releasedEarly;
            }
            else if (down.Add(key) && (steady || key >= Buttons))
                presses.Add(new(key));
        }
        talkPress = StillValid(talkPress);
        announcePress = StillValid(announcePress);
        if (presses.Count == 0 && releasedEarly == null)
            return null;

        var heldBefore = held;
        held = listen ? TalkKey.Held(isDown) : 0;
        for (var i = presses.Count - 1; i >= 0; i--)
        {
            var press = presses[i];
            if (Begun(press))
                continue; // decided when it began, whatever else is pressed or let go now
            var meant = Meant(press.Key, held, out var unclear);
            if (meant == press.Which && !unclear)
                continue; // or nobody's so far, and Ctrl may still come
            if (meant >= 0 && (press.Which < 0 || TalkKey.Within(keys[press.Which], keys[meant])))
            {
                (press.Which, press.Since) = (meant, now);
                continue;
            }
            presses.RemoveAt(i); // it can grow into a larger combination, but not shrink
            if (!unclear)
                releasedEarly = press;
            else if (!pushToTalk || (talkPress == null && announcePress == null))
            {
                DropOlder(i);
                Elsewhere = true;
                break;
            }
        }
        var toggled = -1;
        while (presses.FindLastIndex(p => p.Which >= 0 && !Begun(p) && MayBegin(p.Which)) is >= 0 and var next)
        {
            var press = presses[next];
            var waits = now - press.Since < WaitMs && HasLarger(keys[press.Which]);
            if (IsAnnounceKey(press.Which) && !mayAnnounce && !waits)
            {
                presses.RemoveAt(next);
                continue;
            }
            // whatever was pressed before this is over
            DropOlder(next, keepChannel: pushToTalk && IsAnnounceKey(press.Which));
            if (talkPress == null && announcePress == null)
                Elsewhere = waits;
            if (waits)
                break;
            if (IsAnnounceKey(press.Which))
                announcePress = press;
            else if (pushToTalk)
                talkPress = press;
            else
            {
                toggled = press.Which; // on or off, and with that this press is done
                presses.Remove(press);
            }
            break;
        }
        Announces = announcePress is { } a && Fits(keys[a.Which], a.Key, held);
        if (pushToTalk)
            return talkPress != null && Fits(keys[talkPress.Which], talkPress.Key, held)
                ? PlaceOf(talkPress.Which)
                : null;

        // Let go before a larger combination was held. If both happened in one frame it isn't clear which came first,
        // and it doesn't count.
        if (
            toggled < 0
            && releasedEarly is { Which: >= 0 and var tap }
            && !IsAnnounceKey(tap)
            && Meant(releasedEarly.Key, heldBefore | held, out _) == tap
        )
            toggled = tap;
        return toggled < 0 ? null : PlaceOf(toggled);
    }

    private bool Begun(Press p) => p == talkPress || p == announcePress;

    /// <summary>This press, unless its key was let go or now types into the chat.</summary>
    private Press? StillValid(Press? press)
    {
        if (press == null || !presses.Contains(press))
            return null;
        if (!typing || !TalkKey.Types(keys[press.Which]))
            return press;
        presses.Remove(press);
        return null;
    }

    /// <summary>
    /// With push-to-talk nobody else begins while somebody talks; only the channel and an announcement in it go
    /// together. In the other modes a press does something at once.
    /// </summary>
    private bool MayBegin(int which) =>
        IsAnnounceKey(which)
            ? announcePress == null && (!pushToTalk || talkPress == null || IsChannelKey(talkPress.Which))
            : !pushToTalk || (talkPress == null && (announcePress == null || IsChannelKey(which)));

    /// <summary>
    /// The presses before this one are over, unless they have begun. `keepChannel`: the key for the channel stays,
    /// because an announcement begins, and it goes on after that.
    /// </summary>
    private void DropOlder(int count, bool keepChannel = false)
    {
        for (var i = count - 1; i >= 0; i--)
            if (!Begun(presses[i]) && !(keepChannel && presses[i].Which >= 0 && IsChannelKey(presses[i].Which)))
                presses.RemoveAt(i);
    }

    private Press? RemovePress(int key)
    {
        var i = presses.FindIndex(p => p.Key == key);
        if (i < 0)
            return null;
        var press = presses[i];
        presses.RemoveAt(i);
        return press;
    }

    /// <summary>
    /// This key, with these held, is all that the talk key needs. Ctrl, Alt or Shift alone doesn't count if another
    /// place has a combination with it.
    /// </summary>
    private bool Fits(int code, int key, int with)
    {
        if (
            code == 0
            || TalkKey.Key(code) != key
            || (TalkKey.With(code) & ~with) != 0
            || (typing && TalkKey.Types(code))
        )
            return false;
        if (TalkKey.Modifier(code) != 0)
            foreach (var k in keys)
                if (k != code && TalkKey.Clash(k, code))
                    return false;
        return true;
    }

    /// <summary>Another place has a combination that this one could still become.</summary>
    private bool HasLarger(int code)
    {
        foreach (var k in keys)
            if (TalkKey.Within(code, k) && Fits(k, TalkKey.Key(k), TalkKey.All))
                return true;
        return false;
    }

    /// <summary>
    /// Which talk key this is with these held: of all that fit, the one that contains the others. -1 if there is none.
    /// </summary>
    private int Meant(int key, int with, out bool unclear)
    {
        int allModifiers = 0;
        int fitCount = 0;
        int bestCount = 0;
        int which = -1;
        foreach (var k in keys)
        {
            if (!Fits(k, key, with))
                continue;
            allModifiers |= TalkKey.With(k);
            fitCount++;
        }
        for (var i = 0; i < keys.Length; i++)
        {
            if (!Fits(keys[i], key, with) || TalkKey.With(keys[i]) != allModifiers)
                continue;
            which = i;
            bestCount++;
        }
        unclear = fitCount > 0 && bestCount != 1;
        return unclear ? -1 : which;
    }

    /// <summary>
    /// For every frame: looks, and passes it on. Gives the place whose key is held, or was pressed just now, whether we
    /// are there or not. `mouseStillDown`: it went down on the megaphone, and that can't be used any more or is gone.
    /// </summary>
    public Slot? Tell(
        VoiceController voice,
        VoiceSettings settings,
        Slot? button,
        bool megaphone,
        bool listen,
        bool typing,
        Func<int, bool> isDown,
        bool mouseStillDown = false
    )
    {
        var (mayAnnounce, isAnnouncing) = voice.Stage.CanAnnounce();
        if (announcing && !isAnnouncing)
        {
            // Something else has ended the announcement, or it never began. This press is over, and nobody waits for it
            // any more. The player may still be talking to those it was for, until they let go.
            if (announcePress != null)
                presses.Remove(announcePress);
            (announcePress, announcing, stillDown) = (null, false, true);
        }
        var place = Look(
            settings,
            voice.To,
            button,
            megaphone,
            mayAnnounce,
            listen,
            typing,
            isDown,
            Environment.TickCount64
        );
        if (Elsewhere)
            voice.EndTalk();
        for (var slot = Slot.Nearby; slot <= Slot.Call; slot++)
            voice.SetPushToTalk(slot, place == slot);
        var isDownStill = mouseStillDown || AnnounceIsDown;
        if (stillDown && !isDownStill)
        {
            stillDown = false;
            voice.Stage.Announce(false);
        }
        if (Announces != announcing)
        {
            (announcing, stillDown) = (Announces, !Announces && isDownStill);
            voice.Stage.Announce(announcing, stillDown);
        }
        return place;
    }
}

/// <summary>
/// Waits for the key that the player wants to talk with. A key or mouse button is taken when it goes down, together
/// with Ctrl, Alt and Shift if they are down then. One of those alone is taken when it is let go and nothing was
/// pressed with it. What was down before doesn't count, and Esc cancels.
/// </summary>
public sealed class KeyCapture
{
    // alone: Ctrl, Alt and Shift keys that went down since the last time they were all up
    private readonly HashSet<int> down = [];
    private readonly HashSet<int> alone = [];
    private bool looked;

    /// <summary>
    /// Ctrl, Alt and Shift as they are down now, to show them while the key that goes with them is still missing.
    /// </summary>
    public int Held { get; private set; }

    /// <summary>
    /// For every frame: the new talk key, or <see cref="TalkKey.Esc"/>, or 0 if there is none yet. While the game isn't
    /// in front no key is asked for, and it begins anew.
    /// </summary>
    public int Look(bool inFront, Func<int, bool> isDown)
    {
        if (!inFront)
        {
            (looked, Held) = (false, 0);
            down.Clear();
            alone.Clear();
            return 0;
        }
        var (firstLook, taken) = (!looked, 0);
        looked = true;
        for (var key = 4; key < 0xFF; key++) // left and right click are 1 and 2
        {
            if (key is 0x10 or 0x11 or 0x12)
                continue; // Shift, Ctrl and Alt of either side. Left and right have numbers of their own
            if (!isDown(key))
                down.Remove(key);
            else if (down.Add(key) && !firstLook)
            {
                if (TalkKey.Modifier(key) != 0)
                    alone.Add(key);
                else if (taken == 0 || key == TalkKey.Esc)
                    taken = key;
            }
        }
        Held = TalkKey.Held(down.Contains);
        if (taken != 0)
            return taken == TalkKey.Esc ? taken : Held | taken;
        if (alone.Count == 0 || alone.Overlaps(down))
            return 0;
        taken =
            alone.Count == 1 ? alone.First()
            : alone.SetEquals([0xA2, 0xA5]) ? 0xA5
            : 0; // for Windows AltGr is Left Ctrl and Right Alt
        alone.Clear();
        return taken;
    }
}
