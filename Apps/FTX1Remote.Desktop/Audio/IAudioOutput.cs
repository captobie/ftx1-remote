using NAudio.Wave;

namespace FTX1Remote.Desktop.Audio;

/// An output the operator can choose. The id is saved; the name is shown.
public sealed record AudioDevice(string Id, string Name);

/// Where the sound goes: ALSA, or a stand-in in the tests.
public interface IAudioOutput : IDisposable
{
    /// The rate to give <see cref="Start"/> its audio at.
    int SampleRate { get; }
    bool IsRunning { get; }

    /// Raised on a thread of its own when the device stops by itself, with why.
    event Action<string>? Stopped;

    /// Without the system default (<see cref="SystemDefault"/>) and the radio's own.
    IReadOnlyList<AudioDevice> Devices();

    /// The radio's sound card is on this computer. The system default could be that
    /// card then, and playing to it would feed the radio's transmit audio.
    bool RadioIsHere();

    /// Plays a stereo stream until <see cref="Stop"/>. Null, or why it can't.
    string? Start(string deviceId, ISampleProvider audio);

    void Stop();

    const string SystemDefault = "";
}
