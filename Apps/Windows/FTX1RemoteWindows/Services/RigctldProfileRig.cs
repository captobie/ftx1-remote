namespace FTX1RemoteWindows.Services;

/// ProfileEngine's rig over the app's rigctld link, in between the poll
/// loop's own reads.
public sealed class RigctldProfileRig(RigctldClient client) : IProfileRig
{
    public async Task<string?> ReadAsync(string command)
    {
        try
        {
            return await client.SendRawCommandAsync(command);
        }
        // No answer to this one (the client has reconnected). Without a
        // connection there's nothing to go on with.
        catch (RigctldError) when (client.HasLink)
        {
            return null;
        }
    }

    public Task WriteAsync(string command) => client.SendRawFireAndForgetAsync(command);

    public Task WriteTextAsync(string command, string value) => client.WriteMenuTextAsync(command, value);

    public Task SetSubVfoMemoryModeAsync(bool memory) => client.SetVfoMemoryModeAsync(memory, sub: true);
}
