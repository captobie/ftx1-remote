using Avalonia.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Digi;
using FTX1RemoteWindows.Services.Ft8;

namespace FTX1Remote.Desktop;

/// The Modes menu: the windows that decode and send a mode as sound. Each decodes only
/// while it is open.
public partial class MainWindow
{
    private CwReceiver _cw = null!;
    private CwSender _cwSender = null!;
    private CwWindow? _cwWindow;

    private DigiReceiver _digi = null!;
    private DigiSender _digiSender = null!;
    private DigiRigLink _digiLink = null!;
    private DigiWindow? _digiWindow;

    private PskReporterOptions _pskReporterOptions = null!;
    private PskReporterUploader _pskReporter = null!;
    private Ft8Receiver _ft8 = null!;
    private Ft8Receiver _ft4 = null!;
    private readonly Dictionary<Ft8Mode, Ft8Window> _ft8Windows = [];

    internal CwReceiver Cw => _cw;
    internal DigiReceiver Digi => _digi;
    internal DigiSender DigiSender => _digiSender;
    internal DigiWindow? DigiWindow => _digiWindow;
    internal PskReporterOptions PskReporterOptions => _pskReporterOptions;
    internal PskReporterUploader PskReporter => _pskReporter;
    internal CwSender CwSender => _cwSender;
    internal CwWindow? CwWindow => _cwWindow;

    private void InitModes()
    {
        _cw = new CwReceiver(new CwReceiverOptions { Settings = _settings.Cw, SaveSettings = _settings.Save });
        _cw.AttachLocalSdr(_sdrSource);
        _cwSender = new CwSender(new CwRigLink
        {
            Client = () => _session.CwKeyer,
            BlockReason = () => _digiSender.IsTransmitting || _freeDvSender.IsActive || _aprsTransmitter.IsTransmitting ? CwSendBlock.Transmitting : _session.CwSendBlockReason(),
            SpeedWpm = () => _session.IsConnected ? _session.State.CwSpeedWpm : null,
            Ptt = () => _session.State.Ptt,
            PitchHz = () => _session.State.CwPitchHz,
            BeforeKeyAsync = _session.StopMemoryScanBeforeTransmitAsync,
            Station = () => (_settings.Callsign, _settings.GridSquare),
            Settings = _settings.CwSend,
            SaveSettings = _settings.Save,
        });
        _cwSender.ActiveChanged += _cw.SetSenderActive;
        _cwSender.Changed += CwSenderChanged;
        _cwSender.Keying += chunk =>
        {
            if (chunk is null || _settings.CwSend.Monitor)
            {
                _audio.PlayKeying(chunk);
            }
        };
        _session.StopSenders += (_, reason) =>
        {
            _cwSender.Stop();
            if (_digiSender.IsTransmitting)
            {
                _digiSender.Stop(reason);
            }
            _freeDvSender.Stop(reason);
            _aprsTransmitter.StopAll(reason);
        };
        _session.Options.SenderTransmits = () => IsSending;
        _session.Options.KeyerReadsWanted = () => _cwWindow is not null || _cwKeyWindow is not null || _cwSender.IsSending;
        _session.Changed += change =>
        {
            if (change == RigChange.PollDone)
            {
                _cwSender.OnPtt(_session.State.Ptt);
            }
            PushRigToModes();
        };
        InitDigi();
        InitFt8();
        ModesButton.Flyout = ModesMenu();
    }

    /// Something of the Modes menu has the radio keyed.
    private bool IsSending => _cwSender.IsKeying || _digiSender.IsTransmitting || _freeDvSender.IsActive || _aprsTransmitter.IsTransmitting;

    private void InitDigi()
    {
        _digi = new DigiReceiver(new DigiReceiverOptions { Settings = _settings.Digi, SaveSettings = _settings.Save });
        _digi.AttachLocalSdr(_sdrSource);
        _digiLink = new DigiRigLink(_session, () => (OpenTransmitAudio(), null)) { OthersTransmit = () => _cwSender.IsKeying || _freeDvSender.IsActive || _aprsTransmitter.IsTransmitting || _voice.IsActive };
        _digiSender = new DigiSender(_digiLink, _digi, () => _settings.Callsign, () => _settings.GridSquare, _settings.Digi.TxLevelDb, AppLog.Write);
        _digiSender.Echo += _digi.AppendTransmitted;
        _digiSender.StateChanged += state =>
        {
            _digi.SetSenderActive(state != DigiSender.SenderState.Idle);
            TellGuard();
            ShowTune();
        };
    }

    private void ShowDigi()
    {
        if (_digiWindow is null)
        {
            PushRigToModes();
            _digiWindow = new DigiWindow(_digi, _digiSender, _digiLink, () => _session.IsConnected ? _session.SingleReceive : null,
                () => _session.LogTransmitter, _logbook, _settings);
            _digiWindow.Closed += (_, _) => _digiWindow = null;
            _digiWindow.Show(this);
        }
        _digiWindow.Activate();
    }

    private void InitFt8()
    {
        _pskReporterOptions = new PskReporterOptions
        {
            Settings = _settings.Ft8,
            SaveSettings = _settings.Save,
            Station = () => (_settings.Callsign, _settings.GridSquare),
            Software = $"FTX1Remote Linux {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}",
        };
        _pskReporter = new PskReporterUploader(_pskReporterOptions);
        (_ft8, _ft4) = (Receiver(Ft8Mode.Ft8), Receiver(Ft8Mode.Ft4));

        Ft8Receiver Receiver(Ft8Mode mode)
        {
            var store = new Ft8Store(mode, _settings.Ft8, _settings.Save, CwAudioChannel.Main, CwAudioChannel.Sub, CwAudioChannel.WebSdr);
            var receiver = new Ft8Receiver(store, _pskReporter, channel => channel switch
            {
                CwAudioChannel.Sub => _session.State.SecondaryFrequencyHz ?? 0,
                CwAudioChannel.WebSdr => _sdrSource.FrequencyHz ?? 0,
                _ => _session.State.FrequencyHz,
            })
            {
                // A public SDR isn't at this station.
                IsOurs = spot => spot.Channel != CwAudioChannel.WebSdr || _sdrSource.IsOwnKiwi,
            };
            store.ChannelChanged += _ => _sdrSource.Update();
            _sdrSource.AddConsumer(mode.Name().ToLowerInvariant(), () => store.IsRunning && store.Channel == CwAudioChannel.WebSdr,
                (samples, rate) => receiver.Coordinator.Ingest(samples, rate, CwAudioChannel.WebSdr));
            return receiver;
        }
    }

    internal MenuFlyout ModesMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var (name, show) in new (string, Action)[] { ("CW", ShowCw), ("RTTY/PSK", ShowDigi), ("FT8", () => ShowFt8(_ft8)), ("FT4", () => ShowFt8(_ft4)), ("FreeDV", ShowFreeDv) })
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => show();
            menu.Items.Add(item);
        }
        menu.Items.Add(AprsMenu());
        return menu;
    }

    private void PushRigToModes()
    {
        var state = _session.State;
        _cw.RigInfoChanged(_session.IsConnected
            ? new CwRigInfo(_session.PttHeld || state.Ptt, state.CwPitchHz,
                state.MainIsC4fm == true ? null : state.Mode, state.SubIsC4fm == true ? null : state.SubMode)
            : default);
        _digi.RigInfoChanged(_session.IsConnected
            ? new DigiRigInfo(_session.PttHeld || state.Ptt, state.MainIsC4fm == true ? null : state.Mode, state.SubIsC4fm == true ? null : state.SubMode)
            : default);
        _freeDv.RigInfoChanged(_freeDvLink.RigInfo);
        ReportFrequency();
        _pskReporter.NotePtt(_session.IsConnected && (_session.PttHeld || state.Ptt));
    }

    private void IngestModes(float[] main, float[] sub, int rate)
    {
        _cw.Ingest(main, sub, rate);
        _digi.Ingest(main, sub, rate);
        _freeDv.Ingest(main, sub, rate);
        _ft8.Ingest(main, sub, rate);
        _ft4.Ingest(main, sub, rate);
        _aprs.Feed(main, sub, rate);
    }

    private void ShowFt8(Ft8Receiver receiver)
    {
        var mode = receiver.Store.Mode;
        if (!_ft8Windows.TryGetValue(mode, out var window))
        {
            window = _ft8Windows[mode] = new Ft8Window(receiver.Store, _pskReporter, () => _settings.Callsign, Rig, _sdrSource);
            window.Closed += (_, _) =>
            {
                _ft8Windows.Remove(mode);
                receiver.Stop();
                _sdrSource.Update();
            };
            receiver.Start();
            _sdrSource.Update();
            window.Show(this);
        }
        window.Activate();

        Ft8RigInfo Rig()
        {
            var (connected, state) = (_session.IsConnected, _session.State);
            return new Ft8RigInfo(_audio.IsStreaming, connected ? _session.SingleReceive : null,
                connected && state.MainIsC4fm != true ? state.Mode : null, connected && state.SubIsC4fm != true ? state.SubMode : null);
        }
    }

    internal Ft8Window? Ft8Window(Ft8Mode mode) => _ft8Windows.GetValueOrDefault(mode);

    private bool _cwWasKeying;

    private void CwSenderChanged()
    {
        if (_cwSender.IsKeying != _cwWasKeying)
        {
            _cwWasKeying = _cwSender.IsKeying;
            TellGuard();
            ShowTune();
        }
    }

    /// Nothing waits for the radio to come back: it would start sending by itself.
    private void StopSendingUnlessConnected()
    {
        if (_connection.State != RigConnectionState.Connected)
        {
            _cwSender.Stop();
            _cwSender.OnConnected();
            if (_digiSender.IsTransmitting)
            {
                _digiSender.Stop(Loc.S("digiLink.notConnected"));
            }
            _freeDvSender.Stop(Loc.S("digiLink.notConnected"));
            _aprsTransmitter.StopAll(Loc.S("digiLink.notConnected"));
        }
    }

    private void ShowCw()
    {
        if (_cwWindow is null)
        {
            PushRigToModes();
            _cwWindow = new CwWindow(_cw, () => _session.IsConnected ? _session.SingleReceive : null, _cwSender, _logbook, _settings, new CwSendLink
            {
                BreakIn = () => _session.IsConnected ? _session.State.BreakIn : null,
                SetBreakIn = _session.Menu.SetBreakIn,
                SetSpeed = _session.Menu.SetCwSpeed,
                StopMonitor = () => _audio.PlayKeying(null),
                Transmitter = () => _session.LogTransmitter,
            });
            _cwWindow.Closed += (_, _) => _cwWindow = null;
            _cwWindow.Show(this);
            // The pitch now rather than at the next slow poll.
            if (_session.Client is { } client)
            {
                _ = _session.Menu.RefreshKeyerAsync(client);
            }
        }
        _cwWindow.Activate();
    }

    private void StopModes()
    {
        _cwSender.Stop();   // the stop goes out before the link closes
        _digiSender.Stop();
        _digiWindow?.Close();
        _digi.Dispose();
        StopFreeDv();
        StopAprs();
        _cwWindow?.Close();
        _cw.Dispose();
        foreach (var window in _ft8Windows.Values.ToList())
        {
            window.Close();
        }
        _pskReporter.Dispose();
        _ft8.Dispose();
        _ft4.Dispose();
    }
}
