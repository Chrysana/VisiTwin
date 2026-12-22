using System.Runtime.InteropServices;

namespace VisiTwin.Core;

public sealed record ActionResult(List<ImageRecord> Done, List<(ImageRecord Record, string Reason)> Skipped);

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

    /// <summary>Sends files to the Recycle Bin. Windows asks first if a file would be deleted for good instead.</summary>
    public static ActionResult Recycle(IEnumerable<ImageRecord> records, IntPtr owner = default)
    {
        var (ok, skipped) = Check(records);
        foreach (var r in ok.Where(r => r.Path.Length >= 260).ToList()) { ok.Remove(r); skipped.Add((r, "the path is too long for the Recycle Bin")); }
        foreach (var batch in ok.Chunk(500))
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner, wFunc = 3 /* delete */, pFrom = string.Join('\0', batch.Select(r => r.Path)) + "\0\0",
                fFlags = 0x40 /* allow undo */ | 0x10 /* no routine confirmation */ | 0x4000 /* warn before permanent deletion */,
            };
            int code = SHFileOperation(ref op);
            if (code != 0 || op.fAnyOperationsAborted) break;
        }
        var done = new List<ImageRecord>();
        foreach (var r in ok) if (File.Exists(r.Path)) skipped.Add((r, "not deleted")); else done.Add(r);
        return new(done, skipped);
    }

    /// <summary>Moves files into a folder. Never overwrites: a taken name gets a number.</summary>
    public static ActionResult Move(IEnumerable<ImageRecord> records, string folder)
    {
        var (ok, skipped) = Check(records); var done = new List<ImageRecord>();
        foreach (var r in ok)
            try
            {
                if (string.Equals(Path.GetDirectoryName(r.Path), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)) { skipped.Add((r, "already in that folder")); continue; }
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
