using System.IO.Hashing;
using ImageMagick;
using ImageMagick.Formats;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace VisiTwin.Core;

/// <summary>Reads pictures: Skia for the common formats, ImageMagick for the rest (TIFF, HEIC, AVIF, JPEG XL, camera RAW).</summary>
public static class Decoder
{
    static readonly Dictionary<string, MagickFormat> Raw = new(StringComparer.OrdinalIgnoreCase)
    {
        [".dng"] = MagickFormat.Dng, [".cr2"] = MagickFormat.Cr2, [".cr3"] = MagickFormat.Cr3, [".nef"] = MagickFormat.Nef, [".arw"] = MagickFormat.Arw,
        [".orf"] = MagickFormat.Orf, [".rw2"] = MagickFormat.Rw2, [".raf"] = MagickFormat.Raf, [".pef"] = MagickFormat.Pef, [".srw"] = MagickFormat.Srw,
    };

    // ImageMagick can also run scripts and open other files (MSL, SVG, PostScript), so it only gets data that is one of these
    static readonly HashSet<MagickFormat> Allowed =
        [MagickFormat.Tif, MagickFormat.Tiff, MagickFormat.Tiff64, MagickFormat.Heic, MagickFormat.Heif, MagickFormat.Avif, MagickFormat.Jxl, MagickFormat.Pcx];

    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".webp", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif", ".jxl", ".tga", ".pcx",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw",
    };

    public const long MaxPixels = 500_000_000;
    const int SignatureSide = 256;

    /// <summary>False on Intel Macs, where macOS' own decoder does its work.</summary>
    internal static bool HasMagick { get; } = !(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64);

    static Decoder()
    {
        if (!HasMagick) return;
        ResourceLimits.Thread = 1;   // the scanner already uses every core
        OpenCL.IsEnabled = false;
    }

    /// <summary>Pixels as stored, premultiplied BGRA. Width and Height are the full size, which the bitmap may be a fraction of.</summary>
    sealed record Opened(SKBitmap Bitmap, int Width, int Height, int Turn, string Format, int Frames) : IDisposable { public void Dispose() => Bitmap.Dispose(); }

    public static ImageRecord Read(string path, byte[] data, long modifiedTicks, int root = 0)
    {
        using var o = Open(path, data, SignatureSide);
        byte[] grid;
        unsafe { grid = Signature.FromBgra((byte*)o.Bitmap.GetPixels(), o.Bitmap.Width, o.Bitmap.Height, o.Bitmap.RowBytes); }
        var (w, h) = (o.Turn & 1) != 0 ? (o.Height, o.Width) : (o.Width, o.Height);
        return new()
        {
            Path = path, FileSize = data.Length, ModifiedTicks = modifiedTicks, Width = w, Height = h, Format = o.Format,
            // Several pages or frames are treated like an animation, so only identical files can match
            Frames = Math.Max(1, o.Frames), ContentHash = XxHash128.HashToUInt128(data), Grid = Signature.Orient(grid, o.Turn), Root = root,
        };
    }

    static Opened Open(string path, byte[] data, int side, bool longest = false)
    {
        string ext = Path.GetExtension(path);
        if (!Raw.ContainsKey(ext))
        {
            using var skData = SKData.CreateCopy(data);
            using var codec = SKCodec.Create(skData);
            if (codec != null)
                return new(DecodeSkia(codec, side, longest), codec.Info.Width, codec.Info.Height, ExifTurn((int)codec.EncodedOrigin), codec.EncodedFormat.ToString().ToUpperInvariant(), codec.FrameCount);
        }
        if (!HasMagick) return OpenMac(ext, data);
        return Raw.TryGetValue(ext, out var raw) ? OpenPreview(ext, raw, data, side, longest) ?? OpenMagick(ext, data) : OpenMagick(ext, data);
    }

    /// <summary>
    /// The finished JPEG that cameras put inside a RAW file. It is what the camera's own JPEG looks like, takes a fraction of the time, and
    /// also works for new cameras whose RAW data can't be read. Null if there is none, or none that is large enough.
    /// </summary>
    static Opened? OpenPreview(string ext, MagickFormat format, byte[] data, int side, bool longest)
    {
        try
        {
            var settings = new MagickReadSettings { Format = format };
            settings.SetDefines(new DngReadDefines { ReadThumbnail = true });
            using var info = new MagickImage(); info.Ping(data, settings);
            if (info.GetProfile("dng:thumbnail")?.ToByteArray() is not { } jpeg) return null;
            using var skData = SKData.CreateCopy(jpeg); using var codec = SKCodec.Create(skData);
            if (codec == null) return null;
            int w = (int)info.Width, h = (int)info.Height, pw = codec.Info.Width, ph = codec.Info.Height;
            bool turnedAlready = pw > ph != w > h;
            double aspect = (double)pw / ph / (turnedAlready ? (double)h / w : (double)w / h);
            if (aspect is < .97 or > 1.03) return null;   // black bars
            if (longest ? Math.Max(pw, ph) * 2L < Math.Min(side, Math.Max(w, h)) : Math.Min(pw, ph) < side) return null;
            int turn = codec.EncodedOrigin != SKEncodedOrigin.TopLeft ? (int)codec.EncodedOrigin : turnedAlready ? 1 : RawOrientation(data);
            return new(DecodeSkia(codec, side, longest), turnedAlready ? h : w, turnedAlready ? w : h, ExifTurn(turn), ext.TrimStart('.').ToUpperInvariant(), 1);
        }
        catch (Exception e) when (e is MagickException or InvalidDataException) { return null; }
    }

    /// <summary>The EXIF orientation of a RAW file. All of them hold a TIFF directory, though some put it inside another container.</summary>
    static int RawOrientation(ReadOnlySpan<byte> d)
    {
        d = d[..Math.Min(d.Length, 1 << 20)];
        if (d.StartsWith("FUJIFILM"u8)) d = d[(d.IndexOf("Exif\0\0"u8) is >= 0 and var i ? i + 6 : 0)..];
        else if (d.Length > 8 && d[4..8].SequenceEqual("ftyp"u8)) d = d[(d.IndexOf("CMT1"u8) is >= 0 and var j ? j + 4 : 0)..];
        if (d.Length < 8 || !(d.StartsWith("II"u8) || d.StartsWith("MM"u8))) return 1;
        bool little = d[0] == 'I'; long at = Number(d[4..8]);
        if (at + 2 > d.Length) return 1;
        int count = (int)Number(d.Slice((int)at, 2));
        for (long e = at + 2; count-- > 0 && e + 12 <= d.Length; e += 12)
            if (Number(d.Slice((int)e, 2)) == 0x112) return (int)Number(d.Slice((int)e + 8, 2)) is >= 1 and <= 8 and var o ? o : 1;
        return 1;

        long Number(ReadOnlySpan<byte> b) { long v = 0; for (int k = 0; k < b.Length; k++) v = v << 8 | b[little ? b.Length - 1 - k : k]; return v; }
    }

    static Opened OpenMac(string ext, byte[] data)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var (bitmap, orientation, frames) = MacImages.Read(data, CheckSize);
        return new(bitmap, bitmap.Width, bitmap.Height, ExifTurn(orientation), ext.TrimStart('.').ToUpperInvariant(), Raw.ContainsKey(ext) ? 1 : frames);
    }

    static Opened OpenMagick(string ext, byte[] data)
    {
        bool raw = Raw.TryGetValue(ext, out var format);
        if (!raw)
        {
            // TGA files have nothing to recognise them by except their name
            format = ext.Equals(".tga", StringComparison.OrdinalIgnoreCase) ? MagickFormat.Tga : MagickFormatInfo.Create(data)?.Format ?? MagickFormat.Unknown;
            if (format != MagickFormat.Tga && !Allowed.Contains(format)) throw new InvalidDataException("Not a picture, or a damaged one");
        }
        var settings = new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = 1 };
        if (raw) settings.SetDefines(new DngReadDefines { UseCameraWhiteBalance = true, InterpolationQuality = DngInterpolation.Linear });

        int frames = 1;
        if (!raw)
        {
            var infos = MagickImageInfo.ReadCollection(data, new MagickReadSettings { Format = format }).ToList();
            frames = infos.Count; CheckSize((int)infos[0].Width, (int)infos[0].Height);
        }
        using var image = new MagickImage(data, settings);
        CheckSize((int)image.Width, (int)image.Height);
        if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;   // CMYK, for example
        var (w, h) = ((int)image.Width, (int)image.Height); bool alpha = image.HasAlpha;
        using var pixels = image.GetPixelsUnsafe();
        var bgra = pixels.ToByteArray(PixelMapping.BGRA) ?? throw new InvalidDataException("The picture could not be read");
        if (alpha)
            for (int i = 0; i < bgra.Length; i += 4)
                if (bgra[i + 3] is < 255 and var a) for (int c = 0; c < 3; c++) bgra[i + c] = (byte)((bgra[i + c] * a + 127) / 255);
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(bgra, 0, bmp.GetPixels(), bgra.Length);
        // HEIC and AVIF come out upright already
        int turn = raw ? ExifTurn(RawOrientation(data)) : format is MagickFormat.Tif or MagickFormat.Tiff or MagickFormat.Tiff64 or MagickFormat.Tga ? ExifTurn((int)image.Orientation) : 0;
        return new(bmp, w, h, turn, ext.TrimStart('.').ToUpperInvariant(), frames);
    }

    static void CheckSize(int w, int h)
    {
        if (w <= 0 || h <= 0) throw new InvalidDataException("The picture has no size");
        if ((long)w * h > MaxPixels) throw new InvalidDataException($"The picture is too large to compare ({w}x{h})");
    }

    static SKBitmap DecodeSkia(SKCodec codec, int side, bool longest)
    {
        var (w, h) = (codec.Info.Width, codec.Info.Height);
        CheckSize(w, h);
        // JPEG and WebP can be decoded at a fraction of their size, which is much faster: take the smallest that is big enough
        var size = new SKSizeI(w, h); int need = (int)Math.Min(longest ? (long)side * Math.Min(w, h) / Math.Max(w, h) : side, Math.Min(w, h));
        for (int eighths = 1; eighths < 8; eighths++)
        {
            var s = codec.GetScaledDimensions(eighths / 8f);
            if (Math.Min(s.Width, s.Height) >= need) { size = s; break; }
        }
        var bmp = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var result = codec.GetPixels(bmp.Info, bmp.GetPixels());
        if (result == SKCodecResult.Success) return bmp;
        // A cut-off file must not match others on its missing half
        bmp.Dispose();
        throw new InvalidDataException(result == SKCodecResult.IncompleteInput ? "The file is cut off" : $"The picture could not be read ({result})");
    }

    /// <summary>EXIF orientation 1-8 as a <see cref="Signature.Orient"/> value.</summary>
    static int ExifTurn(int exif) => exif switch { 2 => 4, 3 => 2, 4 => 6, 5 => 7, 6 => 1, 7 => 5, 8 => 3, _ => 0 };

    /// <summary>A bitmap for display (premultiplied BGRA), upright, no larger than maxSide (0 = full size).</summary>
    public static SKBitmap Load(string path, int maxSide)
    {
        var data = File.ReadAllBytes(path);
        var o = Open(path, data, maxSide == 0 ? int.MaxValue : maxSide, longest: true);
        var src = o.Bitmap; double scale = maxSide == 0 ? 1 : Math.Min(1, (double)maxSide / Math.Max(src.Width, src.Height));
        if (o.Turn == 0 && scale == 1) return src;
        using (src)
        {
            int w = Math.Max(1, (int)Math.Round(src.Width * scale)), h = Math.Max(1, (int)Math.Round(src.Height * scale)); bool side = (o.Turn & 1) != 0;
            var r = new SKBitmap(new SKImageInfo(side ? h : w, side ? w : h, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var c = new SKCanvas(r); using var image = SKImage.FromBitmap(src);
            c.Clear(); c.Translate(r.Width / 2f, r.Height / 2f); c.RotateDegrees(90 * (o.Turn & 3)); if ((o.Turn & 4) != 0) c.Scale(-1, 1);
            c.DrawImage(image, new SKRect(-w / 2f, -h / 2f, w / 2f, h / 2f), scale == 1 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            c.Flush(); return r;
        }
    }
}
