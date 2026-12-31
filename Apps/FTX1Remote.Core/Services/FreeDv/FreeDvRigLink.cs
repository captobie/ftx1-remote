using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services.Hub;

namespace FTX1RemoteWindows.Services.FreeDv;

/// The FreeDV sender's way to the rig, and what the receiver and FreeDV Reporter need to
/// know of it.
public sealed class FreeDvRigLink(RigSession session, Func<(ITxAudioSink? Sink, string? Error)> openSink)
    : SenderRigLink(session, openSink), IFreeDvTransmitLink
{
    /// The band's sideband (freedv.org: LSB below 10 MHz, USB above).
    protected override string? ModeProblem()
    {
        var transmitter = Session.Transmitter;
        var expected = FreeDvSidebands.For(transmitter.FrequencyHz);
        if (transmitter is { IsC4fm: not true, Mode: { } mode } && expected.Suits(mode))
        {
            return null;
        }
        var name = transmitter.IsC4fm == true ? "C4FM" : transmitter.Mode?.DisplayName() ?? "—";
        return Loc.F("freeDvLink.wrongMode", name, expected == FreeDvSideband.Lower ? "LSB" : "USB / DATA-U");
    }

    /// Nothing while disconnected: the last connection's values are still there.
    public FreeDvRigInfo RigInfo
    {
        get
        {
            var state = Session.State;
            return !Session.IsConnected ? default : new FreeDvRigInfo(
                Transmitting: state.Ptt || Session.PttHeld,
                MainMode: state.MainIsC4fm == true ? null : state.Mode,
                SubMode: state.SubIsC4fm == true ? null : state.SubMode,
                MainHz: state.FrequencyHz > 0 ? state.FrequencyHz : null,
                SubHz: state.SecondaryFrequencyHz,
                MainIsC4fm: state.MainIsC4fm == true,
                SubIsC4fm: state.SubIsC4fm == true);
        }
    }

    /// Where a side listens; another source: where the rig would transmit. Null if unknown.
    public long? FrequencyHz(CwAudioChannel channel)
    {
        long? hz = !Session.IsConnected ? null : channel switch
        {
            CwAudioChannel.Main => Session.State.FrequencyHz,
            CwAudioChannel.Sub => Session.State.SecondaryFrequencyHz,
            _ => Session.Transmitter.FrequencyHz,
        };
        return hz > 0 ? hz : null;
    }
}
