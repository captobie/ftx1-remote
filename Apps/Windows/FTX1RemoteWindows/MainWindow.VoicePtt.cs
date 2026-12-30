using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;

namespace FTX1RemoteWindows;

/// The PTT button's microphone (and the Integrated View's): this PC's, through
/// VoicePtt, unless Settings → Audio says the radio's own.
public sealed partial class MainWindow
{
    private VoicePtt _voicePtt = null!;

    /// Called once from the constructor, once the players exist.
    private void InitVoicePtt()
    {
        _voicePtt = new VoicePtt(_session,
            new WasapiMicrophone(() => AppSettings.PttMicrophoneDeviceId, () => Loc.S("voicePtt.micNotConnected"), RefuseRigInput),
            PttUsesMicrophone, OpenTxSink);
        _voicePtt.Message += message => StatusText.Text = message;
        _voicePtt.ActiveChanged += () => _mainPlayer.IsSilenced = _subPlayer.IsSilenced = _voicePtt.IsActive;
    }

    /// In Local mode the audio needs the Transmit audio output: without one PTT only
    /// keys, as it always did, for a microphone plugged into the radio.
    private bool PttUsesMicrophone() => AppSettings.PttMicrophoneDeviceId != AppSettings.RadioMicrophone
        && (_connectedMode == ConnectionMode.Remote || AppSettings.TxAudioOutputDeviceId.Length > 0);

    /// Windows often makes the radio's own input the default recording device: what
    /// it receives would go straight out again.
    private string? RefuseRigInput(string microphone)
    {
        var rigInput = AppSettings.LocalAudioDeviceId;
        return _connectedMode == ConnectionMode.Local && (rigInput.Length > 0
                ? microphone == rigInput
                : LocalAudioCapture.IsSameAdapter(microphone, AppSettings.TxAudioOutputDeviceId))
            ? Loc.S("voicePtt.micIsRigInput")
            : null;
    }
}
