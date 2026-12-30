namespace FTX1RemoteWindows.Services;

/// "Transmitting" as Mute on TX and the paused waterfalls mean it
/// (TransmitHold.swift): on as soon as PTT is, off only after it has stayed
/// off for a while. Belongs to the thread (SynchronizationContext) it is made on.
public sealed class TransmitHold
{
    /// CW, where PTT drops between words: the Mac's default.
    public const double DefaultCwSeconds = 1.5;
    /// Other modes: only the SDR's audio delay, so a reply isn't cut off.
    private static readonly TimeSpan Hang = TimeSpan.FromSeconds(0.5);

    private readonly Func<double> _cwSeconds;
    private readonly RigPollTimer _timer;
    private long _releaseAt;
    private bool _ptt;
    private bool _cw;

    /// <param name="cwSeconds">How long in CW, read at each release.</param>
    public TransmitHold(Func<double> cwSeconds)
    {
        _cwSeconds = cwSeconds;
        _timer = new RigPollTimer(() =>
        {
            // One from before the last press may still have been waiting to run.
            if (Environment.TickCount64 >= _releaseAt - 50)
            {
                _timer!.Stop();
                Set(false);
            }
            return Task.CompletedTask;
        });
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
            _timer.Interval = _cw || cw ? TimeSpan.FromSeconds(_cwSeconds()) : Hang;
            _releaseAt = Environment.TickCount64 + (long)_timer.Interval.TotalMilliseconds;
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
