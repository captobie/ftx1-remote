using System.Globalization;
using System.Text;

namespace FTX1RemoteWindows.Services.CwKey;

// Tools → CW Key, ported from FTX1Core's CWKey/ (the Swift files stay the
// source of truth). This file: the key interface's serial protocol and the
// types the sources, engine and drivers share.

/// The CW key interface's settings, from its "S" status line.
public sealed record CwKeyDeviceStatus(int Wpm, bool IambicModeB, bool PaddleReversed, bool SidetoneOn, uint DeviceMs);

public enum CwKeyLineKind
{
    /// "I,&lt;id&gt;,&lt;version&gt;" — sent once after the device boots.
    Banner,
    KeyDown,
    KeyUp,
    /// Every 250 ms.
    Heartbeat,
    Status,
}

/// One line of the CW key interface's serial protocol (cw_keyer/
/// cw_keyer.ino, protocol version 1). DeviceMs is the device's own
/// millis(), which wraps at 2^32.
public sealed record CwKeyLine(CwKeyLineKind Kind)
{
    public string Id { get; init; } = "";
    public int Version { get; init; }
    public uint? DeviceMs { get; init; }
    public CwKeyDeviceStatus? Status { get; init; }

    public static CwKeyLine Banner(string id, int version) => new(CwKeyLineKind.Banner) { Id = id, Version = version };
    public static CwKeyLine KeyDown(uint ms) => new(CwKeyLineKind.KeyDown) { DeviceMs = ms };
    public static CwKeyLine KeyUp(uint ms) => new(CwKeyLineKind.KeyUp) { DeviceMs = ms };
    public static CwKeyLine Heartbeat(uint ms) => new(CwKeyLineKind.Heartbeat) { DeviceMs = ms };
    public static CwKeyLine DeviceStatus(CwKeyDeviceStatus status) =>
        new(CwKeyLineKind.Status) { DeviceMs = status.DeviceMs, Status = status };

    /// One line without its terminator; null for anything that isn't exactly
    /// one of the documented shapes, so the caller just skips it.
    public static CwKeyLine? Parse(string line)
    {
        var fields = line.Split(',');
        switch (fields[0])
        {
            case "I":
                if (fields.Length != 3 || fields[1].Length == 0 || !fields[1].All(char.IsAsciiLetterOrDigit)
                    || Digits(fields[2]) is not { } version || version > int.MaxValue)
                {
                    return null;
                }
                return Banner(fields[1], (int)version);
            case "D":
            case "U":
            case "H":
                if (fields.Length != 2 || Digits(fields[1]) is not { } ms)
                {
                    return null;
                }
                return fields[0] == "D" ? KeyDown(ms) : fields[0] == "U" ? KeyUp(ms) : Heartbeat(ms);
            case "S":
                if (fields.Length != 6 || Digits(fields[1]) is not { } wpm || wpm is < 1 or > 99
                    || (fields[2] != "A" && fields[2] != "B")
                    || Flag(fields[3]) is not { } reversed || Flag(fields[4]) is not { } sidetone
                    || Digits(fields[5]) is not { } time)
                {
                    return null;
                }
                return DeviceStatus(new CwKeyDeviceStatus((int)wpm, fields[2] == "B", reversed, sidetone, time));
            default:
                return null;
        }
    }

    /// 1-10 ASCII digits fitting a uint — no sign, space or hex.
    private static uint? Digits(string field) =>
        field.Length is >= 1 and <= 10 && field.All(char.IsAsciiDigit)
        && uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : null;

    private static bool? Flag(string field) => field switch { "0" => false, "1" => true, _ => null };
}

/// Splits the serial byte stream into lines: partial lines are kept until
/// their newline; an overlong one is dropped up to the next newline.
public sealed class CwKeyLineAssembler
{
    public const int MaxLineLength = 64;

    private readonly List<byte> _buffer = [];
    private bool _discarding;

    /// Lines skipped as unparseable or overlong, for the log.
    public int RejectedLineCount { get; private set; }

    public List<CwKeyLine> Feed(ReadOnlySpan<byte> bytes)
    {
        var lines = new List<CwKeyLine>();
        foreach (var value in bytes)
        {
            if (value is (byte)'\n' or (byte)'\r')
            {
                if (_discarding)
                {
                    _discarding = false;
                    RejectedLineCount++;
                }
                else if (_buffer.Count > 0)
                {
                    var line = _buffer.All(b => b < 128)
                        ? CwKeyLine.Parse(Encoding.ASCII.GetString(_buffer.ToArray())) : null;
                    if (line is not null)
                    {
                        lines.Add(line);
                    }
                    else
                    {
                        RejectedLineCount++;
                    }
                }
                _buffer.Clear();
                continue;
            }
            if (_discarding)
            {
                continue;
            }
            if (_buffer.Count >= MaxLineLength)
            {
                _buffer.Clear();
                _discarding = true;
                continue;
            }
            _buffer.Add(value);
        }
        return lines;
    }

    public void Reset()
    {
        _buffer.Clear();
        _discarding = false;
    }
}

public enum CwKeyLinkPhase
{
    /// Not started, or stopped.
    Closed,
    /// Port opening, or open and waiting for the device.
    Opening,
    Connected,
    /// Failed; the source retries by itself.
    Failed,
}

/// The key interface link, as a source reports it. A missed banner leaves
/// DeviceId "?".
public sealed record CwKeyLinkState(CwKeyLinkPhase Phase, string DeviceId = "", int Version = 0, string Message = "")
{
    public static readonly CwKeyLinkState Closed = new(CwKeyLinkPhase.Closed);
    public static readonly CwKeyLinkState Opening = new(CwKeyLinkPhase.Opening);
    public static CwKeyLinkState Connected(string id, int version) => new(CwKeyLinkPhase.Connected, id, version);
    public static CwKeyLinkState Failed(string message) => new(CwKeyLinkPhase.Failed, Message: message);
    public bool IsConnected => Phase == CwKeyLinkPhase.Connected;
}

/// What a key source delivers: a link change, or a line with the host time
/// (ICwHostClock seconds) its bytes were read.
public sealed record CwKeySourceEvent(CwKeyLinkState? Link, CwKeyLine? Line, double HostReceived)
{
    public static CwKeySourceEvent Changed(CwKeyLinkState link) => new(link, null, 0);
    public static CwKeySourceEvent Received(CwKeyLine line, double at) => new(null, line, at);
}

/// Where key events come from: the Arduino's serial port or a MIDI
/// interface. Events arrive on the source's own thread.
public interface ICwKeySource
{
    event Action<CwKeySourceEvent>? Event;
    /// Starts (or restarts) the link. Reconnects by itself until Stop.
    void Start();
    /// Closes the link; reports Closed.
    void Stop();
}

/// Drives the rig's key line.
public interface ICwKeyer
{
    /// Opens the keying port with the line up (confirmed).
    void Open();
    /// A throw means the line state is unknown: the caller must get it
    /// released before giving up on the keyer.
    void SetKeyed(bool keyed);
    /// Key-up, confirmed by reading the line back where the driver can.
    void Release();
    /// Closes and opens the port again (which leaves the line up).
    void Reopen();
    /// Releases the line (best effort) and closes.
    void Close();
}

/// The host's monotonic clock in seconds.
public interface ICwHostClock
{
    double Now();
}

public sealed class CwMonotonicClock : ICwHostClock
{
    public static readonly CwMonotonicClock Shared = new();
    public double Now() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
}

/// Which modem-control line keys the rig — the FTX-1's CW SETTING → MODE CW →
/// PC KEYING menu (OFF / RTS / DTR) has to name the same one.
public enum CwKeyingLine
{
    Rts,
    Dtr,
}

public static class CwKeyingLineExtensions
{
    /// "RTS"/"DTR": the menu's wording, and what cw_hello carries.
    public static string WireName(this CwKeyingLine line) => line == CwKeyingLine.Rts ? "RTS" : "DTR";
}
