using System.Diagnostics;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// Hold-to-talk with the computer's microphone, for the Windows and Linux windows.
///
/// The microphone delivers and the audio link is up, carrying silence, before the rig
/// is keyed, so there is no dead carrier and the radio's computer already has the
/// connection whose end unkeys the rig (ftx1-txaudio.py) if this program dies. It
/// stops by itself, unkeying, when either fails, rigctld is lost, or the rig is
/// found unkeyed. The audio itself goes from the microphone's thread straight to the
/// link, but only while this class's own thread is alive: a hung window goes quiet,
/// and then the radio's computer unkeys.
///
/// Belongs to the session's thread, like the session.
public sealed class VoicePtt
{
    /// How long the microphone may take to deliver its first audio.
    private static readonly TimeSpan MicrophoneLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(1);
    /// The window hasn't answered for this long: no more audio.
    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(1);
    /// Polls in a row that found the rig unkeyed; the first may have asked before it
    /// was keyed.
    private const int UnkeyedPollLimit = 3;
    /// A hub sends its state far more often than it asks the rig.
    private static readonly TimeSpan HubUnkeyedLimit = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    /// After the release: the last syllable is still in the microphone's buffer…
    private static readonly TimeSpan CaptureTail = TimeSpan.FromMilliseconds(100);
    /// …and then in the radio's computer's.
    private static readonly TimeSpan PlayOut = TimeSpan.FromMilliseconds(300);

    private readonly RigSession _session;
    private readonly IMicrophone _microphone;
    private readonly Func<bool> _usesMicrophone;
    private readonly Func<(ITxAudioSink? Sink, string? Error)> _openSink;
    private readonly SynchronizationContext _context;
    private Transmission? _current;
    private bool _held;
    /// One press, up to the next: what a press started ends when this moves on.
    private int _press;

    /// <paramref name="usesMicrophone"/>: false keys only, for the radio's own
    /// microphone. <paramref name="openSink"/> says where the audio goes, or why
    /// it can't.
    public VoicePtt(RigSession session, IMicrophone microphone, Func<bool> usesMicrophone,
        Func<(ITxAudioSink? Sink, string? Error)> openSink)
    {
        _session = session;
        _microphone = microphone;
        _usesMicrophone = usesMicrophone;
        _openSink = openSink;
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("needs the session's thread");
        // The session unkeys by itself then.
        _session.StopSenders += (_, _) => EndAudio();
        _session.Changed += change =>
        {
            if (change == RigChange.PollDone && _current is { IsOpen: true } transmission)
            {
                transmission.PollFound(_session.State.Ptt);
            }
        };
    }

    /// A line for the status bar.
    public event Action<string>? Message;

    /// The microphone is on: its audio goes out, or is about to.
    public bool IsActive => _current is not null;

    /// <see cref="IsActive"/> changed: receive audio is silenced meanwhile.
    public event Action? ActiveChanged;

    /// The control was pressed. Returns once keyed, refused or given up.
    public async Task PressAsync()
    {
        if (_held || !_session.IsConnected)
        {
            return;
        }
        _held = true;
        var press = ++_press;
        if (_current is { IsOpen: true } running)
        {
            // Let go and pressed again before the microphone was off: goes on.
            _ = WatchAsync(press, running);
            return;
        }
        // Within the last one's play-out the rig is still keyed, by us.
        var stillOurs = _current is not null;
        EndAudio();
        if (!_usesMicrophone() || _session.TransmitBlockReason(TransmitAction.PttOn) is not null)
        {
            // Keys only, or is refused and says why.
            await _session.PressPttAsync();
            return;
        }
        if (_session.State.Ptt && !stillOurs)
        {
            // Not over someone else's transmission; the release ends it.
            Message?.Invoke(Loc.S("digiLink.alreadyTransmitting"));
            return;
        }

        var transmission = new Transmission();
        _current = transmission;
        ActiveChanged?.Invoke();
        try
        {
            _microphone.Start(transmission.Microphone, why => _context.Post(_ =>
            {
                if (_current == transmission)
                {
                    _ = FailAsync(press, why);
                }
            }, null));
        }
        catch (Exception ex)
        {
            await FailAsync(press, ex.Message);
            return;
        }
        for (var started = Stopwatch.GetTimestamp(); _current == transmission && !transmission.HasAudio; await Task.Delay(10))
        {
            if (Stopwatch.GetElapsedTime(started) > MicrophoneLimit)
            {
                await FailAsync(press, Loc.S("voicePtt.noSound"));
                return;
            }
        }
        // Let go, stopped or locked meanwhile: nothing was keyed.
        if (_current != transmission)
        {
            return;
        }
        // Only now: the radio's computer drops a connection that stays quiet.
        // Until the rig is keyed it gets silence.
        var (sink, error) = _openSink();
        if (sink is null)
        {
            await FailAsync(press, error ?? "");
            return;
        }
        transmission.StillAlive();
        transmission.Sink = sink;
        if (sink is ITxAudioLink link)
        {
            var reason = await link.Connected;
            if (_current != transmission)
            {
                return;
            }
            if (reason is not null)
            {
                await FailAsync(press, Loc.F("voicePtt.audioLinkFailed", reason));
                return;
            }
        }
        _ = WatchAsync(press, transmission);
        if (!await _session.PressPttAsync())
        {
            if (_current == transmission)
            {
                EndAudio();
            }
            return;
        }
        if (_current != transmission || press != _press)
        {
            return;
        }
        AppLog.Write("voice-ptt: keyed, sending the microphone");
        transmission.Open();
        await WarnAboutModSourceAsync(press);
    }

    /// The control was let go. Always unkeys, as RigSession.ReleasePttAsync does.
    public async Task ReleaseAsync()
    {
        if (!_held)
        {
            return;
        }
        _held = false;
        var press = ++_press;
        if (_current is { IsOpen: true } transmission)
        {
            await Task.Delay(CaptureTail);
            if (press != _press)
            {
                return;   // pressed again: that press has taken over
            }
            // Still counted as ours until it is unkeyed.
            _microphone.Stop();
            transmission.Finish();
            await Task.Delay(PlayOut);
            if (press != _press)
            {
                return;
            }
        }
        EndAudio();
        await _session.ReleasePttAsync();
    }

    private async Task FailAsync(int press, string why)
    {
        if (press != _press)
        {
            return;
        }
        AppLog.Write($"voice-ptt: stopped: {why}");
        EndAudio();
        if (_session.PttHeld)
        {
            await _session.ReleasePttAsync();
        }
        // After the unkey, whose own messages would cover it.
        Message?.Invoke(why);
    }

    private void EndAudio()
    {
        if (_current is { } transmission)
        {
            _current = null;
            transmission.Finish();
            _microphone.Stop();
            ActiveChanged?.Invoke();
        }
    }

    private async Task WatchAsync(int press, Transmission transmission)
    {
        while (_current == transmission && press == _press)
        {
            transmission.StillAlive();
            var why = (transmission.Sink as ITxAudioLink)?.Failure is { } failure ? Loc.F("voicePtt.audioLinkFailed", failure)
                : _session.LinkLost ? Loc.S("connection.connectionLost")
                : transmission.SinceAudio > SilenceLimit ? Loc.S("voicePtt.noSound")
                : transmission.UnkeyedPolls >= UnkeyedPollLimit && transmission.SinceKeyed > (_session.Hub is null ? TimeSpan.Zero : HubUnkeyedLimit) ? Loc.S("digiSender.keyingEnded")
                : null;
            if (why is not null)
            {
                await FailAsync(press, why);
                return;
            }
            await Task.Delay(Tick);
        }
    }

    /// The rig chooses what it transmits by each mode's MOD SOURCE menu: MIC or
    /// Bluetooth would be keyed with nothing to say.
    private async Task WarnAboutModSourceAsync(int press)
    {
        if (_session.IsConnected && _session.Transmitter.Mode is { } mode
            && await ModSource.OtherThanUsbAsync(_session.ReadMenuItemAsync, mode) is { } found && press == _press)
        {
            Message?.Invoke(Loc.F("voicePtt.modSourceWarning", found.Group, found.Source));
        }
    }

    /// One transmission's way from the microphone to the link. The microphone's
    /// thread is in <see cref="Microphone"/>, the session's everywhere else.
    private sealed class Transmission
    {
        private readonly HubAudioEncoder _encoder = new();
        private long _lastAudio;
        private long _alive;
        private volatile bool _open;
        private volatile bool _finished;
        private volatile ITxAudioSink? _sink;

        public ITxAudioSink? Sink
        {
            get => _sink;
            set => _sink = value;
        }

        public int UnkeyedPolls { get; private set; }
        private long _keyedAt = Stopwatch.GetTimestamp();
        public TimeSpan SinceKeyed => Stopwatch.GetElapsedTime(_keyedAt);

        public void PollFound(bool keyed)
        {
            UnkeyedPolls = keyed ? 0 : UnkeyedPolls + 1;
            _keyedAt = keyed ? Stopwatch.GetTimestamp() : _keyedAt;
        }

        public bool IsOpen => _open && !_finished;
        public bool HasAudio => Interlocked.Read(ref _lastAudio) != 0;
        public TimeSpan SinceAudio => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastAudio));

        public void StillAlive() => Interlocked.Exchange(ref _alive, Stopwatch.GetTimestamp());

        /// The rig is keyed: from silence to the microphone.
        public void Open() => _open = true;

        public void Finish()
        {
            if (!_finished)
            {
                _finished = true;
                _sink?.Finish();
            }
        }

        public void Microphone(float[] samples, int rate)
        {
            if (samples.Length == 0 || _finished)
            {
                return;
            }
            Interlocked.Exchange(ref _lastAudio, Stopwatch.GetTimestamp());
            // Encoded from the start, so the filter is settled when it opens.
            var pcm = _encoder.Encode(samples, rate);
            if (!_open)
            {
                Array.Clear(pcm);
            }
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _alive)) < HangLimit)
            {
                _sink?.Send(pcm);
            }
        }
    }
}

/// The transmitting mode's MOD SOURCE menu item.
public static class ModSource
{
    /// What the rig would transmit instead of its USB audio, and the menu group to
    /// change it in. Null when it is USB or AUTO, unknown, or the mode has none.
    public static async Task<(string Group, string Source)?> OtherThanUsbAsync(Func<int, int, int, Task<string?>> read, RigMode mode)
    {
        (int P2, int P3, string Name)? group = mode switch
        {
            RigMode.Usb or RigMode.Lsb => (1, 13, "SSB"),
            RigMode.Am => (2, 13, "AM"),
            RigMode.Fm => (3, 12, "FM"),
            RigMode.DataUsb or RigMode.DataFm => (4, 13, "DATA"),
            _ => null,
        };
        if (group is not { } item)
        {
            return null;
        }
        try
        {
            return int.TryParse(await read(1, item.P2, item.P3), out var value) ? value switch
            {
                0 => (item.Name, "MIC"),
                2 => (item.Name, "Bluetooth"),
                _ => null,
            } : null;
        }
        catch (Exception ex)
        {
            AppLog.Write($"mod-source: read failed: {ex.Message}");
            return null;
        }
    }
}
