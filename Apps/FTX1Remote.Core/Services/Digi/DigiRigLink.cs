using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services.Digi;

/// The RTTY/PSK sender's way to the rig, for the Windows and Linux windows: the Mac's
/// HubService+DigiTransmitLink. Keying goes through the same gate as PTT; the audio goes
/// where the microphone's does. The rig is keyed only once the audio has somewhere to go,
/// and unkeyed when that breaks.
///
/// Belongs to the session's thread, like the session.
public sealed class DigiRigLink(RigSession session, Func<(ITxAudioSink? Sink, string? Error)> openSink) : IDigiTransmitLink
{
    /// Something this program sends with has the rig, besides PTT and TUNE.
    public Func<bool> OthersTransmit { get; init; } = () => false;
    /// Why there is nowhere to send audio at all; asked before keying only.
    public Func<string?> AudioProblem { get; init; } = () => null;

    /// The open transmission's; one each.
    private ITxAudioSink? _sink;
    private string? _refused;
    /// Bumped on every key and unkey, so a key still waiting for the audio link or the
    /// memory scan doesn't fire after the unkey that followed it.
    private int _generation;

    public string? TransmitBlock(bool keyedBySender)
    {
        // Not on without knowing what the radio does; the unkey goes out once it answers.
        if (!session.IsConnected || session.LinkLost || session.RigSilent)
        {
            return Loc.S("digiLink.notConnected");
        }
        if (session.TransmitBlockReason(TransmitAction.PttOn) is { } reason)
        {
            return reason;
        }
        if (keyedBySender)
        {
            return (_refused ?? (_sink as ITxAudioLink)?.Failure) is { } failure ? Loc.F("digiLink.audioLinkFailed", failure) : null;
        }
        if (session.State.Ptt || session.PttHeld || session.IsTuning || session.State.MoxEnabled == true || session.HubTransmits() || OthersTransmit())
        {
            return Loc.S("digiLink.alreadyTransmitting");
        }
        return AudioProblem();
    }

    public RigMode? TransmitMode => session.IsConnected && session.Transmitter is { IsC4fm: false } transmitter ? transmitter.Mode : null;

    public bool RigIsKeyed => session.State.Ptt;

    public void SetKeyed(bool keyed) => _ = keyed ? KeyAsync() : UnkeyAsync();

    public void SendAudio(byte[] pcm) => _sink?.Send(pcm);

    private async Task KeyAsync()
    {
        var generation = ++_generation;
        _refused = null;
        (_sink, var error) = openSink();
        if (_sink is null)
        {
            _refused = error ?? "";
            return;
        }
        if (_sink is ITxAudioLink link)
        {
            var refused = await link.Connected;
            if (generation != _generation)
            {
                return;
            }
            if (refused is not null)
            {
                _refused = refused;
                return;
            }
        }
        await session.KeyForSenderAsync(() => generation == _generation);
    }

    private async Task UnkeyAsync()
    {
        _generation++;
        var sink = _sink;
        _sink = null;
        sink?.Finish();
        await session.SendPttOffAsync();
    }

    /// Why the rig wouldn't transmit this program's audio in the mode it is in; null when
    /// it would, or that isn't known.
    public async Task<string?> ModSourceWarningAsync() =>
        session.Client is { } client && TransmitMode is { } mode && DigiSender.TransmitModes.Contains(mode)
            && await ModSource.OtherThanUsbAsync(client, mode) is { } found
            ? Loc.F("digiLink.modSourceWarning", found.Group, found.Source) : null;

    /// A SET-menu item's value; null if it can't be read.
    public async Task<string?> ReadMenuItemAsync(int p1, int p2, int p3)
    {
        if (session.Client is not { } client)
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
