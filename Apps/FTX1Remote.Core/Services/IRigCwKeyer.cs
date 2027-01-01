namespace FTX1RemoteWindows.Services;

/// The radio's own CW keyer, as the send pane uses it: a text goes into one of its
/// memories, which is then played.
public interface IRigCwKeyer
{
    Task EnsureTextMemoryAsync(int slot);
    /// What the radio stored.
    Task<string> WriteKeyerMemoryAsync(int slot, string text, CancellationToken cancellationToken = default);
    /// 0 stops it.
    Task PlayAsync(int slot);
    /// Before each part of a line: null when the keyer may be used, otherwise who is
    /// using it, to be asked again.
    Task<string?> AcquireAsync() => Task.FromResult<string?>(null);
    /// After each line, and after stopping.
    void Release() { }
}
