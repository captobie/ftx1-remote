using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The FILTER and MENU sections and the status lamps.
public partial class MainWindow
{
    /// From here on the MENU goes to the right of the rest.
    private const double MenuBesideWidth = 1400;

    private MenuGridView _menu = null!;
    private FilterView _filter = null!;
    private readonly StatusStripView _status = new();

    internal MenuGridView Menu => _menu;
    internal FilterView Filter => _filter;
    internal StatusStripView Status => _status;

    private void InitMenu()
    {
        _menu = new MenuGridView(_session.Menu, MakeMenuHost());
        MenuSection.Children.Add(_menu);
        StatusHost.Children.Add(_status);
        _filter = new FilterView(_session.Filter);
        FilterSection.Children.Add(_filter);
        Section(MenuButton, MenuSection, _settings.ShowsMenu, open => _settings.ShowsMenu = open);
        Section(FilterButton, FilterSection, _settings.ShowsFilter, open =>
        {
            _settings.ShowsFilter = open;
            ShowScope();
        });
        InitScope();
        _session.Filter.StatusMessage += Say;
        _session.Menu.StatusMessage += Say;
        _session.Menu.Changed += ShowStatus;
    }

    private MenuHost MakeMenuHost() => new()
    {
        TuneHome = async band => await _session.SetMainFrequencyAsync(_settings.HomeFrequencyHz(band)),
        ShowDeepSettings = ShowDeepSettings,
        ShowRecordings = ShowRecordings,
        ShowAprsList = ShowAprsList,
        ToggleRecording = ToggleRecording,
        Recording = () => (_recorder.IsRecording, _audio.IsRunning),
    };

    private void Section(ToggleButton button, Panel section, bool open, Action<bool> remember)
    {
        button.IsChecked = section.IsVisible = open;
        button.IsCheckedChanged += (_, _) =>
        {
            section.IsVisible = button.IsChecked == true;
            remember(section.IsVisible);
            _settings.Save();
        };
    }

    private void ShowStatus() => _status.Show(RigStatusItem.Items(_session.IsConnected ? _session.State : new RigState()));

    private void ArrangeMenu(double width)
    {
        var beside = width >= MenuBesideWidth;
        Grid.SetRow(MenuSection, beside ? 0 : 3);
        Grid.SetRowSpan(MenuSection, beside ? 4 : 1);
        Grid.SetColumn(MenuSection, beside ? 1 : 0);
        MenuSection.Width = beside ? 580 : double.NaN;
        MenuSection.Margin = beside ? new Thickness(16, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }
}
