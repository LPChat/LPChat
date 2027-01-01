// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Threading;
using System.Threading.Tasks;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The buttons for the banner of a venue or group. The owner puts one up and takes it away, staff only take it away. A
/// chosen picture is sent at once, also if the box is closed meanwhile, unless the player cancels it.
/// </summary>
internal sealed class BannerEdit(Shared shared)
{
    private const string Upload = "Upload banner";
    private const string Remove = "Remove";
    private const string Cancel = "Cancel";
    private const string Allowed = "PNG or JPG, up to 20 MB. No NSFW (lewd okay, no nudity or sex).";

    /// <summary>A picture on its way there.</summary>
    private sealed class Job(string communityId)
    {
        public readonly string Of = communityId;
        public readonly CancellationTokenSource Stop = new();
        public volatile int Percent = -1; // until it was made small
    }

    private Job? job; // one at a time
    private string? shownId; // whose buttons are on screen

    /// <summary>The buttons are gone. What was chosen for them later on is ignored.</summary>
    public void Close() => shownId = null;

    /// <summary>The player can't have a banner here any more. One for another venue or group goes on.</summary>
    public void Stop(CommunityView community)
    {
        if (shownId == community.Id)
            Close();
        if (job is not { } now || now.Of != community.Id)
            return;
        now.Stop.Cancel();
        Interlocked.CompareExchange(ref job, null, now);
    }

    private static bool MayUpload(CommunityView community) => community.Me.Owner && community.Perks;

    /// <summary>Whether there is anything to press for this player.</summary>
    public static bool Has(CommunityView community) => MayUpload(community) || community.Page.Banner != null;

    public void Buttons(CommunityView community)
    {
        shownId = community.Id;
        if (job is { } now)
        {
            if (Theme.Button("banner-cancel", Cancel))
            {
                now.Stop.Cancel();
                Interlocked.CompareExchange(ref job, null, now);
            }
            return;
        }
        if (MayUpload(community))
        {
            if (Theme.Button("banner-upload", Upload))
                Choose(community);
            if (community.Page.Banner != null)
                Theme.Beside(Theme.ButtonWide(Remove));
        }
        if (community.Page.Banner != null && Theme.Button("banner-remove", Remove, Kind.Bad))
            _ = Tell(shared.Voice.Pictures.Remove(PictureOf.Community, community));
    }

    /// <summary>Below the buttons: what can be picked, or how much of it is there.</summary>
    public void Words(CommunityView community)
    {
        if (job is { } now)
            Theme.Hint(now.Percent < 0 ? "Loading..." : $"Sending the banner, {now.Percent} %");
        else if (MayUpload(community))
            Theme.Hint(Allowed);
    }

    private void Choose(CommunityView community) =>
        shared.ChoosePicture(path =>
        {
            // the box may be closed by now, or another one is on its way
            var next = new Job(community.Id);
            if (shownId == community.Id && Interlocked.CompareExchange(ref job, next, null) == null)
                _ = Task.Run(() => Send(community, path, next));
        });

    /// <summary>Not on the game's thread. Of what is drawn it only changes the job.</summary>
    private async Task Send(CommunityView community, string path, Job mine)
    {
        var small = Shrink.Read(path, PictureOf.Community);
        mine.Percent = 0;
        if (!mine.Stop.IsCancellationRequested)
            await Tell(
                small.Error != ""
                    ? Task.FromResult<string?>(small.Error)
                    : shared.Voice.Pictures.Send(
                        PictureOf.Community,
                        community,
                        small.Jpeg,
                        percent => mine.Percent = percent,
                        mine.Stop.Token
                    ),
                mine.Stop.Token
            );
        Interlocked.CompareExchange(ref job, null, mine);
    }

    /// <summary>How it went is said above the voice bar, wherever the player is by then.</summary>
    private async Task Tell(Task<string?> answer, CancellationToken stop = default)
    {
        await answer.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        var code = answer.IsCompletedSuccessfully ? answer.Result : "error";
        if (!stop.IsCancellationRequested)
            shared.Say(code == null ? "Saved." : Explain(code), bad: code != null);
    }

    private static string Explain(string code) =>
        code == "flyer-limit" ? "The banner was changed too often. Try again later." : FlyerView.Explain(code);
}
