using FTX1RemoteWindows.Controls;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.Ft8;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

/// Tools → FT8 / FT4 (Controls/Ft8Window.cs, decoding in
/// Services/Ft8/Ft8DecodeCoordinator.cs over the native ft8_lib): the Mac's
/// HubService wiring for the two coordinators, stores and the PSK Reporter
/// uploader. Decoding runs only while a mode's window is open, and both can be
/// open at once; the spots outlive the window (like the Mac's stores) so a
/// reopened window shows the session so far.
public sealed partial class MainWindow
{
    private Ft8Receiver _ft8 = null!;
    private Ft8Receiver _ft4 = null!;
    private PskReporterUploader _pskReporter = null!;
    private Ft8Window? _ft8Window;
    private Ft8Window? _ft4Window;

    // SDR source, web page: one capture of the SDR window's page audio shared
    // by both windows and FreeDV (the RTTY/PSK and CW receivers each own
    // theirs), running while any of them decodes with SDR picked and the SDR
    // window isn't showing a native Kiwi session (that one comes through
    // _localSdrSource instead).
    private WebSdrAudioTap? _ft8WebSdrTap;
    private DispatcherQueueTimer? _ft8WebSdrTimer;
    private WebSdrTapPhase _ft8WebSdrPhase = WebSdrTapPhase.Stopped;
    private string? _ft8WebSdrFailure;

    /// Called once from the constructor.
    private void InitFt8()
    {
        var options = new PskReporterOptions
        {
            Settings = AppSettings.Ft8,
            SaveSettings = AppSettings.SaveFt8,
            Station = () => (AppSettings.Callsign, AppSettings.GridSquare),
            Software = $"FTX1Remote Windows {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?"}",
        };
#if DEBUG
        if (Environment.GetEnvironmentVariable("FTX1REMOTE_PSKREPORTER_HOST") is { Length: > 0 } host)
        {
            options.Host = host;
        }
#endif
        _pskReporter = new PskReporterUploader(options);
        _ft8 = MakeFt8Receiver(Ft8Mode.Ft8);
        _ft4 = MakeFt8Receiver(Ft8Mode.Ft4);
        // A native session starting or ending moves the SDR source between
        // the page capture and the Kiwi's own frames.
        var nativeActive = false;
        _localSdrSource.Changed += () =>
        {
            if (nativeActive != _localSdrSource.IsActive)
            {
                nativeActive = _localSdrSource.IsActive;
                UpdateFt8WebSdrTap();
            }
        };
    }

    private bool Ft8WantsWebSdr => !_localSdrSource.IsActive && (
        (_ft8.Store.IsRunning && _ft8.Store.Channel == CwAudioChannel.WebSdr)
        || (_ft4.Store.IsRunning && _ft4.Store.Channel == CwAudioChannel.WebSdr)
        || (_freeDvReceiver.IsRunning && _freeDvReceiver.Channel == CwAudioChannel.WebSdr));

    /// Starts or stops the WebSDR capture to match what the windows want.
    private void UpdateFt8WebSdrTap()
    {
        if (Ft8WantsWebSdr)
        {
            _ft8WebSdrTap ??= new WebSdrAudioTap(
                (samples, rate) =>
                {
                    // Capture thread; each coordinator drops it unless its window picked WebSDR.
                    _ft8.Coordinator.Ingest(samples, rate, CwAudioChannel.WebSdr);
                    _ft4.Coordinator.Ingest(samples, rate, CwAudioChannel.WebSdr);
                    _freeDvReceiver.Ingest(samples, rate, CwAudioChannel.WebSdr);
                },
                (phase, detail) => DispatcherQueue.TryEnqueue(() =>
                {
                    _ft8WebSdrPhase = phase;
                    _ft8WebSdrFailure = detail;
                }));
            if (_ft8WebSdrTimer is null)
            {
                _ft8WebSdrTimer = DispatcherQueue.CreateTimer();
                _ft8WebSdrTimer.Interval = TimeSpan.FromSeconds(2);
                _ft8WebSdrTimer.Tick += (_, _) => RefreshFt8WebSdrTarget();
            }
            RefreshFt8WebSdrTarget();
            _ft8WebSdrTap.Start();
            _ft8WebSdrTimer.Start();
        }
        else
        {
            _ft8WebSdrTimer?.Stop();
            _ft8WebSdrTap?.Stop();
        }
    }

    private void RefreshFt8WebSdrTarget() => _ft8WebSdrTap?.SetTarget(_webSdrWindow?.BrowserProcessId);

    /// What's wrong with the SDR source, if anything (the CW window's wording).
    private string? Ft8WebSdrNote()
    {
        if (_localSdrSource.IsActive)
        {
            return _localSdrSource.Status == LocalSdrAudioSource.SourceStatus.Silent
                ? Loc.S("cwWindow.myKiwiSDRSilent")
                : null;
        }
        if (_webSdrWindow is not { } webSdr)
        {
            return Loc.S("cwWindow.openTheWebSDRWindow");
        }
        if (!webSdr.Model.IsConnected)
        {
            return Loc.S("cwWindow.connectTheWebSDRWindow");
        }
        return _ft8WebSdrPhase switch
        {
            WebSdrTapPhase.Failed => Loc.F("cwWindow.cantCaptureTheWebSDRs", _ft8WebSdrFailure),
            WebSdrTapPhase.Silent when webSdr.Model.IsMuted => Loc.S("cwWindow.theWebSDRIsMuted"),
            WebSdrTapPhase.Silent => Loc.S("cwWindow.theWebSDRIsSilent"),
            WebSdrTapPhase.WaitingForWebSdr => Loc.S("cwWindow.waitingForTheWebSDR"),
            _ => null,
        };
    }

    private Ft8Receiver MakeFt8Receiver(Ft8Mode mode)
    {
        var store = new Ft8Store(mode, AppSettings.Ft8, AppSettings.SaveFt8, CwAudioChannel.Main, CwAudioChannel.Sub, CwAudioChannel.WebSdr);
        var receiver = new Ft8Receiver(store, _pskReporter, channel => channel switch
        {
            CwAudioChannel.Sub => _lastState.SecondaryFrequencyHz ?? 0,
            // A native Kiwi's dial; a web page's isn't known (0: PSK
            // Reporter drops it), as on the Mac.
            CwAudioChannel.WebSdr or CwAudioChannel.MyKiwiSdr => _localSdrSource.FrequencyHz ?? 0,
            _ => _lastState.FrequencyHz,
        })
        {
            // Only the operator's own Kiwi is at our QTH: a public SDR's
            // decodes aren't ours to report.
            IsOurs = spot => spot.Channel != CwAudioChannel.WebSdr || _localSdrSource.IsOwnKiwi,
        };
        store.ChannelChanged += _ =>
        {
            _localSdrSource.Update();
            UpdateFt8WebSdrTap();
        };
        _localSdrSource.AddConsumer(
            store.Mode.Name().ToLowerInvariant(),
            () => store.IsRunning && store.Channel == CwAudioChannel.WebSdr,
            (samples, rate) => receiver.Coordinator.Ingest(samples, rate, CwAudioChannel.WebSdr));
        return receiver;
    }

    /// From the audio routing (audio thread), every chunk: cheap while no
    /// window decodes.
    private void IngestFt8(float[] main, float[] sub, int sampleRate)
    {
        _ft8.Ingest(main, sub, sampleRate);
        _ft4.Ingest(main, sub, sampleRate);
    }

    private void Ft8Button_Click(object sender, RoutedEventArgs e) => OpenFt8Window(Ft8Mode.Ft8);

    private void Ft4Button_Click(object sender, RoutedEventArgs e) => OpenFt8Window(Ft8Mode.Ft4);

    private void OpenFt8Window(Ft8Mode mode)
    {
        var existing = mode == Ft8Mode.Ft8 ? _ft8Window : _ft4Window;
        if (existing is not null)
        {
            existing.Activate();
            return;
        }
        var receiver = mode == Ft8Mode.Ft8 ? _ft8 : _ft4;
        var window = new Ft8Window(receiver.Store, _pskReporter, _localSdrSource, () => IsConnected ? _singleReceive : null, Ft8WebSdrNote);
        if (mode == Ft8Mode.Ft8)
        {
            _ft8Window = window;
        }
        else
        {
            _ft4Window = window;
        }
        window.Closed += (_, _) =>
        {
            StopFt8Decoding(mode);
            if (mode == Ft8Mode.Ft8)
            {
                _ft8Window = null;
            }
            else
            {
                _ft4Window = null;
            }
        };
        receiver.Start();
        _localSdrSource.Update();
        UpdateFt8WebSdrTap();
        window.Activate();
    }

    /// The window closed, or the app is quitting with it open.
    private void StopFt8Decoding(Ft8Mode mode)
    {
        (mode == Ft8Mode.Ft8 ? _ft8 : _ft4).Stop();
        _localSdrSource.Update();
        UpdateFt8WebSdrTap();
    }

    /// Both windows (app shutdown).
    private void ShutDownFt8()
    {
        _ft8Window?.Close();
        _ft4Window?.Close();
        _ft8WebSdrTimer?.Stop();
        _ft8WebSdrTap?.Dispose();
        _pskReporter.Dispose();
        _ft8.Dispose();
        _ft4.Dispose();
    }

    private void ApplyThemeToFt8Windows()
    {
        _ft8Window?.ApplyTheme();
        _ft4Window?.ApplyTheme();
    }
}
