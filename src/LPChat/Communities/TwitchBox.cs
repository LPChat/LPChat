// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The player's own Twitch name on the Music tab, for DJs and owners, and the only way to open somebody's channel. Only
/// a name is typed, sent or shown, and nothing is loaded from Twitch.
/// </summary>
internal sealed class TwitchBox(Shared shared)
{
    private const string Site = "twitch.tv/";

    private static readonly Regex pastedAddress = new(
        @"^(?:https?://)?(?:www\.|m\.)?twitch\.tv/([^/?#]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private readonly Profiles profiles = shared.Voice.Profiles;
    private string typed = "";
    private Task? sending;
    private long lastDrawn;

    /// <summary>The address of somebody's channel, the only one that is opened.</summary>
    public static string Address(string name) => "https://www." + Site + name;

    /// <summary>The same, as people read it.</summary>
    public static string Shown(string name) => Site + name;

    /// <summary>
    /// Opens a channel in the player's own browser, and only on a click. Nothing but a valid name gets into the
    /// address.
    /// </summary>
    public void Watch(string name)
    {
        if (Profile.IsTwitch(name))
            shared.Browse(new(Address(name)));
    }

    /// <summary>
    /// The name in what was typed, which can be a pasted address. What is left can still be no valid name.
    /// </summary>
    internal static string NameIn(string typed) =>
        pastedAddress.Match(typed.Trim()) is { Success: true } match
            ? match.Groups[1].Value
            : typed.Trim().TrimEnd('/');

    public void Draw()
    {
        var now = Environment.TickCount64;
        if (now - lastDrawn > 1000)
            profiles.Refresh(); // it has just come into view, and the link may have changed since
        lastDrawn = now;
        var (name, idle) = (profiles.Own.Twitch, sending is not { IsCompleted: false });
        Theme.Box();
        var at = ImGui.GetCursorScreenPos();
        Theme.Put(at, "Your Twitch", Theme.Text, bold: true);
        Theme.Put(at + new Vector2(Theme.Wide("Your Twitch ", bold: true), 0), "(optional)", Theme.Dim);
        ImGui.Dummy(new(Theme.Room, Theme.High(Size.Normal)));
        Theme.Gap(4);
        if (name != "")
        {
            DrawSentence("Guests see a Twitch icon beside your name. It opens", Shown(name));
            Theme.Gap(10);
            if (Theme.Button("twitch-remove", "Remove link", Kind.Bad, enabled: idle))
                Send("", "Twitch link removed.");
        }
        else
        {
            Theme.Words("Add it, and guests can click an icon beside your name to watch.", Theme.Dim);
            Theme.Gap(10);
            at = ImGui.GetCursorScreenPos();
            Theme.Put(at + new Vector2(0, MathF.Round((Theme.Px(38) - Theme.High(Size.Normal)) / 2)), Site, Theme.Dim);
            ImGui.SetCursorScreenPos(at + new Vector2(Theme.Wide(Site) + Theme.Px(6), 0));
            // Room for a whole address with everything behind it: text that is too long isn't cut off when it is
            // pasted, it is refused.
            if (Theme.Ask("twitch-name", "your name", ref typed, 300, "Save", idle, buttonId: "twitch-save"))
            {
                if (NameIn(typed) is var wanted && Profile.IsTwitch(wanted))
                    Send(wanted, "Twitch link added.");
                else
                    shared.Say(Texts.Explain("bad-twitch"), true);
            }
        }
        Theme.EndBox();
    }

    private void Send(string name, string message) =>
        sending = profiles
            .SetTwitch(name)
            .ContinueWith(
                task =>
                {
                    var error = task.IsCompletedSuccessfully ? task.Result : "server-unreachable";
                    if (error == null)
                        typed = "";
                    shared.Say(error == null ? message : Texts.Explain(error), error != null);
                },
                TaskScheduler.Default
            );

    /// <summary>
    /// A sentence that ends with an address in bold. One that is wider than the line is broken somewhere, like every
    /// long word.
    /// </summary>
    private static void DrawSentence(string text, string address)
    {
        var (at, width, line, space) = (
            ImGui.GetCursorScreenPos(),
            MathF.Min(Theme.Room, Theme.Txt(60 * 8.6f)),
            Theme.High(Size.Normal),
            Theme.Wide(" ")
        );
        var spot = Vector2.Zero;

        void Word(string word, float reserved, Vector4 color, bool bold = false)
        {
            var wordWidth = Theme.Wide(word, bold: bold);
            if (spot.X > 0 && spot.X + wordWidth + reserved > width)
                spot = new(0, spot.Y + line);
            Theme.PutCut(at + spot, width - reserved, word, color, bold: bold);
            spot.X += MathF.Min(wordWidth, width - reserved);
        }

        foreach (var word in text.Split(' '))
        {
            Word(word, 0, Theme.Dim);
            spot.X += space;
        }
        var fits = Theme.Wide(address, bold: true) + Theme.Wide(".") <= width;
        if (fits)
        {
            Word(address, Theme.Wide("."), Theme.Text, bold: true);
            Theme.Put(at + spot, ".", Theme.Dim);
        }
        ImGui.Dummy(new(width, spot.Y + line));
        if (!fits)
            Theme.Words(address + ".", Theme.Text, width: width, bold: true);
    }
}
