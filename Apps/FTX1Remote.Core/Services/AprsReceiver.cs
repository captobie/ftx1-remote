using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services;

/// APRS receive around a <see cref="RigSession"/>: a decoder per receiver (the
/// Mac's aprsDecoder/aprsDecoderSub), fed while that receiver's VFO is on the
/// APRS frequency, both into the one shared history. With a hub nothing is decoded: its
/// 8 kHz sound is too coarse for that, and it sends its own lists.
///
/// Belongs to the session's thread, except <see cref="Feed"/>.
public sealed class AprsReceiver : IDisposable
{
    private static readonly TimeSpan CallsignShownFor = TimeSpan.FromSeconds(5);

    private sealed class Side(AprsSource source, string name)
    {
        public readonly AprsSource Source = source;
        public readonly string Name = name;
        public readonly AprsDecoder Decoder = new(name.ToLowerInvariant());
        /// The VFO's last polled frequency (0 = unknown): written by the
        /// poll, read with Volatile on the audio thread.
        public long GateHz;
        /// Audio thread, so only opening and closing get logged.
        public bool WasOpen;
        public (string Callsign, DateTime At)? LastHeard;
    }

    private readonly RigSession _session;
    private readonly AprsStore _store;
    private readonly Func<long?, bool> _isActive;
    private readonly Side _main = new(AprsSource.Main, "Main");
    private readonly Side _sub = new(AprsSource.Sub, "Sub");

    /// <param name="isActive">Whether a VFO at this frequency is to be decoded
    /// (APRS on, within the tolerance). Also called on the audio thread.</param>
    public AprsReceiver(RigSession session, AprsStore store, Func<long?, bool> isActive)
    {
        _session = session;
        _store = store;
        _isActive = isActive;
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("AprsReceiver needs the session's SynchronizationContext");
        Wire(_main, context);
        Wire(_sub, context);
        session.Changed += OnRigChanged;
    }

    /// What to do with a decoded message (from, to, text, id, receiver):
    /// listed as it is unless the program, which may answer it, says otherwise.
    public Action<string, string, string, string?, AprsSource>? HandleMessage { get; set; }

    /// A station was heard: the callsign lines may have changed.
    public event Action? StationHeard;

    /// Each VFO box: on the APRS frequency, and the last station decoded on
    /// that receiver for 5 s (the Mac's aprsLastCallsignHeard/Sub).
    public HubAprsTags Tags
    {
        get
        {
            if (_session.Hub is not null)
            {
                return _session.HubAprsTags;
            }
            var now = DateTime.UtcNow;
            string? Heard(Side side) => side.LastHeard is { } h && now - h.At < CallsignShownFor ? h.Callsign : null;
            var state = _session.Client is null ? null : _session.State;
            return new HubAprsTags(_isActive(state?.FrequencyHz), Heard(_main), _isActive(state?.SecondaryFrequencyHz), Heard(_sub));
        }
    }

    /// The audio thread, with Main and Sub as roles (after the swap): each
    /// receiver is gated on its own VFO, so the Main decoder always hears
    /// whatever Main is tuned to.
    public void Feed(float[] main, float[] sub, int sampleRate)
    {
        Feed(_main, main, sampleRate);
        Feed(_sub, sub, sampleRate);
    }

    /// Packet audio on that receiver lately (AprsDecoder.HeardActivity).
    public bool HeardActivity(AprsSource side, double seconds) =>
        (side == AprsSource.Main ? _main : _sub).Decoder.HeardActivity(seconds);

    public void Dispose()
    {
        _session.Changed -= OnRigChanged;
        _main.Decoder.Dispose();
        _sub.Decoder.Dispose();
    }

    private void Feed(Side side, float[] samples, int sampleRate)
    {
        var hz = Volatile.Read(ref side.GateHz);
        var open = _isActive(hz);
        if (open != side.WasOpen)
        {
            side.WasOpen = open;
            AppLog.Write($"aprs-gate: {side.Name} {(open ? "opened" : "closed")} at {hz} Hz");
        }
        if (open)
        {
            side.Decoder.Process(samples, sampleRate);
        }
    }

    private void OnRigChanged(RigChange change)
    {
        switch (change)
        {
            case RigChange.Session:
                Volatile.Write(ref _main.GateHz, 0);
                Volatile.Write(ref _sub.GateHz, 0);
                break;
            case RigChange.MainFrequency:
                Volatile.Write(ref _main.GateHz, _session.Hub is null ? _session.State.FrequencyHz : 0);
                break;
            case RigChange.SubFrequency:
                Volatile.Write(ref _sub.GateHz, _session.Hub is null ? _session.State.SecondaryFrequencyHz ?? 0 : 0);
                break;
        }
    }

    /// The decoder raises on its own thread.
    private void Wire(Side side, SynchronizationContext context)
    {
        side.Decoder.StationHeard += (callsign, latitude, longitude, symbolTable, symbolCode, comment) => context.Post(_ =>
        {
            side.LastHeard = (callsign, DateTime.UtcNow);
            _store.RecordStation(callsign, latitude, longitude, symbolTable, symbolCode, comment, DateTimeOffset.Now, side.Source);
            StationHeard?.Invoke();
        }, null);
        side.Decoder.MessageReceived += (from, to, text, messageId) => context.Post(_ =>
        {
            if (HandleMessage is { } handle)
            {
                handle(from, to, text, messageId, side.Source);
            }
            else
            {
                _store.RecordMessage(from, to, text, messageId, DateTimeOffset.Now, side.Source);
            }
        }, null);
    }
}
