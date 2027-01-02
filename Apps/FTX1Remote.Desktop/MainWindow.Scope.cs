using System.Collections.Concurrent;
using Avalonia.Threading;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The SCOPE section and the spectrum in the filter display. The analysis runs only
/// while one of them is open.
public partial class MainWindow
{
    /// As many rows as the waterfall shows; more can only pile up behind a stuck window.
    private const int MaxWaitingFrames = ScopeDisplay.Rows;

    private ScopeView _scope = null!;
    private ScopeProcessor _scopeProcessor = null!;
    private readonly TransmitHold _scopeTxHold = new(() => TransmitHold.DefaultCwSeconds);
    private readonly ConcurrentQueue<ScopeFrame> _scopeFrames = new();
    private volatile float[]? _subSpectrum;
    private int _scopeWaiting;

    internal ScopeView Scope => _scope;
    internal ScopeProcessor ScopeProcessor => _scopeProcessor;

    private void InitScope()
    {
        // Both on the network's thread.
        _scopeProcessor = new ScopeProcessor(
            frame =>
            {
                _scopeFrames.Enqueue(frame);
                while (_scopeFrames.Count > MaxWaitingFrames)
                {
                    _scopeFrames.TryDequeue(out _);
                }
                if (Interlocked.Exchange(ref _scopeWaiting, 1) == 0)
                {
                    Dispatcher.UIThread.Post(ShowScopeFrames);
                }
            },
            spectrum => _subSpectrum = spectrum);
        _scope = new ScopeView(_scopeProcessor, _settings.ScopeMode, mode =>
        {
            _settings.ScopeMode = mode;
            _settings.Save();
        });
        ScopeSection.Children.Add(_scope);
        Section(ScopeButton, ScopeSection, _settings.ShowsScope, open =>
        {
            _settings.ShowsScope = open;
            ShowScope();
        });
        _audio.Received = (main, sub, rate) =>
        {
            _scopeProcessor.Process(main, sub, rate);
            _recorder.Ingest(main, rate);
            IngestModes(main, sub, rate);
        };
        ShowScope();
    }

    /// A filter display is on screen: this window's, or the Integrated View's.
    private bool ShowsSpectrum => _settings.ShowsFilter || _integrated is not null;

    private void ShowSpectrum(float[] spectrum)
    {
        _filter.ShowSpectrum(spectrum);
        _integrated?.Filter.ShowSpectrum(spectrum);
    }

    /// A section opened or closed, or the audio ended.
    private void ShowScope()
    {
        _scopeProcessor.DisplayEnabled = _settings.ShowsScope || ShowsSpectrum;
        if (!_settings.ShowsScope || !_audio.IsRunning)
        {
            _scope.Display.Clear();
        }
        if (!ShowsSpectrum || !_audio.IsRunning)
        {
            _scopeProcessor.SubSpectrumEnabled = false;
            ShowSpectrum([]);
        }
    }

    private void ShowScopeFrames()
    {
        Volatile.Write(ref _scopeWaiting, 0);
        _scopeTxHold.Update(_session.IsConnected && (_session.PttHeld || _session.State.Ptt), _session.TransmitsCw);
        var pause = _scopeTxHold.IsHeld && _settings.PausesWaterfallOnTransmit;
        ScopeFrame? latest = null;
        while (_scopeFrames.TryDequeue(out var frame))
        {
            latest = frame;
            if (_settings.ShowsScope && _audio.IsRunning)
            {
                _scope.Display.Add(frame, pause);
            }
        }
        var sub = _session.State.FilterSide == FilterSide.Sub;
        _scopeProcessor.SubSpectrumEnabled = sub && ShowsSpectrum;
        if (!sub)
        {
            _subSpectrum = null;
        }
        if (ShowsSpectrum && _audio.IsRunning && latest is not null)
        {
            ShowSpectrum(sub ? _subSpectrum ?? [] : latest.Spectrum);
        }
    }
}
