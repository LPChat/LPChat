// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>Music in a venue: playing it, for DJs, and how loud it is for us.</summary>
internal sealed class MusicTab(Shared shared)
{
    private readonly VoiceSettings settings = shared.Settings;
    private readonly VoiceController voice = shared.Voice;
    private const int LookAgain = 2000; // ms
    private Task<IReadOnlyList<MusicSource>>? looking;
    private IReadOnlyList<MusicSource> programs = [];
    private bool looked;
    private long lookedAt;
    private (string Venue, bool Saved, long Since) booth = ("", false, 0); // as it was drawn last, and since when

    public void Draw(CommunityView community, VoiceStatus status, Destination.Channel? here)
    {
        var stage = here != null && status.Channel.State == VoiceState.Connected ? status.Stage : null;
        var announces = community.Me.Staff || community.Me.Dj; // one doesn't make the other
        if (community.Me.Dj)
        {
            DrawPlaying(community, status, stage);
            DrawWhere(community, stage);
            if (community.Me.Owner || voice.Features >= ServerFeatures.BoothByDj)
                DrawBooth(community);
        }
        if (announces)
            Level(
                "lower-to",
                "Lower music and guests to",
                settings.LowerTo,
                x => settings.LowerTo = x,
                "While you hold the megaphone."
            );
        if (community.Me.Dj)
        {
            if (Theme.Switch("talkover", "Lower music when I talk", settings.MusicTalkover))
                shared.Set(() => settings.MusicTalkover = !settings.MusicTalkover);
            DrawFade();
            shared.Twitch.Draw();
        }
        if (announces)
            Theme.Heading("How you hear the music");
        DrawHearing(community, status, stage);
    }

    private void Level(string id, string title, float value, Action<float> set, string hint)
    {
        if (Theme.SliderLine(id, title, ref value, 0, 1, Theme.Percent(value), out var released, hint))
            set(value);
        if (released)
            shared.Save();
    }

    private void DrawPlaying(CommunityView community, VoiceStatus status, StageStatus? stage)
    {
        var music = stage?.Music ?? new(MusicState.Off, "", 0, false, false);
        Theme.Box();
        Theme.BoxHead("Play music");
        if (stage == null)
        {
            var first = community.Channels.FirstOrDefault(c => c.CanEnter);
            Theme.Words("Enter a channel to start playing.", Theme.Dim);
            if (first != null)
            {
                Theme.Gap(10);
                if (Theme.Button("enter-first", $"Enter {first.Name}", Kind.Go, most: Theme.Room))
                    voice.JoinChannel(community, first);
            }
            Theme.EndBox();
            return;
        }
        Theme.Words("Choose the program you play from. Only its sound is sent.", Theme.Dim);
        var dj = stage.DjOutside ? null : stage.Dj; // only a DJ of our own channel is in the way
        if (dj != null)
            Theme.Hint(
                stage.NextIsMe ? $"{Who.Name(dj)} is playing and hands over to you. Start music when you're ready."
                    : community.Me.Owner ? $"{Who.Name(dj)} is playing. Starting your music takes over."
                    : $"{Who.Name(dj)} is playing. They can hand over to you.",
                stage.NextIsMe ? Theme.Live : Theme.Dim
            );
        Theme.Gap(10);
        if (music.State == MusicState.Off)
            Look();
        var source = programs.FirstOrDefault(a => a.Name == settings.MusicSource);
        var isOn = music.State is MusicState.On or MusicState.Starting;
        var action =
            isOn ? "Stop music"
            : dj != null ? "Take over"
            : "Start music";
        if (music.State == MusicState.Off)
        {
            var fieldWidth = Theme.Room - Theme.ButtonWide(action) - Theme.Px(8);
            var below = fieldWidth < Theme.Px(150);
            if (
                Theme.Pick(
                    "music-source",
                    [.. programs.Select(a => a.Name)],
                    settings.MusicSource ?? "Choose a program or input",
                    below ? Theme.Room : MathF.Min(fieldWidth, Theme.Px(320))
                )
                is >= 0
                    and var index
            )
                shared.Set(() => settings.MusicSource = programs[index].Name);
            if (below)
                Theme.Gap(8);
            else
                ImGui.SameLine(0, Theme.Px(8));
        }
        if (isOn)
        {
            if (Theme.Button("music", action, Kind.Bad))
                voice.Stage.StopMusic();
        }
        else if (
            Theme.Button(
                "music",
                action,
                Kind.Go,
                enabled: source != null
                    && music.State == MusicState.Off
                    && (dj == null || stage.NextIsMe || community.Me.Owner),
                tip: dj != null && !stage.NextIsMe && !community.Me.Owner
                        ? "Someone else is playing. They can hand over to you."
                    : source == null ? "Choose where the music comes from first."
                    : ""
            )
        )
            voice.Stage.StartMusic(source!);
        if (music.State == MusicState.Off)
        {
            Theme.Gap(6);
            Theme.Hint("Yours is missing? Play something in it, and it shows up by itself.");
            if (source == null && settings.MusicSource != null && looked)
                Theme.Hint($"{settings.MusicSource} isn't running or is silent.", Theme.Gold);
        }
        if (Texts.StageNote(status) is { Length: > 0 } note && !stage.Note.StartsWith("announcer"))
        {
            Theme.Gap(4);
            Theme.Hint(note, Theme.Gold);
        }
        if (music.State != MusicState.Off)
        {
            Theme.Gap(12);
            Theme.Meter(MicProcessor.Scale(music.Level), 0, music.Clipping ? Theme.Off : Theme.Live);
            Theme.Gap(4);
            if (music.State == MusicState.Starting)
                Theme.Hint("Starting...");
            else if (music.State == MusicState.Stopping)
                Theme.Hint("Fading out...");
            else if (music.Clipping)
                Theme.Hint("Too loud: it distorts for everyone. Turn it down in the program that plays it.", Theme.Off);
            else if (music.Silent)
                Theme.Hint($"No sound comes from {music.Source}. Is it playing?", Theme.Gold);
            else
                Theme.Hint($"Playing {music.Source}. Guests hear it about a third of a second later than you.");
            if (stage.OtherDjs.Count > 0)
            {
                Theme.Gap(10);
                var names = stage.OtherDjs.Select(d => Who.Name(d.Name)).Prepend("Nobody").ToList();
                var next = stage.Next == null ? 0 : stage.OtherDjs.ToList().FindIndex(d => d.Name == stage.Next) + 1;
                var width = Theme.Opt(
                    "Hand over to",
                    "Your music goes on until they start theirs.",
                    MathF.Min(Theme.Px(230), Theme.Room),
                    line: false
                );
                if (Theme.Pick("hand-over", names, names[next], width) is >= 0 and var choice)
                    voice.Stage.HandOver(choice == 0 ? null : stage.OtherDjs[choice - 1].Id);
                Theme.Done();
            }
        }
        Theme.EndBox();
    }

    /// <summary>
    /// Keeps the list up to date while it is on screen: a program that was started or closed comes and goes by itself.
    /// Not while the list is open, or a line would turn into another one under the mouse.
    /// </summary>
    private void Look()
    {
        if (ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            return;
        if (looking is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully)
                programs = done.Result;
            (looking, looked) = (null, true);
        }
        if (looking != null || (looked && Environment.TickCount64 - lookedAt < LookAgain))
            return;
        lookedAt = Environment.TickCount64;
        looking = Task.Run(shared.Audio.MusicSources);
    }

    private static readonly string[] places = ["Whole venue", "This channel"];

    /// <summary>
    /// Who gets our music. One DJ at a time has the whole venue; whoever else plays has their own channel. Only a venue
    /// with a linked house has a yard and a plot.
    /// </summary>
    private void DrawWhere(CommunityView community, StageStatus? stage)
    {
        var (wholeVenue, takenBy) = (stage?.OwnWide ?? settings.MusicWide, stage?.Taken ?? "");
        // not said while somebody else plays in this channel, because then nothing of ours is heard
        var channelHint = stage is { Dj: not null, DjOutside: false } ? "" : " Only people in your channel hear yours.";
        // the title above it says the rest
        var names = Theme.SegWide(places) <= Theme.Room ? places : ["Venue", "Channel"];
        Theme.Opt(
            "Where it plays",
            takenBy != "" ? $"{Who.Name(takenBy)} is already playing for the whole venue.{channelHint}"
                : !wholeVenue ? "Only people in your channel hear it."
                : community.House != null
                    ? "Every channel hears it. It's loudest near you or the DJ booth, muffled on other floors, and fades out farther away."
                : "Every channel hears it. It's loudest near you or the DJ booth.",
            Theme.SegWide(names)
        );
        if (
            Theme.Seg("where", names, wholeVenue ? 0 : 1, Theme.SegWide(names), off: takenBy == "" ? -1 : 0)
            is >= 0
                and var index
        )
            shared.Set(() =>
            {
                if (stage != null)
                    voice.Stage.SetWide(index == 0);
                else
                    settings.MusicWide = index == 0; // music that plays in another venue stays as it is
            });
        Theme.Done();
    }

    /// <summary>
    /// The spot that the music comes from, wherever the DJ goes. Saved once more it moves to where they stand now. The
    /// second click of a double click isn't for the button that has come under the mouse with the first one.
    /// </summary>
    private void DrawBooth(CommunityView community)
    {
        const string Save = "Save this spot";
        const string Clear = "Clear";
        var (saved, now) = (community.Booth != null, Environment.TickCount64);
        if (booth.Venue != community.Id)
            booth = (community.Id, saved, 0);
        else if (booth.Saved != saved)
            booth = (community.Id, saved, now);
        var settled = now - booth.Since > FlyerView.DoubleClickMs;
        Theme.Opt(
            "DJ booth",
            "",
            Theme.ButtonWide(Save) + (saved ? Theme.Px(8) + Theme.ButtonWide(Clear) : 0),
            mark: saved ? "Saved" : ""
        );
        var left = ImGui.GetCursorScreenPos().X;
        if (Theme.Button("save-booth", Save) && settled)
            voice.Communities.SaveBooth(community, true);
        if (saved)
        {
            Theme.Beside(Theme.ButtonWide(Clear));
            if (ImGui.GetCursorScreenPos().Y >= ImGui.GetItemRectMax().Y) // large text in a narrow window
                ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() with { X = left });
            if (Theme.Button("clear-booth", Clear) && settled)
                voice.Communities.SaveBooth(community, false);
        }
        Theme.Done(ImGui.GetItemRectMax().Y + Theme.Px(12));
    }

    private void DrawFade()
    {
        var fade = settings.MusicFade;
        if (Theme.SliderLine("music-fade", "Fade in and out", ref fade, 0, 10, $"{fade:F0} s", out var released))
            settings.MusicFade = MathF.Round(fade);
        if (released)
            shared.Save();
    }

    private void DrawHearing(CommunityView community, VoiceStatus status, StageStatus? stage)
    {
        if (stage is { Playing: false, Dj: { } dj })
        {
            Theme.Box();
            var at = ImGui.GetCursorScreenPos();
            // More about them is known if their name is, from a channel or from the list of people.
            var person = community
                .Channels.SelectMany(c => c.Inside)
                .Concat(community.People)
                .FirstOrDefault(p => p.Name == dj);
            Face.Draw(shared, at + new Vector2(Theme.Px(20)), 40, dj, person?.Look, Theme.Live, behind: Theme.Up);
            var (full, height) = (
                Theme.Room,
                MathF.Max(Theme.Px(40), Theme.High(Size.Normal) + Theme.High(Size.Small))
            );
            var twitch = Marks.Twitch(shared, person, community);
            const float IconSize = 30;
            var room = full - Theme.Px(52) - (twitch == "" ? 0 : Theme.Px(IconSize + 12));
            Theme.PutCut(at + new Vector2(Theme.Px(52), 0), room, Who.Name(dj), Theme.Text, bold: true);
            Theme.PutCut(
                at + new Vector2(Theme.Px(52), Theme.High(Size.Normal)),
                room,
                stage.Wide ? "Playing now in the whole venue" : $"Playing now in {Dock.Channel(status)}",
                Theme.Dim,
                Size.Small
            );
            if (twitch != "")
            {
                ImGui.SetCursorScreenPos(
                    at + new Vector2(full - Theme.Px(IconSize), MathF.Round((height - Theme.Px(IconSize)) / 2))
                );
                if (
                    Theme.Ico(
                        "watch",
                        Icon.Twitch,
                        Theme.Twitch,
                        $"Watch on Twitch: {TwitchBox.Shown(twitch)}",
                        IconSize,
                        IconSize,
                        22
                    )
                )
                    shared.Twitch.Watch(twitch);
                ImGui.SetCursorScreenPos(at);
            }
            ImGui.Dummy(new(1, height));
            Theme.EndBox();
        }
        // for our own music as well, but an input device isn't a program that could be turned down
        var width = Theme.Opt(
            "Music volume",
            "Only changes what you hear."
                + (
                    !community.Me.Dj ? ""
                    : MusicSource.IsInput(settings.MusicSource) ? " It can't turn down your own input."
                    : " Your listeners still hear it at full volume."
                ),
            Theme.Px(270)
        );
        MusicVolume.Draw(shared, "music-volume", width);
        Theme.Done();
        if (
            Theme.Switch(
                "music-proximity",
                "Music gets quieter with distance",
                voice.Stage.ByDistance,
                "Only changes what you hear."
            )
        )
            shared.Set(() => voice.Stage.SetByDistance(!voice.Stage.ByDistance));
        Theme.Gap(12);
        if (stage is { Playing: false, Dj: null })
            Theme.Hint("No music is playing.");
        else if (stage is { Playing: false, At: AtVenue.Away })
            Theme.Hint("You're too far away to hear it.");
    }
}
