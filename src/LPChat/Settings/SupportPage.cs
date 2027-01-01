// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Globalization;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// How to tip, the code that tells whose tip it is, and until when the perks of a supporter last. Whoever isn't one
/// sees nothing of what only supporters can change.
/// </summary>
internal sealed class SupportPage(Shared shared)
{
    public const string Section = "sup";
    private const string Connecting = "Connecting to the voice server...";
    private const int PatienceMs = 5000;

    /// <summary>An address of our own, whichever voice server is used.</summary>
    private static readonly Uri Kofi = new("https://ko-fi.com/lpchat");

    private readonly VoiceController voice = shared.Voice;
    private string number = "";
    private Task<string?>? sending;
    private string? refused; // why the last number didn't count
    private bool isNew; // that has only just come, and may stand below the edge of the page
    private long? silentSince; // connected, and the server has said nothing about tips

    /// <summary>The page is closed. What was typed stays, and what was said about it goes.</summary>
    public void Hidden() => refused = null;

    public void Draw(VoiceStatus status)
    {
        TakeAnswer();
        var supporter = voice.Supporter.Status;
        // without TipsByAmount any tip gets thirty days
        var older = status.Calls.Line == VoiceState.Connected && voice.Features < ServerFeatures.TipsByAmount;
        Theme.Words("Tips help pay for the server that keeps everyone's voices linked.");
        Theme.Gap(8);
        Theme.Hint(
            (
                older
                    ? "As a thank-you, supporters who tip $3 or more get a few cosmetic perks for 30 days."
                    : "As a thank-you, every $3 you tip gives you 30 days of a few cosmetic perks."
            ) + " Voice, safety and venue tools are always free."
        );
        if (supporter is { Perks: true, Until: { } until })
            Thanks(
                until,
                !supporter.Claims ? ""
                    : older ? " Another tip adds 30 days."
                    : " Every $3 adds 30 days."
            );
        Theme.Heading("How to tip");
        HowTo(status, supporter);
        if (supporter.Claims)
            Forgotten(status);
    }

    /// <param name="another">What one more tip adds. Nothing where no tips are taken.</param>
    private void Thanks(DateTimeOffset until, string another)
    {
        Theme.Gap(16);
        Theme.Box(below: 0);
        Theme.BoxHead("You're a supporter. Thank you!");
        Theme.Hint($"Your perks last until {Day(until)}.{another}");
        Theme.Gap(10);
        if (Theme.Button("edit-profile", "Edit your profile") && voice.CharacterName is { } me)
            shared.Card.Show(me);
        Theme.EndBox();
    }

    /// <summary>Like "Jan 26". With the year if that day comes more than once until then.</summary>
    private static string Day(DateTimeOffset until) =>
        until.LocalDateTime.ToString(
            until > DateTimeOffset.UtcNow.AddYears(1) ? "MMM d, yyyy" : "MMM d",
            CultureInfo.InvariantCulture
        );

    /// <summary>Where there is no code, its line says why, and anybody can tip all the same.</summary>
    private void HowTo(VoiceStatus status, SupporterStatus supporter)
    {
        var hasCode = supporter is { Claims: true, Code: not "" };
        if (hasCode)
        {
            Theme.Opt("1. Copy your code", supporter.Code, Theme.ButtonWide("Copy"));
            if (Theme.Button("tip-code", "Copy"))
                shared.Actions.Copy(supporter.Code, "Code copied.");
        }
        else
            Theme.Opt("1. Copy your code", NoCode(status, supporter), 0, height: 0, fold: false);
        Theme.Done();
        Theme.Opt(
            "2. Tip on Ko-fi",
            hasCode ? "Paste the code in the message, so we know it's you." : "",
            Theme.ButtonWide("Open Ko-fi")
        );
        if (Theme.Button("tip-open", "Open Ko-fi", Kind.Go, tip: "Opens ko-fi.com/lpchat in your browser"))
            shared.Browse(Kofi);
        Theme.Done();
    }

    /// <summary>
    /// Until the server has spoken this only says what we wait for. One that is connected and says nothing about tips
    /// for a while has none.
    /// </summary>
    private string NoCode(VoiceStatus status, SupporterStatus supporter)
    {
        var line =
            status.Calls is { Line: VoiceState.Idle, Error: null } && voice.CharacterName != null
                ? Connecting // the page has only just asked for it
                : Texts.Line(status.Calls);
        silentSince = supporter.Known || line != "" ? null : silentSince ?? Environment.TickCount64;
        var silent = silentSince is { } since && Environment.TickCount64 - since > PatienceMs;
        return supporter.Known || silent ? Texts.Explain("perks-off")
            : line != "" ? line
            : Connecting;
    }

    // ---- a tip without the code ----

    private void Forgotten(VoiceStatus status)
    {
        Theme.Heading("Forgot the code?");
        Theme.Hint("Type the transaction number from your Ko-fi receipt.");
        Theme.Gap(8);
        var line = Texts.Line(status.Calls);
        if (
            Theme.Ask(
                "tip-number",
                "Transaction number",
                ref number,
                Supporter.LongestTransaction,
                sending == null ? "Send" : "Sending...",
                enabled: line == "" && sending == null,
                kind: Kind.Plain,
                buttonId: "tip-send"
            )
        )
            (refused, sending) = (null, voice.Supporter.Claim(number));
        var said = refused != null ? Texts.Explain(refused) : line;
        if (said == "")
            return;
        Theme.Gap(6);
        Theme.Hint(said, refused != null ? Theme.Gold : null);
        if (isNew)
            ImGui.SetScrollHereY(1);
        isNew = false;
    }

    private void TakeAnswer()
    {
        if (sending is not { IsCompleted: true } answer)
            return;
        (sending, refused) = (null, answer.IsCompletedSuccessfully ? answer.Result : "error");
        isNew = refused != null;
        if (isNew)
            return;
        number = "";
        shared.Say("Thank you! Your perks are on.");
    }
}
