using System;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Dispatching;

namespace FTX1RemoteWindows.Services;

/// "Transmitting" as Mute on TX and the paused waterfalls mean it
/// (TransmitHold.swift): on as soon as PTT is, off only after it has stayed
/// off for a while. Use on the UI thread.
public sealed class TransmitHold
{
    /// The operator's setting, read at each release.
    private static TimeSpan CwHang => TimeSpan.FromSeconds(AppSettings.TransmitHoldSeconds);
    /// Other modes: only the SDR's audio delay, so a reply isn't cut off.
    private static readonly TimeSpan Hang = TimeSpan.FromSeconds(0.5);

    private readonly DispatcherQueueTimer _timer;
    private bool _ptt;
    private bool _cw;

    public TransmitHold()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Set(false);
    }

    public bool IsHeld { get; private set; }

    /// IsHeld changed.
    public event Action? Changed;

    public void Update(bool ptt, bool cw)
    {
        if (ptt)
        {
            _timer.Stop();
            _ptt = true;
            _cw = cw;
            Set(true);
        }
        else if (_ptt)
        {
            _ptt = false;
            _timer.Interval = _cw || cw ? CwHang : Hang;
            _timer.Start();
        }
    }

    /// Released at once, without raising Changed.
    public void Reset()
    {
        _timer.Stop();
        _ptt = false;
        IsHeld = false;
    }

    private void Set(bool held)
    {
        if (IsHeld == held)
        {
            return;
        }
        IsHeld = held;
        Changed?.Invoke();
    }
}
