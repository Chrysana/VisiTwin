using System.Windows;

namespace VisiTwin;

public partial class App : Application
{
    void OnStartup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            MessageBox.Show($"Something went wrong:\n\n{x.Exception.Message}\n\nNo pictures were changed by this error.", "VisiTwin", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        var w = new MainWindow();
#if SELFTEST
        if (e.Args is ["--selftest", var folder, var output, .. var more]) { SelfTest.Run(w, folder, output, more); return; }
#endif
        w.Show();
    }
}
