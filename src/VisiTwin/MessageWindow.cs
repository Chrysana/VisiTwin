using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace VisiTwin;

/// <summary>A question or notice. Escape and closing the window give the last answer, which is also the one Enter starts on.</summary>
public sealed class MessageWindow : Window
{
    readonly Button[] _buttons;

    MessageWindow(string text, string[] answers)
    {
        Title = "VisiTwin"; CanResize = false; ShowInTaskbar = false; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterOwner; Icon = AboutWindow.AppIcon;
        _buttons = [.. answers.Select((a, i) => { var b = new Button { Content = a, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new(12, 5) }; b.Click += (_, _) => Close(i); return b; })];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 20, 0, 0) }; row.Children.AddRange(_buttons);
        // Long lists scroll instead of pushing the buttons off the screen
        var body = new ScrollViewer { MaxHeight = 420, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, MinWidth = 260 } };
        Content = new StackPanel { Margin = new Thickness(22, 20, 22, 18), Children = { body, row } };
        Opened += (_, _) => _buttons[^1].Focus();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(answers.Length - 1); } };
    }

    /// <summary>The position of the chosen answer.</summary>
    public static async Task<int> Show(Window owner, string text, params string[] answers) => await new MessageWindow(text, answers).ShowDialog<int?>(owner) ?? answers.Length - 1;
}
