// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Text;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace LPChat.Core;

/// <summary>
/// Key pairs (ECDSA, P-256), and signing and checking with them. The private half stays on this PC. Of a server's key
/// the fingerprint is kept.
/// </summary>
public static class Keys
{
    // The first 27 bytes of every P-256 public key, before its two coordinates. No other kind is accepted.
    private static readonly byte[] p256Header = Convert.FromHexString(
        "3059301306072A8648CE3D020106082A8648CE3D03010703420004"
    );

    private const int PublicSize = 91;
    private const int SignatureSize = 64;

    public static (string Public, string Private) Make()
    {
        using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (
            Base64Url.EncodeToString(pair.ExportSubjectPublicKeyInfo()),
            Base64Url.EncodeToString(pair.ExportPkcs8PrivateKey())
        );
    }

    public static string PublicOf(string key)
    {
        using var pair = Read(key);
        return Base64Url.EncodeToString(pair.ExportSubjectPublicKeyInfo());
    }

    public static string Sign(string key, string text)
    {
        using var pair = Read(key);
        return Base64Url.EncodeToString(pair.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256));
    }

    /// <summary>
    /// Whether the owner of this public key signed this text. False for whatever isn't a key or a signature.
    /// </summary>
    public static bool Signed(string? pub, string text, string? sign)
    {
        if (
            Bytes(pub, PublicSize) is not { } publicKey
            || !publicKey.AsSpan().StartsWith(p256Header)
            || Bytes(sign, SignatureSize) is not { } signature
        )
            return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);
            return ecdsa.VerifyData(Encoding.UTF8.GetBytes(text), signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false; // not a point of the curve
        }
    }

    /// <summary>The fingerprint that is kept of a server's public key.</summary>
    public static string Print(string pub) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes("xvp-server " + pub)));

    public static bool IsPrint(string? print) => Bytes(print, 32) != null;

    /// <summary>The beginning of a fingerprint, as people compare it: 3F9A-77C2-...</summary>
    public static string Short(string print) =>
        Bytes(print, 32) is { } bytes
            ? string.Join('-', Convert.ToHexString(bytes, 0, 10).Chunk(4).Select(c => new string(c)))
            : "";

    public static string Nonce() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));

    private static byte[]? Bytes(string? text, int size)
    {
        if (text == null || text.Length != (size * 4 + 2) / 3)
            return null;
        var bytes = new byte[size];
        return Base64Url.TryDecodeFromChars(text, bytes, out var written) && written == size ? bytes : null;
    }

    private static ECDsa Read(string key)
    {
        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportPkcs8PrivateKey(Base64Url.DecodeFromChars(key), out _);
            return ecdsa;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            ecdsa.Dispose();
            throw new VoiceException("bad-account");
        }
    }
}

/// <summary>
/// What a player gets from the server's operator, in one piece: the address, the access key, and the fingerprint of the
/// server's key.
/// </summary>
public sealed record ConnectionCode(string Address, string AccessKey, string Print)
{
    /// <summary>How a code begins, in one of two ways.</summary>
    private static readonly string[] prefixes = ["lpchat1.", "xvp1."];

    private static string? PrefixOf(string text) =>
        prefixes.FirstOrDefault(m => text.StartsWith(m, StringComparison.Ordinal));

    public static bool Is(string text) => PrefixOf(text.TrimStart()) != null;

    /// <summary>
    /// The code that a plugin was built with, see OfficialServer in LPChat.csproj. Null: it was built without one.
    /// </summary>
    public static ConnectionCode? BuiltInto(Assembly plugin)
    {
        using var stream = plugin.GetManifestResourceStream("official-server");
        if (stream == null)
            return null;
        using var text = new StreamReader(stream);
        return Read(text.ReadToEnd());
    }

    public static ConnectionCode Read(string text)
    {
        text = text.Trim();
        try
        {
            if (PrefixOf(text) is not { } prefix || text.Length > 1000)
                throw new VoiceException("bad-connection-code");
            var parts = System.Text.Json.JsonSerializer.Deserialize<string[]>(
                Base64Url.DecodeFromChars(text.AsSpan(prefix.Length))
            );
            if (parts is not [{ } address, { Length: >= 16 and <= 200 } key, { } print] || !Keys.IsPrint(print))
                throw new VoiceException("bad-connection-code");
            // The host name in ASCII letters, so that letters that only look alike can be told apart.
            var server = ServerPolicy.Validate(address);
            return new(AccountClient.Address(server), key, print);
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException)
        {
            throw new VoiceException("bad-connection-code");
        }
    }
}
