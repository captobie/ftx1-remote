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
    /// The window whose PTT is held.
    private Window? _pttFrom;
    /// This app's own Enable Transmit; the button shows the hub's while there is one.
    private bool _transmitEnabled;
    private bool _showingTransmitEnabled;
    private Func<ITxAudioLink> _openRemoteAudio = null!;

    internal VoicePtt Voice => _voice;

    private void InitTransmit(IMicrophone microphone, int port)
    {
        _microphones = microphone as IMicrophoneList;
        _session.Options.TransmitEnabled = () => _transmitEnabled;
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

        TransmitButton.IsCheckedChanged += async (_, _) =>
        {
            if (_showingTransmitEnabled)
            {
                return;
            }
            var on = TransmitButton.IsChecked == true;
            if (_session.Hub is not null)
            {
                _session.SetHubTransmitEnabled(on);
                ShowTransmit();   // as it is, if it couldn't be sent
                return;
            }
            _transmitEnabled = on;
            await _session.TransmitEnabledChangedAsync(on);
        };

        PttButton.PointerPressed += async (_, e) =>
        {
            if (_pttFrom is not null || !_session.IsConnected || !e.GetCurrentPoint(PttButton).Properties.IsLeftButtonPressed)
            {
                return;
            }
            e.Handled = true;
            // The release comes here even if it happens outside the window.
            e.Pointer.Capture(PttButton);
            await PressPttAsync(this);
        };
        PttButton.PointerReleased += (_, _) => ReleasePtt(this);
        PttButton.PointerCaptureLost += (_, _) => ReleasePtt(this);
        Deactivated += (_, _) => ReleasePtt(this);

        ShowTransmit();
    }

    /// It would hear the speakers.
    private void SilenceForMicrophone() => _audio.IsSilenced = _voice.IsActive || _freeDvSender.IsActive;

    /// Where a transmission's sound goes: the radio's computer, its sound card here, or
    /// the hub.
    private ITxAudioLink OpenTransmitAudio() => _isLocal ? _local.TransmitAudio.Open() : _isHub ? _session.OpenHubAudio() : _openRemoteAudio();

    private async Task PressPttAsync(Window from)
    {
        if (_pttFrom is not null || !_session.IsConnected)
        {
            return;
        }
        if (IsSending)
        {
            Say(Loc.S("digiLink.alreadyTransmitting"));
            return;
        }
        _pttFrom = from;
        Say("");
        await _voice.PressAsync();
    }

    /// Of that window's own press only: the other one may just have been clicked.
    private async void ReleasePtt(Window? from)
    {
        if (_pttFrom is not null && _pttFrom == from)
        {
            _pttFrom = null;
            await _voice.ReleaseAsync();
        }
    }

    private void ShowTransmit()
    {
        // It can be pressed while refused: letting go unkeys a transmission started
        // elsewhere (not with a hub).
        ShowPtt(PttButton, PttText, _session.IsConnected && (_session.PttHeld || _session.State.Ptt),
            _session.IsConnected ? _session.TransmitBlockReason(TransmitAction.PttOn) : Loc.S("common.notConnected"), Loc.S("mainWindow.holdToTransmit"));
        _showingTransmitEnabled = true;
        TransmitButton.IsChecked = _session.TransmitEnabled;
        _showingTransmitEnabled = false;
        ToolTip.SetTip(TransmitButton, EnableTransmitHelp(_session));
        ShowTune();
        _menu?.Refresh();   // MOX and ANT TUNE go by the same gate
    }

    /// Also when another window of this app starts or stops sending.
    private void ShowTune()
    {
        ShowTune(TuneButton, _session);
        _integrated?.ShowTransmit();
    }

    /// Red while the radio transmits, whoever keyed it; dimmed while PTT would be
    /// refused, with the reason.
    internal static void ShowPtt(Border button, TextBlock text, bool keyed, string? reason, string help)
    {
        button.Opacity = reason is null || keyed ? 1 : 0.4;
        button.Background = keyed ? Brushes.Red : PttIdle;
        text.Text = keyed ? "TRANSMITTING" : "PTT";
        if (keyed)
        {
            text.Foreground = Brushes.White;
        }
        else
        {
            text.ClearValue(TextBlock.ForegroundProperty);
        }
        ToolTip.SetTip(button, reason ?? help);
    }

    /// The button shows the hub's while there is one.
    internal static string EnableTransmitHelp(RigSession session) => session.Hub is not null
        ? Loc.F("desktopHub.transmitShared", Loc.S("mainWindow.enableTransmit")) : Loc.S("mainWindow.whenOffPTTAnd");

    internal static void ShowTune(Button button, RigSession session)
    {
        var reason = session.TuneBlockReason();
        button.Content = session.IsTuning ? $"TUNE {session.TuneSecondsLeft}" : "TUNE";
        button.Classes.Set("tuning", session.IsTuning);
        button.IsEnabled = session.IsTuning || reason is null;
        ToolTip.SetTip(button, session.IsTuning ? Loc.S("tune.helpStop")
            : reason ?? session.TuneMessage ?? Loc.F("tune.help", RigSession.TuneTimeoutSeconds));
    }
}
