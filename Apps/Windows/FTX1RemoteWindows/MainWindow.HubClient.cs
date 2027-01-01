using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Settings;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FTX1RemoteWindows;

/// Hub mode: this app as a client of another hub (ftx1-hub, this app on another PC, a
/// Mac), as the iPad is. Core's RigConnection keeps the link, and the session's own
/// methods send the hub's commands; here is what the window shows of it. Remote and
/// Local don't come through here.
public sealed partial class MainWindow
{
    private readonly RigConnection _hubConnection;
    /// The session is attached and the window has been told.
    private bool _hubAttached;
    /// What this file put into the status line, so it takes back only that.
    private string _hubAdvice = "";

    /// Connected to a hub, or trying to.
    private bool HubConnectionRuns => _hubConnection.State != RigConnectionState.Disconnected;

    /// Debug builds: FTX1REMOTE_HUB_CLIENT_PORT is the port of a stand-in hub.
    private static int HubClientPort
    {
        get
        {
#if DEBUG
            if (int.TryParse(Environment.GetEnvironmentVariable("FTX1REMOTE_HUB_CLIENT_PORT"), out var port))
            {
                return port;
            }
#endif
            return HubServer.Port;
        }
    }

    private RigConnection CreateHubConnection()
    {
        var connection = new RigConnection(_session);
        connection.Changed += ShowHubConnection;
        _session.HubListsChanged += () =>
        {
            _memoryListStore.ShowHubs(_session.HubMemoryList);
            _aprsStore.ShowHubs(_session.HubAprsList);
            UpdateMemoryDisplay();
        };
        return connection;
    }

    private void ConnectToHub()
    {
        var host = AppSettings.HubHost;
        if (host.Length == 0)
        {
            StatusText.Text = Loc.S("mainWindow.setTheHub");
            return;
        }
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            StatusText.Text = Loc.F("settings.xIsntAHostName", host);
            return;
        }
        StatusText.Text = "";
        _connectedMode = ConnectionMode.Hub;
        _connectedHost = host;
        // The hub unkeys a transmission without sound, TUNE's carrier too.
        _session.Options.OpenTuneLink = _session.OpenHubAudio;
        _hubConnection.StartHub(host, HubClientPort);
    }

    private async Task DisconnectFromHubAsync()
    {
        ConnectButton.IsEnabled = false;
        try
        {
            _pttPointerDown = false;
            _hubAttached = false;
            var stopping = _hubConnection.StopAsync();   // unkeys and detaches at once
            _session.Options.OpenTuneLink = null;
            await StopAudioAsync();
            ShowSessionEnded();
            ShowHubConnection();
            await stopping;
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void ShowHubConnection()
    {
        // The connection also reports a Remote or Local session's link.
        if (_connectedMode != ConnectionMode.Hub || (!HubConnectionRuns && IsConnected))
        {
            return;
        }
        var state = _hubConnection.State;
        ConnectButton.Content = Loc.S(HubConnectionRuns ? "common.disconnect" : "common.connect");
        if (state == RigConnectionState.Connected && !_hubAttached)
        {
            _hubAttached = true;
            _cwSender.OnConnected();
            _scope.SetActive(true);
            if (AudioSwitch.IsOn)
            {
                StartAudio();
            }
            else
            {
                UpdateAudioStatus();
            }
        }

        var (text, advice) = DescribeHubProblem(_hubConnection.Problem);
        if (state == RigConnectionState.Disconnected)
        {
            ShowDisconnected();
        }
        else
        {
            ConnectionStateText.Text = text.Length > 0 ? text
                : Loc.F(state == RigConnectionState.Connecting ? "connection.connectingToX" : "mainWindow.connectedToX", $"{_hubConnection.Host}:{HubClientPort}");
            ConnectionStateText.Foreground = new SolidColorBrush(_hubConnection.Problem switch
            {
                RigLinkProblem.HostNotFound or RigLinkProblem.HostUnreachable => Colors.Red,
                null when state == RigConnectionState.Connected => Colors.Green,
                _ => Colors.Orange,
            });
        }
        ToolTipService.SetToolTip(ConnectionStateText, advice.Length > 0 ? advice : null);
        if (advice != _hubAdvice)
        {
            if (advice.Length > 0 || StatusText.Text == _hubAdvice)
            {
                StatusText.Text = advice;
            }
            _hubAdvice = advice;
        }
        ShowAudioSwap();
        ShowTransmitEnabled();
        ShowAprsLink();
        PushRigStateToCw();
    }

    private (string Text, string Advice) DescribeHubProblem(RigLinkProblem? problem)
    {
        var host = _hubConnection.Host;
        return problem switch
        {
            null => ("", ""),
            RigLinkProblem.HostNotFound => (Loc.F("connection.hostNotFoundX", host), Loc.S("connection.hostNotFoundAdvice")),
            RigLinkProblem.HostUnreachable => (Loc.F("connection.hostUnreachableX", host), Loc.S("connection.hostUnreachableAdvice")),
            RigLinkProblem.HubNotRunning => (Loc.F("connection.hubNotRunningX", host), Loc.S("connection.hubNotRunningAdvice")),
            RigLinkProblem.HubRefused => (Loc.F("connection.hubRefusedX", host), Loc.S("connection.hubRefusedAdvice")),
            RigLinkProblem.RigNotResponding => (Loc.F("hubClient.rigNotRespondingX", host), Loc.S("hubClient.rigNotRespondingAdvice")),
            RigLinkProblem.ConnectionLost => (Loc.S("mainWindow.connectionLostReconnecting"), ""),
            _ => (Loc.F("mainWindow.connectFailedX", _hubConnection.Detail), ""),
        };
    }

    /// Which channel plays as MAIN: this app's own tracking, or the hub's (greyed when
    /// it doesn't say).
    private void ShowAudioSwap()
    {
        var swapped = _session.AudioSwapped;
        AudioSwapToggle.IsChecked = swapped == true;
        AudioSwapToggle.IsEnabled = swapped is not null;
        ToolTipService.SetToolTip(AudioSwapToggle, Loc.S(swapped == true ? "mainWindow.audioChannelsAreSwapped" : "mainWindow.swapWhichAudioChannel"));
    }

    /// The switch shows the hub's while there is one; this app's own is kept.
    private void ShowTransmitEnabled()
    {
        // Its Toggled handler finds nothing changed.
        TransmitEnabledSwitch.IsOn = _session.TransmitEnabled;
        ToolTipService.SetToolTip(TransmitEnabledSwitch, _session.Hub is null ? Loc.S("mainWindow.whenOffPTTAnd")
            : Loc.F("desktopHub.transmitShared", Loc.S("mainWindow.enableTransmit")));
    }

    /// APRS is the hub's then: its lists, and nothing sent from here.
    private void ShowAprsLink()
    {
        var throughHub = _session.Hub is not null;
        foreach (var window in _aprsWindows.Values)
        {
            window.ThroughHub = throughHub;
        }
        if (_aprsMapWindow is { } map)
        {
            map.ThroughHub = throughHub;
        }
        AprsBeaconNowMenuItem.IsEnabled = !throughHub;
    }

    /// The window is closing: what was sent last, an unkey perhaps, gets a moment to go
    /// out. Not on this thread, which waits for it.
    private void CloseHubConnection()
    {
        if (_session.Hub is { } hub)
        {
            Task.Run(hub.StopAsync).Wait(TimeSpan.FromSeconds(1.5));
        }
    }
}
