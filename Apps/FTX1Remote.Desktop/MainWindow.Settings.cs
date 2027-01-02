using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using FTX1RemoteWindows.Models;

namespace FTX1Remote.Desktop;

/// The Settings window's effects, and the layout for narrow windows.
public partial class MainWindow
{
    /// Below this the buttons between the boxes go to a line of their own.
    private const double WideWidth = 960;

    private SettingsWindow? _settingsWindow;
    private bool _wide;

    internal SettingsWindow? SettingsWindow => _settingsWindow;

    private void InitSettings()
    {
        _session.Options.PollIntervalMs = () => _settings.PollIntervalMs;
        _session.Options.SlowPollEvery = () => _settings.SlowPollEvery;
        ApplyLicense();
        ApplyTheme();
        SettingsButton.Click += (_, _) => ShowSettings();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        Arrange(Width);
        FormPanel.FitScreen(this);
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _audio.OutputDevices, () => _microphones?.Devices() ?? [], SettingChanged, _logbook, ClearAprsHistoryAsync);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show(this);
        }
        _settingsWindow.Activate();
    }

    private void SettingChanged(SettingsChange change)
    {
        switch (change)
        {
            case SettingsChange.Connection:
                ShowConnection();
                PushRigToCwKey();
                break;
            case SettingsChange.Output:
                _audio.RestartOutput();
                break;
            case SettingsChange.SquelchTail:
                _audio.ApplySettings();
                break;
            case SettingsChange.License:
                ApplyLicense();
                _sdrWindow?.Refresh();
                _integrated?.Refresh();
                break;
            case SettingsChange.Polling:
                _session.ApplyPollInterval();
                break;
            case SettingsChange.Hotspot:
                HotspotChanged();
                break;
            case SettingsChange.Station:
                _freeDvReporter.StationChanged();
                ClusterChanged();
                _settingsWindow?.AprsForm.ShowSentAs();
                AprsChanged();
                break;
            case SettingsChange.Aprs:
                AprsChanged();
                break;
            case SettingsChange.Sdr:
                SdrChanged();
                break;
            case SettingsChange.DxCluster:
                ClusterChanged();
                break;
            case SettingsChange.Theme:
                ApplyTheme();
                break;
        }
    }

    private void ApplyLicense() => _session.Privileges = PrivilegeChoice.Profile(_settings.License, new PrivilegeProfile("", []));

    private void ApplyTheme() => Application.Current!.RequestedThemeVariant = _settings.Theme switch
    {
        DesktopTheme.Light => ThemeVariant.Light,
        DesktopTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    private void Arrange(double width)
    {
        ArrangeButtons(width >= WideWidth);
        ArrangeMenu(width);
    }

    private void ArrangeButtons(bool wide)
    {
        HostBox.Width = wide ? 220 : 140;
        _wide = wide;
        ShowHost();
        Grid.SetRow(SideButtons, wide ? 0 : 1);
        Grid.SetColumn(SideButtons, wide ? 1 : 0);
        Grid.SetColumnSpan(SideButtons, wide ? 1 : 3);
        SideButtons.Margin = new Thickness(0, wide ? 0 : 12, 0, 0);
    }
}
