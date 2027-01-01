// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Linq;
using System.Threading.Tasks;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The box in which the owner of a venue or group chooses the code that people join with. What is typed is looked at at
/// once, and whether somebody has it already is asked when the player pauses.
/// </summary>
internal sealed class OwnCodeBox(Shared shared) : IEdit
{
    private const int Shortest = 4;
    private const int Longest = 20;

    /// <summary>ms after the last key until the server is asked.</summary>
    internal const int PauseMs = 600;

    private readonly VoiceController voice = shared.Voice;
    private string? communityId; // the one it is open for
    private string example = "";
    private string typed = "";
    private long typedAt;
    private volatile string asked = ""; // the last code that the server was asked about
    private volatile Answer? answer;
    private (Task<string?> Answer, string Code)? saving; // Code: "" for back to a random one

    /// <summary>What the server says about a code. Error: why it doesn't say it.</summary>
    private sealed record Answer(string Code, bool Free, string? Error);

    public bool Open => communityId != null;

    public void Toggle(CommunityView community)
    {
        if (Open)
            Close();
        else
        {
            (communityId, example, typed) = (
                community.Id,
                Example(community.Name),
                community.OwnCode ? community.Code : ""
            );
            shared.Unsaved.Add(this);
        }
    }

    public void Close() => (communityId, typed, asked, answer, saving) = (null, "", "", null, null);

    // ---- what was changed and not saved ----

    private static string Own(CommunityView community) => community.OwnCode ? community.Code.ToLowerInvariant() : "";

    private bool Taken => answer is { Free: false, Error: null } said && said.Code == Code;

    public bool Saving => saving != null;

    public bool Changed =>
        !Saving && Code != "" && shared.Now.Communities.Find(communityId) is { } community && Code != Own(community);

    public bool Save()
    {
        if (Fault(Code) != "" || Taken || shared.Now.Communities.Find(communityId) is not { } community)
            return false;
        saving = (voice.Communities.SetCode(community, Code), Code);
        return true;
    }

    public void Leave() => Close();

    /// <summary>As it is meant: capital letters don't matter.</summary>
    private string Code => typed.Trim().ToLowerInvariant();

    /// <summary>What is wrong with it wherever it is used, or "".</summary>
    internal static string Fault(string code)
    {
        foreach (var c in code)
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
                return "Use only letters, numbers and dashes.";
        return code.Length switch
        {
            0 => "",
            < Shortest => $"Too short. Use at least {Shortest}.",
            > Longest => $"Too long. Use at most {Longest}.",
            _ => code[0] == '-' || code[^1] == '-' || code.Contains("--")
                ? "A dash has to be between letters or numbers."
                : "",
        };
    }

    /// <summary>What a code for this name could be, as the hint in the empty field.</summary>
    internal static string Example(string name)
    {
        var plain = string.Concat(name.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == ' '));
        if (plain.StartsWith("the "))
            plain = plain[4..];
        var code = string.Join('-', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return code[..Math.Min(code.Length, Longest)].Trim('-');
    }

    public void Draw(CommunityView community)
    {
        if (communityId != community.Id || !community.Perks || !community.Me.Owner)
        {
            Close();
            return;
        }
        if (saving is ({ IsCompleted: true } done, var saved))
        {
            saving = null;
            if (Finished(done.IsCompletedSuccessfully ? done.Result : "error", saved))
                return;
        }
        var (own, busy) = (Own(community), Saving);
        Theme.Box();
        Theme.BoxHead("Your own code");
        Theme.Hint("4 to 20 letters, numbers or dashes. Capital letters don't matter.");
        Theme.Gap(10);
        var before = typed;
        var fault = Fault(Code);
        var wants = Theme.Ask(
            "own-code",
            example,
            ref typed,
            Longest + 1,
            "Save",
            !busy && fault == "" && !Taken && Code != own
        );
        if (typed != before)
            (typedAt, fault) = (Environment.TickCount64, Fault(Code));
        AskWhetherFree(community, fault == "" && Code != own);
        var (text, good) = Says(own, fault);
        if (text != "")
        {
            Theme.Gap(6);
            Theme.Hint(text, good ? Theme.Live : Theme.Red);
        }
        Theme.Gap(8);
        Theme.Hint("Easy to remember and share. Your old code stops working when you save.");
        if (community.OwnCode)
        {
            Theme.Gap(10);
            if (Theme.Button("random-code", "Go back to a random code", enabled: !busy))
                saving = (voice.Communities.NewCode(community), "");
        }
        shared.Unsaved.Draw(this);
        Theme.EndBox();
        if (wants && typed == before)
            saving = (voice.Communities.SetCode(community, Code), Code);
    }

    /// <summary>
    /// The server has answered. True if it took the code, and then the box is closed. If not, the box says why and
    /// stays as it is.
    /// </summary>
    private bool Finished(string? error, string code)
    {
        if (error == null)
        {
            if (code != "")
                shared.Say($"Your code is {code}. The old one stopped working.");
            Close();
            return true;
        }
        if (code != "")
            (asked, answer) = (code, new(code, false, error == "code-taken" ? null : error));
        return false;
    }

    /// <summary>
    /// Once for each code, and only when nothing was typed for a moment, so that not every letter is asked about.
    /// </summary>
    private void AskWhetherFree(CommunityView community, bool worthIt)
    {
        var code = Code;
        if (!worthIt || code == "" || code == asked || Environment.TickCount64 - typedAt < PauseMs)
            return;
        asked = code;
        var free = false;
        _ = voice
            .Communities.IsFree(community, code, said => free = said)
            .ContinueWith(
                task =>
                {
                    // or a slow answer about an earlier code would take the place of the one about this
                    if (asked == code)
                        answer = new(code, free, task.IsCompletedSuccessfully ? task.Result : "error");
                },
                TaskScheduler.Default
            );
    }

    /// <summary>What stands below the field. Good: it isn't a fault.</summary>
    private (string Text, bool Good) Says(string own, string fault)
    {
        if (fault != "" || Code == "")
            return (fault, false);
        if (Code == own)
            return ("This is your code now.", true);
        if (answer is not { } said || said.Code != Code)
            return ("", true); // not known yet
        return said switch
        {
            { Error: "bad-code" or "refused-word" } => ("That one can't be used.", false),
            { Error: { } error } => (Texts.Explain(error), false),
            { Free: true } => ($"{said.Code} is available.", true),
            _ => ($"{said.Code} is taken.", false),
        };
    }
}
