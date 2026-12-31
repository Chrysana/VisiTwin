namespace VisiTwin.Core;

public sealed record ActionResult(List<ImageRecord> Done, List<(ImageRecord Record, string Reason)> Skipped);

public static class Paths
{
    /// <summary>Linux keeps "Photos" and "photos" apart; Windows and, normally, macOS don't.</summary>
    public static readonly StringComparison Comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    public static readonly StringComparer Comparer = StringComparer.FromComparison(Comparison);
    public static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    /// <summary>True if the path is somewhere below the folder. The folder may be a whole drive, whose path already ends in a slash.</summary>
    public static bool IsInside(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, Comparison);
}

public static class FileActions
{
    /// <summary>Null if the file is still the one that was scanned; otherwise why it must not be touched.</summary>
    public static string? Changed(ImageRecord r)
    {
        var f = new FileInfo(r.Path);
        return !f.Exists ? "no longer there" : f.Length != r.FileSize || f.LastWriteTimeUtc.Ticks != r.ModifiedTicks ? "changed since the scan" : null;
    }

    static (List<ImageRecord> Ok, List<(ImageRecord, string)> Skipped) Check(IEnumerable<ImageRecord> records)
    {
        var ok = new List<ImageRecord>(); var skipped = new List<(ImageRecord, string)>();
        foreach (var r in records) if (Changed(r) is { } why) skipped.Add((r, why)); else ok.Add(r);
        return (ok, skipped);
    }

    /// <summary>Sends files to the Recycle Bin or Trash.</summary>
    public static ActionResult Recycle(IEnumerable<ImageRecord> records, IntPtr owner = default)
    {
        var (ok, skipped) = Check(records);
        var failed = Trash.Put(ok.Select(r => r.Path).ToList(), owner);
        foreach (var r in ok) if (failed.TryGetValue(r.Path, out var why)) skipped.Add((r, why));
        return new(ok.Where(r => !failed.ContainsKey(r.Path)).ToList(), skipped);
    }

    /// <summary>
    /// Deletes files for good, for drives without a Recycle Bin or Trash. A file that turns out to be one of those being kept, reached
    /// through another path, is left alone: a network folder mounted twice can look like two drives, so that <see cref="FileId"/> can't tell.
    /// </summary>
    public static ActionResult DeletePermanently(IEnumerable<ImageRecord> records, IEnumerable<ImageRecord> kept)
    {
        var done = new List<ImageRecord>(); var skipped = new List<(ImageRecord, string)>();
        var keep = kept.ToLookup(k => k.ContentHash); var folders = new Dictionary<(string, string), bool>();
        foreach (var r in records)
            try
            {
                if (Changed(r) is { } why) skipped.Add((r, why));   // a long list takes a while, so each is checked when its turn comes
                else if (keep[r.ContentHash].FirstOrDefault(k => SameFile(r.Path, k.Path)) is { } same) skipped.Add((r, $"not a copy but the same file as {same.Path}"));
                else { File.Delete(r.Path); done.Add(r); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add((r, e.Message)); }
        return new(done, skipped);

        bool SameFile(string a, string b)
        {
            if (!string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase)) return false;
            var pair = (Path.GetDirectoryName(a)!, Path.GetDirectoryName(b)!);
            return folders.TryGetValue(pair, out bool same) ? same : folders[pair] = SameFolder(pair.Item1, pair.Item2);
        }
    }

    /// <summary>Puts an empty file in one folder for a moment and looks for it in the other.</summary>
    static bool SameFolder(string a, string b)
    {
        string name = $".visitwin-{Guid.NewGuid():N}.tmp";
        try
        {
            using var marker = new FileStream(Path.Combine(a, name), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);
            return File.Exists(Path.Combine(b, name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IOException("its folder can't be changed", e); }
    }

    /// <summary>Moves files into a folder. Never overwrites: a taken name gets a number.</summary>
    public static ActionResult Move(IEnumerable<ImageRecord> records, string folder)
    {
        var (ok, skipped) = Check(records); var done = new List<ImageRecord>();
        foreach (var r in ok)
            try
            {
                if (string.Equals(Path.GetDirectoryName(r.Path), Path.TrimEndingDirectorySeparator(folder), Paths.Comparison)) { skipped.Add((r, "already in that folder")); continue; }
                File.Move(r.Path, FreeName(folder, Path.GetFileName(r.Path)), overwrite: false); done.Add(r);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add((r, e.Message)); }
        return new(done, skipped);
    }

    public static string FreeName(string folder, string name)
    {
        string p = Path.Combine(folder, name);
        for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return p;
    }
}
