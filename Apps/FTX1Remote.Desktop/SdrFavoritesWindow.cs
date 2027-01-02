using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The saved stations: renamed, put in order, removed. They are added with the star.
public sealed class SdrFavoritesWindow : Window
{
    private readonly SdrFavorites _favorites;
    private readonly StackPanel _rows = new() { Spacing = 6, Margin = new Thickness(0, 0, 14, 0) };

    /// By favorite, in order.
    internal List<(WebSdrFavorite Favorite, TextBox Name, Button Up, Button Down, Button Remove)> Rows { get; } = [];

    public SdrFavoritesWindow(SdrFavorites favorites)
    {
        _favorites = favorites;
        Title = Loc.S("common.favorites");
        (Width, Height, MinWidth, MinHeight) = (620, 420, 440, 240);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FormPanel.FitScreen(this);
        var done = new Button { Content = Loc.S("common.done"), HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
        done.Click += (_, _) => Close();
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(16) };
        foreach (var (row, control) in new Control[] { new ScrollViewer { Content = _rows, AllowAutoHide = false }, FormPanel.Secondary(Loc.S("webSdrFavoritesDialog.clickANameTo")), done }.Index())
        {
            Grid.SetRow(control, row);
            root.Children.Add(control);
        }
        Content = root;
        // A name typed without Enter counts too.
        Closing += (_, _) => TakeNames();
        Show(favorites.Saved);
    }

    private void TakeNames()
    {
        foreach (var (favorite, name, _, _, _) in Rows.ToList())
        {
            _favorites.Rename(favorite.Id, name.Text ?? "");
        }
    }

    private void Show(IReadOnlyList<WebSdrFavorite> saved)
    {
        _rows.Children.Clear();
        Rows.Clear();
        if (saved.Count == 0)
        {
            _rows.Children.Add(FormPanel.Secondary(Loc.S("webSdrFavoritesDialog.noFavoritesStarA")));
        }
        foreach (var (index, favorite) in saved.Index())
        {
            var name = new TextBox { Text = favorite.Name };
            AutomationProperties.SetName(name, Loc.S("common.name"));
            name.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    TakeNames();
                }
            };
            var details = new TextBlock { Text = SdrFavorites.Details(favorite), FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 2, 0, 0) };
            ToolTip.SetTip(details, details.Text);
            var (up, down, remove) = (Step("▲", "common.moveUp", () => _favorites.Move(favorite.Id, -1)), Step("▼", "common.moveDown", () => _favorites.Move(favorite.Id, 1)),
                Step("✕", "common.removeFromFavorites", () => _favorites.Remove(favorite.HostPort)));
            (up.IsEnabled, down.IsEnabled) = (index > 0, index < saved.Count - 1);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 4, Children = { new StackPanel { Children = { name, details } }, up, down, remove } };
            foreach (var (column, button) in new[] { up, down, remove }.Index())
            {
                Grid.SetColumn(button, column + 1);
            }
            _rows.Children.Add(row);
            Rows.Add((favorite, name, up, down, remove));
        }
    }

    private Button Step(string sign, string key, Action act)
    {
        var button = new Button { Content = sign, Width = 36, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(button, Loc.S(key));
        AutomationProperties.SetName(button, Loc.S(key));
        button.Click += (_, _) =>
        {
            TakeNames();
            act();
            Show(_favorites.Saved);
        };
        return button;
    }
}
