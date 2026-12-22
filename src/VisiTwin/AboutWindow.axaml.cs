using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace VisiTwin;

public partial class AboutWindow : Window
{
    static readonly (string Name, string For, string Licence)[] Used =
    [
        (".NET", "the app's foundation", "MIT"),
        ("Avalonia", "the window", "MIT"),
        ("SkiaSharp, Skia", "reading and drawing pictures", "MIT, BSD"),
        ("Magick.NET, ImageMagick", "TIFF, HEIC, AVIF, JPEG XL, RAW", "Apache 2.0, ImageMagick"),
        ("SQLite", "remembering past scans", "Public domain"),
        ("Microsoft.Data.Sqlite", "using SQLite from .NET", "MIT"),
        ("SQLitePCLRaw", "using SQLite from .NET", "Apache 2.0"),
        ("System.IO.Hashing", "finding identical files", "MIT"),
    ];

    static Stream IconFile => AssetLoader.Open(new Uri("avares://VisiTwin/icon.png"));
    static WindowIcon? _icon;
    public static WindowIcon AppIcon { get { if (_icon == null) { using var s = IconFile; _icon = new(s); } return _icon; } }

    public AboutWindow()
    {
        InitializeComponent(); Icon = AppIcon;
        VersionText.Text = $"Version {Assembly.GetExecutingAssembly().GetName().Version!.ToString(3)}";
        using (var s = IconFile) Logo.Source = new Bitmap(s);
        foreach (var (name, use, licence) in Used)
        {
            int row = Libraries.RowDefinitions.Count; Libraries.RowDefinitions.Add(new(GridLength.Auto));
            foreach (var (text, col) in new[] { (name, 0), (use, 1), (licence, 2) })
            {
                var t = new TextBlock { Text = text, Opacity = col == 0 ? 1 : .7, Margin = new(0, 1, 0, 1) }; Grid.SetRow(t, row); Grid.SetColumn(t, col); Libraries.Children.Add(t);
            }
        }
    }

    void OnClose(object? s, RoutedEventArgs e) => Close();

    void OnText(object? s, RoutedEventArgs e)
    {
        var b = (Button)s!; using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream((string)b.Tag!)!);
        ShowText(this, (string)b.Content!, r.ReadToEnd(), "Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace");
    }

    public static Window ShowText(Window owner, string title, string text, string? font = null)
    {
        // In parts, of which only those in view are laid out: the notices are close to a megabyte
        var parts = text.ReplaceLineEndings("\n").Split('\n').Chunk(30).Select(l => string.Join('\n', l)).ToList();
        var list = new ItemsControl
        {
            ItemsSource = parts, Margin = new(14, 10), ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<string>((t, _) => { var b = new SelectableTextBlock { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 13 }; if (font != null) b.FontFamily = new(font); return b; }),
        };
        var w = new Window { Title = title, Icon = AppIcon, Width = 820, Height = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = new ScrollViewer { Content = list } };
        w.Show(owner); return w;
    }
}
