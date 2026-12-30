using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The WPSD hotspot: its C4FM caller and reflector in the boxes, and its control panel.
public partial class MainWindow
{
    private WpsdFollower _hotspot = null!;
    private WpsdWindow? _wpsdWindow;
    private string _hotspotHost = "";
    private (string?, string?) _shownCaller;

    internal WpsdWindow? WpsdWindow => _wpsdWindow;

    private void InitHotspot()
    {
        _hotspotHost = _settings.HotspotHost;
        // The other apps' intervals.
        _hotspot = new WpsdFollower(_session, () => _settings.ShowsHotspotCaller ? _settings.HotspotHost : null,
            () => TimeSpan.FromSeconds(1), () => TimeSpan.FromSeconds(30));
        _hotspot.Updated += () =>
        {
            var now = (_session.State.C4fmCallsign, _session.State.C4fmReflector);
            if (now != _shownCaller)
            {
                _shownCaller = now;
                _mainBox.Refresh();
                _subBox.Refresh();
            }
        };
        WpsdButton.Click += (_, _) =>
        {
            if (_wpsdWindow is null)
            {
                _wpsdWindow = new WpsdWindow(() => new(_settings.HotspotHost,
                    _settings.HotspotUser.Length > 0 ? _settings.HotspotUser : DesktopSettings.DefaultHotspotUser, _settings.HotspotPassword.Read()));
                _wpsdWindow.LinkChanged += _hotspot.RefreshReflector;
                _wpsdWindow.SettingsRequested += () =>
                {
                    ShowSettings();
                    _settingsWindow!.ShowHotspot();
                };
                _wpsdWindow.Closed += (_, _) => _wpsdWindow = null;
                _wpsdWindow.Show(this);
            }
            _wpsdWindow.Activate();
        };
    }

    private void HotspotChanged()
    {
        if (_hotspotHost != _settings.HotspotHost)
        {
            _hotspotHost = _settings.HotspotHost;
            // Not the old one's caller until the new one answers.
            _session.State.C4fmCallsign = _session.State.C4fmReflector = null;
        }
        _hotspot.Restart();
        _wpsdWindow?.Reload();
    }

    private void StopHotspot()
    {
        _wpsdWindow?.Close();
        _hotspot.Stop();
    }
}
