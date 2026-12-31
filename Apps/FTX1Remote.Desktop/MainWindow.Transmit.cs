using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1Remote.Desktop;

/// Enable Transmit, and PTT with this computer's
/// microphone. The rules are Core's (TransmitGate, VoicePtt).
public partial class MainWindow
{
    private static readonly IBrush PttIdle = new SolidColorBrush(Color.Parse("#40808080"));

    private VoicePtt _voice = null!;
    private IMicrophoneList? _microphones;
    private bool _pttPressed;
    private Func<ITxAudioLink> _openRemoteAudio = null!;

    internal VoicePtt Voice => _voice;

    private void InitTransmit(IMicrophone microphone, int port)
    {
        _microphones = microphone as IMicrophoneList;
        _session.Options.TransmitEnabled = () => TransmitButton.IsChecked == true;
        RemoteTxAudioClient OpenLink()
        {
            var link = new RemoteTxAudioClient(_connection.Host, port);
            link.Start();
            return link;
        }
        _voice = new VoicePtt(_session, microphone, () => true, () => (OpenTransmitAudio(), null));
        _openRemoteAudio = OpenLink;
        TuneButton.Click += async (_, _) => await _session.ToggleTuneAsync();
        _voice.Message += Say;
        _voice.ActiveChanged += SilenceForMicrophone;
        InitFreeDv(microphone);

        TransmitButton.IsCheckedChanged += async (_, _) => await _session.TransmitEnabledChangedAsync(TransmitButton.IsChecked == true);

        PttButton.PointerPressed += async (_, e) =>
        {
            if (_pttPressed || !_session.IsConnected || !e.GetCurrentPoint(PttButton).Properties.IsLeftButtonPressed)
            {
                return;
            }
            e.Handled = true;
            if (IsSending)
            {
                Say(Loc.S("digiLink.alreadyTransmitting"));
                return;
            }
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

    /// It would hear the speakers.
    private void SilenceForMicrophone() => _audio.IsSilenced = _voice.IsActive || _freeDvSender.IsActive;

    /// Where a transmission's sound goes: the radio's computer, or its sound card here.
    private ITxAudioLink OpenTransmitAudio() => _isLocal ? _local.TransmitAudio.Open() : _openRemoteAudio();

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
        TransmitButton.IsEnabled = _session.HubReceivesOnly is null;
        ShowTune();
        _menu?.Refresh();   // MOX and ANT TUNE go by the same gate
        ToolTip.SetTip(PttButton, reason ?? Loc.S("mainWindow.holdToTransmit"));
    }

    private void ShowTune()
    {
        var reason = _session.TuneBlockReason();
        TuneButton.Content = _session.IsTuning ? $"TUNE {_session.TuneSecondsLeft}" : "TUNE";
        TuneButton.Classes.Set("tuning", _session.IsTuning);
        TuneButton.IsEnabled = _session.IsTuning || reason is null;
        ToolTip.SetTip(TuneButton, _session.IsTuning ? Loc.S("tune.helpStop")
            : reason ?? _session.TuneMessage ?? Loc.F("tune.help", RigSession.TuneTimeoutSeconds));
    }
}
