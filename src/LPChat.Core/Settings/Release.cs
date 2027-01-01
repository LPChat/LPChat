// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Security.Cryptography;
using System.Text.Json;

namespace LPChat.Core;

/// <summary>
/// Whether a copy may start. NoSettings: the copy is good, but the file with the player's settings is damaged.
/// </summary>
public enum ReleaseState
{
    Good,
    Unsigned,
    Altered,
    Older,
    NoSettings,
}

/// <summary>
/// What <see cref="Release.Check"/> found. Files: what isn't as it was released, or can't be read. Newest: what ran
/// here before, if this copy is older.
/// </summary>
public sealed record ReleaseFound(ReleaseState State, string Version, IReadOnlyList<string> Files, string Newest = "");

/// <summary>
/// Is this plugin what was released? release.json beside it names every file with its checksum, and release.sig is the
/// signature over that list. The public key is inside this DLL. This finds a copy with a file changed, added or
/// missing, one that was never released, and one that is older than what ran here before.
///
/// The check is part of the copy it looks at, so it proves nothing about a copy you don't trust yet. For that there is
/// "node release.mjs check", from a copy that is trusted already.
/// </summary>
public static class Release
{
    private const string Name = "LPChat";
    private const string List = "release.json";
    private const string Signature = "release.sig";
    private const string Manifest = Name + ".json";

    // What Dalamud itself writes into the folder of a plugin, beside the manifest that it saves again, see Fits: the
    // manifest while it is being written, and two marks. Nothing loads a program from a file with one of these names.
    private static readonly string[] writtenByDalamud = [Manifest + ".tmp", ".disabled", ".testing"];

    /// <param name="folder">Where the plugin's DLL is.</param>
    /// <param name="running">The version of the code that is running.</param>
    /// <param name="newest">The newest version that ever ran here, or "".</param>
    public static ReleaseFound Check(string folder, Version running, string newest) =>
        Check(folder, running, newest, OurKey());

    /// <summary>
    /// Is the key in here only the test key? Then the signature proves nothing to other people.
    /// </summary>
    public static bool IsTest { get; } = IsTestKey(OurKey());

    internal static bool IsTestKey(string key) =>
        key.Split("-----BEGIN")[0].Contains("TEST KEY", StringComparison.Ordinal);

    private static string OurKey()
    {
        using var key = new StreamReader(typeof(Release).Assembly.GetManifestResourceStream("release-key.pem")!);
        return key.ReadToEnd();
    }

    internal static ReleaseFound Check(string folder, Version running, string newest, string key)
    {
        var version = running.ToString(3);
        ReleaseFound Altered(IEnumerable<string> files) => new(ReleaseState.Altered, version, [.. files]);
        string[] pair = [List, Signature];
        var there = pair.Where(f => File.Exists(Path.Combine(folder, f))).ToList();
        if (there.Count == 0)
            return new(ReleaseState.Unsigned, version, []);
        if (there.Count == 1)
            return Altered(pair.Except(there));
        try
        {
            var text = File.ReadAllBytes(Path.Combine(folder, List));
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key);
            if (
                !rsa.VerifyData(
                    text,
                    File.ReadAllBytes(Path.Combine(folder, Signature)),
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1
                )
            )
                return Altered(pair);

            // The list is only read once its signature is right. It has to be about this plugin, not about the whole
            // package, which has a list of its own.
            using var list = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var signed = list
                .RootElement.GetProperty("files")
                .EnumerateObject()
                .ToDictionary(f => f.Name, f => f.Value.GetString());
            if (list.RootElement.GetProperty("name").GetString() != Name || !signed.ContainsKey(Name + ".dll"))
                return Altered(pair);
            if (list.RootElement.GetProperty("version").GetString() != version)
                return Altered([Name + ".dll"]);

            var here = FilesIn(new(folder)).ToHashSet();
            var changed = signed
                .Where(f => !here.Contains(f.Key) || !Fits(folder, f.Key, f.Value, running))
                .Select(f => f.Key);
            var extra = here.Where(f => !signed.ContainsKey(f) && !pair.Contains(f) && !writtenByDalamud.Contains(f));
            var bad = changed.Concat(extra).Order(StringComparer.Ordinal).ToList();
            if (bad.Count > 0)
                return Altered(bad);
        }
        catch (Exception)
        {
            return Altered([List]); // whatever it was, this can't be checked
        }
        return Version.TryParse(newest, out var before) && before > new Version(version)
            ? new(ReleaseState.Older, version, [], newest)
            : new(ReleaseState.Good, version, []);
    }

    /// <summary>
    /// Every file in there and below, by exactly the name it has on the disk. A link is never followed, and never one
    /// of our files.
    /// </summary>
    private static IEnumerable<string> FilesIn(DirectoryInfo folder, string at = "") =>
        folder
            .EnumerateFileSystemInfos()
            .SelectMany(f =>
                f.LinkTarget != null ? [$"{at}{f.Name} (a link)"]
                : f is DirectoryInfo d ? FilesIn(d, $"{at}{f.Name}/")
                : [at + f.Name]
            );

    private static bool Fits(string folder, string name, string? hash, Version running)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(folder, name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) == hash)
            return true;
        if (name != Manifest)
            return false;
        // Dalamud saves the manifest again with fields of its own. It still has to be about this plugin and this
        // version.
        try
        {
            using var manifest = JsonDocument.Parse(bytes);
            return manifest.RootElement.GetProperty("InternalName").GetString() == Name
                && manifest.RootElement.GetProperty("AssemblyVersion").GetString() == running.ToString(4);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
