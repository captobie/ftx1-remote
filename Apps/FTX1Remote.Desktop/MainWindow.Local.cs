using Avalonia.Threading;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// What Local mode needs of this computer; the tests bring their own.
public sealed record LocalParts(LocalRigctld Rigctld, Func<Action<float[], float[]>, IAudioSource> OpenReceiveAudio, LocalRadioOutput TransmitAudio)
{
    public static LocalParts Real(DesktopSettings settings) => new(
        new LocalRigctld(new LocalRigctld.Options
        {
            Port = () => settings.RadioPort,
            BaudRate = () => settings.BaudRate,
            Program = Environment.ProcessPath ?? "",
        }),
        samples => new LocalRadioInput(samples),
        new LocalRadioOutput(new AlsaOutput(forRadio: true), LocalRadioAudio.Device));
}

/// Local mode: the radio's USB on this computer. The rest of the window only sees
/// another rigctld and another source of audio.
public partial class MainWindow
{
    private readonly LocalParts _local;
    /// The mode of the connection there is, or was last.
    private bool _isLocal;
    private bool _isHub;
    /// Ahead of drawing, so a busy window isn't taken for a hung one.
    private readonly DispatcherTimer _guardTimer = new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(500) };

    /// Not a translation: what the radio is, and where.
    private string RadioPlace => _isLocal ? "FTX-1 (USB)" : _connection.Host;

    private void InitLocal()
    {
        _guardTimer.Tick += (_, _) => TellGuard();
        _session.Changed += change =>
        {
            if (change == RigChange.Transmit)
            {
                TellGuard();
            }
        };
        _connection.Changed += () => _guardTimer.IsEnabled = _isLocal && _connection.State != RigConnectionState.Disconnected;
    }

    private void TellGuard()
    {
        if (_guardTimer.IsEnabled)
        {
            _local.Rigctld.Report(_session.PttHeld || _session.IsTuning || _session.State.MoxEnabled == true || IsSending);
        }
    }

    private void ShowHost()
    {
        var needed = _connection is null || _connection.State == RigConnectionState.Disconnected
            ? _settings.Connection != RadioConnection.Local : !_isLocal;
        HostBox.IsVisible = needed;
        HostLabel.IsVisible = needed && _wide;
    }
}
