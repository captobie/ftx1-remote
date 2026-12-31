namespace FTX1RemoteWindows.Services.Ft8;

/// One mode's decoding, FT8 or FT4: the decoder, what it has decoded, and PSK Reporter
/// told of it. Runs between <see cref="Start"/> and <see cref="Stop"/>, the time its
/// window is open; the spots stay. Belongs to the SynchronizationContext it is made on.
public sealed class Ft8Receiver : IDisposable
{
    private readonly PskReporterUploader _uploader;

    public Ft8Store Store { get; }
    public Ft8DecodeCoordinator Coordinator { get; }

    /// Which spots were received at the operator's own station: only those are reported.
    public Func<Ft8Spot, bool> IsOurs { get; init; } = _ => true;

    /// <paramref name="dial"/>: a source's dial frequency, 0 while unknown. Called on the
    /// decoder's thread when a slot begins.
    public Ft8Receiver(Ft8Store store, PskReporterUploader uploader, Func<CwAudioChannel, long> dial)
    {
        (Store, _uploader) = (store, uploader);
        var context = SynchronizationContext.Current ?? throw new InvalidOperationException("An Ft8Receiver needs a SynchronizationContext.");
        Coordinator = new Ft8DecodeCoordinator(store.Mode, work => context.Post(_ => work(), null)) { DialFrequencyProvider = dial };
        Coordinator.SetChannel(store.Channel);
        store.ChannelChanged += Coordinator.SetChannel;
        Coordinator.CycleStatusChanged += store.UpdateCycleStatus;
        Coordinator.SpotsDecoded += decoded =>
        {
            var spots = decoded.Select(d => new Ft8Spot(d, store.Mode.Name())).ToList();
            store.Record(spots);
            _uploader.Enqueue(spots.Where(spot => IsOurs(spot)).ToList());
        };
    }

    public void Start()
    {
        Store.IsRunning = true;
        Coordinator.Start();
        _uploader.Start(Store.Mode);
    }

    public void Stop()
    {
        Coordinator.Stop();
        Store.IsRunning = false;
        _uploader.Stop(Store.Mode);
    }

    /// The radio's sound, on the audio thread, every chunk: cheap while not running.
    public void Ingest(float[] main, float[] sub, int sampleRate)
    {
        if (!Store.IsRunning)
        {
            return;
        }
        if (sub.AsSpan().ContainsAnyExcept(0f))
        {
            Store.NoteSubAudio();
        }
        Coordinator.Ingest(main, sampleRate, CwAudioChannel.Main);
        Coordinator.Ingest(sub, sampleRate, CwAudioChannel.Sub);
    }

    public void Dispose() => Coordinator.Dispose();
}
