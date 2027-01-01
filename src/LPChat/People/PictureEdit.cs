// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The banner of our card and the picture beside our name: chosen on this PC, made small, sent, and taken away again.
/// What was chosen is sent at once, also if the card is closed meanwhile, unless the player cancels it.
/// </summary>
internal sealed class PictureEdit(Shared shared)
{
    private const string Cancelled = "cancelled";

    /// <summary>One picture on its way there, or being taken away. The task gives the error code, or null.</summary>
    private sealed class Job(PictureOf what, bool removes, int opening)
    {
        public readonly PictureOf What = what;
        public readonly bool Removes = removes;
        public readonly int Opening = opening; // in which it was begun
        public readonly CancellationTokenSource Stop = new();
        public Task<string?> Answer = Task.FromResult<string?>(null);

        // changed by the thread that sends it
        public volatile bool Sends; // it was made small
        public volatile int Percent;
    }

    private readonly Profiles mine = shared.Voice.Profiles;
    private Job? job; // one at a time
    private string refused = ""; // why, in words
    private int opening; // another number each time the box closes

    /// <summary>What is on its way goes on.</summary>
    public void Close()
    {
        refused = "";
        opening++;
    }

    /// <summary>
    /// Called once per frame, whatever is on screen. Perks: they aren't over. If they are, nothing more is sent and
    /// there is nothing to say about it.
    /// </summary>
    public void Begin(bool perks)
    {
        if (job == null)
            return;
        if (!perks)
        {
            Cancel();
            return;
        }
        if (!job.Answer.IsCompleted)
            return;
        var (done, code) = (job, job.Answer.IsCompletedSuccessfully ? job.Answer.Result : "error");
        job = null;
        if (code == null)
        {
            if (!done.Removes)
                shared.Say("Saved.");
        }
        else if (done.Opening == opening)
            refused = Explain(code);
        else
            shared.Say(Explain(code), bad: true); // the box is closed, so it is said here
    }

    private static string Explain(string code) =>
        code == "flyer-limit" ? "You changed your pictures too often. Try again later." : FlyerView.Explain(code);

    private void Cancel()
    {
        job?.Stop.Cancel();
        job = null;
    }

    private void Choose(PictureOf what)
    {
        var begun = opening;
        shared.ChoosePicture(path =>
        {
            // the card may be closed by now, or the perks over
            if (begun != opening || job != null || !shared.Voice.Supporter.Status.Perks)
                return;
            var next = new Job(what, removes: false, opening);
            next.Answer = Task.Run(() => Send(next, path));
            (job, refused) = (next, "");
        });
    }

    /// <summary>Not on the game's thread. Of what is drawn it only changes what the job has for that.</summary>
    private async Task<string?> Send(Job job, string path)
    {
        var small = Shrink.Read(path, job.What);
        if (small.Error != "")
            return small.Error;
        if (job.Stop.IsCancellationRequested)
            return Cancelled;
        job.Sends = true;
        return await Read(
            shared.Voice.Pictures.Send(job.What, null, small.Jpeg, done => job.Percent = done, job.Stop.Token)
        );
    }

    private void Remove(PictureOf what) =>
        (job, refused) = (new(what, removes: true, opening) { Answer = Read(shared.Voice.Pictures.Remove(what)) }, "");

    /// <summary>Has our card read again if something is different now, also if it was too late to cancel it.</summary>
    private async Task<string?> Read(Task<string?> answer)
    {
        var code = await answer.ConfigureAwait(false);
        if (code == null)
            mine.Refresh();
        return code;
    }

    // ---- drawing ----

    public void Draw(float inner)
    {
        var own = mine.Own;
        var (banner, face) = (own.Banner != null, own.Look?.Face != null);
        DrawButtons(PictureOf.Banner, "banner", "Upload banner", banner);
        // with something to remove each of them has a line of its own, or nobody could tell what is meant
        if (banner || face)
            Theme.Gap(8);
        else
            Theme.Beside(Theme.ButtonWide("Upload picture"));
        DrawButtons(PictureOf.Face, "face", "Upload picture", face);
        Theme.Gap(6);
        if (job is not { Removes: false })
        {
            Theme.Words("PNG or JPG, up to 20 MB. No NSFW (lewd okay, no nudity or sex).", Theme.Dim, Size.Small, inner);
            if (refused != "")
            {
                Theme.Gap(4);
                Theme.Words(refused, Theme.Off, Size.Small, inner);
            }
            return;
        }
        var word = job.What == PictureOf.Banner ? "banner" : "picture";
        Theme.Words(job.Sends ? $"Sending the {word}, {job.Percent} %" : "Loading...", Theme.Dim, Size.Small, inner);
        Theme.Gap(6);
        if (Theme.Button("picture-cancel", "Cancel"))
            Cancel();
    }

    private void DrawButtons(PictureOf what, string id, string upload, bool there)
    {
        if (Theme.Button(id + "-upload", upload, enabled: job == null))
            Choose(what);
        if (!there)
            return;
        Theme.Beside(Theme.ButtonWide("Remove"));
        if (Theme.Button(id + "-remove", "Remove", Kind.Bad, enabled: job == null))
            Remove(what);
    }
}
