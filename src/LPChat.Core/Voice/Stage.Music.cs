// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// The music that we play ourselves: for the channel we are in, or for the whole venue. The server says which of the
/// two it is, and who else has the whole venue already.
/// </summary>
public sealed partial class Stage
{
    private volatile bool askedWide; // what we asked for last: our own music for the whole venue
    private const int TellAgainMs = 2000;
    private string? toldPlace; // what the server was told last about where we are
    private long tellAgain; // not before this, after it hasn't taken it

    private volatile bool musicGoesOut; // our music does, from its first packet to its end
    private bool switchedOn; // the distance, by a click since then

    /// <summary>
    /// Music gets quieter with distance: our own while we play, and otherwise that of others. The two are kept apart,
    /// but what the player has switched on while they play stays on after that.
    /// </summary>
    public bool ByDistance => musicGoesOut ? settings.MusicProximityPlaying : settings.MusicProximity;

    public void SetByDistance(bool on)
    {
        lock (sync)
            if (musicGoesOut)
                (settings.MusicProximityPlaying, switchedOn) = (on, on);
            else
                settings.MusicProximity = on;
    }

    /// <summary>However it has begun or ended (under the lock).</summary>
    private void MusicGoesOut(bool now)
    {
        if (now == musicGoesOut)
            return;
        if (!now && switchedOn)
        {
            settings.MusicProximity = true;
            owner.Unsaved();
        }
        (musicGoesOut, switchedOn) = (now, false);
        SeeOwnBooth();
    }

    /// <summary>
    /// Our own music comes from the booth for us as well, as loud as for a guest where we stand (under the lock).
    /// </summary>
    private void SeeOwnBooth() =>
        own.Booth =
            sender != null
            && ownId is { } me
            && stage.Dj == me
            && place is { } here
            && here.Dj == me
            && owner.Communities.Current?.Booth != null
                ? Now(here).Volume
                : float.NaN;

    /// <summary>
    /// Who else has the whole venue, or "". Not a DJ in our own channel from whom we may take over: the whole venue
    /// comes with that.
    /// </summary>
    private string WideTaken(StageState current) =>
        current is { Wide: true, DjOutside: false }
        && ((current.Next != null && current.Next == ownId) || owner.Communities.Current is { Me.Owner: true })
            ? ""
            : current.Taken;

    /// <summary>
    /// Our music goes to the whole venue. That is for the server to say; before it has named us, it is what we asked
    /// for.
    /// </summary>
    private bool IsWide(StageState current) => djSeen ? current.Wide : askedWide;

    /// <summary>
    /// Where we are, scrambled: guests who are somewhere else don't hear the music. A venue with a linked house only
    /// hears whether we are in it, in its yard or away. Null: that isn't known, or there is no house and it is a match.
    /// </summary>
    private string? PlayingFrom()
    {
        if (owner.Communities.Current is not { IsGroup: false } community)
            return null;
        if (community.House != null)
            return owner.ToldOfHouse(community);
        return owner.ToldWhere is { } here ? Names.Place(community.Id, here.Room) : null;
    }

    /// <summary>
    /// Starts sending. The server has to agree first; the source is opened after that. While somebody else has the
    /// whole venue it is for this channel.
    /// </summary>
    public void StartMusic(MusicSource source)
    {
        lock (sync)
        {
            if (sender != null || channel.Active is not { } session || channel.Wanted == null)
                return;
            if (session.Traffic.Off)
            {
                note = TrafficStatus.UsedUp;
                return;
            }
            if (owner.QuietByStaff)
            {
                note = "quiet-here";
                return;
            }
            MusicSender? mine = null;
            mine = new(
                source,
                settings,
                () => stage.Announcer == null && owner.TalkingInChannel,
                () => channel.Active is { Traffic.Thrifty: true },
                () => askedWide && stage.Small,
                packet => SendMusic(mine!, packet),
                own
            );
            (sender, playingIn, sourceOpen, note) = (mine, channel.Wanted, false, "");
            (askedWide, toldPlace) = (settings.MusicWide && WideTaken(stage) == "", null);
            TakeStage(mine, session);
        }
    }

    /// <summary>
    /// For the whole venue, or only for the channel we are in, from now on and the next time. Music that is playing
    /// goes on without a break.
    /// </summary>
    public void SetWide(bool on)
    {
        lock (sync)
        {
            settings.MusicWide = on;
            if (sender is not { Stopping: false } mine || (askedWide == on && IsWide(stage) == on))
                return;
            (askedWide, note) = (on, "");
            if (channel.Active is { } s)
                TakeStage(mine, s, again: true);
        }
    }

    /// <param name="why">Shown when it is over, if it wasn't us.</param>
    public void StopMusic(string why = "")
    {
        lock (sync)
        {
            if (sender is not { Stopping: false } mine)
                return;
            mine.Stopping = true;
            _ = Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.MusicFade, 0, 10) + 0.1), owner.Stopping)
                .ContinueWith(
                    _ =>
                    {
                        lock (sync)
                            if (sender == mine)
                                DropMusic(why);
                    },
                    TaskScheduler.Default
                );
        }
    }

    /// <summary>
    /// Offers the stage to another DJ here. Our music goes on until they start. Null takes the offer back.
    /// </summary>
    public void HandOver(string? peerId)
    {
        lock (sync)
            if (channel.Active is { } s)
                _ = Ask(s, "dj-next", new { id = peerId }, (_, error) => note = error ?? "");
    }

    // Under the lock. Also after a lost connection, which gives the stage up. `again`: we have it and only change for
    // whom we play; if that is refused, it stays as it was.
    private void TakeStage(MusicSender mine, VoiceSession session, bool again = false)
    {
        if (!again)
            djSeen = false;
        var before = toldPlace;
        var here = toldPlace = PlayingFrom() ?? toldPlace;
        _ = Ask(
            session,
            "dj",
            new
            {
                on = true,
                wide = askedWide,
                place = toldPlace,
            },
            (answer, error) =>
            {
                if (sender != mine || channel.Active != session)
                    return;
                if (error != null)
                {
                    if (again && toldPlace == here)
                        toldPlace = before; // it hasn't taken that either
                    if (again)
                        (askedWide, note) = (stage.Dj == session.Id && stage.Wide, error);
                    else
                        DropMusic(error);
                    return;
                }
                if (sourceOpen)
                    return;
                sourceOpen = true;
                _ = Task.Run(() =>
                {
                    try
                    {
                        mine.Open(audio, () =>
                        {
                            lock (sync)
                                if (sender == mine)
                                    DropMusic("music-source-closed");
                        });
                    }
                    catch (Exception e)
                    {
                        owner.Say($"music: {e}");
                        lock (sync)
                            if (sender == mine)
                                DropMusic((e as VoiceException)?.Code ?? "music-capture-failed");
                    }
                });
            }
        );
    }

    /// <summary>
    /// The only place music leaves this PC: only while the server says that on this connection the DJ is us.
    /// </summary>
    private void SendMusic(MusicSender from, byte[] packet)
    {
        lock (sync)
        {
            if (sender != from || channel.Active is not { } session || stage.Dj != session.Id)
                return;
            // we have gone somewhere else, and the music with us
            if (PlayingFrom() is { } here && here != toldPlace && Environment.TickCount64 >= tellAgain)
                TellPlace(from, session, here);
            session.SendPacket(packet); // once: the server passes it on
            MusicGoesOut(true);
        }
    }

    /// <summary>
    /// The server doesn't take it when somebody has said too much. What it has then is what it was told before, so a
    /// little later it hears where we are by that time (under the lock).
    /// </summary>
    private void TellPlace(MusicSender mine, VoiceSession session, string here)
    {
        var before = toldPlace;
        toldPlace = here;
        _ = Ask(
            session,
            "dj",
            new
            {
                on = true,
                wide = askedWide,
                place = here,
            },
            (_, error) =>
            {
                if (error != null && sender == mine && channel.Active == session && toldPlace == here)
                    (toldPlace, tellAgain) = (before, Environment.TickCount64 + TellAgainMs);
            }
        );
    }

    /// <summary>At once and without a fade (under the lock).</summary>
    internal void EndMusic(string why = "") => DropMusic(why);

    /// <summary>Ends our music at once (under the lock).</summary>
    private void DropMusic(string why)
    {
        if (sender is not { } mine)
            return;
        (sender, playingIn, note) = (null, null, why);
        MusicGoesOut(false);
        // on another thread: it waits for the capture thread, which may be waiting for our lock
        closing = Task.WhenAll(closing, Task.Run(() => owner.Close(mine)));
        _ = channel.Active?.TellAsync("dj", new { on = false });
    }
}
