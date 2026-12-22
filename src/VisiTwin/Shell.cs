using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VisiTwin.Core;

namespace VisiTwin;

/// <summary>What the system's own file manager and browser are asked to do.</summary>
static class Shell
{
    public static Task<bool> OpenLink(TopLevel from, string url) => from.Launcher.LaunchUriAsync(new Uri(url));

    // Not Process.Start: on Linux that would try to run a picture whose file is marked executable, as on a Windows drive
    public static Task<bool> OpenFile(TopLevel from, string path) => from.Launcher.LaunchFileInfoAsync(new FileInfo(path));

    public static async Task ShowInFolder(TopLevel from, string path)
    {
        if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{path}\"").Dispose();
        else if (OperatingSystem.IsMacOS()) Process.Start("open", ["-R", path]).Dispose();
        else if (!await SelectOnLinux(path)) await from.Launcher.LaunchDirectoryInfoAsync(new FileInfo(path).Directory!);
    }

    /// <summary>The desktops share one way to open a folder with a file selected. False if this one doesn't answer to it.</summary>
    static async Task<bool> SelectOnLinux(string path)
    {
        try
        {
            string uri = new Uri(path).AbsoluteUri.Replace(",", "%2C");   // a comma would start a second file
            using var p = Process.Start(new ProcessStartInfo("dbus-send", ["--session", "--print-reply", "--reply-timeout=3000", "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                "org.freedesktop.FileManager1.ShowItems", $"array:string:{uri}", "string:"]) { RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return false;
            await p.WaitForExitAsync(); return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Folders chosen by the user, or none if they changed their mind.</summary>
    public static async Task<List<string>> PickFolders(TopLevel from, string title, string? near, bool several = false)
    {
        var start = near is { Length: > 0 } && Directory.Exists(near) ? await from.StorageProvider.TryGetFolderFromPathAsync(near) : null;
        var picked = await from.StorageProvider.OpenFolderPickerAsync(new() { Title = title, AllowMultiple = several, SuggestedStartLocation = start });
        return [.. picked.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    /// <summary>Google Drive shows cloud files as ordinary local ones, so names are the only sign.</summary>
    public static bool IsGoogleDrive(string path)
    {
        if (path.Contains("/CloudStorage/GoogleDrive", StringComparison.Ordinal) || path.Contains("/google-drive:", StringComparison.Ordinal)) return true;
        try { return OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(path)!).VolumeLabel.Contains("Google Drive", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }
}
