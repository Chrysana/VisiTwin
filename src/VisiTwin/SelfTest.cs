#if SELFTEST
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VisiTwin;

/// <summary>Development only: runs a scan off-screen and saves pictures of the window. Settings and the real cache are left alone.</summary>
static class SelfTest
{
    public static async void Run(MainWindow w, string folder, string output, string[] more)
    {
        try
        {
            if (more is ["--light", ..]) { Application.Current.ThemeMode = ThemeMode.Light; more = more[1..]; _back = Color.FromRgb(243, 243, 243); }
            w.SaveOnExit = false; w.ShowActivated = false; w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.Top = 0; w.Width = 1240; w.Height = 820;
            w.Show(); w.ReplaceFolders([folder, .. more]); await Task.Delay(500); Save(w, output + "-1-start.png");
            await w.StartAsync(Path.Combine(Path.GetDirectoryName(output)!, "selftest-cache.db")); await Task.Delay(1200); w.AutoMark(); w.PreviewFirst(); await Task.Delay(900); Save(w, output + "-2-marked.png");
            w.SetLevel(4); await Task.Delay(1200); w.PreviewEdited(); w.SetDifferences(true); await Task.Delay(1200); Save(w, output + "-3-differences.png");
            var about = new AboutWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false }; about.Show(); await Task.Delay(500); Save(about, output + "-4-about.png");
        }
        catch (Exception e) { File.WriteAllText(output + "-error.txt", e.ToString()); }
        Application.Current.Shutdown();
    }

    static Color _back = Color.FromRgb(32, 32, 32);

    static void Save(Window w, string path)
    {
        w.UpdateLayout(); var v = (FrameworkElement)w.Content; var r = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual(); using (var c = back.RenderOpen()) c.DrawRectangle(new SolidColorBrush(_back), null, new(0, 0, w.ActualWidth, w.ActualHeight));
        r.Render(back); r.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(r)); using var f = File.Create(path); e.Save(f);
    }
}

public partial class MainWindow
{
    internal void ReplaceFolders(string[] folders) { _folders.Clear(); foreach (var f in folders) _folders.Add(new(f)); FolderList.SelectedIndex = 1; CheckFolders(); }
    internal void PreviewFirst() => ShowPreview(_groups.FirstOrDefault()?.Pics[0]);
    internal void PreviewEdited() => ShowPreview(_groups.SelectMany(g => g.Pics).OrderBy(p => p.Record.Path.Contains("House") ? 0 : 1).FirstOrDefault(p => p.Record.Path.Contains("edit")));
    internal void SetLevel(int level) => Strict.Value = level;
}
#endif
