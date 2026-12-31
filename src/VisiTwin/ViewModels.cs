using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using VisiTwin.Core;

namespace VisiTwin;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new(n)); }
}

public static class Text
{
    public static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, b >> 10)} KB";
    public static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";
}

public static class Pictures
{
    public static Bitmap ToBitmap(SKBitmap b) { using (b) return new(PixelFormats.Bgra8888, AlphaFormat.Premul, b.GetPixels(), new(b.Width, b.Height), new(96, 96), b.RowBytes); }
    public static Bitmap Load(string path, int maxSide) => ToBitmap(Decoder.Load(path, maxSide));
}

/// <summary>A subfolder that is left out, shown under the folder it is in.</summary>
public sealed record IgnoredVM(string Path, string Name);

public sealed class FolderVM(string path) : Notifier
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } n ? n : Path;
    /// <summary>The folder it is in. The invisible break points let long paths wrap after a slash.</summary>
    public string Location => (System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(Path)) ?? "Whole drive").Replace("\\", "\\\u200B").Replace("/", "/\u200B");
    public ObservableCollection<IgnoredVM> Ignored { get; } = [];
    bool _missing;
    public bool Missing { get => _missing; private set { if (_missing == value) return; _missing = value; Raise(nameof(Missing)); } }
    /// <summary>In the background, because a sleeping or network drive can take seconds to answer.</summary>
    public async Task CheckAsync() => Missing = !await Task.Run(() => Directory.Exists(Path));
}

public sealed class PicVM(ImageRecord record) : Notifier
{
    public ImageRecord Record { get; } = record;
    bool _marked, _protected;
    public bool Marked { get => _marked; set { if (_marked == value) return; _marked = value; Raise(nameof(Marked), nameof(Badge)); } }
    public bool Protected { get => _protected; set { if (_protected == value) return; _protected = value; Raise(nameof(Protected), nameof(Badge)); } }
    public string Badge => Marked ? "MARKED" : Protected ? "KEEP" : "";
    public string Size => $"{Record.Width}×{Record.Height}";
    public string Detail => $"{Record.Format} · {Text.Size(Record.FileSize)}";
    public string Name => $"{Path.GetFileName(Record.Path)}, {Size}, {Detail}";

    // Thumbnails load when a row first scrolls into view, newest request first; only the most recent ones stay in memory
    const int KeepInMemory = 1500;
    static readonly ConcurrentStack<PicVM> Waiting = new();
    static readonly SemaphoreSlim Slots = new(6);
    static readonly Queue<PicVM> Loaded = new();
    Bitmap? _thumb; bool _requested;
    public bool Broken { get; private set; }
    public Bitmap? Thumb
    {
        get
        {
            if (_thumb == null && !_requested && !Broken) { _requested = true; Waiting.Push(this); _ = LoadNext(); }
            return _thumb;
        }
    }

    static async Task LoadNext()
    {
        await Slots.WaitAsync();
        try
        {
            if (!Waiting.TryPop(out var p)) return;
            Bitmap? b = null;
            try { b = await Task.Run(() => Pictures.Load(p.Record.Path, 200)); } catch (Exception) { p.Broken = true; }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                p._thumb = b; p._requested = false; p.Raise(nameof(Thumb), nameof(Broken));
                Loaded.Enqueue(p);
                if (Loaded.Count > KeepInMemory) Loaded.Dequeue()._thumb = null;
            });
        }
        finally { Slots.Release(); }
    }
}

public sealed class GroupVM : Notifier
{
    public DuplicateGroup Group { get; private set; } = null!;
    public ObservableCollection<PicVM> Pics { get; } = [];
    public string Header => $"{Text.Count(Pics.Count, "picture")} · {Text.Size(Pics.Sum(p => p.Record.FileSize) - Pics.Max(p => p.Record.FileSize))} extra";
    public string Kind => Group.Members.All(m => m.ContentHash == Group.Members[0].ContentHash) ? "Identical files" : "";

    public void Update(DuplicateGroup g, Func<ImageRecord, PicVM> vm)
    {
        Group = g; var want = g.Members.Select(vm).ToList();
        if (want.SequenceEqual(Pics)) return;
        Pics.Clear(); foreach (var p in want) Pics.Add(p);
        Raise(nameof(Header), nameof(Kind));
    }
}
