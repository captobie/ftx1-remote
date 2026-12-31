using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;

namespace FTX1Remote.Desktop;

/// A question over its window: some content, the button that does it, and Cancel.
internal class AskWindow : Window
{
    /// The button; none when there is nothing to do.
    public Button Action { get; } = new();
    public Button Cancel { get; } = new() { Content = Loc.S("common.cancel"), IsCancel = true };

    /// Asked when the button is pressed: false keeps the window open.
    public Func<bool>? Accept { get; init; }
    protected Control Asked { get; }

    /// <paramref name="risky"/>: Enter doesn't do it.
    public AskWindow(string title, Control content, string? action, bool risky = false)
    {
        Asked = content;
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Opened += (_, _) =>
        {
            if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
            {
                MaxHeight = Math.Min(MaxHeight, screen.WorkingArea.Height / screen.Scaling - 32);
            }
        };
        ShowInTaskbar = false;
        Action.Content = action;
        Action.IsVisible = action is not null;
        Action.IsDefault = !risky;
        Action.Click += (_, _) =>
        {
            if (Accept?.Invoke() != false)
            {
                Close(true);
            }
        };
        Cancel.Click += (_, _) => Close(false);
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { Action, Cancel } };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 14, Margin = new Thickness(16), Children = { content, buttons } };
        Grid.SetRow(buttons, 1);
        Content = root;
    }

    public static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
