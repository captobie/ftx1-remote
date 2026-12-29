using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;
using FTX1RemoteWindows.Settings;

namespace FTX1RemoteWindows;

/// The iPad's Desktop hub (Apps/Windows/README.md, "Desktop hub for the
/// iPad"): Core's HubHost does the work, around this window's RigSession. Here
/// is what only the window knows: the saved settings, where transmit audio
/// goes and the APRS tags.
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
            DropsTransmitAudio = () => _freeDvSender.IsActive,
            AprsTags = HubAprs,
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

    /// Matches the hub to the saved setting.
    private async Task ApplyHubSettingAsync()
    {
        if (AppSettings.HubEnabled && !_hub.Server.IsListening)
        {
            await _hub.StartAsync();
        }
        else if (!AppSettings.HubEnabled && _hub.Server.IsListening)
        {
            await _hub.StopAsync("hub turned off");
        }
    }

    /// Whether this app's audio is running — Settings → Mobile says so when
    /// not: in Remote mode this app is the Pi's one audio client, so the iPad
    /// then hears nothing.
    internal bool HubAudioRunning => _audioSource is not null;

    /// The APRS tags as this window's own VFO boxes show them.
    private HubAprsTags HubAprs()
    {
        var now = DateTime.UtcNow;
        string? Heard((string Callsign, DateTime At)? heard) =>
            heard is { } h && now - h.At < AprsCallsignShownFor ? h.Callsign : null;
        return new HubAprsTags(
            Main: AppSettings.IsAprsActive(IsConnected ? _lastState.FrequencyHz : null),
            MainCallsign: Heard(_aprsMainLastHeard),
            Sub: AppSettings.IsAprsActive(IsConnected ? _lastState.SecondaryFrequencyHz : null),
            SubCallsign: Heard(_aprsSubLastHeard));
    }

    /// Where a transmission's audio goes, opened on its first frame: the Pi
    /// in Remote mode, the Transmit audio output in Local mode (never the
    /// default output). Null (logged) when there's nowhere to send it.
    private ITxAudioSink? OpenHubTxSink()
    {
        if (_connectedMode == ConnectionMode.Remote)
        {
            var remote = new RemoteTxAudioClient(_connectedHost);
            remote.Start();
            AppLog.Write($"hub: transmit audio → Pi {_connectedHost}:{RemoteTxAudioClient.DefaultPort}");
            return remote;
        }
        var local = LocalTxAudioPlayer.Open(AppSettings.TxAudioOutputDeviceId, AppSettings.TxAudioOutputDeviceName, out var error);
        if (local is null)
        {
            AppLog.Write($"hub: transmit audio dropped: {error}");
        }
        return local;
    }
}
