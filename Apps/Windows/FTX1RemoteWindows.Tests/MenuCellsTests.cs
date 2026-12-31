using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Tests.RigRecording;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The MENU grid's table, which the Windows and Linux grids draw.
public class MenuCellsTests
{
    private static readonly Dictionary<MenuPage, int[]> Empty = new()
    {
        [MenuPage.Ssb] = [17],
        [MenuPage.Cw] = [3, 4, 5, 6, 7, 15, 16, 17, 18, 23, 24, 25, 26, 27],
        [MenuPage.Fm] = [4, 5, 16, 17],
    };

    [Fact]
    public void EveryPlaceIsAButtonOrOneTheRigLeavesEmpty()
    {
        var cells = new MenuCells(new RigMenuControls(new RigState()), new MenuHost());
        foreach (var (page, empty) in Empty)
        {
            Assert.Equal(Enumerable.Range(1, 28).Except(empty), cells.Page(page).Select(c => c.Index).Order());
        }
    }

    /// Presses every button, or steps it up once, from what the fake radio answers.
    [Theory]
    [InlineData(MenuPage.Ssb)]
    [InlineData(MenuPage.Cw)]
    [InlineData(MenuPage.Fm)]
    public async Task EachSendsItsCommand(MenuPage page)
    {
        using var server = new FakeRigctld();
        await using var client = new RigctldClient("127.0.0.1", server.Port);
        await client.ConnectAsync();
        var menu = new RigMenuControls(new RigState { Mode = RigMode.Usb, FrequencyHz = 14_200_000 }) { Client = client, Page = page, GateReason = _ => null };
        await menu.RefreshFromRigAsync(client);
        List<string> host = [];
        var cells = new MenuCells(menu, new MenuHost
        {
            TuneHome = band => host.Add($"home {band.Name}"),
            ShowAprsList = kind => host.Add($"aprs {kind}"),
            ShowRecordings = () => host.Add("recordings"),
            ToggleRecording = () => host.Add("record"),
            Recording = () => (false, true),
            ShowDeepSettings = (title, p1s) => host.Add($"{title} {string.Join('+', p1s)}"),
        });
        cells.PageRequested += to => host.Add($"page {to}");
        List<string> did = [];
        foreach (var cell in cells.Page(page))
        {
            var from = server.Count;
            host.Clear();
            if (cell.Status?.Invoke().Enabled == false)
            {
                did.Add($"{cell.Index} {cell.Bottom()}/{cell.Top.Trim()}: greyed");
                continue;
            }
            cell.Press?.Invoke();
            cell.Stepper?.Move(1);
            // D-CONTRAST reads before it writes, and a Raspberry Pi can be slow to send.
            var sends = Expected[page].Contains($"{cell.Index} {cell.Top.Trim()}: W ", StringComparison.Ordinal);
            for (var i = 0; i < 300 && sends && !server.Since(from).Any(IsWrite); i++)
            {
                await Task.Delay(10);
            }
            await Task.Delay(20);
            while (server.Quiet < TimeSpan.FromMilliseconds(60))
            {
                await Task.Delay(10);
            }
            var sent = server.Since(from).Where(IsWrite)
                .Select(line => line.Replace("; 0", "")).Concat(host);
            did.Add($"{cell.Index} {cell.Top.Trim()}: {(cell.IsPower ? "slider" : string.Join(", ", sent))}");
        }
        Assert.Equal(Expected[page], string.Join('\n', did));
    }

    private static bool IsWrite(string line) =>
        line.EndsWith("; 0", StringComparison.Ordinal) || line.StartsWith("L ", StringComparison.Ordinal);

    private static readonly Dictionary<MenuPage, string> Expected = new()
    {
        [MenuPage.Ssb] = """
            1 PAGE 1/3: 
            2 D-LEVEL: W SS04+00.5
            3 D-PEAK: W SS0130000
            4 D-MARKER: W SS0200000
            5 D-COLOR: W SS0310000
            6 D-CONTRAST: W DA00111010
            7 DIMMER: W DA00111110
            8 MOX: W MX1
            9 ATT: W RA01
            10 IPO/AMP: W PA01
            11 DNF: W BC01
            12 AGC: W GT03
            13 MIC EQ: W PR11
            14 PROC LEVEL: W PL051
            15 ANT TUNE: W AC103
            16 TUNER: W AC101
            18 NB: W NL0006
            19 DNR: W RL006
            20 ANT: W EX0307041
            21 TXW: W TS1
            22 RF POWER: slider
            23 MIC GAIN: W MG051
            24 AMC LEVEL: W AO051
            25 VOX: W VX1
            26 VOX GAIN: W VG051
            27 VOX DELAY: W VD06
            28 ▶: page Cw
            """,
        [MenuPage.Cw] = """
            1 PAGE 2/3: 
            2 MONI LEVEL: W ML1051
            8 KEYER: W KR0
            9 BK-IN: W BI0
            10 CW SPEED: W KS021
            11 CW PITCH: W KP41
            12 BK-DELAY: W SD06
            13 ZIN: W ZI0
            14 CW SPOT: W CS1
            19 —/MESSAGE: greyed
            20 : recordings
            21 RECORD: record
            22 ◀: page Ssb
            28 ▶: page Fm
            """,
        [MenuPage.Fm] = """
            1 PAGE 3/3: 
            2 DTMF/: greyed
            3 —/T-CALL: greyed
            6 RPT SHIFT: W OS01
            7 —/REV: greyed
            8 —/DG-ID TX: greyed
            9 —/DG-ID RX: greyed
            10 —/HRI MODE: greyed
            11 APRS: aprs Stations
            12 APRS: aprs Messages
            13 BEACON: W EX0701011
            14 —/BCN-TX: greyed
            15 CH STEP: W EX0306061
            18 SQL TYPE: W CT01
            19 TONE FREQ: W CN00009
            20 DCS: W CN01001
            21 : home HF
            22 ◀: page Cw
            23 RADIO: RADIO SETTING 1
            24 CW: CW SETTING 2
            25 OPERATION: OPERATION SETTING 3
            26 DISPLAY: DISPLAY SETTING 4
            27 EXTENSION: EXTENSION SETTING 5
            28 APRS: APRS SETTING 6+7+8
            """,
    };

    [Fact]
    public void WhatTheWindowLacksIsGreyed()
    {
        var cells = new MenuCells(new RigMenuControls(new RigState()), new MenuHost());
        int[] greyed = [.. cells.Page(MenuPage.Fm).Where(c => c.Status?.Invoke().Enabled == false).Select(c => c.Index)];
        Assert.Equal([2, 3, 7, 8, 9, 10, 11, 12, 14, 21, 23, 24, 25, 26, 27, 28], greyed);
        Assert.Equal([19, 20, 21], cells.Page(MenuPage.Cw).Where(c => c.Status?.Invoke().Enabled == false).Select(c => c.Index));
    }

    [Fact]
    public void MoxCanAlwaysBeSwitchedOff()
    {
        var state = new RigState { MoxEnabled = false };
        var cells = new MenuCells(new RigMenuControls(state) { GateReason = _ => "locked" }, new MenuHost());
        var mox = cells.Page(MenuPage.Ssb).Single(c => c.Top == "MOX");
        Assert.Equal((false, "locked"), mox.Status!());
        state.MoxEnabled = true;
        Assert.Equal((true, null), mox.Status!());
    }

    [Fact]
    public void AStepperKeepsToItsGridAndRange()
    {
        var value = 29.7;
        var stepper = new MenuStepper(() => value, -30, 30, 0.5, v => $"{v}", v => value = v);
        stepper.Move(1);
        Assert.Equal(30, value);
        stepper.Move(1);
        Assert.Equal(30, value);
        stepper.Move(-3);
        Assert.Equal(28.5, value);
    }
}
