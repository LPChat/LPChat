// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Runtime.InteropServices;
using System.Text;

namespace LPChat.Core;

/// <summary>
/// Secrets in the settings file, encrypted by Windows' own data protection (DPAPI): only this Windows user on this PC
/// can read them.
/// </summary>
public static unsafe class Protected
{
    private const string Mark = "dpapi:";
    private const int NoWindows = 1; // CRYPTPROTECT_UI_FORBIDDEN

    // fixed, older settings need it
    private static readonly byte[] purpose =
    [
        .. "88 73 86 86 111 105 99 101 80 114 111 116 111 116 121 112 101 32 115 101 116 116 105 110 103 115"
            .Split(' ')
            .Select(byte.Parse),
    ];

    public static bool Is(string stored) => stored.StartsWith(Mark, StringComparison.Ordinal);

    /// <summary>
    /// The secret as it goes into the file. If Windows can't encrypt it, this throws and nothing is saved.
    /// </summary>
    public static string Write(string secret) =>
        secret == "" ? ""
        : !Fails && Run(Encoding.UTF8.GetBytes(secret), true) is { } bytes ? Mark + Convert.ToBase64String(bytes)
        : throw new VoiceException("cant-protect");

    /// <summary>For tests: Windows refuses.</summary>
    internal static volatile bool Fails = false;

    /// <summary>
    /// What <see cref="Write"/> was given. "" if it belongs to another user or PC, or was never protected.
    /// </summary>
    public static string Read(string stored)
    {
        if (!Is(stored))
            return "";
        var bytes = new byte[stored.Length];
        return Convert.TryFromBase64String(stored[Mark.Length..], bytes, out var n) && Run(bytes[..n], false) is { } b
            ? Encoding.UTF8.GetString(b)
            : "";
    }

    private static byte[]? Run(byte[] data, bool protect)
    {
        fixed (
            byte* dataStart = data,
                purposeStart = purpose
        )
        {
            Blob from = new() { Size = data.Length, Data = dataStart };
            Blob extra = new() { Size = purpose.Length, Data = purposeStart };
            Blob to = default;
            try
            {
                if (
                    !(
                        protect
                            ? CryptProtectData(&from, 0, &extra, 0, 0, NoWindows, &to)
                            : CryptUnprotectData(&from, 0, &extra, 0, 0, NoWindows, &to)
                    )
                )
                    return null;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
            try
            {
                return new ReadOnlySpan<byte>(to.Data, to.Size).ToArray();
            }
            finally
            {
                LocalFree((nint)to.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public byte* Data;
    }

    [DllImport("crypt32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptProtectData(
        Blob* from,
        nint description,
        Blob* extra,
        nint reserved,
        nint prompt,
        int flags,
        Blob* to
    );

    [DllImport("crypt32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptUnprotectData(
        Blob* from,
        nint description,
        Blob* extra,
        nint reserved,
        nint prompt,
        int flags,
        Blob* to
    );

    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint memory);
}
