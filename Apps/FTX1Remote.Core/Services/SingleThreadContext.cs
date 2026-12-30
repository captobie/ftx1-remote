using System.Collections.Concurrent;

namespace FTX1RemoteWindows.Services;

/// A SynchronizationContext with a thread of its own that runs everything
/// posted to it one at a time, in order: what the window's UI thread is to the
/// Windows app. For a program with no window to run a <see cref="RigSession"/> on.
public sealed class SingleThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly Thread _thread;

    public SingleThreadContext(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    /// Something posted threw, an async void method included. The thread goes on.
    public event Action<Exception>? UnhandledException;

    public bool IsCurrent => Thread.CurrentThread == _thread;

    /// Dropped once disposed.
    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (IsCurrent)
        {
            d(state);
            return;
        }
        InvokeAsync(() =>
        {
            d(state);
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
    }

    /// Runs work here from any thread, and finishes when it has.
    public Task InvokeAsync(Func<Task> work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_queue.IsAddingCompleted)
        {
            return Task.FromException(new ObjectDisposedException(nameof(SingleThreadContext)));
        }
        Post(async _ =>
        {
            try
            {
                await work();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task;
    }

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            try
            {
                callback(state);
            }
            catch (Exception ex)
            {
                AppLog.Write($"session thread: {ex}");
                UnhandledException?.Invoke(ex);
            }
        }
    }

    /// What is already queued still runs.
    public void Dispose() => _queue.CompleteAdding();
}
