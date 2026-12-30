using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The Mac's ProfileTests.swift, case for case.
public class ProfileTests
{
    /// A rig as a table of read commands to values.
    private sealed class FakeRig(Dictionary<string, string> values) : IProfileRig
    {
        public readonly Dictionary<string, string> Values = new(values);
        public readonly List<string> Writes = [];
        public readonly HashSet<string> Rejected = [];
        public bool Lost;
        /// Stops answering after this many reads.
        public int? SilentAfter;

        public Task<string?> ReadAsync(string command)
        {
            if (Lost)
                throw new IOException("lost");
            if (SilentAfter-- <= 0)
                return Task.FromResult<string?>(null);
            return Task.FromResult<string?>(Values.TryGetValue(command, out var v) ? command + v + ";" : "?;");
        }

        public Task WriteAsync(string command)
        {
            Writes.Add(command);
            // The longest setting id the command starts with.
            var id = Values.Keys.Where(k => command.StartsWith(k, StringComparison.Ordinal))
                .OrderByDescending(k => k.Length).FirstOrDefault();
            if (id is not null && !Rejected.Contains(id))
                Values[id] = command[id.Length..];
            return Task.CompletedTask;
        }

        public Task WriteTextAsync(string command, string value)
        {
            Writes.Add("w " + command + value);
            Values[command] = value;
            return Task.CompletedTask;
        }

        public Task SetSubVfoMemoryModeAsync(bool memory)
        {
            Writes.Add($"subVM {(memory ? "true" : "false")}");
            Values["VM1"] = memory ? "11" : "00";
            return Task.CompletedTask;
        }
    }

    private static Dictionary<string, string> Base() => new()
    {
        ["ST"] = "0", ["FR"] = "00", ["MC0"] = "00001", ["VM0"] = "00", ["MC1"] = "00034", ["VM1"] = "00", ["FT"] = "0",
        ["FA"] = "007050000", ["MD0"] = "1", ["FB"] = "440400000", ["MD1"] = "4", ["CF000"] = "00000", ["CF001"] = "+0000",
        ["PC"] = "2025", ["NA0"] = "0", ["SH0"] = "013", ["GT0"] = "6", ["EX010101"] = "+00",
    };

    private static Dictionary<string, string> With(params (string Id, string Value)[] changes)
    {
        var values = Base();
        foreach (var (id, value) in changes)
            values[id] = value;
        return values;
    }

    [Fact]
    public void CatalogLeavesOutLinkAndActionItems()
    {
        var labels = ProfileCatalog.Items.Select(i => i.Label).ToList();
        Assert.DoesNotContain(labels, l => l.Contains("CAT-"));
        Assert.DoesNotContain(labels, l => l.Contains("ALL RESET") || l.Contains("FORMAT"));
        Assert.False(ProfileCatalog.ById.ContainsKey("MX"));
        Assert.False(ProfileCatalog.ById.ContainsKey("TX"));
        // As many as the Mac's catalog, so a profile means the same on both.
        Assert.Equal(395, ProfileCatalog.Items.Length);
    }

    [Fact]
    public void TuningCycleAndNonNumericValuesAreNotSettings()
    {
        Assert.False(ProfileCatalog.ById["AC"].Accepts("103"));
        Assert.True(ProfileCatalog.ById["AC"].Accepts("101"));
        Assert.False(ProfileCatalog.ById["BP11"].Accepts("F35"));
    }

    [Fact]
    public async Task CaptureSkipsWhatTheRigDoesNotAnswer()
    {
        var rig = new FakeRig(Base());
        var values = await new ProfileEngine(rig).CaptureAsync();
        Assert.Equal(Base().OrderBy(p => p.Key), values.OrderBy(p => p.Key));
        Assert.Empty(rig.Writes);
    }

    /// Else "Update from Radio" would put an almost empty profile in a good one's place.
    [Theory]
    [InlineData(0), InlineData(100), InlineData(-1)]
    public async Task CaptureThrowsWhenTheRadioGoesSilent(int after)
    {
        var rig = new FakeRig(Base()) { SilentAfter = after >= 0 ? after : ProfileCatalog.Items.Length - 1 };
        await Assert.ThrowsAsync<RigctldError>(() => new ProfileEngine(rig).CaptureAsync());
    }

    [Fact]
    public async Task CaptureKeepsTheVfoFrequencyUnderRxClarifier()
    {
        var rig = new FakeRig(With(("FA", "007050200"), ("CF000", "10000"), ("CF001", "+0200")));
        var values = await new ProfileEngine(rig).CaptureAsync();
        Assert.Equal("007050000", values["FA"]);
    }

    [Fact]
    public void DifferencesTreatAgcAutoAsOneValue()
    {
        var engine = new ProfileEngine(new FakeRig([]));
        Assert.Empty(engine.Differences(With(("GT0", "4")), Base()));
        var profile = With(("GT0", "4"), ("MD0", "3"), ("EX010101", "-05"));
        Assert.Equal(["MD0", "EX010101"], engine.Differences(profile, Base()).Select(c => c.Id));
    }

    [Fact]
    public async Task ApplyWritesOnlyDifferencesInOrderAndOnlyTickedGroups()
    {
        var rig = new FakeRig(Base());
        var profile = With(("FA", "014074000"), ("MD0", "C"), ("SH0", "010"), ("EX010101", "-05"));
        var report = await new ProfileEngine(rig).ApplyAsync(
            profile, Base(), new HashSet<ProfileGroup> { ProfileGroup.Operating, ProfileGroup.Functions });
        Assert.Equal(["FA014074000", "MD0C", "SH0010"], rig.Writes);
        Assert.Equal(3, report.Written);
        Assert.Empty(report.Failed);
        Assert.False(report.Stopped);
    }

    [Fact]
    public async Task MemoryModeSelectsTheChannelFirstAndLeavesTheVfoAlone()
    {
        var rig = new FakeRig(Base());
        var profile = With(("VM0", "11"), ("MC0", "00012"), ("FA", "146940000"), ("VM1", "11"));
        await new ProfileEngine(rig).ApplyAsync(profile, Base(), new HashSet<ProfileGroup> { ProfileGroup.Operating });
        Assert.Equal(["MC000012", "MC000012", "VM011", "subVM true"], rig.Writes);
    }

    [Fact]
    public async Task RejectedWritesAreReported()
    {
        var rig = new FakeRig(Base());
        rig.Rejected.Add("PC");
        var report = await new ProfileEngine(rig).ApplyAsync(
            With(("PC", "2050")), Base(), new HashSet<ProfileGroup> { ProfileGroup.Functions });
        Assert.Equal(["PC"], report.Failed);
        Assert.Equal(0, report.Written);
    }

    [Fact]
    public async Task ApplyStopsBeforeWritingWhenTold()
    {
        var rig = new FakeRig(Base());
        var report = await new ProfileEngine(rig).ApplyAsync(
            With(("PC", "2050")), Base(), new HashSet<ProfileGroup> { ProfileGroup.Functions }, shouldStop: () => true);
        Assert.True(report.Stopped);
        Assert.Empty(rig.Writes);
    }

    [Fact]
    public async Task TextWithSpacesUsesTheTextWrite()
    {
        var id = ProfileCatalog.Items.First(i =>
            i.Format is ProfileValueFormat.Menu menu && menu.Item.ValueType is DeepSettingValueType.Text).Id;
        var rig = new FakeRig(new() { [id] = "OLD" });
        await new ProfileEngine(rig).ApplyAsync(
            new Dictionary<string, string> { [id] = "HELLO THERE" }, new Dictionary<string, string> { [id] = "OLD" },
            Enum.GetValues<ProfileGroup>().ToHashSet());
        Assert.Equal(["w " + id + "HELLO THERE"], rig.Writes);
    }

    [Fact]
    public async Task LostLinkThrows()
    {
        var rig = new FakeRig(Base()) { Lost = true };
        await Assert.ThrowsAsync<IOException>(() => new ProfileEngine(rig).CaptureAsync());
    }

    [Fact]
    public void StoreRoundTripAndImportNeverOverwrites()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var store = new ProfileStore(folder);
            var profile = new RadioProfile { Name = "Contest", Values = Base() };
            store.Save(profile);
            store.SaveBackup(new RadioProfile { Name = "Backup", Values = [] });
            store.Import(Path.Combine(folder, profile.Id.ToString("D").ToUpperInvariant() + ".json"));
            var reread = new ProfileStore(folder);
            Assert.Equal(2, reread.Profiles.Count);
            Assert.Equal(2, reread.Profiles.Select(p => p.Id).Distinct().Count());
            Assert.Equal(Base().OrderBy(p => p.Key), reread.Profiles.First(p => p.Id == profile.Id).Values.OrderBy(p => p.Key));
            Assert.Equal("Backup", reread.Backup?.Name);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// A file as the Mac writes it (RadioProfile.swift's encoder).
    [Fact]
    public void ReadsAndWritesTheMacsFile()
    {
        const string mac = """
            {
              "created" : "2026-12-16T15:04:05Z",
              "format" : 1,
              "id" : "2B04E123-1BF1-417E-AC1E-E7295C149773",
              "name" : "Test",
              "values" : {
                "FA" : "007050000"
              }
            }
            """;
        var profile = RadioProfile.Decode(mac);
        Assert.Equal("Test", profile.Name);
        Assert.Equal("007050000", profile.Values["FA"]);
        Assert.Contains("\"2026-12-16T15:04:05Z\"", profile.Encoded());
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => RadioProfile.Decode(mac.Replace("\"format\" : 1", "\"format\" : 2")));
    }
}
