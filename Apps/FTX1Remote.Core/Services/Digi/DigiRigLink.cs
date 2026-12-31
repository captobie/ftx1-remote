using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services.Digi;

/// The RTTY/PSK sender's way to the rig, and what the window reads of it. The sender
/// checks the mode itself.
public sealed class DigiRigLink(RigSession session, Func<(ITxAudioSink? Sink, string? Error)> openSink)
    : SenderRigLink(session, openSink), IDigiTransmitLink
{
    /// A SET-menu item's value; null if it can't be read.
    public async Task<string?> ReadMenuItemAsync(int p1, int p2, int p3)
    {
        if (Session.Client is not { } client)
        {
            return null;
        }
        try
        {
            return await client.GetMenuItemAsync(p1, p2, p3);
        }
        catch (Exception ex)
        {
            AppLog.Write($"digi: menu read EX{p1:00}{p2:00}{p3:00} failed: {ex.Message}");
            return null;
        }
    }
}
