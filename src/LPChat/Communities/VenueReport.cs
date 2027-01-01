// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The form to report a venue or group to LPChat staff, for its name, bio, tags or Discord, or for its flyer or banner.
/// Only one is open at a time. For a person there is <see cref="ReportForm"/>.
/// </summary>
internal sealed class VenueReport(Shared shared)
{
    private const int LongestText = 300;
    private static readonly (string Code, string Label) minor = ("minor", "Sexual content involving a minor");

    private static readonly (string Code, string Label)[] venueReasons =
    [
        ("hate", "Hate speech or slurs"),
        minor,
        ("adult", "18+ without the tag"),
        ("scam", "Scam, advertising or a bad Discord link"),
        ("posing", "Pretending to be another venue"),
    ];

    /// <summary>A group has a name, a bio and tags, and no Discord.</summary>
    private static readonly (string Code, string Label)[] groupReasons =
    [
        ("hate", "Hate speech or slurs"),
        minor,
        ("adult", "18+ without the tag"),
        ("scam", "Scam or advertising"),
        ("posing", "Pretending to be another group"),
    ];

    private static readonly (string Code, string Label)[] pictureReasons =
    [
        ("nsfw", "Nudity or sex"),
        minor,
        ("hate", "Hate speech or slurs"),
        ("scam", "Scam or advertising"),
    ];

    private string place = "";

    private int reason;
    private LongField words = new(LongestText, breaks: 10); // what happened, as the player tells it
    private int lastFrame; // the frame it was drawn in last
    private Task<string?>? sending;

    // ids of the pictures that were reported. An answer comes on another thread
    private readonly ConcurrentDictionary<string, bool> reported = new();

    /// <summary>Where the form for this part of a venue or group opens.</summary>
    public static string PlaceOf(ShownPart part, string communityId) =>
        part switch
        {
            ShownPart.Flyer => "flyer ",
            ShownPart.Banner => "banner ",
            _ => "page ",
        } + communityId;

    public bool In(string where) => place == where;

    /// <summary>Whether this picture was reported since the plugin started.</summary>
    public bool Reported(ServerPicture picture) => reported.ContainsKey(picture.Id);

    /// <summary>The flag opens it and closes it again.</summary>
    public void Toggle(string where) =>
        (place, reason, words, lastFrame) = (
            place == where ? "" : where,
            0,
            new(LongestText, breaks: 10),
            ImGui.GetFrameCount()
        );

    public void Close() => place = "";

    /// <summary>
    /// `where`: as it was opened, with something in it that only this community has. `send`: sends one of the codes and
    /// what the player wrote. If that fails, the error is shown above the voice bar and the form stays. Picture: what
    /// the report is about, if it isn't the page. Boxed: in a box of its own, because there can't be one inside
    /// another.
    /// </summary>
    public void Draw(
        string where,
        string title,
        Func<string, string, Task<string?>> send,
        CommunityKind kind,
        ServerPicture? picture = null,
        bool boxed = true
    )
    {
        if (place != where)
            return;
        var previousFrame = lastFrame;
        // another page or community was on screen meanwhile
        if ((lastFrame = ImGui.GetFrameCount()) - previousFrame > 1)
        {
            Close();
            return;
        }
        var (reasons, busy) = (
            picture != null ? pictureReasons
            : kind == CommunityKind.Group ? groupReasons
            : venueReasons,
            sending is { IsCompleted: false }
        );
        Theme.Gap(10);
        if (boxed)
            Theme.Box();
        Theme.BoxHead(title);
        Theme.Hint("Goes to LPChat staff.");
        Theme.Gap(10);
        const string Send = "Send report";
        const string Sending = "Sending...";
        // the longest reason, and the arrow
        var listWidth = MathF.Min(Theme.Room, reasons.Max(r => Theme.Wide(r.Label)) + Theme.Px(44));
        if (
            Theme.Pick("venue-reason", [.. reasons.Select(r => r.Label)], reasons[reason].Label, listWidth)
                is >= 0
                    and var index
            && !busy
        )
            reason = index;
        Theme.Gap(8);
        words.Draw("venue-report-words", "What happened? (optional)", 3, Theme.Room);
        Theme.Gap(10);
        if (
            Theme.Button(
                "send-venue-report",
                busy ? Sending : Send,
                Kind.Go,
                enabled: !busy,
                width: Theme.TwiceWide(Send, Sending)
            )
        )
            CommunityPage.Then(sending = send(reasons[reason].Code, words.Text.Trim()), () =>
            {
                shared.Say("Report sent");
                if (picture != null)
                    reported[picture.Id] = true;
                // unless another one was opened meanwhile
                if (place == where)
                    Close();
            });
        if (boxed)
            Theme.EndBox();
    }
}
