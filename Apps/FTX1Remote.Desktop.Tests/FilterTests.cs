using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1Remote.Desktop.Tests;

/// The FILTER section through the window: what each control sends the fake radio.
public sealed class FilterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ftx1-desktop-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task RunAsync(string mode, Func<MainWindow, FakeRigctld, Task> test) => Ui.RunAsync(async () =>
    {
        using var radio = new FakeRigctld();
        radio.Rig.FrontPanel(mode);
        var settings = DesktopSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Host = "127.0.0.1";
        var window = new MainWindow(settings, radio.Port, output: new FakeOutput(), audioPort: 9);
        window.Session.Options.PollIntervalMs = () => 50;
        window.Session.Options.SlowPollEvery = () => 2;
        window.Height = 1000;
        window.Show();
        window.Find<ToggleButton>("FilterButton").IsChecked = true;
        try
        {
            Assert.False(window.Filter.IsEnabled);
            window.Click(window.Find<Button>("ConnectButton"));
            await Ui.UntilAsync(() => window.Session.State is { FilterWidthIndex: not null, NotchHz: not null, MainClarifier: not null, NarrowEnabled: not null }, "the filter");
            await test(window, radio);
        }
        finally
        {
            window.Close();
            await Ui.UntilAsync(() => !window.IsVisible, "the window to close");
        }
    });

    /// By its accessible name, among what is shown.
    private static T Named<T>(MainWindow window, string name) where T : Control =>
        window.Filter.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name && c.IsEffectivelyVisible);

    private static async Task SendsAsync(FakeRigctld radio, Action act, params string[] expected)
    {
        var from = radio.Count;
        act();
        await Ui.UntilAsync(() => radio.Since(from).Count(l => l.EndsWith("; 0", StringComparison.Ordinal)) >= expected.Length, string.Join(", ", expected));
        Assert.Equal(expected, radio.Since(from).Where(l => l.EndsWith("; 0", StringComparison.Ordinal)).Select(l => l[2..^3]));
    }

    [Fact]
    public Task EachControlSendsItsCommand() => RunAsync("main usb", async (window, radio) =>
    {
        window.Picture("filter-usb");
        void Move(string name, int hz) => Named<Slider>(window, name).Value = hz;
        void Press(string name) => window.Click(Named<Button>(window, name));

        var width = window.Session.State.FilterWidthIndex!.Value;
        var mode = window.Session.State.FilterMode;
        var narrower = FilterWidthTable.NeighborIndex(width, mode, narrower: true)!.Value;
        await SendsAsync(radio, () => Press(Loc.S("filterPanel.narrower")), $"SH0{narrower:000}");
        await SendsAsync(radio, () => Named<ComboBox>(window, Loc.S("filterPanel.filterWidth")).SelectedIndex = 3, "SH0004");
        await SendsAsync(radio, () => Move(Loc.S("filterPanel.iFShift"), -200), "IS00-0200");
        await SendsAsync(radio, () => Press(Loc.S("filterPanel.center")), "IS00+0000");
        await SendsAsync(radio, () => Press("CONTOUR"), "CO000001");
        await SendsAsync(radio, () => Move("CONTOUR Hz", 800), "CO010800");
        await SendsAsync(radio, () => Press("N/W"), "NA01");
        // Moving it while off also turns it on, the frequency first.
        await SendsAsync(radio, () => Move("NOTCH Hz", 1200), "BP01120", "BP00001");
        await SendsAsync(radio, () => Press("NOTCH"), "BP00000");

        await SendsAsync(radio, () => Press("RX CLAR"), "CF00010000");
        await SendsAsync(radio, () => Move(Loc.S("filterPanel.clarifierOffset"), 250), "CF001+0250");
        await SendsAsync(radio, () => Press(Loc.F("filterPanel.clarifierNudge", Clarifier.Label(-100))), "CF001+0150");
        await SendsAsync(radio, () => Press("TX CLAR"), "CF00011000");
        window.Picture("filter-clarifier");
        await SendsAsync(radio, () => Press(Loc.S("filterPanel.clarifierClearHelp")), "CF001+0000");
    });

    [Fact]
    public Task SubHasItsOwnAndTheClarifierStaysMains() => RunAsync("main usb", async (window, radio) =>
    {
        window.Click(Named<ToggleButton>(window, Loc.F("filterPanel.filterX", "SUB")));
        Assert.Equal(FilterSide.Sub, window.Session.State.FilterSide);
        await Ui.UntilAsync(() => window.Session.State.NarrowEnabled is not null, "SUB's filter");
        window.Picture("filter-sub");
        await SendsAsync(radio, () => window.Click(Named<Button>(window, "N/W")), "NA11");
        await SendsAsync(radio, () => window.Click(Named<Button>(window, "RX CLAR")), "CF00010000");
        // A second click on the chosen side leaves it chosen.
        var sub = Named<ToggleButton>(window, Loc.F("filterPanel.filterX", "SUB"));
        window.Click(sub);
        Assert.True(sub.IsChecked);
    });

    [Fact]
    public Task CwHasApfAndC4fmNoFilter() => RunAsync("main fm", async (window, radio) =>
    {
        window.Picture("filter-fm");
        await window.Session.SetMainModeAsync(RigMode.Cw);
        await Ui.UntilAsync(() => window.Session.State is { FilterMode: RigMode.Cw, ApfHz: not null }, "CW");
        window.Picture("filter-cw");
        await SendsAsync(radio, () => Named<Slider>(window, "APF Hz").Value = 50, "CO030030", "CO020001");
    });
}
