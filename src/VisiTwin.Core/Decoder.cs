using System.IO.Hashing;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace VisiTwin.Core;

/// <summary>Reads pictures: Skia for the common formats, Windows' own codecs for the rest (TIFF, HEIC, AVIF, camera RAW).</summary>
public static class Decoder
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".webp", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif",
        ".jxr", ".wdp", ".jxl", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw",
    };

    public const long MaxPixels = 500_000_000;
    const int SignatureSide = 256;

    public static ImageRecord Read(string path, byte[] data, long modifiedTicks, int root = 0)
    {
        var hash = XxHash128.HashToUInt128(data);
        ImageRecord Make(int w, int h, string format, int frames, byte[] grid) => new()
        {
            Path = path, FileSize = data.Length, ModifiedTicks = modifiedTicks, Width = w, Height = h, Format = format,
            Frames = Math.Max(1, frames), ContentHash = hash, Grid = grid, Root = root,
        };

        using (var skData = SKData.CreateCopy(data))
        using (var codec = SKCodec.Create(skData))
            if (codec != null)
            {
                var (w, h) = (codec.Info.Width, codec.Info.Height);
                using var bmp = DecodeSkia(codec, SignatureSide);
                int turn = ExifTurn((int)codec.EncodedOrigin);
                byte[] grid;
                unsafe { grid = Signature.FromBgra((byte*)bmp.GetPixels(), bmp.Width, bmp.Height, bmp.RowBytes); }
                if ((turn & 1) != 0) (w, h) = (h, w);
                return Make(w, h, codec.EncodedFormat.ToString().ToUpperInvariant(), codec.FrameCount, Signature.Orient(grid, turn));
            }

        using var ms = new MemoryStream(data);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = dec.Frames[0];
        CheckSize(frame.PixelWidth, frame.PixelHeight);
        var px = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        int stride = px.PixelWidth * 4; var buf = new byte[(long)stride * px.PixelHeight];
        px.CopyPixels(buf, stride, 0);
        byte[] g;
        unsafe { fixed (byte* p = buf) g = Signature.FromBgra(p, px.PixelWidth, px.PixelHeight, stride); }
        int t = ExifTurn(WicOrientation(frame));
        var (fw, fh) = (t & 1) != 0 ? (frame.PixelHeight, frame.PixelWidth) : (frame.PixelWidth, frame.PixelHeight);
        // Several pages or frames: treat like an animation, so only identical files can match
        return Make(fw, fh, System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), dec.Frames.Count, Signature.Orient(g, t));
    }

    static void CheckSize(int w, int h)
    {
        if (w <= 0 || h <= 0) throw new InvalidDataException("The picture has no size");
        if ((long)w * h > MaxPixels) throw new InvalidDataException($"The picture is too large to compare ({w}x{h})");
    }

    static SKBitmap DecodeSkia(SKCodec codec, int minSide)
    {
        var (w, h) = (codec.Info.Width, codec.Info.Height);
        CheckSize(w, h);
        // JPEG and WebP can be decoded at a fraction of their size, which is much faster: take the smallest that is big enough
        var size = new SKSizeI(w, h); int need = Math.Min(minSide, Math.Min(w, h));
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

    static int WicOrientation(BitmapFrame frame)
    {
        try { return frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort o ? o : 1; }
        catch { return 1; }
    }

    /// <summary>A frozen bitmap for display, upright, no smaller than needed to fill maxSide (0 = full size).</summary>
    public static BitmapSource Load(string path, int maxSide)
    {
        var data = File.ReadAllBytes(path);
        BitmapSource src; int exif;
        using (var skData = SKData.CreateCopy(data))
        using (var codec = SKCodec.Create(skData))
            if (codec != null)
            {
                exif = (int)codec.EncodedOrigin;
                var (w, h) = (codec.Info.Width, codec.Info.Height);
                int minSide = maxSide == 0 ? int.MaxValue : Math.Max(1, (int)((long)maxSide * Math.Min(w, h) / Math.Max(w, h)));
                using var bmp = DecodeSkia(codec, minSide);
                src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Pbgra32, null, bmp.GetPixels(), bmp.ByteCount, bmp.RowBytes);
            }
            else
            {
                using var ms = new MemoryStream(data);
                var f = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                CheckSize(f.PixelWidth, f.PixelHeight);
                exif = WicOrientation(f);
                src = new FormatConvertedBitmap(f, PixelFormats.Pbgra32, null, 0);
            }
        int turn = ExifTurn(exif);
        double scale = maxSide == 0 ? 1 : Math.Min(1, (double)maxSide / Math.Max(src.PixelWidth, src.PixelHeight));
        if (turn != 0 || scale < 1)
        {
            var t = new TransformGroup();
            t.Children.Add(new ScaleTransform((turn & 4) != 0 ? -scale : scale, scale));
            t.Children.Add(new RotateTransform(90 * (turn & 3)));
            src = new TransformedBitmap(src, t);
        }
        var final = new WriteableBitmap(src);   // detaches from the decoder and its buffers
        final.Freeze();
        return final;
    }
}
