using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// RigMenuControls and RigFilterControls without a window, over the real
/// client and the fake radio. What each command sends is in
/// Tests/RigRecordings; this is the rest: refusals, races, fallbacks.
public class RigControlsTests
{
    private static async Task<(FakeRigctld Server, RigctldClient Client)> ConnectAsync()
    {
        var server = new FakeRigctld();
        var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        return (server, client);
    }

    [Fact]
    public async Task ACommandShowsAtOnceAndReachesTheRadio()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        var menu = new RigMenuControls(new RigState()) { Client = client };
        var changes = 0;
        menu.Changed += () => changes++;
        var sending = menu.SetNbLevelAsync(7);
        Assert.Equal(7, menu.State.NbLevel);
        Assert.Equal(1, changes);
        await sending;
        Assert.Equal(7, await client.GetRawIntAsync("NL0"));
    }

    [Fact]
    public async Task AReadThatACommandOvertookIsDropped()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        var menu = new RigMenuControls(new RigState { Mode = RigMode.Cw }) { Client = client };
        await menu.RefreshFromRigAsync(client);
        Assert.NotNull(menu.State.VoxGain);

        menu.State.VoxGain = null;
        var reading = menu.RefreshFromRigAsync(client);
        await menu.SetNbLevelAsync(3);
        await reading;
        Assert.Null(menu.State.VoxGain);
        Assert.Equal(3, menu.State.NbLevel);
    }

    [Fact]
    public async Task OnlyThePageOnScreenIsRead()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        var menu = new RigMenuControls(new RigState { Mode = RigMode.Cw }) { Client = client, Page = MenuPage.Cw };
        await menu.RefreshFromRigAsync(client);
        Assert.NotNull(menu.State.CwSpeedWpm);
        Assert.Null(menu.State.MicGain);
        Assert.Null(menu.State.SquelchType);
    }

    [Fact]
    public async Task ARefusedTransmitSendsNothing()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        string? reason = "locked";
        var stops = 0;
        var messages = new List<string>();
        var menu = new RigMenuControls(new RigState())
        {
            Client = client,
            GateReason = _ => reason,
            BeforeTransmitAsync = () => { stops++; return Task.CompletedTask; },
        };
        menu.StatusMessage += messages.Add;
        Assert.Equal("locked", await menu.SetMoxAsync(true));
        Assert.Equal("locked", await menu.TriggerAntennaTuneAsync());
        Assert.Equal(["locked", "locked"], messages);
        Assert.Null(menu.State.MoxEnabled);
        Assert.False(await client.GetRawBoolAsync("MX"));

        // MOX off is never refused.
        reason = null;
        Assert.Null(await menu.SetMoxAsync(true));
        Assert.True(await client.GetRawBoolAsync("MX"));
        reason = "locked";
        Assert.Null(await menu.SetMoxAsync(false));
        Assert.False(await client.GetRawBoolAsync("MX"));
        Assert.Equal(1, stops);

        // With no gate set, nothing keys.
        menu.GateReason = null;
        Assert.NotNull(await menu.SetMoxAsync(true));
        Assert.False(await client.GetRawBoolAsync("MX"));
    }

    [Fact]
    public async Task SingleReceiveFallsBackToMain()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        var filter = new RigFilterControls(new RigState { Mode = RigMode.Cw }) { Client = client };
        Assert.True(filter.SelectSide(FilterSide.Sub));
        filter.SingleReceive = true;
        Assert.Equal(FilterSide.Main, filter.State.FilterSide);
        Assert.False(filter.SelectSide(FilterSide.Sub));
        Assert.Equal(FilterSide.Main, filter.State.FilterSide);
    }

    [Fact]
    public async Task AReadOfTheOtherSideIsDropped()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        server.Rig.Handle("W SH0010; 0");
        server.Rig.Handle("W SH1005; 0");
        // One thread, as in the windows.
        using var context = new SingleThreadContext("filter test");
        await context.InvokeAsync(async () =>
        {
            var filter = new RigFilterControls(new RigState { Mode = RigMode.Cw }) { Client = client };
            await filter.RefreshFromRigAsync(client);
            Assert.Equal(10, filter.State.FilterWidthIndex);

            var reading = filter.RefreshFromRigAsync(client);
            filter.SelectSide(FilterSide.Sub);
            Assert.Null(filter.State.FilterWidthIndex);
            var shown = new List<int?>();
            filter.Changed += () => shown.Add(filter.State.FilterWidthIndex);
            await reading;
            // The switch asks for SUB's by itself, a little later.
            for (var i = 0; filter.State.FilterWidthIndex is null && i < 500; i++)
            {
                await Task.Delay(20);
            }
            Assert.Equal(5, filter.State.FilterWidthIndex);
            Assert.DoesNotContain(10, shown);
        });
    }

    [Fact]
    public async Task TheClarifierIsLockedWhileKeyed()
    {
        var (server, client) = await ConnectAsync();
        using var _ = server;
        await using var __ = client;
        var keyed = true;
        var filter = new RigFilterControls(new RigState()) { Client = client, IsTransmitting = () => keyed };
        await filter.RefreshClarifiersAsync(client);
        await filter.SetClarifierOffsetAsync(FilterSide.Main, 200);
        await filter.SetClarifierTxAsync(FilterSide.Main, true);
        Assert.Equal(new ClarifierState(0, false, false), await client.GetClarifierAsync(FilterSide.Main));
        // RX CLAR doesn't move the transmit frequency.
        await filter.SetClarifierRxAsync(FilterSide.Main, true);
        keyed = false;
        await filter.SetClarifierOffsetAsync(FilterSide.Main, 200);
        Assert.Equal(new ClarifierState(200, true, false), await client.GetClarifierAsync(FilterSide.Main));
    }
}
