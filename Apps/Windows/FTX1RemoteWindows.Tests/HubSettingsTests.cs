using System.Net;
using FTX1RemoteWindows.Services.Hub;
using Xunit;

namespace FTX1RemoteWindows.Tests;

public class HubSettingsTests
{
    private const string Minimum = "\"RigHost\": \"ftx1pi\", \"License\": \"us.general\"";

    [Fact]
    public void ReadsAFileWithComments()
    {
        var s = HubSettings.Parse("// mine\n{ " + Minimum + ", /* c */ \"AprsDecode\": true, }");
        Assert.Equal("ftx1pi", s.RigHost);
        Assert.True(s.AprsDecode);
        Assert.NotNull(s.LicensePrivileges());
        Assert.False(s.IsTailscaleOnly());
        Assert.Equal((8765, 500, 10, 144_390_000L), (s.Port, s.PollIntervalMs, s.SlowPollEvery, s.AprsFrequencyHz));
        Assert.Null(HubSettings.Parse("{\"RigHost\": \"10.0.0.2\", \"License\": \"off\"}").LicensePrivileges());
    }

    [Theory]
    [InlineData("", "RigHost")]
    [InlineData("\"RigHost\": \"ftx1pi:4532\", \"License\": \"off\"", "RigHost")]
    [InlineData("\"RigHost\": \"ftx1pi\"", "License")]
    [InlineData("\"RigHost\": \"ftx1pi\", \"License\": \"us.genral\"", "License")]
    [InlineData("\"RigHost\": \"ftx1pi\", \"License\": \"custom\"", "License")]
    [InlineData(Minimum + ", \"Allow\": \"everyone\"", "Allow")]
    [InlineData(Minimum + ", \"PollIntervalMs\": 20", "PollIntervalMs")]
    [InlineData(Minimum + ", \"CwKey\": \"yes\"", "paddle")]
    [InlineData(Minimum + ", \"CwKeyWpm\": 3", "CwKeyWpm")]
    [InlineData(Minimum + ", \"AprsDecode\": \"yes\"", "AprsDecode")]
    [InlineData(Minimum + ", \"AprsDecod\": true", "AprsDecod")]
    [InlineData(Minimum + ", \"Privileges\": 1", "Privileges")]
    [InlineData(Minimum + "\n \"Allow\": \"private\"", "line 2")]
    public void NamesWhatIsWrong(string body, string named) =>
        Assert.Contains(named, Assert.Throws<HubSettingsException>(() => HubSettings.Parse("{" + body + "}")).Message);

    [Fact]
    public void TailscaleOnlyLeavesTheHomeNetworkOut()
    {
        Assert.True(HubAddressFilter.IsAllowed(IPAddress.Parse("192.168.1.5")));
        Assert.False(HubAddressFilter.IsAllowed(IPAddress.Parse("192.168.1.5"), tailscaleOnly: true));
        Assert.False(HubAddressFilter.IsAllowed(IPAddress.Parse("fe80::1"), tailscaleOnly: true));
        Assert.True(HubAddressFilter.IsAllowed(IPAddress.Parse("::ffff:100.100.1.2"), tailscaleOnly: true));
        Assert.True(HubAddressFilter.IsAllowed(IPAddress.Parse("fd7a:115c:a1e0::5"), tailscaleOnly: true));
        Assert.True(HubAddressFilter.IsAllowed(IPAddress.Loopback, tailscaleOnly: true));
    }
}
