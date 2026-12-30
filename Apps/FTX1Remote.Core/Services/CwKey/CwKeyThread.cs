using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FTX1RemoteWindows.Services.CwKey;

/// One high-priority thread that runs posted actions in order and fires a
/// timer at a deadline — the Mac's user-interactive serial queue plus strict
/// dispatch timer. Windows' ordinary timers tick every ~15.6 ms, far too
/// coarse for CW, so this waits on a high-resolution waitable timer. Linux's
/// ordinary waits are fine enough, so there it just waits.
public sealed class CwKeyThread : IDisposable
{
    private const uint HighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
        IntPtr completion, IntPtr argument, bool resume);

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    private readonly BlockingCollection<Action> _actions = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly TimerHandle? _timer;
    private readonly Thread _thread;
    private readonly ICwHostClock _clock = CwMonotonicClock.Shared;
    private readonly Action _onTimer;
    private double? _deadline;
    private volatile bool _stopping;

    /// onTimer runs on the thread when the scheduled deadline arrives.
    public CwKeyThread(string name, Action onTimer)
    {
        _onTimer = onTimer;
        if (OperatingSystem.IsWindows())
        {
            var handle = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, TimerAllAccess);
            if (handle.IsInvalid)
            {
                handle = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TimerAllAccess);
            }
            _timer = handle.IsInvalid ? null : new TimerHandle(handle);
        }
        _thread = new Thread(Run) { Name = name, IsBackground = true, Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void Post(Action action)
    {
        if (_stopping)
        {
            return;
        }
        try
        {
            _actions.Add(action);
            _wake.Set();
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// Runs action on the thread and waits for it (for shutdown).
    public void Invoke(Action action)
    {
        if (Thread.CurrentThread == _thread)
        {
            action();
            return;
        }
        if (_stopping)
        {
            return;   // shut down already
        }
        using var done = new ManualResetEventSlim();
        Post(() =>
        {
            try { action(); }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(5));
    }

    /// The next time onTimer should run (clock seconds), null for never.
    /// Call on the thread only.
    public void Schedule(double? deadline) => _deadline = deadline;

    private void Run()
    {
        while (!_stopping)
        {
            try
            {
                while (_actions.TryTake(out var action))
                {
                    action();
                }
                if (_deadline is { } due && _clock.Now() >= due)
                {
                    _deadline = null;
                    _onTimer();
                    continue;
                }
                Wait();
            }
            catch (Exception ex)
            {
                AppLog.Write($"cw-key: {ex}");
                _deadline = null;
            }
        }
    }

    private void Wait()
    {
        if (_deadline is not { } due)
        {
            _wake.WaitOne();
            return;
        }
        var seconds = Math.Max(due - _clock.Now(), 0);
        if (_timer is not null)
        {
            var relative = -Math.Max((long)(seconds * 10_000_000), 1);   // 100 ns units
            if (SetWaitableTimer(_timer.SafeWaitHandle, ref relative, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                WaitHandle.WaitAny([_wake, _timer]);
                return;
            }
        }
        _wake.WaitOne(TimeSpan.FromSeconds(seconds));
    }

    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }
        _stopping = true;
        _wake.Set();
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
        _timer?.Dispose();
        _wake.Dispose();
        _actions.Dispose();
    }
}
