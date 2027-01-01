// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LPChat.Core;

namespace LPChat;

[Serializable]
public sealed class PluginConfig : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public VoiceSettings Voice { get; set; } = new();
}

/// <summary>
/// What Dalamud starts. Voice chat is only made in a copy that <see cref="Release"/> finds good and with settings that
/// can be read. Otherwise there is only a window that says why.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private readonly IDisposable running; // voice chat, or the window that says why there is none

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commands,
        IFramework framework,
        IClientState client,
        IPlayerState player,
        IObjectTable objects,
        ICondition condition,
        IDataManager data,
        IGameGui gui,
        IContextMenu menu,
        IKeyState keys,
        ITextureProvider textures,
        IDtrBar bar,
        IChatGui chat,
        IPluginLog log
    )
    {
        // before anything is written: may this copy run?
        var config = ReadSettings(pluginInterface);
        var found = Release.Check(
            pluginInterface.AssemblyLocation.DirectoryName!,
            typeof(Plugin).Assembly.GetName().Version!,
            config?.Voice?.NewestVersion ?? ""
        );
        if (
            found.State == ReleaseState.Good
            && (config == null ? pluginInterface.ConfigFile.Exists : config.Voice == null)
        )
            found = found with { State = ReleaseState.NoSettings, Files = [pluginInterface.ConfigFile.FullName] };
        if (found.State != ReleaseState.Good)
        {
            log.Warning(
                $"Not started: this copy is {found.State}. {string.Join(", ", found.Files.Select(Folders.Hide))}"
            );
            running = new Refused(
                pluginInterface,
                commands,
                log,
                new(Texts.Refused(found), [.. found.Files.Select(Folders.Short)])
            );
            return;
        }

        config ??= new(); // the first time
        config.Voice!.UseBuiltIn(OurServer.Code);
        if (config.Voice.NewestVersion != found.Version)
        {
            config.Voice.NewestVersion = found.Version;
            pluginInterface.SavePluginConfig(config);
        }
        VoicePlugin? halfMade = null;
        try
        {
            running = new VoicePlugin(
                pluginInterface,
                commands,
                framework,
                client,
                player,
                objects,
                condition,
                data,
                gui,
                menu,
                keys,
                textures,
                bar,
                chat,
                log,
                config,
                made => halfMade = made
            );
        }
        catch (Exception)
        {
            // all of it or nothing: without a window nobody could turn the microphone off
            halfMade?.Dispose();
            throw;
        }
    }

    public void Dispose() => running.Dispose();

    /// <summary>
    /// Null if there are none yet, and also if the file can't be read: Dalamud throws if it is damaged or held by
    /// another program, and returns null if it is empty or full of zeros. New settings would overwrite it and the
    /// player's key in it, so then nothing starts.
    /// </summary>
    private static PluginConfig? ReadSettings(IDalamudPluginInterface pluginInterface)
    {
        try
        {
            return pluginInterface.GetPluginConfig() as PluginConfig;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// All there is while voice chat is off: a window that says why, the plugin's buttons in Dalamud, and the chat
/// commands.
/// </summary>
internal sealed class Refused : IDisposable
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ChatCommands commands;
    private readonly RefusedWindow window;

    public Refused(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commands,
        IPluginLog log,
        RefusedWindow window
    )
    {
        (this.pluginInterface, this.window) = (pluginInterface, window);
        this.commands = new(commands, log, _ => window.Open = !window.Open, "Voice chat is off. This says why.");
        pluginInterface.UiBuilder.Draw += window.Draw;
        pluginInterface.UiBuilder.OpenMainUi += Show;
        pluginInterface.UiBuilder.OpenConfigUi += Show;
    }

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= window.Draw;
        pluginInterface.UiBuilder.OpenMainUi -= Show;
        pluginInterface.UiBuilder.OpenConfigUi -= Show;
        commands.Dispose();
    }

    private void Show() => window.Open = true;
}

/// <summary>Says what is wrong and what to do.</summary>
internal sealed class RefusedWindow((string Title, string Text, string Todo) says, IReadOnlyList<string> files)
{
    private const int Most = 12;
    public bool Open = true; // opens by itself once, so that nobody wonders where voice is

    public void Draw()
    {
        if (!Open)
            return;
        Theme.Push();
        ImGui.PushStyleColor(ImGuiCol.TitleBg, Theme.Nav);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Theme.Nav);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(20), Theme.Px(16)));
        var visible = ImGui.Begin(
            Texts.Window,
            ref Open,
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize
        );
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
        if (visible)
        {
            var wide = Theme.Px(500);
            Theme.Words(says.Title, Theme.Gold, Size.Big, wide);
            Theme.Gap(8);
            Theme.Words(says.Text, width: wide);
            if (files.Count > 0)
                Theme.Gap(8);
            foreach (var file in files.Take(Most))
                Theme.Words(file, Theme.Dim, Size.Small, wide);
            if (files.Count > Most)
                Theme.Words($"and {files.Count - Most} more", Theme.Dim, Size.Small, wide);
            Theme.Gap(8);
            Theme.Words(says.Todo, width: wide);
            Theme.Gap(8);
            Theme.Words(
                "Until then voice chat stays off: no microphone, no connection, nothing read from the game.",
                Theme.Dim,
                Size.Small,
                wide
            );
        }
        ImGui.End();
        Theme.Pop();
    }
}

/// <summary>
/// The fonts of the windows in every size: made by Dalamud from the font that the player chose there, and the lettering
/// of the name from a file of the plugin.
/// </summary>
internal sealed class Lettering(IUiBuilder ui) : IDisposable
{
    // The letters of European languages, and quotation marks and dashes. Other letters are drawn with Dalamud's own
    // font.
    private static readonly ushort[] letters = [0x20, 0x24F, 0x2010, 0x203A, 0];
    private static readonly ushort[] english = [0x20, 0x7E, 0];
    private const float MarcellusHigh = 1.254f; // the height of a line at font size 1

    private readonly FontLoader windows = new(ui);
    private readonly FontLoader bar = new(ui);

    /// <summary>
    /// Before the windows are drawn, while Dalamud's own font is in use. Until the plugin's fonts are ready, and if
    /// they can't be made, that one is scaled. Zoom: of the small bar, 1 if it isn't there.
    /// </summary>
    public void Begin(float zoom)
    {
        var fit = MathF.Round(Theme.Fit(), 2);
        Theme.Fonts = windows.Begin(fit, Theme.Letters);
        Theme.BarFonts = zoom == 1 ? null : bar.Begin(fit, Theme.Letters * zoom);
    }

    public void End()
    {
        (Theme.Fonts, Theme.BarFonts) = (null, null);
        windows.End();
        bar.End();
    }

    public void Dispose()
    {
        End();
        windows.Dispose();
        bar.Dispose();
    }

    /// <summary>All sizes, loaded together for one text size.</summary>
    private sealed class FontSet : IDisposable
    {
        public readonly (float Fit, float Big) MadeFor;
        private readonly IFontAtlas atlas;
        private readonly IFontHandle[] handles;
        private readonly List<ILockedImFont> locks = [];
        public Letterset Set { get; }

        public FontSet(IUiBuilder ui, float fit, float big)
        {
            MadeFor = (fit, big);
            atlas = ui.CreateFontAtlas(FontAtlasAutoRebuildMode.Async, true, "LPChat");
            handles = [.. Enum.GetValues<Size>().Select(size => Make(atlas, size, fit, big))];
            Set = new(size => locks[(int)size].ImFont, big);
        }

        private static IFontHandle Make(IFontAtlas atlas, Size size, float fit, float big) =>
            atlas.NewDelegateFontHandle(build =>
                build.OnPreBuild(toolkit =>
                {
                    if (size != Size.Logo)
                        toolkit.AddDalamudDefaultFont(
                            -Theme.Usual(size) * big / 16 * fit,
                            Theme.Reads(size) ? letters : english
                        ); // negative: times the size chosen in Dalamud
                    else
                        toolkit.AddFontFromStream(
                            typeof(Lettering).Assembly.GetManifestResourceStream("LPChat.MarcellusSC.ttf")!,
                            new()
                            {
                                SizePx = Theme.Usual(size) * big / 16 * MarcellusHigh * UiBuilder.DefaultFontSizePx,
                                GlyphRanges = english,
                            },
                            false,
                            "LPChat"
                        );
                })
            );

        /// <summary>For this frame. False while one of them is still loading.</summary>
        public bool Lock()
        {
            foreach (var handle in handles)
            {
                if (handle.TryLock(out _) is not { } font)
                {
                    Unlock();
                    return false;
                }
                locks.Add(font);
            }
            return true;
        }

        public void Unlock()
        {
            foreach (var l in locks)
                l.Dispose();
            locks.Clear();
        }

        public void Dispose()
        {
            Unlock();
            foreach (var h in handles)
                h.Dispose();
            atlas.Dispose();
        }
    }

    /// <summary>
    /// The fonts in use, and those that are being loaded in another size. Until these are ready the ones in use are
    /// stretched, so nothing flickers.
    /// </summary>
    private sealed class FontLoader(IUiBuilder ui) : IDisposable
    {
        private FontSet? current;
        private FontSet? loading;

        public Letterset? Begin(float fit, float big)
        {
            if (!Theme.Resizing && (loading ?? current)?.MadeFor != (fit, big))
            {
                loading?.Dispose();
                loading = new(ui, fit, big);
            }
            if (loading?.Lock() == true)
            {
                current?.Dispose();
                (current, loading) = (loading, null);
                return current.Set;
            }
            return current?.Lock() == true ? current.Set : null;
        }

        public void End() => current?.Unlock();

        public void Dispose()
        {
            current?.Dispose();
            loading?.Dispose();
        }
    }
}

/// <summary>
/// Reads the game (login, zone, visible players) and draws the window. Never sends input or packets to the game.
/// </summary>
internal sealed class VoicePlugin : IDisposable
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ChatCommands commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly GameReader game;
    private readonly PluginConfig config;
    private readonly VoiceController voice;
    private readonly MainWindow mainWindow;
    private readonly Lettering lettering;
    private readonly Shared shared;
    private readonly TopBar topBar;
    private readonly IKeyState keys;
    private static readonly VirtualKey[] arrows = [VirtualKey.LEFT, VirtualKey.RIGHT];
    private static readonly VirtualKey[] upDown = [VirtualKey.UP, VirtualKey.DOWN];
    private readonly PartyOverlay partyOverlay;
    private readonly GameMenu gameMenu;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IContextMenu menu;
    private readonly CallBox callBox;
    private readonly HouseBox houseBox;
    private readonly HeadIcons headIcons;
    private readonly FloorRing floorRing;
    private readonly Ringer ringer;
    private readonly FileDialogManager files = new();
    private readonly PartyTracker partyTracker;
    private long nextLocation;
    private long nextNearby;
    private long nextFriends;
    private long nextSave;
    private NearbyPause lastPause;
    private readonly HeldKeys heldKeys;
    private readonly OurEscape escape;

    // Dalamud can still call a handler here if Dispose runs while that event is being raised. Then it does nothing.
    private bool disposed;

    /// <param name="begun">Gets this before anything is made, so that it can be disposed if something can't be
    /// made.</param>
    public VoicePlugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commands,
        IFramework framework,
        IClientState client,
        IPlayerState player,
        IObjectTable objects,
        ICondition condition,
        IDataManager data,
        IGameGui gui,
        IContextMenu menu,
        IKeyState keys,
        ITextureProvider textures,
        IDtrBar bar,
        IChatGui chat,
        IPluginLog log,
        PluginConfig config,
        Action<VoicePlugin> begun
    )
    {
        begun(this);
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.client = client;
        this.menu = menu;
        this.keys = keys;
        this.chat = chat;
        this.log = log;
        this.config = config;
        NativeFiles.Folder = pluginInterface.AssemblyLocation.DirectoryName!;

        game = new(client, player, objects, condition, data, gui);
        var audio = new WindowsAudio();
        voice = new(config.Voice, audio, m => log.Information(m));
        partyTracker = new(voice: voice);
        shared = new Shared(config.Voice, voice, audio, page => Dalamud.Utility.Util.OpenLink(page.AbsoluteUri), Save)
        {
            Still = () => pluginInterface.UiBuilder.ShouldUseReducedMotion,
            Game = (game.Worlds, game.Address),
        };
        gameMenu = new(shared);
        shared.MakeTexture = async jpeg =>
        {
            var made = await textures.CreateFromImageAsync(jpeg, "LPChat picture");
            return new(made.Handle, made);
        };
        PersonName.Pictures = new(painted =>
        {
            var made = textures.CreateFromRaw(
                RawImageSpecification.Rgba32(painted.Width, painted.Height),
                painted.Dots,
                "LPChat ID"
            );
            return new(made.Handle, made);
        });
        shared.Logo = () =>
            textures.GetFromManifestResource(typeof(Plugin).Assembly, "LPChat.logo-large.png").GetWrapOrDefault()
                is { } large
                ? large.Handle
                : default;
        shared.ChoosePicture = ChoosePicture;
        // without a folder no pictures are kept
        voice.Flyers.Folder = pluginInterface.GetPluginConfigDirectory() is { Length: > 0 } own
            ? Path.Combine(own, "flyers")
            : null;
        voice.Pictures.Folder = voice.Flyers.Folder is { } flyers
            ? Path.Combine(Path.GetDirectoryName(flyers)!, "pictures")
            : null;
        ringer = new(
            config.Voice,
            voice,
            new Linkpearl(path => data.GetFile(path)?.Data, m => log.Information(Folders.Hide(m))).Load,
            GameReader.PlayChatSound
        );
        callBox = new(shared);
        houseBox = new(shared);
        headIcons = new(shared, game.Heads, game.Covered, game.Windows);
        lettering = new(pluginInterface.UiBuilder);
        mainWindow = new(shared, ringer, ChooseSound)
        {
            Open = !config.Voice.HasConsent || !config.Voice.AskedAutoJoin,
            Logo = () =>
                textures.GetFromManifestResource(typeof(Plugin).Assembly, "LPChat.logo.png").GetWrapOrDefault()
                    is { } picture
                    ? picture.Handle
                    : default,
        };
        floorRing = new(config.Voice, shared.Ring, game.Floor, GameReader.Ground, game.Windows);
        partyOverlay = new(shared, game.Windows);
        heldKeys = new(shared, mainWindow, callBox);
        escape = new(mainWindow, shared.Menu);
        topBar = new(bar, gui, textures, shared, mainWindow, game.Windows, m => log.Warning(Folders.Hide(m)));
        shared.Offline.Went += files.Reset;

        this.commands = new(
            commands,
            log,
            OnCommand,
            $"Open or close LPChat. These can follow it, also in a macro: {string.Join(", ", Actions.Words.Select(w => w.Word).Where(w => w != ""))}. LPChat's own Settings > Commands says what each one does."
        );
        shared.ShortCommand = this.commands.HasShort;
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += Show;
        pluginInterface.UiBuilder.OpenConfigUi += Show;
        framework.Update += OnUpdate;
        client.Logout += OnLogout;
        client.TerritoryChanged += OnTerritory;
        menu.OnMenuOpened += OnMenuOpened;
    }

    /// <summary>Also for one whose constructor failed halfway.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            // The microphone first, whatever goes wrong with the rest. Nothing in the controller needs the game thread,
            // so waiting here cannot deadlock.
            Task.Run(async () =>
                {
                    if (voice != null)
                        await voice.DisposeAsync();
                    NativeFiles.Unload();
                })
                .Wait(TimeSpan.FromSeconds(12));
        }
        finally
        {
            framework.Update -= OnUpdate;
            client.Logout -= OnLogout;
            client.TerritoryChanged -= OnTerritory;
            menu.OnMenuOpened -= OnMenuOpened;
            pluginInterface.UiBuilder.Draw -= Draw;
            pluginInterface.UiBuilder.OpenMainUi -= Show;
            pluginInterface.UiBuilder.OpenConfigUi -= Show;
            commands?.Dispose();
            topBar?.Dispose();
            shared?.Textures.Dispose();
            PersonName.Pictures?.Dispose();
            PersonName.Pictures = null;
            lettering?.Dispose();
            // OnUpdate saves only every few seconds, so the last changes may not be in the file yet.
            try
            {
                if (voice?.TakeUnsaved() == true)
                    Save();
            }
            catch (Exception e)
            {
                log.Warning($"What changed in the last few seconds could not be saved: {Folders.Hide(e.Message)}");
            }
        }
    }

    /// <summary>The button in Dalamud's list. Like the command alone, it ends being offline.</summary>
    private void Show()
    {
        shared.Offline.Back();
        mainWindow.Open = true;
    }

    private void Save()
    {
        var lowered = config.Voice.Lowered;
        pluginInterface.SavePluginConfig(config);
        voice.Stage.Saved(lowered);
    }

    private void Draw()
    {
        if (disposed)
            return;
        var status = voice.Status(drawing: true); // one snapshot per frame for all windows
        lettering.Begin(mainWindow.Zoom);
        PersonName.Pictures?.Begin();
        try
        {
            if (shared.Offline.Draw(status, DrawTopBar))
                return;
            mainWindow.Draw(status);
            callBox.Draw(status, mainWindow.ShowsCalls);
            shared.Invites.Draw(status, mainWindow.ShowsPages || callBox.Shown);
            houseBox.Draw(status);
            DrawTopBar();
            shared.Menu.Draw();
            files.Draw();
            if (!config.Voice.HasConsent || !client.IsLoggedIn)
                return;
            floorRing.Draw(status);
            headIcons.Draw(status);
            if (status.PartyInfo.InParty)
                partyOverlay.Draw(
                    game.PartyList(ImGui.GetMainViewport().Pos, who: status.Party.Where is Destination.Party),
                    status
                );
        }
        finally
        {
            lettering.End();
        }
    }

    private void DrawTopBar()
    {
        if (client.IsLoggedIn)
            topBar.Draw();
    }

    private void ChooseSound(Action<string> chosen)
    {
        shared.Unsaved.Picking = false; // it takes the place of the other one
        files.OpenFileDialog("Choose a ringtone", "Sound files{.mp3,.wav,.m4a,.wma,.flac,.aac},.*", (ok, path) =>
        {
            if (ok)
                chosen(path);
        });
    }

    private void ChoosePicture(Action<string> chosen)
    {
        shared.Unsaved.Picking = true;
        files.OpenFileDialog("Choose a picture", "Pictures{.png,.jpg,.jpeg},.*", (ok, path) =>
        {
            if (ok)
                chosen(path);
            shared.Unsaved.Picking = false;
        });
    }

    private void OnLogout(int type, int code)
    {
        if (!disposed)
            voice.OnLogout();
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (disposed || shared.Offline.Is || game.MenuTarget(args) is not { } player)
            return;
        foreach (var (label, click) in gameMenu.For(player, ImGui.GetMousePos))
            args.AddMenuItem(
                new MenuItem
                {
                    Name = label,
                    PrefixChar = 'V',
                    OnClicked = _ =>
                    {
                        if (!disposed && !shared.Offline.Is)
                            click();
                    },
                }
            );
    }

    private void OnTerritory(uint territory)
    {
        if (!disposed)
            nextLocation = 0;
    }

    /// <summary>
    /// The player's data on the server is deleted. The settings are saved at once, or the next start would sign in with
    /// an ID that no longer exists.
    /// </summary>
    private void OnDeleted(bool settingsToo)
    {
        Save();
        if (settingsToo) // the flyers kept on this PC
            _ = VoiceController.RemoveAsync(Path.Combine(pluginInterface.ConfigDirectory.FullName, "flyers"));
        shared.Go(Page.Nearby);
        // only this player sees it, and nothing is said while we are offline
        if (!shared.Offline.Is)
            chat.Print("The server has deleted your data. Voice is off until you agree again.", "LPChat");
    }

    /// <summary>
    /// Typed: what follows /lpchat or /lpc. Nothing, or an unknown word, opens or closes the window. While we are
    /// offline the command alone goes online again, and with a word after it it does nothing.
    /// </summary>
    private void OnCommand(string typed)
    {
        if (disposed)
            return;
        var word = Actions.Read(typed);
        if (shared.Offline.Is && word == "")
            shared.Offline.Back();
        else if (!shared.Offline.Is && !Actions.Knows(word))
            mainWindow.Open = !mainWindow.Open;
        else if (shared.Actions.Do(word) is { } says)
            // in chat, because no window has to be open for a macro. Only this player sees it
            chat.Print(says, "LPChat");
    }

    /// <summary>
    /// All that is read from the game while we are offline. Who has come with the duty finder can't be seen later, and
    /// nobody gets into a voice with them by itself.
    /// </summary>
    private void FollowParty(long now)
    {
        if (now < nextLocation)
            return;
        nextLocation = now + 250;
        if (game.CharacterName() is { } name)
            partyTracker.Update(game.Party(), game.InDuty, game.Loading, name);
    }

    private void OnUpdate(IFramework _)
    {
        if (disposed)
            return;
        var now = Environment.TickCount64;
        if (voice.Stage.SaveFirst && now >= nextSave)
        {
            nextSave = now + 1000; // only if it can't be written now
            Save();
            nextSave = 0;
        }
        var chatting = GameReader.GameTextInputActive();
        shared.Chatting = chatting;
        if (heldKeys.Tick(client.IsLoggedIn, chatting || ImGui.GetIO().WantTextInput) is { } says)
            chat.Print(says, "LPChat");
        // The only keys that the game doesn't get: an Escape meant for the plugin's window, and an arrow that goes back
        // or forward there or moves a line of a list.
        if (
            escape.Is(
                keys[VirtualKey.ESCAPE] || (PushToTalkKey.GameHasFocus() && PushToTalkKey.IsDown(TalkKey.Esc)),
                chatting
            ) && keys[VirtualKey.ESCAPE]
        )
            keys[VirtualKey.ESCAPE] = false;
        if (mainWindow.TakesArrows && !chatting)
            foreach (var arrow in arrows)
                if (keys.IsVirtualKeyValid(arrow))
                    keys[arrow] = false;
        if (mainWindow.MovesLines && !chatting)
            foreach (var arrow in upDown)
                if (keys.IsVirtualKeyValid(arrow))
                    keys[arrow] = false;
        ringer.Tick();
        if (voice.TakeDeleted() is { } settingsToo)
            OnDeleted(settingsToo);
        if (!config.Voice.HasConsent || !client.IsLoggedIn)
            return;
        if (shared.Offline.Is)
        {
            FollowParty(now);
            return;
        }
        voice.SetQuiet(game.InDuty, game.InCutscene);
        voice.SetInDuty(game.InDuty);
        if (!game.Loading)
            voice.LookAround(game.Reach);
        var pause = game.Pause;
        // at once when a duty or a match begins, before anything is sent about who is around
        if (now >= nextLocation || pause != lastPause)
        {
            nextLocation = now + 250;
            if (game.CharacterName() is { } name)
            {
                lastPause = pause;
                var where = game.Location();
                voice.OnLocation(name, where, pause);
                voice.OnParty(partyTracker.Update(game.Party(), game.InDuty, game.Loading, name), partyTracker.Sure);
            }
        }
        if (now >= nextNearby)
        {
            nextNearby = now + 100;
            voice.UpdateNearby(
                game.Nearby(),
                game.Position,
                game.Dead,
                game.PartyLife(),
                game.InAir
            );
        }
        if (now >= nextFriends)
        {
            nextFriends = now + 5000;
            voice.UpdateFriends(game.Friends());
            if (voice.TakeUnsaved())
                Save();
        }
    }
}
