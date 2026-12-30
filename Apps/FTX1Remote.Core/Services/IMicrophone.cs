namespace FTX1RemoteWindows.Services;

/// The computer's microphone, running only while something transmits from it.
public interface IMicrophone
{
    /// Starts capture; throws with a message for the window if it can't. Both
    /// callbacks may come on any thread: samples are mono, ±1, at the given rate;
    /// <paramref name="onFailed"/> reports capture ending by itself.
    void Start(Action<float[], int> onSamples, Action<string> onFailed);
    void Stop();
}
