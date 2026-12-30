using System.Runtime.InteropServices;

namespace FTX1Remote.Desktop.Audio;

/// The few calls of ALSA's libasound this app needs. On a desktop its "default"
/// device is PipeWire or PulseAudio.
internal static partial class Alsa
{
    private const string Library = "libasound.so.2";

    public const int Playback = 0;
    public const int Capture = 1;
    public const int NonBlocking = 1;
    public const int FormatS16LittleEndian = 2;
    public const int AccessInterleaved = 3;
    public const int TryAgain = -11;   // EAGAIN

    [LibraryImport(Library, EntryPoint = "snd_pcm_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(out nint pcm, string name, int stream, int mode);

    [LibraryImport(Library, EntryPoint = "snd_pcm_close")]
    public static partial int Close(nint pcm);

    [LibraryImport(Library, EntryPoint = "snd_pcm_set_params")]
    public static partial int SetParameters(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latencyMicroseconds);

    [LibraryImport(Library, EntryPoint = "snd_pcm_wait")]
    public static partial int Wait(nint pcm, int milliseconds);

    /// Frames are the C long, as wide as a pointer on Linux.
    [LibraryImport(Library, EntryPoint = "snd_pcm_writei")]
    public static partial nint Write(nint pcm, in short samples, nuint frames);

    [LibraryImport(Library, EntryPoint = "snd_pcm_readi")]
    public static partial nint Read(nint pcm, ref short samples, nuint frames);

    [LibraryImport(Library, EntryPoint = "snd_pcm_start")]
    public static partial int Start(nint pcm);

    [LibraryImport(Library, EntryPoint = "snd_pcm_recover")]
    public static partial int Recover(nint pcm, int error, int silent);

    [LibraryImport(Library, EntryPoint = "snd_pcm_drop")]
    public static partial int Drop(nint pcm);

    [LibraryImport(Library, EntryPoint = "snd_strerror")]
    private static partial nint ErrorText(int error);

    public static string Error(int error) => Marshal.PtrToStringUTF8(ErrorText(error)) ?? $"error {error}";

    [LibraryImport(Library, EntryPoint = "snd_device_name_hint", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Hints(int card, string kind, out nint hints);

    [LibraryImport(Library, EntryPoint = "snd_device_name_free_hint")]
    private static partial int FreeHints(nint hints);

    [LibraryImport(Library, EntryPoint = "snd_device_name_get_hint", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Hint(nint hint, string id);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void Free(nint memory);

    /// ALSA's PCM devices: name, description, and whether they can play or record.
    public static List<(string Name, string Description, bool Plays, bool Records)> Devices()
    {
        var devices = new List<(string, string, bool, bool)>();
        if (Hints(-1, "pcm", out var hints) < 0)
        {
            return devices;
        }
        for (var i = 0; Marshal.ReadIntPtr(hints, i * nint.Size) is var hint && hint != 0; i++)
        {
            if (Take(hint, "NAME") is { } name)
            {
                var direction = Take(hint, "IOID");
                devices.Add((name, Take(hint, "DESC") ?? name, direction is null or "Output", direction is null or "Input"));
            }
        }
        FreeHints(hints);
        return devices;

        static string? Take(nint hint, string id)
        {
            var text = Hint(hint, id);
            if (text == 0)
            {
                return null;
            }
            var value = Marshal.PtrToStringUTF8(text);
            Free(text);
            return value;
        }
    }
}
