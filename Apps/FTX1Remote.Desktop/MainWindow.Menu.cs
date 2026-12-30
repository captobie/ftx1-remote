using Avalonia;
using Avalonia.Controls;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The MENU section and the status lamps.
public partial class MainWindow
{
    /// From here on the MENU goes to the right of the rest.
    private const double MenuBesideWidth = 1400;

    private MenuGridView _menu = null!;
    private readonly StatusStripView _status = new();

    internal MenuGridView Menu => _menu;
    internal StatusStripView Status => _status;

    private void InitMenu()
    {
        _menu = new MenuGridView(_session.Menu, new MenuHost
        {
            TuneHome = async band => await _session.SetMainFrequencyAsync(_settings.HomeFrequencyHz(band)),
        });
        MenuSection.Children.Add(_menu);
        StatusHost.Children.Add(_status);
        MenuButton.IsChecked = MenuSection.IsVisible = _settings.ShowsMenu;
        MenuButton.IsCheckedChanged += (_, _) =>
        {
            _settings.ShowsMenu = MenuSection.IsVisible = MenuButton.IsChecked == true;
            _settings.Save();
        };
        _session.Menu.StatusMessage += Say;
        _session.Menu.Changed += ShowStatus;
    }

    private void ShowStatus() => _status.Show(RigStatusItem.Items(_session.IsConnected ? _session.State : new RigState()));

    private void ArrangeMenu(double width)
    {
        var beside = width >= MenuBesideWidth;
        Grid.SetRow(MenuSection, beside ? 0 : 1);
        Grid.SetColumn(MenuSection, beside ? 1 : 0);
        MenuSection.Width = beside ? 580 : double.NaN;
        MenuSection.Margin = beside ? new Thickness(16, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }
}
