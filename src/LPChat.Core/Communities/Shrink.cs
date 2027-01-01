// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LPChat.Core;

/// <summary>A picture of the player's own as it can be sent. Error: why there is none, as a code.</summary>
public sealed record Shrunk(byte[] Jpeg, int Width, int Height, string Error = "");

/// <summary>
/// Makes a flyer, a face or a banner out of a PNG or JPG: upright, on white, small enough, as a new JPEG. Only its dots
/// go along, and what a camera or a program wrote beside them never leaves this PC: places, names, small pictures. It
/// calls GDI+ directly, because System.Drawing needs the desktop runtime.
/// </summary>
public static class Shrink
{
    public const int Side = 1080;
    public const int Most = 500_000;
    public const int MostBytes = 20_000_000;
    private const int MostSide = 12_000;
    private const int MostDots = 50_000_000;
    public const string NoPicture = "not-a-picture";
    public const string TooManyBytes = "over-20-mb";
    private const string Unreadable = "bad-picture";
    private const string TooLarge = "picture-too-big";

    private static ReadOnlySpan<byte> Png => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> Jpg => [0xFF, 0xD8, 0xFF];

    /// <summary>
    /// How big one can be. Shape: so many times as wide as it is high. Whatever sticks out is cut off, as much on one
    /// side as on the other, and nothing is stretched. 0: any.
    /// </summary>
    private readonly record struct Size(int Wide, int High, double Shape, int Bytes);

    private static readonly Size flyer = new(Side, Side, 0, Most);
    private static readonly Size face = new(256, 256, 1, 60_000);
    private static readonly Size banner = new(Side, 432, 2.5, 240_000);

    private static Size SizeOf(PictureOf? what) =>
        what switch
        {
            null => flyer,
            PictureOf.Face => face,
            _ => banner,
        };

    /// <summary>Bytes of one that can be sent.</summary>
    internal static int MostFor(PictureOf what) => SizeOf(what).Bytes;

    private static Shrunk No(string why) => new([], 0, 0, why);

    /// <summary>
    /// What: null for a flyer. Takes a moment for a big picture, so not on the game's thread.
    /// </summary>
    public static Shrunk Read(string path, PictureOf? what = null)
    {
        try
        {
            using var file = File.OpenRead(path);
            var bytes = new byte[Math.Min(file.Length, Png.Length)];
            file.ReadExactly(bytes);
            if (!IsPicture(bytes))
                return No(NoPicture); // whatever it is called
            if (file.Length > MostBytes)
                return No(TooManyBytes);
            Array.Resize(ref bytes, (int)file.Length);
            file.ReadExactly(bytes, Png.Length, bytes.Length - Png.Length);
            return Make(bytes, what);
        }
        catch (Exception)
        {
            return No(Unreadable); // it is gone, or not ours to read
        }
    }

    private static bool IsPicture(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Png) || bytes.StartsWith(Jpg);

    public static Shrunk Make(byte[] file, PictureOf? what = null)
    {
        if (!IsPicture(file))
            return No(NoPicture);
        if (file.Length > MostBytes)
            return No(TooManyBytes);
        // its size is looked at first, because a huge picture needs too much memory
        if ((file[0] == Png[0] ? PngHead(file) : JpgHead(file)) is not var (w, h, held) || w < 1 || h < 1)
            return No(Unreadable);
        if (w > MostSide || h > MostSide || w * h > MostDots)
            return No(TooLarge);
        try
        {
            return Draw(file, (int)w, (int)h, held, SizeOf(what));
        }
        catch (Exception)
        {
            return No(Unreadable); // GDI+ can't make a picture of it
        }
    }

    // ---- what the file says of itself ----

    private static uint Four(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);

    private static int Two(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);

    /// <summary>Also null for one that was cut off: GDI+ would paint the rest of it black and say nothing.</summary>
    private static (long W, long H, int Held)? PngHead(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 33 || !bytes[12..].StartsWith("IHDR"u8))
            return null;
        for (var i = 8L; i + 12 <= bytes.Length; i += 12 + Four(bytes[(int)i..]))
            if (bytes[((int)i + 4)..].StartsWith("IEND"u8))
                return (Four(bytes[16..]), Four(bytes[20..]), 1);
        return null;
    }

    private static (long W, long H, int Held)? JpgHead(ReadOnlySpan<byte> bytes)
    {
        var held = 1;
        for (var i = 2; i + 9 <= bytes.Length && bytes[i] == 0xFF; )
        {
            var mark = bytes[i + 1];
            if (mark == 0xFF)
            {
                i++; // it may be filled up with these
                continue;
            }
            var part = bytes[(i + 4)..];
            var next = i + 2 + Two(bytes[(i + 2)..]);
            if (mark is 0xD9 or 0xDA || next < i + 4 || next > bytes.Length)
                return null;
            if (mark == 0xE1 && held == 1)
                held = Held(part[..(next - i - 4)]);
            if (mark is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return bytes[next..].LastIndexOf([(byte)0xFF, (byte)0xD9]) < 0
                    ? null
                    : (Two(part[3..]), Two(part[1..]), held); // without an end it was cut off
            i = next;
        }
        return null;
    }

    /// <summary>
    /// How the camera was held, 1 to 8. The number is in a list in the file, laid out as in a TIFF, in either order of
    /// bytes.
    /// </summary>
    private static int Held(ReadOnlySpan<byte> exif)
    {
        if (exif.Length < 14 || !exif.StartsWith("Exif\0\0"u8))
            return 1;
        exif = exif[6..];
        var little = exif[0] == 'I';

        static int Short(ReadOnlySpan<byte> x, bool little) =>
            little ? BinaryPrimitives.ReadUInt16LittleEndian(x) : Two(x);

        var at = little ? BinaryPrimitives.ReadUInt32LittleEndian(exif[4..]) : Four(exif[4..]);
        if (at + 2L > exif.Length)
            return 1;
        exif = exif[(int)at..];
        for (int i = 2, n = Short(exif, little); n > 0 && i + 12 <= exif.Length; n--, i += 12)
            if (Short(exif[i..], little) == 0x0112)
                return Short(exif[(i + 8)..], little) is >= 1 and <= 8 and var held ? held : 1;
        return 1;
    }

    // ---- drawing it anew ----

    /// <summary>What GDI+ has to do for each of the eight.</summary>
    private static ReadOnlySpan<int> Turns => [0, 0, 4, 2, 6, 5, 1, 7, 3];

    /// <summary>
    /// The part of the picture that is used, its middle. Turned: it lies on its side, so its height is what will be its
    /// width.
    /// </summary>
    private static (int X, int Y, int Wide, int High) Middle(int w, int h, double shape, bool turned)
    {
        if (shape == 0)
            return (0, 0, w, h);
        if (turned)
            shape = 1 / shape;
        var wide = Math.Clamp((int)Math.Round(h * shape), 1, w);
        var high = Math.Clamp((int)Math.Round(w / shape), 1, h);
        return ((w - wide) / 2, (h - high) / 2, wide, high);
    }

    private static Shrunk Draw(byte[] file, int w, int h, int held, Size size)
    {
        var from = Memory(file);
        nint image = 0;
        nint target = 0;
        nint graphics = 0;
        nint attributes = 0;
        try
        {
            Ok(started.Value);
            // with the file's own colour profile, because that doesn't go along
            Ok(GdipCreateBitmapFromStreamICM(from, out image));
            Ok(GdipGetImageWidth(image, out var wide));
            Ok(GdipGetImageHeight(image, out var high));
            if (wide != w || high != h)
                return No(Unreadable); // that isn't the size we have looked at
            var turned = held > 4;
            var (x, y, cutWide, cutHigh) = Middle(w, h, size.Shape, turned);
            var (mostWide, mostHigh) = turned ? (size.High, size.Wide) : (size.Wide, size.High);
            var fit = Math.Min(1, Math.Min((double)mostWide / cutWide, (double)mostHigh / cutHigh));
            (wide, high) = (Math.Max(1, (int)Math.Round(cutWide * fit)), Math.Max(1, (int)Math.Round(cutHigh * fit)));
            Ok(GdipCreateBitmapFromScan0(wide, high, 0, Rgb24, 0, out target));
            Ok(GdipGetImageGraphicsContext(target, out graphics));
            Ok(GdipGraphicsClear(graphics, 0xFFFFFFFF));
            Ok(GdipSetInterpolationMode(graphics, HighQualityBicubic));
            Ok(GdipSetPixelOffsetMode(graphics, HighQuality));
            Ok(GdipCreateImageAttributes(out attributes));
            // without this a little of the white would come in at the edges
            Ok(GdipSetImageAttributesWrapMode(attributes, TileFlipXY, 0, false));
            Ok(
                GdipDrawImageRectRectI(
                    graphics,
                    image,
                    0,
                    0,
                    wide,
                    high,
                    x,
                    y,
                    cutWide,
                    cutHigh,
                    Pixels,
                    attributes,
                    0,
                    0
                )
            );
            _ = GdipDeleteGraphics(graphics);
            graphics = 0;
            Ok(GdipImageRotateFlip(target, Turns[held]));
            if (turned)
                (wide, high) = (high, wide);
            foreach (var quality in (ReadOnlySpan<int>)[90, 82, 74, 66, 58, 50, 42, 34, 26])
                if (Save(target, quality) is var jpeg && jpeg.Length <= size.Bytes)
                    return new(jpeg, wide, high);
            return No(TooLarge);
        }
        finally
        {
            if (attributes != 0)
                _ = GdipDisposeImageAttributes(attributes);
            if (graphics != 0)
                _ = GdipDeleteGraphics(graphics);
            if (target != 0)
                _ = GdipDisposeImage(target);
            if (image != 0)
                _ = GdipDisposeImage(image);
            Marshal.ReleaseComObject(from); // it is read while it is drawn, and a big file shouldn't stay in memory
        }
    }

    private static unsafe byte[] Save(nint image, int quality)
    {
        var stream = Memory([]);
        Ok(
            GdipSaveImageToStream(
                image,
                stream,
                new("557cf401-1a04-11d3-9a73-0000f81ef32e"),
                new()
                {
                    Count = 1,
                    One = new()
                    {
                        What = new("1d5be4b5-fa4a-452d-9cdd-5db35105e7eb"),
                        Number = 1,
                        Type = 4,
                        Value = (nint)(&quality),
                    },
                }
            )
        );
        stream.Stat(out var info, 1); // without a name
        var bytes = new byte[info.cbSize];
        stream.Seek(0, 0, 0);
        stream.Read(bytes, bytes.Length, 0);
        return bytes;
    }

    private static IStream Memory(byte[] bytes)
    {
        Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(0, true, out var stream));
        stream.Write(bytes, bytes.Length, 0);
        stream.Seek(0, 0, 0);
        return stream;
    }

    private static void Ok(int status)
    {
        if (status != 0)
            throw new InvalidDataException($"GDI+ says {status}");
    }

    /// <summary>Once. It ends with the process.</summary>
    private static readonly Lazy<int> started = new(() => GdiplusStartup(out _, new() { Version = 1 }, 0));

    private const int Rgb24 = 0x21808;
    private const int HighQualityBicubic = 7;
    private const int HighQuality = 2;
    private const int TileFlipXY = 3;
    private const int Pixels = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput
    {
        public uint Version;
        public nint Debug;
        public int NoThread;
        public int NoCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderParameter
    {
        public Guid What;
        public uint Number;
        public uint Type;
        public nint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderParameters
    {
        public uint Count;
        public EncoderParameter One;
    }

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateStreamOnHGlobal(nint memory, bool freed, out IStream stream);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdiplusStartup(out nuint token, in StartupInput input, nint output);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipCreateBitmapFromStreamICM(IStream stream, out nint image);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipGetImageWidth(nint image, out int width);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipGetImageHeight(nint image, out int height);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipDisposeImage(nint image);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipCreateBitmapFromScan0(
        int width,
        int height,
        int stride,
        int format,
        nint dots,
        out nint image
    );

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipDeleteGraphics(nint graphics);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipGraphicsClear(nint graphics, uint color);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipSetInterpolationMode(nint graphics, int mode);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipSetPixelOffsetMode(nint graphics, int mode);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipCreateImageAttributes(out nint attributes);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipSetImageAttributesWrapMode(nint attributes, int mode, uint color, bool clamp);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipDisposeImageAttributes(nint attributes);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipDrawImageRectRectI(
        nint graphics,
        nint image,
        int toX,
        int toY,
        int toWidth,
        int toHeight,
        int x,
        int y,
        int width,
        int height,
        int unit,
        nint attributes,
        nint abort,
        nint data
    );

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipImageRotateFlip(nint image, int turn);

    [DllImport("gdiplus.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdipSaveImageToStream(
        nint image,
        IStream stream,
        in Guid encoder,
        in EncoderParameters parameters
    );
}
