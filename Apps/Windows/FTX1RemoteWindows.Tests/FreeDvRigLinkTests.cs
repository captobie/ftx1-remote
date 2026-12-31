using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Services.FreeDv;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// What FreeDV adds to the senders' link (DigiRigLinkTests has the keying), on the fake
/// radio, and tuning to a station of FreeDV Reporter's.
public class FreeDvRigLinkTests
{
    private static async Task RunAsync(Func<RigSession, FreeDvRigLink, FakeRigctld, Task> test)
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel("main usb");
        using var context = new SingleThreadContext("freedv test");
        await context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { SlowPollEvery = () => 1, TransmitEnabled = () => true });
            var link = new FreeDvRigLink(session, () => (null, "none"));
            Assert.Equal(default, link.RigInfo);
            Assert.Null(link.FrequencyHz(CwAudioChannel.Main));
            Assert.Equal(Loc.S("common.theRigIsntConnected"), session.TuneToFreeDv(14_236_000));
            var client = new RigctldClient("127.0.0.1", radio.Port);
            await client.ConnectAsync();
            session.Attach(client);
            await session.SetMainFrequencyAsync(14_236_000);
            await session.PollOnceAsync();
            await test(session, link, radio);
        });
    }

    [Fact]
    public Task WantsTheBandsSideband() => RunAsync(async (session, link, _) =>
    {
        Assert.Null(link.TransmitBlock(false));
        Assert.Equal((RigMode.Usb, 14_236_000L), (link.RigInfo.MainMode, link.RigInfo.MainHz));
        Assert.Equal(14_236_000, link.FrequencyHz(CwAudioChannel.Main));
        await session.SetMainModeAsync(RigMode.DataUsb);
        await session.PollOnceAsync();
        Assert.Null(link.TransmitBlock(false));
        await session.SetMainFrequencyAsync(7_177_000);
        await session.PollOnceAsync();
        var wrong = Loc.F("freeDvLink.wrongMode", "DATA-U", "LSB");
        Assert.Equal((wrong, wrong), (link.TransmitBlock(false), link.TransmitBlock(true)));
        await session.SetMainModeAsync(RigMode.Lsb);
        await session.PollOnceAsync();
        Assert.Null(link.TransmitBlock(false));
    });

    [Fact]
    public Task TunesToAStation() => RunAsync(async (session, _, radio) =>
    {
        async Task<(long, RigMode?)> TuneAsync(long hz)
        {
            Assert.Null(session.TuneToFreeDv(hz));
            await Task.Delay(200);
            await session.PollOnceAsync();
            return (session.State.FrequencyHz, session.State.Mode);
        }
        Assert.Equal((7_177_000, RigMode.Lsb), await TuneAsync(7_177_000));
        Assert.Equal((14_236_000, RigMode.Usb), await TuneAsync(14_236_000));
        await session.SetMainModeAsync(RigMode.DataUsb);
        Assert.Equal((21_313_000, RigMode.DataUsb), await TuneAsync(21_313_000));
        radio.Rig.FrontPanel("key");
        await session.PollOnceAsync();
        Assert.Equal(Loc.S("mainWindow.theRigIsTransmitting"), session.TuneToFreeDv(7_177_000));
        radio.Rig.FrontPanel("unkey");
        await session.PollOnceAsync();
    });
}
