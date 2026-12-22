using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace VisiTwin;

public partial class AboutWindow : Window
{
    static readonly (string Name, string For, string Licence)[] Used =
    [
        (".NET and WPF", "the app and its window", "MIT"),
        ("SkiaSharp, Skia", "reading pictures", "MIT, BSD"),
        ("SQLite", "remembering past scans", "Public domain"),
        ("Microsoft.Data.Sqlite", "using SQLite from .NET", "MIT"),
        ("SQLitePCLRaw", "using SQLite from .NET", "Apache 2.0"),
        ("System.IO.Hashing", "finding identical files", "MIT"),
    ];

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {Assembly.GetExecutingAssembly().GetName().Version!.ToString(3)}";
        Logo.Source = BitmapDecoder.Create(new Uri("pack://application:,,,/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
        foreach (var (name, use, licence) in Used)
        {
            int row = Libraries.RowDefinitions.Count; Libraries.RowDefinitions.Add(new() { Height = GridLength.Auto });
            foreach (var (text, col) in new[] { (name, 0), (use, 1), (licence, 2) })
            {
                var t = new TextBlock { Text = text, Opacity = col == 0 ? 1 : .7, Margin = new(0, 1, 0, 1) }; Grid.SetRow(t, row); Grid.SetColumn(t, col); Libraries.Children.Add(t);
            }
        }
    }

    void OnLink(object s, RequestNavigateEventArgs e) { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); e.Handled = true; }

    void OnText(object s, RoutedEventArgs e)
    {
        var b = (Button)s; using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream((string)b.Tag)!);
        ShowText(this, (string)b.Content, r.ReadToEnd(), "Consolas");
    }

    public static void ShowText(Window owner, string title, string text, string? font = null)
    {
        var box = new TextBox { IsReadOnly = true, Text = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0) };
        if (font != null) box.FontFamily = new FontFamily(font);
        new Window { Owner = owner, Title = title, Icon = owner.Icon, Width = 820, Height = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = box }.Show();
    }
}
