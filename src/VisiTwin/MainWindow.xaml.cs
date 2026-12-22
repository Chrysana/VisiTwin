using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VisiTwin.Core;

namespace VisiTwin;

public partial class MainWindow : Window
{
    readonly Settings _settings = Settings.Load();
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

    static readonly (string Name, string Text)[] Levels =
    [
        ("Identical", "Only files that are exactly the same, byte for byte."),
        ("Strict", "The same picture at another size or in another format, with almost no visible difference."),
        ("Basic", "The same picture resized, recompressed or slightly adjusted. Edited versions are left out."),
        ("Relaxed", "Also pictures with a small edit, such as added text or a changed detail. Check before deleting."),
        ("Loose", "Also variants, slight crops and pictures that merely look alike. Expect some wrong matches."),
    ];

    public MainWindow()
    {
        InitializeComponent();
        Width = _settings.Width; Height = _settings.Height;
        _folders = [.. _settings.Folders.Select(f => new FolderVM(f))];
        _folders.CollectionChanged += (_, _) => ShowFolders(); Activated += (_, _) => CheckFolders();
        FolderList.ItemsSource = _folders; GroupList.ItemsSource = _groups;
        foreach (var name in new[] { "Remaining files", "Loaded pictures", "Duplicate pictures", "Duplicate groups", "Couldn't be read", "Time" }) AddStat(name);
        (Subfolders.IsChecked, Turned.IsChecked, Between.IsChecked, Hidden.IsChecked) = (_settings.Subfolders, _settings.Turned, _settings.BetweenFolders, _settings.HiddenFolders);
        (LowerRes.IsChecked, Uncompressed.IsChecked, SmallerFile.IsChecked, OnlyCopies.IsChecked) = (_settings.LowerResolution, _settings.Uncompressed, _settings.SmallerFile, _settings.OnlyTrueCopies);
        Fill(MinSide, [0, 50, 100, 200, 300, 500], _settings.MinSide); Fill(MaxSide, [0, 500, 1000, 2000, 4000, 8000], _settings.MaxSide);
        Strict.Value = (int)_settings.Strictness; ShowLevel();
        ShowFolders();
        _timer.Tick += OnTick;
        PreviewKeyDown += OnKey;
        _ready = true; ShowStats();

        static void Fill(ComboBox box, int[] sizes, int current)
        {
            foreach (int s in sizes) box.Items.Add(new ComboBoxItem { Content = s == 0 ? "No limit" : $"{s} px", Tag = s });
            box.SelectedIndex = Math.Max(0, Array.IndexOf(sizes, current));
        }
    }

    void AddStat(string name)
    {
        int row = Stats.RowDefinitions.Count; Stats.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var label = new TextBlock { Text = name, Style = (Style)Resources["Quiet"] };
        var value = new TextBlock { Text = "0", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(label, row); Grid.SetRow(value, row); Stats.Children.Add(label); Stats.Children.Add(value); _stats[name] = value;
    }

    bool Ask(string text, MessageBoxImage icon = MessageBoxImage.Question) => MessageBox.Show(this, text, "VisiTwin", MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Tell(string text) => MessageBox.Show(this, text, "VisiTwin", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---- Folders ----

    void ShowFolders()
    {
        int i = FolderList.SelectedIndex;
        NoFolders.Visibility = _folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderHint.Visibility = _folders.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        (FolderUp.IsEnabled, FolderDown.IsEnabled, FolderRemove.IsEnabled) = (i > 0, i >= 0 && i < _folders.Count - 1, i >= 0);
    }
    void CheckFolders() { foreach (var f in _folders) _ = f.CheckAsync(); }
    void OnFolderSelected(object s, SelectionChangedEventArgs e) => ShowFolders();
    void OnFolderKey(object s, KeyEventArgs e) { if (e.Key == Key.Delete) { OnRemoveFolder(s, e); e.Handled = true; } }

    public void AddFolder(string path)
    {
        path = Path.GetFullPath(path);
        if (_folders.Any(f => string.Equals(Path.TrimEndingDirectorySeparator(f.Path), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))) { StatusText.Text = "That folder is already in the list."; return; }
        if (IsGoogleDrive(path) && !Ask($"{path} is on Google Drive.\n\nReading pictures there makes Google Drive download each one, which can use a lot of data and disk space.\n\nAdd it anyway?", MessageBoxImage.Warning)) return;
        _folders.Add(new FolderVM(path)); FolderList.SelectedIndex = _folders.Count - 1; FolderList.ScrollIntoView(FolderList.SelectedItem); SaveSettings();
    }

    /// <summary>Google Drive shows cloud files as ordinary local ones, so the drive's name is the only sign.</summary>
    static bool IsGoogleDrive(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path)!).VolumeLabel.Contains("Google Drive", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    void OnAddFolderDialog(object s, RoutedEventArgs e)
    {
        // Opens next to the last folder used, since folders to compare are often neighbours
        var near = ((FolderVM?)FolderList.SelectedItem ?? _folders.LastOrDefault())?.Path;
        var d = new OpenFolderDialog { Title = "Add folders to scan", Multiselect = true, InitialDirectory = near == null ? "" : Path.GetDirectoryName(near) ?? near };
        if (d.ShowDialog(this) == true) foreach (var f in d.FolderNames) AddFolder(f);
    }
    void OnDragOver(object s, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; }
    void OnDrop(object s, DragEventArgs e) { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) foreach (var d in f.Where(Directory.Exists)) AddFolder(d); }
    void OnRemoveFolder(object s, RoutedEventArgs e) { if (FolderList.SelectedIndex is >= 0 and var i) { _folders.RemoveAt(i); FolderList.SelectedIndex = Math.Min(i, _folders.Count - 1); SaveSettings(); } }

    void OnMoveFolder(object s, RoutedEventArgs e)
    {
        int i = FolderList.SelectedIndex, to = i + int.Parse((string)((Button)s).Tag);
        if (i < 0 || to < 0 || to >= _folders.Count) return;
        _folders.Move(i, to); FolderList.SelectedIndex = to; SaveSettings();
    }

    // ---- Scanning ----

    void OnStart(object s, RoutedEventArgs e) => _ = StartAsync();

    public async Task StartAsync(string? cachePath = null)
    {
        if (_scanner is { Running.IsSet: false }) { SetPaused(false); return; }
        if (_folders.Count == 0) { StatusText.Text = "Add a folder first."; return; }
        if (_groups.Any(g => g.Pics.Any(p => p.Marked)) && !Ask("Starting again clears your marks. Continue?")) return;
        try { _cache ??= new Cache(cachePath ?? Cache.DefaultPath); }
        catch (Exception x) { StatusText.Text = $"The cache can't be used, so every picture will be read again. {x.Message}"; }
        _groups.Clear(); _pics.Clear(); ShowPreview(null);
        var session = _session = new Session { Turned = _settings.Turned };
        if (_cache != null) session.SetNotDuplicates(_cache.NotDuplicates());
        var scanner = _scanner = new Scanner(new([.. _folders.Select(f => f.Path)], _settings.Subfolders, _settings.MinSide, _settings.MaxSide, _settings.Turned, _settings.HiddenFolders), _cache, session);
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
    void OnPause(object s, RoutedEventArgs e) => SetPaused(true);
    void OnStop(object s, RoutedEventArgs e) => _stop?.Cancel();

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
        EmptyText.Visibility = _groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowStats(_scanner);
    }

    async void OnStrictness(object s, RoutedPropertyChangedEventArgs<double> e) { if (!_ready) return; _settings.Strictness = (Strictness)(int)Strict.Value; ShowLevel(); SaveSettings(); await RefreshAsync(); }
    void ShowLevel() => (StrictName.Text, StrictText.Text) = Levels[(int)_settings.Strictness];

    async void OnOption(object s, RoutedEventArgs e)
    {
        if (!_ready) return;
        (_settings.Subfolders, _settings.Turned, _settings.BetweenFolders, _settings.HiddenFolders) = (Subfolders.IsChecked == true, Turned.IsChecked == true, Between.IsChecked == true, Hidden.IsChecked == true);
        (_settings.LowerResolution, _settings.Uncompressed, _settings.SmallerFile, _settings.OnlyTrueCopies) = (LowerRes.IsChecked == true, Uncompressed.IsChecked == true, SmallerFile.IsChecked == true, OnlyCopies.IsChecked == true);
        (_settings.MinSide, _settings.MaxSide) = ((int)((ComboBoxItem)MinSide.SelectedItem).Tag, (int)((ComboBoxItem)MaxSide.SelectedItem).Tag);
        SaveSettings();
        if (s == Between) await RefreshAsync();
        else if (_session != null && (s == Subfolders || s == Turned || s == Hidden || s == MinSide || s == MaxSide)) StatusText.Text = "This applies the next time you press Start.";
    }

    static PicVM Pic(object sender) => (PicVM)((FrameworkElement)sender).DataContext;
    GroupVM? GroupOf(PicVM p) => _groups.FirstOrDefault(g => g.Pics.Contains(p));

    void OnPicClick(object s, MouseButtonEventArgs e)
    {
        var p = Pic(s);
        if (p.Protected) { StatusText.Text = "This picture is protected. Right-click it to change that."; return; }
        p.Marked = !p.Marked; ShowMarked();
    }

    void ShowMarked() { var m = Marked(); StatusText.Text = m.Count == 0 ? "Nothing is marked." : $"{Text.Count(m.Count, "picture")} marked, {Text.Size(m.Sum(p => p.Record.FileSize))}."; }
    List<PicVM> Marked() => _groups.SelectMany(g => g.Pics).Where(p => p.Marked).ToList();

    void OnProtect(object s, RoutedEventArgs e) { var p = Pic(s); p.Protected = !p.Protected; if (p.Protected) p.Marked = false; }
    void OnMarkOthers(object s, RoutedEventArgs e) { var p = Pic(s); if (GroupOf(p) is { } g) { p.Marked = false; foreach (var o in g.Pics) if (o != p && !o.Protected) o.Marked = true; ShowMarked(); } }
    void OnOpen(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Pic(s).Record.Path) { UseShellExecute = true });
    void OnShowInFolder(object s, RoutedEventArgs e) => Process.Start("explorer.exe", $"/select,\"{Pic(s).Record.Path}\"");

    async void OnNotDuplicates(object s, RoutedEventArgs e)
    {
        if (_session == null || GroupOf(Pic(s)) is not { } g) return;
        var hashes = g.Pics.Select(p => p.Record.ContentHash).ToList();
        var pairs = (from i in Enumerable.Range(0, hashes.Count) from j in Enumerable.Range(i + 1, hashes.Count - i - 1) let a = hashes[i] let b = hashes[j] select a < b ? (a, b) : (b, a)).Distinct().ToList();
        _session.SetNotDuplicates(pairs); _cache?.AddNotDuplicates(pairs); await RefreshAsync(); StatusText.Text = "Hidden, also in future scans. The Tools menu brings hidden groups back.";
    }
    void OnClearNotDuplicates(object s, RoutedEventArgs e) { _cache ??= new Cache(Cache.DefaultPath); _cache.ClearNotDuplicates(); StatusText.Text = "Hidden groups will show again the next time you press Start."; }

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
        for (int i = 0; i < _folders.Count; i++) { var f = Path.TrimEndingDirectorySeparator(_folders[i].Path) + Path.DirectorySeparatorChar; if (f.Length > length && path.StartsWith(f, StringComparison.OrdinalIgnoreCase)) (best, length) = (i, f.Length); }
        return best;
    }

    void OnAutoSelect(object s, RoutedEventArgs e) => AutoMark();
    void OnUnselect(object s, RoutedEventArgs e) { foreach (var p in Marked()) p.Marked = false; ShowMarked(); }
    void OnUnprotect(object s, RoutedEventArgs e) { foreach (var p in _pics.Values) p.Protected = false; StatusText.Text = "No pictures are protected."; }
    void OnProtectFolder(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Never mark pictures in", InitialDirectory = (FolderList.SelectedItem as FolderVM)?.Path ?? "" };
        if (d.ShowDialog(this) != true) return;
        string f = d.FolderName;
        string prefix = Path.TrimEndingDirectorySeparator(f) + Path.DirectorySeparatorChar; int n = 0;
        foreach (var p in _groups.SelectMany(g => g.Pics)) if (p.Record.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { p.Protected = true; p.Marked = false; n++; }
        StatusText.Text = $"{Text.Count(n, "picture")} in {f} will be kept.";
    }

    /// <summary>Asks before acting, and says so if a picture would be left with no copy at all.</summary>
    async Task Act(string question, Func<List<ImageRecord>, ActionResult> action, string done)
    {
        if (_scanner != null) { Tell("Wait for the scan to finish, or press Stop first."); return; }
        var marked = Marked();
        if (marked.Count == 0) { StatusText.Text = "Nothing is marked. Click pictures to mark them, or use Auto-select."; return; }
        // The copy being kept is checked on disk, not just in the list
        int lost = _groups.Count(g => g.Pics.Any(p => p.Marked) && !g.Pics.Any(p => !p.Marked && FileActions.Changed(p.Record) == null));
        string text = string.Format(question, Text.Count(marked.Count, "picture"), Text.Size(marked.Sum(p => p.Record.FileSize)));
        if (lost > 0) text += $"\n\nWarning: in {Text.Count(lost, "group")} no unmarked copy is left on disk.";
        if (!Ask(text, lost > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question)) return;
        ShowPreview(null);
        var result = action(marked.Select(p => p.Record).ToList());
        _session!.Remove(result.Done); await RefreshAsync();
        StatusText.Text = $"{done} {Text.Count(result.Done.Count, "picture")}, {Text.Size(result.Done.Sum(r => r.FileSize))}.";
        if (result.Skipped.Count > 0)
            Tell($"{Text.Count(result.Skipped.Count, "picture")} skipped:\n\n" + string.Join("\n", result.Skipped.Take(12).Select(x => $"{Path.GetFileName(x.Record.Path)}: {x.Reason}")) + (result.Skipped.Count > 12 ? "\n..." : ""));
    }

    async void OnDelete(object s, RoutedEventArgs e) { var h = new WindowInteropHelper(this).Handle; await Act("Send {0} ({1}) to the Recycle Bin?", r => FileActions.Recycle(r, h), "Deleted"); }

    async void OnMove(object s, RoutedEventArgs e)
    {
        if (Marked().Count == 0) { StatusText.Text = "Nothing is marked. Click pictures to mark them, or use Auto-select."; return; }
        var d = new OpenFolderDialog { Title = "Move marked pictures to", InitialDirectory = _settings.MoveFolder };
        if (d.ShowDialog(this) != true) return;
        _settings.MoveFolder = d.FolderName; SaveSettings();
        await Act($"Move {{0}} ({{1}}) to {d.FolderName.Replace("{", "{{").Replace("}", "}}")}?", r => FileActions.Move(r, d.FolderName), "Moved");
    }

    // ---- Preview ----

    PicVM? _shown;
    int _previewRequest;
    bool _fullSize;

    void OnPicEnter(object s, MouseEventArgs e) => ShowPreview(Pic(s));

    public async void ShowPreview(PicVM? p)
    {
        int request = ++_previewRequest;
        // Zoom and position stay while moving between copies of the same picture, to compare details
        if (p == null || _shown == null || GroupOf(p) != GroupOf(_shown)) ZoomMatrix.Matrix = Matrix.Identity;
        _shown = p; DiffImage.Source = null; _fullSize = false;
        PreviewHint.Visibility = p == null ? Visibility.Visible : Visibility.Collapsed;
        if (p == null) { Preview.Source = null; PathText.Text = ""; return; }
        Preview.Source = p.Thumb; FitPreview(p); PathText.Text = $"{p.Size}   {p.Detail}   {new DateTime(p.Record.ModifiedTicks, DateTimeKind.Utc).ToLocalTime():g}\n{p.Record.Path}";
        await Task.Delay(40); if (request != _previewRequest) return;   // don't load everything the pointer passes over
        bool full = ZoomMatrix.Matrix.M11 > 1.01; double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int side = full ? 0 : (int)(Math.Max(PreviewBox.ActualWidth, PreviewBox.ActualHeight) * dpi);
        try
        {
            var b = await Task.Run(() => Decoder.Load(p.Record.Path, side)); if (request != _previewRequest) return;
            Preview.Source = b; _fullSize = full;
            if (DiffButton.IsChecked == true && Reference(p) is { } r)
            {
                var d = await Task.Run(() => Differences.Tint(r.Record.Path, p.Record.Path)); if (request != _previewRequest) return;
                DiffImage.Source = d; PathText.Text = PathText.Text.Replace("\n", $"   compared with {Path.GetFileName(r.Record.Path)} ({r.Size})\n");
            }
        }
        catch (Exception x) when (x is not OutOfMemoryException) { if (request == _previewRequest) StatusText.Text = $"This picture can't be shown: {x.Message}"; }
    }

    PicVM? Reference(PicVM p) => GroupOf(p)?.Pics.Where(o => o != p).OrderBy(o => o.Marked).ThenByDescending(o => o.Record.Pixels).FirstOrDefault();

    void FitPreview(PicVM p)
    {
        double w = PreviewBox.ActualWidth, h = PreviewBox.ActualHeight, k = Math.Min(w / p.Record.Width, h / p.Record.Height);
        (Zoomed.Width, Zoomed.Height) = (Math.Max(1, p.Record.Width * k), Math.Max(1, p.Record.Height * k));
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); if (_shown != null) Dispatcher.BeginInvoke(() => { if (_shown != null) FitPreview(_shown); }); }

    async void OnWheel(object s, MouseWheelEventArgs e)
    {
        if (_shown is not { } p) return;
        var m = ZoomMatrix.Matrix; double k = Math.Pow(1.25, e.Delta / 120.0), scale = m.M11 * k; var at = e.GetPosition(Zoomed);
        if (scale <= 1.001) m = Matrix.Identity; else if (scale > 60) return; else m.ScaleAtPrepend(k, k, at.X, at.Y);
        ZoomMatrix.Matrix = m;
        if (scale > 1.01 && !_fullSize)
        {
            _fullSize = true; int request = _previewRequest;
            try { var b = await Task.Run(() => Decoder.Load(p.Record.Path, 0)); if (request == _previewRequest) Preview.Source = b; } catch (Exception x) when (x is not OutOfMemoryException) { StatusText.Text = x.Message; }
        }
    }

    Point? _pan;
    void OnPanStart(object s, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _shown != null) { Process.Start("explorer.exe", $"/select,\"{_shown.Record.Path}\""); return; }
        _pan = e.GetPosition(PreviewBox); PreviewBox.CaptureMouse();
    }
    void OnPan(object s, MouseEventArgs e) { if (_pan is not { } from || ZoomMatrix.Matrix.IsIdentity) return; var to = e.GetPosition(PreviewBox); var m = ZoomMatrix.Matrix; m.Translate(to.X - from.X, to.Y - from.Y); ZoomMatrix.Matrix = m; _pan = to; }
    void OnPanEnd(object s, MouseButtonEventArgs e) { _pan = null; PreviewBox.ReleaseMouseCapture(); }
    void OnResetZoom(object s, RoutedEventArgs e) => ZoomMatrix.Matrix = Matrix.Identity;

    void OnToggleDifferences(object s, RoutedEventArgs e) => SetDifferences(s == DiffMenu ? DiffMenu.IsChecked : DiffButton.IsChecked == true);
    public void SetDifferences(bool on) { DiffMenu.IsChecked = on; DiffButton.IsChecked = on; ShowPreview(_shown); }

    void OnKey(object s, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is TextBox { IsReadOnly: false }) return;
        if (e.Key == Key.D) { SetDifferences(DiffButton.IsChecked != true); e.Handled = true; }
        else if (e.Key is Key.D0 or Key.NumPad0) { ZoomMatrix.Matrix = Matrix.Identity; e.Handled = true; }
    }

    // ---- Window ----

    void OnShowFailures(object s, RoutedEventArgs e)
    {
        if (_failures.Count == 0) { Tell("Every picture in the last scan could be read."); return; }
        AboutWindow.ShowText(this, $"{Text.Count(_failures.Count, "file")} that couldn't be read", string.Join("\n", _failures.Select(f => $"{f.Path}\n      {f.Error}")));
    }

    void OnAbout(object s, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();
    void OnGitHub(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("https://github.com/Chrysana/VisiTwin") { UseShellExecute = true });
    void OnExit(object s, RoutedEventArgs e) => Close();
    internal bool SaveOnExit { get; set; } = true;
    void SaveSettings()
    {
        if (!SaveOnExit) return;
        _settings.Folders = [.. _folders.Select(f => f.Path)];
        if (WindowState == WindowState.Normal && ActualWidth > 0) (_settings.Width, _settings.Height) = (ActualWidth, ActualHeight);
        _settings.Save();
    }
    void OnClosing(object? s, System.ComponentModel.CancelEventArgs e)
    {
        if (Marked().Count > 0 && SaveOnExit && !Ask($"{Text.Count(Marked().Count, "picture")} marked but not moved or deleted. Close anyway?")) { e.Cancel = true; return; }
        _stop?.Cancel(); SaveSettings();
    }
}

public static class Differences
{
    /// <summary>A red tint where the second picture differs from the first; the first is stretched to fit.</summary>
    public static BitmapSource Tint(string reference, string picture)
    {
        const int Side = 640, Cell = 4;
        BitmapSource b = Decoder.Load(picture, Side), a = Decoder.Load(reference, Side);
        int w = b.PixelWidth, h = b.PixelHeight; byte[] pb = Pixels(b, w, h), pa = Pixels(a, w, h), tint = new byte[w * h * 4];
        for (int y = 0; y < h; y += Cell)
            for (int x = 0; x < w; x += Cell)
            {
                // Averages over a small cell, like the matcher, so that compression noise doesn't show
                int ye = Math.Min(h, y + Cell), xe = Math.Min(w, x + Cell), worst = 0;
                for (int c = 0; c < 3; c++) { int sum = 0; for (int yy = y; yy < ye; yy++) for (int xx = x; xx < xe; xx++) { int o = (yy * w + xx) * 4 + c; sum += pa[o] - pb[o]; } worst = Math.Max(worst, Math.Abs(sum) / ((ye - y) * (xe - x))); }
                byte alpha = (byte)Math.Clamp((worst - 14) * 7, 0, 190);
                for (int yy = y; yy < ye; yy++) for (int xx = x; xx < xe; xx++) { int o = (yy * w + xx) * 4; tint[o + 2] = alpha; tint[o + 3] = alpha; }
            }
        var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, tint, w * 4); r.Freeze(); return r;

        static byte[] Pixels(BitmapSource s, int w, int h)
        {
            if (s.PixelWidth != w || s.PixelHeight != h) s = new TransformedBitmap(s, new ScaleTransform((double)w / s.PixelWidth, (double)h / s.PixelHeight));
            var d = new byte[w * h * 4]; int cw = Math.Min(w, s.PixelWidth), ch = Math.Min(h, s.PixelHeight); s.CopyPixels(new Int32Rect(0, 0, cw, ch), d, w * 4, 0); return d;
        }
    }
}
