// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Security.Cryptography;
using System.Text;

namespace LPChat.Core;

/// <summary>
/// Pictures from voice servers that are kept in one folder on this PC, only so many files and bytes. Unseen: one that
/// nobody has looked at for this long goes.
/// </summary>
internal sealed class PictureFolder(VoiceSettings settings, int mostFiles, long mostBytes, TimeSpan? unseen = null)
{
    private readonly Lock disk = new();

    /// <summary>Null: nothing is kept.</summary>
    public string? Folder { get; set; }

    /// <summary>These stay, whatever else has to go, and don't count.</summary>
    public Func<IEnumerable<ServerPicture>>? Always { get; set; }

    /// <summary>
    /// The name of its file. It is a hash with the server's address in it, so nothing out of a message gets into a
    /// path.
    /// </summary>
    public string NameOf(ServerPicture picture) =>
        Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{settings.ServerUrl}\n{picture.Id}")).AsSpan(0, 16)
        ) + ".jpg";

    /// <summary>
    /// Where this one belongs, or null for nowhere. Ask before it is loaded: by the time it is here, we can be with
    /// another server.
    /// </summary>
    public string? PathOf(ServerPicture picture) => Folder is { } folder ? Path.Combine(folder, NameOf(picture)) : null;

    /// <summary>With the same checks as for one from the server.</summary>
    public byte[]? Read(string? path, ServerPicture picture)
    {
        if (path == null)
            return null;
        lock (disk)
        {
            try
            {
                if (new FileInfo(path) is not { Exists: true } file)
                    return null;
                if (file.Length == picture.Bytes && File.ReadAllBytes(path) is var jpeg && PlainJpeg.Is(jpeg, picture))
                {
                    // the ones that nobody looks at go first
                    try
                    {
                        file.LastWriteTimeUtc = DateTime.UtcNow;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { /* then it goes a little sooner */
                    }
                    return jpeg;
                }
                file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* then it comes from the server */
            }
            return null;
        }
    }

    /// <summary>
    /// Wanted: false if it was taken away or switched off meanwhile. Its file has been deleted by then, and doesn't
    /// come back.
    /// </summary>
    public void Write(string? path, byte[] jpeg, Func<bool> wanted)
    {
        if (path == null)
            return;
        lock (disk)
        {
            if (!wanted())
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, jpeg);
                Thin(Path.GetDirectoryName(path)!, mostFiles, mostBytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* then it isn't kept */
            }
        }
    }

    public void Delete(string? path)
    {
        if (path == null)
            return;
        lock (disk)
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* it goes when nobody has looked at it for long */
            }
    }

    /// <summary>Only: the names of those that stay, or null if nobody knows that right now.</summary>
    public void Keep(Func<HashSet<string>?> only)
    {
        lock (disk)
            if (Folder is { } folder && only() is { } names)
                Thin(folder, mostFiles, mostBytes, names);
    }

    public void Clear()
    {
        lock (disk)
            if (Folder is { } folder)
                Thin(folder, 0, 0);
    }

    /// <summary>
    /// Leaves only so many files and bytes, the newest. Only: and of those only the ones with these names.
    /// </summary>
    private void Thin(string folder, int files, long bytes, HashSet<string>? only = null)
    {
        try
        {
            if (!Directory.Exists(folder))
                return;
            var always = Always?.Invoke().Select(NameOf).ToHashSet() ?? [];
            var since = unseen is { } time ? DateTime.UtcNow - time : DateTime.MinValue;
            foreach (
                var file in new DirectoryInfo(folder).GetFiles("*.jpg").OrderByDescending(file => file.LastWriteTimeUtc)
            )
            {
                if (always.Contains(file.Name))
                    continue;
                var stays = only?.Contains(file.Name) != false && file.LastWriteTimeUtc >= since;
                if (stays)
                    (files, bytes) = (files - 1, bytes - file.Length);
                try
                {
                    if (!stays || files < 0 || bytes < 0)
                        file.Delete();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { /* somebody is looking at it. It goes the next time */
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { /* nor can we see what is in there */
        }
    }
}
