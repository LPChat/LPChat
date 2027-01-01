// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// One of the two switches that others see beside our name: "deafened", for the people in voice with us, and
/// "do-not-disturb", for our contacts. The server gets on or off and never why. A new connection is told again.
/// </summary>
internal sealed class Switch(string what)
{
    private VoiceSession? to;
    private bool told;

    /// <summary>
    /// Under the lock, a few times a second and when a connection has opened. However quickly the player switches, no
    /// more is sent than that, and the last state always is.
    /// </summary>
    public void Tell(VoiceSession? session, bool on)
    {
        if (session != to)
            (to, told) = (session, false);
        if (session == null || told == on)
            return;
        told = on;
        _ = session.TellAsync(what, new { on });
    }
}
