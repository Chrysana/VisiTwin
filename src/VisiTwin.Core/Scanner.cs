using System.Collections.Concurrent;
using System.Threading.Channels;

namespace VisiTwin.Core;

public sealed record ScanOptions(IReadOnlyList<string> Folders, bool Subfolders = true, int MinSide = 50, int MaxSide = 0, bool Turned = false, bool HiddenFolders = false);

/// <summary>Finds, reads and compares. Counters can be polled from any thread while it runs.</summary>
public sealed class Scanner(ScanOptions options, Cache? cache, Session session)
{
    int _found, _done, _cached, _skipped, _same;
    volatile bool _listing = true;
    public int Found => _found;
    public int Done => _done;
    public int FromCache => _cached;
    /// <summary>Outside the size limits.</summary>
    public int Skipped => _skipped;
    /// <summary>Files that were already found through another path.</summary>
    public int SameFile => _same;
    public bool Listing => _listing;
    public ConcurrentQueue<(string Path, string Error)> Failures { get; } = new();
    public ManualResetEventSlim Running { get; } = new(true);

    sealed record Work(string Path, long Size, long Modified, int Root, byte[]? Data = null);

    // Limits memory: a decoded picture takes 4 bytes per pixel, and many can be in flight at once
    static readonly int Decoders = Math.Max(1, Environment.ProcessorCount - 1);
    const int Readers = 8;

    public async Task RunAsync(CancellationToken ct = default)
    {
        var files = Channel.CreateUnbounded<Work>();
        var loaded = Channel.CreateBounded<Work>(Decoders * 2);
        var results = Channel.CreateUnbounded<ImageRecord>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); var t = stop.Token;

        var list = Task.Run(() => { try { List(files.Writer, t); } finally { _listing = false; files.Writer.TryComplete(); } }, t);
        var read = Task.WhenAll(Enumerable.Range(0, Readers).Select(_ => Task.Run(async () =>
        {
            await foreach (var f in files.Reader.ReadAllAsync(t))
            {
                Running.Wait(t);
                try
                {
                    if (cache?.Find(f.Path, f.Size, f.Modified, f.Root) is { } hit) { Interlocked.Increment(ref _cached); results.Writer.TryWrite(hit); continue; }
                    await loaded.Writer.WriteAsync(f with { Data = await File.ReadAllBytesAsync(f.Path, t) }, t);
                }
                catch (Exception e) when (e is not OperationCanceledException) { Fail(f.Path, e); }
            }
        }, t))).ContinueWith(x => { loaded.Writer.TryComplete(); return x; }).Unwrap();
        var decode = Task.WhenAll(Enumerable.Range(0, Decoders).Select(_ => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;   // keep the rest of the computer responsive
            while (loaded.Reader.WaitToReadAsync(t).AsTask().GetAwaiter().GetResult())
                while (loaded.Reader.TryRead(out var f))
                {
                    t.ThrowIfCancellationRequested();
                    try { results.Writer.TryWrite(Decoder.Read(f.Path, f.Data!, f.Modified, f.Root)); }
                    catch (Exception e) when (e is not OperationCanceledException) { Fail(f.Path, e); }
                }
        }, t, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        var all = Task.WhenAll(list, read, decode).ContinueWith(x => { results.Writer.TryComplete(); return x; }).Unwrap();

        // One file reached through two paths is not a duplicate. Only files with equal content and date have to be checked for that.
        var known = new Dictionary<(UInt128, long), (string First, HashSet<FileId>? All)>();
        bool AlreadyHere(ImageRecord r)
        {
            var key = (r.ContentHash, r.ModifiedTicks);
            if (!known.TryGetValue(key, out var k)) { known[key] = (r.Path, null); return false; }
            if (k.All == null) known[key] = k = (k.First, FileId.Of(k.First) is { } first ? [first] : []);
            return FileId.Of(r.Path) is { } id && !k.All!.Add(id);
        }

        // One consumer: saves, adds and compares in batches, so groups appear while the scan is still running
        var save = new List<ImageRecord>(); var last = Environment.TickCount64; int added = 0;
        try
        {
            while (await results.Reader.WaitToReadAsync(t))
            {
                while (results.Reader.TryRead(out var r))
                {
                    save.Add(r);
                    int small = Math.Min(r.Width, r.Height), big = Math.Max(r.Width, r.Height);
                    if (small < options.MinSide || options.MaxSide > 0 && big > options.MaxSide) Interlocked.Increment(ref _skipped);
                    else if (AlreadyHere(r)) Interlocked.Increment(ref _same);
                    else { session.Add(r); added++; }
                    Interlocked.Increment(ref _done);
                }
                if (Environment.TickCount64 - last < 1000) continue;
                cache?.Store(save); save.Clear();
                if (added > 0) { session.CompareNew(t); added = 0; }
                last = Environment.TickCount64;
            }
            await all;
        }
        finally
        {
            if (!all.IsCompleted) stop.Cancel();
            cache?.Store(save);
            try { await all; } catch when (stop.IsCancellationRequested) { }
        }
        session.CompareNew(t);
    }

    void Fail(string path, Exception e) { Failures.Enqueue((path, e.Message)); Interlocked.Increment(ref _done); }

    void List(ChannelWriter<Work> to, CancellationToken ct)
    {
        // Links are not followed, which also prevents loops. Cloud-only files are left alone, since reading them would download them.
        var o = new EnumerationOptions
        {
            IgnoreInaccessible = true, RecurseSubdirectories = false, BufferSize = 65536,
            AttributesToSkip = FileAttributes.System | FileAttributes.Offline | (FileAttributes)0x400000 | (options.HiddenFolders ? 0 : FileAttributes.Hidden),
        };
        var seen = new HashSet<string>(Paths.Comparer);
        for (int root = 0; root < options.Folders.Count; root++)
        {
            var folders = new Stack<string>([options.Folders[root]]);
            while (folders.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                // A folder that is in the list itself keeps its own priority
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (!seen.Add(full) || OperatingSystem.IsLinux() && full is "/proc" or "/sys" or "/dev") continue;
                var dir = new DirectoryInfo(folder);
                try
                {
                    foreach (var f in dir.EnumerateFiles("*", o))
                        if (Decoder.Extensions.Contains(f.Extension) && f.Length > 0 && (f.Attributes & FileAttributes.ReparsePoint) == 0 && !(OperatingSystem.IsMacOS() && FileId.OnlineOnly(f.FullName)))
                        { Interlocked.Increment(ref _found); to.TryWrite(new(f.FullName, f.Length, f.LastWriteTimeUtc.Ticks, root)); }
                    if (!options.Subfolders) continue;
                    foreach (var d in dir.EnumerateDirectories("*", o).Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).OrderByDescending(d => d.Name))
                        if (!options.Folders.Any(x => Same(x, d.FullName))) folders.Push(d.FullName);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failures.Enqueue((folder, e.Message)); }
            }
        }
        static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(b), Paths.Comparison);
    }
}
