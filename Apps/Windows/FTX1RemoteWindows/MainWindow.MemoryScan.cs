using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FTX1RemoteWindows;

/// The memory scan's buttons and what a running scan shows in the VFO boxes.
/// The scan itself is RigSession's (Core, RigSession.MemoryScan.cs).
public sealed partial class MainWindow
{
    private static string SideName(bool sub) => RigSession.SideName(sub);

    private async void MemoryScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastState.MemoryScanActive)
        {
            await _session.StopMemoryScanFromButtonAsync();
            return;
        }
        // SUB first, matching the boxes' left-to-right order.
        var menu = new MenuFlyout();
        foreach (var sub in new[] { true, false })
        {
            var item = new MenuFlyoutItem { Text = Loc.F("mainWindow.scanX", SideName(sub)), IsEnabled = _session.CanStartMemoryScan(sub) };
            item.Click += async (_, _) => await _session.StartMemoryScanAsync(sub, up: true);
            menu.Items.Add(item);
        }
        menu.ShowAt(MemoryScanButton);
    }

    private async void MemoryScanSkipButton_Click(object sender, RoutedEventArgs e) =>
        await _session.SkipMemoryScanChannelAsync();

    /// Everything the scan state shows in: the boxes
    /// (via the memory label, mode tag and indicator line — see their own
    /// overrides), the scanning side's frequency, the buttons and the
    /// memory list window.
    private void UpdateScanDisplay()
    {
        if (_lastState.MemoryScanOn(false) == MemoryScanState.Scanning)
        {
            FrequencyAText.Text = "—";
        }
        else if (IsConnected && _lastState.FrequencyHz > 0)
        {
            FrequencyAText.Text = FormatHz(_lastState.FrequencyHz);
        }
        if (_lastState.MemoryScanOn(true) == MemoryScanState.Scanning)
        {
            FrequencyBText.Text = "—";
        }
        else if (IsConnected && _lastState.SecondaryFrequencyHz is { } subHz)
        {
            FrequencyBText.Text = FormatHz(subHz);
        }
        // Also runs UpdateMemoryScanControls.
        UpdateMemoryDisplay();
        UpdateC4fmDisplay();
    }

    /// The Scan/Skip buttons and the memory list window's scan controls —
    /// from UpdateMemoryDisplay, so they follow each poll's Memory-mode read.
    private void UpdateMemoryScanControls()
    {
        var active = _lastState.MemoryScanActive;
        MemoryScanButton.Content = active ? Loc.F("mainWindow.stopX", SideName(_lastState.MemoryScanSub)) : Loc.S("mainWindow.scan");
        var style = (Style)Application.Current.Resources[active ? "AccentButtonStyle" : "DefaultButtonStyle"];
        if (MemoryScanButton.Style != style)
        {
            MemoryScanButton.Style = style;
        }
        MemoryScanButton.IsEnabled = IsConnected && (active || _session.CanStartMemoryScan(false) || _session.CanStartMemoryScan(true));
        MemoryScanSkipButton.IsEnabled = IsConnected && _lastState.MemoryScan == MemoryScanState.Paused;
        UpdateSplitControls();
        _memoryListWindow?.SetMemoryScan(_lastState.MemoryScan, _lastState.MemoryScanSub,
            _session.CanStartMemoryScan(false), _session.CanStartMemoryScan(true),
            _lastState.MemoryScanSub ? _lastState.SubMemoryChannel : _lastState.MemoryChannel);
    }

    /// A box's memory label while its side scans (UpdateMemoryDisplay).
    private void ShowScanningMemoryLabels()
    {
        foreach (var (label, sub) in new[] { (MemoryChannelAText, false), (MemoryChannelBText, true) })
        {
            if (_lastState.MemoryScanOn(sub) == MemoryScanState.Scanning)
            {
                label.Text = "SCANNING";
                label.Visibility = Visibility.Visible;
            }
        }
    }

    /// The indicator line while a side scans or is paused, and no callsign
    /// mid-scan (UpdateC4fmDisplay).
    private void ShowScanIndicators()
    {
        foreach (var (callsign, reflector, sub) in new[] { (C4fmCallsignAText, C4fmReflectorAText, false), (C4fmCallsignBText, C4fmReflectorBText, true) })
        {
            switch (_lastState.MemoryScanOn(sub))
            {
                case MemoryScanState.Scanning:
                    callsign.Text = "";
                    reflector.Text = "SCAN";
                    break;
                case MemoryScanState.Paused:
                    reflector.Text = "SCAN PAUSED";
                    break;
            }
        }
    }
}
