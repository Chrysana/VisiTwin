using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace VisiTwin;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    void OnAbout(object? s, EventArgs e) { if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } w }) _ = new AboutWindow().ShowDialog(w); }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var w = new MainWindow(); desktop.MainWindow = w;
            Dispatcher.UIThread.UnhandledException += (_, x) =>
            {
                x.Handled = true;
                _ = MessageWindow.Show(w, $"Something went wrong:\n\n{x.Exception.Message}\n\nNo pictures were changed by this error.", "OK");
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
