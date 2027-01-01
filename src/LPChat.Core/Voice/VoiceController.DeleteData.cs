// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
namespace LPChat.Core;

/// <summary>
/// "Delete my data". Only the player starts it, and only the answer to that very question ends anything here: then
/// voice goes off, nothing connects any more, and we are as on the first day. Nothing else that a server says deletes
/// anything on this PC, see <see cref="RoomSlot.Run"/>.
/// </summary>
public sealed partial class VoiceController
{
    private long questionShownAt = long.MinValue / 2;
    private Task<string?> deleting = Task.FromResult<string?>(null); // it never fails

    // The server was asked, and its answer never came. With this account it can say whether it still knows us.
    private (string Key, SavedAccount Me)? unansweredDelete;

    // 1: the server has deleted us; 2: and the settings on this PC are reset. 0 again once that is taken for saving.
    private int deletedState;

    /// <summary>
    /// The question needs the line, but only if the server knows us: looking at it creates no account.
    /// </summary>
    private bool AsksToDelete =>
        Environment.TickCount64 - Volatile.Read(ref questionShownAt) < 1000 && MyAccount() != null;

    /// <summary>
    /// Called for every frame while the question is on the screen: what has to come first. "": the server can be asked.
    /// "connecting": in a moment. "connect-first": there is no connection, and none is on its way. "offline": nor will
    /// there be one before the player goes online.
    /// </summary>
    public string BeforeDeleting()
    {
        lock (sync)
        {
            if (settings.Offline)
                return "offline";
            Volatile.Write(ref questionShownAt, Environment.TickCount64);
            if (line.Active != null || (unansweredDelete is { } u && u.Key == OwnAccountKey))
                return "";
            return MyAccount() != null && WaitingFor(new Destination.Line()) == null && line.Error == null
                ? "connecting"
                : "connect-first";
        }
    }

    /// <summary>
    /// The key of our account in the settings, for this server and this character. Null if one of them is missing.
    /// </summary>
    private string? OwnAccountKey => name != null && ServerKey is { Length: > 0 } server ? $"{server}|{name}" : null;

    /// <summary>
    /// The server deletes everything it has about the character who is logged in, and once it says so we are as on the
    /// first day. `settingsToo`: what the player has set and noted on this PC goes as well. Gives null when it is done.
    /// Otherwise it gives why not, and nothing is deleted here: what the server answered, "connect-first", "offline",
    /// "delete-unsure" if the connection was gone before the answer came, or "delete-not-yet" if that turned out to be
    /// a no. Another try after "delete-unsure" also succeeds if the server doesn't know us any more.
    /// </summary>
    public Task<string?> DeleteMyData(bool settingsToo)
    {
        lock (sync)
            // one at a time
            return deleting.IsCompleted ? deleting = Task.Run(() => DeleteAsync(settingsToo)) : deleting;
    }

    private async Task<string?> DeleteAsync(bool settingsToo)
    {
        VoiceSession? session;
        SavedAccount? me;
        string key;
        lock (sync)
        {
            if (settings.Offline)
                return "offline";
            if (!settings.HasConsent || OwnAccountKey is not { } here)
                return "connect-first";
            (session, key) = (line.Active, here);
            // our account may be gone here already, because the server didn't know it any more
            me = MyAccount() ?? (unansweredDelete is { } u && u.Key == key ? u.Me : null);
            if (me == null || (session == null && unansweredDelete?.Key != key))
                return "connect-first";
        }
        var error =
            session != null
                ? await AskAsync(session)
                : await StillThereAsync(ServerPolicy.Validate(key[..key.IndexOf('|')]), me);
        lock (sync)
        {
            if (error == null)
                Deleted(key, settingsToo);
            else if (error == "delete-unsure")
                unansweredDelete = (key, me);
            else if (session != null || error == "delete-not-yet")
                unansweredDelete = null; // it knows us, and has said so
        }
        return error;
    }

    private static async Task<string?> AskAsync(VoiceSession session)
    {
        try
        {
            var answer = await session.AskAsync("delete-me", new { }, CancellationToken.None);
            return LineUser.Yes(answer, "ok") ? null : Names.Code(LineUser.Str(answer, "error"));
        }
        catch (Exception)
        {
            return "delete-unsure";
        } // the question may or may not have arrived
    }

    /// <summary>
    /// The answer got lost. If the server doesn't know our key any more, it has deleted us. Signing in this way ends
    /// nothing that is connected.
    /// </summary>
    private async Task<string?> StillThereAsync(Uri server, SavedAccount me)
    {
        try
        {
            await api.SignInAgainAsync(server, me, stop.Token);
            return "delete-not-yet";
        }
        catch (VoiceException e)
        {
            return e.Code == "bad-account" ? null : e.Code;
        }
        catch (Exception)
        {
            return "server-unreachable";
        }
    }

    /// <summary>
    /// The server has nothing of ours any more. Voice goes first: from there on nobody hears us and nothing connects,
    /// whatever comes after. Call under the lock.
    /// </summary>
    private void Deleted(string key, bool settingsToo)
    {
        settings.Withdraw();
        Disconnect();
        Reports.Reset();
        (partyLeft, edge, outside, unansweredDelete) = (false, null, null, null);
        // accounts of other characters and on other servers stay
        var others = new Dictionary<string, SavedAccount>(settings.Accounts);
        others.Remove(key);
        settings.Accounts = others;
        // a saved list of venues and groups would bring the next account back into them
        settings.Communities = [.. settings.Communities.Where(c => c.ServerUrl != settings.ServerUrl)];
        if (settingsToo)
            settings.StartOver();
        accessKeyServer = ServerKey;
        Unsaved();
        SettingsChanged(); // closes the microphone and the speakers
        Interlocked.Exchange(ref deletedState, settingsToo ? 2 : 1);
        log("our data is deleted there, and voice is off");
    }

    /// <summary>
    /// Not null once after the server has deleted us. The settings have to be saved at once, or the next start would
    /// sign in as somebody who isn't there any more. True: they are those of a new install, and what is kept beside
    /// them has to go too, see <see cref="RemoveAsync"/>.
    /// </summary>
    public bool? TakeDeleted() =>
        Interlocked.Exchange(ref deletedState, 0) switch
        {
            1 => false,
            2 => true,
            _ => null,
        };

    /// <summary>
    /// Deletes a folder of ours with all that is in it. Another program, like a virus scanner, may have one of the
    /// files open, so it is tried for a few seconds. False if something is still there.
    /// </summary>
    public static async Task<bool> RemoveAsync(string folder)
    {
        for (var tries = 10; Directory.Exists(folder) && tries > 0; tries--)
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500);
            }
        return !Directory.Exists(folder);
    }
}
