using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SkiaSharp;
using VisiTwin.Core;

namespace VisiTwin;

public partial class MainWindow : Window
{
    readonly Settings _settings;
    readonly ObservableCollection<GroupVM> _groups = [];
    readonly ObservableCollection<FolderVM> _folders;
    readonly Dictionary<ImageRecord, PicVM> _pics = [];
    readonly Dictionary<string, TextBlock> _stats = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Stopwatch _clock = new();
    readonly bool _ready;
    Cache? _cache;
    Session? _session;
    Scanner? _scanner;
    CancellationTokenSource? _stop;
    long _lastRefresh;
    readonly string _cachePath;

    static readonly (string Name, string Text)[] Levels =
    [
        ("Identical", "Only files that are exactly the same, byte for byte."),
        ("Strict", "The same picture at another size or in another format, with almost no visible difference."),
        ("Basic", "The same picture resized, recompressed or slightly adjusted. Edited versions are left out."),
        ("Relaxed", "Also pictures with a small edit, such as added text or a changed detail. Check before deleting."),
        ("Loose", "Also variants, slight crops and pictures that merely look alike. Expect some wrong matches."),
    ];

    public MainWindow() : this(Settings.Load(), Cache.DefaultPath) { }

    internal MainWindow(Settings settings, string cachePath)
    {
        (_settings, _cachePath) = (settings, cachePath);
        InitializeComponent(); Icon = AboutWindow.AppIcon;
        Width = _settings.Width; Height = _settings.Height;
        _folders = [.. _settings.Folders.Select(f => new FolderVM(f))];
        _folders.CollectionChanged += (_, _) => ShowFolders(); Activated += (_, _) => CheckFolders();
        FolderList.ItemsSource = _folders; GroupList.ItemsSource = _groups;
        foreach (var name in new[] { "Remaining files", "Loaded pictures", "Duplicate pictures", "Duplicate groups", "Couldn't be read", "Time" }) AddStat(name);
        (Subfolders.IsChecked, Turned.IsChecked, Between.IsChecked, Hidden.IsChecked) = (_settings.Subfolders, _settings.Turned, _settings.BetweenFolders, _settings.HiddenFolders);
        (LowerRes.IsChecked, Uncompressed.IsChecked, SmallerFile.IsChecked, OnlyCopies.IsChecked) = (_settings.LowerResolution, _settings.Uncompressed, _settings.SmallerFile, _settings.OnlyTrueCopies);
        Fill(MinSide, [0, 50, 100, 200, 300, 500], _settings.MinSide); Fill(MaxSide, [0, 500, 1000, 2000, 4000, 8000], _settings.MaxSide);
        Strict.Value = (int)_settings.Strictness; ShowLevel();
        ShowFolders(); ShowIgnored();
        _timer.Tick += OnTick;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel); AddHandler(DragDrop.DragOverEvent, OnDragOver); AddHandler(DragDrop.DropEvent, OnDrop); Closing += OnClosing;
        ToolTip.SetTip(DeleteButton, $"Send the marked pictures to the {Trash.Name}");
        _ready = true; ShowStats();

        static void Fill(ComboBox box, int[] sizes, int current)
        {
            foreach (int s in sizes) box.Items.Add(new ComboBoxItem { Content = s == 0 ? "No limit" : $"{s} px", Tag = s });
            box.SelectedIndex = Math.Max(0, Array.IndexOf(sizes, current));
        }
    }

    void AddStat(string name)
    {
        int row = Stats.RowDefinitions.Count; Stats.RowDefinitions.Add(new(GridLength.Auto));
        var label = new TextBlock { Text = name, Classes = { "quiet" } };
        var value = new TextBlock { Text = "0", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(label, row); Grid.SetRow(value, row); Stats.Children.Add(label); Stats.Children.Add(value); _stats[name] = value;
    }

    /// <summary>Tests answer for the user here.</summary>
    internal Func<string, bool>? Answer { get; set; }
    async Task<bool> Ask(string text, string yes) => Answer != null ? Answer(text) : await MessageWindow.Show(this, text, yes, "Cancel") == 0;
    async Task Tell(string text) { if (Answer != null) Answer(text); else await MessageWindow.Show(this, text, "OK"); }

    // ---- Folders ----

    void ShowFolders()
    {
        int i = FolderList.SelectedIndex;
        IgnoreButton.IsVisible = _folders.Count > 0;
        NoFolders.IsVisible = _folders.Count == 0;
        FolderHint.IsVisible = _folders.Count > 1;
        (FolderUp.IsEnabled, FolderDown.IsEnabled, FolderRemove.IsEnabled) = (i > 0, i >= 0 && i < _folders.Count - 1, i >= 0);
    }
    void CheckFolders() { foreach (var f in _folders) _ = f.CheckAsync(); }
    void OnFolderSelected(object? s, SelectionChangedEventArgs e) => ShowFolders();
    void OnFolderKey(object? s, KeyEventArgs e) { if (e.Key == Key.Delete) { OnRemoveFolder(s, e); e.Handled = true; } }

    public async Task AddFolder(string path)
    {
        path = Path.GetFullPath(path);
        if (_folders.Any(f => string.Equals(Path.TrimEndingDirectorySeparator(f.Path), Path.TrimEndingDirectorySeparator(path), Paths.Comparison))) { StatusText.Text = "That folder is already in the list."; return; }
        if (Shell.IsGoogleDrive(path) && !await Ask($"{path} is on Google Drive.\n\nReading pictures there makes Google Drive download each one, which can use a lot of data and disk space.\n\nAdd it anyway?", "Add")) return;
        _settings.Ignored.RemoveAll(f => Paths.Comparer.Equals(Paths.Normal(f), Paths.Normal(path)));
        _folders.Add(new FolderVM(path)); ShowIgnored(); _ = _folders[^1].CheckAsync(); FolderList.SelectedIndex = _folders.Count - 1; FolderList.ScrollIntoView(_folders.Count - 1); SaveSettings();
    }

    async void OnAddFolderDialog(object? s, RoutedEventArgs e)
    {
        // Opens next to the last folder used, since folders to compare are often neighbours
        var near = ((FolderVM?)FolderList.SelectedItem ?? _folders.LastOrDefault())?.Path;
        foreach (var f in await Shell.PickFolders(this, "Add folders to scan", near == null ? null : Path.GetDirectoryName(near) ?? near, several: true)) await AddFolder(f);
    }
    void OnDragOver(object? s, DragEventArgs e) { e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; }
    async void OnDrop(object? s, DragEventArgs e) { foreach (var d in (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).Where(Directory.Exists).ToList()) await AddFolder(d!); }
    void OnRemoveFolder(object? s, RoutedEventArgs e) { if (FolderList.SelectedIndex is >= 0 and var i) { _folders.RemoveAt(i); ShowIgnored(); FolderList.SelectedIndex = Math.Min(i, _folders.Count - 1); SaveSettings(); } }

    void OnMoveFolder(object? s, RoutedEventArgs e)
    {
        int i = FolderList.SelectedIndex, to = i + int.Parse((string)((Button)s!).Tag!);
        if (i < 0 || to < 0 || to >= _folders.Count) return;
        _folders.Move(i, to); FolderList.SelectedIndex = to; SaveSettings();
    }

    /// <summary>Lists each ignored folder under the one it is in, and forgets those whose folder is no longer in the list.</summary>
    void ShowIgnored()
    {
        _settings.Ignored.RemoveAll(p => PriorityOf(p) < 0);
        foreach (var f in _folders) f.Ignored.Clear();
        foreach (var p in _settings.Ignored.Order(Paths.Comparer)) { var f = _folders[PriorityOf(p)]; f.Ignored.Add(new(p, Path.GetRelativePath(f.Path, p))); }
    }

    public void IgnoreFolder(string path)
    {
        path = Paths.Normal(path);
        if (_folders.Any(f => Paths.Comparer.Equals(Paths.Normal(f.Path), path))) { StatusText.Text = "That folder is in the list itself. Remove it from the list instead."; return; }
        if (PriorityOf(path) < 0) { StatusText.Text = $"{path} is not inside a folder in the list, so it isn't scanned anyway."; return; }
        if (!_settings.Ignored.Contains(path, Paths.Comparer)) _settings.Ignored.Add(path);
        ShowIgnored(); SaveSettings(); StatusText.Text = $"The next scan will leave out {path}.";
    }

    async void OnIgnoreFolderDialog(object? s, RoutedEventArgs e)
    {
        if (_folders.Count == 0) { StatusText.Text = "Add a folder first."; return; }
        foreach (var f in await Shell.PickFolders(this, "Ignore these subfolders", ((FolderVM?)FolderList.SelectedItem ?? _folders[0]).Path, several: true)) IgnoreFolder(f);
    }

    void OnUnignore(object? s, RoutedEventArgs e)
    {
        var path = ((IgnoredVM)((Control)s!).DataContext!).Path;
        _settings.Ignored.Remove(path); ShowIgnored(); SaveSettings(); StatusText.Text = $"The next scan will include {path}.";
    }

    // ---- Scanning ----

    void OnStart(object? s, RoutedEventArgs e) => _ = StartAsync();

    public async Task StartAsync()
    {
        if (_scanner is { Running.IsSet: false }) { SetPaused(false); return; }
        if (_folders.Count == 0) { StatusText.Text = "Add a folder first."; return; }
        if (_groups.Any(g => g.Pics.Any(p => p.Marked)) && !await Ask("Starting again clears your marks. Continue?", "Start again")) return;
        try { _cache ??= new Cache(_cachePath); }
        catch (Exception x) { StatusText.Text = $"The cache can't be used, so every picture will be read again. {x.Message}"; }
        _groups.Clear(); _pics.Clear(); ShowPreview(null);
        var session = _session = new Session { Turned = _settings.Turned };
        if (_cache != null) session.SetNotDuplicates(_cache.NotDuplicates());
        var scanner = _scanner = new Scanner(new([.. _folders.Select(f => f.Path)], _settings.Subfolders, _settings.MinSide, _settings.MaxSide, _settings.Turned, _settings.HiddenFolders, [.. _settings.Ignored]), _cache, session);
        _stop = new(); _clock.Restart(); _timer.Start(); SetBusy(true); StatusText.Text = "Scanning...";
        string end;
        try
        {
            await Task.Run(() => scanner.RunAsync(_stop.Token));
            end = $"Done in {_clock.Elapsed:h\\:mm\\:ss}.";
        }
        catch (OperationCanceledException) { end = "Stopped. These are the duplicates found so far."; await Task.Run(() => session.CompareNew()); }
        catch (Exception x) { end = $"The scan stopped early: {x.Message}"; }
        _clock.Stop(); _timer.Stop(); _scanner = null; SetBusy(false);
        await RefreshAsync(); ShowStats(scanner);
        if (scanner.FromCache > 0) end += $" {scanner.FromCache:N0} of {Text.Count(scanner.Done, "picture")} came from the last scan.";
        if (!scanner.Failures.IsEmpty) end += $" {Text.Count(scanner.Failures.Count, "file")} couldn't be read (View menu).";
        _failures = [.. scanner.Failures]; StatusText.Text = end;
        if (_groups.Count == 0) EmptyText.Text = "No duplicates found";
    }

    List<(string Path, string Error)> _failures = [];

    void SetBusy(bool busy) { StartButton.IsEnabled = !busy; PauseButton.IsEnabled = StopButton.IsEnabled = busy; EmptyText.Text = busy ? "Looking for duplicates..." : "Duplicates will appear here"; if (!busy) Progress.IsIndeterminate = false; }
    void SetPaused(bool paused)
    {
        if (_scanner == null) return;
        if (paused) { _scanner.Running.Reset(); _clock.Stop(); } else { _scanner.Running.Set(); _clock.Start(); }
        PauseButton.IsEnabled = !paused; StartButton.IsEnabled = paused; StatusText.Text = paused ? "Paused. Press Start to continue." : "Scanning...";
    }
    void OnPause(object? s, RoutedEventArgs e) => SetPaused(true);
    void OnStop(object? s, RoutedEventArgs e) => _stop?.Cancel();

    async void OnTick(object? s, EventArgs e)
    {
        ShowStats(_scanner);
        if (Environment.TickCount64 - _lastRefresh > 1500) await RefreshAsync();
    }

    void ShowStats(Scanner? sc = null)
    {
        if (sc != null)
        {
            _stats["Remaining files"].Text = $"{Math.Max(0, sc.Found - sc.Done):N0}"; _stats["Loaded pictures"].Text = $"{sc.Done:N0}"; _stats["Couldn't be read"].Text = $"{sc.Failures.Count:N0}";
            Progress.IsIndeterminate = sc.Listing && sc.Done == 0; Progress.Maximum = Math.Max(1, sc.Found); Progress.Value = sc.Done;
        }
        _stats["Duplicate groups"].Text = $"{_groups.Count:N0}"; _stats["Duplicate pictures"].Text = $"{_groups.Sum(g => g.Pics.Count - 1):N0}"; _stats["Time"].Text = $"{_clock.Elapsed:h\\:mm\\:ss}";
    }

    // ---- Groups ----

    bool _refreshing, _refreshAgain;

    /// <summary>Rebuilds the groups from matches already found, so moving the slider needs no new scan. Marks and scroll position stay.</summary>
    async Task RefreshAsync()
    {
        if (_session is not { } session) return;
        if (_refreshing) { _refreshAgain = true; return; }
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                var options = new GroupOptions(_settings.Strictness, _settings.BetweenFolders);
                var found = await Task.Run(() => session.Groups(options));
                if (session != _session) return;
                Show(found);
            } while (_refreshAgain);
        }
        finally { _refreshing = false; _lastRefresh = Environment.TickCount64; }
    }

    void Show(List<DuplicateGroup> found)
    {
        var shown = found.SelectMany(g => g.Members).ToHashSet();
        // A mark on a picture that is no longer in any group must not be acted on later
        foreach (var gone in _pics.Keys.Where(r => !shown.Contains(r)).ToList()) { _pics[gone].Marked = false; if (!_pics[gone].Protected) _pics.Remove(gone); }
        PicVM Vm(ImageRecord r) => _pics.TryGetValue(r, out var p) ? p : _pics[r] = new PicVM(r);
        var keys = found.Select(g => g.Key).ToHashSet();
        for (int k = _groups.Count - 1; k >= 0; k--) if (!keys.Contains(_groups[k].Group.Key)) _groups.RemoveAt(k);
        for (int k = 0; k < found.Count; k++)   // both lists are in order of key
        {
            if (k == _groups.Count || _groups[k].Group.Key != found[k].Key) _groups.Insert(k, new GroupVM());
            _groups[k].Update(found[k], Vm);
        }
        EmptyText.IsVisible = _groups.Count == 0;
        ShowStats(_scanner);
    }

    async void OnStrictness(object? s, RangeBaseValueChangedEventArgs e) { if (!_ready) return; _settings.Strictness = (Strictness)(int)Strict.Value; ShowLevel(); SaveSettings(); await RefreshAsync(); }
    void ShowLevel() => (StrictName.Text, StrictText.Text) = Levels[(int)_settings.Strictness];

    async void OnOption(object? s, RoutedEventArgs e)
    {
        if (!_ready) return;
        (_settings.Subfolders, _settings.Turned, _settings.BetweenFolders, _settings.HiddenFolders) = (Subfolders.IsChecked == true, Turned.IsChecked == true, Between.IsChecked == true, Hidden.IsChecked == true);
        (_settings.LowerResolution, _settings.Uncompressed, _settings.SmallerFile, _settings.OnlyTrueCopies) = (LowerRes.IsChecked == true, Uncompressed.IsChecked == true, SmallerFile.IsChecked == true, OnlyCopies.IsChecked == true);
        (_settings.MinSide, _settings.MaxSide) = ((int)((ComboBoxItem)MinSide.SelectedItem!).Tag!, (int)((ComboBoxItem)MaxSide.SelectedItem!).Tag!);
        SaveSettings();
        if (s == Between) await RefreshAsync();
        else if (_session != null && (s == Subfolders || s == Turned || s == Hidden || s == MinSide || s == MaxSide)) StatusText.Text = "This applies the next time you press Start.";
    }

    static PicVM Pic(object? sender) => (PicVM)((Control)sender!).DataContext!;
    GroupVM? GroupOf(PicVM p) => _groups.FirstOrDefault(g => g.Pics.Contains(p));

    void OnPicClick(object? s, PointerReleasedEventArgs e)
    {
        // Released somewhere else means the user changed their mind
        if (e.InitialPressMouseButton != MouseButton.Left || s is not Control c || !new Rect(c.Bounds.Size).Contains(e.GetPosition(c))) return;
        Click(Pic(s));
    }

    internal void Click(PicVM p)
    {
        if (p.Protected) { StatusText.Text = "This picture is protected. Right-click it to change that."; return; }
        p.Marked = !p.Marked; ShowMarked();
    }

    void ShowMarked() { var m = Marked(); StatusText.Text = m.Count == 0 ? "Nothing is marked." : $"{Text.Count(m.Count, "picture")} marked, {Text.Size(m.Sum(p => p.Record.FileSize))}."; }
    List<PicVM> Marked() => _groups.SelectMany(g => g.Pics).Where(p => p.Marked).ToList();

    void OnPicMenu(object? s, ContextRequestedEventArgs e) { e.Handled = true; PicMenu(Pic(s)).ShowAt((Control)s!, showAtPointer: true); }

    internal MenuFlyout PicMenu(PicVM p)
    {
        var menu = new MenuFlyout();
        void Add(string text, Action act, bool isChecked = false) { var i = new MenuItem { Header = text, ToggleType = isChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None, IsChecked = isChecked }; i.Click += (_, _) => act(); menu.Items.Add(i); }
        Add("Keep this picture (protect from marking)", () => { p.Protected = !p.Protected; if (p.Protected) p.Marked = false; }, p.Protected);
        Add("Mark all the others in this group", () => { if (GroupOf(p) is { } g) { p.Marked = false; foreach (var o in g.Pics) if (o != p && !o.Protected) o.Marked = true; ShowMarked(); } });
        menu.Items.Add(new Separator());
        Add("Open", () => _ = Shell.OpenFile(this, p.Record.Path));
        Add("Show in folder", () => _ = Shell.ShowInFolder(this, p.Record.Path));
        menu.Items.Add(new Separator());
        Add("These are not duplicates", () => _ = NotDuplicates(p));
        return menu;
    }

    internal async Task NotDuplicates(PicVM p)
    {
        if (_session == null || GroupOf(p) is not { } g) return;
        var hashes = g.Pics.Select(x => x.Record.ContentHash).ToList();
        var pairs = (from i in Enumerable.Range(0, hashes.Count) from j in Enumerable.Range(i + 1, hashes.Count - i - 1) let a = hashes[i] let b = hashes[j] select a < b ? (a, b) : (b, a)).Distinct().ToList();
        _session.SetNotDuplicates(pairs); _cache?.AddNotDuplicates(pairs); await RefreshAsync(); StatusText.Text = "Hidden, also in future scans. The Tools menu brings hidden groups back.";
    }
    void OnClearNotDuplicates(object? s, RoutedEventArgs e) { _cache ??= new Cache(_cachePath); _cache.ClearNotDuplicates(); StatusText.Text = "Hidden groups will show again the next time you press Start."; }

    // ---- Tools ----

    public void AutoMark()
    {
        if (_session == null) return;
        var level = _settings.OnlyTrueCopies && _settings.Strictness > Strictness.Basic ? Strictness.Basic : _settings.Strictness;
        var skip = _groups.Where(g => g.Pics.Any(p => p.Marked)).SelectMany(g => g.Pics).Select(p => p.Record).ToHashSet();
        var options = new AutoSelectOptions(_settings.LowerResolution, _settings.Uncompressed, _settings.SmallerFile);
        // The folder list may have been reordered since the scan
        foreach (var r in _pics.Keys) { int now = PriorityOf(r.Path); if (now >= 0) r.Root = now; }
        foreach (var g in _session.Groups(new(level, _settings.BetweenFolders)))
            if (!g.Members.Any(skip.Contains))
                foreach (var r in AutoSelect.Choose(g, options, r => _pics.TryGetValue(r, out var p) && p.Protected)) if (_pics.TryGetValue(r, out var p)) p.Marked = true;
        ShowMarked();
    }

    int PriorityOf(string path)
    {
        int best = -1, length = 0;
        for (int i = 0; i < _folders.Count; i++) { var f = Path.TrimEndingDirectorySeparator(_folders[i].Path); if (f.Length > length && Paths.IsInside(path, f)) (best, length) = (i, f.Length); }
        return best;
    }

    void OnAutoSelect(object? s, RoutedEventArgs e) => AutoMark();
    void OnUnselect(object? s, RoutedEventArgs e) { foreach (var p in Marked()) p.Marked = false; ShowMarked(); }
    void OnUnprotect(object? s, RoutedEventArgs e) { foreach (var p in _pics.Values) p.Protected = false; StatusText.Text = "No pictures are protected."; }
    async void OnProtectFolder(object? s, RoutedEventArgs e)
    {
        if (await Shell.PickFolders(this, "Never mark pictures in", (FolderList.SelectedItem as FolderVM)?.Path) is not [var f, ..]) return;
        int n = 0;
        foreach (var p in _groups.SelectMany(g => g.Pics)) if (Paths.IsInside(p.Record.Path, f)) { p.Protected = true; p.Marked = false; n++; }
        StatusText.Text = $"{Text.Count(n, "picture")} in {f} will be kept.";
    }

    /// <summary>Asks before acting, and says so if a picture would be left with no copy at all.</summary>
    /// <param name="advice">Shown when files that are still as they were scanned could not be handled.</param>
    async Task Act(string question, string yes, Func<List<ImageRecord>, Task<ActionResult>> action, string done, string? advice = null)
    {
        if (_scanner != null) { await Tell("Wait for the scan to finish, or press Stop first."); return; }
        var marked = Marked();
        if (marked.Count == 0) { StatusText.Text = "Nothing is marked. Click pictures to mark them, or use Auto-select."; return; }
        // The copy being kept is checked on disk, not just in the list
        int lost = _groups.Count(g => g.Pics.Any(p => p.Marked) && !g.Pics.Any(p => !p.Marked && FileActions.Changed(p.Record) == null));
        string text = string.Format(question, Text.Count(marked.Count, "picture"), Text.Size(marked.Sum(p => p.Record.FileSize)));
        if (lost > 0) text += $"\n\nWarning: in {Text.Count(lost, "group")} no unmarked copy is left on disk.";
        if (!await Ask(text, yes)) return;
        ShowPreview(null);
        ActionResult result; IsEnabled = false; StatusText.Text = "Working...";
        try { result = await action(marked.Select(p => p.Record).ToList()); } finally { IsEnabled = true; }
        _session!.Remove(result.Done); await RefreshAsync();
        StatusText.Text = $"{done} {Text.Count(result.Done.Count, "picture")}, {Text.Size(result.Done.Sum(r => r.FileSize))}.";
        if (result.Skipped.Count > 0)
            await Tell($"{Text.Count(result.Skipped.Count, "picture")} skipped:\n\n" + string.Join("\n", result.Skipped.Take(12).Select(x => $"{Path.GetFileName(x.Record.Path)}: {x.Reason}")) + (result.Skipped.Count > 12 ? "\n..." : "")
                + (advice != null && result.Skipped.Any(x => FileActions.Changed(x.Record) == null) ? "\n\n" + advice : ""));
    }

    async void OnDelete(object? s, RoutedEventArgs e) => await DeleteAsync();
    internal Task DeleteAsync()
    {
        // Windows' Recycle Bin wants to be called by the window it may ask a question in; elsewhere a copy to the trash can take a while
        var h = TryGetPlatformHandle()?.Handle ?? 0;
        return Act($"Send {{0}} ({{1}}) to the {Trash.Name}?", $"Move to {Trash.Name}", r => OperatingSystem.IsWindows() ? Task.FromResult(FileActions.Recycle(r, h)) : Task.Run(() => FileActions.Recycle(r)), "Deleted",
            $"They are still marked. For drives without a {Trash.Name}, the arrow next to Delete has \"Delete permanently\".");
    }

    async void OnDeletePermanently(object? s, RoutedEventArgs e) => await DeletePermanentlyAsync();
    internal Task DeletePermanentlyAsync() => Act($"Permanently delete {{0}} ({{1}})?\n\nThis skips the {Trash.Name} and can't be undone.", "Delete permanently", r =>
    {
        var kept = _groups.SelectMany(g => g.Pics).Where(p => !p.Marked).Select(p => p.Record).ToList();
        return Task.Run(() => FileActions.DeletePermanently(r, kept));
    }, "Permanently deleted");

    async void OnMove(object? s, RoutedEventArgs e)
    {
        if (Marked().Count == 0) { StatusText.Text = "Nothing is marked. Click pictures to mark them, or use Auto-select."; return; }
        if (await Shell.PickFolders(this, "Move marked pictures to", _settings.MoveFolder) is [var folder, ..]) await MoveAsync(folder);
    }

    internal Task MoveAsync(string folder)
    {
        _settings.MoveFolder = folder; SaveSettings();
        return Act($"Move {{0}} ({{1}}) to {folder.Replace("{", "{{").Replace("}", "}}")}?", "Move", r => Task.Run(() => FileActions.Move(r, folder)), "Moved");
    }

    // ---- Preview ----

    PicVM? _shown;
    int _previewRequest;
    bool _fullSize;
    Matrix _zoom = Matrix.Identity;
    Bitmap? _large;   // the picture in the preview, when it isn't just the thumbnail

    internal Matrix Zoom { get => _zoom; set { _zoom = value; Zoomed.RenderTransform = new MatrixTransform(value); } }

    void OnPicEnter(object? s, PointerEventArgs e) => ShowPreview(Pic(s));

    void SetLarge(Bitmap? b) { var old = _large; _large = b; if (b != null) Preview.Source = b; old?.Dispose(); }

    public async void ShowPreview(PicVM? p)
    {
        int request = ++_previewRequest;
        // Zoom and position stay while moving between copies of the same picture, to compare details
        if (p == null || _shown == null || GroupOf(p) != GroupOf(_shown)) Zoom = Matrix.Identity;
        _shown = p; DiffImage.Source = null; _fullSize = false;
        PreviewHint.IsVisible = p == null;
        Preview.Source = p?.Thumb; SetLarge(null);
        if (p == null) { PathText.Text = ""; return; }
        FitPreview(p); PathText.Text = $"{p.Size}   {p.Detail}   {new DateTime(p.Record.ModifiedTicks, DateTimeKind.Utc).ToLocalTime():g}\n{p.Record.Path}";
        await Task.Delay(40); if (request != _previewRequest) return;   // don't load everything the pointer passes over
        bool full = Zoom.M11 > 1.01;
        int side = full ? 0 : Math.Max(100, (int)(Math.Max(PreviewBox.Bounds.Width, PreviewBox.Bounds.Height) * RenderScaling));
        try
        {
            var b = await Task.Run(() => Pictures.Load(p.Record.Path, side)); if (request != _previewRequest) { b.Dispose(); return; }
            SetLarge(b); _fullSize = full;
            if (DiffButton.IsChecked == true && Reference(p) is { } r)
            {
                var d = await Task.Run(() => Differences.Tint(r.Record.Path, p.Record.Path)); if (request != _previewRequest) return;
                DiffImage.Source = d; PathText.Text = PathText.Text!.Replace("\n", $"   compared with {Path.GetFileName(r.Record.Path)} ({r.Size})\n");
            }
        }
        catch (Exception x) when (x is not OutOfMemoryException) { if (request == _previewRequest) StatusText.Text = $"This picture can't be shown: {x.Message}"; }
    }

    PicVM? Reference(PicVM p) => GroupOf(p)?.Pics.Where(o => o != p).OrderBy(o => o.Marked).ThenByDescending(o => o.Record.Pixels).FirstOrDefault();

    void FitPreview(PicVM p)
    {
        double w = PreviewBox.Bounds.Width, h = PreviewBox.Bounds.Height, k = Math.Min(w / p.Record.Width, h / p.Record.Height);
        (Zoomed.Width, Zoomed.Height) = (Math.Max(1, p.Record.Width * k), Math.Max(1, p.Record.Height * k));
    }
    void OnPreviewResized(object? s, SizeChangedEventArgs e) { if (_shown != null) FitPreview(_shown); }

    async void OnWheel(object? s, PointerWheelEventArgs e)
    {
        if (_shown is not { } p) return;
        e.Handled = true;
        double k = Math.Pow(1.25, e.Delta.Y), scale = Zoom.M11 * k; var at = e.GetPosition(Zoomed);
        if (scale <= 1.001) Zoom = Matrix.Identity; else if (scale > 60) return; else Zoom = Matrix.CreateTranslation(-at.X, -at.Y) * Matrix.CreateScale(k, k) * Matrix.CreateTranslation(at.X, at.Y) * Zoom;
        if (scale > 1.01 && !_fullSize)
        {
            _fullSize = true; int request = _previewRequest;
            try { var b = await Task.Run(() => Pictures.Load(p.Record.Path, 0)); if (request == _previewRequest) SetLarge(b); else b.Dispose(); } catch (Exception x) when (x is not OutOfMemoryException) { StatusText.Text = x.Message; }
        }
    }

    Point? _pan;
    void OnPanStart(object? s, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(PreviewBox).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2 && _shown != null) { _ = Shell.ShowInFolder(this, _shown.Record.Path); return; }
        _pan = e.GetPosition(PreviewBox); e.Pointer.Capture(PreviewBox);
    }
    void OnPan(object? s, PointerEventArgs e) { if (_pan is not { } from || Zoom.IsIdentity) return; var to = e.GetPosition(PreviewBox); Zoom = Zoom * Matrix.CreateTranslation(to - from); _pan = to; }
    void OnPanEnd(object? s, PointerReleasedEventArgs e) { _pan = null; e.Pointer.Capture(null); }
    void OnResetZoom(object? s, RoutedEventArgs e) => Zoom = Matrix.Identity;

    void OnToggleDifferences(object? s, RoutedEventArgs e) => SetDifferences(s == DiffMenu ? DiffMenu.IsChecked : DiffButton.IsChecked == true);
    public void SetDifferences(bool on) { DiffMenu.IsChecked = on; DiffButton.IsChecked = on; ShowPreview(_shown); }

    void OnKey(object? s, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
        if (e.Key == Key.D) { SetDifferences(DiffButton.IsChecked != true); e.Handled = true; }
        else if (e.Key is Key.D0 or Key.NumPad0) { Zoom = Matrix.Identity; e.Handled = true; }
    }

    // ---- Window ----

    async void OnShowFailures(object? s, RoutedEventArgs e)
    {
        if (_failures.Count == 0) { await Tell("Every picture in the last scan could be read."); return; }
        _ = AboutWindow.ShowText(this, $"{Text.Count(_failures.Count, "file")} that couldn't be read", string.Join("\n", _failures.Select(f => $"{f.Path}\n      {f.Error}")));
    }

    void OnAbout(object? s, RoutedEventArgs e) => _ = new AboutWindow().ShowDialog(this);
    void OnGitHub(object? s, RoutedEventArgs e) => _ = Shell.OpenLink(this, "https://github.com/Chrysana/VisiTwin");
    void OnExit(object? s, RoutedEventArgs e) => Close();
    internal bool SaveOnExit { get; set; } = true;
    internal string SettingsPath { get; set; } = Settings.DefaultPath;
    void SaveSettings()
    {
        if (!SaveOnExit) return;
        _settings.Folders = [.. _folders.Select(f => f.Path)];
        if (WindowState == WindowState.Normal && ClientSize.Width > 0) (_settings.Width, _settings.Height) = (ClientSize.Width, ClientSize.Height);
        _settings.Save(SettingsPath);
    }
    bool _closing;
    async void OnClosing(object? s, WindowClosingEventArgs e)
    {
        // The question can only be asked after refusing to close; when the computer is shutting down there is no time for it
        if (!_closing && SaveOnExit && Marked().Count is > 0 and var n && e.CloseReason != WindowCloseReason.OSShutdown)
        {
            e.Cancel = true;
            if (await Ask($"{Text.Count(n, "picture")} marked but not moved or deleted. Close anyway?", "Close")) { _closing = true; Close(); }
            return;
        }
        _stop?.Cancel(); SaveSettings();
    }

    // ---- For the tests ----

    internal IReadOnlyList<GroupVM> Groups => _groups;
    internal string Status => StatusText.Text ?? "";
    internal async Task ReplaceFolders(params string[] folders) { _folders.Clear(); foreach (var f in folders) await AddFolder(f); }
}

public static class Differences
{
    /// <summary>A red tint where the second picture differs from the first; the first is stretched to fit.</summary>
    public static Bitmap Tint(string reference, string picture)
    {
        const int Side = 640, Cell = 4;
        using var b = Decoder.Load(picture, Side); int w = b.Width, h = b.Height;
        using var loaded = Decoder.Load(reference, Side); using var a = loaded.Resize(b.Info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var tint = new SKBitmap(b.Info);
        ReadOnlySpan<byte> pa = a.GetPixelSpan(), pb = b.GetPixelSpan(); var to = tint.GetPixelSpan(); to.Clear();
        for (int y = 0; y < h; y += Cell)
            for (int x = 0; x < w; x += Cell)
            {
                // Averages over a small cell, like the matcher, so that compression noise doesn't show
                int ye = Math.Min(h, y + Cell), xe = Math.Min(w, x + Cell), worst = 0;
                for (int c = 0; c < 3; c++) { int sum = 0; for (int yy = y; yy < ye; yy++) for (int xx = x; xx < xe; xx++) { int o = (yy * w + xx) * 4 + c; sum += pa[o] - pb[o]; } worst = Math.Max(worst, Math.Abs(sum) / ((ye - y) * (xe - x))); }
                byte alpha = (byte)Math.Clamp((worst - 14) * 7, 0, 190);
                for (int yy = y; yy < ye; yy++) for (int xx = x; xx < xe; xx++) { int o = (yy * w + xx) * 4; to[o + 2] = alpha; to[o + 3] = alpha; }
            }
        return Pictures.ToBitmap(tint);
    }
}
