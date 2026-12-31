namespace FTX1RemoteWindows.Services;

/// Where the rig's audio comes from: the Pi's :8532 stream in Remote mode
/// (<see cref="RemoteAudioStreamClient"/>), a sound-card input on this PC in
/// Local mode (the Windows app's LocalAudioCapture). Either way the source hands
/// out Main (left) / Sub (right) float chunks of the same size, so the
/// squelch, swap routing and playback downstream can't tell them apart —
/// same idea as the Mac's AudioCaptureEngine feeding one process() entry
/// point from both its local tap and its remote client.
public interface IAudioSource : IAsyncDisposable
{
    /// Samples per second of the chunks this source delivers. Fixed for a
    /// source's lifetime once <see cref="Start"/> has returned.
    int SampleRate { get; }

    /// Whether the right (Sub) channel is real audio: false for a mono
    /// input device, whose right channel is zeros. Safe to read from the
    /// source's own callback.
    bool HasSubChannel { get; }

    /// How much is held back before it is played, so that it doesn't run dry between two
    /// arrivals. More for a source that comes in bursts.
    double HoldSeconds => ChannelPlayer.DefaultHoldSeconds;

    void Start();

    Task StopAsync();

    AudioLinkStatus GetStatus();
}
