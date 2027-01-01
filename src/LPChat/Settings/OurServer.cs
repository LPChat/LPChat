// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using LPChat.Core;

namespace LPChat;

/// <summary>
/// The server that this plugin was built for, if it was built for one, see OfficialServer in LPChat.csproj. Then nobody
/// types in a connection code, and no text speaks of one, see <see cref="OurTexts"/>.
/// </summary>
internal static class OurServer
{
    /// <summary>Null: players type in the code of a server. Only tests change it.</summary>
    public static ConnectionCode? Code { get; set; } = ConnectionCode.BuiltInto(typeof(OurServer).Assembly);

    public static bool IsBuiltIn => Code != null;
}
