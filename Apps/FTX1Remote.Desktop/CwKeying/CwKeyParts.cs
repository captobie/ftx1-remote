using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows.Services.CwKey;

namespace FTX1Remote.Desktop.CwKeying;

/// What the key needs of this computer; the tests bring their own.
public sealed record CwKeyParts(ICwMidiInput Midi, Func<string, ICwSerialPort> MakeSerialPort, IAudioOutput Sidetone, int Port)
{
    /// Local mode's: the radio's own second port on this computer.
    public Func<string, CwKeyingLine, bool, ICwKeyer> MakeKeyer { get; init; } = (path, line, inverted) => new LinuxKeyLine(path, line, inverted);

    /// A sidetone later than about 20 ms is hard to send by.
    public static CwKeyParts Real() => new(new AlsaMidiInput(), path => new LinuxSerialPort(path), new AlsaOutput(20_000), CwRemoteKeyingDriver.DefaultPort);
}
