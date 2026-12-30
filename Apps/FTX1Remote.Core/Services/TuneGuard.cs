using System.Diagnostics;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// Silence on the transmit audio link while TUNE keys the radio. The radio's computer
/// (ftx1-txaudio.py) unkeys when a link that was open ends, or stays quiet for 1.5 s:
/// that ends the carrier if this program dies, hangs or loses the network. Without an
/// audio link a plain carrier has nothing guarding it.
///
/// Belongs to the session's thread and sends from it, so a hang stops the silence too.
internal sealed class TuneGuard
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    /// Sent ahead, so a late tick doesn't leave the radio's sound card without any.
    private static readonly TimeSpan Lead = TimeSpan.FromMilliseconds(250);
    private const int BytesPerMs = 16;   // 8 kHz, 16 bit

    private readonly ITxAudioLink _link;
    private bool _finished;

    public TuneGuard(ITxAudioLink link)
    {
        _link = link;
        _ = SendSilenceAsync();
    }

    /// Null once the link is open, otherwise why it isn't.
    public Task<string?> Connected => _link.Connected;

    public string? Failure => _link.Failure;

    /// After the unkey: the end of the link unkeys once more.
    public void Finish()
    {
        if (!_finished)
        {
            _finished = true;
            _link.Finish();
        }
    }

    private async Task SendSilenceAsync()
    {
        var started = Stopwatch.GetTimestamp();
        long sentMs = 0;
        while (!_finished)
        {
            var due = (long)(Stopwatch.GetElapsedTime(started) + Lead).TotalMilliseconds;
            // After a hang only the newest second: the rest is over.
            _link.Send(new byte[Math.Min(due - sentMs, 1000) * BytesPerMs]);
            sentMs = due;
            await Task.Delay(Tick);
        }
    }
}
