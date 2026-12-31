using NAudio.Wave;

namespace FTX1Remote.Desktop.Audio;

/// An output the operator can choose. The id is saved; the name is shown.
public sealed record AudioDevice(string Id, string Name);

/// Where the sound goes: ALSA, or a stand-in in the tests.
public interface IAudioOutput : IDisposable
{
    /// The rate to give <see cref="Start"/> its audio at.
    int SampleRate { get; }
    /// The device is open and playing: some time after <see cref="Start"/>, or never.
    bool IsRunning { get; }

    /// Raised on a thread of its own when the device can't be opened or stops by
    /// itself, with why.
    event Action<string>? Stopped;

    /// Without the system default (<see cref="SystemDefault"/>) and the radio's own.
    IReadOnlyList<AudioDevice> Devices();

    /// The radio's sound card is on this computer. The system default could be that
    /// card then, and playing to it would feed the radio's transmit audio.
    bool RadioIsHere();

    /// The system default leads nowhere: PipeWire's "Dummy Output", which takes sound
    /// like any other. Asks another program; not on the UI thread.
    bool DefaultIsDummy();

    /// Plays a stereo stream until <see cref="Stop"/>. Null, or why it may not. Opens
    /// the device on another thread: a stuck sound server can take half a minute.
    string? Start(string deviceId, ISampleProvider audio);

    void Stop();

    const string SystemDefault = "";
}
