using FTX1RemoteWindows.Services.CwKey;

namespace FTX1RemoteWindows.Services.Hub;

/// A MIDI key plugged into the hub's own computer (HubSettings.CwKey), keying the
/// radio with no app open. It uses the same keying service as a client's key, and
/// holds it only while someone is sending: the key may stay plugged in for good.
///
/// Nobody arms it: it follows the transmit lock, which is on after every start. After
/// an RF feedback cutoff it stays off until the lock has been on and off again.
/// Belongs to the hub's thread.
public sealed class HubLocalKey : IDisposable
{
    private readonly CwMidiKeySource _source;
    private readonly CwRemoteKeyingDriver _driver;
    private readonly int _fixedWpm;
    private bool _transmitEnabled;
    private string? _blockReason = "The hub isn't ready yet";
    private int? _wpm;

    public HubLocalKey(HubSettings settings, ICwMidiInput midi, int servicePort, TimeSpan? idle = null)
    {
        _fixedWpm = settings.CwKeyWpm;
        _source = new CwMidiKeySource(midi, settings.CwKeyDevice);
        _source.SetKeyType(settings.CwKey == "straight" ? CwKeyType.Straight : CwKeyType.Paddle);
        _source.Send(settings.CwKeyIambic == "A" ? "MA" : "MB");
        _source.Send(settings.CwKeyReversed ? "R1" : "R0");
        _source.Send("T0");   // the radio's own sidetone is right here
        _driver = new CwRemoteKeyingDriver(_source, settings.RigHost, "the hub's own key",
            new CwRemoteSettings(settings.CwKeyLine == "DTR" ? CwKeyingLine.Dtr : CwKeyingLine.Rts, InvertedPolarity: false,
                PlayoutDelay: settings.CwKeyDelayMs / 1000.0, HeartbeatTimeout: 1, MaxKeyDown: 5),
            _ => { }, servicePort)
        {
            ReleaseWhenIdle = idle ?? TimeSpan.FromSeconds(5),
        };
        _driver.SetBlockReason(_blockReason);
        SetSpeed(null);
        _driver.Start();
    }

    /// The radio's side of things, as often as it is looked at.
    public void Update(bool transmitEnabled, string? blockReason, int? rigWpm)
    {
        if (blockReason != _blockReason)
        {
            _blockReason = blockReason;
            _driver.SetBlockReason(blockReason);
        }
        if (transmitEnabled != _transmitEnabled)
        {
            _transmitEnabled = transmitEnabled;
            _driver.SetArmed(transmitEnabled);
        }
        SetSpeed(rigWpm);
    }

    private void SetSpeed(int? rigWpm)
    {
        var wpm = _fixedWpm > 0 ? _fixedWpm : Math.Clamp(rigWpm ?? _wpm ?? 20, 5, 50);
        if (wpm != _wpm)
        {
            _wpm = wpm;
            _source.Send($"W{wpm}");
        }
    }

    /// Unkeys before returning.
    public void Dispose()
    {
        _driver.Shutdown();
        _source.Dispose();
    }
}
