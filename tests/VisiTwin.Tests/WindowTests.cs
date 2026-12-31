using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using VisiTwin.Core;

namespace VisiTwin.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Drives the real window without a screen. With VISITWIN_SHOTS set to a folder, pictures of it are saved there.</summary>
public class WindowTests
{
    static readonly HeadlessUnitTestSession Ui = HeadlessUnitTestSession.StartNew(typeof(TestApp));
    static readonly string? Shots = Environment.GetEnvironmentVariable("VISITWIN_SHOTS");

    sealed class Setup : IDisposable
    {
        public Pics Pics { get; } = new();
        public string Data { get; } = Directory.CreateTempSubdirectory("visitwin-data-").FullName;
        public MainWindow Window { get; }
        public List<string> Asked { get; } = [];
        public bool Yes { get; set; } = true;

        public Setup(params string[] folders)
        {
            Window = new(new Settings { Folders = [.. folders.Select(f => Directory.CreateDirectory(Path.Combine(Pics.Dir, f)).FullName)] }, Path.Combine(Data, "cache.db"))
            { SaveOnExit = false, Answer = q => { Asked.Add(q); return Yes; } };
            Window.Show();
        }

        public T Find<T>(string name) where T : Control => Window.FindControl<T>(name)!;
        public PicVM Pic(string name) => Window.Groups.SelectMany(g => g.Pics).Single(p => Path.GetFileName(p.Record.Path) == name);
        public string[] Marked => [.. Window.Groups.SelectMany(g => g.Pics).Where(p => p.Marked).Select(p => Path.GetFileName(p.Record.Path)).Order()];

        public Point Middle(Control c) => c.TranslatePoint(new(c.Bounds.Width / 2, c.Bounds.Height / 2), Window)!.Value;
        public Border Tile(string name)
        {
            // Groups come in no fixed order, and only those in view exist as controls
            int at = Window.Groups.TakeWhile(g => g.Pics.All(p => Path.GetFileName(p.Record.Path) != name)).Count();
            Dispatcher.UIThread.RunJobs(); Find<ItemsControl>("GroupList").ScrollIntoView(at); Dispatcher.UIThread.RunJobs();
            return Window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("pic") && Path.GetFileName(((PicVM)b.DataContext!).Record.Path) == name);
        }
        public void Press(Point p, MouseButton b = MouseButton.Left) { Window.MouseMove(p); Window.MouseDown(p, b); Window.MouseUp(p, b); Dispatcher.UIThread.RunJobs(); }
        public void Press(Control c) => Press(Middle(c));
        public Button Button(string text) => Window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text);

        public async Task Until(Func<bool> done, string what)
        {
            for (int i = 0; i < 400; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); if (done()) return; await Task.Delay(25); }
            Assert.Fail($"Timed out: {what}. Status: {Window.Status}");
        }

        public void Shoot(string name, Window? w = null) { if (Shots != null) { Directory.CreateDirectory(Shots); Dispatcher.UIThread.RunJobs(); (w ?? Window).CaptureRenderedFrame()!.Save(Path.Combine(Shots, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); } }

        public void Dispose() { Window.Close(); Pics.Dispose(); try { Directory.Delete(Data, true); } catch (IOException) { } }
    }

    static Task Run(Func<Task> test) => Ui.Dispatch(async () => { await test(); return 0; }, CancellationToken.None);

    static void Fill(Pics t)
    {
        for (int i = 0; i < 6; i++) { using var b = Pics.Draw(i); t.Save($"one/{i}.png", b); t.Save($"two/{i} small.jpg", b, 60, .5f); if (i % 2 == 0) { using var e = Pics.Draw(i, edit: true); t.Save($"two/{i} edit.jpg", e, 95); } }
    }

    [Fact]
    public Task Scan_mark_preview_and_differences() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); s.Shoot("1-start");
        s.Press(s.Find<Button>("StartButton")); await s.Until(() => s.Window.Status.StartsWith("Done"), "scan");
        Assert.Equal(6, s.Window.Groups.Count); Assert.All(s.Window.Groups, g => Assert.Equal(2, g.Pics.Count));
        await s.Until(() => s.Pic("0.png").Thumb != null && s.Pic("1 small.jpg").Thumb != null, "thumbnails");

        s.Press(s.Tile("0.png")); Assert.Equal(["0.png"], s.Marked); s.Press(s.Tile("0.png")); Assert.Empty(s.Marked);
        s.Press(s.Button("Auto-select")); Assert.Equal(6, s.Marked.Length); Assert.All(s.Marked, n => Assert.EndsWith("small.jpg", n));
        s.Window.MouseMove(s.Middle(s.Tile("0 small.jpg"))); var preview = s.Find<Image>("Preview");
        await s.Until(() => preview.Source is { } b && b.Size.Width == 400, "preview"); s.Shoot("2-marked");

        // Looser: the edited versions join their groups; the marks stay
        s.Find<Slider>("Strict").Value = 4; await s.Until(() => s.Window.Groups.Sum(g => g.Pics.Count) == 15, "looser groups"); Assert.Equal(6, s.Marked.Length);
        s.Window.MouseMove(s.Middle(s.Tile("0 edit.jpg"))); s.Window.KeyPress(Key.D, RawInputModifiers.None, PhysicalKey.D, "d");
        await s.Until(() => s.Find<Image>("DiffImage").Source != null, "differences"); Assert.Contains("compared with 0.png", s.Find<SelectableTextBlock>("PathText").Text); s.Shoot("3-differences");
    });

    [Fact]
    public Task Zoom_stays_on_the_point_under_the_pointer() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups");
        s.Window.ShowPreview(s.Pic("0.png")); await s.Until(() => s.Find<Image>("Preview").Source is { } b && b.Size.Width > 200, "preview");
        var zoomed = s.Find<Grid>("Zoomed"); var at = s.Middle(zoomed) + new Point(70, -40); var before = s.Window.TranslatePoint(at, zoomed)!.Value;
        for (int i = 0; i < 5; i++) { s.Window.MouseWheel(at, new Vector(0, 1)); Dispatcher.UIThread.RunJobs(); }
        var after = s.Window.TranslatePoint(at, zoomed)!.Value; Assert.Equal(before.X, after.X, .5); Assert.Equal(before.Y, after.Y, .5); Assert.Equal(Math.Pow(1.25, 5), s.Window.Zoom.M11, .01);
        s.Window.MouseDown(at, MouseButton.Left); s.Window.MouseMove(at + new Point(30, 20)); s.Window.MouseUp(at + new Point(30, 20), MouseButton.Left); Dispatcher.UIThread.RunJobs();
        var moved = s.Window.TranslatePoint(at + new Point(30, 20), zoomed)!.Value; Assert.Equal(before.X, moved.X, .5); Assert.Equal(before.Y, moved.Y, .5);
        s.Window.KeyPress(Key.D0, RawInputModifiers.None, PhysicalKey.Digit0, "0"); Assert.True(s.Window.Zoom.IsIdentity);
    });

    [Fact]
    public Task Protected_pictures_and_hidden_groups() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups");
        MenuItem Item(string pic, string text) => s.Window.PicMenu(s.Pic(pic)).Items.OfType<MenuItem>().Single(i => ((string)i.Header!).StartsWith(text));
        void Choose(MenuItem i) => i.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Choose(Item("0 small.jpg", "Keep")); Assert.True(s.Pic("0 small.jpg").Protected); Assert.True(Item("0 small.jpg", "Keep").IsChecked);
        s.Press(s.Tile("0 small.jpg")); Assert.Empty(s.Marked); s.Window.AutoMark(); Assert.DoesNotContain("0 small.jpg", s.Marked); Assert.Contains("0.png", s.Marked);
        s.Press(s.Button("Un-select")); Assert.Empty(s.Marked); Choose(Item("1.png", "Mark all")); Assert.Equal(["1 small.jpg"], s.Marked);
        s.Press(s.Middle(s.Tile("1.png")), MouseButton.Right); s.Shoot("4-menu");
        Choose(Item("2.png", "These")); await s.Until(() => s.Window.Groups.Count == 5, "hidden group");
        s.Yes = true; await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 5, "still hidden after a new scan"); Assert.Contains("Starting again", s.Asked[0]);
    });

    [Fact]
    public Task Nothing_happens_to_files_without_a_yes() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups");
        s.Window.AutoMark(); string Two(string n) => Path.Combine(s.Pics.Dir, "two", n); var target = Directory.CreateDirectory(Path.Combine(s.Pics.Dir, "moved")).FullName;
        s.Yes = false; await s.Window.DeleteAsync(); await s.Window.MoveAsync(target);
        Assert.Equal(2, s.Asked.Count); Assert.Contains("6 pictures", s.Asked[0]); Assert.DoesNotContain("Warning", s.Asked[0]); Assert.True(File.Exists(Two("0 small.jpg"))); Assert.Empty(Directory.GetFiles(target));
        // The copy that would be kept has gone: the question says so
        File.Delete(Path.Combine(s.Pics.Dir, "one", "3.png")); await s.Window.DeleteAsync(); Assert.Contains("Warning: in 1 group no unmarked copy", s.Asked[^1]);
        s.Yes = true; await s.Window.MoveAsync(target); Assert.Equal(6, Directory.GetFiles(target).Length); Assert.False(File.Exists(Two("0 small.jpg"))); await s.Until(() => s.Window.Groups.Count == 0, "groups gone"); Assert.StartsWith("Moved 6 pictures", s.Window.Status);
    });

    [Fact]
    public Task Deleting_permanently() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups"); s.Window.AutoMark();
        var delete = s.Find<SplitButton>("DeleteButton"); var item = Assert.Single(((MenuFlyout)delete.Flyout!).Items.OfType<MenuItem>()); int Small() => Directory.GetFiles(Path.Combine(s.Pics.Dir, "two"), "* small.jpg").Length;
        // The left part is the normal Delete, the arrow only opens the menu
        s.Yes = false; s.Press(delete.TranslatePoint(new(20, delete.Bounds.Height / 2), s.Window)!.Value); await s.Until(() => s.Asked.Count == 1, "question"); Assert.StartsWith("Send 6 pictures", s.Asked[0]);
        s.Press(delete.TranslatePoint(new(delete.Bounds.Width - 10, delete.Bounds.Height / 2), s.Window)!.Value); Assert.True(delete.Flyout.IsOpen); Assert.Single(s.Asked); s.Shoot("4-delete");
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); await s.Until(() => s.Asked.Count == 2, "question"); Assert.StartsWith("Permanently delete 6 pictures", s.Asked[1]); Assert.Contains("can't be undone", s.Asked[1]); Assert.Equal(6, Small());
        s.Yes = true; await s.Window.DeletePermanentlyAsync(); Assert.Equal(0, Small()); Assert.Equal(6, Directory.GetFiles(Path.Combine(s.Pics.Dir, "one")).Length); Assert.Empty(s.Window.Groups); Assert.StartsWith("Permanently deleted 6 pictures", s.Window.Status); Assert.Equal(3, s.Asked.Count);
    });

    /// <summary>What someone with a network drive sees: the normal Delete fails, says why and points to the other one.</summary>
    [Fact]
    public Task Without_a_trash_the_files_stay_marked() => Run(async () =>
    {
        if (!OperatingSystem.IsLinux()) return;
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups"); s.Window.AutoMark();
        var old = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try { File.WriteAllText(Path.Combine(s.Data, "Trash"), "in the way"); Environment.SetEnvironmentVariable("XDG_DATA_HOME", s.Data); await s.Window.DeleteAsync(); }
        finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", old); }
        Assert.Contains("there is no Trash on that drive", s.Asked[^1]); Assert.Contains("Delete permanently", s.Asked[^1]); Assert.Equal(6, s.Marked.Length);
        await s.Window.DeletePermanentlyAsync(); Assert.Empty(s.Window.Groups);
    });

    [Fact]
    public Task Folder_list() => Run(async () =>
    {
        using var s = new Setup("one", "two"); var list = s.Find<ListBox>("FolderList"); list.SelectedIndex = 0; Dispatcher.UIThread.RunJobs();
        Assert.False(s.Find<Button>("FolderUp").IsEnabled); s.Press(s.Find<Button>("FolderDown")); Assert.Equal(["two", "one"], list.Items.Cast<FolderVM>().Select(f => f.Name)); Assert.Equal(1, list.SelectedIndex);
        await s.Window.AddFolder(Path.Combine(s.Pics.Dir, "one") + Path.DirectorySeparatorChar); Assert.Equal(2, list.ItemCount); Assert.Contains("already", s.Window.Status);
        await s.Window.AddFolder(Path.Combine(s.Pics.Dir, "A folder with quite a long name that has to wrap", "and another long one inside it"));
        await s.Until(() => list.Items.Cast<FolderVM>().Last().Missing, "missing folder"); s.Shoot("5-folders");
        s.Press(s.Find<Button>("FolderRemove")); Assert.Equal(2, list.ItemCount);
    });

    [Fact]
    public Task Ignoring_a_subfolder() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); using (var b = Pics.Draw(0)) s.Pics.Save("one/sub/extra.png", b);
        string sub = Path.Combine(s.Pics.Dir, "one", "sub"); var one = s.Find<ListBox>("FolderList").Items.Cast<FolderVM>().First();
        s.Window.IgnoreFolder(s.Pics.Dir); Assert.Contains("not inside", s.Window.Status); s.Window.IgnoreFolder(one.Path); Assert.Contains("in the list itself", s.Window.Status); Assert.Empty(one.Ignored);
        s.Window.IgnoreFolder(sub); s.Window.IgnoreFolder(sub); Assert.Equal("sub", Assert.Single(one.Ignored).Name); s.Shoot("5-ignored");
        await s.Window.StartAsync(); Assert.Equal(12, s.Window.Groups.Sum(g => g.Pics.Count));
        s.Press(s.Button("✕")); Assert.Empty(one.Ignored); await s.Window.StartAsync(); Assert.Equal(13, s.Window.Groups.Sum(g => g.Pics.Count));
        // Adding it to the list by itself, or removing the folder it is in, ends the ignoring
        s.Window.IgnoreFolder(sub); await s.Window.AddFolder(sub); Assert.Empty(one.Ignored); s.Press(s.Find<Button>("FolderRemove"));
        s.Window.IgnoreFolder(sub); s.Find<ListBox>("FolderList").SelectedIndex = 0; Dispatcher.UIThread.RunJobs(); s.Press(s.Find<Button>("FolderRemove"));
        await s.Window.AddFolder(one.Path); Assert.All(s.Find<ListBox>("FolderList").Items.Cast<FolderVM>(), f => Assert.Empty(f.Ignored));
    });

    [Fact]
    public Task Closing_with_marks_asks_first() => Run(async () =>
    {
        using var s = new Setup("one", "two"); Fill(s.Pics); await s.Window.StartAsync(); await s.Until(() => s.Window.Groups.Count == 6, "groups");
        s.Window.AutoMark(); s.Window.SaveOnExit = true; s.Window.SettingsPath = Path.Combine(s.Data, "settings.json"); bool closed = false; s.Window.Closed += (_, _) => closed = true;
        s.Yes = false; s.Window.Close(); await s.Until(() => s.Asked.Count == 1, "question"); Assert.False(closed);
        s.Yes = true; s.Window.Close(); await s.Until(() => closed, "close"); Assert.Contains("\"Folders\"", File.ReadAllText(Path.Combine(s.Data, "settings.json")));
    });

    [Fact]
    public Task Other_windows_and_the_light_theme() => Run(async () =>
    {
        var app = Application.Current!;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                app.RequestedThemeVariant = theme; using var s = new Setup("one", "two"); Fill(s.Pics); var tabs = s.Find<TabControl>("Tabs");
                await s.Window.StartAsync(); s.Window.AutoMark(); s.Window.ShowPreview(s.Pic("1.png")); await s.Until(() => s.Window.Groups.SelectMany(g => g.Pics).Take(6).All(p => p.Thumb != null) && s.Find<Image>("Preview").Source?.Size.Width > 200, "pictures");
                for (int i = 0; i < 3; i++) { tabs.SelectedIndex = i; Dispatcher.UIThread.RunJobs(); s.Shoot($"6-{theme}-tab{i}"); }
                var about = new AboutWindow(); about.Show(); s.Shoot($"7-{theme}-about", about); about.Close();
                using (var r = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("NOTICES")!)) { var sw = System.Diagnostics.Stopwatch.StartNew(); var text = AboutWindow.ShowText(s.Window, "Notices", r.ReadToEnd(), "monospace"); s.Shoot($"9-{theme}-notices", text); text.Close(); Assert.True(sw.Elapsed.TotalSeconds < 3, sw.Elapsed.ToString()); }
                s.Window.Answer = null; var asking = s.Window.DeleteAsync(); Dispatcher.UIThread.RunJobs(); var box = Assert.Single(s.Window.OwnedWindows); s.Shoot($"8-{theme}-question", box);
                box.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); await s.Until(() => asking.IsCompleted, "answer"); Assert.Equal(12, Directory.GetFiles(s.Pics.Dir, "*", SearchOption.AllDirectories).Length - 3);   // Enter means Cancel
            }
        }
        finally { app.RequestedThemeVariant = ThemeVariant.Default; }
    });
}
