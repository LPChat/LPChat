// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// What contacts, calls, cards, reports, communities and the stage have in common: requests to the server over a
/// connection that may be gone.
/// </summary>
public abstract class LineUser
{
    private protected readonly VoiceController owner;
    private protected readonly VoiceSettings settings;
    private protected readonly Lock sync;

    private protected LineUser(VoiceController owner, Lock sync, VoiceSettings settings) =>
        (this.owner, this.sync, this.settings) = (owner, sync, settings);

    internal int NoteMs = 15_000;
    private long notedAt;

    /// <summary>
    /// How the last request ended: a code, and what it was about. Gone after a while, because it is always in view.
    /// </summary>
    private protected (string Code, string About) Note
    {
        get => Environment.TickCount64 - notedAt < NoteMs ? field : ("", "");
        set
        {
            (field, notedAt) = (value, Environment.TickCount64);
            if (value.Code != "")
                Notes++;
        }
    }

    /// <summary>How many notes there have been, so that the same one twice is news as well.</summary>
    private protected int Notes { get; private set; }

    /// <summary>The server's whole answer, also when it refused. Only while <see cref="Ask"/> calls back.</summary>
    private protected JsonElement? Said { get; private set; }

    /// <summary>
    /// Asks, then calls `then` under the lock with the answer or with an error code. The task gives that code, or null.
    /// `wait`: for an answer that takes longer than others.
    /// </summary>
    private protected Task<string?> Ask(
        VoiceSession? session,
        string what,
        object data,
        Action<JsonElement?, string?> then,
        TimeSpan? wait = null
    ) =>
        Task.Run(async () =>
        {
            JsonElement? answer = null;
            JsonElement? said = null;
            string? error = "server-unreachable";
            if (session != null)
            {
                try
                {
                    var reply = await session.AskAsync(what, data, CancellationToken.None, wait);
                    said = reply;
                    if (Yes(reply, "ok"))
                        (answer, error) = (reply, null);
                    else
                        error = Names.Code(Str(reply, "error"));
                }
                catch (Exception)
                { /* the connection went away while asking */
                }
            }
            lock (sync)
            {
                Said = said;
                try
                {
                    then(answer, error);
                }
                finally
                {
                    Said = null;
                }
            }
            return error;
        });

    /// <summary>The text under this name. "" if there is none, or if it is longer than that.</summary>
    internal static string Str(JsonElement j, string name, int most = 1000) =>
        j.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
        && v.GetString() is { } s
        && s.Length <= most
            ? s
            : "";

    /// <summary>The whole number under this name, if it lies between these two.</summary>
    internal static int? Number(JsonElement json, string name, int least, int most) =>
        json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
        && number >= least
        && number <= most
            ? number
            : null;

    /// <summary>The object under this name.</summary>
    internal static JsonElement? Part(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object
        && json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    /// <summary>A moment in milliseconds since 1970.</summary>
    internal static DateTimeOffset? TimeOf(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var ms)
        && ms is > 0 and < 4_000_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;

    internal static bool Yes(JsonElement j, string name) =>
        j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The entries of a list, up to a limit, because the windows go through all of them for every picture.
    /// </summary>
    internal static IEnumerable<JsonElement> Each(JsonElement j, string name) =>
        j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray()
                .Take(
                    name is "servers" ? 100
                    : name is "channels" ? 50
                    : 1000
                )
            : [];

    /// <summary>The entries of a list of people, channels and the like. Whatever is no object is left out.</summary>
    internal static IEnumerable<JsonElement> Things(JsonElement j, string name) =>
        Each(j, name).Where(e => e.ValueKind == JsonValueKind.Object);
}
