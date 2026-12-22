using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;

namespace VisiTwin.Core;

/// <summary>macOS' own decoder, for Intel Macs: ImageMagick is no longer built for those.</summary>
[SupportedOSPlatform("macos")]
static class MacImages
{
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", IO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    record struct Rect(double X, double Y, double Width, double Height);

    [DllImport(CF)] static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
    [DllImport(CF)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
    [DllImport(CF)] static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(CF)] static extern byte CFNumberGetValue(IntPtr number, nint type, out int value);
    [DllImport(CF)] static extern void CFRelease(IntPtr o);
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateWithData(IntPtr data, IntPtr options);
    [DllImport(IO)] static extern nint CGImageSourceGetCount(IntPtr source);
    [DllImport(IO)] static extern IntPtr CGImageSourceCopyPropertiesAtIndex(IntPtr source, nint index, IntPtr options);
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateImageAtIndex(IntPtr source, nint index, IntPtr options);
    [DllImport(CG)] static extern nint CGImageGetWidth(IntPtr image);
    [DllImport(CG)] static extern nint CGImageGetHeight(IntPtr image);
    [DllImport(CG)] static extern IntPtr CGColorSpaceCreateDeviceRGB();
    [DllImport(CG)] static extern IntPtr CGBitmapContextCreate(IntPtr pixels, nint width, nint height, nint bits, nint rowBytes, IntPtr space, uint info);
    [DllImport(CG)] static extern void CGContextDrawImage(IntPtr context, Rect at, IntPtr image);

    /// <summary>The first picture in the file as stored, its EXIF orientation, and how many pictures there are.</summary>
    public static (SKBitmap Bitmap, int Orientation, int Frames) Read(byte[] file, Action<int, int> checkSize)
    {
        var made = new Stack<IntPtr>();
        IntPtr Keep(IntPtr p) { if (p == 0) throw new InvalidDataException("Not a picture, or a damaged one"); made.Push(p); return p; }
        try
        {
            var source = Keep(CGImageSourceCreateWithData(Keep(CFDataCreate(0, file, file.Length)), 0));
            int frames = (int)CGImageSourceGetCount(source), orientation = 1;
            var image = Keep(CGImageSourceCreateImageAtIndex(source, 0, 0));
            var number = CFDictionaryGetValue(Keep(CGImageSourceCopyPropertiesAtIndex(source, 0, 0)), Keep(CFStringCreateWithCString(0, "Orientation", 0x08000100 /* UTF-8 */)));
            if (number != 0 && CFNumberGetValue(number, 9 /* int */, out int o) != 0) orientation = o;
            int w = (int)CGImageGetWidth(image), h = (int)CGImageGetHeight(image); checkSize(w, h);
            var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)); bitmap.Erase(SKColors.Transparent);
            try
            {
                var context = Keep(CGBitmapContextCreate(bitmap.GetPixels(), w, h, 8, bitmap.RowBytes, Keep(CGColorSpaceCreateDeviceRGB()), 2 | 2 << 12 /* premultiplied BGRA */));
                CGContextDrawImage(context, new Rect(0, 0, w, h), image);
                return (bitmap, orientation, frames);
            }
            catch { bitmap.Dispose(); throw; }
        }
        finally { while (made.TryPop(out var p)) CFRelease(p); }
    }
}
