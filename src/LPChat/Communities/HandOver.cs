// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using LPChat.Core;

namespace LPChat;

/// <summary>
/// Giving a venue or group to somebody else, under Manage and on their card. There is one owner, so whoever gives it
/// away isn't one any more, and is asked twice.
/// </summary>
internal static class HandOver
{
    /// <summary>For the days after a new recovery code was made, the one before it still counts here.</summary>
    public static bool HasNewCode(CommunityView community) =>
        community.HasRecovery && community.NewCodeAt > DateTimeOffset.Now.AddDays(-7);

    public static string Words(CommunityView community) =>
        $"The other person becomes the owner and you become a {Texts.Guest(community)}.{(community.HasRecovery ? $" For 7 days your recovery code still takes it back{(HasNewCode(community) ? ", and so does the one before it" : "")}." : "")}";

    /// <summary>True once it was clicked twice, and then it is on its way.</summary>
    public static bool Button(string id, VoiceController voice, CommunityView community, CommunityPerson person)
    {
        if (!Theme.Twice(id, $"Transfer the {Texts.Noun(community)}", $"Give it to {Who.Name(person.Name)}?"))
            return false;
        voice.Communities.Transfer(community, person);
        return true;
    }
}
