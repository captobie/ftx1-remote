using System.Text.Json;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// The recordings are complete, and the FakeRig behind them answers in shapes
/// the real client understands.
public class RigRecordingTests
{
    [Fact]
    public void EveryHubCommandIsRecorded()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(HubWireTests.FixturesDir, "rig-commands.json")));
        var commands = fixture.RootElement.EnumerateArray().Select(c => c.GetProperty("cmd").GetString()!);
        var recorded = RigScenarios.All.SelectMany(s => s.Steps).Select(s => s.Split(' ')[0]).ToHashSet();
        Assert.Equal([], commands.Except(recorded));
    }

    [Fact]
    public void EveryScenarioHasItsRecording()
    {
        var files = Directory.GetFiles(RigRecorder.Folder, "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)!);
        Assert.Equal(RigScenarios.All.Select(s => s.Name).Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
        foreach (var scenario in RigScenarios.All)
        {
            var steps = File.ReadLines(Path.Combine(RigRecorder.Folder, scenario.Name + ".txt")).Where(l => l.StartsWith("> ", StringComparison.Ordinal));
            Assert.Equal(scenario.Steps.Select(s => "> " + s), steps);
        }
    }

    [Fact]
    public async Task FakeRigAnswersTheRealClient()
    {
        using var rigctld = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", rigctld.Port);
        await client.ConnectAsync();
        Assert.Equal(14_047_500, await client.GetMainFrequencyAsync());
        Assert.Equal(144_390_000, await client.GetSubFrequencyAsync());

        await client.SetPttAsync(true);
        Assert.True(await client.GetPttAsync());
        Assert.True((await client.GetRadioInformationAsync())!.IsTransmitting);
        await client.SetPttAsync(false);

        await client.RecallMemoryChannelAsync(2, sub: true);
        Assert.Equal(146_940_000, await client.GetSubFrequencyAsync());
        Assert.Equal("DEMO RPT", await client.GetMemoryChannelTagAsync(2));
        Assert.Equal(146_940_000, (await client.ReadMemoryChannelAsync(2))!.FrequencyHz);
        await client.SetMemoryScanAsync(sub: true, direction: 1);
        Assert.Equal(MemoryScanState.Scanning, (await client.GetRadioInformationAsync())!.Scan);
        Assert.Empty(rigctld.Rig.Unknown);
    }
}
