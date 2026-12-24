namespace FTX1RemoteWindows.Services.CwKey;

// The device clock, the clock sync and the playout buffer (Swift's
// CWDeviceClockUnwrapper, CWClockSync, CWJitterBuffer). Not thread-safe:
// the engine that owns them runs on one thread.

/// Extends the key interface's 32-bit millis() into a continuous count. A
/// step back of more than ResetThresholdMs means the device restarted.
public sealed class CwDeviceClockUnwrapper
{
    public const long ResetThresholdMs = 1000;

    private uint? _last;
    private long _extended;

    public (long Ms, bool Restarted) Unwrap(uint deviceMs)
    {
        if (_last is not { } last)
        {
            _last = deviceMs;
            _extended = deviceMs;
            return (_extended, false);
        }
        long step = unchecked((int)(deviceMs - last));
        _last = deviceMs;
        if (step < -ResetThresholdMs)
        {
            _extended = deviceMs;
            return (_extended, true);
        }
        _extended += step;
        return (_extended, false);
    }

    public void Reset()
    {
        _last = null;
        _extended = 0;
    }
}

/// hostTime ≈ deviceTime + offset. The transport only ever adds delay, so the
/// smallest recent sample is the closest (a min filter); the window is short
/// because the UNO's resonator drifts up to ~0.5%.
public sealed class CwClockSync(double window = 2.0)
{
    private readonly List<(double Host, double Offset)> _samples = [];

    public void Add(long deviceMs, double hostReceived)
    {
        _samples.Add((hostReceived, hostReceived - deviceMs / 1000.0));
        var oldest = hostReceived - window;
        var firstKept = _samples.FindIndex(s => s.Host >= oldest);
        if (firstKept > 0)
        {
            _samples.RemoveRange(0, firstKept);
        }
    }

    /// Null until the first sample.
    public double? Offset => _samples.Count == 0 ? null : _samples.Min(s => s.Offset);

    public void Reset() => _samples.Clear();
}

/// Plays the operator's key transitions out at their original spacing, at
/// deviceTime + offset + PlayoutDelay. A late transition keeps its keyed
/// distance from the previous one; a space longer than CatchUpSpace is
/// shortened to get back to the normal delay.
public sealed class CwJitterBuffer
{
    public readonly record struct Transition(bool Down, double PlayAt);

    public const double DefaultPlayoutDelay = 0.150;

    public double PlayoutDelay { get; set; }
    public double MaxExtraHold { get; }
    public double CatchUpSpace { get; }

    private readonly List<Transition> _pending = [];
    private (bool Down, double PlayAt, long DeviceMs)? _last;

    public CwJitterBuffer(double playoutDelay = DefaultPlayoutDelay, double maxExtraHold = 0.25, double catchUpSpace = 0.3)
    {
        PlayoutDelay = playoutDelay;
        MaxExtraHold = maxExtraHold;
        CatchUpSpace = catchUpSpace;
    }

    /// A repeat of the previous state is ignored.
    public void Enqueue(bool down, long deviceMs, double offset, double now)
    {
        if (_last is { } previous && previous.Down == down)
        {
            return;
        }
        var playAt = deviceMs / 1000.0 + offset + PlayoutDelay;
        if (_last is { } last)
        {
            var spacing = Math.Max(0, (deviceMs - last.DeviceMs) / 1000.0);
            if (down)
            {
                spacing = Math.Min(spacing, CatchUpSpace);   // this ends a space
            }
            var spaced = Math.Min(last.PlayAt + spacing, now + PlayoutDelay + MaxExtraHold);
            playAt = Math.Max(playAt, spaced);
            // Never before the previous one, whatever the clock did.
            playAt = Math.Max(playAt, last.PlayAt);
        }
        playAt = Math.Max(playAt, now);
        _pending.Add(new Transition(down, playAt));
        _last = (down, playAt, deviceMs);
    }

    /// Removes and returns every transition due by now, in order.
    public List<Transition> PopDue(double now)
    {
        var count = 0;
        while (count < _pending.Count && _pending[count].PlayAt <= now)
        {
            count++;
        }
        var due = _pending.GetRange(0, count);
        _pending.RemoveRange(0, count);
        return due;
    }

    public double? NextDeadline => _pending.Count == 0 ? null : _pending[0].PlayAt;

    public bool IsEmpty => _pending.Count == 0;

    /// Drops everything waiting and forgets the last state.
    public void Flush()
    {
        _pending.Clear();
        _last = null;
    }
}
