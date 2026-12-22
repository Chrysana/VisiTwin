using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace VisiTwin.Core;

/// <summary>
/// Which file a path really leads to. Two paths can be one file, as with a drive letter made by subst, a folder mounted twice or a
/// hard link, and deleting one "copy" of such a pair would lose the picture.
/// </summary>
public readonly record struct FileId(long Device, long Number)
{
    /// <summary>Null if the system can't tell.</summary>
    public static FileId? Of(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // Asks for attributes only, so a file that is in use, or only in the cloud, is not disturbed
            using var h = CreateFile(path, 0x80, 7, 0, 3, 0x02000000, 0);
            return !h.IsInvalid && GetFileInformationByHandle(h, out var i) && (i.IndexHigh | i.IndexLow) != 0 ? new(i.Volume, (long)i.IndexHigh << 32 | i.IndexLow) : null;
        }
        return LStat(path, out var s) == 0 && s.Inode != 0 ? new(s.Device, s.Inode) : null;
    }

    /// <summary>True for a file whose content macOS keeps only in iCloud, so that reading it would download it.</summary>
    [SupportedOSPlatform("macos")]
    internal static bool OnlineOnly(string path) => LStat(path, out var s) == 0 && (s.UserFlags & 0x40000000 /* SF_DATALESS */) != 0;

    /// <summary>The path without any links in it.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static string RealPath(string path)
    {
        var p = realpath(path, 0);
        if (p == 0) throw new IOException("it can't be found any more");
        try { return Marshal.PtrToStringUTF8(p)!; } finally { free(p); }
    }

    [UnsupportedOSPlatform("windows")]
    internal static uint UserId() => geteuid();

    // .NET's own wrapper has the same layout on every system, unlike the C library's stat
    [StructLayout(LayoutKind.Sequential)]
    struct FileStatus
    {
        public int Flags, Mode; public uint Uid, Gid; public long Size, ATime, ATimeNsec, MTime, MTimeNsec, CTime, CTimeNsec, BirthTime, BirthTimeNsec, Device, RDevice, Inode; public uint UserFlags;
        readonly long _spare1, _spare2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation { public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }

    [DllImport("libSystem.Native", EntryPoint = "SystemNative_LStat")] static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out FileStatus status);
    [DllImport("libc")] static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);
    [DllImport("libc")] static extern void free(IntPtr p);
    [DllImport("libc")] static extern uint geteuid();
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
}
