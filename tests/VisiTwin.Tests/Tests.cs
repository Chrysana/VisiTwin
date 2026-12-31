using System.Diagnostics;
using VisiTwin.Core;
using SkiaSharp;

namespace VisiTwin.Tests;

/// <summary>A temporary folder with drawn pictures; every seed gives a different picture.</summary>
public sealed class Pics : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("visitwin-test-").FullName;
    public void Dispose() => Directory.Delete(Dir, true);

    public static SKBitmap Draw(int seed, int w = 800, int h = 600, bool edit = false)
    {
        var rnd = new Random(seed); var b = new SKBitmap(w, h); using var c = new SKCanvas(b);
        SKColor Color() => new((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
        c.Clear(Color());
        for (int i = 0; i < 25; i++)
        {
            using var p = new SKPaint { Color = Color(), IsAntialias = true };
            c.DrawOval(rnd.Next(w), rnd.Next(h), rnd.Next(w / 20, w / 4), rnd.Next(h / 20, h / 4), p);
        }
        if (edit) { using var p = new SKPaint { Color = b.GetPixel(w / 3, h / 3).Red > 127 ? SKColors.Black : SKColors.White }; c.DrawRect(w / 3f, h / 3f, w * .06f, h * .06f, p); }
        return b;
    }

    public string Save(string name, SKBitmap b, int quality = 92, float scale = 1)
    {
        string path = Path.Combine(Dir, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var small = scale == 1 ? b.Copy() : b.Resize(new SKImageInfo((int)(b.Width * scale), (int)(b.Height * scale)), new SKSamplingOptions(SKCubicResampler.Mitchell));
        var fmt = Path.GetExtension(name) switch { ".png" => SKEncodedImageFormat.Png, ".webp" => SKEncodedImageFormat.Webp, _ => SKEncodedImageFormat.Jpeg };
        using var s = File.Create(path); small.Encode(s, fmt, quality); return path;
    }

    public static ImageRecord Read(string p, int root = 0) => Decoder.Read(p, File.ReadAllBytes(p), File.GetLastWriteTimeUtc(p).Ticks, root);

    public static SKBitmap Turn(SKBitmap b, int orientation)
    {
        bool side = (orientation & 1) != 0; var r = new SKBitmap(side ? b.Height : b.Width, side ? b.Width : b.Height); using var c = new SKCanvas(r);
        c.Translate(r.Width / 2f, r.Height / 2f); c.RotateDegrees(90 * (orientation & 3)); if ((orientation & 4) != 0) c.Scale(-1, 1);
        c.DrawBitmap(b, -b.Width / 2f, -b.Height / 2f); return r;
    }

    public async Task<(Session Session, Scanner Scanner)> Scan(Cache? cache = null, bool turned = false, params string[] folders)
    {
        var s = new Session { Turned = turned };
        var sc = new Scanner(new(folders.Length == 0 ? [Dir] : folders.Select(f => Path.Combine(Dir, f)).ToList(), Turned: turned), cache, s);
        await sc.RunAsync(); return (s, sc);
    }
}

public class MatchingTests
{
    static string[][] Names(Session s, Strictness k, bool between = false) =>
        s.Groups(new(k, between)).Select(g => g.Members.Select(m => Path.GetFileName(m.Path)).Order().ToArray()).OrderBy(g => g[0]).ToArray();

    [Fact]
    public async Task Finds_resized_and_converted_copies_but_not_other_pictures()
    {
        using var t = new Pics();
        for (int i = 0; i < 12; i++) { using var b = Pics.Draw(i); t.Save($"{i:00}a.png", b); t.Save($"{i:00}b.jpg", b, 60, .5f); t.Save($"{i:00}c.webp", b, 70, .7f); }
        var (s, sc) = await t.Scan();
        Assert.Empty(sc.Failures);
        Assert.Equal(Enumerable.Range(0, 12).Select(i => new[] { $"{i:00}a.png", $"{i:00}b.jpg", $"{i:00}c.webp" }), Names(s, Strictness.Basic));
        Assert.Empty(Names(s, Strictness.Identical));
    }

    [Fact]
    public async Task A_small_edit_is_not_a_copy_until_the_slider_is_loosened()
    {
        using var t = new Pics();
        for (int i = 0; i < 8; i++) { using var a = Pics.Draw(i); using var e = Pics.Draw(i, edit: true); t.Save($"{i}.png", a); t.Save($"{i}e.jpg", e, 95); }
        var (s, _) = await t.Scan();
        Assert.Empty(Names(s, Strictness.Basic));
        Assert.Equal(8, Names(s, Strictness.Loose).Length);
    }

    [Fact]
    public async Task Turned_and_mirrored_copies_need_the_option()
    {
        using var t = new Pics(); using var b = Pics.Draw(3);
        for (int o = 0; o < 8; o++) { using var r = Pics.Turn(b, o); t.Save($"{o}.png", r); }
        var (off, _) = await t.Scan(); var (on, _) = await t.Scan(turned: true);
        Assert.Empty(Names(off, Strictness.Basic));
        Assert.Equal(8, Assert.Single(Names(on, Strictness.Basic)).Length);
    }

    [Fact]
    public void Exif_orientation_is_applied()
    {
        using var t = new Pics(); using var b = Pics.Draw(5); var upright = Pics.Read(t.Save("u.png", b));
        // EXIF value -> the turn that has to be undone in the stored pixels
        foreach (var (exif, stored) in new[] { (2, 4), (3, 2), (4, 6), (5, 7), (6, 3), (7, 5), (8, 1) })
        {
            using var r = Pics.Turn(b, stored); var jpg = File.ReadAllBytes(t.Save("x.jpg", r, 95));
            byte[] app1 = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "II*\0"u8, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)exif, 0, 0, 0, 0, 0, 0, 0];
            var rec = Decoder.Read("x.jpg", [.. jpg[..2], .. app1, .. jpg[2..]], 0);
            Assert.Equal((800, 600), (rec.Width, rec.Height));
            var d = Signature.Compare(upright.Grid, rec.Grid);
            Assert.True(d.Global < 4, $"EXIF {exif}: {d}");
        }
    }

    [Fact]
    public async Task Only_matches_between_folders_when_asked()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); using var b = Pics.Draw(2);
        t.Save("one/a1.png", a); t.Save("one/a2.png", a); t.Save("one/b1.png", b); t.Save("two/b2.jpg", b);
        var (s, _) = await t.Scan(null, false, "one", "two");
        Assert.Equal(2, Names(s, Strictness.Basic).Length);
        Assert.Equal(["b1.png", "b2.jpg"], Assert.Single(Names(s, Strictness.Basic, between: true)));
    }

    [Fact]
    public async Task Ignored_subfolders_are_left_out_with_everything_in_them()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); string In(string f) => Path.Combine(t.Dir, f);
        t.Save("a.png", a); t.Save("no/b.png", a); t.Save("no/deep/c.png", a); t.Save("no/listed/d.png", a); t.Save("no2/e.png", a);
        async Task<string[]> Found(params string[] folders) { var s = new Session(); await new Scanner(new(folders, Ignored: [In("no") + Path.DirectorySeparatorChar]), null, s).RunAsync(); return Assert.Single(Names(s, Strictness.Identical)); }
        Assert.Equal(["a.png", "e.png"], await Found(t.Dir));
        // Unless a folder inside it was added by itself
        Assert.Equal(["a.png", "d.png", "e.png"], await Found(t.Dir, In("no/listed")));
    }

    [Fact]
    public void Inside_a_folder_or_a_whole_drive()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!; string P(string p) => Path.Combine(root, p);
        Assert.True(Paths.IsInside(P("a"), root)); Assert.True(Paths.IsInside(Path.Combine(P("a"), "b"), P("a"))); Assert.False(Paths.IsInside(P("ab"), P("a"))); Assert.False(Paths.IsInside(P("a"), P("a")));
    }

    [Fact]
    public async Task Cut_off_files_are_reported_and_never_matched()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("a.jpg", a); var data = File.ReadAllBytes(p);
        File.WriteAllBytes(Path.Combine(t.Dir, "cut.jpg"), data[..(data.Length / 2)]); File.WriteAllText(Path.Combine(t.Dir, "text.jpg"), "not a picture");
        var (s, sc) = await t.Scan();
        Assert.Equal(1, s.Count); Assert.Equal(2, sc.Failures.Count);
    }

    [Fact]
    public async Task The_cache_is_used_until_a_file_changes()
    {
        using var t = new Pics(); using var c = Directory.CreateTempSubdirectory("visitwin-cache-") is var d ? new TempCache(d.FullName) : null!;
        using var a = Pics.Draw(1); using var b = Pics.Draw(2); t.Save("a.png", a); t.Save("a2.jpg", a); var changing = t.Save("b.png", b);
        Assert.Equal(0, (await t.Scan(c.Cache)).Scanner.FromCache);
        var again = await t.Scan(c.Cache); Assert.Equal(3, again.Scanner.FromCache); Assert.Single(Names(again.Session, Strictness.Basic));
        t.Save("b.png", a); File.SetLastWriteTimeUtc(changing, DateTime.UtcNow.AddMinutes(1));
        var third = await t.Scan(c.Cache); Assert.Equal(2, third.Scanner.FromCache);
        Assert.Equal(3, Assert.Single(Names(third.Session, Strictness.Basic)).Length);
    }

    sealed class TempCache(string dir) : IDisposable
    { public Cache Cache { get; } = new(Path.Combine(dir, "c.db")); public void Dispose() { Cache.Dispose(); Directory.Delete(dir, true); } }

    [Fact]
    public async Task Pairs_marked_as_not_duplicates_stay_hidden()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); t.Save("a.png", a); t.Save("b.jpg", a);
        var (s, _) = await t.Scan(); var g = Assert.Single(s.Groups(new(Strictness.Basic)));
        s.SetNotDuplicates([(g.Members[1].ContentHash, g.Members[0].ContentHash)]);
        Assert.Empty(s.Groups(new(Strictness.Loose)));
    }

    [Fact]
    public void Fifty_thousand_pictures_compare_in_seconds()
    {
        var rnd = new Random(1); var m = new Matcher(); var coarse = new byte[81];
        for (int i = 0; i < 50_000; i++)
        {
            var g = new byte[Signature.Bytes]; rnd.NextBytes(coarse);
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) g[y * 64 + x] = coarse[y / 8 * 9 + x / 8];
            m.Add(new ImageRecord { Path = "", Width = 4, Height = 3, Grid = g });
        }
        var sw = Stopwatch.StartNew(); m.FindPairs(0, false); double s = sw.Elapsed.TotalSeconds;
        Console.WriteLine($"50,000 pictures (1.25 billion pairs) compared in {s:F2} s");
        Assert.True(s < 15, $"{s:F1} s");
    }
}

public class SafetyTests
{
    static ImageRecord R(string path, int w = 100, int h = 100, long size = 1000, int root = 0, string format = "JPEG", long time = 0) =>
        new() { Path = path, Width = w, Height = h, FileSize = size, Root = root, Format = format, ModifiedTicks = time };

    static DuplicateGroup Group(ImageRecord[] m, params (int, int)[] links)
    {
        for (int i = 0; i < m.Length; i++) typeof(ImageRecord).GetProperty("Index")!.SetValue(m[i], i);
        return new([.. m], links.Length > 0 ? [.. links] : [.. from i in Enumerable.Range(0, m.Length) from j in Enumerable.Range(i + 1, m.Length - i - 1) select (i, j)]);
    }

    [Fact]
    public void Keeps_the_best_and_marks_the_rest()
    {
        ImageRecord small = R("small", 50, 50), big = R("big", 200, 200), bmp = R("bmp", 200, 200, 99999, format: "BMP"), light = R("light", 200, 200, 500);
        Assert.Equal(["small", "bmp", "light"], AutoSelect.Choose(Group([small, big, bmp, light]), new()).Select(r => r.Path).OrderBy(p => Array.IndexOf(["small", "bmp", "light"], p)));
    }

    [Fact]
    public void A_raw_file_is_never_given_up_for_a_jpeg()
        => Assert.Equal("jpg", Assert.Single(AutoSelect.Choose(Group([R("jpg", 6000, 4000, 9_000_000, root: 0), R("raw", 5990, 3990, 8_000_000, root: 1, format: "NEF")]), new())).Path);

    [Fact]
    public void Folder_priority_decides_between_identical_files()
        => Assert.Equal("b", Assert.Single(AutoSelect.Choose(Group([R("b", root: 1), R("a", root: 0)]), new())).Path);

    [Fact]
    public void Never_marks_a_picture_that_did_not_match_a_kept_one()
    {
        // big ~ middle ~ small, but big and small were never matched with each other
        var marked = AutoSelect.Choose(Group([R("big", 300, 300), R("middle", 200, 200), R("small", 100, 100)], (0, 1), (1, 2)), new());
        Assert.Equal("middle", Assert.Single(marked).Path);
    }

    [Fact]
    public void Protected_pictures_are_never_marked_and_something_is_always_kept()
    {
        var rnd = new Random(4);
        for (int n = 0; n < 3000; n++)
        {
            var m = Enumerable.Range(0, rnd.Next(2, 8)).Select(i => R($"{i}", rnd.Next(1, 4), 1, rnd.Next(3), rnd.Next(3), rnd.Next(2) == 0 ? "BMP" : "PNG")).ToArray();
            var links = (from i in Enumerable.Range(0, m.Length) from j in Enumerable.Range(i + 1, m.Length - i - 1) where rnd.Next(2) == 0 select (i, j)).ToArray();
            var g = links.Length == 0 ? Group(m) : Group(m, links); var safe = m.Where(_ => rnd.Next(4) == 0).ToHashSet();
            var marked = AutoSelect.Choose(g, new(rnd.Next(2) == 0, rnd.Next(2) == 0, rnd.Next(2) == 0), safe.Contains);
            Assert.True(marked.Count < m.Length); Assert.DoesNotContain(marked, safe.Contains);
            Assert.All(marked, x => Assert.Contains(m.Except(marked), k => g.DirectMatch(k, x)));
        }
    }

    [Fact]
    public void Files_that_changed_since_the_scan_are_left_alone()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); var p = t.Save("a.png", a); var r = Pics.Read(p);
        Assert.Null(FileActions.Changed(r)); File.AppendAllText(p, "x");
        var result = FileActions.Recycle([r]);
        Assert.Empty(result.Done); Assert.Single(result.Skipped); Assert.True(File.Exists(p));
    }

    [Fact]
    public void Deleting_permanently_takes_only_unchanged_files()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); var kept = Pics.Read(t.Save("keep/a.png", a)); var copy = Pics.Read(t.Save("in/a.png", a)); var changed = Pics.Read(t.Save("in/b.png", a)); var gone = Pics.Read(t.Save("in/c.png", a));
        File.AppendAllText(changed.Path, "x"); File.Delete(gone.Path);
        var result = FileActions.DeletePermanently([copy, changed, gone], [kept]);
        Assert.Equal(copy, Assert.Single(result.Done)); Assert.Equal(["changed since the scan", "no longer there"], result.Skipped.Select(s => s.Reason));
        Assert.Equal(["b.png"], Directory.GetFileSystemEntries(Path.Combine(t.Dir, "in")).Select(Path.GetFileName)); Assert.True(File.Exists(kept.Path));
    }

    [Fact]
    public void Moving_never_overwrites()
    {
        using var t = new Pics(); using var a = Pics.Draw(1); using var b = Pics.Draw(2); var p = t.Save("in/a.png", a); var taken = t.Save("out/a.png", b); var before = File.ReadAllBytes(taken);
        var result = FileActions.Move([Pics.Read(p)], Path.Combine(t.Dir, "out"));
        Assert.Single(result.Done); Assert.Equal(before, File.ReadAllBytes(taken)); Assert.True(File.Exists(Path.Combine(t.Dir, "out", "a (2).png"))); Assert.False(File.Exists(p));
    }
}
