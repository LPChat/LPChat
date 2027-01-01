// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>The number is what is saved, so these never change value.</summary>
public enum TransmitMode
{
    PushToTalk = 0,
    AlwaysOn = 1,
    Toggle = 2,
    AlwaysOff = 3,
}

/// <summary>
/// What the microphone of a place does when we get there: in a new area, a channel or the party, also if nearby voice
/// comes back after a duty or we were offline. KeepLastState: what it did when we left. The number is what is saved.
/// </summary>
public enum NewAreaMic
{
    DefaultOff = 0,
    DefaultOn = 1,
    KeepLastState = 2,
}

/// <summary>When the microphone over our own head shows. The number is what is saved.</summary>
public enum OwnMicIcon
{
    Always = 0,
    Talking = 1,
    Never = 2,
}

/// <summary>The colours of the windows. The number is what is saved.</summary>
public enum ThemeName
{
    Default = 0,
    Simple = 1,
    Light = 2,
    Rose = 3,
    Tavern = 4,
    HighContrast = 5,
    Classic = 6,
}

public sealed class PersonSettings
{
    public float Volume { get; set; } = 1f;
    public bool Muted { get; set; }

    /// <summary>A contact with a star.</summary>
    public bool Favorite { get; set; }

    /// <summary>For changing, because the audio thread reads this one.</summary>
    internal PersonSettings Copy() => (PersonSettings)MemberwiseClone();
}

/// <summary>
/// Someone who is neither heard nor sent to, by the name the player blocked. If they come back under another name, that
/// is kept by the address of the voice server that said so, and counts there only.
/// </summary>
public sealed class BlockedPerson
{
    /// <summary>
    /// Their name now, where names are proved. It counts instead of the first one, which may be somebody else's there.
    /// </summary>
    public Dictionary<string, string> Now { get; set; } = [];

    /// <summary>
    /// Another name of theirs, where names are only claimed. It counts as well as the first one.
    /// </summary>
    public Dictionary<string, string> Also { get; set; } = [];

    /// <summary>
    /// What they show, as far as we have seen it, so that the player knows who that is. See <see cref="LastLook"/>.
    /// </summary>
    public string Look { get; set; } = "";

    internal IEnumerable<string> NamesOn(string server, string name) =>
        Now.TryGetValue(server, out var now) ? [now]
        : Also.TryGetValue(server, out var also) ? [name, also]
        : [name];

    internal BlockedPerson Showing(string look) =>
        new()
        {
            Now = new(Now),
            Also = new(Also),
            Look = look,
        };

    /// <summary>A copy, because the audio thread reads this one.</summary>
    internal BlockedPerson Called(string server, string name, bool instead)
    {
        var next = Showing(Look);
        next.Now.Remove(server);
        next.Also.Remove(server);
        (instead ? next.Now : next.Also)[server] = name;
        return next;
    }
}

/// <summary>
/// Who we are to one voice server, one per character. The key stays here, and only its public half is sent.
/// </summary>
public sealed class SavedAccount
{
    public string Account { get; set; } = "";

    /// <summary>The key we sign in with. As it is in the file, see <see cref="Protected"/>.</summary>
    public string Key { get; set; } = "";

    /// <summary>
    /// What an older identity has instead. It is handed in once, together with our public key, and then gone. As it is
    /// in the file.
    /// </summary>
    public string Secret { get; set; } = "";

    /// <summary>Someone could ring, so the connection for calls stays open while logged in.</summary>
    public bool HasContacts { get; set; }

    /// <summary>The same for whoever has a venue or group of their own there, so that alerts about it arrive.</summary>
    public bool OwnsServer { get; set; }

    /// <summary>
    /// The newest first. Like the next one replaced, never changed, because another thread may be saving it.
    /// </summary>
    public List<MissedCall> Missed { get; set; } = [];

    /// <summary>
    /// What contacts were called when we last saw them, by their id. Only those for whom something is kept in <see
    /// cref="VoiceSettings.People"/>, so that it goes along when they get another name.
    /// </summary>
    public Dictionary<string, string> ContactNames { get; set; } = [];

    /// <summary>
    /// What contacts showed when we last saw them, by their id, see <see cref="LastLook"/>. Like the next one replaced,
    /// never changed, because another thread may be saving it.
    /// </summary>
    public Dictionary<string, string> ContactLooks { get; set; } = [];

    /// <summary>
    /// What we were in each venue or group when the player last looked, by its id, see <see
    /// cref="LPChat.Core.Communities.SeenRole"/>.
    /// </summary>
    public Dictionary<string, int> Roles { get; set; } = [];

    /// <summary>
    /// The channel we are in, for as long as we want to be there. If it is still here after the next login, the game
    /// was closed meanwhile.
    /// </summary>
    public SavedPlace? Place { get; set; }
}

/// <summary>A place in an area. At: when it was kept, in milliseconds since 1970, so that the oldest can go.</summary>
public sealed class DoorSpot
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public long At { get; set; }

    /// <summary>The area it is in, see <see cref="GameLocation.Room"/>.</summary>
    public string Room { get; set; } = "";

    /// <summary>
    /// The game had the same number for the plot there as for the house behind the door. If not, only the distance to
    /// the door says whether we are in the yard.
    /// </summary>
    public bool Named { get; set; }
    internal System.Numerics.Vector3 Spot => new(X, Y, Z);
}

/// <summary>A program that is turned down in Windows until our music from it is over.</summary>
public sealed record LoweredVolume
{
    /// <summary>Which one and on which output, but not in words.</summary>
    public string Name { get; set; } = "";

    /// <summary>Its own volume, 0 to 1.</summary>
    public float Was { get; set; }

    /// <summary>Where we have left it. 0: it was just being moved.</summary>
    public float Now { get; set; }

    /// <summary>The process of the game that did it. A second game on this PC has the same settings.</summary>
    public int Game { get; set; }
}

/// <summary>A channel to come back to. Never its password.</summary>
public sealed class SavedPlace
{
    public string ServerId { get; set; } = "";
    public string ChannelId { get; set; } = "";
}

/// <summary>
/// Whom we went into a duty with, as <see cref="PartyView.Hash"/> has them. It is only here until the duty is over, for
/// a plugin that is started again in the middle of it.
/// </summary>
public sealed class DutyParty
{
    public string Character { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    public List<string> Own { get; set; } = [];
}

/// <summary>What we remember of one voice server, to know it again.</summary>
public sealed class KnownServer
{
    /// <summary>
    /// Which key it shows, see <see cref="Keys.Print"/>. From a connection code, or from the first time we were there.
    /// </summary>
    public string Print { get; set; } = "";

    /// <summary>
    /// People there have proved their character. If it stops saying so, we don't sign in any more.
    /// </summary>
    public bool Checks { get; set; }

    /// <summary>
    /// Its second address, for when nobody answers at the first. "": it has none, see <see cref="Ways"/>.
    /// </summary>
    public string Spare { get; set; } = "";

    /// <summary>What is known of the second address, if it is still the server with this key.</summary>
    internal static string SpareOf(KnownServer? known, string print) => known?.Print == print ? known.Spare : "";
}

/// <summary>The server of the connection code that a player typed in.</summary>
public sealed class TypedServer
{
    public string ServerUrl { get; set; } = "";

    /// <summary>As it is in the file, see <see cref="Protected"/>.</summary>
    public string AccessKey { get; set; } = "";
}

/// <summary>
/// A venue or group from older settings. Only read, to hand its secret in once.
/// </summary>
public sealed class SavedCommunity
{
    public string ServerUrl { get; set; } = "";
    public string CommunityId { get; set; } = "";

    /// <summary>As it is in the file, see <see cref="Protected"/>.</summary>
    public string Membership { get; set; } = "";
}

/// <summary>Everything the user chooses. Defaults are the safe ones: no consent, no auto-join, push-to-talk.</summary>
public sealed class VoiceSettings
{
    // raise whenever the plugin starts sending something the consent screen did not mention
    public const int CurrentConsent = 13;

    // raise whenever a rule changes: then everybody reads them again and says yes again
    public const int CurrentRules = 1;

    public int ConsentVersion { get; set; }
    public int RulesVersion { get; set; }

    /// <summary>When they agreed to both. Kept here only; nobody is told.</summary>
    public DateTimeOffset? AgreedAt { get; set; }

    /// <summary>The newest version of this plugin that ever ran here. An older one isn't trusted after that.</summary>
    public string NewestVersion { get; set; } = "";
    public string ServerUrl { get; set; } = "http://127.0.0.1:3030";

    /// <summary>As it is in the file, see <see cref="Protected"/>.</summary>
    public string AccessKey { get; set; } = "";
    private (string Stored, string Plain) key = ("", "");

    /// <summary>
    /// What the two above were before this plugin came with a server of its own, see <see cref="UseBuiltIn"/>.
    /// </summary>
    public TypedServer? Typed { get; set; }
    private ConnectionCode? builtIn;

    /// <summary>This plugin came with its server, and no other one can be typed in.</summary>
    internal bool HasBuiltIn => builtIn != null;

    /// <summary>
    /// At every start, before anything connects. The server that the plugin was built with is the one that counts: its
    /// address, its access key, and the key it has to show. What the player typed in is kept, and counts again in a
    /// plugin that was built without one (null).
    /// </summary>
    public void UseBuiltIn(ConnectionCode? server)
    {
        builtIn = server;
        if (server == null)
        {
            if (Typed is { } mine)
                (ServerUrl, AccessKey, Typed) = (mine.ServerUrl, mine.AccessKey, null);
            return;
        }
        Typed ??= new() { ServerUrl = ServerUrl, AccessKey = AccessKey };
        (ServerUrl, AccessKey) = (server.Address, "");
        lock (Gate)
            Servers = new(Servers)
            {
                [server.Address] = new()
                {
                    Print = server.Print,
                    Checks = Servers.GetValueOrDefault(server.Address)?.Checks ?? false,
                    Spare = KnownServer.SpareOf(Servers.GetValueOrDefault(server.Address), server.Print),
                },
            };
    }

    public string GetAccessKey()
    {
        if (builtIn is { } server)
            return server.AccessKey;
        var (stored, known) = (AccessKey, key);
        // remembered, because the settings page asks in every frame
        return known.Stored == stored ? known.Plain : (key = (stored, Protected.Read(stored))).Plain;
    }

    public void SetAccessKey(string plain) => AccessKey = Protected.Write(plain.Trim());

    public bool AutoJoinMap { get; set; }

    /// <summary>The first-launch question was answered, either way.</summary>
    public bool AskedAutoJoin { get; set; }
    public bool Proximity { get; set; } = true;
    public float MaxDistance { get; set; } = 25f;

    /// <summary>How dull it sounds what comes from another floor, 0 to 1. See <see cref="Dullness"/>.</summary>
    public float FloorMuffle { get; set; } = Dullness.AtFirst;

    /// <summary>
    /// What players read as Focus: people inside the zone are heard normally, the rest fade to the outside volume.
    /// Party members are never affected. Both distances count from 1 yalm.
    /// </summary>
    public bool Earmuffs { get; set; }

    /// <summary>In yalms, as is the next one. See <see cref="FocusZone.Of"/>.</summary>
    public float EarmuffDistance { get; set; } = 8f;
    public float EarmuffFalloff { get; set; } = 6f;

    /// <summary>What can be left past the end of the fade: silent, quiet, half.</summary>
    public static readonly float[] Outsides = [0, 0.1f, 0.5f];

    /// <summary>
    /// One of <see cref="Outsides"/>. The file can have anything: the nearest of them counts, and quiet for what makes
    /// no sense.
    /// </summary>
    public float EarmuffOutside
    {
        get;
        set =>
            field = Outsides[
                value is >= 0 and < 0.05f ? 0
                : value >= 0.3f ? 2
                : 1
            ];
    } = 0.1f;

    /// <summary>With Focus on the ring on the floor stays, also when no slider is moved. Only we see it.</summary>
    public bool EarmuffRingAlways { get; set; }

    /// <summary>Hear friends, Free Company, contacts and party only. The others still hear you.</summary>
    public bool KnownOnly { get; set; }

    /// <summary>
    /// Just for laughs: nearby voice goes on in duties, too, but never in PvP, and whoever is dead on our map goes
    /// quiet for us, everywhere but in a call, see <see cref="DeadMute"/>. Null: from older settings, see <see
    /// cref="Upgrade"/>.
    /// </summary>
    public bool? GoofyMode { get; set; }

    /// <summary>The same under another name in the file, because older settings only have that one.</summary>
    public bool? SillyMode
    {
        get => GoofyMode;
        set => GoofyMode = value;
    }

    /// <summary>In goofy mode: how many seconds after they die, 0 to 10.</summary>
    public float MuteDeadDelay { get; set; } = 2f;

    /// <summary>In goofy mode: our party is heard all the same, wherever that is.</summary>
    public bool NeverMuteParty { get; set; }
    public TransmitMode Mode { get; set; } = TransmitMode.PushToTalk;

    /// <summary>
    /// The key to talk with. It goes wherever "Talk to" points, or, with separate keys, to the people nearby. A key may
    /// be a combination, see <see cref="TalkKey"/>.
    /// </summary>
    public int PttKey { get; set; }

    /// <summary>
    /// On: each place has a key of its own. Null: from older settings, see <see cref="Upgrade"/>.
    /// </summary>
    public bool? SeparateKeys { get; set; }
    public bool OneKey => SeparateKeys != true;

    /// <summary>
    /// Only used with separate keys, like the next two: to a channel of a venue or a group. Null: from older settings,
    /// where the first key is for that as well, see <see cref="Upgrade"/>.
    /// </summary>
    public int? ChannelPttKey { get; set; }

    /// <summary>
    /// In older settings the first key can be for a channel as well as the people nearby. Such a key talks to nobody
    /// until the player chooses one for those nearby, where it says whom it reaches.
    /// </summary>
    public bool KeyMoved { get; set; }
    public int PartyPttKey { get; set; }
    public int CallPttKey { get; set; }

    /// <summary>Held to announce, in every mode. Not set at first.</summary>
    public int AnnounceKey { get; set; }

    /// <summary>Mutes the music for us, and brings it back. Not set at first.</summary>
    public int MuteMusicKey { get; set; }
    public int PttTailMs { get; set; } = 150;
    public NewAreaMic NewArea { get; set; } = NewAreaMic.DefaultOff;
    public float MicVolume { get; set; } = 1f;

    /// <summary>0 lets everything through, 1 nothing. See <see cref="MicProcessor.Threshold"/>.</summary>
    public float ActivationThreshold { get; set; } = 0.15f;
    public bool NoiseSuppression { get; set; } = true;
    public string? InputDevice { get; set; }
    public string? OutputDevice { get; set; }
    public float MasterVolume { get; set; } = 1f;

    /// <summary>Of nearby voice.</summary>
    public float AreaVolume { get; set; } = 0.8f;

    /// <summary>
    /// Of voices in a channel of a venue or a group. Null: from older settings, where the one above is for both, see
    /// <see cref="Upgrade"/>.
    /// </summary>
    public float? ChannelVolume { get; set; }
    public float PartyVolume { get; set; } = 1f;
    public bool AutoJoinParty { get; set; }
    public DutyParty? DutyParty { get; set; }
    public bool PartyButtonsLeft { get; set; }
    public AllowCalls AllowCalls { get; set; } = AllowCalls.Contacts;

    /// <summary>
    /// People who are neither friends, Free Company, contacts nor party can invite us to a venue or group.
    /// </summary>
    public bool StrangerInvites { get; set; } = true;
    public bool DoNotDisturb { get; set; }

    /// <summary>A file on this PC that rings instead of the game's linkpearl.</summary>
    public string? RingFile { get; set; }
    public float RingVolume { get; set; } = 0.6f;

    /// <summary>Area voice goes down to LowerAreaTo while someone in the party talks.</summary>
    public bool LowerArea { get; set; } = true;
    public float LowerAreaTo { get; set; } = 0.5f;

    /// <summary>An icon over the head of others whom we hear talking.</summary>
    public bool HeadIcons { get; set; } = true;

    /// <summary>
    /// Over our own, which only we see. Null: from older settings, where the switch above is for both, see <see
    /// cref="Upgrade"/>.
    /// </summary>
    public OwnMicIcon? OwnIcon { get; set; }

    /// <summary>
    /// For our own and all others. Height: moved up from where nameplates start, 1 = the height of a line of text.
    /// Side: the same to the right.
    /// </summary>
    public float HeadIconHeight { get; set; }
    public float HeadIconSide { get; set; }

    /// <summary>In percent.</summary>
    public int HeadIconSize { get; set; } = 100;

    /// <summary>
    /// The two halves of <see cref="GoofyMode"/>, which are switches of their own in older settings. Only <see
    /// cref="Upgrade"/> reads them.
    /// </summary>
    public bool NearbyInDuties { get; set; }
    public bool MuteDead { get; set; }

    /// <summary>Calls ring in duties, too. Otherwise they go to the missed calls until the duty ends.</summary>
    public bool CallsInDuties { get; set; }

    /// <summary>
    /// Entering a house asks the server whether it belongs to a venue or a group, to offer a Join button.
    /// </summary>
    public bool HousePrompts { get; set; } = true;

    /// <summary>Character names everywhere, also of people who have a custom ID.</summary>
    public bool CharacterNames { get; set; }

    /// <summary>The flyers of venues can be looked at. Off: none is ever loaded.</summary>
    public bool ShowFlyers { get; set; } = true;

    /// <summary>
    /// How loud we hear the music that plays, whoever plays it. For our own, the program that it comes from is turned
    /// down, see <see cref="OwnVolume"/>. What others hear stays as it is.
    /// </summary>
    public float MusicVolume { get; set; } = 0.7f;

    /// <summary>
    /// We hear none of it, until this is undone or the volume above is moved. That one stays as it is.
    /// </summary>
    public bool MusicMuted { get; set; }

    /// <summary>The two above together.</summary>
    internal float MusicHeard => MusicMuted ? 0 : MusicVolume;

    /// <summary>
    /// Music gets quieter with distance until it is silent. From inside a house it is muffled on another floor and in
    /// the yard, and stops off the plot. Off: the same everywhere.
    /// </summary>
    public bool MusicProximity { get; set; } = true;

    /// <summary>
    /// The same while we play music ourselves: we hear our own as if it came from the saved booth. One switch shows and
    /// changes the one of the two that counts at the moment, see <see cref="Stage.ByDistance"/>.
    /// </summary>
    public bool MusicProximityPlaying { get; set; }

    /// <summary>
    /// Our music plays for the whole venue, not only for the channel we are in: what the player chose last.
    /// </summary>
    public bool MusicWide { get; set; } = true;

    /// <summary>
    /// Houses we have gone into, and where we last stood before that: about where their door is. It never leaves this
    /// PC.
    /// </summary>
    public Dictionary<string, DoorSpot> Doors { get; set; } = [];
    public const int MostDoors = 200;

    /// <summary>
    /// Whom our announcements are for, by the id of the venue: the id of one of its channels, or "" if the channel that
    /// was chosen is gone, and nothing is chosen now. A venue that isn't in here: all of it.
    /// </summary>
    public Dictionary<string, string> AnnounceTo { get; set; } = [];

    /// <summary>What others go down to while we announce, and our own music while we talk.</summary>
    public float LowerTo { get; set; } = 0.2f;

    /// <summary>The name of the DJ's last source, to find it again.</summary>
    public string? MusicSource { get; set; }

    /// <summary>
    /// What a program gets back that was turned down for <see cref="MusicVolume"/>. The list is replaced and never
    /// changed, because it may just be saved.
    /// </summary>
    public List<LoweredVolume> Lowered { get; set; } = [];

    /// <summary>Seconds, in and out.</summary>
    public float MusicFade { get; set; } = 2f;
    public bool MusicTalkover { get; set; } = true;

    /// <summary>Only read from older settings: the Always Off mode takes its place.</summary>
    public bool MicMuted { get; set; }
    public bool Deafened { get; set; }
    public bool Panic { get; set; }
    public Dictionary<string, PersonSettings> People { get; set; } = [];
    public Dictionary<string, BlockedPerson> Blocked { get; set; } = [];

    /// <summary>What the player wrote about somebody, for themselves. Never sent anywhere.</summary>
    public Dictionary<string, string> Notes { get; set; } = [];
    public const int NoteMost = 200;

    /// <summary>The player's own order of their venues, by id.</summary>
    public List<string> VenueOrder { get; set; } = [];

    /// <summary>The player's own order of their favorites, by id. Empty: by name.</summary>
    public List<string> FavoriteOrder { get; set; } = [];

    /// <summary>The window was shrunk to the small bar.</summary>
    public bool SmallBar { get; set; }
    public ThemeName Theme { get; set; }

    /// <summary>
    /// How much of the game can be seen through our windows, 0 to 100. At 100 everything can still be read.
    /// </summary>
    public int SeeThrough { get; set; }

    /// <summary>
    /// Other colours for the places we talk in, which can be told apart with every kind of colour blindness, and a
    /// small shape for each of them.
    /// </summary>
    public bool Colorblind { get; set; }

    /// <summary>
    /// LPChat is off until the player goes online again: no voice, no connection to the server, and nothing on the
    /// screen but the icon in the game's top bar. It stays like that after logging in, a new start and an update.
    /// </summary>
    public bool Offline { get; set; }
    public const int SmallestText = 80;
    public const int BiggestText = 150;

    /// <summary>
    /// Of the text in our windows, in percent and in steps of ten. Comes on top of the text size chosen in Dalamud.
    /// </summary>
    public int TextSize { get; set; } = 100;
    public const int SmallestBar = 70;
    public const int BiggestBar = 200;

    /// <summary>Of the small window, in percent. It doesn't change the big one.</summary>
    public int SmallBarSize { get; set; } = 100;

    public const int MostExtra = 300;

    /// <summary>
    /// How much wider the small window is than it has to be, 0 to 300, in the size of a window at 100 percent.
    /// </summary>
    public int SmallBarExtra { get; set; }

    /// <summary>By server address and character name.</summary>
    public Dictionary<string, SavedAccount> Accounts { get; set; } = [];

    /// <summary>By server address.</summary>
    public Dictionary<string, KnownServer> Servers { get; set; } = [];
    public List<SavedCommunity> Communities { get; set; } = [];

    /// <summary>Held while Servers is changed, because several threads do that. Not part of the file.</summary>
    internal readonly Lock Gate = new();

    public bool HasConsent => ConsentVersion >= CurrentConsent && RulesVersion >= CurrentRules;

    /// <summary>
    /// What everything asks before it connects, opens a device or draws: the player has agreed, and LPChat isn't
    /// offline.
    /// </summary>
    public bool IsOn => HasConsent && !Offline;

    public void Agree() =>
        (ConsentVersion, RulesVersion, AgreedAt) = (CurrentConsent, CurrentRules, DateTimeOffset.UtcNow);

    public void Withdraw() => (ConsentVersion, RulesVersion, AgreedAt, DutyParty) = (0, 0, null, null);

    /// <summary>
    /// All of it as after installing. It goes through all properties, so new ones are never forgotten. Three things
    /// stay: the newest version that ran here, what other programs still get back, and the player's other identities
    /// with what we know of their servers, because without its key nobody could have the data of an identity deleted
    /// any more.
    /// </summary>
    internal void StartOver()
    {
        var (fresh, newest, others) = (new VoiceSettings(), NewestVersion, Accounts);
        var lowered = Lowered;
        lock (Gate)
        {
            var servers = Servers
                .Where(s => others.Keys.Any(k => k.StartsWith(s.Key + "|", StringComparison.Ordinal)))
                .ToDictionary();
            foreach (var p in typeof(VoiceSettings).GetProperties().Where(p => p.CanWrite))
                p.SetValue(this, p.GetValue(fresh));
            (NewestVersion, Accounts, Servers) = (newest, others, servers);
            Lowered = lowered;
        }
        key = ("", ""); // nor does it stay in memory
        Upgrade();
        UseBuiltIn(builtIn);
    }

    /// <summary>
    /// Brings older settings up to date. Safe to call every time. True if there is something to save.
    /// </summary>
    public bool Upgrade()
    {
        if (MicMuted)
            (Mode, MicMuted) = (TransmitMode.AlwaysOff, false);
        SeparateKeys ??= PartyPttKey != 0 || CallPttKey != 0; // whoever has them keeps them
        if (ChannelPttKey == null)
            (ChannelPttKey, KeyMoved) = (0, SeparateKeys == true && PttKey != 0);
        ChannelVolume ??= AreaVolume;
        OwnIcon ??= HeadIcons ? OwnMicIcon.Always : OwnMicIcon.Never; // whoever wanted no icons gets none
        // Only for whoever had both on. With one alone it would do something that they never chose, like letting
        // strangers in a duty hear them.
        if (GoofyMode == null)
            (GoofyMode, NearbyInDuties, MuteDead) = (NearbyInDuties && MuteDead, false, false);
        var changed = false;

        string Protect(string stored)
        {
            if (stored == "" || Protected.Is(stored))
                return stored;
            try
            {
                stored = Protected.Write(stored);
                changed = true;
            }
            catch (VoiceException)
            { /* tried again at the next start; until then it isn't used */
            }
            return stored;
        }

        AccessKey = Protect(AccessKey);
        if (Typed is { } typed)
            typed.AccessKey = Protect(typed.AccessKey);
        foreach (var account in Accounts.Values)
        {
            account.Secret = Protect(account.Secret);
            // The key is made now and not when we first sign in, because it has to be in the file before the secret is
            // handed in: that works only once.
            if (
                account.Key == ""
                && Protected.Read(account.Secret) != ""
                && Protect(Keys.Make().Private) is var key
                && Protected.Is(key)
            )
                account.Key = key;
        }
        foreach (var c in Communities)
            c.Membership = Protect(c.Membership);

        // in older settings an address can have letters of another alphabet, see AccountClient.Address
        Dictionary<string, T> Rewritten<T>(Dictionary<string, T> kept)
        {
            var next = new Dictionary<string, T>();
            foreach (var (key, value) in kept)
            {
                var end = key.IndexOf('|') is var i and >= 0 ? i : key.Length;
                var rewritten = key;
                try
                {
                    rewritten = AccountClient.Address(ServerPolicy.Validate(key[..end])) + key[end..];
                }
                catch (VoiceException)
                { /* no address: it stays as it is */
                }
                changed |= rewritten != key;
                if (rewritten == key || !kept.ContainsKey(rewritten))
                    next[rewritten] = value;
            }
            return next;
        }

        Accounts = Rewritten(Accounts);
        foreach (var b in Blocked.Values)
            (b.Now, b.Also) = (Rewritten(b.Now), Rewritten(b.Also));
        return changed;
    }
}

public static class ServerPolicy
{
    /// <summary>
    /// The address of a voice server. Plain http is only allowed to this PC or a private address of the local network,
    /// because it doesn't protect the access key on its way.
    /// </summary>
    public static Uri Validate(string url)
    {
        if (
            !Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var address)
            || (address.Scheme != "http" && address.Scheme != "https")
            || address.UserInfo != ""
        )
            throw new VoiceException("bad-server-url");
        if (address.Scheme == "https" || address.IsLoopback)
            return address;
        if (
            System.Net.IPAddress.TryParse(address.Host, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        )
        {
            var bytes = ip.GetAddressBytes();
            if (
                bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
            )
                return address;
        }
        throw new VoiceException("https-required");
    }
}

public sealed class VoiceException(string code, Exception? cause = null) : Exception(code, cause)
{
    public string Code => Message;

    /// <summary>What or whom it is about, if the message to the player needs that.</summary>
    public string About { get; init; } = "";

    /// <summary>
    /// The address where nobody has answered for the server. Null: somebody has, or it is about something else.
    /// </summary>
    internal Uri? Gone { get; init; }
}
