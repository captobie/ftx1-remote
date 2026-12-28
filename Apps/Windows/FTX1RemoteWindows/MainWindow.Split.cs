using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FTX1RemoteWindows;

/// The SPLIT and quick split buttons, and what split shows; the commands, and
/// what split is on this rig, are in RigSession.Transmit.cs (Core). In split
/// the left box shows the TX VFO instead of SUB: its frequency, MAIN's mode, a
/// TX tag, no memory channel.
public sealed partial class MainWindow
{
    /// Quick split offsets, kHz: the usual "up 1"/"up 5" and friends.
    private static readonly int[] QuickSplitOffsetsKHz = [1, 2, 3, 5, 10, -1, -5];

    private void InitSplitControls()
    {
        var menu = new MenuFlyout();
        foreach (var kHz in QuickSplitOffsetsKHz)
        {
            var item = new MenuFlyoutItem
            {
                Text = kHz > 0 ? Loc.F("mainWindow.quickSplitUp", kHz) : Loc.F("mainWindow.quickSplitDown", -kHz),
            };
            item.Click += async (_, _) => await _session.QuickSplitAsync(kHz * 1000);
            menu.Items.Add(item);
        }
        QuickSplitButton.Flyout = menu;
        UpdateSplitControls();
    }

    private async void SplitToggle_Click(object sender, RoutedEventArgs e) => await _session.SetSplitAsync(_splitOn != true);

    /// Everything on screen that depends on "ST".
    private void UpdateSplitDisplay()
    {
        SubLabelText.Text = _splitOn == true ? "SPLIT" : "SUB";
        ApplySubVfoBorder();
        UpdateTxRxIndicators();
        // Also runs UpdateMemoryScanControls → UpdateSplitControls.
        UpdateMemoryDisplay();
        // Also runs UpdateModeTags.
        UpdateC4fmDisplay();
    }

    private void UpdateSplitControls()
    {
        SplitToggle.IsChecked = _splitOn == true;
        SplitToggle.IsEnabled = _session.CanChangeSplit;
        QuickSplitButton.IsEnabled = _session.CanQuickSplit;
    }
}
