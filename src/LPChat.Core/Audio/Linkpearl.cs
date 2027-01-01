// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace LPChat.Core;

/// <summary>
/// The game's own linkpearl ring, read from the player's installed game each time it is needed. No copy of it is kept
/// or shipped. If it can't be read, a chat sound rings instead.
/// </summary>
public sealed class Linkpearl(Func<string, byte[]?> readGameFile, Action<string> log)
{
    /// <summary>
    /// Where the game keeps it, best first: that of the /linkpearl emote, then those of story scenes. They all hold the
    /// same recording.
    /// </summary>
    public static readonly IReadOnlyList<string> Paths =
    [
        "sound/vfx/etc/SE_VFX_Etc_Emot_LinkShell.scd",
        "sound/cut/props/senc_gn_prop_rinkshell_call_gc.scd",
        "sound/nc/general_ex1/se_nc_general_ex1_08_rinkshell_call_gc.scd",
        "cut/ffxiv/sound/general/se_nc_general_08_rinkshell_call_gc.scd",
    ];

    /// <summary>Quiet between two rings.</summary>
    public const int PauseMs = 1000;

    private bool told;

    /// <summary>
    /// One ring and the pause after it, as 48 kHz stereo. Null if the game has none that we can read.
    /// </summary>
    public float[]? Load()
    {
        var why = "";
        foreach (var path in Paths)
        {
            try
            {
                if (readGameFile(path) is not { } file)
                {
                    why = "not in the game's files";
                    continue;
                }
                var (pcm, rate) = Decode(file);
                var ring = Ringer.Stereo(
                    new RawSourceWaveStream(pcm, 0, pcm.Length, new WaveFormat(rate, 16, 1)).ToSampleProvider()
                );
                return [.. ring, .. new float[PauseMs * AudioFormat.Rate / 1000 * 2]];
            }
            catch (Exception e)
            {
                why = e.Message; // whatever is wrong with the file, a call still has to ring
            }
        }
        if (!told)
            log($"The linkpearl's sound can't be read from the game ({why}). A chat sound rings instead.");
        told = true;
        return null;
    }

    /// <summary>
    /// The first sound in one of the game's sound files (SCD), as 16 bit mono. Only for MS ADPCM with one channel, the
    /// format of the linkpearl.
    /// </summary>
    public static (byte[] Pcm, int Rate) Decode(ReadOnlySpan<byte> file)
    {
        static int Int(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
        static int Short(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadInt16LittleEndian(b[at..]);
        if (!file.StartsWith("SEDBSSCF"u8))
            throw new InvalidDataException("not a sound file of the game");
        int header = Short(file, 14);
        int count = Short(file, header + 4);
        int table = Int(file, header + 12);
        for (var i = 0; i < count; i++)
        {
            var entry = file[Int(file, table + 4 * i)..];
            int length = Int(entry, 0);
            int channels = Int(entry, 4);
            int rate = Int(entry, 8);
            int kind = Int(entry, 12);
            int extra = Int(entry, 24);
            if (length == 0)
                continue; // an empty entry
            // a header of 32 bytes, then what a WAV file has in its format part, then the sound in blocks
            var format = entry.Slice(32, extra);
            int block = Short(format, 12);
            int samples = Short(format, 18);
            int pairs = Short(format, 20);
            if (
                kind != 12
                || channels != 1
                || rate is < 8000 or > 96000
                || block < 8
                || samples != (block - 6) * 2
                || pairs < 1
            )
                throw new InvalidDataException("the sound is of another kind than expected");
            var data = entry.Slice(32 + extra, length);
            var pcm = new short[data.Length / block * samples];
            for (var b = 0; b < data.Length / block; b++)
                Unpack(data.Slice(b * block, block), format[22..(22 + 4 * pairs)], pcm.AsSpan(b * samples, samples));
            if (pcm.Length == 0)
                break;
            return (MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray(), rate);
        }
        throw new InvalidDataException("no sound in it");
    }

    private static readonly int[] steps =
    [
        230,
        230,
        230,
        230,
        307,
        409,
        512,
        614,
        768,
        614,
        512,
        409,
        307,
        230,
        230,
        230,
    ];

    /// <summary>
    /// One block of MS ADPCM: two samples as they are, then half a byte for each further one, its difference from a
    /// prediction.
    /// </summary>
    private static void Unpack(ReadOnlySpan<byte> block, ReadOnlySpan<byte> coefficients, Span<short> to)
    {
        var chosen = coefficients.Slice(4 * block[0], 4);
        int first = BinaryPrimitives.ReadInt16LittleEndian(chosen);
        int second = BinaryPrimitives.ReadInt16LittleEndian(chosen[2..]);
        int step = BinaryPrimitives.ReadInt16LittleEndian(block[1..]);
        to[1] = BinaryPrimitives.ReadInt16LittleEndian(block[3..]);
        to[0] = BinaryPrimitives.ReadInt16LittleEndian(block[5..]);
        for (var i = 2; i < to.Length; i++)
        {
            var packed = block[7 + (i - 2) / 2];
            var half = i % 2 == 0 ? packed >> 4 : packed & 15;
            to[i] = (short)
                Math.Clamp(
                    ((to[i - 1] * first + to[i - 2] * second) >> 8) + (half > 7 ? half - 16 : half) * step,
                    short.MinValue,
                    short.MaxValue
                );
            step = Math.Clamp(steps[half] * step >> 8, 16, short.MaxValue);
        }
    }
}
