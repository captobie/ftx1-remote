using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1Remote.Desktop.CwKeying;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1Remote.Desktop;

/// The main window. Draws what RigSession and RigConnection say, and calls them;
/// everything here runs on the UI thread, which is also the session's.
public partial class MainWindow : Window
{
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(3);

    private readonly DesktopSettings _settings;
    private readonly int _port;
    private readonly RigSession _session;
    private readonly RigConnection _connection;
    private bool _closing;
    private bool _mayClose;

    /// For the XAML previewer.
    public MainWindow() : this(new DesktopSettings()) { }

    /// The tests pass their fake rigctld's port, and their own audio.
    public MainWindow(DesktopSettings settings, int port = RigConnection.DefaultPort, TimeSpan? retry = null,
        IAudioOutput? output = null, int audioPort = RemoteAudioStreamClient.DefaultPort,
        IMicrophone? microphone = null, int txAudioPort = RemoteTxAudioClient.DefaultPort, CwKeyParts? key = null,
        string? dataFolder = null, LocalParts? local = null)
    {
        _settings = settings;
        _port = port;
        _local = local ?? LocalParts.Real(settings);
        InitializeComponent();
        Width = Math.Max(MinWidth, settings.WindowWidth);
        Height = Math.Max(MinHeight, settings.WindowHeight);
        _session = new RigSession(new RigSessionOptions(), settings.AudioChannelsSwapped);
        InitRig();
        InitAudio(output ?? new AlsaOutput(), audioPort);
        InitTransmit(microphone ?? new AlsaMicrophone(() => _settings.MicrophoneDevice), txAudioPort);
        InitRecorder(dataFolder ?? DesktopFolders.Data);
        InitLogbook(dataFolder ?? DesktopFolders.Data);
        InitModes();
        InitAprs(dataFolder ?? DesktopFolders.Data);
        InitMenu();
        InitMemory(dataFolder ?? DesktopFolders.Data);
        InitProfiles(dataFolder ?? DesktopFolders.Data);
        InitHotspot();
        InitSdr();
        InitIntegrated();
        InitSettings();
        InitCwKey(key ?? CwKeyParts.Real());
        _connection = new RigConnection(_session, retry);
        _connection.Changed += ShowConnection;
        _connection.Changed += FollowConnection;
        _connection.Changed += PushRigToModes;
        _connection.Changed += StopSendingUnlessConnected;
        _connection.Changed += PushRigToWavelog;
        HostBox.Text = settings.Host;
        HostBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _connection.State == RigConnectionState.Disconnected)
            {
                e.Handled = true;
                Connect();
            }
        };
        ConnectButton.Click += async (_, _) =>
        {
            if (_connection.State == RigConnectionState.Disconnected)
            {
                Connect();
                return;
            }
            ConnectButton.IsEnabled = false;
            await _connection.StopAsync();
            ConnectButton.IsEnabled = true;
        };
        Closing += OnClosing;
        Say("");
        ShowConnection();
        StartCwKey();
        InitLocal();
    }

    internal RigSession Session => _session;
    internal RigConnection Connection => _connection;
    /// The tests have their own.
    internal int HubPort { get; set; } = HubServer.Port;

    private void Connect()
    {
        _isLocal = _settings.Connection == RadioConnection.Local;
        _isHub = _settings.Connection == RadioConnection.Hub;
        _session.Options.OpenTuneLink = _isLocal ? null : OpenTransmitAudio;
        if (_isLocal)
        {
            _connection.Start("127.0.0.1", _port, _local.Rigctld);
            return;
        }
        var host = (HostBox.Text ?? "").Trim();
        if (host.Length == 0)
        {
            ShowProblem(Loc.S("connection.setTheHost"), "");
            HostBox.Focus();
            return;
        }
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            ShowProblem(Loc.F("settings.xIsntAHostName", host), "");
            HostBox.Focus();
            return;
        }
        HostBox.Text = host;
        if (host != _settings.Host)
        {
            _settings.Host = host;
            _settings.Save();
        }
        if (_isHub)
        {
            _connection.StartHub(host, HubPort);
            return;
        }
        _connection.Start(host, _port);
    }

    private void ShowConnection()
    {
        var state = _connection.State;
        var problem = _connection.Problem;
        ShowHost();
        HostBox.IsEnabled = state == RigConnectionState.Disconnected;
        ConnectButton.Content = Loc.S(state == RigConnectionState.Disconnected ? "common.connect" : "common.disconnect");
        StateText.Text = state switch
        {
            RigConnectionState.Disconnected => Loc.S("mainWindow.disconnected"),
            RigConnectionState.Connecting => Loc.F("connection.connectingToX", RadioPlace),
            _ => Loc.F("mainWindow.connectedToX", RadioPlace),
        };
        StateDot.Fill = (state, problem) switch
        {
            (RigConnectionState.Disconnected, _) => Brushes.Gray,
            (RigConnectionState.Connected, null) => Brushes.LimeGreen,
            (_, RigLinkProblem.HostNotFound or RigLinkProblem.HostUnreachable) => Brushes.Red,
            _ => Brushes.Orange,
        };
        var (text, advice) = Describe(problem);
        ShowProblem(text, advice);
    }

    private (string Text, string Advice) Describe(RigLinkProblem? problem)
    {
        var host = _connection.Host;
        if (_isLocal && problem is not (null or RigLinkProblem.WrongRadio))
        {
            return _connection.MendProblem is { } mend ? (mend, "")
                : problem == RigLinkProblem.Other ? (_connection.Detail, "")
                : problem == RigLinkProblem.ConnectionLost ? (Loc.S("connection.connectionLost"), "")
                : (Loc.S("desktopLocal.rigNotResponding"), Loc.S("desktopLocal.rigNotRespondingAdvice"));
        }
        return problem switch
        {
            RigLinkProblem.HostNotFound => (Loc.F("connection.hostNotFoundX", host), Loc.S("connection.hostNotFoundAdvice")),
            RigLinkProblem.HostUnreachable => (Loc.F("connection.hostUnreachableX", host), Loc.S("connection.hostUnreachableAdvice")),
            RigLinkProblem.RigctldNotRunning => (Loc.F("connection.rigctldNotRunningX", host), Loc.S("connection.rigctldNotRunningAdvice")),
            RigLinkProblem.HubNotRunning => (Loc.F("connection.hubNotRunningX", host), Loc.S("connection.hubNotRunningAdvice")),
            RigLinkProblem.HubRefused => (Loc.F("connection.hubRefusedX", host), Loc.S("connection.hubRefusedAdvice")),
            RigLinkProblem.WrongRadio => (Loc.F("connection.wrongRadioX", host, _connection.Detail), ""),
            RigLinkProblem.RigNotResponding => (Loc.F(_isHub ? "hubClient.rigNotRespondingX" : "connection.rigNotRespondingX", host),
                Loc.S(_isHub ? "hubClient.rigNotRespondingAdvice" : "connection.rigNotRespondingAdvice")),
            RigLinkProblem.ConnectionLost => (Loc.S("connection.connectionLost"), ""),
            RigLinkProblem.Other => (Loc.F("mainWindow.connectFailedX", _connection.Detail), ""),
            _ => ("", ""),
        };
    }

    private void ShowProblem(string text, string advice)
    {
        ProblemText.Text = text;
        ProblemText.IsVisible = text.Length > 0;
        AdviceText.Text = advice;
        AdviceText.IsVisible = advice.Length > 0;
    }

    /// Holds the window open until the radio is let go of: once the program has
    /// ended nothing can unkey it.
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_mayClose)
        {
            return;
        }
        e.Cancel = true;
        if (_closing)
        {
            return;
        }
        _closing = true;
        StopCwKey();   // unkeys
        // While the senders still count as transmitting, or it wouldn't wait for the unkey.
        _session.UnkeyBeforeDetach();
        StopModes();
        StopLogbook();
        StopMemory();
        StopSettingWindows();
        StopHotspot();
        StopSdr();
        StopRecorder();
        if (WindowState == WindowState.Normal && (Width != _settings.WindowWidth || Height != _settings.WindowHeight))
        {
            (_settings.WindowWidth, _settings.WindowHeight) = (Width, Height);
            _settings.Save();
        }
        try
        {
            await _connection.StopAsync().WaitAsync(CloseLimit);
        }
        catch (TimeoutException)
        {
            AppLog.Write("app: closing without waiting for the radio any longer");
        }
        SaveAudio();
        await _audio.StopAsync();
        _audio.Dispose();
        _local.TransmitAudio.Dispose();
        _session.Dispose();
        AppLog.Write("app: closed");
        _mayClose = true;
        Close();
    }
}
