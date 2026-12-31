using System.Diagnostics;
using ImageMagick;
using SkiaSharp;
using VisiTwin.Core;

namespace VisiTwin.Tests;

public class FormatTests
{
    static MagickImage Magick(SKBitmap b) { using var d = b.Encode(SKEncodedImageFormat.Png, 100); return new MagickImage(d.ToArray()); }

    [Theory]
    [InlineData("tif", MagickFormat.Tiff), InlineData("tga", MagickFormat.Tga), InlineData("pcx", MagickFormat.Pcx), InlineData("avif", MagickFormat.Avif), InlineData("jxl", MagickFormat.Jxl)]
    public void Other_formats_match_their_png(string ext, MagickFormat format)
    {
        if (!Decoder.HasMagick) return;   // the tests need it to write these files
        using var t = new Pics(); using var b = Pics.Draw(7); var png = Pics.Read(t.Save("a.png", b)); var path = Path.Combine(t.Dir, "a." + ext);
        using (var m = Magick(b)) m.Write(path, format);
        var r = Pics.Read(path); var d = Signature.Compare(png.Grid, r.Grid);
        Assert.Equal((800, 600, 1, ext.ToUpperInvariant()), (r.Width, r.Height, r.Frames, r.Format));
        Assert.True(d.Global < 3, d.ToString());
        using var shown = Decoder.Load(path, 200); Assert.Equal((200, 150), (shown.Width, shown.Height));
    }

    [Fact]
    public void Tiff_pages_rotation_cmyk_and_transparency()
    {
        if (!Decoder.HasMagick) return;
        using var t = new Pics(); using var b = Pics.Draw(8); var png = Pics.Read(t.Save("a.png", b)); string P(string n) => Path.Combine(t.Dir, n);
        using (var pages = new MagickImageCollection { Magick(b), Magick(b) }) pages.Write(P("pages.tif"), MagickFormat.Tiff);
        Assert.Equal(2, Pics.Read(P("pages.tif")).Frames);
        using (var turned = Pics.Turn(b, 3)) using (var m = Magick(turned)) { m.Orientation = Orientation.RightTop; m.Write(P("turned.tif"), MagickFormat.Tiff); }
        var r = Pics.Read(P("turned.tif")); Assert.Equal((800, 600), (r.Width, r.Height)); Assert.True(Signature.Compare(png.Grid, r.Grid).Global < 3);
        using (var shown = Decoder.Load(P("turned.tif"), 0)) Assert.Equal(b.GetPixel(100, 80), shown.GetPixel(100, 80));
        using (var m = Magick(b)) { m.ColorSpace = ColorSpace.CMYK; m.Write(P("cmyk.tif"), MagickFormat.Tiff); }
        Assert.True(Signature.Compare(png.Grid, Pics.Read(P("cmyk.tif")).Grid).Global < 4);
        using (var clear = new SKBitmap(400, 300)) { using (var c = new SKCanvas(clear)) { c.Clear(); using var p = new SKPaint { Color = new(200, 40, 90, 128) }; c.DrawOval(200, 150, 120, 90, p); } using var m = Magick(clear); m.Write(P("clear.tif"), MagickFormat.Tiff); t.Save("clear.png", clear); }
        Assert.True(Signature.Compare(Pics.Read(P("clear.png")).Grid, Pics.Read(P("clear.tif")).Grid).Global < 2);
    }

    [Fact]
    public void Previews_are_upright()
    {
        if (!Decoder.HasMagick) return;
        using var t = new Pics(); using var b = Pics.Draw(5);
        foreach (var (exif, stored) in new[] { (1, 0), (2, 4), (3, 2), (4, 6), (5, 7), (6, 3), (7, 5), (8, 1) })
        {
            using var turned = Pics.Turn(b, stored); using (var m = Magick(turned)) { m.Orientation = (Orientation)exif; m.Write(Path.Combine(t.Dir, "x.tif"), MagickFormat.Tiff); }
            using var full = Decoder.Load(Path.Combine(t.Dir, "x.tif"), 0); using var small = Decoder.Load(Path.Combine(t.Dir, "x.tif"), 400);
            Assert.Equal((800, 600, 400, 300), (full.Width, full.Height, small.Width, small.Height));
            foreach (var (x, y) in new[] { (100, 80), (700, 90), (90, 500), (650, 520) }) Assert.Equal(b.GetPixel(x, y), full.GetPixel(x, y));
        }
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\"><rect width=\"9\" height=\"9\"/></svg>")]
    [InlineData("%!PS-Adobe-3.0\nshowpage")]
    [InlineData("<?xml version=\"1.0\"?><image><read filename=\"/etc/hostname\"/></image>")]
    [InlineData("push graphic-context\nviewbox 0 0 100 100\npop graphic-context")]
    public void Only_pictures_are_given_to_ImageMagick(string content)
        => Assert.Throws<InvalidDataException>(() => Decoder.Read("a.tif", System.Text.Encoding.UTF8.GetBytes(content), 0));
}

public class FileSystemTests
{
    static void Run(string exe, params string[] args) { using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true })!; p.WaitForExit(); Assert.Equal(0, p.ExitCode); }

    [Fact]
    public async Task A_file_reached_through_two_paths_is_not_a_duplicate()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("one/a.png", a); var link = Path.Combine(t.Dir, "one", "linked.png"); var copy = Path.Combine(t.Dir, "one", "copy.png");
        if (OperatingSystem.IsWindows()) Run("cmd", "/c", "mklink", "/H", Path.GetFullPath(link), Path.GetFullPath(p)); else Run("ln", p, link);
        File.Copy(p, copy); File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(p));
        var (s, sc) = await t.Scan();
        Assert.Equal(FileId.Of(p), FileId.Of(link)); Assert.NotNull(FileId.Of(p)); Assert.NotEqual(FileId.Of(p), FileId.Of(copy));
        Assert.Equal(1, sc.SameFile); Assert.Equal(2, s.Count); Assert.Equal(2, Assert.Single(s.Groups(new(Strictness.Identical))).Members.Count);
    }

    /// <summary>The records are made by hand here, since a scan would notice this pair. It can't when a network folder is mounted twice.</summary>
    [Fact]
    public void Deleting_permanently_spares_the_kept_file_seen_through_another_path()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("one/a.png", a); var copy = t.Save("one/copy.png", a); var folder = Path.Combine(t.Dir, "one"); var link = Path.Combine(t.Dir, "two");
        if (OperatingSystem.IsWindows()) Run("cmd", "/c", "mklink", "/J", Path.GetFullPath(link), Path.GetFullPath(folder)); else Directory.CreateSymbolicLink(link, folder);
        try
        {
            var kept = Pics.Read(Path.Combine(link, "a.png")); var r = FileActions.DeletePermanently([Pics.Read(p), Pics.Read(copy)], [kept]);
            Assert.Equal(copy, Assert.Single(r.Done).Path); Assert.Contains("the same file as " + kept.Path, Assert.Single(r.Skipped).Reason);
            Assert.Equal(["a.png"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task Links_are_not_followed()
    {
        if (OperatingSystem.IsWindows()) return;   // needs special rights there
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("one/a.png", a);
        File.CreateSymbolicLink(Path.Combine(t.Dir, "one", "b.png"), p); Directory.CreateSymbolicLink(Path.Combine(t.Dir, "two"), Path.Combine(t.Dir, "one"));
        Assert.Equal(1, (await t.Scan()).Scanner.Found);
    }

    [Fact]
    public async Task Names_that_differ_only_in_case()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); using var b = Pics.Draw(2); t.Save("P/a.png", a); t.Save("p/A.png", b);
        bool apart = Directory.GetFileSystemEntries(t.Dir).Length == 2;
        Assert.Equal(OperatingSystem.IsLinux(), apart);
        var (_, sc) = await t.Scan(null, false, "P", "p");
        Assert.Equal(apart ? 2 : 1, sc.Found);
    }

    /// <summary>Uses the real trash, so on Windows and macOS it only runs on the build server.</summary>
    [Fact]
    public void Trash_takes_files_and_can_give_them_back()
    {
        if (!OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == null) return;
        using var t = new Pics(); using var a = Pics.Draw(1); using var b = Pics.Draw(2);
        var old = Environment.GetEnvironmentVariable("XDG_DATA_HOME"); var data = Path.Combine(t.Dir, "data");
        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);
            var one = t.Save("one/ä 100% #1.png", a); var two = t.Save("two/ä 100% #1.png", b); var bytes = File.ReadAllBytes(two);
            var result = FileActions.Recycle([Pics.Read(one), Pics.Read(two)]);
            Assert.Empty(result.Skipped); Assert.Equal(2, result.Done.Count); Assert.False(File.Exists(one)); Assert.False(File.Exists(two));
            if (!OperatingSystem.IsLinux()) return;
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data, "Trash/files/ä 100% #1.2.png")));
            var note = File.ReadAllLines(Path.Combine(data, "Trash/info/ä 100% #1.2.png.trashinfo"));
            Assert.Equal("[Trash Info]", note[0]); Assert.Equal(two, Uri.UnescapeDataString(note[1]["Path=".Length..])); Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", note[2]);
        }
        finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", old); }
    }

    /// <summary>/dev/shm is a drive of its own on Linux.</summary>
    [Fact]
    public void Trash_on_another_drive_stays_on_that_drive()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("a.png", a);
        var dir = Directory.CreateDirectory($"/dev/shm/visitwin-{Guid.NewGuid():N}").FullName; var there = Path.Combine(dir, "a.png"); var link = Path.Combine(t.Dir, "link");
        string trash = $"/dev/shm/.Trash-{FileId_UserId()}"; bool existed = Directory.Exists(trash); var name = $"{Guid.NewGuid():N}.png"; there = Path.Combine(dir, name);
        try
        {
            File.Copy(p, there); Directory.CreateSymbolicLink(link, dir);   // reached through a link in another drive
            Assert.Empty(FileActions.Recycle([Pics.Read(Path.Combine(link, name))]).Skipped);
            Assert.True(File.Exists($"{trash}/files/{name}")); Assert.Contains($"Path={Path.GetFileName(dir)}/{name}", File.ReadAllText($"{trash}/info/{name}.trashinfo"));
        }
        finally
        {
            Directory.Delete(dir, true); File.Delete($"{trash}/files/{name}"); File.Delete($"{trash}/info/{name}.trashinfo");
            if (!existed && Directory.Exists(trash)) Directory.Delete(trash, true);
        }
        static string FileId_UserId() { using var p = Process.Start(new ProcessStartInfo("id", "-u") { RedirectStandardOutput = true })!; return p.StandardOutput.ReadToEnd().Trim(); }
    }

    [Fact]
    public void A_file_that_cannot_go_to_the_trash_stays()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("a.png", a); var old = Environment.GetEnvironmentVariable("XDG_DATA_HOME"); var data = Directory.CreateDirectory(Path.Combine(t.Dir, "data")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(data, "Trash"), "in the way"); Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);
            var r = FileActions.Recycle([Pics.Read(p)]); Assert.Empty(r.Done); Assert.Equal("there is no Trash on that drive", Assert.Single(r.Skipped).Reason); Assert.True(File.Exists(p));
        }
        finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", old); }
    }
}

/// <summary>Files made by macOS itself, read by ImageMagick on Apple Silicon and by macOS on Intel.</summary>
public class MacFormatTests
{
    [Theory]
    [InlineData("tif", "tiff"), InlineData("heic", "heic"), InlineData("tga", "tga")]
    public void Mac_files_match_and_are_upright(string ext, string format)
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var t = new Pics(); using var b = Pics.Draw(7); var upright = Pics.Read(t.Save("a.png", b)); var path = Path.Combine(t.Dir, "a." + ext);
        Sips("a.png"); Check();
        if (ext == "tga") return;   // can't hold an orientation
        using (var r = Pics.Turn(b, 3))   // stored turned, with a note to turn it back
        {
            var jpg = File.ReadAllBytes(t.Save("b.jpg", r, 98)); byte[] app1 = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "II*\0"u8, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            File.WriteAllBytes(Path.Combine(t.Dir, "b.jpg"), [.. jpg[..2], .. app1, .. jpg[2..]]);
        }
        Sips("b.jpg"); Check();

        void Sips(string from) { using var p = Process.Start(new ProcessStartInfo("sips", ["-s", "format", format, Path.Combine(t.Dir, from), "--out", path]) { RedirectStandardOutput = true, RedirectStandardError = true })!; string said = p.StandardError.ReadToEnd(); p.WaitForExit(); Assert.True(File.Exists(path), said); }
        void Check()
        {
            var r = Pics.Read(path); var d = Signature.Compare(upright.Grid, r.Grid);
            Assert.Equal((800, 600, 1), (r.Width, r.Height, r.Frames)); Assert.True(d.Global < 5, d.ToString());
            using var shown = Decoder.Load(path, 400); Assert.Equal((400, 300), (shown.Width, shown.Height)); File.Delete(path);
        }
    }
}
