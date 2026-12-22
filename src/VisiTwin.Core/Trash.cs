using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace VisiTwin.Core;

/// <summary>Puts files in the system's Recycle Bin or Trash. Never falls back to deleting for good: a file that can't go there stays.</summary>
public static class Trash
{
    public static string Name => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    /// <summary>Tries each file and returns the reason for those that could not be moved.</summary>
    public static Dictionary<string, string> Put(IReadOnlyList<string> paths, IntPtr owner = default)
    {
        var failed = new Dictionary<string, string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var p in paths.Where(p => p.Length >= 260)) failed[p] = "the path is too long for the Recycle Bin";
            foreach (var batch in paths.Where(p => !failed.ContainsKey(p)).Chunk(500)) if (!Windows.Put(batch, owner)) break;
        }
        else
            foreach (var p in paths)
                try { if (OperatingSystem.IsMacOS()) Mac.Put(p); else Linux.Put(p); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed[p] = e.Message; }
        // What counts is whether the file is gone
        foreach (var p in paths) if (!File.Exists(p)) failed.Remove(p); else failed.TryAdd(p, "not deleted");
        return failed;
    }

    static class Windows
    {
        /// <summary>Windows asks first if a file would be deleted for good instead. False if the user stopped.</summary>
        public static bool Put(string[] paths, IntPtr owner)
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner, wFunc = 3 /* delete */, pFrom = string.Join('\0', paths) + "\0\0",
                fFlags = 0x40 /* allow undo */ | 0x10 /* no routine confirmation */ | 0x4000 /* warn before permanent deletion */,
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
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

    /// <summary>The FreeDesktop.org Trash specification 1.0, which GNOME, KDE and the others share.</summary>
    [UnsupportedOSPlatform("windows")]
    static class Linux
    {
        public static void Put(string path)
        {
            // Linked folders would hide which drive the file is on
            path = Path.Combine(FileId.RealPath(Path.GetDirectoryName(Path.GetFullPath(path))!), Path.GetFileName(path));
            string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x && Path.IsPathRooted(x) ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            Directory.CreateDirectory(data);
            data = FileId.RealPath(data);
            long device = Device(path);
            if (device == Device(data)) { Move(path, Path.Combine(data, "Trash"), path); return; }

            // Another drive: its own trash is at the top of that drive, so the file doesn't have to be copied
            string top = Path.GetDirectoryName(path)!;
            while (Path.GetDirectoryName(top) is { } up && Device(up) == device) top = up;
            string uid = FileId.UserId().ToString(), shared = Path.Combine(top, ".Trash"), own = Path.Combine(top, $".Trash-{uid}");
            string relative = Path.GetRelativePath(top, path);
            try
            {
                if (new DirectoryInfo(shared) is { Exists: true, LinkTarget: null } && File.GetUnixFileMode(shared).HasFlag(UnixFileMode.StickyBit)) { Move(path, Path.Combine(shared, uid), relative); return; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (new DirectoryInfo(own).LinkTarget != null) throw new IOException("the Trash on that drive is a link");
            Move(path, own, relative);
        }

        static long Device(string path) => FileId.Of(path)?.Device ?? throw new IOException("it can't be examined");

        static void Move(string path, string trash, string original)
        {
            const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            string files = Path.Combine(trash, "files"), info = Path.Combine(trash, "info");
            try { foreach (var d in new[] { trash, files, info }) Directory.CreateDirectory(d, Private); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IOException("there is no Trash on that drive", e); }

            string text = $"[Trash Info]\nPath={string.Join('/', original.Split('/').Select(Uri.EscapeDataString))}\nDeletionDate={DateTime.Now:yyyy-MM-dd'T'HH:mm:ss}\n";
            string stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 1; ; i++)
            {
                string name = i == 1 ? stem + ext : $"{stem}.{i}{ext}", note = Path.Combine(info, name + ".trashinfo"), to = Path.Combine(files, name);
                // Creating the note reserves the name, also against other programs
                try { using var f = new FileStream(note, FileMode.CreateNew, FileAccess.Write); f.Write(Encoding.UTF8.GetBytes(text)); }
                catch (IOException) when (File.Exists(note)) { continue; }
                try
                {
                    if (File.Exists(to) || Directory.Exists(to)) { File.Delete(note); continue; }
                    File.Move(path, to, overwrite: false); return;
                }
                catch { File.Delete(note); throw; }
            }
        }
    }

    static class Mac
    {
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr to, IntPtr message);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr to, IntPtr message, IntPtr a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte Send(IntPtr to, IntPtr message, IntPtr a, IntPtr b, out IntPtr c);

        public static void Put(string path)
        {
            NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");
            var pool = objc_autoreleasePoolPush(); var utf8 = Marshal.StringToCoTaskMemUTF8(Path.GetFullPath(path));
            try
            {
                var text = Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), utf8);
                var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
                var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
                if (Send(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, out var error) != 0) return;
                string? why = error == 0 ? null : Marshal.PtrToStringUTF8(Send(Send(error, sel_registerName("localizedDescription")), sel_registerName("UTF8String")));
                throw new IOException(why ?? "macOS could not move it to the Trash");
            }
            finally { Marshal.FreeCoTaskMem(utf8); objc_autoreleasePoolPop(pool); }
        }
    }
}
