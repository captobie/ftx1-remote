using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// Enable Transmit, and PTT with this computer's
/// microphone. The rules are Core's (TransmitGate, VoicePtt).
public partial class MainWindow
{
    private static readonly IBrush PttIdle = new SolidColorBrush(Color.Parse("#40808080"));

    private VoicePtt _voice = null!;
    private IMicrophoneList? _microphones;
    private bool _pttPressed;

    internal VoicePtt Voice => _voice;

    private void InitTransmit(IMicrophone microphone, int port)
    {
        _microphones = microphone as IMicrophoneList;
        _session.Options.TransmitEnabled = () => TransmitButton.IsChecked == true;
        _voice = new VoicePtt(_session, microphone, () => true, () =>
        {
            var link = new RemoteTxAudioClient(_connection.Host, port);
            link.Start();
            return (link, null);
        });
        _voice.Message += Say;
        _voice.ActiveChanged += () => _audio.IsSilenced = _voice.IsActive;

        TransmitButton.IsCheckedChanged += async (_, _) => await _session.TransmitEnabledChangedAsync(TransmitButton.IsChecked == true);

        PttButton.PointerPressed += async (_, e) =>
        {
            if (_pttPressed || !_session.IsConnected || !e.GetCurrentPoint(PttButton).Properties.IsLeftButtonPressed)
            {
                return;
            }
            e.Handled = true;
            // The release comes here even if it happens outside the window.
            e.Pointer.Capture(PttButton);
            _pttPressed = true;
            Say("");
            await _voice.PressAsync();
        };
        PttButton.PointerReleased += (_, _) => ReleasePtt();
        PttButton.PointerCaptureLost += (_, _) => ReleasePtt();
        Deactivated += (_, _) => ReleasePtt();

        ShowTransmit();
    }

    private async void ReleasePtt()
    {
        if (_pttPressed)
        {
            _pttPressed = false;
            await _voice.ReleaseAsync();
        }
    }

    /// Red while the radio transmits, whoever keyed it; dimmed while PTT would be
    /// refused, with the reason. It can still be pressed then: letting go unkeys a
    /// transmission started elsewhere.
    private void ShowTransmit()
    {
        var keyed = _session.IsConnected && (_session.PttHeld || _session.State.Ptt);
        var reason = _session.IsConnected ? _session.TransmitBlockReason(TransmitAction.PttOn) : Loc.S("common.notConnected");
        PttButton.Opacity = reason is null || keyed ? 1 : 0.4;
        PttButton.Background = keyed ? Brushes.Red : PttIdle;
        PttText.Text = keyed ? "TRANSMITTING" : "PTT";
        if (keyed)
        {
            PttText.Foreground = Brushes.White;
        }
        else
        {
            PttText.ClearValue(TextBlock.ForegroundProperty);
        }
        _menu?.Refresh();   // MOX and ANT TUNE go by the same gate
        ToolTip.SetTip(PttButton, reason ?? Loc.S("mainWindow.holdToTransmit"));
    }
}
