namespace FTX1RemoteWindows.Services;

/// The WebSDR window as MainWindow sees it, for the CW window's WebSDR
/// source: its WebView2 browser process (whose process tree plays the
/// page's audio), and whether it's connected and muted.
public readonly record struct WebSdrState(uint? BrowserProcessId, bool Connected, bool Muted);

public enum WebSdrTapPhase
{
    Stopped,
    /// The WebSDR window isn't open, or its web view hasn't started.
    WaitingForWebSdr,
    Capturing,
    /// Capturing, but next to nothing for a while: the page is muted, not
    /// connected, or not playing.
    Silent,
    Failed,
}

/// Captures what a web page is playing (the Windows app's WebSdrAudioTap).
public interface IWebSdrTap : IDisposable
{
    /// The browser process to capture, or null when there's none.
    void SetTarget(uint? processId);
    void Start();
    void Stop();
}

/// Mono samples with their rate, and status changes; both on the capture's thread.
public delegate IWebSdrTap MakeWebSdrTap(Action<float[], int> onSamples, Action<WebSdrTapPhase, string?> onStatus);
