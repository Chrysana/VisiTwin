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
