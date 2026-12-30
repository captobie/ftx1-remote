using System.Net;
using System.Net.Sockets;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// RigConnection as the Linux desktop app uses it: connecting for as long as it
/// takes, and saying where the fault is.
public class RigConnectionTests
{
    private static async Task RunAsync(Func<RigConnection, RigSession, Task> test)
    {
        using var context = new SingleThreadContext("rig connection test");
        var run = context.InvokeAsync(async () =>
        {
            using var session = new RigSession(new RigSessionOptions { PollIntervalMs = () => 50 });
            var connection = new RigConnection(session, TimeSpan.FromMilliseconds(100));
            connection.Changed += () => Assert.True(context.IsCurrent);
            await test(connection, session);
            await connection.StopAsync();
            Assert.Equal(RigConnectionState.Disconnected, connection.State);
            Assert.False(session.IsConnected);
        });
        await run.WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 750, "waited 15 s for " + what);
            await Task.Delay(20);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public Task ConnectsAndPolls() => RunAsync(async (connection, session) =>
    {
        using var server = new FakeRigctld();
        connection.Start("127.0.0.1", server.Port);
        Assert.Equal(RigConnectionState.Connecting, connection.State);
        await UntilAsync(() => connection.State == RigConnectionState.Connected && session.State.FrequencyHz > 0, "the frequency");
        Assert.Null(connection.Problem);
    });

    [Fact]
    public Task KeepsTryingUntilRigctldIsThere() => RunAsync(async (connection, _) =>
    {
        var port = FreePort();
        connection.Start("127.0.0.1", port);
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.RigctldNotRunning, connection.Problem);
        using var server = new FakeRigctld(port: port);
        await UntilAsync(() => connection.State == RigConnectionState.Connected, "the connection");
        Assert.Null(connection.Problem);
    });

    [Fact]
    public Task AnUnknownNameIsSaidToBeOne() => RunAsync(async (connection, _) =>
    {
        // .invalid never resolves (RFC 2606).
        connection.Start("no-such-radio.invalid");
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.HostNotFound, connection.Problem);
    });

    [Fact]
    public Task AnotherRadiosRigctldIsLeftAlone() => RunAsync(async (connection, session) =>
    {
        using var server = new FakeRigctld();
        server.Rig.Model = 1035;
        connection.Start("127.0.0.1", server.Port);
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.WrongRadio, connection.Problem);
        Assert.Contains("1035", connection.Detail);
        Assert.False(session.IsConnected);
        Assert.All(server.Since(0), line => Assert.True(line is "(connects)" or "\\dump_caps", line));
    });

    [Fact]
    public Task ARadioThatIsOffIsNotConnected() => RunAsync(async (connection, session) =>
    {
        using var server = new FakeRigctld { RigSilent = true };
        connection.Start("127.0.0.1", server.Port);
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.RigNotResponding, connection.Problem);
        Assert.False(session.IsConnected);
        server.RigSilent = false;
        await UntilAsync(() => connection.State == RigConnectionState.Connected, "the connection");
    });

    [Fact]
    public Task ARadioSwitchedOffLaterIsNoticedAndPickedUpAgain() => RunAsync(async (connection, session) =>
    {
        using var server = new FakeRigctld();
        connection.Start("127.0.0.1", server.Port);
        await UntilAsync(() => session.State.FrequencyHz > 0, "the frequency");
        server.RigSilent = true;
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.RigNotResponding, connection.Problem);
        Assert.Equal(RigConnectionState.Connected, connection.State);
        server.RigSilent = false;
        await UntilAsync(() => connection.Problem is null, "the radio again");
    });

    /// A full poll has about 60 reads, each with a timeout of a second or more.
    [Fact]
    public Task ARadioSwitchedOffInTheMiddleOfAPollIsNoticedSoon() => RunAsync(async (connection, session) =>
    {
        using var server = new FakeRigctld();
        session.Changed += change => server.RigSilent |= change == RigChange.Clarifier;
        connection.Start("127.0.0.1", server.Port);
        await UntilAsync(() => server.RigSilent, "the first poll");
        var since = System.Diagnostics.Stopwatch.StartNew();
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.RigNotResponding, connection.Problem);
        Assert.True(since.Elapsed < TimeSpan.FromSeconds(12), $"took {since.Elapsed.TotalSeconds:0.0} s");
    });

    [Fact]
    public Task ADroppedLinkIsReopened() => RunAsync(async (connection, session) =>
    {
        var port = FreePort();
        var server = new FakeRigctld(port: port);
        connection.Start("127.0.0.1", port);
        await UntilAsync(() => session.State.FrequencyHz > 0, "the frequency");
        server.Dispose();
        await UntilAsync(() => connection.Problem is not null, "a problem");
        Assert.Equal(RigLinkProblem.ConnectionLost, connection.Problem);
        using var again = new FakeRigctld(port: port);
        await UntilAsync(() => connection.Problem is null, "the link");
    });

    [Fact]
    public Task StoppingWhileTryingStops() => RunAsync(async (connection, _) =>
    {
        var port = FreePort();
        connection.Start("127.0.0.1", port);
        await UntilAsync(() => connection.Problem is not null, "a problem");
        await connection.StopAsync();
        Assert.Null(connection.Problem);
        using var server = new FakeRigctld(port: port);
        await Task.Delay(400);
        Assert.Equal(0, server.Count);
        connection.Start("127.0.0.1", port);
        await UntilAsync(() => connection.State == RigConnectionState.Connected, "a second connection");
    });
}
