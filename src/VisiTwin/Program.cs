using Avalonia;

namespace VisiTwin;

static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
    {
        var b = AppBuilder.Configure<App>().UsePlatformDetect();
        // Windows and macOS have a good font of their own; a Linux system may have none at all
        return OperatingSystem.IsLinux() ? b.WithInterFont() : b;
    }
}
