// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// What flyers and the pictures of supporters have in common: they come from the voice server, and new ones go there,
/// piece by piece, each after the answer to the one before. Some of them are kept on this PC.
/// </summary>
public abstract class PictureLine : LineUser
{
    /// <summary>Bytes in one piece, and how many pieces one can have.</summary>
    internal const int Piece = 16_000,
        Pieces = 40;

    // ms: before another try after a refusal, after a lost connection and for one piece, and the most for a whole one
    internal int AgainMs = 60_000;
    internal int SoonMs = 5000;
    internal int PauseMs = 1000;
    internal int WholeMs = 60_000;
    private protected const string Gone = "server-unreachable";
    private protected const string Unfit = "bad-picture";
    private protected readonly RoomSlot line;
    private protected readonly PictureFolder files;

    private protected PictureLine(
        VoiceController owner,
        Lock sync,
        VoiceSettings settings,
        RoomSlot line,
        PictureFolder files
    )
        : base(owner, sync, settings) => (this.line, this.files) = (line, files);

    /// <summary>Where they are kept on this PC. Null: nowhere.</summary>
    public string? Folder
    {
        get => files.Folder;
        set => files.Folder = value;
    }

    internal string NameOf(ServerPicture picture) => files.NameOf(picture);

    /// <summary>
    /// Asks for all of it. Question: what to ask for this piece. Wanted: is asked under the lock after each piece, and
    /// false ends it. Gives the picture if it has passed all checks, or a code that says why there is none.
    /// </summary>
    private protected async Task<(byte[]? Jpeg, string Why)> Fetch(
        VoiceSession? session,
        string what,
        Func<int, object> question,
        ServerPicture picture,
        Func<bool> wanted
    )
    {
        var (whole, at, of, tries, until) = (new byte[picture.Bytes], 0, 1, 5, Environment.TickCount64 + WholeMs);
        for (var n = 0; n < of; )
        {
            byte[]? piece = null;
            var error = await Ask(session, what, question(n), (answer, _) =>
            {
                // which piece it is and how many there are, and that has to stay as it was
                if (
                    answer is { } json
                    && Number(json, "n") == n
                    && Number(json, "of") is { } said
                    && (n == 0 ? said is > 0 and <= Pieces : said == of)
                )
                    (piece, of) = (Data(json), said);
            });
            lock (sync)
                if (!wanted())
                    return (null, "");
            if (error == "too-fast" && tries-- > 0)
            {
                await Task.Delay(PauseMs);
                continue;
            }
            if (error != null)
                return (null, error == "too-fast" ? "too-many-attempts" : error);
            if (piece == null || piece.Length > whole.Length - at || Environment.TickCount64 > until)
                return (null, Unfit);
            piece.CopyTo(whole, at);
            at += piece.Length;
            n++;
        }
        return at == whole.Length && PlainJpeg.Is(whole, picture) ? (whole, "") : (null, Unfit);
    }

    private static int? Number(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;

    /// <summary>`Str` gives nothing for a text as long as this, so it has a limit of its own.</summary>
    private static byte[]? Data(JsonElement json) =>
        json.TryGetProperty("data", out var text)
        && text.ValueKind == JsonValueKind.String
        && text.TryGetBytesFromBase64(out var bytes)
        && bytes.Length is > 0 and <= Piece
            ? bytes
            : null;

    /// <summary>
    /// Sends a new one. Piece: the message for piece n of so many, with its bytes. Percent: is told how much of it is
    /// there. Stop: the player has changed their mind, and without its last piece nothing changes. The task gives the
    /// error code, or null when it worked.
    /// </summary>
    private protected async Task<string?> SendPieces(
        string what,
        Func<int, int, byte[], object> piece,
        byte[] jpeg,
        Action<int> percent,
        CancellationToken stop
    )
    {
        VoiceSession? session;
        lock (sync)
            session = line.Active;
        var (of, tries) = ((jpeg.Length + Piece - 1) / Piece, 5);
        for (var n = 0; n < of; )
        {
            if (stop.IsCancellationRequested)
                return "cancelled";
            percent(n * 100 / of);
            // as bytes, because in a text every + would become six letters
            var data = jpeg[(n * Piece)..Math.Min(jpeg.Length, (n + 1) * Piece)];
            // the answer to the last piece takes longer
            var error = await Ask(
                session,
                what,
                piece(n, of, data),
                (_, _) => { },
                n == of - 1 ? TimeSpan.FromSeconds(40) : null
            );
            if (error == "too-fast" && tries-- > 0)
            {
                await Task.Delay(PauseMs);
                continue;
            }
            if (error != null)
                return error == "too-fast" ? "too-many-attempts" : error;
            n++;
        }
        percent(100);
        return null;
    }
}
