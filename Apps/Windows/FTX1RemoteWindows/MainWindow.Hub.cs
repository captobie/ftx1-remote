using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.CwKey;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Settings;

namespace FTX1RemoteWindows;

/// The iPad's Desktop hub (Apps/Windows/README.md, "Desktop hub for the
/// iPad"): Core's HubHost does the work, around this window's RigSession. Here
/// is what only the window knows: the saved settings and where transmit audio
/// goes.
///
/// The hub runs whenever Settings → Mobile allows it, connected to the rig or
/// not.
public sealed partial class MainWindow
{
    private readonly HubHost _hub;

    private HubHost CreateHub()
    {
        var hub = new HubHost(_session, CreateHubServer(), _memoryListStore, _aprsStore, new HubHostOptions
        {
            SetTransmitEnabledAsync = SetTransmitEnabledAsync,
            OpenTransmitSink = OpenHubTxSink,
            DropsTransmitAudio = () => _freeDvSender.IsActive || _voicePtt.IsActive,
            AprsTags = () => _aprsReceiver.Tags,
            CwKeyingService = () => _connectedMode == ConnectionMode.Remote
                ? (AppSettings.PiHost, CwRemoteKeyingDriver.DefaultPort) : null,
        });
        hub.Message += message => StatusText.Text = message;
        return hub;
    }

    /// Debug builds: FTX1REMOTE_HUB_PORT gives the hub another port, on
    /// loopback only, so RigRecorder (the test project) can run several copies
    /// of the app at once.
    private static HubServer CreateHubServer()
    {
#if DEBUG
        if (int.TryParse(Environment.GetEnvironmentVariable("FTX1REMOTE_HUB_PORT"), out var port))
        {
            return new HubServer(port, loopbackOnly: true);
        }
#endif
        return new HubServer();
    }

    /// Not while the connection is another hub: a hub has one radio of its own.
    private static bool HubWanted => AppSettings.HubEnabled && AppSettings.ConnectionMode != ConnectionMode.Hub;

    /// Matches the hub to the saved setting.
    private async Task ApplyHubSettingAsync()
    {
        if (HubWanted && !_hub.Server.IsListening)
        {
            await _hub.StartAsync();
        }
        else if (!HubWanted && _hub.Server.IsListening)
        {
            await _hub.StopAsync("hub turned off");
        }
    }

    /// Whether this app's audio is running — Settings → Mobile says so when
    /// not: in Remote mode this app is the Pi's one audio client, so the iPad
    /// then hears nothing.
    internal bool HubAudioRunning => _audioSource is not null;

    /// Where a transmission's audio goes, opened on its first frame: the Pi
    /// in Remote mode, the hub in Hub mode, the Transmit audio output in Local mode
    /// (never the default output). Null (logged) when there's nowhere to send it.
    private ITxAudioSink? OpenHubTxSink()
    {
        var (sink, error) = OpenTxSink();
        if (sink is null)
        {
            AppLog.Write($"tx-audio: dropped: {error}");
        }
        return sink;
    }

    private (ITxAudioSink? Sink, string? Error) OpenTxSink()
    {
        if (_session.Hub is not null)
        {
            return (_session.OpenHubAudio(), null);
        }
        if (_connectedMode == ConnectionMode.Remote)
        {
            var remote = new RemoteTxAudioClient(_connectedHost);
            remote.Start();
            AppLog.Write($"tx-audio: → Pi {_connectedHost}:{RemoteTxAudioClient.DefaultPort}");
            return (remote, null);
        }
        var local = LocalTxAudioPlayer.Open(AppSettings.TxAudioOutputDeviceId, AppSettings.TxAudioOutputDeviceName, out var error);
        return (local, error);
    }
}
