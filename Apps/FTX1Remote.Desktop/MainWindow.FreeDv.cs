using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.FreeDv;
using NAudio.Wave;

namespace FTX1Remote.Desktop;

/// Modes → FreeDV: the receiver, the sender on the PTT's microphone, and FreeDV Reporter.
public partial class MainWindow
{
    private FreeDvReceiver _freeDv = null!;
    private FreeDvRigLink _freeDvLink = null!;
    private FreeDvSender _freeDvSender = null!;
    private FreeDvReporter _freeDvReporter = null!;
    private FreeDvWindow? _freeDvWindow;

    internal FreeDvReceiver FreeDv => _freeDv;
    internal FreeDvSender FreeDvSender => _freeDvSender;
    internal FreeDvReporter FreeDvReporter => _freeDvReporter;
    internal FreeDvWindow? FreeDvWindow => _freeDvWindow;

    private void InitFreeDv(IMicrophone microphone)
    {
        Action<Action> post = work => Avalonia.Threading.Dispatcher.UIThread.Post(work);
        _freeDv = new FreeDvReceiver(post, _settings.FreeDv, _settings.Save, () => _audio.Speech,
            channel => channel == CwAudioChannel.WebSdr ? _sdrSource.FrequencyHz : null,
            label =>
            {
                Directory.CreateDirectory(Recordings.Directory);
                return Recordings.NewRecordingPath(label, DateTime.Now);
            },
            path => new WaveFileReader(path), AppLog.Write);
        _freeDvLink = new FreeDvRigLink(_session, () => (OpenTransmitAudio(), null))
        {
            OthersTransmit = () => _cwSender.IsKeying || _digiSender.IsTransmitting || _aprsTransmitter.IsTransmitting || _voice.IsActive,
        };
        _freeDvSender = new FreeDvSender(_freeDvLink, microphone, () => _settings.Callsign, post, _settings.FreeDv.TxLevelDb, AppLog.Write);
        _freeDvReporter = new FreeDvReporter(_settings.FreeDv, _settings.Save,
            $"FTX1Remote Linux {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}",
            () => (_settings.Callsign, _settings.GridSquare), AppLog.Write);

        _freeDvSender.StateChanged += _ =>
        {
            _freeDv.SetSenderActive(_freeDvSender.IsActive);
            _freeDvReporter.SetTransmitting(_freeDvSender.IsActive);
            SilenceForMicrophone();
            TellGuard();
            ShowTune();
        };
        // The radio's own sound of it is only a hiss.
        _freeDv.VoiceChanged += () => _audio.Replaced = _freeDv.IsReceivingVoice ? _freeDv.Channel : null;
        _sdrSource.AddConsumer("freedv", () => _freeDv.IsRunning && _freeDv.Channel == CwAudioChannel.WebSdr,
            (samples, rate) => _freeDv.Ingest(samples, rate, CwAudioChannel.WebSdr));
        _sdrSource.Changed += () =>
        {
            _freeDv.SetKiwiMode(_sdrSource.Mode);
            if (_freeDv.Channel == CwAudioChannel.WebSdr && !_sdrSource.IsActive)
            {
                _freeDv.AudioStopped();
            }
        };
        _freeDv.ChannelChanged += () =>
        {
            _sdrSource.Update();
            ReportFrequency();
        };
        // A public SDR isn't at this station.
        _freeDv.HeardLive += station =>
        {
            if (station.Channel != CwAudioChannel.WebSdr || _sdrSource.IsOwnKiwi)
            {
                _freeDvReporter.ReportHeard(station.Callsign, station.SnrDb);
            }
        };
    }

    private void ReportFrequency() => _freeDvReporter.SetFrequency((_freeDv.Channel == CwAudioChannel.WebSdr ? _sdrSource.FrequencyHz : null) ?? _freeDvLink.FrequencyHz(_freeDv.Channel));

    private void ShowFreeDv()
    {
        if (_freeDvWindow is null)
        {
            PushRigToModes();
            _freeDvWindow = new FreeDvWindow(_freeDv, _freeDvSender, _freeDvReporter, _settings, new FreeDvWindowLink
            {
                SingleReceive = () => _session.IsConnected ? _session.SingleReceive : null,
                BlockReason = () => _freeDvLink.TransmitBlock(false),
                ModSourceWarningAsync = _freeDvLink.ModSourceWarningAsync,
                TransmitMode = () => _freeDvLink.TransmitMode,
                ShowRecordings = ShowRecordings,
                LocalSdr = _sdrSource,
                TuneMain = _session.TuneToFreeDv,
            });
            _freeDvWindow.Closed += (_, _) =>
            {
                _freeDvWindow = null;
                _freeDvSender.Finish();   // closing is RX: the callsign still goes out
                _freeDv.Stop();
                _sdrSource.Update();
                _freeDvReporter.SetActive(false);
            };
            _freeDv.Start();
            _sdrSource.Update();
            _freeDvReporter.SetActive(true);
            _freeDvWindow.Show(this);
        }
        _freeDvWindow.Activate();
    }

    private void StopFreeDv()
    {
        _freeDvSender.Stop();
        _freeDvWindow?.Close();
        _freeDv.Dispose();
    }
}
